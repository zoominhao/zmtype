import AppKit
import ApplicationServices
import Foundation
import ZMTypeCore

enum InputCaptureMode: Equatable {
    case axSelection
    case axFullField
    case clipboardSelection
    case clipboardAll
}

struct CapturedInput {
    let text: String
    let mode: InputCaptureMode
    let element: AXUIElement?
    let appBundleID: String?
    let appPID: pid_t
    let anchorCocoaRect: CGRect?
}

@MainActor
final class AccessibilityTextAccessor {
    static let shared = AccessibilityTextAccessor()

    private init() {}

    var isAccessibilityTrusted: Bool {
        AXIsProcessTrusted()
    }

    func requestAccessibilityPermission() {
        let key = kAXTrustedCheckOptionPrompt.takeUnretainedValue() as String
        let options = [key: true] as CFDictionary
        _ = AXIsProcessTrustedWithOptions(options)
    }

    func openAccessibilitySettings() {
        if let url = URL(string: "x-apple.systempreferences:com.apple.preference.security?Privacy_Accessibility") {
            NSWorkspace.shared.open(url)
        }
    }

    /// Helps Electron / Chromium apps (Slack, VS Code, Chrome, Notion) expose AX attributes.
    func enableManualAccessibility(pid: pid_t) {
        let appElement = AXUIElementCreateApplication(pid)
        AXUIElementSetAttributeValue(
            appElement,
            "AXManualAccessibility" as CFString,
            kCFBooleanTrue
        )
        AXUIElementSetAttributeValue(
            appElement,
            "AXEnhancedUserInterface" as CFString,
            kCFBooleanTrue
        )
    }

    /// Passive read using Accessibility API only (never touches clipboard). Used for pause auto-trigger.
    func capturePassiveFromAX(settings: AppSettings) -> CapturedInput? {
        guard isAccessibilityTrusted else { return nil }
        guard let frontApp = NSWorkspace.shared.frontmostApplication else { return nil }
        let bundleID = frontApp.bundleIdentifier
        guard settings.isBundleEnabledForAutoTrigger(bundleID) else {
            return nil
        }

        guard let element = focusedAXElement(for: frontApp.processIdentifier) else {
            return nil
        }

        if isSecureField(element) {
            return nil
        }

        guard isEditableTextElement(element) else {
            return nil
        }

        let anchorRect = computeAnchorCocoaRect(for: element, appPID: frontApp.processIdentifier)

        if let selected = copyStringAttribute(element, kAXSelectedTextAttribute as CFString),
           !selected.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
            return CapturedInput(
                text: selected,
                mode: .axSelection,
                element: element,
                appBundleID: bundleID,
                appPID: frontApp.processIdentifier,
                anchorCocoaRect: anchorRect
            )
        }

        if let value = copyStringAttribute(element, kAXValueAttribute as CFString),
           !value.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
            return CapturedInput(
                text: value,
                mode: .axFullField,
                element: element,
                appBundleID: bundleID,
                appPID: frontApp.processIdentifier,
                anchorCocoaRect: anchorRect
            )
        }

        return nil
    }

    /// Manual hotkey read: tries AX first, then safely falls back to clipboard (with full save/restore).
    func captureForManualTrigger(settings: AppSettings) async -> CapturedInput? {
        guard isAccessibilityTrusted else { return nil }
        guard let frontApp = NSWorkspace.shared.frontmostApplication else { return nil }
        let bundleID = frontApp.bundleIdentifier
        if bundleID == "com.zoomin.zmtype" {
            return nil
        }

        let pid = frontApp.processIdentifier
        enableManualAccessibility(pid: pid)

        let focused = focusedAXElement(for: pid)
        if let focused, isSecureField(focused) {
            return nil
        }

        let anchorRect = computeAnchorCocoaRect(for: focused, appPID: pid)

        // 1) Try AX selection first
        if let focused,
           let selected = copyStringAttribute(focused, kAXSelectedTextAttribute as CFString),
           !selected.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
            return CapturedInput(
                text: selected,
                mode: .axSelection,
                element: focused,
                appBundleID: bundleID,
                appPID: pid,
                anchorCocoaRect: anchorRect
            )
        }

        // 2) Try AX full value if editable
        if let focused,
           isEditableTextElement(focused),
           let value = copyStringAttribute(focused, kAXValueAttribute as CFString),
           !value.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
            return CapturedInput(
                text: value,
                mode: .axFullField,
                element: focused,
                appBundleID: bundleID,
                appPID: pid,
                anchorCocoaRect: anchorRect
            )
        }

        // 3) Clipboard fallback for Chrome / Slack / Notion / VS Code / WeChat etc.
        let savedPasteboard = snapshotPasteboard()
        let pb = NSPasteboard.general

        // Try Cmd+C first (captures user selection if any)
        let beforeCopy = pb.changeCount
        postKeyCombo(keyCode: 8, flags: .maskCommand) // Cmd+C
        try? await Task.sleep(nanoseconds: 95_000_000)

        if pb.changeCount != beforeCopy,
           let copied = pb.string(forType: .string),
           !copied.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
            restorePasteboard(savedPasteboard)
            return CapturedInput(
                text: copied,
                mode: .clipboardSelection,
                element: focused,
                appBundleID: bundleID,
                appPID: pid,
                anchorCocoaRect: anchorRect
            )
        }

        // Nothing selected -> Cmd+A then Cmd+C to capture entire input box
        let beforeSelectAllCopy = pb.changeCount
        postKeyCombo(keyCode: 0, flags: .maskCommand) // Cmd+A
        try? await Task.sleep(nanoseconds: 55_000_000)
        postKeyCombo(keyCode: 8, flags: .maskCommand) // Cmd+C
        try? await Task.sleep(nanoseconds: 105_000_000)

        let capturedAll = (pb.changeCount != beforeSelectAllCopy) ? pb.string(forType: .string) : nil
        restorePasteboard(savedPasteboard)

        if let capturedAll, !capturedAll.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
            return CapturedInput(
                text: capturedAll,
                mode: .clipboardAll,
                element: focused,
                appBundleID: bundleID,
                appPID: pid,
                anchorCocoaRect: anchorRect
            )
        }

        return nil
    }

    /// Writes the translated/polished text back into the active input box.
    func replaceText(
        _ newText: String,
        in capture: CapturedInput,
        preferPaste: Bool
    ) async -> Bool {
        // Ensure target app is active if user clicked a button on our non-activating panel
        if let frontPID = NSWorkspace.shared.frontmostApplication?.processIdentifier,
           frontPID != capture.appPID,
           let app = NSRunningApplication(processIdentifier: capture.appPID) {
            app.activate()
            try? await Task.sleep(nanoseconds: 70_000_000)
        }

        if !preferPaste, let element = capture.element {
            switch capture.mode {
            case .axSelection:
                let err = AXUIElementSetAttributeValue(
                    element,
                    kAXSelectedTextAttribute as CFString,
                    newText as CFTypeRef
                )
                if err == .success {
                    return true
                }

            case .axFullField:
                let err = AXUIElementSetAttributeValue(
                    element,
                    kAXValueAttribute as CFString,
                    newText as CFTypeRef
                )
                if err == .success,
                   let verify = copyStringAttribute(element, kAXValueAttribute as CFString),
                   TextClassifier.isPracticallyEqual(verify, newText) {
                    // Move caret to end of text
                    var range = CFRange(location: newText.utf16.count, length: 0)
                    if let axRange = AXValueCreate(.cfRange, &range) {
                        AXUIElementSetAttributeValue(
                            element,
                            kAXSelectedTextRangeAttribute as CFString,
                            axRange
                        )
                    }
                    return true
                }

            case .clipboardSelection, .clipboardAll:
                break
            }
        }

        // Clipboard fallback (preserves Cmd+Z undo and works in Chrome/Slack/Notion/VS Code)
        let saved = snapshotPasteboard()
        let pb = NSPasteboard.general
        pb.clearContents()
        pb.setString(newText, forType: .string)

        switch capture.mode {
        case .axFullField, .clipboardAll:
            postKeyCombo(keyCode: 0, flags: .maskCommand) // Cmd+A
            try? await Task.sleep(nanoseconds: 55_000_000)
            postKeyCombo(keyCode: 9, flags: .maskCommand) // Cmd+V
        case .axSelection, .clipboardSelection:
            postKeyCombo(keyCode: 9, flags: .maskCommand) // Cmd+V
        }

        // Wait for target app to finish reading pasteboard before restoring original contents
        try? await Task.sleep(nanoseconds: 260_000_000)
        restorePasteboard(saved)
        return true
    }

    // MARK: - Accessibility Helpers

    func focusedAXElement(for pid: pid_t) -> AXUIElement? {
        let appElement = AXUIElementCreateApplication(pid)
        var focusedRef: CFTypeRef?
        if AXUIElementCopyAttributeValue(
            appElement,
            kAXFocusedUIElementAttribute as CFString,
            &focusedRef
        ) == .success, let focusedRef {
            return (focusedRef as! AXUIElement)
        }

        let systemWide = AXUIElementCreateSystemWide()
        var sysRef: CFTypeRef?
        if AXUIElementCopyAttributeValue(
            systemWide,
            kAXFocusedUIElementAttribute as CFString,
            &sysRef
        ) == .success, let sysRef {
            return (sysRef as! AXUIElement)
        }
        return nil
    }

    private func isSecureField(_ element: AXUIElement) -> Bool {
        if let subrole = copyStringAttribute(element, kAXSubroleAttribute as CFString),
           subrole == (kAXSecureTextFieldSubrole as String) {
            return true
        }
        if let role = copyStringAttribute(element, kAXRoleAttribute as CFString),
           role == "AXSecureTextField" {
            return true
        }
        return false
    }

    private func isEditableTextElement(_ element: AXUIElement) -> Bool {
        let role = copyStringAttribute(element, kAXRoleAttribute as CFString) ?? ""
        let textRoles: Set<String> = [
            kAXTextFieldRole as String,
            kAXTextAreaRole as String,
            kAXComboBoxRole as String,
            "AXSearchField"
        ]
        if textRoles.contains(role) {
            return true
        }

        // Some Electron/Web contenteditable elements expose AXGroup / AXWebArea with settable AXValue
        var isSettable = DarwinBoolean(false)
        if AXUIElementIsAttributeSettable(element, kAXValueAttribute as CFString, &isSettable) == .success,
           isSettable.boolValue {
            return true
        }
        return false
    }

    private func copyStringAttribute(_ element: AXUIElement, _ attribute: CFString) -> String? {
        var valueRef: CFTypeRef?
        guard AXUIElementCopyAttributeValue(element, attribute, &valueRef) == .success,
              let str = valueRef as? String else {
            return nil
        }
        return str
    }

    /// Computes a Cocoa screen-coordinate rect near the caret (preferred) or focused element.
    func computeAnchorCocoaRect(for element: AXUIElement?, appPID: pid_t) -> CGRect? {
        if let element {
            // 1) Exact caret / selection bounds via AXBoundsForRange
            var rangeRef: CFTypeRef?
            if AXUIElementCopyAttributeValue(
                element,
                kAXSelectedTextRangeAttribute as CFString,
                &rangeRef
            ) == .success, let rangeRef {
                var boundsRef: CFTypeRef?
                if AXUIElementCopyParameterizedAttributeValue(
                    element,
                    kAXBoundsForRangeParameterizedAttribute as CFString,
                    rangeRef,
                    &boundsRef
                ) == .success, let boundsRef {
                    let axVal = boundsRef as! AXValue
                    var quartzRect = CGRect.zero
                    if AXValueGetValue(axVal, .cgRect, &quartzRect),
                       quartzRect.origin.x.isFinite, quartzRect.origin.y.isFinite,
                       (quartzRect.width > 0 || quartzRect.height > 0) {
                        return quartzRectToCocoa(quartzRect)
                    }
                }
            }

            // 2) Element frame (AXPosition + AXSize)
            if let elementQuartz = copyElementFrameQuartz(element),
               elementQuartz.width > 10, elementQuartz.height > 10 {
                return quartzRectToCocoa(elementQuartz)
            }
        }

        // 3) Fallback: mouse location
        let mouse = NSEvent.mouseLocation
        return CGRect(x: mouse.x, y: mouse.y - 10, width: 10, height: 20)
    }

    private func copyElementFrameQuartz(_ element: AXUIElement) -> CGRect? {
        var posRef: CFTypeRef?
        var sizeRef: CFTypeRef?
        guard AXUIElementCopyAttributeValue(element, kAXPositionAttribute as CFString, &posRef) == .success,
              AXUIElementCopyAttributeValue(element, kAXSizeAttribute as CFString, &sizeRef) == .success,
              let posRef, let sizeRef else {
            return nil
        }
        var pos = CGPoint.zero
        var size = CGSize.zero
        guard AXValueGetValue(posRef as! AXValue, .cgPoint, &pos),
              AXValueGetValue(sizeRef as! AXValue, .cgSize, &size) else {
            return nil
        }
        return CGRect(origin: pos, size: size)
    }

    private func quartzRectToCocoa(_ quartzRect: CGRect) -> CGRect {
        let primaryHeight = NSScreen.screens
            .first(where: { $0.frame.origin == .zero })?.frame.height
            ?? NSScreen.main?.frame.height
            ?? 900
        let cocoaY = primaryHeight - (quartzRect.origin.y + quartzRect.height)
        return CGRect(x: quartzRect.origin.x, y: cocoaY, width: quartzRect.width, height: quartzRect.height)
    }

    // MARK: - Pasteboard Snapshot / Restore & Key Synthesis

    private struct PasteboardSnapshot {
        let items: [[NSPasteboard.PasteboardType: Data]]
    }

    private func snapshotPasteboard() -> PasteboardSnapshot {
        let pb = NSPasteboard.general
        let savedItems: [[NSPasteboard.PasteboardType: Data]] = (pb.pasteboardItems ?? []).map { item in
            var dict: [NSPasteboard.PasteboardType: Data] = [:]
            for type in item.types {
                if let data = item.data(forType: type) {
                    dict[type] = data
                }
            }
            return dict
        }
        return PasteboardSnapshot(items: savedItems)
    }

    private func restorePasteboard(_ snapshot: PasteboardSnapshot) {
        let pb = NSPasteboard.general
        pb.clearContents()
        guard !snapshot.items.isEmpty else { return }
        var restored: [NSPasteboardItem] = []
        for dict in snapshot.items {
            let item = NSPasteboardItem()
            for (type, data) in dict {
                item.setData(data, forType: type)
            }
            restored.append(item)
        }
        pb.writeObjects(restored)
    }

    private func postKeyCombo(keyCode: CGKeyCode, flags: CGEventFlags) {
        let source = CGEventSource(stateID: .hidSystemState)
        let keyDown = CGEvent(keyboardEventSource: source, virtualKey: keyCode, keyDown: true)
        keyDown?.flags = flags
        let keyUp = CGEvent(keyboardEventSource: source, virtualKey: keyCode, keyDown: false)
        keyUp?.flags = flags
        keyDown?.post(tap: .cghidEventTap)
        keyUp?.post(tap: .cghidEventTap)
    }
}
