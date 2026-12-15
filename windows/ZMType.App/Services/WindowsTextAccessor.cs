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
    Rect? AnchorPhysicalRect,
    bool IsReadOnly = false,
    string WindowTitle = "",
    string ElementSignature = "");

internal sealed record FocusedInputSnapshot(
    IntPtr TargetHwnd,
    string WindowTitle,
    string ElementSignature,
    bool IsEmpty);

/// <summary>
/// Reads and replaces text in the focused Windows input box using UI Automation first,
/// with lossless clipboard save/restore fallback for custom/Web/Electron/WeChat editors.
/// Always skips password fields and only auto-triggers in user-enabled apps.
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
        if (!settings.IsProcessEnabledForAutoTrigger(processName))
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
    /// Lightweight snapshot of the current foreground input box to detect whether a paused message
    /// was sent/cleared or the user switched to another conversation/tab/window.
    /// </summary>
    public async Task<FocusedInputSnapshot?> InspectCurrentInputStateAsync()
    {
        var fgHwnd = NativeMethods.GetForegroundWindow();
        if (fgHwnd == IntPtr.Zero)
        {
            return null;
        }

        NativeMethods.GetWindowThreadProcessId(fgHwnd, out var pidUint);
        if ((int)pidUint == Environment.ProcessId)
        {
            return null;
        }

        var winTitle = GetWindowTitle(fgHwnd);
        var task = Task.Run(() =>
        {
            try
            {
                var rawFocused = AutomationElement.FocusedElement;
                var editable = rawFocused is not null ? ResolveEditableElement(rawFocused) : null;
                var sig = BuildElementSignature(editable ?? rawFocused);
                var isEmpty = false;
                if (editable is not null)
                {
                    isEmpty = !TryReadFullText(editable, 32, out var txt) || string.IsNullOrWhiteSpace(txt);
                }
                return new FocusedInputSnapshot(fgHwnd, winTitle, sig, isEmpty);
            }
            catch
            {
                return new FocusedInputSnapshot(fgHwnd, winTitle, string.Empty, false);
            }
        });

        var done = await Task.WhenAny(task, Task.Delay(500)).ConfigureAwait(false);
        return done == task ? await task.ConfigureAwait(false) : new FocusedInputSnapshot(fgHwnd, winTitle, string.Empty, false);
    }

    /// <summary>
    /// Passive read-only selection capture using UI Automation only (never touches clipboard).
    /// Used after mouse drag / double-click selection for MiniIcon or DirectPopup translation.
    /// </summary>
    public async Task<CapturedInput?> CapturePassiveSelectionFromUiaAsync(
        AppSettings settings,
        int mouseX,
        int mouseY)
    {
        if (settings.SelectionTriggerMode == SelectionTranslateTriggerMode.HotkeyOnly)
        {
            return null;
        }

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
        if (settings.SelectionOnlyInEnabledApps && !settings.IsProcessEnabledForAutoTrigger(processName))
        {
            return null;
        }

        var task = Task.Run(() => CapturePassiveSelectionInternal(fgHwnd, threadId, pid, processName, mouseX, mouseY));
        var completed = await Task.WhenAny(task, Task.Delay(900)).ConfigureAwait(false);
        return completed == task ? await task.ConfigureAwait(false) : null;
    }

    /// <summary>
    /// Manual hotkey read: tries UI Automation first, then safely falls back to lossless clipboard copy.
    /// Automatically detects editable write-mode vs read-only selection mode.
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
            : (IsPassword: false, IsEditable: true, Capture: (CapturedInput?)null, Focused: (AutomationElement?)null, Anchor: ComputeFallbackAnchorRect(fgHwnd, threadId));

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

        // Lossless clipboard fallback for Chrome / Slack / Notion / VS Code / WeChat / PDF etc.
        var saved = ClipboardBackup.Capture();
        try
        {
            // 1) Try Ctrl+C first (captures user selection in both editable and read-only views)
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
                        AnchorPhysicalRect: uiaResult.Anchor,
                        IsReadOnly: !uiaResult.IsEditable);
                }
            }

            // Never send Ctrl+A in a read-only view (would select the entire webpage or chat window!)
            if (!uiaResult.IsEditable)
            {
                return null;
            }

            // 2) Editable field with nothing selected -> Ctrl+A then Ctrl+C to capture entire input box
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
                        AnchorPhysicalRect: uiaResult.Anchor,
                        IsReadOnly: false);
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
        // Ensure target window is foreground (needed when user expanded Advanced prompt inside our floating popup)
        if (capture.TargetHwnd != IntPtr.Zero && NativeMethods.GetForegroundWindow() != capture.TargetHwnd)
        {
            NativeMethods.SetForegroundWindow(capture.TargetHwnd);
            await Task.Delay(110).ConfigureAwait(false);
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
            var winTitle = GetWindowTitle(fgHwnd);
            var elemSig = BuildElementSignature(element);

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
                    AnchorPhysicalRect: anchor,
                    IsReadOnly: false,
                    WindowTitle: winTitle,
                    ElementSignature: elemSig);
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
                    AnchorPhysicalRect: anchor,
                    IsReadOnly: false,
                    WindowTitle: winTitle,
                    ElementSignature: elemSig);
            }

            DiagnosticLog.Info($"CapturePassive: empty text in editable type={element.Current.ControlType.ProgrammaticName} proc={processName}");
        }
        catch (Exception ex)
        {
            DiagnosticLog.Info($"CapturePassive exception proc={processName}: {ex.GetType().Name}: {ex.Message}");
        }

        return null;
    }

    private static CapturedInput? CapturePassiveSelectionInternal(
        IntPtr fgHwnd,
        uint threadId,
        int pid,
        string? processName,
        int mouseX,
        int mouseY)
    {
        try
        {
            AutomationElement? pointElement = null;
            try
            {
                pointElement = AutomationElement.FromPoint(new System.Windows.Point(mouseX, mouseY));
            }
            catch
            {
                // Ignore transient FromPoint errors
            }

            if (pointElement is not null)
            {
                if (IsPasswordField(pointElement, threadId))
                {
                    return null;
                }
                // If user is selecting text inside an editable input box, do not show read-only selection badge
                if (ResolveEditableElement(pointElement) is not null)
                {
                    return null;
                }
            }

            if (TryReadSelectionWalkingAncestors(pointElement, out var selText, out var selRect, out var selOwner))
            {
                var anchor = selRect ?? new Rect(mouseX, mouseY, 12, 22);
                DiagnosticLog.Info($"CapturePassiveSelection: hit via FromPoint len={selText.Length} proc={processName}");
                return new CapturedInput(
                    Text: selText,
                    Mode: InputCaptureMode.UiaSelection,
                    Element: selOwner,
                    TargetHwnd: fgHwnd,
                    ProcessName: processName,
                    ProcessId: pid,
                    AnchorPhysicalRect: anchor,
                    IsReadOnly: true);
            }

            // Fallback: check FocusedElement and its TextPattern ancestors (e.g. Chromium/Electron Document)
            AutomationElement? focused = null;
            try
            {
                focused = AutomationElement.FocusedElement;
            }
            catch
            {
                // Ignore
            }

            if (focused is not null)
            {
                if (IsPasswordField(focused, threadId))
                {
                    return null;
                }
                if (ResolveEditableElement(focused) is not null)
                {
                    return null;
                }
                if (TryReadSelectionWalkingAncestors(focused, out selText, out selRect, out selOwner))
                {
                    var anchor = selRect ?? new Rect(mouseX, mouseY, 12, 22);
                    DiagnosticLog.Info($"CapturePassiveSelection: hit via FocusedElement len={selText.Length} proc={processName}");
                    return new CapturedInput(
                        Text: selText,
                        Mode: InputCaptureMode.UiaSelection,
                        Element: selOwner,
                        TargetHwnd: fgHwnd,
                        ProcessName: processName,
                        ProcessId: pid,
                        AnchorPhysicalRect: anchor,
                        IsReadOnly: true);
                }
            }
        }
        catch (Exception ex)
        {
            DiagnosticLog.Info($"CapturePassiveSelection exception proc={processName}: {ex.GetType().Name}: {ex.Message}");
        }

        return null;
    }

    private static (bool IsPassword, bool IsEditable, CapturedInput? Capture, AutomationElement? Focused, Rect? Anchor)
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
                return (true, false, null, rawFocused, null);
            }

            var editableElement = rawFocused is not null ? ResolveEditableElement(rawFocused) : null;
            if (editableElement is not null && IsPasswordField(editableElement, threadId))
            {
                return (true, false, null, editableElement, null);
            }

            var isEditable = editableElement is not null;
            var targetElement = editableElement ?? rawFocused;
            var anchor = ComputeAnchorPhysicalRect(targetElement, fgHwnd, threadId);
            var winTitle = GetWindowTitle(fgHwnd);
            var elemSig = BuildElementSignature(targetElement);

            // 1) Try UIA selection first (walk ancestors for read-only Document/Web containers like Slack/Chrome)
            if (TryReadSelectionWalkingAncestors(targetElement, out var selectedText, out var selRect, out var selOwner)
                && !string.IsNullOrWhiteSpace(selectedText))
            {
                var capture = new CapturedInput(
                    Text: selectedText,
                    Mode: InputCaptureMode.UiaSelection,
                    Element: selOwner ?? targetElement,
                    TargetHwnd: fgHwnd,
                    ProcessName: processName,
                    ProcessId: pid,
                    AnchorPhysicalRect: selRect ?? anchor,
                    IsReadOnly: !isEditable,
                    WindowTitle: winTitle,
                    ElementSignature: elemSig);
                return (false, isEditable, capture, targetElement, selRect ?? anchor);
            }

            // 2) Try UIA full field if editable
            if (editableElement is not null
                && TryReadFullText(editableElement, TextClassifier.MaxManualTextLength + 1, out var fullText)
                && !string.IsNullOrWhiteSpace(fullText))
            {
                var capture = new CapturedInput(
                    Text: fullText,
                    Mode: InputCaptureMode.UiaFullField,
                    Element: editableElement,
                    TargetHwnd: fgHwnd,
                    ProcessName: processName,
                    ProcessId: pid,
                    AnchorPhysicalRect: anchor,
                    IsReadOnly: false,
                    WindowTitle: winTitle,
                    ElementSignature: elemSig);
                return (false, true, capture, editableElement, anchor);
            }

            return (false, isEditable, null, targetElement, anchor);
        }
        catch
        {
            return (false, true, null, null, ComputeFallbackAnchorRect(fgHwnd, threadId));
        }
    }

    private static bool TryReadSelectionWalkingAncestors(
        AutomationElement? start,
        out string selectedText,
        out Rect? selectionRect,
        out AutomationElement? ownerElement)
    {
        selectedText = string.Empty;
        selectionRect = null;
        ownerElement = null;
        if (start is null)
        {
            return false;
        }

        var current = start;
        for (var depth = 0; depth < 12 && current is not null; depth++)
        {
            try
            {
                if (current.TryGetCurrentPattern(TextPattern.Pattern, out var tpObj) && tpObj is TextPattern tp)
                {
                    var ranges = tp.GetSelection();
                    if (ranges is { Length: > 0 })
                    {
                        var text = ranges[0].GetText(TextClassifier.MaxManualTextLength + 1);
                        if (!string.IsNullOrWhiteSpace(text))
                        {
                            selectedText = text;
                            ownerElement = current;
                            var rects = ranges[0].GetBoundingRectangles();
                            if (rects is { Length: > 0 } && IsValidRect(rects[0]))
                            {
                                selectionRect = rects[0];
                            }
                            return true;
                        }
                    }
                }
            }
            catch
            {
                // Keep walking up
            }

            try
            {
                if (current.Current.ControlType == ControlType.Window)
                {
                    break;
                }
                current = TreeWalker.ControlViewWalker.GetParent(current);
            }
            catch
            {
                break;
            }
        }

        return false;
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

    public static string GetWindowTitle(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return string.Empty;
        var sb = new System.Text.StringBuilder(256);
        var len = NativeMethods.GetWindowText(hwnd, sb, sb.Capacity);
        return len > 0 ? sb.ToString(0, len) : string.Empty;
    }

    private static string BuildElementSignature(AutomationElement? element)
    {
        if (element is null) return string.Empty;
        try
        {
            var name = element.Current.Name ?? string.Empty;
            var autoId = element.Current.AutomationId ?? string.Empty;
            return $"{autoId}|{name}";
        }
        catch
        {
            return string.Empty;
        }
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
