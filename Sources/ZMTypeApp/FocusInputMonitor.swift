import AppKit
import ApplicationServices
import Foundation
import ZMTypeCore

enum KeyInterceptDecision {
    case acceptSuggestion
    case dismissPanel
    case userTypedWhilePanelVisible
    case passThrough
}

/// Monitors active app focus & text input changes via AXObserver + CGEventTap.
/// Handles pause debouncing for auto-trigger and Tab/Enter/Esc interception while the preview panel is visible.
@MainActor
final class FocusInputMonitor {
    var onPauseTriggered: (() -> Void)?
    var onPauseCancelled: (() -> Void)?
    var onUserActivityChanged: (() -> Void)?
    var onForegroundAppChanged: (() -> Void)?
    var onPotentialMessageSubmitOrSwitch: (() -> Void)?
    var onPanelKeyDecision: ((KeyInterceptDecision) -> Void)?
    var onMouseSelectionEnded: ((CGPoint) -> Void)?
    var onDismissSelectionBadge: (() -> Void)?
    var isPanelVisibleAndReadyToAccept: (() -> Bool)?
    var isPanelVisible: (() -> Bool)?
    var isPanelReadOnly: (() -> Bool)?
    var isEditingAdvancedPrompt: (() -> Bool)?
    var isPointInsideBadge: ((CGPoint) -> Bool)?
    var shouldMonitorAutoTrigger: (() -> Bool)?
    var shouldMonitorSelectionTrigger: (() -> Bool)?
    var pauseDelayProvider: (() -> Double)?

    private var workspaceObserver: NSObjectProtocol?
    private var axObserver: AXObserver?
    private var observedPID: pid_t = 0
    private var debounceWorkItem: DispatchWorkItem?
    private var selectionWorkItem: DispatchWorkItem?

    private var eventTap: CFMachPort?
    private var eventTapSource: CFRunLoopSource?
    private var fallbackGlobalMonitor: Any?
    private var mouseGlobalMonitor: Any?
    private var mouseDownLocation: CGPoint?

    func start() {
        stop()

        workspaceObserver = NSWorkspace.shared.notificationCenter.addObserver(
            forName: NSWorkspace.didActivateApplicationNotification,
            object: nil,
            queue: .main
        ) { [weak self] notification in
            guard let app = notification.userInfo?[NSWorkspace.applicationUserInfoKey] as? NSRunningApplication else {
                return
            }
            Task { @MainActor [weak self] in
                self?.cancelPendingPause()
                self?.onForegroundAppChanged?()
                self?.attachAXObserver(to: app)
            }
        }

        if let frontApp = NSWorkspace.shared.frontmostApplication {
            attachAXObserver(to: frontApp)
        }

        installKeyTapIfPossible()
        installMouseSelectionMonitor()
    }

    func stop() {
        debounceWorkItem?.cancel()
        debounceWorkItem = nil
        selectionWorkItem?.cancel()
        selectionWorkItem = nil

        if let workspaceObserver {
            NSWorkspace.shared.notificationCenter.removeObserver(workspaceObserver)
            self.workspaceObserver = nil
        }

        detachAXObserver()
        uninstallKeyTap()
        uninstallMouseSelectionMonitor()
    }

    /// Re-attempts installing the CGEventTap and AXObserver after Accessibility permission is granted.
    func refreshAfterPermissionChange() {
        guard AXIsProcessTrusted() else { return }
        if eventTap == nil {
            installKeyTapIfPossible()
        }
        if let frontApp = NSWorkspace.shared.frontmostApplication {
            attachAXObserver(to: frontApp)
        }
    }

    func cancelPendingPause() {
        onPauseCancelled?()
        debounceWorkItem?.cancel()
        debounceWorkItem = nil
        selectionWorkItem?.cancel()
        selectionWorkItem = nil
    }

    private func installMouseSelectionMonitor() {
        uninstallMouseSelectionMonitor()
        mouseGlobalMonitor = NSEvent.addGlobalMonitorForEvents(matching: [.leftMouseDown, .leftMouseUp, .scrollWheel]) { [weak self] nsEvent in
            let loc = NSEvent.mouseLocation
            let type = nsEvent.type
            let clickCount = nsEvent.clickCount
            Task { @MainActor [weak self] in
                guard let self else { return }
                switch type {
                case .leftMouseDown:
                    self.cancelPendingPause()
                    self.mouseDownLocation = loc
                    if self.isPointInsideBadge?(loc) != true {
                        self.onDismissSelectionBadge?()
                    }
                case .leftMouseUp:
                    let down = self.mouseDownLocation
                    self.mouseDownLocation = nil
                    self.onPotentialMessageSubmitOrSwitch?()
                    guard self.shouldMonitorSelectionTrigger?() == true else { return }
                    let dragged: Bool
                    if let down {
                        let dx = loc.x - down.x
                        let dy = loc.y - down.y
                        dragged = (dx * dx + dy * dy) >= 64
                    } else {
                        dragged = false
                    }
                    if dragged || clickCount >= 2 {
                        self.selectionWorkItem?.cancel()
                        let work = DispatchWorkItem { [weak self] in
                            Task { @MainActor [weak self] in
                                self?.onMouseSelectionEnded?(loc)
                            }
                        }
                        self.selectionWorkItem = work
                        DispatchQueue.main.asyncAfter(deadline: .now() + 0.14, execute: work)
                    }
                case .scrollWheel:
                    self.onDismissSelectionBadge?()
                default:
                    break
                }
            }
        }
    }

    private func uninstallMouseSelectionMonitor() {
        if let mouseGlobalMonitor {
            NSEvent.removeMonitor(mouseGlobalMonitor)
            self.mouseGlobalMonitor = nil
        }
        mouseDownLocation = nil
    }

    // MARK: - AXObserver

    private func attachAXObserver(to app: NSRunningApplication) {
        let pid = app.processIdentifier
        if app.bundleIdentifier == "com.zoomin.zmtype" {
            return
        }
        guard AXIsProcessTrusted() else { return }
        guard pid != observedPID else { return }

        detachAXObserver()
        AccessibilityTextAccessor.shared.enableManualAccessibility(pid: pid)

        var observer: AXObserver?
        let callback: AXObserverCallback = { _, _, notification, refcon in
            guard let refcon else { return }
            let monitor = Unmanaged<FocusInputMonitor>.fromOpaque(refcon).takeUnretainedValue()
            let notifName = notification as String
            Task { @MainActor in
                monitor.handleAXNotification(notifName)
            }
        }

        guard AXObserverCreate(pid, callback, &observer) == .success, let observer else {
            return
        }

        let appElement = AXUIElementCreateApplication(pid)
        let selfPtr = Unmanaged.passUnretained(self).toOpaque()
        AXObserverAddNotification(observer, appElement, kAXValueChangedNotification as CFString, selfPtr)
        AXObserverAddNotification(observer, appElement, kAXFocusedUIElementChangedNotification as CFString, selfPtr)
        CFRunLoopAddSource(CFRunLoopGetMain(), AXObserverGetRunLoopSource(observer), .defaultMode)

        self.axObserver = observer
        self.observedPID = pid
    }

    private func detachAXObserver() {
        if let observer = axObserver {
            CFRunLoopRemoveSource(CFRunLoopGetMain(), AXObserverGetRunLoopSource(observer), .defaultMode)
            axObserver = nil
        }
        observedPID = 0
    }

    private func handleAXNotification(_ name: String) {
        if name == (kAXFocusedUIElementChangedNotification as String) {
            cancelPendingPause()
            onPotentialMessageSubmitOrSwitch?()
            onUserActivityChanged?()
            return
        }

        if name == (kAXValueChangedNotification as String) {
            schedulePauseCheck()
        }
    }

    private func schedulePauseCheck() {
        debounceWorkItem?.cancel()
        onPauseCancelled?()
        guard shouldMonitorAutoTrigger?() == true else { return }

        let delay = pauseDelayProvider?() ?? 1.0
        let work = DispatchWorkItem { [weak self] in
            MainActor.assumeIsolated {
                self?.onPauseTriggered?()
            }
        }
        debounceWorkItem = work
        DispatchQueue.main.asyncAfter(deadline: .now() + delay, execute: work)
    }

    // MARK: - Key Event Tap (Tab/Enter/Esc for Panel + Typing Pause Fallback)

    private func installKeyTapIfPossible() {
        uninstallKeyTap()
        guard AXIsProcessTrusted() else { return }

        let mask = (1 << CGEventType.keyDown.rawValue)
        let selfPtr = Unmanaged.passUnretained(self).toOpaque()

        let callback: CGEventTapCallBack = { _, type, event, refcon in
            guard let refcon else { return Unmanaged.passUnretained(event) }
            let monitor = Unmanaged<FocusInputMonitor>.fromOpaque(refcon).takeUnretainedValue()

            if type == .tapDisabledByTimeout || type == .tapDisabledByUserInput {
                if let tap = monitor.eventTap {
                    CGEvent.tapEnable(tap: tap, enable: true)
                }
                return Unmanaged.passUnretained(event)
            }

            guard type == .keyDown else {
                return Unmanaged.passUnretained(event)
            }

            let keyCode = event.getIntegerValueField(.keyboardEventKeycode)
            let flags = event.flags
            let isAutorepeat = event.getIntegerValueField(.keyboardEventAutorepeat) != 0

            // Fast synchronous decision on main run loop (tap runs on CFRunLoopGetMain)
            let decision = MainActor.assumeIsolated {
                monitor.evaluateKeyDown(keyCode: keyCode, flags: flags, isAutorepeat: isAutorepeat)
            }

            switch decision {
            case .acceptSuggestion, .dismissPanel:
                Task { @MainActor in
                    monitor.onPanelKeyDecision?(decision)
                }
                return nil // Consume key so Tab/Enter/Esc doesn't leak into the input box

            case .userTypedWhilePanelVisible:
                Task { @MainActor in
                    monitor.onPanelKeyDecision?(decision)
                    monitor.schedulePauseCheck()
                }
                return Unmanaged.passUnretained(event)

            case .passThrough:
                Task { @MainActor in
                    monitor.handlePassiveTypingKey(keyCode: keyCode, flags: flags)
                }
                return Unmanaged.passUnretained(event)
            }
        }

        if let tap = CGEvent.tapCreate(
            tap: .cgSessionEventTap,
            place: .headInsertEventTap,
            options: .defaultTap,
            eventsOfInterest: CGEventMask(mask),
            callback: callback,
            userInfo: selfPtr
        ) {
            let source = CFMachPortCreateRunLoopSource(kCFAllocatorDefault, tap, 0)
            CFRunLoopAddSource(CFRunLoopGetMain(), source, .commonModes)
            CGEvent.tapEnable(tap: tap, enable: true)
            self.eventTap = tap
            self.eventTapSource = source
        } else {
            // Fallback observe-only monitor if active event tap couldn't be created
            fallbackGlobalMonitor = NSEvent.addGlobalMonitorForEvents(matching: .keyDown) { [weak self] nsEvent in
                let keyCode = Int64(nsEvent.keyCode)
                let flags = nsEvent.modifierFlags
                Task { @MainActor [weak self] in
                    guard let self else { return }
                    if self.isPanelVisible?() == true {
                        if keyCode == 53 {
                            self.onPanelKeyDecision?(.dismissPanel)
                        } else if !flags.contains(.command) && !flags.contains(.control) {
                            self.onPanelKeyDecision?(.userTypedWhilePanelVisible)
                        }
                    } else if [36, 48, 53, 76, 123, 124, 125, 126].contains(keyCode) {
                        self.cancelPendingPause()
                    } else if !flags.contains(.command) && !flags.contains(.control) {
                        self.schedulePauseCheck()
                    }
                }
            }
        }
    }

    private func uninstallKeyTap() {
        if let source = eventTapSource {
            CFRunLoopRemoveSource(CFRunLoopGetMain(), source, .commonModes)
            eventTapSource = nil
        }
        if let tap = eventTap {
            CGEvent.tapEnable(tap: tap, enable: false)
            CFMachPortInvalidate(tap)
            eventTap = nil
        }
        if let fallbackGlobalMonitor {
            NSEvent.removeMonitor(fallbackGlobalMonitor)
            self.fallbackGlobalMonitor = nil
        }
    }

    private func evaluateKeyDown(
        keyCode: Int64,
        flags: CGEventFlags,
        isAutorepeat: Bool
    ) -> KeyInterceptDecision {
        let panelVisible = isPanelVisible?() ?? false
        guard panelVisible else {
            return .passThrough
        }

        let hasModifiers = flags.contains(.maskCommand)
            || flags.contains(.maskControl)
            || flags.contains(.maskAlternate)

        // Escape dismisses panel
        if keyCode == 53 && !hasModifiers {
            return .dismissPanel
        }

        // When user is typing/pasting context inside the floating panel's Advanced prompt box,
        // pass keys through (except Tab which accepts when ready) without dismissing the popup.
        if isEditingAdvancedPrompt?() == true {
            if !isAutorepeat && !hasModifiers && !flags.contains(.maskShift) && keyCode == 48 {
                if isPanelVisibleAndReadyToAccept?() == true {
                    return .acceptSuggestion
                }
            }
            return .passThrough
        }

        // In read-only selection translation mode, never intercept Tab or Enter.
        if isPanelReadOnly?() == true {
            if flags.contains(.maskCommand) || flags.contains(.maskControl) || flags.contains(.maskAlternate) {
                return .passThrough
            }
            return .userTypedWhilePanelVisible
        }

        // Tab (48) or Return (36) without Shift/Cmd/Ctrl/Opt accepts suggestion if ready
        if !isAutorepeat && !hasModifiers && !flags.contains(.maskShift) && (keyCode == 48 || keyCode == 36) {
            if isPanelVisibleAndReadyToAccept?() == true {
                return .acceptSuggestion
            }
            return .dismissPanel
        }

        // Pure modifier keys or system shortcuts shouldn't prematurely dismiss
        if flags.contains(.maskCommand) || flags.contains(.maskControl) {
            return .passThrough
        }

        return .userTypedWhilePanelVisible
    }

    private func handlePassiveTypingKey(keyCode: Int64, flags: CGEventFlags) {
        onDismissSelectionBadge?()
        if keyCode == 48 || keyCode == 36 || keyCode == 76 {
            cancelPendingPause()
            if keyCode != 48 && !flags.contains(.maskShift) {
                onPotentialMessageSubmitOrSwitch?()
            }
            return
        }
        // Ignore pure command/control shortcuts except Cmd+V (paste)
        if flags.contains(.maskCommand) && keyCode != 9 {
            return
        }
        if flags.contains(.maskControl) {
            return
        }
        // Ignore Escape and arrow navigation keys
        let ignoredKeyCodes: Set<Int64> = [53, 123, 124, 125, 126]
        if ignoredKeyCodes.contains(keyCode) {
            cancelPendingPause()
            return
        }
        schedulePauseCheck()
    }
}
