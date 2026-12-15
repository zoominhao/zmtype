using System.Windows.Interop;
using ZMType.Core;

namespace ZMType.App.Services;

/// <summary>
/// Registers a system-wide Windows global hotkey using RegisterHotKey on a hidden message-only window.
/// </summary>
internal sealed class HotkeyManager : IDisposable
{
    private const int HotKeyId = 0x5A4D; // "ZM"

    private HwndSource? _hwndSource;
    private Action? _onTrigger;
    private bool _isRegistered;

    public bool IsRegistered => _isRegistered;
    public HotkeyPreset CurrentPreset { get; private set; } = HotkeyPreset.AltSpace;

    public bool Register(HotkeyPreset preset, Action onTrigger)
    {
        _onTrigger = onTrigger;
        CurrentPreset = preset;
        UnregisterHotKeyOnly();
        EnsureMessageWindow();

        if (_hwndSource is null)
        {
            return false;
        }

        _isRegistered = NativeMethods.RegisterHotKey(
            _hwndSource.Handle,
            HotKeyId,
            preset.Win32Modifiers(),
            preset.Win32VirtualKey());

        return _isRegistered;
    }

    public void Unregister()
    {
        UnregisterHotKeyOnly();
        if (_hwndSource is not null)
        {
            _hwndSource.RemoveHook(WndProc);
            _hwndSource.Dispose();
            _hwndSource = null;
        }
        _onTrigger = null;
    }

    private void UnregisterHotKeyOnly()
    {
        if (_isRegistered && _hwndSource is not null)
        {
            NativeMethods.UnregisterHotKey(_hwndSource.Handle, HotKeyId);
            _isRegistered = false;
        }
    }

    private void EnsureMessageWindow()
    {
        if (_hwndSource is not null)
        {
            return;
        }

        var parameters = new HwndSourceParameters("ZMTypeHotkeyMessageWindow")
        {
            Width = 0,
            Height = 0,
            WindowStyle = 0,
            ParentWindow = new IntPtr(-3) // HWND_MESSAGE
        };

        _hwndSource = new HwndSource(parameters);
        _hwndSource.AddHook(WndProc);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_HOTKEY && wParam.ToInt32() == HotKeyId)
        {
            handled = true;
            _onTrigger?.Invoke();
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        Unregister();
    }
}
