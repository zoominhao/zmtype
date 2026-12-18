import AppKit
import Foundation
import ServiceManagement
import SwiftUI
import ZMTypeCore

@MainActor
final class FloatingPanelState: ObservableObject {
    @Published var isVisible: Bool = false
    @Published var sourceText: String = ""
    @Published var outputText: String = ""
    @Published var taskKind: TextTaskKind = .translateZhToEn
    @Published var selectedTone: WritingTone = .casual
    @Published var isStreaming: Bool = false
    @Published var isNoChangeNeeded: Bool = false
    @Published var errorMessage: String?
    @Published var engineLabel: String = ""
    @Published var latencyMs: Int?
    @Published var captureModeLabel: String = ""
    @Published var isAdvancedExpanded: Bool = false
    @Published var extraContext: String = ""
    @Published var isReadOnly: Bool = false
    @Published var quotedReplyContext: String = ""

    var canAccept: Bool {
        isVisible && !isReadOnly && !outputText.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty && errorMessage == nil
    }

    var canCopy: Bool {
        isVisible && !outputText.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty && errorMessage == nil
    }
}

@MainActor
final class AppCoordinator: ObservableObject {
    static let shared = AppCoordinator()

    @Published var settings: AppSettings
    @Published var accessibilityTrusted: Bool
    @Published var launchAtLogin: Bool = false
    @Published var ollamaModels: [String] = []
    @Published var lastStatusMessage: String = "就绪"
    @Published var activeQuotedReplyContext: String = ""
    @Published var isCurrentMessagePaused: Bool = false

    let panelState = FloatingPanelState()

    private struct PausedInputScope {
        let appPID: pid_t
        let windowTitle: String
        let elementSignature: String
    }

    private let llmService = LLMService()
    private let hotkeyManager = HotkeyManager()
    private let focusMonitor = FocusInputMonitor()
    private var panelController: FloatingPanelController?
    private var selectionBadgeController: SelectionBadgeController?

    private var currentCapture: CapturedInput?
    private var pendingBadgeCapture: CapturedInput?
    private var pendingBadgeTaskKind: TextTaskKind = .translateEnToZh
    private var activeTask: Task<Void, Never>?
    private var requestID = UUID()
    private var permissionTimer: Timer?
    private var quotedReplyContextAt: Date = .distantPast
    private let quotedContextTTL: TimeInterval = 600
    private var pausedInputScope: PausedInputScope?
    private var pauseRecheckWorkItem: DispatchWorkItem?

    // Anti-loop & UX state
    private var isPerformingSyntheticOperation = false
    private var lastReplacedText: String = ""
    private var lastReplacedAt: Date = .distantPast
    private var lastDismissedSourceText: String = ""

    // Short-term cache: (sourceText + tone) -> LLMProcessResult
    private struct CacheKey: Hashable {
        let text: String
        let task: TextTaskKind
        let tone: WritingTone
        let engine: LLMEngineKind
        let model: String
        let extraContext: String
    }
    private var cache: [CacheKey: LLMProcessResult] = [:]
    private var cacheOrder: [CacheKey] = []
    private let maxCacheEntries = 40

    var onOpenSettingsRequested: (() -> Void)?

    private init() {
        let loaded = AppSettings.load()
        self.settings = loaded
        self.accessibilityTrusted = AccessibilityTextAccessor.shared.isAccessibilityTrusted
        self.panelState.selectedTone = loaded.defaultTone
        self.launchAtLogin = Self.currentLaunchAtLoginState()
    }

    func start() {
        setupPanelController()
        setupHotkey()
        setupFocusMonitor()
        startPermissionWatcher()
    }

    func stop() {
        activeTask?.cancel()
        permissionTimer?.invalidate()
        permissionTimer = nil
        focusMonitor.stop()
        hotkeyManager.unregister()
        selectionBadgeController?.hide()
        panelController?.hide()
    }

    func saveSettings() {
        focusMonitor.cancelPendingPause()
        settings.save()
        cache.removeAll()
        cacheOrder.removeAll()
        hotkeyManager.register(preset: settings.hotkeyPreset) { [weak self] in
            self?.triggerManual()
        }
    }

    func refreshAccessibilityStatus() {
        let trusted = AccessibilityTextAccessor.shared.isAccessibilityTrusted
        if trusted != accessibilityTrusted {
            accessibilityTrusted = trusted
            if trusted {
                focusMonitor.refreshAfterPermissionChange()
                lastStatusMessage = "辅助功能权限已开启"
            }
        }
    }

    func requestAccessibilityPermission() {
        AccessibilityTextAccessor.shared.requestAccessibilityPermission()
        AccessibilityTextAccessor.shared.openAccessibilitySettings()
        refreshAccessibilityStatus()
    }

    func setLaunchAtLogin(_ enabled: Bool) {
        if #available(macOS 13.0, *) {
            do {
                if enabled {
                    try SMAppService.mainApp.register()
                } else {
                    try SMAppService.mainApp.unregister()
                }
            } catch {
                lastStatusMessage = "开机自启设置失败：\(error.localizedDescription)"
            }
            launchAtLogin = Self.currentLaunchAtLoginState()
        }
    }

    private static func currentLaunchAtLoginState() -> Bool {
        if #available(macOS 13.0, *) {
            return SMAppService.mainApp.status == .enabled
        }
        return false
    }

    func testConnection() async -> Result<String, Error> {
        await llmService.testConnection(settings: settings)
    }

    func refreshOllamaModels() async -> Result<[String], Error> {
        do {
            let models = try await llmService.fetchOllamaModels(baseURL: settings.ollamaBaseURL)
            self.ollamaModels = models
            return .success(models)
        } catch {
            return .failure(error)
        }
    }

    // MARK: - Trigger Flows

    func triggerManual() {
        guard !isPerformingSyntheticOperation else { return }
        refreshAccessibilityStatus()

        guard accessibilityTrusted else {
            showPermissionRequiredPanel()
            return
        }

        focusMonitor.cancelPendingPause()
        dismissSelectionBadge()
        clearPausedMessageScope()
        lastDismissedSourceText = ""

        Task { @MainActor in
            isPerformingSyntheticOperation = true
            let capture = await AccessibilityTextAccessor.shared.captureForManualTrigger(settings: settings)
            isPerformingSyntheticOperation = false

            guard let capture else {
                lastStatusMessage = "未检测到当前选中或输入框中的文本"
                return
            }

            let outcome = capture.isReadOnly
                ? TextClassifier.classifyReadSelection(capture.text, isManualTrigger: true)
                : TextClassifier.classify(capture.text, isManualTrigger: true, settings: settings)
            switch outcome {
            case .process(let taskKind):
                panelState.isAdvancedExpanded = false
                panelState.extraContext = ""
                presentAndProcess(capture: capture, taskKind: taskKind, tone: settings.defaultTone, extraContext: "", bypassCache: false)
            case .skip(let reason):
                lastStatusMessage = "已跳过：\(reason)"
            }
        }
    }

    private func handleMouseSelectionEnded(at mouseLocation: CGPoint) {
        guard settings.selectionTriggerMode != .hotkeyOnly,
              !isPerformingSyntheticOperation,
              accessibilityTrusted else {
            return
        }

        guard let capture = AccessibilityTextAccessor.shared.capturePassiveSelectionFromAX(settings: settings) else {
            return
        }

        let outcome = TextClassifier.classifyReadSelection(capture.text, isManualTrigger: false)
        guard case .process(let taskKind) = outcome else {
            return
        }

        switch settings.selectionTriggerMode {
        case .hotkeyOnly:
            return
        case .miniIcon:
            pendingBadgeCapture = capture
            pendingBadgeTaskKind = taskKind
            selectionBadgeController?.show(near: mouseLocation)
        case .directPopup:
            panelState.isAdvancedExpanded = false
            panelState.extraContext = ""
            presentAndProcess(capture: capture, taskKind: taskKind, tone: settings.defaultTone, extraContext: "", bypassCache: false)
        }
    }

    private func onSelectionBadgeClicked() {
        guard let capture = pendingBadgeCapture else { return }
        let taskKind = pendingBadgeTaskKind
        pendingBadgeCapture = nil
        selectionBadgeController?.hide()

        panelState.isAdvancedExpanded = false
        panelState.extraContext = ""
        presentAndProcess(capture: capture, taskKind: taskKind, tone: settings.defaultTone, extraContext: "", bypassCache: false)
    }

    func dismissSelectionBadge() {
        pendingBadgeCapture = nil
        selectionBadgeController?.hide()
    }

    private func cancelBackgroundRequest() {
        guard !panelState.isVisible else { return }
        activeTask?.cancel()
        activeTask = nil
        currentCapture = nil
    }

    private func currentInput(matching source: CapturedInput) -> CapturedInput? {
        guard settings.autoTriggerEnabled, !panelState.isVisible, !isPerformingSyntheticOperation,
              let input = AccessibilityTextAccessor.shared.capturePassiveFromAX(settings: settings),
              input.appPID == source.appPID, input.windowTitle == source.windowTitle,
              input.elementSignature == source.elementSignature, input.mode == source.mode,
              input.text == source.text else { return nil }
        return input
    }

    private func triggerFromPause() {
        guard settings.autoTriggerEnabled,
              !panelState.isVisible,
              !isPerformingSyntheticOperation,
              accessibilityTrusted else {
            return
        }

        let started = Date()
        guard let capture = AccessibilityTextAccessor.shared.capturePassiveFromAX(settings: settings) else {
            if pausedInputScope != nil {
                checkAndInvalidatePauseScope()
            }
            return
        }

        // Both deadlines start at the last edit. Only read the input after the shorter delay.
        let elapsed = settings.firstPauseCheckSec + max(0, Date().timeIntervalSince(started))
        let remaining = settings.remainingPauseSec(for: capture.text, elapsed: elapsed)
        if remaining > 0 {
            activeTask = Task { [weak self] in
                try? await Task.sleep(nanoseconds: UInt64(remaining * 1_000_000_000))
                guard !Task.isCancelled, let self, let latest = self.currentInput(matching: capture) else { return }
                self.activeTask = nil
                self.processPausedInput(latest)
            }
        } else {
            processPausedInput(capture)
        }
    }

    private func processPausedInput(_ capture: CapturedInput) {
        guard Date().timeIntervalSince(lastReplacedAt) >= 1.8 else { return }
        if let paused = pausedInputScope {
            if isSameConversationScope(paused, pid: capture.appPID, windowTitle: capture.windowTitle, elementSignature: capture.elementSignature) {
                return
            }
            clearPausedMessageScope()
        }

        let trimmed = capture.text.trimmingCharacters(in: .whitespacesAndNewlines)

        // Do not re-trigger on text we just wrote or text the user explicitly dismissed
        if TextClassifier.isPracticallyEqual(trimmed, lastReplacedText) {
            return
        }
        if TextClassifier.isPracticallyEqual(trimmed, lastDismissedSourceText) {
            return
        }
        let outcome = TextClassifier.classify(trimmed, isManualTrigger: false, settings: settings)
        guard case .process(let taskKind) = outcome else {
            return
        }

        panelState.isAdvancedExpanded = false
        panelState.extraContext = ""
        presentAndProcess(capture: capture, taskKind: taskKind, tone: settings.defaultTone, extraContext: "", bypassCache: false, showWhenComplete: true)
    }

    // MARK: - Panel Actions

    func switchTone(_ tone: WritingTone) {
        guard let capture = currentCapture else { return }
        guard tone != panelState.selectedTone || panelState.errorMessage != nil else { return }
        presentAndProcess(capture: capture, taskKind: panelState.taskKind, tone: tone, extraContext: panelState.extraContext, bypassCache: false)
    }

    func regenerate() {
        guard let capture = currentCapture else { return }
        presentAndProcess(capture: capture, taskKind: panelState.taskKind, tone: panelState.selectedTone, extraContext: panelState.extraContext, bypassCache: true)
    }

    func applyExtraContext(_ extraContext: String) {
        guard let capture = currentCapture else { return }
        panelState.extraContext = extraContext
        presentAndProcess(capture: capture, taskKind: panelState.taskKind, tone: panelState.selectedTone, extraContext: extraContext, bypassCache: true)
    }

    func toggleAdvancedPrompt() {
        let expanding = !panelState.isAdvancedExpanded
        panelState.isAdvancedExpanded = expanding
        panelController?.setActivationAllowed(expanding, near: currentCapture?.anchorCocoaRect)
        if !expanding, let pid = currentCapture?.appPID,
           let app = NSRunningApplication(processIdentifier: pid) {
            app.activate()
        }
    }

    func pauseCurrentMessageAutoTranslate() {
        guard let capture = currentCapture, !capture.isReadOnly else {
            dismissPanel(recordDismissed: false)
            return
        }
        let title = capture.windowTitle.isEmpty
            ? AccessibilityTextAccessor.shared.focusedWindowTitle(for: capture.appPID)
            : capture.windowTitle
        pausedInputScope = PausedInputScope(
            appPID: capture.appPID,
            windowTitle: title,
            elementSignature: capture.elementSignature
        )
        isCurrentMessagePaused = true
        lastStatusMessage = "当前消息已暂停自动翻译（写完按 \(settings.hotkeyPreset.shortLabel)）"
        dismissPanel(recordDismissed: false)
    }

    func resumeCurrentMessageAutoTranslate() {
        clearPausedMessageScope()
        lastStatusMessage = "已恢复自动翻译"
    }

    private func clearPausedMessageScope() {
        guard pausedInputScope != nil else { return }
        pausedInputScope = nil
        pauseRecheckWorkItem?.cancel()
        pauseRecheckWorkItem = nil
        isCurrentMessagePaused = false
    }

    private func schedulePauseScopeRecheck() {
        guard pausedInputScope != nil else { return }
        pauseRecheckWorkItem?.cancel()
        let work = DispatchWorkItem { [weak self] in
            Task { @MainActor [weak self] in
                self?.checkAndInvalidatePauseScope()
            }
        }
        pauseRecheckWorkItem = work
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.22, execute: work)
    }

    private func checkAndInvalidatePauseScope() {
        guard let paused = pausedInputScope else { return }
        guard let snapshot = AccessibilityTextAccessor.shared.inspectCurrentInputState() else { return }
        if snapshot.isEmpty {
            clearPausedMessageScope()
            lastStatusMessage = "就绪"
            return
        }
        if !isSameConversationScope(paused, pid: snapshot.appPID, windowTitle: snapshot.windowTitle, elementSignature: snapshot.elementSignature) {
            clearPausedMessageScope()
            lastStatusMessage = "就绪"
        }
    }

    private func isSameConversationScope(
        _ paused: PausedInputScope,
        pid: pid_t,
        windowTitle: String,
        elementSignature: String
    ) -> Bool {
        if pid != paused.appPID { return false }
        if !paused.windowTitle.isEmpty && !windowTitle.isEmpty && paused.windowTitle != windowTitle {
            return false
        }
        if !paused.elementSignature.isEmpty && !elementSignature.isEmpty && paused.elementSignature != elementSignature {
            return false
        }
        return true
    }

    func quoteCurrentSourceAsReplyContext() {
        let source = panelState.sourceText.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !source.isEmpty else { return }
        activeQuotedReplyContext = PromptBuilder.compact(source, maxChars: 1_200)
        quotedReplyContextAt = Date()
        lastStatusMessage = "已引用为回复上下文（下次输入自动带入）"
        dismissPanel(recordDismissed: false)
    }

    func clearQuotedReplyContext(regenerateIfWriting: Bool = false) {
        activeQuotedReplyContext = ""
        quotedReplyContextAt = .distantPast
        panelState.quotedReplyContext = ""
        if regenerateIfWriting, panelState.isVisible, !panelState.isReadOnly, let capture = currentCapture {
            presentAndProcess(
                capture: capture,
                taskKind: panelState.taskKind,
                tone: panelState.selectedTone,
                extraContext: panelState.extraContext,
                bypassCache: false
            )
        }
    }

    private func validQuotedReplyContext() -> String {
        guard !activeQuotedReplyContext.isEmpty else { return "" }
        if Date().timeIntervalSince(quotedReplyContextAt) > quotedContextTTL {
            activeQuotedReplyContext = ""
            return ""
        }
        return activeQuotedReplyContext
    }

    func acceptSuggestion() {
        guard panelState.canAccept, let capture = currentCapture else {
            dismissPanel(recordDismissed: false)
            return
        }

        let resultText = panelState.outputText.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !resultText.isEmpty else {
            dismissPanel(recordDismissed: false)
            return
        }

        activeTask?.cancel()
        panelState.isAdvancedExpanded = false
        panelState.extraContext = ""
        if !activeQuotedReplyContext.isEmpty {
            activeQuotedReplyContext = ""
            panelState.quotedReplyContext = ""
        }
        panelController?.hide()
        panelState.isVisible = false

        // Set anti-loop guards BEFORE modifying the text field
        lastReplacedText = resultText
        lastReplacedAt = Date()
        lastDismissedSourceText = ""
        currentCapture = nil

        let preferPaste = settings.preferPasteReplacement
        Task { @MainActor in
            isPerformingSyntheticOperation = true
            let ok = await AccessibilityTextAccessor.shared.replaceText(
                resultText,
                in: capture,
                preferPaste: preferPaste
            )
            // Keep synthetic guard slightly longer so trailing AX notifications are ignored
            try? await Task.sleep(nanoseconds: 180_000_000)
            isPerformingSyntheticOperation = false
            lastStatusMessage = ok ? "已替换到输入框" : "替换失败，请尝试复制"
        }
    }

    func copySuggestion() {
        let text = panelState.outputText.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !text.isEmpty else { return }
        let pb = NSPasteboard.general
        pb.clearContents()
        pb.setString(text, forType: .string)
        lastStatusMessage = "已复制到剪贴板"
        dismissPanel(recordDismissed: true)
    }

    func dismissPanel(recordDismissed: Bool = true) {
        activeTask?.cancel()
        activeTask = nil
        if recordDismissed, !panelState.sourceText.isEmpty {
            lastDismissedSourceText = panelState.sourceText
        }
        let wasAdvanced = panelState.isAdvancedExpanded
        let targetPID = currentCapture?.appPID
        panelState.isAdvancedExpanded = false
        panelState.extraContext = ""
        panelState.isVisible = false
        panelState.isStreaming = false
        panelController?.hide()
        currentCapture = nil
        if wasAdvanced, let pid = targetPID, let app = NSRunningApplication(processIdentifier: pid) {
            app.activate()
        }
    }

    private var fallbackSettingsWindow: NSWindow?

    func openSettingsWindow() {
        dismissPanel(recordDismissed: false)
        if let handler = onOpenSettingsRequested {
            handler()
            return
        }
        if fallbackSettingsWindow == nil {
            let hosting = NSHostingController(rootView: SettingsView(coordinator: self))
            let win = NSWindow(contentViewController: hosting)
            win.title = "ZMType 设置"
            win.styleMask = [.titled, .closable, .miniaturizable]
            win.isReleasedWhenClosed = false
            win.center()
            fallbackSettingsWindow = win
        }
        NSApp.activate(ignoringOtherApps: true)
        fallbackSettingsWindow?.makeKeyAndOrderFront(nil)
    }

    // MARK: - Internal Processing

    private func presentAndProcess(
        capture: CapturedInput,
        taskKind: TextTaskKind,
        tone: WritingTone,
        extraContext: String,
        bypassCache: Bool,
        showWhenComplete: Bool = false
    ) {
        activeTask?.cancel()
        let id = UUID()
        requestID = id
        currentCapture = capture

        let normalizedContext = extraContext.trimmingCharacters(in: .whitespacesAndNewlines)
        let activeQuote = capture.isReadOnly ? "" : validQuotedReplyContext()
        let combinedContext = Self.buildCombinedExtraContext(quotedReplyContext: activeQuote, manualExtraContext: normalizedContext)

        panelState.sourceText = capture.text
        panelState.taskKind = taskKind
        panelState.selectedTone = tone
        panelState.isReadOnly = capture.isReadOnly
        panelState.quotedReplyContext = activeQuote
        panelState.extraContext = extraContext
        panelState.errorMessage = nil
        panelState.isNoChangeNeeded = false
        panelState.engineLabel = settings.activeModelLabel
        panelState.latencyMs = nil
        panelState.captureModeLabel = (capture.mode == .axSelection || capture.mode == .clipboardSelection) ? "选中文本" : "整框文本"

        let cacheKey = CacheKey(
            text: capture.text.trimmingCharacters(in: .whitespacesAndNewlines),
            task: taskKind,
            tone: tone,
            engine: settings.engineKind,
            model: settings.activeModelLabel,
            extraContext: combinedContext
        )

        if !bypassCache, let cached = cache[cacheKey] {
            panelState.outputText = cached.outputText
            panelState.isStreaming = false
            panelState.latencyMs = 0
            panelState.isNoChangeNeeded = (taskKind == .polishEn && TextClassifier.isPracticallyEqual(cached.outputText, capture.text))
            panelState.isVisible = true
            panelController?.show(near: capture.anchorCocoaRect)
            return
        }

        panelState.outputText = ""
        panelState.isStreaming = !showWhenComplete
        if !showWhenComplete {
            panelState.isVisible = true
            panelController?.show(near: capture.anchorCocoaRect)
        }

        let settingsSnapshot = settings
        let textSnapshot = capture.text
        let streamPreview: @Sendable (String) -> Void = { [weak self] partial in
            Task { @MainActor [weak self] in
                guard let self, self.requestID == id, self.panelState.isVisible, self.panelState.isStreaming else { return }
                self.panelState.outputText = partial
                self.panelController?.resizeToFit(near: capture.anchorCocoaRect)
            }
        }

        activeTask = Task { [weak self] in
            guard let self else { return }
            do {
                let result = try await self.llmService.process(
                    text: textSnapshot,
                    task: taskKind,
                    tone: tone,
                    settings: settingsSnapshot,
                    extraContext: combinedContext,
                    onPartial: showWhenComplete ? nil : streamPreview
                )

                guard !Task.isCancelled else { return }
                if showWhenComplete {
                    guard let latest = self.currentInput(matching: capture) else {
                        self.cancelBackgroundRequest()
                        return
                    }
                    self.currentCapture = latest
                }
                self.storeCache(key: cacheKey, result: result)
                self.panelState.outputText = result.outputText
                self.panelState.isStreaming = false
                self.panelState.latencyMs = result.latencyMs
                self.panelState.engineLabel = result.engineLabel
                self.panelState.isNoChangeNeeded = (taskKind == .polishEn && TextClassifier.isPracticallyEqual(result.outputText, textSnapshot))
                if showWhenComplete {
                    self.panelState.isVisible = true
                    self.panelController?.show(near: self.currentCapture?.anchorCocoaRect)
                } else {
                    self.panelController?.resizeToFit(near: capture.anchorCocoaRect)
                }
                self.lastStatusMessage = "\(taskKind.badgeLabel) · \(result.latencyMs) ms"
            } catch is CancellationError {
                return
            } catch {
                guard !Task.isCancelled else { return }
                if showWhenComplete {
                    self.cancelBackgroundRequest()
                    self.lastStatusMessage = "自动处理失败，请用快捷键重试"
                    return
                }
                self.panelState.isStreaming = false
                self.panelState.errorMessage = error.localizedDescription
                self.panelController?.resizeToFit(near: capture.anchorCocoaRect)
            }
        }
    }

    private func showPermissionRequiredPanel() {
        panelState.sourceText = ""
        panelState.outputText = ""
        panelState.isStreaming = false
        panelState.isNoChangeNeeded = false
        panelState.errorMessage = "需要 macOS「辅助功能」权限才能读取和替换输入框文本。请点击下方按钮前往系统设置勾选 ZMType。"
        panelState.isVisible = true
        panelController?.show(near: nil)
    }

    private func storeCache(key: CacheKey, result: LLMProcessResult) {
        if cache[key] == nil {
            cacheOrder.append(key)
        }
        cache[key] = result
        if cacheOrder.count > maxCacheEntries, let oldest = cacheOrder.first {
            cacheOrder.removeFirst()
            cache.removeValue(forKey: oldest)
        }
    }

    // MARK: - Wiring

    private static func buildCombinedExtraContext(quotedReplyContext: String, manualExtraContext: String) -> String {
        let hasQuote = !quotedReplyContext.isEmpty
        let hasManual = !manualExtraContext.isEmpty
        if !hasQuote && !hasManual { return "" }
        if hasQuote && !hasManual {
            return "Message I am replying to:\n\"\(quotedReplyContext)\""
        }
        if !hasQuote && hasManual {
            return manualExtraContext
        }
        return "Message I am replying to:\n\"\(quotedReplyContext)\"\n\nAdditional user note:\n\(manualExtraContext)"
    }

    private func setupPanelController() {
        let controller = FloatingPanelController(
            state: panelState,
            onAccept: { [weak self] in self?.acceptSuggestion() },
            onDismiss: { [weak self] in self?.dismissPanel(recordDismissed: true) },
            onPauseCurrentMessage: { [weak self] in self?.pauseCurrentMessageAutoTranslate() },
            onCopy: { [weak self] in self?.copySuggestion() },
            onRegenerate: { [weak self] in self?.regenerate() },
            onSelectTone: { [weak self] tone in self?.switchTone(tone) },
            onToggleAdvanced: { [weak self] in self?.toggleAdvancedPrompt() },
            onApplyExtraContext: { [weak self] ctx in self?.applyExtraContext(ctx) },
            onQuoteAsReplyContext: { [weak self] in self?.quoteCurrentSourceAsReplyContext() },
            onClearQuotedReplyContext: { [weak self] in self?.clearQuotedReplyContext(regenerateIfWriting: true) },
            onOpenSettings: { [weak self] in self?.openSettingsWindow() },
            onRequestPermission: { [weak self] in self?.requestAccessibilityPermission() }
        )
        self.panelController = controller
        self.selectionBadgeController = SelectionBadgeController { [weak self] in
            self?.onSelectionBadgeClicked()
        }
    }

    private func setupHotkey() {
        hotkeyManager.register(preset: settings.hotkeyPreset) { [weak self] in
            self?.triggerManual()
        }
    }

    private func setupFocusMonitor() {
        focusMonitor.shouldMonitorAutoTrigger = { [weak self] in
            guard let self else { return false }
            return self.settings.autoTriggerEnabled && !self.isPerformingSyntheticOperation && !self.panelState.isVisible
        }
        focusMonitor.shouldMonitorSelectionTrigger = { [weak self] in
            guard let self else { return false }
            return self.settings.selectionTriggerMode != .hotkeyOnly && !self.isPerformingSyntheticOperation
        }
        focusMonitor.pauseDelayProvider = { [weak self] in
            self?.settings.firstPauseCheckSec ?? 1.0
        }
        focusMonitor.onPauseCancelled = { [weak self] in
            self?.cancelBackgroundRequest()
        }
        focusMonitor.isPanelVisible = { [weak self] in
            self?.panelState.isVisible ?? false
        }
        focusMonitor.isPanelVisibleAndReadyToAccept = { [weak self] in
            self?.panelState.canAccept ?? false
        }
        focusMonitor.isPanelReadOnly = { [weak self] in
            self?.panelState.isReadOnly ?? false
        }
        focusMonitor.isEditingAdvancedPrompt = { [weak self] in
            guard let self else { return false }
            return self.panelState.isVisible && self.panelState.isAdvancedExpanded
        }
        focusMonitor.isPointInsideBadge = { [weak self] pt in
            self?.selectionBadgeController?.contains(cocoaPoint: pt) ?? false
        }
        focusMonitor.onMouseSelectionEnded = { [weak self] pt in
            self?.handleMouseSelectionEnded(at: pt)
        }
        focusMonitor.onDismissSelectionBadge = { [weak self] in
            self?.dismissSelectionBadge()
        }
        focusMonitor.onPauseTriggered = { [weak self] in
            self?.triggerFromPause()
        }
        focusMonitor.onForegroundAppChanged = { [weak self] in
            self?.clearPausedMessageScope()
        }
        focusMonitor.onPotentialMessageSubmitOrSwitch = { [weak self] in
            self?.schedulePauseScopeRecheck()
        }
        focusMonitor.onUserActivityChanged = { [weak self] in
            guard let self, self.panelState.isVisible, !self.isPerformingSyntheticOperation else { return }
            self.dismissPanel(recordDismissed: false)
        }
        focusMonitor.onPanelKeyDecision = { [weak self] decision in
            guard let self else { return }
            switch decision {
            case .acceptSuggestion:
                self.acceptSuggestion()
            case .dismissPanel:
                self.dismissPanel(recordDismissed: true)
            case .userTypedWhilePanelVisible:
                self.dismissPanel(recordDismissed: false)
            case .passThrough:
                break
            }
        }
        focusMonitor.start()
    }

    private func startPermissionWatcher() {
        permissionTimer?.invalidate()
        permissionTimer = Timer.scheduledTimer(withTimeInterval: 1.5, repeats: true) { [weak self] _ in
            Task { @MainActor [weak self] in
                self?.refreshAccessibilityStatus()
            }
        }
    }
}
