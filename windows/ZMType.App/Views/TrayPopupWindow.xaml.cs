using System.Windows;
using System.Windows.Media;
using ZMType.App.Services;
using ZMType.Core;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;

namespace ZMType.App.Views;

public partial class TrayPopupWindow : Window
{
    private static readonly SolidColorBrush ActiveBg = new(Color.FromRgb(0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush ActiveFg = new(Color.FromRgb(0x0F, 0x17, 0x2A));
    private static readonly SolidColorBrush InactiveFg = new(Color.FromRgb(0x64, 0x74, 0x8B));

    private readonly AppCoordinator _coordinator;
    private readonly Action _onExit;

    public TrayPopupWindow(AppCoordinator coordinator, Action onExit)
    {
        InitializeComponent();
        _coordinator = coordinator;
        _onExit = onExit;
        RefreshState();
    }

    public void ShowNearTray()
    {
        RefreshState();

        NativeMethods.GetCursorPos(out var pt);
        var screen = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(pt.X, pt.Y));
        var workArea = screen.WorkingArea;
        var (scaleX, scaleY) = NativeMethods.GetDpiScaleAtPoint(pt.X, pt.Y);

        Left = -20000;
        Top = -20000;
        Show();
        UpdateLayout();

        var winW = (int)Math.Round(Width * scaleX);
        var winH = (int)Math.Round(ActualHeight * scaleY);
        var margin = (int)Math.Round(6 * scaleX);

        var physX = Math.Clamp(pt.X - winW / 2, workArea.Left + margin, workArea.Right - margin - winW);
        var physY = workArea.Bottom - winH - margin;
        if (physY < workArea.Top + margin)
        {
            physY = workArea.Top + margin;
        }

        Left = physX / scaleX;
        Top = physY / scaleY;
        Activate();
    }

    public void RefreshState()
    {
        var s = _coordinator.Settings;
        ActiveModelText.Text = s.ActiveModelLabel;
        MissingKeyBanner.Visibility = s.IsActiveEngineConfigured ? Visibility.Collapsed : Visibility.Visible;
        PausedMessageBanner.Visibility = _coordinator.IsCurrentMessagePaused ? Visibility.Visible : Visibility.Collapsed;

        var quoted = _coordinator.ActiveQuotedReplyContext;
        QuotedContextBanner.Visibility = !string.IsNullOrWhiteSpace(quoted) ? Visibility.Visible : Visibility.Collapsed;
        if (!string.IsNullOrWhiteSpace(quoted))
        {
            QuotedContextText.Text = PromptBuilder.Compact(quoted.Replace("\r\n", " ").Replace('\n', ' '), 44);
        }

        AutoTriggerCheckBox.IsChecked = s.AutoTriggerEnabled;
        PauseHintText.Text = $"普通 {s.PauseDelaySec:0.0} 秒 · 句末 {s.PeriodPauseDelaySec:0.0} 秒";
        EnabledAppsText.Text = s.EnabledAppsSummary;
        HotkeyText.Text = s.HotkeyPreset.ShortLabel();
        StatusText.Text = _coordinator.LastStatusMessage;

        StyleToneBtn(ToneCasualBtn, s.DefaultTone == WritingTone.Casual);
        StyleToneBtn(ToneProfessionalBtn, s.DefaultTone == WritingTone.Professional);
        StyleToneBtn(ToneConciseBtn, s.DefaultTone == WritingTone.Concise);
    }

    private static void StyleToneBtn(System.Windows.Controls.Button btn, bool active)
    {
        btn.Background = active ? ActiveBg : Brushes.Transparent;
        btn.Foreground = active ? ActiveFg : InactiveFg;
        btn.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
    }

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        if (IsVisible)
        {
            Hide();
        }
    }

    private void OnAutoTriggerChanged(object sender, RoutedEventArgs e)
    {
        _coordinator.Settings.AutoTriggerEnabled = AutoTriggerCheckBox.IsChecked == true;
        _coordinator.SaveSettings();
        RefreshState();
    }

    private void OnToneCasualClick(object sender, RoutedEventArgs e) => SetDefaultTone(WritingTone.Casual);
    private void OnToneProfessionalClick(object sender, RoutedEventArgs e) => SetDefaultTone(WritingTone.Professional);
    private void OnToneConciseClick(object sender, RoutedEventArgs e) => SetDefaultTone(WritingTone.Concise);

    private void SetDefaultTone(WritingTone tone)
    {
        _coordinator.Settings.DefaultTone = tone;
        _coordinator.SaveSettings();
        RefreshState();
    }

    private void OnResumePausedMessageClick(object sender, RoutedEventArgs e)
    {
        _coordinator.ResumeCurrentMessageAutoTranslate();
        RefreshState();
    }

    private void OnClearQuotedContextClick(object sender, RoutedEventArgs e)
    {
        _coordinator.ClearQuotedReplyContext();
        RefreshState();
    }

    private void OnOpenAppsSettingsClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        Hide();
        _coordinator.OpenSettingsWindow(selectAppsTab: true);
    }

    private void OnOpenSettingsClick(object sender, RoutedEventArgs e)
    {
        Hide();
        _coordinator.OpenSettingsWindow();
    }

    private void OnExitClick(object sender, RoutedEventArgs e)
    {
        Hide();
        _onExit();
    }
}
