using System.ComponentModel;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using ZMType.App.Services;
using ZMType.Core;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;

namespace ZMType.App.Views;

public partial class FloatingPreviewWindow : Window
{
    private static readonly SolidColorBrush TranslateBadgeBrush = new(Color.FromRgb(0x25, 0x63, 0xEB));
    private static readonly SolidColorBrush PolishBadgeBrush = new(Color.FromRgb(0x7C, 0x3A, 0xED));
    private static readonly SolidColorBrush ActiveToneBgBrush = new(Color.FromRgb(0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush ActiveToneFgBrush = new(Color.FromRgb(0x0F, 0x17, 0x2A));
    private static readonly SolidColorBrush InactiveToneFgBrush = new(Color.FromRgb(0x64, 0x74, 0x8B));

    private readonly FloatingPanelState _state;
    private readonly Action _onAccept;
    private readonly Action _onDismiss;
    private readonly Action _onCopy;
    private readonly Action _onRegenerate;
    private readonly Action<WritingTone> _onSelectTone;
    private readonly Action _onOpenSettings;

    private IntPtr _hwnd = IntPtr.Zero;
    private Rect? _lastAnchorPhysicalRect;

    public FloatingPreviewWindow(
        FloatingPanelState state,
        Action onAccept,
        Action onDismiss,
        Action onCopy,
        Action onRegenerate,
        Action<WritingTone> onSelectTone,
        Action onOpenSettings)
    {
        InitializeComponent();
        _state = state;
        _onAccept = onAccept;
        _onDismiss = onDismiss;
        _onCopy = onCopy;
        _onRegenerate = onRegenerate;
        _onSelectTone = onSelectTone;
        _onOpenSettings = onOpenSettings;

        _state.PropertyChanged += OnStatePropertyChanged;
        SyncUiFromState();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var source = (HwndSource)PresentationSource.FromVisual(this);
        _hwnd = source.Handle;

        var exStyle = NativeMethods.GetWindowLongPtr(_hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
        exStyle |= NativeMethods.WS_EX_NOACTIVATE
            | NativeMethods.WS_EX_TOOLWINDOW
            | NativeMethods.WS_EX_TOPMOST;
        NativeMethods.SetWindowLongPtr(_hwnd, NativeMethods.GWL_EXSTYLE, new IntPtr(exStyle));

        source.AddHook(WndProc);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_MOUSEACTIVATE)
        {
            handled = true;
            return new IntPtr(NativeMethods.MA_NOACTIVATE);
        }
        return IntPtr.Zero;
    }

    public void ShowNear(Rect? anchorPhysicalRect)
    {
        _lastAnchorPhysicalRect = anchorPhysicalRect;
        SyncUiFromState();

        if (!IsVisible)
        {
            // Ensure HWND exists offscreen before moving into physical position without activation
            Left = -20000;
            Top = -20000;
            Show();
        }

        ResizeToFit(anchorPhysicalRect);
    }

    public void ResizeToFit(Rect? anchorPhysicalRect)
    {
        var anchor = anchorPhysicalRect ?? _lastAnchorPhysicalRect;
        _lastAnchorPhysicalRect = anchor;

        UpdateLayout();
        Measure(new System.Windows.Size(Width, double.PositiveInfinity));
        var measuredH = DesiredSize.Height > 0 ? DesiredSize.Height : ActualHeight;
        var panelDipWidth = Width;
        var panelDipHeight = Math.Clamp(measuredH > 0 ? measuredH : 150, 118, 360);

        var (physX, physY) = ComputePhysicalOrigin(panelDipWidth, panelDipHeight, anchor);
        DiagnosticLog.Info($"FloatingPreview position: phys=({physX},{physY}) dip=({panelDipWidth:0}x{panelDipHeight:0}) hwnd={_hwnd}");

        if (_hwnd != IntPtr.Zero)
        {
            NativeMethods.ShowWindow(_hwnd, NativeMethods.SW_SHOWNOACTIVATE);
            NativeMethods.SetWindowPos(
                _hwnd,
                NativeMethods.HWND_TOPMOST,
                physX,
                physY,
                0,
                0,
                NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
        }
        else
        {
            var (scaleX, scaleY) = NativeMethods.GetDpiScaleAtPoint(physX, physY);
            Left = physX / scaleX;
            Top = physY / scaleY;
        }
    }

    public void HidePanel()
    {
        if (IsVisible)
        {
            Hide();
        }
    }

    public bool ContainsPhysicalPoint(int physicalX, int physicalY)
    {
        if (!IsVisible || _hwnd == IntPtr.Zero)
        {
            return false;
        }
        if (NativeMethods.GetWindowRect(_hwnd, out var rect))
        {
            return physicalX >= rect.Left && physicalX <= rect.Right
                && physicalY >= rect.Top && physicalY <= rect.Bottom;
        }
        return false;
    }

    private static (int X, int Y) ComputePhysicalOrigin(double panelDipWidth, double panelDipHeight, Rect? anchorPhysical)
    {
        Rect anchor;
        if (anchorPhysical is Rect r)
        {
            anchor = r;
        }
        else if (NativeMethods.GetCursorPos(out var pt))
        {
            anchor = new Rect(pt.X, pt.Y, 12, 22);
        }
        else
        {
            anchor = new Rect(300, 300, 12, 22);
        }

        var refPt = new System.Drawing.Point((int)(anchor.Left + anchor.Width / 2), (int)(anchor.Top + anchor.Height / 2));
        var screen = System.Windows.Forms.Screen.FromPoint(refPt);
        var workArea = screen.WorkingArea;

        var (scaleX, scaleY) = NativeMethods.GetDpiScaleAtPoint(refPt.X, refPt.Y);
        var panelW = (int)Math.Round(panelDipWidth * scaleX);
        var panelH = (int)Math.Round(panelDipHeight * scaleY);
        var margin = (int)Math.Round(10 * scaleX);
        var gap = (int)Math.Round(6 * scaleY);

        // Subtract card shadow margin (12 DIP) so the visual card aligns cleanly with the caret
        var shadowPadX = (int)Math.Round(12 * scaleX);
        var shadowPadY = (int)Math.Round(12 * scaleY);

        var x = (int)Math.Round(anchor.Left) - shadowPadX;
        if (x + panelW > workArea.Right - margin)
        {
            x = workArea.Right - margin - panelW;
        }
        if (x < workArea.Left + margin)
        {
            x = workArea.Left + margin;
        }

        // Prefer right below the caret / input box; flip above if not enough space below
        var belowY = (int)Math.Round(anchor.Bottom) + gap - shadowPadY;
        var aboveY = (int)Math.Round(anchor.Top) - panelH - gap + shadowPadY;

        int y;
        if (belowY + panelH <= workArea.Bottom - margin)
        {
            y = belowY;
        }
        else if (aboveY >= workArea.Top + margin)
        {
            y = aboveY;
        }
        else
        {
            y = Math.Clamp(belowY, workArea.Top + margin, Math.Max(workArea.Top + margin, workArea.Bottom - margin - panelH));
        }

        return (x, y);
    }

    private void OnStatePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(SyncUiFromState);
            return;
        }
        SyncUiFromState();
    }

    private void SyncUiFromState()
    {
        // Task badge
        TaskBadgeText.Text = _state.TaskKind.BadgeLabel();
        TaskBadgeBorder.Background = _state.TaskKind == TextTaskKind.TranslateZhToEn
            ? TranslateBadgeBrush
            : PolishBadgeBrush;

        // Tone pills
        StyleTonePill(ToneCasualButton, _state.SelectedTone == WritingTone.Casual);
        StyleTonePill(ToneProfessionalButton, _state.SelectedTone == WritingTone.Professional);
        StyleTonePill(ToneConciseButton, _state.SelectedTone == WritingTone.Concise);

        // Latency
        if (_state.LatencyMs is int ms && !_state.IsStreaming)
        {
            LatencyText.Text = ms == 0 ? "缓存" : $"{ms}ms";
            LatencyText.Visibility = Visibility.Visible;
        }
        else
        {
            LatencyText.Visibility = Visibility.Collapsed;
        }

        // Error vs content
        if (!string.IsNullOrEmpty(_state.ErrorMessage))
        {
            ErrorPanel.Visibility = Visibility.Visible;
            ContentPanel.Visibility = Visibility.Collapsed;
            ErrorText.Text = _state.ErrorMessage;
            return;
        }

        ErrorPanel.Visibility = Visibility.Collapsed;
        ContentPanel.Visibility = Visibility.Visible;

        var waitingFirstToken = string.IsNullOrEmpty(_state.OutputText) && _state.IsStreaming;
        LoadingPanel.Visibility = waitingFirstToken ? Visibility.Visible : Visibility.Collapsed;
        LoadingText.Text = _state.TaskKind == TextTaskKind.TranslateZhToEn
            ? "正在翻译为英文…"
            : "正在润色英文…";

        OutputScrollViewer.Visibility = waitingFirstToken ? Visibility.Collapsed : Visibility.Visible;
        OutputTextBlock.Text = _state.OutputText;
        NoChangeHintText.Visibility = _state.IsNoChangeNeeded && !_state.IsStreaming
            ? Visibility.Visible
            : Visibility.Collapsed;

        StreamingSpinnerText.Visibility = _state.IsStreaming ? Visibility.Visible : Visibility.Collapsed;
        ActionButtonsPanel.Visibility = _state.IsStreaming ? Visibility.Collapsed : Visibility.Visible;
        CopyButton.IsEnabled = _state.CanAccept;
        ReplaceButton.IsEnabled = _state.CanAccept;
    }

    private static void StyleTonePill(System.Windows.Controls.Button btn, bool active)
    {
        btn.Background = active ? ActiveToneBgBrush : Brushes.Transparent;
        btn.Foreground = active ? ActiveToneFgBrush : InactiveToneFgBrush;
        btn.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
    }

    private void OnToneCasualClick(object sender, RoutedEventArgs e) => _onSelectTone(WritingTone.Casual);
    private void OnToneProfessionalClick(object sender, RoutedEventArgs e) => _onSelectTone(WritingTone.Professional);
    private void OnToneConciseClick(object sender, RoutedEventArgs e) => _onSelectTone(WritingTone.Concise);
    private void OnDismissClick(object sender, RoutedEventArgs e) => _onDismiss();
    private void OnRegenerateClick(object sender, RoutedEventArgs e) => _onRegenerate();
    private void OnCopyClick(object sender, RoutedEventArgs e) => _onCopy();
    private void OnAcceptClick(object sender, RoutedEventArgs e) => _onAccept();
    private void OnOpenSettingsClick(object sender, RoutedEventArgs e) => _onOpenSettings();
}
