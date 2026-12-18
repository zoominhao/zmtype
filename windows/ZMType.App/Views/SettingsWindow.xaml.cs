using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ZMType.Core;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using ComboBox = System.Windows.Controls.ComboBox;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MenuItem = System.Windows.Controls.MenuItem;
using TextBox = System.Windows.Controls.TextBox;

namespace ZMType.App.Views;

public partial class SettingsWindow : Window
{
    private sealed record ComboOption<T>(T Value, string Label)
    {
        public override string ToString() => Label;
    }

    private sealed class AppChecklistItem
    {
        public SupportedAppDefinition? BuiltinApp { get; init; }
        public string? CustomProcessName { get; init; }
        public required string DisplayName { get; init; }
        public required string Category { get; init; }
        public required string ProcessLabel { get; init; }
        public bool IsEnabled { get; init; }
        public bool IsRunning { get; init; }

        public bool IsCustom => BuiltinApp is null;
        public Visibility RunningBadgeVisibility => IsRunning ? Visibility.Visible : Visibility.Collapsed;
        public Visibility RemoveButtonVisibility => IsCustom ? Visibility.Visible : Visibility.Collapsed;
    }

    private readonly AppCoordinator _coordinator;
    private bool _isLoading = true;
    private bool _revealSecret;

    public SettingsWindow(AppCoordinator coordinator)
    {
        _coordinator = coordinator;
        InitializeComponent();
        PopulateStaticCombos();
        RefreshFromSettings();
    }

    public void SelectAppsTab()
    {
        MainTabControl.SelectedItem = AppsTabItem;
    }

    private void PopulateStaticCombos()
    {
        EngineComboBox.ItemsSource = Enum.GetValues<LlmEngineKind>()
            .Select(k => new ComboOption<LlmEngineKind>(k, k.DisplayName()))
            .ToList();

        HotkeyComboBox.ItemsSource = Enum.GetValues<HotkeyPreset>()
            .Select(p => new ComboOption<HotkeyPreset>(p, p.DisplayName()))
            .ToList();

        DefaultToneComboBox.ItemsSource = Enum.GetValues<WritingTone>()
            .Select(t => new ComboOption<WritingTone>(t, t.DisplayName()))
            .ToList();

        SelectionModeComboBox.ItemsSource = Enum.GetValues<SelectionTranslateTriggerMode>()
            .Select(m => new ComboOption<SelectionTranslateTriggerMode>(m, m.DisplayName()))
            .ToList();
    }

    public void RefreshFromSettings()
    {
        _isLoading = true;
        try
        {
            var s = _coordinator.Settings;

            SelectComboByValue(EngineComboBox, s.EngineKind);
            UpdateEngineSectionVisibility(s.EngineKind);

            RebuildProfileCombo();

            OpenAIBaseUrlBox.Text = s.OpenAIBaseUrl;
            SetSecretValue(OpenAIApiKeyPasswordBox, OpenAIApiKeyPlainBox, s.OpenAIApiKey);
            OpenAIModelBox.Text = s.OpenAIModel;

            AnthropicBaseUrlBox.Text = s.AnthropicBaseUrl;
            SetSecretValue(AnthropicApiKeyPasswordBox, AnthropicApiKeyPlainBox, s.AnthropicApiKey);
            AnthropicModelBox.Text = s.AnthropicModel;

            OllamaBaseUrlBox.Text = s.OllamaBaseUrl;
            OllamaModelBox.Text = s.OllamaModel;
            OllamaModelsMenuButton.Visibility = _coordinator.OllamaModels.Count > 0
                ? Visibility.Visible
                : Visibility.Collapsed;

            ConfigPathHintText.Text = $"私有配置文件路径：{AppSettings.SettingsFilePath}";

            SelectComboByValue(HotkeyComboBox, s.HotkeyPreset);
            UpdateHotkeyStatus();

            AutoTriggerCheckBox.IsChecked = s.AutoTriggerEnabled;
            PauseDelaySlider.Value = s.PauseDelaySec;
            PauseDelaySlider.IsEnabled = s.AutoTriggerEnabled;
            PauseDelayValueText.Text = $"{s.PauseDelaySec:0.0} 秒";
            PeriodPauseDelaySlider.Value = s.PeriodPauseDelaySec;
            PeriodPauseDelaySlider.IsEnabled = s.AutoTriggerEnabled;
            PeriodPauseDelayValueText.Text = $"{s.PeriodPauseDelaySec:0.0} 秒";

            SelectComboByValue(DefaultToneComboBox, s.DefaultTone);
            SelectComboByValue(SelectionModeComboBox, s.SelectionTriggerMode);
            SelectionOnlyInEnabledAppsCheckBox.IsChecked = s.SelectionOnlyInEnabledApps;
            SelectionOnlyInEnabledAppsCheckBox.IsEnabled = s.SelectionTriggerMode != SelectionTranslateTriggerMode.HotkeyOnly;
            AutoPolishEnglishCheckBox.IsChecked = s.AutoPolishEnglish;
            MinZhValueText.Text = s.MinChineseCharsForAutoTranslate.ToString();
            MinEnValueText.Text = s.MinEnglishWordsForAutoPolish.ToString();
            PreferPasteCheckBox.IsChecked = s.PreferPasteReplacement;

            GlossaryBox.Text = s.GlobalGlossary;
            UserContextBox.Text = s.UserProfileContext;
            RebuildSupportedAppsChecklist();
            LaunchAtLoginCheckBox.IsChecked = _coordinator.LaunchAtLogin;
        }
        finally
        {
            _isLoading = false;
        }
    }

    private void RebuildProfileCombo()
    {
        var s = _coordinator.Settings;
        var items = new List<ComboOption<Guid?>>
        {
            new(null, "直接填写（未保存方案）")
        };
        foreach (var p in s.CustomProfiles)
        {
            items.Add(new ComboOption<Guid?>(p.Id, p.Name));
        }

        ProfileComboBox.ItemsSource = items;
        SelectComboByValue(ProfileComboBox, s.SelectedProfileId);
        DeleteProfileButton.Visibility = s.SelectedProfileId.HasValue
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void UpdateEngineSectionVisibility(LlmEngineKind kind)
    {
        OpenAISection.Visibility = kind == LlmEngineKind.OpenAICompatible ? Visibility.Visible : Visibility.Collapsed;
        AnthropicSection.Visibility = kind == LlmEngineKind.Anthropic ? Visibility.Visible : Visibility.Collapsed;
        OllamaSection.Visibility = kind == LlmEngineKind.Ollama ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateHotkeyStatus()
    {
        if (_coordinator.HotkeyRegisteredViaWin32)
        {
            HotkeyStatusText.Text = "✓ 已生效";
            HotkeyStatusText.Foreground = new SolidColorBrush(Color.FromRgb(0x16, 0xA3, 0x4A));
        }
        else
        {
            HotkeyStatusText.Text = "⚡ 钩子兼容模式";
            HotkeyStatusText.Foreground = new SolidColorBrush(Color.FromRgb(0xD9, 0x77, 0x06));
        }
    }

    private static void SelectComboByValue<T>(ComboBox combo, T value)
    {
        if (combo.ItemsSource is IEnumerable<ComboOption<T>> items)
        {
            var match = items.FirstOrDefault(i => EqualityComparer<T>.Default.Equals(i.Value, value));
            if (match is not null)
            {
                combo.SelectedItem = match;
            }
        }
    }

    private static void SetSecretValue(PasswordBox pwdBox, TextBox plainBox, string value)
    {
        if (pwdBox.Password != value)
        {
            pwdBox.Password = value;
        }
        if (plainBox.Text != value)
        {
            plainBox.Text = value;
        }
    }

    // MARK: - Tab 1 Handlers

    private void OnEngineChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading || EngineComboBox.SelectedItem is not ComboOption<LlmEngineKind> opt)
        {
            return;
        }
        _coordinator.Settings.EngineKind = opt.Value;
        UpdateEngineSectionVisibility(opt.Value);
        _coordinator.SaveSettings();
    }

    private void OnProfileSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading || ProfileComboBox.SelectedItem is not ComboOption<Guid?> opt)
        {
            return;
        }
        _coordinator.Settings.SelectProfile(opt.Value);
        _coordinator.SaveSettings();
        RefreshFromSettings();
    }

    private void OnToggleAddProfileClick(object sender, RoutedEventArgs e)
    {
        AddProfileRow.Visibility = AddProfileRow.Visibility == Visibility.Visible
            ? Visibility.Collapsed
            : Visibility.Visible;
        if (AddProfileRow.Visibility == Visibility.Visible)
        {
            NewProfileNameBox.Focus();
        }
    }

    private void OnSaveNewProfileClick(object sender, RoutedEventArgs e)
    {
        _coordinator.Settings.SaveCurrentAsProfile(NewProfileNameBox.Text);
        _coordinator.SaveSettings();
        NewProfileNameBox.Text = string.Empty;
        AddProfileRow.Visibility = Visibility.Collapsed;
        RefreshFromSettings();
    }

    private void OnDeleteProfileClick(object sender, RoutedEventArgs e)
    {
        _coordinator.Settings.DeleteSelectedProfile();
        _coordinator.SaveSettings();
        RefreshFromSettings();
    }

    private void OnOpenAIFieldChanged(object sender, TextChangedEventArgs e)
    {
        if (_isLoading) return;
        _coordinator.Settings.OpenAIBaseUrl = OpenAIBaseUrlBox.Text;
        _coordinator.Settings.OpenAIModel = OpenAIModelBox.Text;
        _coordinator.Settings.SyncActiveProfileFromFields();
        _coordinator.SaveSettings();
    }

    private void OnOpenAIPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_isLoading) return;
        _isLoading = true;
        OpenAIApiKeyPlainBox.Text = OpenAIApiKeyPasswordBox.Password;
        _isLoading = false;
        _coordinator.Settings.OpenAIApiKey = OpenAIApiKeyPasswordBox.Password;
        _coordinator.Settings.SyncActiveProfileFromFields();
        _coordinator.SaveSettings();
    }

    private void OnOpenAIPlainKeyChanged(object sender, TextChangedEventArgs e)
    {
        if (_isLoading) return;
        _isLoading = true;
        OpenAIApiKeyPasswordBox.Password = OpenAIApiKeyPlainBox.Text;
        _isLoading = false;
        _coordinator.Settings.OpenAIApiKey = OpenAIApiKeyPlainBox.Text;
        _coordinator.Settings.SyncActiveProfileFromFields();
        _coordinator.SaveSettings();
    }

    private void OnAnthropicFieldChanged(object sender, TextChangedEventArgs e)
    {
        if (_isLoading) return;
        _coordinator.Settings.AnthropicBaseUrl = AnthropicBaseUrlBox.Text;
        _coordinator.Settings.AnthropicModel = AnthropicModelBox.Text;
        _coordinator.SaveSettings();
    }

    private void OnAnthropicPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_isLoading) return;
        _isLoading = true;
        AnthropicApiKeyPlainBox.Text = AnthropicApiKeyPasswordBox.Password;
        _isLoading = false;
        _coordinator.Settings.AnthropicApiKey = AnthropicApiKeyPasswordBox.Password;
        _coordinator.SaveSettings();
    }

    private void OnAnthropicPlainKeyChanged(object sender, TextChangedEventArgs e)
    {
        if (_isLoading) return;
        _isLoading = true;
        AnthropicApiKeyPasswordBox.Password = AnthropicApiKeyPlainBox.Text;
        _isLoading = false;
        _coordinator.Settings.AnthropicApiKey = AnthropicApiKeyPlainBox.Text;
        _coordinator.SaveSettings();
    }

    private void OnOllamaFieldChanged(object sender, TextChangedEventArgs e)
    {
        if (_isLoading) return;
        _coordinator.Settings.OllamaBaseUrl = OllamaBaseUrlBox.Text;
        _coordinator.Settings.OllamaModel = OllamaModelBox.Text;
        _coordinator.SaveSettings();
    }

    private void OnToggleRevealSecretClick(object sender, RoutedEventArgs e)
    {
        _revealSecret = !_revealSecret;
        var label = _revealSecret ? "隐藏" : "显示";
        OpenAIRevealButton.Content = label;
        AnthropicRevealButton.Content = label;

        OpenAIApiKeyPlainBox.Visibility = _revealSecret ? Visibility.Visible : Visibility.Collapsed;
        OpenAIApiKeyPasswordBox.Visibility = _revealSecret ? Visibility.Collapsed : Visibility.Visible;

        AnthropicApiKeyPlainBox.Visibility = _revealSecret ? Visibility.Visible : Visibility.Collapsed;
        AnthropicApiKeyPasswordBox.Visibility = _revealSecret ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnShowPresetModelsClick(object sender, RoutedEventArgs e)
    {
        var s = _coordinator.Settings;
        var menu = new ContextMenu();
        foreach (var preset in s.OpenAIPresetModels)
        {
            var isCurrent = string.Equals(s.OpenAIModel.Trim(), preset, StringComparison.Ordinal);
            var item = new MenuItem
            {
                Header = preset,
                IsChecked = isCurrent
            };
            var captured = preset;
            item.Click += (_, _) =>
            {
                _coordinator.Settings.OpenAIModel = captured;
                _coordinator.Settings.SyncActiveProfileFromFields();
                _coordinator.SaveSettings();
                RefreshFromSettings();
            };
            menu.Items.Add(item);
        }

        var trimmed = s.OpenAIModel.Trim();
        if (!string.IsNullOrEmpty(trimmed) && !s.OpenAIPresetModels.Contains(trimmed))
        {
            menu.Items.Add(new Separator());
            var addItem = new MenuItem { Header = $"将「{trimmed}」加入常用模型" };
            addItem.Click += (_, _) =>
            {
                _coordinator.Settings.OpenAIPresetModels.Add(trimmed);
                _coordinator.Settings.SyncActiveProfileFromFields();
                _coordinator.SaveSettings();
            };
            menu.Items.Add(addItem);
        }

        menu.PlacementTarget = PresetModelsButton;
        menu.IsOpen = true;
    }

    private void OnShowOllamaModelsClick(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        foreach (var model in _coordinator.OllamaModels)
        {
            var item = new MenuItem
            {
                Header = model,
                IsChecked = string.Equals(_coordinator.Settings.OllamaModel.Trim(), model, StringComparison.Ordinal)
            };
            var captured = model;
            item.Click += (_, _) =>
            {
                _coordinator.Settings.OllamaModel = captured;
                _coordinator.SaveSettings();
                RefreshFromSettings();
            };
            menu.Items.Add(item);
        }
        menu.PlacementTarget = OllamaModelsMenuButton;
        menu.IsOpen = true;
    }

    private async void OnRefreshOllamaClick(object sender, RoutedEventArgs e)
    {
        RefreshOllamaButton.IsEnabled = false;
        RefreshOllamaButton.Content = "刷新中…";
        OllamaStatusText.Visibility = Visibility.Collapsed;
        try
        {
            var (success, models, err) = await _coordinator.RefreshOllamaModelsAsync();
            OllamaStatusText.Visibility = Visibility.Visible;
            if (success)
            {
                OllamaModelsMenuButton.Visibility = models.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                OllamaStatusText.Text = models.Count == 0
                    ? "已连接 Ollama，但未发现本地模型（可运行 ollama pull qwen2.5:7b）。"
                    : $"已发现 {models.Count} 个本地模型。";
            }
            else
            {
                OllamaStatusText.Text = $"无法连接 Ollama：{err}";
            }
        }
        finally
        {
            RefreshOllamaButton.Content = "刷新列表";
            RefreshOllamaButton.IsEnabled = true;
        }
    }

    private async void OnTestConnectionClick(object sender, RoutedEventArgs e)
    {
        TestConnectionButton.IsEnabled = false;
        TestConnectionButton.Content = "正在测试连接…";
        TestResultBorder.Visibility = Visibility.Collapsed;
        try
        {
            var (success, message) = await _coordinator.TestConnectionAsync();
            TestResultBorder.Visibility = Visibility.Visible;
            TestResultText.Text = message;
            if (success)
            {
                TestResultBorder.Background = new SolidColorBrush(Color.FromRgb(0xF0, 0xFD, 0xF4));
                TestResultBorder.BorderBrush = new SolidColorBrush(Color.FromRgb(0xBB, 0xF7, 0xD0));
                TestResultBorder.BorderThickness = new Thickness(1);
                TestResultText.Foreground = new SolidColorBrush(Color.FromRgb(0x15, 0x80, 0x3D));
            }
            else
            {
                TestResultBorder.Background = new SolidColorBrush(Color.FromRgb(0xFE, 0xF2, 0xF2));
                TestResultBorder.BorderBrush = new SolidColorBrush(Color.FromRgb(0xFE, 0xCA, 0xCA));
                TestResultBorder.BorderThickness = new Thickness(1);
                TestResultText.Foreground = new SolidColorBrush(Color.FromRgb(0xDC, 0x26, 0x26));
            }
        }
        finally
        {
            TestConnectionButton.Content = "测试当前引擎连接";
            TestConnectionButton.IsEnabled = true;
        }
    }

    // MARK: - Tab 2 Handlers

    private void OnHotkeyChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading || HotkeyComboBox.SelectedItem is not ComboOption<HotkeyPreset> opt)
        {
            return;
        }
        _coordinator.Settings.HotkeyPreset = opt.Value;
        _coordinator.SaveSettings();
        UpdateHotkeyStatus();
    }

    private void OnTriggerPreferenceChanged(object sender, RoutedEventArgs e)
    {
        if (_isLoading) return;
        _coordinator.Settings.AutoTriggerEnabled = AutoTriggerCheckBox.IsChecked == true;
        _coordinator.Settings.AutoPolishEnglish = AutoPolishEnglishCheckBox.IsChecked == true;
        _coordinator.Settings.PreferPasteReplacement = PreferPasteCheckBox.IsChecked == true;
        _coordinator.Settings.SelectionOnlyInEnabledApps = SelectionOnlyInEnabledAppsCheckBox.IsChecked == true;
        PauseDelaySlider.IsEnabled = _coordinator.Settings.AutoTriggerEnabled;
        PeriodPauseDelaySlider.IsEnabled = _coordinator.Settings.AutoTriggerEnabled;
        _coordinator.SaveSettings();
    }

    private void OnSelectionModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading || SelectionModeComboBox.SelectedItem is not ComboOption<SelectionTranslateTriggerMode> opt)
        {
            return;
        }
        _coordinator.Settings.SelectionTriggerMode = opt.Value;
        SelectionOnlyInEnabledAppsCheckBox.IsEnabled = opt.Value != SelectionTranslateTriggerMode.HotkeyOnly;
        _coordinator.SaveSettings();
    }

    private void OnPauseDelayChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isLoading) return;
        var val = Math.Round(e.NewValue, 1);
        if (sender == PeriodPauseDelaySlider)
        {
            _coordinator.Settings.PeriodPauseDelaySec = val;
            PeriodPauseDelayValueText.Text = $"{val:0.0} 秒";
        }
        else
        {
            _coordinator.Settings.PauseDelaySec = val;
            PauseDelayValueText.Text = $"{val:0.0} 秒";
        }
        _coordinator.SaveSettings();
    }

    private void OnDefaultToneChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading || DefaultToneComboBox.SelectedItem is not ComboOption<WritingTone> opt)
        {
            return;
        }
        _coordinator.Settings.DefaultTone = opt.Value;
        _coordinator.SaveSettings();
    }

    private void OnDecMinZhClick(object sender, RoutedEventArgs e) => AdjustMinZh(-1);
    private void OnIncMinZhClick(object sender, RoutedEventArgs e) => AdjustMinZh(1);

    private void AdjustMinZh(int delta)
    {
        _coordinator.Settings.MinChineseCharsForAutoTranslate =
            Math.Clamp(_coordinator.Settings.MinChineseCharsForAutoTranslate + delta, 1, 10);
        MinZhValueText.Text = _coordinator.Settings.MinChineseCharsForAutoTranslate.ToString();
        _coordinator.SaveSettings();
    }

    private void OnDecMinEnClick(object sender, RoutedEventArgs e) => AdjustMinEn(-1);
    private void OnIncMinEnClick(object sender, RoutedEventArgs e) => AdjustMinEn(1);

    private void AdjustMinEn(int delta)
    {
        _coordinator.Settings.MinEnglishWordsForAutoPolish =
            Math.Clamp(_coordinator.Settings.MinEnglishWordsForAutoPolish + delta, 2, 12);
        MinEnValueText.Text = _coordinator.Settings.MinEnglishWordsForAutoPolish.ToString();
        _coordinator.SaveSettings();
    }

    // MARK: - Enabled Apps Checklist Handlers

    private void RebuildSupportedAppsChecklist()
    {
        var s = _coordinator.Settings;
        var runningProcs = GetRunningProcessNames();
        var items = new List<AppChecklistItem>();

        foreach (var app in AppSettings.SupportedApps)
        {
            var isRunning = app.ProcessNames.Any(p => runningProcs.Contains(AppSettings.NormalizeProcessName(p)));
            items.Add(new AppChecklistItem
            {
                BuiltinApp = app,
                DisplayName = app.DisplayName,
                Category = app.Category,
                ProcessLabel = app.ProcessDisplayLabel,
                IsEnabled = s.IsSupportedAppEnabled(app),
                IsRunning = isRunning
            });
        }

        foreach (var custom in s.CustomSupportedProcessNames)
        {
            var normalized = AppSettings.NormalizeProcessName(custom);
            items.Add(new AppChecklistItem
            {
                CustomProcessName = normalized,
                DisplayName = normalized,
                Category = "自定义",
                ProcessLabel = normalized,
                IsEnabled = s.IsProcessEnabledForAutoTrigger(normalized),
                IsRunning = runningProcs.Contains(normalized)
            });
        }

        SupportedAppsItemsControl.ItemsSource = items;
        var enabledCount = items.Count(i => i.IsEnabled);
        EnabledAppsCountText.Text = $"已勾选 {enabledCount} / {items.Count}";
    }

    private static HashSet<string> GetRunningProcessNames()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var proc in Process.GetProcesses())
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(proc.ProcessName))
                {
                    set.Add(AppSettings.NormalizeProcessName(proc.ProcessName));
                }
            }
            catch
            {
                // Ignore protected system processes
            }
            finally
            {
                proc.Dispose();
            }
        }
        return set;
    }

    private void OnSupportedAppCheckClick(object sender, RoutedEventArgs e)
    {
        if (_isLoading || sender is not System.Windows.Controls.CheckBox { Tag: AppChecklistItem item } cb)
        {
            return;
        }
        var isChecked = cb.IsChecked == true;
        if (item.BuiltinApp is not null)
        {
            _coordinator.Settings.SetSupportedAppEnabled(item.BuiltinApp, isChecked);
        }
        else if (!string.IsNullOrEmpty(item.CustomProcessName))
        {
            _coordinator.Settings.SetProcessEnabled(item.CustomProcessName, isChecked);
        }
        _coordinator.SaveSettings();
        RebuildSupportedAppsChecklist();
    }

    private void OnSelectAllAppsClick(object sender, RoutedEventArgs e)
    {
        foreach (var app in AppSettings.SupportedApps)
        {
            _coordinator.Settings.SetSupportedAppEnabled(app, true);
        }
        foreach (var custom in _coordinator.Settings.CustomSupportedProcessNames)
        {
            _coordinator.Settings.SetProcessEnabled(custom, true);
        }
        _coordinator.SaveSettings();
        RebuildSupportedAppsChecklist();
    }

    private void OnClearAllAppsClick(object sender, RoutedEventArgs e)
    {
        _coordinator.Settings.EnabledProcessNames.Clear();
        _coordinator.SaveSettings();
        RebuildSupportedAppsChecklist();
    }

    private void OnRefreshRunningStatusClick(object sender, RoutedEventArgs e)
    {
        RebuildSupportedAppsChecklist();
    }

    private void OnAddCustomAppClick(object sender, RoutedEventArgs e)
    {
        AddCustomAppEntry(NewCustomAppProcessBox.Text);
        NewCustomAppProcessBox.Text = string.Empty;
    }

    private void AddCustomAppEntry(string raw)
    {
        var normalized = AppSettings.NormalizeProcessName(raw);
        if (string.IsNullOrEmpty(normalized))
        {
            return;
        }
        _coordinator.Settings.AddCustomSupportedApp(normalized, enableImmediately: true);
        _coordinator.SaveSettings();
        RebuildSupportedAppsChecklist();
    }

    private void OnRemoveCustomAppClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: AppChecklistItem { CustomProcessName: string proc } })
        {
            _coordinator.Settings.RemoveCustomSupportedApp(proc);
            _coordinator.SaveSettings();
            RebuildSupportedAppsChecklist();
        }
    }

    private void OnShowRunningAppsClick(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var apps = new List<(string Display, string ProcessName)>();

        foreach (var proc in Process.GetProcesses())
        {
            try
            {
                if (proc.MainWindowHandle != IntPtr.Zero
                    && !string.IsNullOrWhiteSpace(proc.ProcessName)
                    && !string.Equals(proc.ProcessName, "ZMType", StringComparison.OrdinalIgnoreCase)
                    && seen.Add(proc.ProcessName))
                {
                    var title = string.IsNullOrWhiteSpace(proc.MainWindowTitle)
                        ? proc.ProcessName
                        : $"{proc.ProcessName} ({Truncate(proc.MainWindowTitle, 28)})";
                    apps.Add((title, proc.ProcessName));
                }
            }
            catch
            {
                // Access denied on protected system process
            }
            finally
            {
                proc.Dispose();
            }
        }

        apps.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.ProcessName, b.ProcessName));

        if (apps.Count == 0)
        {
            menu.Items.Add(new MenuItem { Header = "未发现其他窗口程序", IsEnabled = false });
        }
        else
        {
            foreach (var (display, procName) in apps)
            {
                var item = new MenuItem { Header = display };
                var captured = procName;
                item.Click += (_, _) => AddCustomAppEntry(captured);
                menu.Items.Add(item);
            }
        }

        menu.PlacementTarget = RunningAppsButton;
        menu.IsOpen = true;
    }

    // MARK: - Tab 4 Handlers

    private void OnContextFieldChanged(object sender, TextChangedEventArgs e)
    {
        if (_isLoading) return;
        _coordinator.Settings.GlobalGlossary = GlossaryBox.Text;
        _coordinator.Settings.UserProfileContext = UserContextBox.Text;
        _coordinator.SaveSettings();
    }

    private void OnLaunchAtLoginChanged(object sender, RoutedEventArgs e)
    {
        if (_isLoading) return;
        _coordinator.SetLaunchAtLogin(LaunchAtLoginCheckBox.IsChecked == true);
        LaunchAtLoginCheckBox.IsChecked = _coordinator.LaunchAtLogin;
    }

    private static string Truncate(string s, int max) =>
        s.Length <= max ? s : s[..max] + "…";
}
