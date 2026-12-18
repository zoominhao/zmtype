using System.ComponentModel;
using System.Diagnostics;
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
    private bool _isAdvancedExpanded;
    private string _extraContext = string.Empty;
    private bool _isReadOnly;
    private string _quotedReplyContext = string.Empty;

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

    public bool IsAdvancedExpanded
    {
        get => _isAdvancedExpanded;
        set => SetField(ref _isAdvancedExpanded, value);
    }

    public string ExtraContext
    {
        get => _extraContext;
        set => SetField(ref _extraContext, value);
    }

    public bool IsReadOnly
    {
        get => _isReadOnly;
        set { if (SetField(ref _isReadOnly, value)) OnPropertyChanged(nameof(CanAccept)); }
    }

    public string QuotedReplyContext
    {
        get => _quotedReplyContext;
        set => SetField(ref _quotedReplyContext, value);
    }

    public bool CanAccept =>
        IsVisible
        && !IsReadOnly
        && !string.IsNullOrWhiteSpace(OutputText)
        && ErrorMessage is null;

    public bool CanCopy =>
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
        string Model,
        string ExtraContext);

    private sealed record PausedInputScope(
        IntPtr TargetHwnd,
        string WindowTitle,
        string ElementSignature);

    private const int MaxCacheEntries = 40;

    private readonly Dispatcher _dispatcher;
    private readonly LlmService _llmService = new();
    private readonly HotkeyManager _hotkeyManager = new();
    private readonly WindowsInputMonitor _inputMonitor;

    private FloatingPreviewWindow? _floatingWindow;
    private SelectionBadgeWindow? _selectionBadgeWindow;
    private SettingsWindow? _settingsWindow;

    private CapturedInput? _currentCapture;
    private CapturedInput? _pendingBadgeCapture;
    private TextTaskKind _pendingBadgeTaskKind;
    private CancellationTokenSource? _activeCts;

    // Quoted reply context (from read-only selection -> next write reply)
    private string _quotedReplyContext = string.Empty;
    private DateTime _quotedReplyContextAt = DateTime.MinValue;
    private static readonly TimeSpan QuotedContextTtl = TimeSpan.FromMinutes(10);

    // Per-message temporary pause (invalidated on send/clear, conversation/tab switch, app switch, or manual hotkey)
    private PausedInputScope? _pausedInputScope;
    private CancellationTokenSource? _pauseRecheckCts;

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

    public bool IsCurrentMessagePaused => _pausedInputScope is not null;

    public string ActiveQuotedReplyContext
    {
        get
        {
            if (string.IsNullOrWhiteSpace(_quotedReplyContext))
            {
                return string.Empty;
            }
            if (DateTime.UtcNow - _quotedReplyContextAt > QuotedContextTtl)
            {
                _quotedReplyContext = string.Empty;
                return string.Empty;
            }
            return _quotedReplyContext;
        }
    }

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
        _selectionBadgeWindow?.HideBadge();
        _floatingWindow?.HidePanel();
    }

    public void SaveSettings()
    {
        _inputMonitor.CancelPendingPause();
        Settings.Save();
        _cache.Clear();
        _cacheOrder.Clear();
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
        DismissSelectionBadge();
        ClearPausedMessageScope("manual_hotkey");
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
            LastStatusMessage = "未检测到当前选中或输入框中的文本";
            return;
        }

        var outcome = capture.IsReadOnly
            ? TextClassifier.ClassifyReadSelection(capture.Text, isManualTrigger: true)
            : TextClassifier.Classify(capture.Text, isManualTrigger: true, Settings);
        DiagnosticLog.Info($"TriggerManual: readOnly={capture.IsReadOnly} mode={capture.Mode} len={capture.Text.Length} outcome={outcome.ShouldProcess}/{outcome.TaskKind}/{outcome.SkipReason}");
        if (outcome.ShouldProcess && outcome.TaskKind is TextTaskKind taskKind)
        {
            PanelState.IsAdvancedExpanded = false;
            PanelState.ExtraContext = string.Empty;
            PresentAndProcess(capture, taskKind, Settings.DefaultTone, extraContext: string.Empty, bypassCache: false);
        }
        else
        {
            LastStatusMessage = $"已跳过：{outcome.SkipReason}";
        }
    }

    private async void HandleMouseSelectionEnded(int mouseX, int mouseY)
    {
        if (Settings.SelectionTriggerMode == SelectionTranslateTriggerMode.HotkeyOnly
            || _isPerformingSyntheticOperation)
        {
            return;
        }

        var capture = await WindowsTextAccessor.Shared.CapturePassiveSelectionFromUiaAsync(Settings, mouseX, mouseY);
        if (capture is null)
        {
            return;
        }

        var outcome = TextClassifier.ClassifyReadSelection(capture.Text, isManualTrigger: false);
        DiagnosticLog.Info($"SelectionEnded: proc={capture.ProcessName} len={capture.Text.Length} outcome={outcome.ShouldProcess}/{outcome.TaskKind}/{outcome.SkipReason}");
        if (!outcome.ShouldProcess || outcome.TaskKind is not TextTaskKind taskKind)
        {
            return;
        }

        if (Settings.SelectionTriggerMode == SelectionTranslateTriggerMode.MiniIcon)
        {
            _pendingBadgeCapture = capture;
            _pendingBadgeTaskKind = taskKind;
            _selectionBadgeWindow?.ShowNearPhysicalPoint(mouseX, mouseY);
        }
        else if (Settings.SelectionTriggerMode == SelectionTranslateTriggerMode.DirectPopup)
        {
            PanelState.IsAdvancedExpanded = false;
            PanelState.ExtraContext = string.Empty;
            PresentAndProcess(capture, taskKind, Settings.DefaultTone, extraContext: string.Empty, bypassCache: false);
        }
    }

    private void OnSelectionBadgeClicked()
    {
        var capture = _pendingBadgeCapture;
        var taskKind = _pendingBadgeTaskKind;
        _pendingBadgeCapture = null;
        if (capture is null)
        {
            return;
        }

        PanelState.IsAdvancedExpanded = false;
        PanelState.ExtraContext = string.Empty;
        PresentAndProcess(capture, taskKind, Settings.DefaultTone, extraContext: string.Empty, bypassCache: false);
    }

    public void DismissSelectionBadge()
    {
        _pendingBadgeCapture = null;
        _selectionBadgeWindow?.HideBadge();
    }

    private void CancelBackgroundRequest()
    {
        if (PanelState.IsVisible) return;
        CancelActiveRequest();
        _currentCapture = null;
    }

    private async Task<CapturedInput?> CurrentInputMatchingAsync(CapturedInput source, CancellationToken token)
    {
        if (!Settings.AutoTriggerEnabled || PanelState.IsVisible || _isPerformingSyntheticOperation) return null;
        var input = await WindowsTextAccessor.Shared.CapturePassiveFromUiaAsync(Settings);
        if (token.IsCancellationRequested || input is null || input.TargetHwnd != source.TargetHwnd
            || input.WindowTitle != source.WindowTitle || input.ElementSignature != source.ElementSignature
            || input.Mode != source.Mode || input.Text != source.Text)
        {
            return null;
        }
        return input;
    }

    private async void TriggerFromPause()
    {
        if (!Settings.AutoTriggerEnabled || PanelState.IsVisible || _isPerformingSyntheticOperation) return;

        CancelBackgroundRequest();
        _activeCts = new CancellationTokenSource();
        var token = _activeCts.Token;
        var readTime = Stopwatch.StartNew();
        var capture = await WindowsTextAccessor.Shared.CapturePassiveFromUiaAsync(Settings);
        if (token.IsCancellationRequested) return;
        if (capture is null)
        {
            // If currently paused and the input box became empty (e.g. user cleared/deleted draft) or switched, clear pause
            if (_pausedInputScope is not null)
            {
                await CheckAndInvalidatePauseScopeAsync();
            }
            return;
        }

        // The first timer already waited for the shorter delay. Include UIA read time too.
        var elapsed = Settings.FirstPauseCheckSec + readTime.Elapsed.TotalSeconds;
        var remaining = Settings.RemainingPauseSec(capture.Text, elapsed);
        if (remaining > 0)
        {
            try
            {
                await Task.Delay((int)Math.Ceiling(remaining * 1000), token);
            }
            catch (OperationCanceledException) { return; }
            capture = await CurrentInputMatchingAsync(capture, token);
            if (capture is null || token.IsCancellationRequested) return;
        }
        ProcessPausedInput(capture);
    }

    private void ProcessPausedInput(CapturedInput capture)
    {
        if ((DateTime.UtcNow - _lastReplacedAt).TotalSeconds < 1.8) return;
        if (_pausedInputScope is { } paused)
        {
            if (IsSameConversationScope(paused, capture.TargetHwnd, capture.WindowTitle, capture.ElementSignature))
            {
                DiagnosticLog.Info("TriggerFromPause suppressed: current message is paused");
                return;
            }
            ClearPausedMessageScope("conversation_changed");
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
        var outcome = TextClassifier.Classify(trimmed, isManualTrigger: false, Settings);
        DiagnosticLog.Info($"TriggerFromPause: proc={capture.ProcessName} len={trimmed.Length} outcome={outcome.ShouldProcess}/{outcome.TaskKind}/{outcome.SkipReason}");
        if (!outcome.ShouldProcess || outcome.TaskKind is not TextTaskKind taskKind)
        {
            return;
        }

        PanelState.IsAdvancedExpanded = false;
        PanelState.ExtraContext = string.Empty;
        PresentAndProcess(capture, taskKind, Settings.DefaultTone, extraContext: string.Empty, bypassCache: false, showWhenComplete: true);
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
        PresentAndProcess(_currentCapture, PanelState.TaskKind, tone, PanelState.ExtraContext, bypassCache: false);
    }

    public void Regenerate()
    {
        if (_currentCapture is null)
        {
            return;
        }
        PresentAndProcess(_currentCapture, PanelState.TaskKind, PanelState.SelectedTone, PanelState.ExtraContext, bypassCache: true);
    }

    public void ApplyExtraContext(string extraContext)
    {
        if (_currentCapture is null)
        {
            return;
        }
        PanelState.ExtraContext = extraContext ?? string.Empty;
        PresentAndProcess(_currentCapture, PanelState.TaskKind, PanelState.SelectedTone, PanelState.ExtraContext, bypassCache: true);
    }

    public void RestoreTargetFocus()
    {
        if (_currentCapture is { TargetHwnd: var hwnd } && hwnd != IntPtr.Zero)
        {
            NativeMethods.SetForegroundWindow(hwnd);
        }
    }

    public void PauseCurrentMessageAutoTranslate()
    {
        if (_currentCapture is null || _currentCapture.IsReadOnly)
        {
            DismissPanel(recordDismissed: false);
            return;
        }

        var hwnd = _currentCapture.TargetHwnd;
        var title = string.IsNullOrEmpty(_currentCapture.WindowTitle)
            ? WindowsTextAccessor.GetWindowTitle(hwnd)
            : _currentCapture.WindowTitle;
        var sig = _currentCapture.ElementSignature;

        _pausedInputScope = new PausedInputScope(hwnd, title, sig);
        OnPropertyChanged(nameof(IsCurrentMessagePaused));
        LastStatusMessage = $"当前消息已暂停自动翻译（写完按 {Settings.HotkeyPreset.ShortLabel()}）";
        DiagnosticLog.Info($"Paused current message: hwnd={hwnd} title='{title}' sig='{sig}'");
        DismissPanel(recordDismissed: false);
    }

    public void ResumeCurrentMessageAutoTranslate()
    {
        ClearPausedMessageScope("manual_resume");
        LastStatusMessage = "已恢复自动翻译";
    }

    private void ClearPausedMessageScope(string reason)
    {
        if (_pausedInputScope is null)
        {
            return;
        }
        _pausedInputScope = null;
        CancelPauseRecheck();
        OnPropertyChanged(nameof(IsCurrentMessagePaused));
        DiagnosticLog.Info($"Cleared per-message pause: reason={reason}");
    }

    private void SchedulePauseScopeRecheck()
    {
        if (_pausedInputScope is null)
        {
            return;
        }
        CancelPauseRecheck();
        var cts = new CancellationTokenSource();
        _pauseRecheckCts = cts;
        _ = RecheckPauseScopeDelayedAsync(cts);
    }

    private async Task RecheckPauseScopeDelayedAsync(CancellationTokenSource cts)
    {
        try
        {
            await Task.Delay(220, cts.Token);
            if (!cts.IsCancellationRequested && _pausedInputScope is not null)
            {
                await CheckAndInvalidatePauseScopeAsync();
            }
        }
        catch (OperationCanceledException)
        {
            // Superseded by newer click/Enter
        }
    }

    private async Task CheckAndInvalidatePauseScopeAsync()
    {
        var paused = _pausedInputScope;
        if (paused is null)
        {
            return;
        }

        var snapshot = await WindowsTextAccessor.Shared.InspectCurrentInputStateAsync();
        if (snapshot is null)
        {
            return;
        }

        if (snapshot.IsEmpty)
        {
            ClearPausedMessageScope("input_cleared_or_sent");
            LastStatusMessage = "就绪";
            return;
        }

        if (!IsSameConversationScope(paused, snapshot.TargetHwnd, snapshot.WindowTitle, snapshot.ElementSignature))
        {
            ClearPausedMessageScope("window_or_conversation_switched");
            LastStatusMessage = "就绪";
        }
    }

    private static bool IsSameConversationScope(
        PausedInputScope paused,
        IntPtr hwnd,
        string windowTitle,
        string elementSignature)
    {
        if (hwnd != paused.TargetHwnd)
        {
            return false;
        }
        if (!string.IsNullOrEmpty(paused.WindowTitle)
            && !string.IsNullOrEmpty(windowTitle)
            && !string.Equals(paused.WindowTitle, windowTitle, StringComparison.Ordinal))
        {
            return false;
        }
        if (!string.IsNullOrEmpty(paused.ElementSignature)
            && !string.IsNullOrEmpty(elementSignature)
            && !string.Equals(paused.ElementSignature, elementSignature, StringComparison.Ordinal))
        {
            return false;
        }
        return true;
    }

    private void CancelPauseRecheck()
    {
        if (_pauseRecheckCts is not null)
        {
            try
            {
                _pauseRecheckCts.Cancel();
                _pauseRecheckCts.Dispose();
            }
            catch { }
            _pauseRecheckCts = null;
        }
    }

    public void QuoteCurrentSourceAsReplyContext()
    {
        var source = PanelState.SourceText.Trim();
        if (string.IsNullOrEmpty(source))
        {
            return;
        }
        _quotedReplyContext = PromptBuilder.Compact(source, 1_200);
        _quotedReplyContextAt = DateTime.UtcNow;
        LastStatusMessage = "已引用为回复上下文（下次输入自动带入）";
        OnPropertyChanged(nameof(ActiveQuotedReplyContext));
        DismissPanel(recordDismissed: false);
    }

    public void ClearQuotedReplyContext(bool regenerateIfWriting = false)
    {
        _quotedReplyContext = string.Empty;
        _quotedReplyContextAt = DateTime.MinValue;
        PanelState.QuotedReplyContext = string.Empty;
        OnPropertyChanged(nameof(ActiveQuotedReplyContext));

        if (regenerateIfWriting && PanelState.IsVisible && !PanelState.IsReadOnly && _currentCapture is not null)
        {
            PresentAndProcess(_currentCapture, PanelState.TaskKind, PanelState.SelectedTone, PanelState.ExtraContext, bypassCache: false);
        }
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
        PanelState.IsAdvancedExpanded = false;
        PanelState.ExtraContext = string.Empty;
        // Consume one-shot quoted reply context once the reply is accepted
        if (!string.IsNullOrEmpty(_quotedReplyContext))
        {
            _quotedReplyContext = string.Empty;
            PanelState.QuotedReplyContext = string.Empty;
            OnPropertyChanged(nameof(ActiveQuotedReplyContext));
        }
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
        var wasAdvanced = PanelState.IsAdvancedExpanded;
        var targetHwnd = _currentCapture?.TargetHwnd ?? IntPtr.Zero;
        PanelState.IsAdvancedExpanded = false;
        PanelState.ExtraContext = string.Empty;
        PanelState.IsVisible = false;
        PanelState.IsStreaming = false;
        _floatingWindow?.HidePanel();
        _currentCapture = null;
        if (wasAdvanced && targetHwnd != IntPtr.Zero)
        {
            NativeMethods.SetForegroundWindow(targetHwnd);
        }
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
        string extraContext,
        bool bypassCache,
        bool showWhenComplete = false)
    {
        CancelActiveRequest();
        _currentCapture = capture;

        var normalizedContext = (extraContext ?? string.Empty).Trim();
        var activeQuote = capture.IsReadOnly ? string.Empty : ActiveQuotedReplyContext;
        var combinedContext = BuildCombinedExtraContext(activeQuote, normalizedContext);

        PanelState.SourceText = capture.Text;
        PanelState.TaskKind = taskKind;
        PanelState.SelectedTone = tone;
        PanelState.IsReadOnly = capture.IsReadOnly;
        PanelState.QuotedReplyContext = activeQuote;
        PanelState.ExtraContext = extraContext ?? string.Empty;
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
            Model: Settings.ActiveModelLabel,
            ExtraContext: combinedContext);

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
        PanelState.IsStreaming = !showWhenComplete;
        if (!showWhenComplete)
        {
            PanelState.IsVisible = true;
            _floatingWindow?.ShowNear(capture.AnchorPhysicalRect);
        }

        var settingsSnapshot = Settings.Clone();
        var textSnapshot = capture.Text;
        var cts = new CancellationTokenSource();
        _activeCts = cts;

        _ = ProcessStreamingAsync(cacheKey, textSnapshot, taskKind, tone, combinedContext, settingsSnapshot, capture, cts, showWhenComplete);
    }

    private static string BuildCombinedExtraContext(string quotedReplyContext, string manualExtraContext)
    {
        var hasQuote = !string.IsNullOrWhiteSpace(quotedReplyContext);
        var hasManual = !string.IsNullOrWhiteSpace(manualExtraContext);
        if (!hasQuote && !hasManual)
        {
            return string.Empty;
        }
        if (hasQuote && !hasManual)
        {
            return $"Message I am replying to:\n\"{quotedReplyContext}\"";
        }
        if (!hasQuote && hasManual)
        {
            return manualExtraContext;
        }
        return $"Message I am replying to:\n\"{quotedReplyContext}\"\n\nAdditional user note:\n{manualExtraContext}";
    }

    private async Task ProcessStreamingAsync(
        CacheKey cacheKey,
        string textSnapshot,
        TextTaskKind taskKind,
        WritingTone tone,
        string extraContext,
        AppSettings settingsSnapshot,
        CapturedInput capture,
        CancellationTokenSource cts,
        bool showWhenComplete)
    {
        try
        {
            var result = await _llmService.ProcessAsync(
                text: textSnapshot,
                task: taskKind,
                tone: tone,
                settings: settingsSnapshot,
                extraContext: extraContext,
                onPartial: showWhenComplete ? null : partial =>
                {
                    if (cts.IsCancellationRequested)
                    {
                        return;
                    }
                    _dispatcher.BeginInvoke(() =>
                    {
                        if (cts.IsCancellationRequested || !PanelState.IsStreaming)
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

            if (showWhenComplete)
            {
                var latest = await CurrentInputMatchingAsync(capture, cts.Token);
                if (cts.IsCancellationRequested) return;
                if (latest is null)
                {
                    CancelBackgroundRequest();
                    return;
                }
                _currentCapture = latest;
            }
            StoreCache(cacheKey, result);
            PanelState.OutputText = result.OutputText;
            PanelState.IsStreaming = false;
            PanelState.LatencyMs = result.LatencyMs;
            PanelState.EngineLabel = result.EngineLabel;
            PanelState.IsNoChangeNeeded =
                taskKind == TextTaskKind.PolishEn && TextClassifier.IsPracticallyEqual(result.OutputText, textSnapshot);
            if (showWhenComplete)
            {
                PanelState.IsVisible = true;
                _floatingWindow?.ShowNear(_currentCapture?.AnchorPhysicalRect);
            }
            else
            {
                _floatingWindow?.ResizeToFit(capture.AnchorPhysicalRect);
            }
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
            if (showWhenComplete)
            {
                CancelBackgroundRequest();
                LastStatusMessage = "自动处理失败，请用快捷键重试";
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
            onPauseCurrentMessage: PauseCurrentMessageAutoTranslate,
            onCopy: CopySuggestion,
            onRegenerate: Regenerate,
            onSelectTone: SwitchTone,
            onApplyExtraContext: ApplyExtraContext,
            onRestoreTargetFocus: RestoreTargetFocus,
            onQuoteAsReplyContext: QuoteCurrentSourceAsReplyContext,
            onClearQuotedReplyContext: () => ClearQuotedReplyContext(regenerateIfWriting: true),
            onOpenSettings: () => OpenSettingsWindow());

        _selectionBadgeWindow = new SelectionBadgeWindow(OnSelectionBadgeClicked);
    }

    private void RegisterHotkey()
    {
        HotkeyRegisteredViaWin32 = _hotkeyManager.Register(Settings.HotkeyPreset, TriggerManual);
        DiagnosticLog.Info($"Hotkey registered: preset={Settings.HotkeyPreset} win32={HotkeyRegisteredViaWin32}");
    }

    private void SetupInputMonitor()
    {
        _inputMonitor.ShouldMonitorAutoTrigger = () =>
            Settings.AutoTriggerEnabled && !_isPerformingSyntheticOperation && !PanelState.IsVisible;
        _inputMonitor.ShouldMonitorSelectionTrigger = () =>
            Settings.SelectionTriggerMode != SelectionTranslateTriggerMode.HotkeyOnly && !_isPerformingSyntheticOperation;
        _inputMonitor.PauseDelayProvider = () => Settings.FirstPauseCheckSec;
        _inputMonitor.OnPauseCancelled = CancelBackgroundRequest;
        _inputMonitor.IsPanelVisible = () => PanelState.IsVisible;
        _inputMonitor.IsPanelVisibleAndReadyToAccept = () => PanelState.CanAccept;
        _inputMonitor.IsPanelReadOnly = () => PanelState.IsReadOnly;
        _inputMonitor.IsEditingAdvancedPrompt = () => PanelState.IsVisible && PanelState.IsAdvancedExpanded;
        _inputMonitor.IsPointInsidePanel = (x, y) => _floatingWindow?.ContainsPhysicalPoint(x, y) == true;
        _inputMonitor.IsPointInsideBadge = (x, y) => _selectionBadgeWindow?.ContainsPhysicalPoint(x, y) == true;
        _inputMonitor.OnMouseSelectionEnded = HandleMouseSelectionEnded;
        _inputMonitor.OnDismissSelectionBadge = DismissSelectionBadge;
        _inputMonitor.UseFallbackHotkeyHook = () => !HotkeyRegisteredViaWin32;
        _inputMonitor.HotkeyPresetProvider = () => Settings.HotkeyPreset;
        _inputMonitor.OnFallbackHotkeyTriggered = TriggerManual;
        _inputMonitor.OnPauseTriggered = TriggerFromPause;
        _inputMonitor.OnForegroundAppChanged = () =>
        {
            ClearPausedMessageScope("foreground_app_changed");
        };
        _inputMonitor.OnPotentialMessageSubmitOrSwitch = SchedulePauseScopeRecheck;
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
        _selectionBadgeWindow?.Close();
        _floatingWindow?.Close();
        _settingsWindow?.Close();
    }
}
