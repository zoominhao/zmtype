using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using ZMType.Core;

namespace ZMType.App.Services;

internal enum InputCaptureMode
{
    UiaSelection,
    UiaFullField,
    ClipboardSelection,
    ClipboardAll
}

internal sealed record CapturedInput(
    string Text,
    InputCaptureMode Mode,
    AutomationElement? Element,
    IntPtr TargetHwnd,
    string? ProcessName,
    int ProcessId,
    Rect? AnchorPhysicalRect);

/// <summary>
/// Reads and replaces text in the focused Windows input box using UI Automation first,
/// with lossless clipboard save/restore fallback for custom/Web/Electron/WeChat editors.
/// Always skips password fields and respects the process blacklist for passive auto-trigger.
/// </summary>
internal sealed class WindowsTextAccessor
{
    public static WindowsTextAccessor Shared { get; } = new();

    private WindowsTextAccessor() { }

    /// <summary>
    /// Passive read using UI Automation only (never touches clipboard). Used for pause auto-trigger.
    /// </summary>
    public async Task<CapturedInput?> CapturePassiveFromUiaAsync(AppSettings settings)
    {
        var fgHwnd = NativeMethods.GetForegroundWindow();
        if (fgHwnd == IntPtr.Zero)
        {
            return null;
        }

        var threadId = NativeMethods.GetWindowThreadProcessId(fgHwnd, out var pidUint);
        var pid = (int)pidUint;
        if (pid == Environment.ProcessId)
        {
            return null;
        }

        var processName = TryGetProcessName(pid);
        if (settings.IsProcessBlacklisted(processName))
        {
            return null;
        }

        // Run UIA query on background thread with a generous timeout so Chromium/Electron UIA wake-up succeeds without freezing UI
        var captureTask = Task.Run(() => CapturePassiveInternal(fgHwnd, threadId, pid, processName));
        var completed = await Task.WhenAny(captureTask, Task.Delay(1200)).ConfigureAwait(false);
        if (completed != captureTask)
        {
            DiagnosticLog.Info($"CapturePassive timeout (>1200ms) for proc={processName}");
            return null;
        }
        return await captureTask.ConfigureAwait(false);
    }

    /// <summary>
    /// Manual hotkey read: tries UI Automation first, then safely falls back to lossless clipboard copy.
    /// </summary>
    public async Task<CapturedInput?> CaptureForManualTriggerAsync(AppSettings settings)
    {
        var fgHwnd = NativeMethods.GetForegroundWindow();
        if (fgHwnd == IntPtr.Zero)
        {
            return null;
        }

        var threadId = NativeMethods.GetWindowThreadProcessId(fgHwnd, out var pidUint);
        var pid = (int)pidUint;
        if (pid == Environment.ProcessId)
        {
            return null;
        }

        var processName = TryGetProcessName(pid);

        // Check UIA first (with timeout protection)
        var uiaTask = Task.Run(() => InspectFocusedElementForManual(fgHwnd, threadId, pid, processName));
        var uiaDone = await Task.WhenAny(uiaTask, Task.Delay(1200)).ConfigureAwait(false);
        var uiaResult = uiaDone == uiaTask
            ? await uiaTask.ConfigureAwait(false)
            : (IsPassword: false, Capture: (CapturedInput?)null, Focused: (AutomationElement?)null, Anchor: ComputeFallbackAnchorRect(fgHwnd, threadId));

        if (uiaResult.IsPassword)
        {
            return null;
        }

        if (uiaResult.Capture is not null)
        {
            return uiaResult.Capture;
        }

        // Wait until hotkey modifier keys (Alt/Ctrl/Shift) are released so Ctrl+C isn't mangled into Alt+Ctrl+C
        await WaitForModifiersReleaseAsync().ConfigureAwait(false);

        // Lossless clipboard fallback for Chrome / Slack / Notion / VS Code / WeChat etc.
        var saved = ClipboardBackup.Capture();
        try
        {
            // 1) Try Ctrl+C first (captures user selection if any)
            var beforeCopy = ClipboardBackup.GetSequenceNumber();
            SendCtrlKeyCombo(NativeMethods.VK_C);
            await Task.Delay(95).ConfigureAwait(false);

            if (ClipboardBackup.GetSequenceNumber() != beforeCopy)
            {
                var copied = ClipboardBackup.GetUnicodeText();
                if (!string.IsNullOrWhiteSpace(copied))
                {
                    return new CapturedInput(
                        Text: copied,
                        Mode: InputCaptureMode.ClipboardSelection,
                        Element: uiaResult.Focused,
                        TargetHwnd: fgHwnd,
                        ProcessName: processName,
                        ProcessId: pid,
                        AnchorPhysicalRect: uiaResult.Anchor);
                }
            }

            // 2) Nothing selected -> Ctrl+A then Ctrl+C to capture entire input box
            var beforeSelectAll = ClipboardBackup.GetSequenceNumber();
            SendCtrlKeyCombo(NativeMethods.VK_A);
            await Task.Delay(55).ConfigureAwait(false);
            SendCtrlKeyCombo(NativeMethods.VK_C);
            await Task.Delay(110).ConfigureAwait(false);

            if (ClipboardBackup.GetSequenceNumber() != beforeSelectAll)
            {
                var capturedAll = ClipboardBackup.GetUnicodeText();
                if (!string.IsNullOrWhiteSpace(capturedAll))
                {
                    return new CapturedInput(
                        Text: capturedAll,
                        Mode: InputCaptureMode.ClipboardAll,
                        Element: uiaResult.Focused,
                        TargetHwnd: fgHwnd,
                        ProcessName: processName,
                        ProcessId: pid,
                        AnchorPhysicalRect: uiaResult.Anchor);
                }
            }

            return null;
        }
        finally
        {
            ClipboardBackup.Restore(saved);
        }
    }

    /// <summary>
    /// Writes the translated/polished text back into the active input box.
    /// </summary>
    public async Task<bool> ReplaceTextAsync(
        string newText,
        CapturedInput capture,
        bool preferPaste)
    {
        // Ensure target window is foreground (normally already true because our floating window is WS_EX_NOACTIVATE)
        if (capture.TargetHwnd != IntPtr.Zero && NativeMethods.GetForegroundWindow() != capture.TargetHwnd)
        {
            NativeMethods.SetForegroundWindow(capture.TargetHwnd);
            await Task.Delay(70).ConfigureAwait(false);
        }

        // Try direct UI Automation ValuePattern replacement for native Win32/WPF full-field captures.
        // For Chromium/Electron apps (Chrome_WidgetWin_* such as Slack, Chrome, Notion, VS Code),
        // ValuePattern.SetValue can desync React/Quill internal state, so use lossless clipboard paste instead.
        var isChromiumWindow = IsChromiumHostWindow(capture.TargetHwnd);
        if (!preferPaste && !isChromiumWindow && capture.Mode == InputCaptureMode.UiaFullField && capture.Element is not null)
        {
            var directOk = await Task.Run(() => TrySetValueViaUia(capture.Element, newText)).ConfigureAwait(false);
            if (directOk)
            {
                return true;
            }
        }

        // Lossless clipboard paste fallback (preserves Ctrl+Z undo and works across Chrome/Slack/Notion/VS Code/WeChat)
        await WaitForModifiersReleaseAsync().ConfigureAwait(false);
        var saved = ClipboardBackup.Capture();
        try
        {
            if (!ClipboardBackup.SetUnicodeText(newText))
            {
                return false;
            }

            switch (capture.Mode)
            {
                case InputCaptureMode.UiaFullField:
                case InputCaptureMode.ClipboardAll:
                    SendCtrlKeyCombo(NativeMethods.VK_A);
                    await Task.Delay(55).ConfigureAwait(false);
                    SendCtrlKeyCombo(NativeMethods.VK_V);
                    break;

                case InputCaptureMode.UiaSelection:
                case InputCaptureMode.ClipboardSelection:
                    SendCtrlKeyCombo(NativeMethods.VK_V);
                    break;
            }

            // Wait for target app to finish reading clipboard before restoring original contents
            await Task.Delay(260).ConfigureAwait(false);
            return true;
        }
        finally
        {
            ClipboardBackup.Restore(saved);
        }
    }

    // MARK: - UI Automation Helpers

    private static CapturedInput? CapturePassiveInternal(
        IntPtr fgHwnd,
        uint threadId,
        int pid,
        string? processName)
    {
        try
        {
            var rawFocused = AutomationElement.FocusedElement;
            if (rawFocused is null)
            {
                DiagnosticLog.Info($"CapturePassive: FocusedElement=null proc={processName}");
                return null;
            }

            if (IsPasswordField(rawFocused, threadId))
            {
                DiagnosticLog.Info($"CapturePassive: skipped password field proc={processName}");
                return null;
            }

            var element = ResolveEditableElement(rawFocused);
            if (element is null)
            {
                DiagnosticLog.Info($"CapturePassive: non-editable focused type={rawFocused.Current.ControlType.ProgrammaticName} name='{rawFocused.Current.Name}' proc={processName}");
                return null;
            }

            if (IsPasswordField(element, threadId))
            {
                DiagnosticLog.Info($"CapturePassive: skipped parent password field proc={processName}");
                return null;
            }

            var anchor = ComputeAnchorPhysicalRect(element, fgHwnd, threadId);

            // 1) Try selected text via TextPattern
            if (TryReadSelectedText(element, out var selectedText) && !string.IsNullOrWhiteSpace(selectedText))
            {
                DiagnosticLog.Info($"CapturePassive: UiaSelection len={selectedText.Length} proc={processName}");
                return new CapturedInput(
                    Text: selectedText,
                    Mode: InputCaptureMode.UiaSelection,
                    Element: element,
                    TargetHwnd: fgHwnd,
                    ProcessName: processName,
                    ProcessId: pid,
                    AnchorPhysicalRect: anchor);
            }

            // 2) Try full text via ValuePattern or TextPattern
            if (TryReadFullText(element, TextClassifier.MaxAutoTextLength + 1, out var fullText)
                && !string.IsNullOrWhiteSpace(fullText))
            {
                DiagnosticLog.Info($"CapturePassive: UiaFullField len={fullText.Length} proc={processName} anchor={anchor}");
                return new CapturedInput(
                    Text: fullText,
                    Mode: InputCaptureMode.UiaFullField,
                    Element: element,
                    TargetHwnd: fgHwnd,
                    ProcessName: processName,
                    ProcessId: pid,
                    AnchorPhysicalRect: anchor);
            }

            DiagnosticLog.Info($"CapturePassive: empty text in editable type={element.Current.ControlType.ProgrammaticName} proc={processName}");
        }
        catch (Exception ex)
        {
            DiagnosticLog.Info($"CapturePassive exception proc={processName}: {ex.GetType().Name}: {ex.Message}");
        }

        return null;
    }

    private static (bool IsPassword, CapturedInput? Capture, AutomationElement? Focused, Rect? Anchor)
        InspectFocusedElementForManual(
            IntPtr fgHwnd,
            uint threadId,
            int pid,
            string? processName)
    {
        try
        {
            var rawFocused = AutomationElement.FocusedElement;
            if (rawFocused is not null && IsPasswordField(rawFocused, threadId))
            {
                return (true, null, rawFocused, null);
            }

            var element = rawFocused is not null ? (ResolveEditableElement(rawFocused) ?? rawFocused) : null;
            if (element is not null && IsPasswordField(element, threadId))
            {
                return (true, null, element, null);
            }

            var anchor = ComputeAnchorPhysicalRect(element, fgHwnd, threadId);
            if (element is null)
            {
                return (false, null, null, anchor);
            }

            // 1) Try UIA selection first
            if (TryReadSelectedText(element, out var selectedText) && !string.IsNullOrWhiteSpace(selectedText))
            {
                var capture = new CapturedInput(
                    Text: selectedText,
                    Mode: InputCaptureMode.UiaSelection,
                    Element: element,
                    TargetHwnd: fgHwnd,
                    ProcessName: processName,
                    ProcessId: pid,
                    AnchorPhysicalRect: anchor);
                return (false, capture, element, anchor);
            }

            // 2) Try UIA full field if editable
            if (IsEditableTextElement(element)
                && TryReadFullText(element, TextClassifier.MaxManualTextLength + 1, out var fullText)
                && !string.IsNullOrWhiteSpace(fullText))
            {
                var capture = new CapturedInput(
                    Text: fullText,
                    Mode: InputCaptureMode.UiaFullField,
                    Element: element,
                    TargetHwnd: fgHwnd,
                    ProcessName: processName,
                    ProcessId: pid,
                    AnchorPhysicalRect: anchor);
                return (false, capture, element, anchor);
            }

            return (false, null, element, anchor);
        }
        catch
        {
            return (false, null, null, ComputeFallbackAnchorRect(fgHwnd, threadId));
        }
    }

    /// <summary>
    /// Walks up a few levels in the UIA tree when Chromium/Electron focuses a child text/paragraph node
    /// inside an editable textbox or contenteditable container.
    /// </summary>
    private static AutomationElement? ResolveEditableElement(AutomationElement focused)
    {
        var current = focused;
        for (var depth = 0; depth < 5 && current is not null; depth++)
        {
            if (IsEditableTextElement(current))
            {
                return current;
            }
            try
            {
                current = TreeWalker.ControlViewWalker.GetParent(current);
                if (current is null || current.Current.ControlType == ControlType.Window)
                {
                    break;
                }
            }
            catch
            {
                break;
            }
        }
        return null;
    }

    private static bool IsPasswordField(AutomationElement element, uint threadId)
    {
        try
        {
            if (element.Current.IsPassword)
            {
                return true;
            }

            var hwndVal = element.Current.NativeWindowHandle;
            if (hwndVal != 0 && IsWin32PasswordHwnd(new IntPtr(hwndVal)))
            {
                return true;
            }
        }
        catch
        {
            // Ignore transient UIA failures
        }

        var gui = new NativeMethods.GUITHREADINFO { cbSize = Marshal.SizeOf<NativeMethods.GUITHREADINFO>() };
        if (NativeMethods.GetGUIThreadInfo(threadId, ref gui) && gui.hwndFocus != IntPtr.Zero)
        {
            if (IsWin32PasswordHwnd(gui.hwndFocus))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsWin32PasswordHwnd(IntPtr hwnd)
    {
        var className = GetWindowClassName(hwnd);
        var isClassicEdit = className.Contains("Edit", StringComparison.OrdinalIgnoreCase);
        if (!isClassicEdit)
        {
            return false;
        }
        var style = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_STYLE).ToInt64();
        if ((style & NativeMethods.ES_PASSWORD) != 0)
        {
            return true;
        }
        var pwdChar = NativeMethods.SendMessage(hwnd, NativeMethods.EM_GETPASSWORDCHAR, IntPtr.Zero, IntPtr.Zero);
        return pwdChar != IntPtr.Zero;
    }

    private static bool IsChromiumHostWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        var className = GetWindowClassName(hwnd);
        return className.StartsWith("Chrome_WidgetWin", StringComparison.OrdinalIgnoreCase);
    }

    private static string GetWindowClassName(IntPtr hwnd)
    {
        var sb = new System.Text.StringBuilder(128);
        var len = NativeMethods.GetClassName(hwnd, sb, sb.Capacity);
        return len > 0 ? sb.ToString(0, len) : string.Empty;
    }

    private static bool IsEditableTextElement(AutomationElement element)
    {
        try
        {
            if (!element.Current.IsEnabled)
            {
                return false;
            }

            var controlType = element.Current.ControlType;
            var hasValuePattern = element.TryGetCurrentPattern(ValuePattern.Pattern, out var vpObj);
            if (hasValuePattern && vpObj is ValuePattern vp && vp.Current.IsReadOnly)
            {
                return false;
            }

            if (controlType == ControlType.Edit || controlType == ControlType.ComboBox)
            {
                return true;
            }

            if (controlType == ControlType.Document)
            {
                if (element.TryGetCurrentPattern(TextPattern.Pattern, out var tpObj) && tpObj is TextPattern tp)
                {
                    var isReadOnlyAttr = tp.DocumentRange.GetAttributeValue(TextPattern.IsReadOnlyAttribute);
                    if (isReadOnlyAttr is bool isRo)
                    {
                        return !isRo;
                    }
                }
                return hasValuePattern;
            }

            // Custom web/Electron contenteditable elements that expose writable ValuePattern
            if (hasValuePattern && vpObj is ValuePattern writableVp && !writableVp.Current.IsReadOnly)
            {
                return true;
            }
        }
        catch
        {
            // Ignore
        }

        return false;
    }

    private static bool TryReadSelectedText(AutomationElement element, out string selected)
    {
        selected = string.Empty;
        try
        {
            if (element.TryGetCurrentPattern(TextPattern.Pattern, out var obj) && obj is TextPattern tp)
            {
                var ranges = tp.GetSelection();
                if (ranges is { Length: > 0 })
                {
                    var text = ranges[0].GetText(TextClassifier.MaxManualTextLength + 1);
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        selected = text;
                        return true;
                    }
                }
            }
        }
        catch
        {
            // Ignore
        }
        return false;
    }

    private static bool TryReadFullText(AutomationElement element, int maxLength, out string text)
    {
        text = string.Empty;
        try
        {
            if (element.TryGetCurrentPattern(ValuePattern.Pattern, out var vpObj) && vpObj is ValuePattern vp)
            {
                // When ValuePattern is supported, trust it directly so empty boxes don't read placeholder text from TextPattern
                var val = vp.Current.Value;
                if (!string.IsNullOrEmpty(val))
                {
                    text = val;
                    return true;
                }
                return false;
            }

            if (element.TryGetCurrentPattern(TextPattern.Pattern, out var tpObj) && tpObj is TextPattern tp)
            {
                var docText = tp.DocumentRange.GetText(maxLength);
                if (!string.IsNullOrEmpty(docText))
                {
                    text = docText;
                    return true;
                }
            }
        }
        catch
        {
            // Ignore
        }
        return false;
    }

    private static bool TrySetValueViaUia(AutomationElement element, string newText)
    {
        try
        {
            if (element.TryGetCurrentPattern(ValuePattern.Pattern, out var vpObj)
                && vpObj is ValuePattern vp
                && !vp.Current.IsReadOnly)
            {
                vp.SetValue(newText);
                var verify = vp.Current.Value;
                if (TextClassifier.IsPracticallyEqual(verify, newText))
                {
                    // Place caret at end if TextPattern allows
                    try
                    {
                        if (element.TryGetCurrentPattern(TextPattern.Pattern, out var tpObj) && tpObj is TextPattern tp)
                        {
                            var endRange = tp.DocumentRange.Clone();
                            endRange.MoveEndpointByRange(TextPatternRangeEndpoint.Start, endRange, TextPatternRangeEndpoint.End);
                            endRange.Select();
                        }
                    }
                    catch
                    {
                        // Optional caret move
                    }
                    return true;
                }
            }
        }
        catch
        {
            // Fallback to clipboard paste
        }
        return false;
    }

    private static Rect? ComputeAnchorPhysicalRect(AutomationElement? element, IntPtr fgHwnd, uint threadId)
    {
        if (element is not null)
        {
            // 1) Exact caret / selection bounding rect via UIA TextPattern
            try
            {
                if (element.TryGetCurrentPattern(TextPattern.Pattern, out var tpObj) && tpObj is TextPattern tp)
                {
                    var selection = tp.GetSelection();
                    if (selection is { Length: > 0 })
                    {
                        var rects = selection[0].GetBoundingRectangles();
                        if (rects is { Length: > 0 } && IsValidRect(rects[0]))
                        {
                            return rects[0];
                        }

                        // Collapsed caret in Chromium/WinUI often needs expanding by 1 character to yield coordinates
                        var clone = selection[0].Clone();
                        clone.ExpandToEnclosingUnit(TextUnit.Character);
                        var expandedRects = clone.GetBoundingRectangles();
                        if (expandedRects is { Length: > 0 } && IsValidRect(expandedRects[0]))
                        {
                            return expandedRects[0];
                        }
                    }
                }
            }
            catch
            {
                // Try next strategy
            }
        }

        // 2) Classic Win32 caret rect via GetGUIThreadInfo
        var caretRect = TryGetWin32CaretRect(threadId);
        if (caretRect.HasValue)
        {
            return caretRect;
        }

        // 3) UIA element bounding rectangle
        if (element is not null)
        {
            try
            {
                var bounding = element.Current.BoundingRectangle;
                if (IsValidRect(bounding) && bounding.Width > 10 && bounding.Height > 10)
                {
                    return bounding;
                }
            }
            catch
            {
                // Try fallback
            }
        }

        return ComputeFallbackAnchorRect(fgHwnd, threadId);
    }

    private static Rect? ComputeFallbackAnchorRect(IntPtr fgHwnd, uint threadId)
    {
        var caretRect = TryGetWin32CaretRect(threadId);
        if (caretRect.HasValue)
        {
            return caretRect;
        }

        if (NativeMethods.GetCursorPos(out var pt))
        {
            return new Rect(pt.X, pt.Y, 12, 22);
        }

        if (fgHwnd != IntPtr.Zero && NativeMethods.GetWindowRect(fgHwnd, out var winRect) && winRect.Width > 0)
        {
            return new Rect(winRect.Left + 40, winRect.Top + 80, 12, 22);
        }

        return null;
    }

    private static Rect? TryGetWin32CaretRect(uint threadId)
    {
        var gui = new NativeMethods.GUITHREADINFO { cbSize = Marshal.SizeOf<NativeMethods.GUITHREADINFO>() };
        if (NativeMethods.GetGUIThreadInfo(threadId, ref gui) && gui.hwndCaret != IntPtr.Zero)
        {
            var topLeft = new NativeMethods.POINT { X = gui.rcCaret.Left, Y = gui.rcCaret.Top };
            var bottomRight = new NativeMethods.POINT { X = gui.rcCaret.Right, Y = gui.rcCaret.Bottom };
            if (NativeMethods.ClientToScreen(gui.hwndCaret, ref topLeft)
                && NativeMethods.ClientToScreen(gui.hwndCaret, ref bottomRight))
            {
                var w = Math.Max(2, bottomRight.X - topLeft.X);
                var h = Math.Max(16, bottomRight.Y - topLeft.Y);
                if (h < 200)
                {
                    return new Rect(topLeft.X, topLeft.Y, w, h);
                }
            }
        }
        return null;
    }

    private static bool IsValidRect(Rect r) =>
        !r.IsEmpty
        && double.IsFinite(r.X)
        && double.IsFinite(r.Y)
        && double.IsFinite(r.Width)
        && double.IsFinite(r.Height)
        && (r.Width > 0 || r.Height > 0);

    private static string? TryGetProcessName(int pid)
    {
        try
        {
            using var proc = Process.GetProcessById(pid);
            return proc.ProcessName;
        }
        catch
        {
            return null;
        }
    }

    private static async Task WaitForModifiersReleaseAsync()
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(220);
        while (DateTime.UtcNow < deadline)
        {
            var altDown = NativeMethods.IsKeyDown(NativeMethods.VK_MENU);
            var shiftDown = NativeMethods.IsKeyDown(NativeMethods.VK_SHIFT);
            var ctrlDown = NativeMethods.IsKeyDown(NativeMethods.VK_CONTROL);
            if (!altDown && !shiftDown && !ctrlDown)
            {
                return;
            }
            await Task.Delay(15).ConfigureAwait(false);
        }

        // Release stuck virtual modifiers gently if user is still holding Alt from Alt+Space
        var releases = new List<NativeMethods.INPUT>();
        if (NativeMethods.IsKeyDown(NativeMethods.VK_LMENU)) releases.Add(MakeKeyInput(NativeMethods.VK_LMENU, keyUp: true));
        if (NativeMethods.IsKeyDown(NativeMethods.VK_RMENU)) releases.Add(MakeKeyInput(NativeMethods.VK_RMENU, keyUp: true));
        if (NativeMethods.IsKeyDown(NativeMethods.VK_LSHIFT)) releases.Add(MakeKeyInput(NativeMethods.VK_LSHIFT, keyUp: true));
        if (NativeMethods.IsKeyDown(NativeMethods.VK_RSHIFT)) releases.Add(MakeKeyInput(NativeMethods.VK_RSHIFT, keyUp: true));
        if (releases.Count > 0)
        {
            NativeMethods.SendInput((uint)releases.Count, releases.ToArray(), Marshal.SizeOf<NativeMethods.INPUT>());
            await Task.Delay(20).ConfigureAwait(false);
        }
    }

    private static void SendCtrlKeyCombo(ushort vk)
    {
        var inputs = new[]
        {
            MakeKeyInput(NativeMethods.VK_CONTROL, keyUp: false),
            MakeKeyInput(vk, keyUp: false),
            MakeKeyInput(vk, keyUp: true),
            MakeKeyInput(NativeMethods.VK_CONTROL, keyUp: true)
        };
        NativeMethods.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<NativeMethods.INPUT>());
    }

    private static NativeMethods.INPUT MakeKeyInput(ushort vk, bool keyUp) => new()
    {
        type = NativeMethods.INPUT_KEYBOARD,
        U = new NativeMethods.InputUnion
        {
            ki = new NativeMethods.KEYBDINPUT
            {
                wVk = vk,
                wScan = 0,
                dwFlags = keyUp ? NativeMethods.KEYEVENTF_KEYUP : 0,
                time = 0,
                dwExtraInfo = UIntPtr.Zero
            }
        }
    };
}
