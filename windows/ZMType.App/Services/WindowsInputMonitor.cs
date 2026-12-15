using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using ZMType.Core;

namespace ZMType.App.Services;

internal enum KeyInterceptDecision
{
    AcceptSuggestion,
    DismissPanel,
    UserTypedWhilePanelVisible,
    PassThrough
}

/// <summary>
/// Monitors global keyboard typing, mouse clicks, and foreground/focus changes using Win32 hooks.
/// Handles pause debouncing for auto-trigger and Tab/Enter/Esc interception while the preview panel is visible.
/// </summary>
internal sealed class WindowsInputMonitor : IDisposable
{
    private static readonly HashSet<uint> PureModifierKeys =
    [
        NativeMethods.VK_SHIFT,
        NativeMethods.VK_LSHIFT,
        NativeMethods.VK_RSHIFT,
        NativeMethods.VK_CONTROL,
        NativeMethods.VK_LCONTROL,
        NativeMethods.VK_RCONTROL,
        NativeMethods.VK_MENU,
        NativeMethods.VK_LMENU,
        NativeMethods.VK_RMENU,
        NativeMethods.VK_LWIN,
        NativeMethods.VK_RWIN,
        NativeMethods.VK_CAPITAL
    ];

    private static readonly HashSet<uint> IgnoredPassiveKeyCodes =
    [
        NativeMethods.VK_RETURN,
        NativeMethods.VK_ESCAPE,
        NativeMethods.VK_LEFT,
        NativeMethods.VK_UP,
        NativeMethods.VK_RIGHT,
        NativeMethods.VK_DOWN,
        NativeMethods.VK_HOME,
        NativeMethods.VK_END,
        NativeMethods.VK_PRIOR,
        NativeMethods.VK_NEXT
    ];

    public Action? OnPauseTriggered { get; set; }
    public Action? OnUserActivityChanged { get; set; }
    public Action? OnForegroundAppChanged { get; set; }
    public Action? OnPotentialMessageSubmitOrSwitch { get; set; }
    public Action<KeyInterceptDecision>? OnPanelKeyDecision { get; set; }
    public Action? OnFallbackHotkeyTriggered { get; set; }
    public Action<int, int>? OnMouseSelectionEnded { get; set; }
    public Action? OnDismissSelectionBadge { get; set; }
    public Func<bool>? IsPanelVisible { get; set; }
    public Func<bool>? IsPanelVisibleAndReadyToAccept { get; set; }
    public Func<bool>? IsPanelReadOnly { get; set; }
    public Func<bool>? IsEditingAdvancedPrompt { get; set; }
    public Func<bool>? ShouldMonitorAutoTrigger { get; set; }
    public Func<bool>? ShouldMonitorSelectionTrigger { get; set; }
    public Func<double>? PauseDelayProvider { get; set; }
    public Func<int, int, bool>? IsPointInsidePanel { get; set; }
    public Func<int, int, bool>? IsPointInsideBadge { get; set; }
    public Func<bool>? UseFallbackHotkeyHook { get; set; }
    public Func<HotkeyPreset>? HotkeyPresetProvider { get; set; }

    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _debounceTimer;
    private readonly DispatcherTimer _selectionCheckTimer;
    private readonly int _ownProcessId = Environment.ProcessId;

    private NativeMethods.POINT _mouseDownPt;
    private bool _mouseDownTracking;
    private bool _mouseDownInsideOwnUi;
    private DateTime _lastClickUpAt = DateTime.MinValue;
    private NativeMethods.POINT _lastClickUpPt;
    private int _consecutiveClicks;
    private (int X, int Y) _pendingSelectionUpPt;

    private static readonly HashSet<string> IgnoredOverlayProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "TextInputHost",
        "ctfmon",
        "ChsIME",
        "SogouCloud",
        "SGTool",
        "WeType",
        "WeTypeService",
        "ShellExperienceHost"
    };

    private IntPtr _keyboardHook = IntPtr.Zero;
    private IntPtr _mouseHook = IntPtr.Zero;
    private IntPtr _foregroundEventHook = IntPtr.Zero;
    private IntPtr _lastForegroundHwnd = IntPtr.Zero;

    // Keep delegates rooted so GC never collects native callback thunks
    private NativeMethods.LowLevelHookProc? _keyboardProc;
    private NativeMethods.LowLevelHookProc? _mouseProc;
    private NativeMethods.WinEventDelegate? _winEventProc;

    private uint _lastConsumedKey;
    private DateTime _lastConsumedAt = DateTime.MinValue;

    public WindowsInputMonitor(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        _debounceTimer = new DispatcherTimer(DispatcherPriority.Normal, dispatcher);
        _debounceTimer.Tick += OnDebounceTick;
        _selectionCheckTimer = new DispatcherTimer(DispatcherPriority.Normal, dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(140)
        };
        _selectionCheckTimer.Tick += OnSelectionCheckTick;
    }

    public void Start()
    {
        Stop();

        using var curProcess = Process.GetCurrentProcess();
        using var curModule = curProcess.MainModule;
        var moduleHandle = NativeMethods.GetModuleHandle(curModule?.ModuleName);

        _keyboardProc = KeyboardHookCallback;
        _keyboardHook = NativeMethods.SetWindowsHookEx(
            NativeMethods.WH_KEYBOARD_LL,
            _keyboardProc,
            moduleHandle,
            0);

        _mouseProc = MouseHookCallback;
        _mouseHook = NativeMethods.SetWindowsHookEx(
            NativeMethods.WH_MOUSE_LL,
            _mouseProc,
            moduleHandle,
            0);

        _winEventProc = WinEventCallback;
        _foregroundEventHook = NativeMethods.SetWinEventHook(
            NativeMethods.EVENT_SYSTEM_FOREGROUND,
            NativeMethods.EVENT_SYSTEM_FOREGROUND,
            IntPtr.Zero,
            _winEventProc,
            0,
            0,
            NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS);

        _lastForegroundHwnd = NativeMethods.GetForegroundWindow();
        DiagnosticLog.Info($"InputMonitor started: kbHook={_keyboardHook != IntPtr.Zero}, mouseHook={_mouseHook != IntPtr.Zero}, fgHook={_foregroundEventHook != IntPtr.Zero}");
    }

    public void Stop()
    {
        CancelPendingPause();

        if (_keyboardHook != IntPtr.Zero)
        {
            NativeMethods.UnhookWindowsHookEx(_keyboardHook);
            _keyboardHook = IntPtr.Zero;
        }
        if (_mouseHook != IntPtr.Zero)
        {
            NativeMethods.UnhookWindowsHookEx(_mouseHook);
            _mouseHook = IntPtr.Zero;
        }
        if (_foregroundEventHook != IntPtr.Zero)
        {
            NativeMethods.UnhookWinEvent(_foregroundEventHook);
            _foregroundEventHook = IntPtr.Zero;
        }
    }

    public void CancelPendingPause()
    {
        if (_dispatcher.CheckAccess())
        {
            _debounceTimer.Stop();
            _selectionCheckTimer.Stop();
        }
        else
        {
            _dispatcher.BeginInvoke(() =>
            {
                _debounceTimer.Stop();
                _selectionCheckTimer.Stop();
            });
        }
    }

    private void OnSelectionCheckTick(object? sender, EventArgs e)
    {
        _selectionCheckTimer.Stop();
        OnMouseSelectionEnded?.Invoke(_pendingSelectionUpPt.X, _pendingSelectionUpPt.Y);
    }

    private void SchedulePauseCheck()
    {
        _debounceTimer.Stop();
        if (ShouldMonitorAutoTrigger?.Invoke() != true)
        {
            return;
        }

        var delaySec = Math.Max(0.35, PauseDelayProvider?.Invoke() ?? 1.0);
        _debounceTimer.Interval = TimeSpan.FromSeconds(delaySec);
        _debounceTimer.Start();
    }

    private void OnDebounceTick(object? sender, EventArgs e)
    {
        _debounceTimer.Stop();
        OnPauseTriggered?.Invoke();
    }

    private IntPtr KeyboardHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode < 0)
        {
            return NativeMethods.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
        }

        var msg = wParam.ToInt32();
        if (msg != NativeMethods.WM_KEYDOWN && msg != NativeMethods.WM_SYSKEYDOWN)
        {
            return NativeMethods.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
        }

        var info = Marshal.PtrToStructure<NativeMethods.KBDLLHOOKSTRUCT>(lParam);

        // Ignore synthetic keystrokes (such as our own Ctrl+C / Ctrl+V)
        if ((info.flags & (NativeMethods.LLKHF_INJECTED | NativeMethods.LLKHF_LOWER_IL_INJECTED)) != 0)
        {
            return NativeMethods.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
        }

        var vk = info.vkCode;
        var ctrlDown = NativeMethods.IsKeyDown(NativeMethods.VK_CONTROL);
        var altDown = NativeMethods.IsKeyDown(NativeMethods.VK_MENU);
        var shiftDown = NativeMethods.IsKeyDown(NativeMethods.VK_SHIFT);
        var winDown = NativeMethods.IsKeyDown(NativeMethods.VK_LWIN) || NativeMethods.IsKeyDown(NativeMethods.VK_RWIN);

        // Optional fallback hotkey interception if Win32 RegisterHotKey conflicted with another tool
        if (UseFallbackHotkeyHook?.Invoke() == true && MatchesPreset(vk, ctrlDown, altDown, shiftDown, winDown))
        {
            _dispatcher.BeginInvoke(() => OnFallbackHotkeyTriggered?.Invoke());
            return (IntPtr)1;
        }

        var decision = EvaluateKeyDown(vk, ctrlDown, altDown, shiftDown, winDown);
        switch (decision)
        {
            case KeyInterceptDecision.AcceptSuggestion:
            case KeyInterceptDecision.DismissPanel:
                _lastConsumedKey = vk;
                _lastConsumedAt = DateTime.UtcNow;
                _dispatcher.BeginInvoke(() => OnPanelKeyDecision?.Invoke(decision));
                return (IntPtr)1; // Consume key so Tab/Enter/Esc doesn't leak into the input box

            case KeyInterceptDecision.UserTypedWhilePanelVisible:
                _dispatcher.BeginInvoke(() =>
                {
                    OnPanelKeyDecision?.Invoke(KeyInterceptDecision.UserTypedWhilePanelVisible);
                    SchedulePauseCheck();
                });
                return NativeMethods.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);

            default:
                _dispatcher.BeginInvoke(() => HandlePassiveTypingKey(vk, ctrlDown, altDown, shiftDown, winDown));
                return NativeMethods.CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
        }
    }

    private IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            var msg = wParam.ToInt32();
            if (msg == NativeMethods.WM_LBUTTONDOWN
                || msg == NativeMethods.WM_RBUTTONDOWN
                || msg == NativeMethods.WM_MBUTTONDOWN)
            {
                var info = Marshal.PtrToStructure<NativeMethods.MSLLHOOKSTRUCT>(lParam);
                var insidePanel = IsPointInsidePanel?.Invoke(info.pt.X, info.pt.Y) == true;
                var insideBadge = IsPointInsideBadge?.Invoke(info.pt.X, info.pt.Y) == true;

                if (msg == NativeMethods.WM_LBUTTONDOWN)
                {
                    _mouseDownPt = info.pt;
                    _mouseDownInsideOwnUi = insidePanel || insideBadge;
                    _mouseDownTracking = !_mouseDownInsideOwnUi;
                }

                if (!insideBadge)
                {
                    _dispatcher.BeginInvoke(() => OnDismissSelectionBadge?.Invoke());
                }

                if (IsPanelVisible?.Invoke() == true && !insidePanel)
                {
                    _dispatcher.BeginInvoke(() =>
                    {
                        CancelPendingPause();
                        OnUserActivityChanged?.Invoke();
                    });
                }
            }
            else if (msg == NativeMethods.WM_LBUTTONUP)
            {
                var info = Marshal.PtrToStructure<NativeMethods.MSLLHOOKSTRUCT>(lParam);
                if (_mouseDownTracking && !_mouseDownInsideOwnUi)
                {
                    _mouseDownTracking = false;
                    var dx = info.pt.X - _mouseDownPt.X;
                    var dy = info.pt.Y - _mouseDownPt.Y;
                    var dragDistSq = (dx * dx) + (dy * dy);

                    var now = DateTime.UtcNow;
                    var nearLast = Math.Abs(info.pt.X - _lastClickUpPt.X) <= 8
                        && Math.Abs(info.pt.Y - _lastClickUpPt.Y) <= 8
                        && (now - _lastClickUpAt).TotalMilliseconds <= 450;

                    _consecutiveClicks = nearLast ? _consecutiveClicks + 1 : 1;
                    _lastClickUpAt = now;
                    _lastClickUpPt = info.pt;

                    var isDragSelection = dragDistSq >= 64; // >= 8px drag
                    var isMultiClickSelection = _consecutiveClicks >= 2;

                    // Any click inside the target app might be clicking "Send" or switching to another conversation/channel
                    _dispatcher.BeginInvoke(() => OnPotentialMessageSubmitOrSwitch?.Invoke());

                    if ((isDragSelection || isMultiClickSelection)
                        && ShouldMonitorSelectionTrigger?.Invoke() == true)
                    {
                        var upX = info.pt.X;
                        var upY = info.pt.Y;
                        _dispatcher.BeginInvoke(() =>
                        {
                            _pendingSelectionUpPt = (upX, upY);
                            _selectionCheckTimer.Stop();
                            _selectionCheckTimer.Start();
                        });
                    }
                }
                else
                {
                    _mouseDownTracking = false;
                }
            }
            else if (msg == NativeMethods.WM_MOUSEWHEEL)
            {
                _dispatcher.BeginInvoke(() => OnDismissSelectionBadge?.Invoke());
            }
        }
        return NativeMethods.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    private void WinEventCallback(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime)
    {
        if (hwnd == IntPtr.Zero || eventType != NativeMethods.EVENT_SYSTEM_FOREGROUND)
        {
            return;
        }

        NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == _ownProcessId)
        {
            return;
        }

        // Ignore transient IME candidate / Windows TextInputHost overlays so Chinese IME commits never kill the pause timer
        try
        {
            using var proc = Process.GetProcessById((int)pid);
            if (IgnoredOverlayProcesses.Contains(proc.ProcessName))
            {
                return;
            }
        }
        catch
        {
            // Ignore
        }

        if (hwnd == _lastForegroundHwnd)
        {
            return;
        }
        _lastForegroundHwnd = hwnd;

        _dispatcher.BeginInvoke(() =>
        {
            CancelPendingPause();
            OnForegroundAppChanged?.Invoke();
            OnUserActivityChanged?.Invoke();
        });
    }

    private KeyInterceptDecision EvaluateKeyDown(
        uint vk,
        bool ctrlDown,
        bool altDown,
        bool shiftDown,
        bool winDown)
    {
        if (IsPanelVisible?.Invoke() != true)
        {
            return KeyInterceptDecision.PassThrough;
        }

        // Ignore pure modifier presses so holding Ctrl/Alt/Shift doesn't dismiss the panel
        if (PureModifierKeys.Contains(vk))
        {
            return KeyInterceptDecision.PassThrough;
        }

        var hasModifiers = ctrlDown || altDown || winDown;

        // Escape dismisses panel
        if (vk == NativeMethods.VK_ESCAPE && !hasModifiers)
        {
            return KeyInterceptDecision.DismissPanel;
        }

        // When user is typing/pasting context inside the floating panel's Advanced prompt box,
        // pass all other keys straight through to the textbox without dismissing the popup.
        if (IsEditingAdvancedPrompt?.Invoke() == true)
        {
            return KeyInterceptDecision.PassThrough;
        }

        // In read-only selection translation mode, never intercept Tab or Enter;
        // let keys pass through and dismiss only if the user starts typing normally.
        if (IsPanelReadOnly?.Invoke() == true)
        {
            if (ctrlDown || altDown || winDown)
            {
                return KeyInterceptDecision.PassThrough;
            }
            return KeyInterceptDecision.UserTypedWhilePanelVisible;
        }

        // Guard against rapid key auto-repeat on Tab/Enter right after we accepted/dismissed
        var isRapidRepeat = vk == _lastConsumedKey && (DateTime.UtcNow - _lastConsumedAt).TotalMilliseconds < 250;

        // Tab or Enter without Shift/Ctrl/Alt/Win accepts suggestion if ready
        if (!isRapidRepeat && !hasModifiers && !shiftDown
            && (vk == NativeMethods.VK_TAB || vk == NativeMethods.VK_RETURN))
        {
            return IsPanelVisibleAndReadyToAccept?.Invoke() == true
                ? KeyInterceptDecision.AcceptSuggestion
                : KeyInterceptDecision.DismissPanel;
        }

        // System shortcuts (Ctrl+..., Win+...) shouldn't prematurely dismiss
        if (ctrlDown || winDown)
        {
            return KeyInterceptDecision.PassThrough;
        }

        return KeyInterceptDecision.UserTypedWhilePanelVisible;
    }

    private void HandlePassiveTypingKey(uint vk, bool ctrlDown, bool altDown, bool shiftDown, bool winDown)
    {
        OnDismissSelectionBadge?.Invoke();

        if (PureModifierKeys.Contains(vk))
        {
            return;
        }

        // Ignore Ctrl shortcuts except Ctrl+V (paste)
        if (ctrlDown && vk != NativeMethods.VK_V)
        {
            return;
        }
        if (altDown || winDown)
        {
            return;
        }

        // Plain Enter likely sent a chat message -> notify coordinator so any per-message pause checks if box cleared
        if (vk == NativeMethods.VK_RETURN && !shiftDown)
        {
            CancelPendingPause();
            OnPotentialMessageSubmitOrSwitch?.Invoke();
            return;
        }

        // Ignore Escape, Shift+Enter, and navigation keys
        if (IgnoredPassiveKeyCodes.Contains(vk))
        {
            CancelPendingPause();
            return;
        }

        SchedulePauseCheck();
    }

    private bool MatchesPreset(uint vk, bool ctrlDown, bool altDown, bool shiftDown, bool winDown)
    {
        if (winDown)
        {
            return false;
        }
        var preset = HotkeyPresetProvider?.Invoke() ?? HotkeyPreset.AltSpace;
        return preset switch
        {
            HotkeyPreset.AltSpace => vk == NativeMethods.VK_SPACE && altDown && !ctrlDown && !shiftDown,
            HotkeyPreset.CtrlShiftE => vk == HotkeyPresetExtensions.VkE && ctrlDown && shiftDown && !altDown,
            HotkeyPreset.CtrlAltSpace => vk == NativeMethods.VK_SPACE && ctrlDown && altDown && !shiftDown,
            HotkeyPreset.CtrlShiftJ => vk == HotkeyPresetExtensions.VkJ && ctrlDown && shiftDown && !altDown,
            _ => false
        };
    }

    public void Dispose()
    {
        Stop();
    }
}
