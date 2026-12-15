using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using ZMType.App.Services;

namespace ZMType.App.Views;

public partial class SelectionBadgeWindow : Window
{
    private readonly Action _onClick;
    private readonly DispatcherTimer _autoHideTimer;
    private IntPtr _hwnd = IntPtr.Zero;

    public SelectionBadgeWindow(Action onClick)
    {
        InitializeComponent();
        _onClick = onClick;
        _autoHideTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(3.5)
        };
        _autoHideTimer.Tick += (_, _) => HideBadge();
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

    public void ShowNearPhysicalPoint(int physicalX, int physicalY)
    {
        if (!IsVisible)
        {
            Left = -20000;
            Top = -20000;
            Show();
        }

        var screen = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(physicalX, physicalY));
        var workArea = screen.WorkingArea;
        var (scaleX, scaleY) = NativeMethods.GetDpiScaleAtPoint(physicalX, physicalY);
        var badgeW = (int)Math.Round(Width * scaleX);
        var badgeH = (int)Math.Round(Height * scaleY);
        var offsetX = (int)Math.Round(8 * scaleX);
        var offsetY = (int)Math.Round(10 * scaleY);

        var x = physicalX + offsetX;
        var y = physicalY + offsetY;
        if (x + badgeW > workArea.Right - 6) x = physicalX - badgeW - offsetX;
        if (y + badgeH > workArea.Bottom - 6) y = physicalY - badgeH - offsetY;
        x = Math.Clamp(x, workArea.Left + 4, Math.Max(workArea.Left + 4, workArea.Right - badgeW - 4));
        y = Math.Clamp(y, workArea.Top + 4, Math.Max(workArea.Top + 4, workArea.Bottom - badgeH - 4));

        if (_hwnd != IntPtr.Zero)
        {
            NativeMethods.ShowWindow(_hwnd, NativeMethods.SW_SHOWNOACTIVATE);
            NativeMethods.SetWindowPos(
                _hwnd,
                NativeMethods.HWND_TOPMOST,
                x,
                y,
                0,
                0,
                NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
        }
        else
        {
            Left = x / scaleX;
            Top = y / scaleY;
        }

        _autoHideTimer.Stop();
        _autoHideTimer.Start();
    }

    public void HideBadge()
    {
        _autoHideTimer.Stop();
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

    private void OnWindowMouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _autoHideTimer.Stop();
    }

    private void OnWindowMouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (IsVisible)
        {
            _autoHideTimer.Start();
        }
    }

    private void OnBadgeClick(object sender, RoutedEventArgs e)
    {
        HideBadge();
        _onClick();
    }
}
