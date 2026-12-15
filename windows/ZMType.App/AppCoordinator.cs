using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Threading;
using ZMType.App.Services;
using ZMType.App.Views;
using ZMType.Core;

namespace ZMType.App;

public sealed class FloatingPanelState : INotifyPropertyChanged
{
    private bool _isVisible;
    private string _sourceText = string.Empty;
    private string _outputText = string.Empty;
    private TextTaskKind _taskKind = TextTaskKind.TranslateZhToEn;
    private WritingTone _selectedTone = WritingTone.Casual;
    private bool _isStreaming;
    private bool _isNoChangeNeeded;
    private string? _errorMessage;
    private string _engineLabel = string.Empty;
    private int? _latencyMs;
    private string _captureModeLabel = string.Empty;

    public event PropertyChangedEventHandler? PropertyChanged;

    public bool IsVisible
    {
        get => _isVisible;
        set { if (SetField(ref _isVisible, value)) OnPropertyChanged(nameof(CanAccept)); }
    }

    public string SourceText
    {
        get => _sourceText;
        set => SetField(ref _sourceText, value);
    }

    public string OutputText
    {
        get => _outputText;
        set { if (SetField(ref _outputText, value)) OnPropertyChanged(nameof(CanAccept)); }
    }

    public TextTaskKind TaskKind
    {
        get => _taskKind;
        set => SetField(ref _taskKind, value);
    }

    public WritingTone SelectedTone
    {
        get => _selectedTone;
        set => SetField(ref _selectedTone, value);
    }

    public bool IsStreaming
    {
        get => _isStreaming;
        set => SetField(ref _isStreaming, value);
    }

    public bool IsNoChangeNeeded
    {
        get => _isNoChangeNeeded;
        set => SetField(ref _isNoChangeNeeded, value);
    }

    public string? ErrorMessage
    {
        get => _errorMessage;
        set { if (SetField(ref _errorMessage, value)) OnPropertyChanged(nameof(CanAccept)); }
    }

    public string EngineLabel
    {
        get => _engineLabel;
        set => SetField(ref _engineLabel, value);
    }

    public int? LatencyMs
    {
        get => _latencyMs;
        set => SetField(ref _latencyMs, value);
    }

    public string CaptureModeLabel
    {
        get => _captureModeLabel;
        set => SetField(ref _captureModeLabel, value);
    }

    public bool CanAccept =>
        IsVisible
        && !string.IsNullOrWhiteSpace(OutputText)
        && ErrorMessage is null;

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }
        field = value;
        OnPropertyChanged(name);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class AppCoordinator : INotifyPropertyChanged, IDisposable
{
    private readonly record struct CacheKey(
        string Text,
        TextTaskKind Task,
        WritingTone Tone,
        LlmEngineKind Engine,
        string Model);

    private const int MaxCacheEntries = 40;

    private readonly Dispatcher _dispatcher;
    private readonly LlmService _llmService = new();
    private readonly HotkeyManager _hotkeyManager = new();
    private readonly WindowsInputMonitor _inputMonitor;

    private FloatingPreviewWindow? _floatingWindow;
    private SettingsWindow? _settingsWindow;

    private CapturedInput? _currentCapture;
    private CancellationTokenSource? _activeCts;

    // Anti-loop & UX guards
    private bool _isPerformingSyntheticOperation;
    private string _lastReplacedText = string.Empty;
    private DateTime _lastReplacedAt = DateTime.MinValue;
    private string _lastDismissedSourceText = string.Empty;

    private readonly Dictionary<CacheKey, LlmProcessResult> _cache = new();
    private readonly LinkedList<CacheKey> _cacheOrder = new();

    private string _lastStatusMessage = "就绪";
    private bool _launchAtLogin;
    private bool _hotkeyRegisteredViaWin32;
    private List<string> _ollamaModels = [];

    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action? SettingsChanged;

    public AppSettings Settings { get; private set; }
    public FloatingPanelState PanelState { get; } = new();

    public string LastStatusMessage
    {
        get => _lastStatusMessage;
        private set
        {
            if (_lastStatusMessage != value)
            {
                _lastStatusMessage = value;
                OnPropertyChanged();
            }
        }
    }

    public bool LaunchAtLogin
    {
        get => _launchAtLogin;
        private set
        {
            if (_launchAtLogin != value)
            {
                _launchAtLogin = value;
                OnPropertyChanged();
            }
        }
    }

    public bool HotkeyRegisteredViaWin32
    {
        get => _hotkeyRegisteredViaWin32;
        private set
        {
            if (_hotkeyRegisteredViaWin32 != value)
            {
                _hotkeyRegisteredViaWin32 = value;
                OnPropertyChanged();
            }
        }
    }

    public IReadOnlyList<string> OllamaModels => _ollamaModels;

    public AppCoordinator(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        Settings = AppSettings.Load();
        PanelState.SelectedTone = Settings.DefaultTone;
        _launchAtLogin = LaunchAtLoginHelper.IsEnabled();
        _inputMonitor = new WindowsInputMonitor(dispatcher);
    }

    public void Start()
    {
        SetupFloatingWindow();
        RegisterHotkey();
        SetupInputMonitor();
    }

    public void Stop()
    {
        CancelActiveRequest();
        _inputMonitor.Stop();
        _hotkeyManager.Unregister();
        _floatingWindow?.HidePanel();
    }

    public void SaveSettings()
    {
        Settings.Save();
        RegisterHotkey();
        SettingsChanged?.Invoke();
        OnPropertyChanged(nameof(Settings));
    }

    public void SetLaunchAtLogin(bool enabled)
    {
        if (!LaunchAtLoginHelper.SetEnabled(enabled, out var err) && !string.IsNullOrEmpty(err))
        {
            LastStatusMessage = $"开机自启设置失败：{err}";
        }
        LaunchAtLogin = LaunchAtLoginHelper.IsEnabled();
    }

    public Task<(bool Success, string Message)> TestConnectionAsync(CancellationToken ct = default) =>
        _llmService.TestConnectionAsync(Settings.Clone(), ct);

    public async Task<(bool Success, List<string> Models, string? Error)> RefreshOllamaModelsAsync(CancellationToken ct = default)
    {
        try
        {
            var models = await _llmService.FetchOllamaModelsAsync(Settings.OllamaBaseUrl, ct);
            _ollamaModels = models;
            OnPropertyChanged(nameof(OllamaModels));
            return (true, models, null);
        }
        catch (Exception ex)
        {
            return (false, [], ex.Message);
        }
    }

    // MARK: - Trigger Flows

    public async void TriggerManual()
    {
        DiagnosticLog.Info($"TriggerManual invoked (synthetic={_isPerformingSyntheticOperation})");
        if (_isPerformingSyntheticOperation)
        {
            return;
        }

        _inputMonitor.CancelPendingPause();
        _lastDismissedSourceText = string.Empty;

        _isPerformingSyntheticOperation = true;
        CapturedInput? capture;
        try
        {
            capture = await WindowsTextAccessor.Shared.CaptureForManualTriggerAsync(Settings);
        }
        finally
        {
            _isPerformingSyntheticOperation = false;
        }

        if (capture is null)
        {
            DiagnosticLog.Info("TriggerManual: capture=null");
            LastStatusMessage = "未检测到当前输入框中的文本";
            return;
        }

        var outcome = TextClassifier.Classify(capture.Text, isManualTrigger: true, Settings);
        DiagnosticLog.Info($"TriggerManual: mode={capture.Mode} len={capture.Text.Length} outcome={outcome.ShouldProcess}/{outcome.TaskKind}/{outcome.SkipReason}");
        if (outcome.ShouldProcess && outcome.TaskKind is TextTaskKind taskKind)
        {
            PresentAndProcess(capture, taskKind, Settings.DefaultTone, bypassCache: false);
        }
        else
        {
            LastStatusMessage = $"已跳过：{outcome.SkipReason}";
        }
    }

    private async void TriggerFromPause()
    {
        if (!Settings.AutoTriggerEnabled || _isPerformingSyntheticOperation)
        {
            return;
        }

        // Anti-loop cooldown after a replacement
        if ((DateTime.UtcNow - _lastReplacedAt).TotalSeconds < 1.8)
        {
            return;
        }

        DiagnosticLog.Info("TriggerFromPause fired");
        var capture = await WindowsTextAccessor.Shared.CapturePassiveFromUiaAsync(Settings);
        if (capture is null)
        {
            return;
        }

        var trimmed = capture.Text.Trim();

        // Do not re-trigger on text we just wrote or text the user explicitly dismissed
        if (TextClassifier.IsPracticallyEqual(trimmed, _lastReplacedText))
        {
            return;
        }
        if (TextClassifier.IsPracticallyEqual(trimmed, _lastDismissedSourceText))
        {
            return;
        }
        if (PanelState.IsVisible && TextClassifier.IsPracticallyEqual(trimmed, PanelState.SourceText))
        {
            return;
        }

        var outcome = TextClassifier.Classify(trimmed, isManualTrigger: false, Settings);
        DiagnosticLog.Info($"TriggerFromPause: proc={capture.ProcessName} len={trimmed.Length} outcome={outcome.ShouldProcess}/{outcome.TaskKind}/{outcome.SkipReason}");
        if (!outcome.ShouldProcess || outcome.TaskKind is not TextTaskKind taskKind)
        {
            return;
        }

        PresentAndProcess(capture, taskKind, Settings.DefaultTone, bypassCache: false);
    }

    // MARK: - Panel Actions

    public void SwitchTone(WritingTone tone)
    {
        if (_currentCapture is null)
        {
            return;
        }
        if (tone == PanelState.SelectedTone && PanelState.ErrorMessage is null)
        {
            return;
        }
        PresentAndProcess(_currentCapture, PanelState.TaskKind, tone, bypassCache: false);
    }

    public void Regenerate()
    {
        if (_currentCapture is null)
        {
            return;
        }
        PresentAndProcess(_currentCapture, PanelState.TaskKind, PanelState.SelectedTone, bypassCache: true);
    }

    public async void AcceptSuggestion()
    {
        if (!PanelState.CanAccept || _currentCapture is null)
        {
            DismissPanel(recordDismissed: false);
            return;
        }

        var resultText = PanelState.OutputText.Trim();
        if (string.IsNullOrEmpty(resultText))
        {
            DismissPanel(recordDismissed: false);
            return;
        }

        var capture = _currentCapture;
        CancelActiveRequest();
        _floatingWindow?.HidePanel();
        PanelState.IsVisible = false;

        // Set anti-loop guards BEFORE modifying the target input box
        _lastReplacedText = resultText;
        _lastReplacedAt = DateTime.UtcNow;
        _lastDismissedSourceText = string.Empty;
        _currentCapture = null;

        var preferPaste = Settings.PreferPasteReplacement;
        _isPerformingSyntheticOperation = true;
        try
        {
            var ok = await WindowsTextAccessor.Shared.ReplaceTextAsync(resultText, capture, preferPaste);
            // Keep synthetic guard slightly longer so trailing events are ignored
            await Task.Delay(180);
            LastStatusMessage = ok ? "已替换到输入框" : "替换失败，请尝试复制";
        }
        finally
        {
            _isPerformingSyntheticOperation = false;
        }
    }

    public void CopySuggestion()
    {
        var text = PanelState.OutputText.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return;
        }
        ClipboardBackup.SetUnicodeText(text);
        LastStatusMessage = "已复制到剪贴板";
        DismissPanel(recordDismissed: true);
    }

    public void DismissPanel(bool recordDismissed = true)
    {
        CancelActiveRequest();
        if (recordDismissed && !string.IsNullOrEmpty(PanelState.SourceText))
        {
            _lastDismissedSourceText = PanelState.SourceText;
        }
        PanelState.IsVisible = false;
        PanelState.IsStreaming = false;
        _floatingWindow?.HidePanel();
        _currentCapture = null;
    }

    public void OpenSettingsWindow(bool selectAppsTab = false)
    {
        DismissPanel(recordDismissed: false);
        if (_settingsWindow is null)
        {
            _settingsWindow = new SettingsWindow(this);
            _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        }
        else
        {
            _settingsWindow.RefreshFromSettings();
        }

        if (selectAppsTab)
        {
            _settingsWindow.SelectAppsTab();
        }

        if (_settingsWindow.WindowState == System.Windows.WindowState.Minimized)
        {
            _settingsWindow.WindowState = System.Windows.WindowState.Normal;
        }
        _settingsWindow.Show();
        _settingsWindow.Activate();
        _settingsWindow.Topmost = true;
        _settingsWindow.Topmost = false;
        _settingsWindow.Focus();
    }

    // MARK: - Internal Processing

    private void PresentAndProcess(
        CapturedInput capture,
        TextTaskKind taskKind,
        WritingTone tone,
        bool bypassCache)
    {
        CancelActiveRequest();
        _currentCapture = capture;

        PanelState.SourceText = capture.Text;
        PanelState.TaskKind = taskKind;
        PanelState.SelectedTone = tone;
        PanelState.ErrorMessage = null;
        PanelState.IsNoChangeNeeded = false;
        PanelState.EngineLabel = Settings.ActiveModelLabel;
        PanelState.LatencyMs = null;
        PanelState.CaptureModeLabel =
            capture.Mode is InputCaptureMode.UiaSelection or InputCaptureMode.ClipboardSelection
                ? "选中文本"
                : "整框文本";

        var cacheKey = new CacheKey(
            Text: capture.Text.Trim(),
            Task: taskKind,
            Tone: tone,
            Engine: Settings.EngineKind,
            Model: Settings.ActiveModelLabel);

        if (!bypassCache && _cache.TryGetValue(cacheKey, out var cached))
        {
            PanelState.OutputText = cached.OutputText;
            PanelState.IsStreaming = false;
            PanelState.LatencyMs = 0;
            PanelState.IsNoChangeNeeded =
                taskKind == TextTaskKind.PolishEn && TextClassifier.IsPracticallyEqual(cached.OutputText, capture.Text);
            PanelState.IsVisible = true;
            _floatingWindow?.ShowNear(capture.AnchorPhysicalRect);
            return;
        }

        PanelState.OutputText = string.Empty;
        PanelState.IsStreaming = true;
        PanelState.IsVisible = true;
        _floatingWindow?.ShowNear(capture.AnchorPhysicalRect);

        var settingsSnapshot = Settings.Clone();
        var textSnapshot = capture.Text;
        var cts = new CancellationTokenSource();
        _activeCts = cts;

        _ = ProcessStreamingAsync(cacheKey, textSnapshot, taskKind, tone, settingsSnapshot, capture, cts);
    }

    private async Task ProcessStreamingAsync(
        CacheKey cacheKey,
        string textSnapshot,
        TextTaskKind taskKind,
        WritingTone tone,
        AppSettings settingsSnapshot,
        CapturedInput capture,
        CancellationTokenSource cts)
    {
        try
        {
            var result = await _llmService.ProcessAsync(
                text: textSnapshot,
                task: taskKind,
                tone: tone,
                settings: settingsSnapshot,
                onPartial: partial =>
                {
                    if (cts.IsCancellationRequested)
                    {
                        return;
                    }
                    _dispatcher.BeginInvoke(() =>
                    {
                        if (cts.IsCancellationRequested)
                        {
                            return;
                        }
                        PanelState.OutputText = partial;
                        _floatingWindow?.ResizeToFit(capture.AnchorPhysicalRect);
                    });
                },
                cancellationToken: cts.Token);

            if (cts.IsCancellationRequested)
            {
                return;
            }

            StoreCache(cacheKey, result);
            PanelState.OutputText = result.OutputText;
            PanelState.IsStreaming = false;
            PanelState.LatencyMs = result.LatencyMs;
            PanelState.EngineLabel = result.EngineLabel;
            PanelState.IsNoChangeNeeded =
                taskKind == TextTaskKind.PolishEn && TextClassifier.IsPracticallyEqual(result.OutputText, textSnapshot);
            _floatingWindow?.ResizeToFit(capture.AnchorPhysicalRect);
            LastStatusMessage = $"{taskKind.BadgeLabel()} · {result.LatencyMs} ms";
        }
        catch (OperationCanceledException)
        {
            // Cancelled by user typing / dismissing / switching tone
        }
        catch (Exception ex)
        {
            if (cts.IsCancellationRequested)
            {
                return;
            }
            PanelState.IsStreaming = false;
            PanelState.ErrorMessage = ex.Message;
            _floatingWindow?.ResizeToFit(capture.AnchorPhysicalRect);
        }
    }

    private void CancelActiveRequest()
    {
        if (_activeCts is not null)
        {
            try
            {
                _activeCts.Cancel();
                _activeCts.Dispose();
            }
            catch
            {
                // Ignore
            }
            _activeCts = null;
        }
    }

    private void StoreCache(CacheKey key, LlmProcessResult result)
    {
        if (!_cache.ContainsKey(key))
        {
            _cacheOrder.AddLast(key);
        }
        _cache[key] = result;
        while (_cacheOrder.Count > MaxCacheEntries && _cacheOrder.First is not null)
        {
            var oldest = _cacheOrder.First.Value;
            _cacheOrder.RemoveFirst();
            _cache.Remove(oldest);
        }
    }

    // MARK: - Wiring

    private void SetupFloatingWindow()
    {
        _floatingWindow = new FloatingPreviewWindow(
            state: PanelState,
            onAccept: AcceptSuggestion,
            onDismiss: () => DismissPanel(recordDismissed: true),
            onCopy: CopySuggestion,
            onRegenerate: Regenerate,
            onSelectTone: SwitchTone,
            onOpenSettings: () => OpenSettingsWindow());
    }

    private void RegisterHotkey()
    {
        HotkeyRegisteredViaWin32 = _hotkeyManager.Register(Settings.HotkeyPreset, TriggerManual);
        DiagnosticLog.Info($"Hotkey registered: preset={Settings.HotkeyPreset} win32={HotkeyRegisteredViaWin32}");
    }

    private void SetupInputMonitor()
    {
        _inputMonitor.ShouldMonitorAutoTrigger = () =>
            Settings.AutoTriggerEnabled && !_isPerformingSyntheticOperation;
        _inputMonitor.PauseDelayProvider = () => Settings.PauseDelaySec;
        _inputMonitor.IsPanelVisible = () => PanelState.IsVisible;
        _inputMonitor.IsPanelVisibleAndReadyToAccept = () => PanelState.CanAccept;
        _inputMonitor.IsPointInsidePanel = (x, y) => _floatingWindow?.ContainsPhysicalPoint(x, y) == true;
        _inputMonitor.UseFallbackHotkeyHook = () => !HotkeyRegisteredViaWin32;
        _inputMonitor.HotkeyPresetProvider = () => Settings.HotkeyPreset;
        _inputMonitor.OnFallbackHotkeyTriggered = TriggerManual;
        _inputMonitor.OnPauseTriggered = TriggerFromPause;
        _inputMonitor.OnUserActivityChanged = () =>
        {
            if (PanelState.IsVisible && !_isPerformingSyntheticOperation)
            {
                DismissPanel(recordDismissed: false);
            }
        };
        _inputMonitor.OnPanelKeyDecision = decision =>
        {
            switch (decision)
            {
                case KeyInterceptDecision.AcceptSuggestion:
                    AcceptSuggestion();
                    break;
                case KeyInterceptDecision.DismissPanel:
                    DismissPanel(recordDismissed: true);
                    break;
                case KeyInterceptDecision.UserTypedWhilePanelVisible:
                    DismissPanel(recordDismissed: false);
                    break;
            }
        };
        _inputMonitor.Start();
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    public void Dispose()
    {
        Stop();
        _inputMonitor.Dispose();
        _hotkeyManager.Dispose();
        _llmService.Dispose();
        _floatingWindow?.Close();
        _settingsWindow?.Close();
    }
}
