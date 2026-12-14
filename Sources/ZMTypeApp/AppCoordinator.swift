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

    var canAccept: Bool {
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

    let panelState = FloatingPanelState()

    private let llmService = LLMService()
    private let hotkeyManager = HotkeyManager()
    private let focusMonitor = FocusInputMonitor()
    private var panelController: FloatingPanelController?

    private var currentCapture: CapturedInput?
    private var activeTask: Task<Void, Never>?
    private var permissionTimer: Timer?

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
        panelController?.hide()
    }

    func saveSettings() {
        settings.save()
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
        lastDismissedSourceText = ""

        Task { @MainActor in
            isPerformingSyntheticOperation = true
            let capture = await AccessibilityTextAccessor.shared.captureForManualTrigger(settings: settings)
            isPerformingSyntheticOperation = false

            guard let capture else {
                lastStatusMessage = "未检测到当前输入框中的文本"
                return
            }

            let outcome = TextClassifier.classify(capture.text, isManualTrigger: true, settings: settings)
            switch outcome {
            case .process(let taskKind):
                presentAndProcess(capture: capture, taskKind: taskKind, tone: settings.defaultTone, bypassCache: false)
            case .skip(let reason):
                lastStatusMessage = "已跳过：\(reason)"
            }
        }
    }

    private func triggerFromPause() {
        guard settings.autoTriggerEnabled,
              !isPerformingSyntheticOperation,
              accessibilityTrusted else {
            return
        }

        // Anti-loop cooldown after a replacement
        if Date().timeIntervalSince(lastReplacedAt) < 1.8 {
            return
        }

        guard let capture = AccessibilityTextAccessor.shared.capturePassiveFromAX(settings: settings) else {
            return
        }

        let trimmed = capture.text.trimmingCharacters(in: .whitespacesAndNewlines)

        // Do not re-trigger on text we just wrote or text the user explicitly dismissed
        if TextClassifier.isPracticallyEqual(trimmed, lastReplacedText) {
            return
        }
        if TextClassifier.isPracticallyEqual(trimmed, lastDismissedSourceText) {
            return
        }
        if panelState.isVisible && TextClassifier.isPracticallyEqual(trimmed, panelState.sourceText) {
            return
        }

        let outcome = TextClassifier.classify(trimmed, isManualTrigger: false, settings: settings)
        guard case .process(let taskKind) = outcome else {
            return
        }

        presentAndProcess(capture: capture, taskKind: taskKind, tone: settings.defaultTone, bypassCache: false)
    }

    // MARK: - Panel Actions

    func switchTone(_ tone: WritingTone) {
        guard let capture = currentCapture else { return }
        guard tone != panelState.selectedTone || panelState.errorMessage != nil else { return }
        presentAndProcess(capture: capture, taskKind: panelState.taskKind, tone: tone, bypassCache: false)
    }

    func regenerate() {
        guard let capture = currentCapture else { return }
        presentAndProcess(capture: capture, taskKind: panelState.taskKind, tone: panelState.selectedTone, bypassCache: true)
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
        panelState.isVisible = false
        panelState.isStreaming = false
        panelController?.hide()
        currentCapture = nil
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
        bypassCache: Bool
    ) {
        activeTask?.cancel()
        currentCapture = capture

        panelState.sourceText = capture.text
        panelState.taskKind = taskKind
        panelState.selectedTone = tone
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
            model: settings.activeModelLabel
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
        panelState.isStreaming = true
        panelState.isVisible = true
        panelController?.show(near: capture.anchorCocoaRect)

        let settingsSnapshot = settings
        let textSnapshot = capture.text

        activeTask = Task { [weak self] in
            guard let self else { return }
            do {
                let result = try await self.llmService.process(
                    text: textSnapshot,
                    task: taskKind,
                    tone: tone,
                    settings: settingsSnapshot,
                    onPartial: { [weak self] partial in
                        Task { @MainActor [weak self] in
                            guard let self, !Task.isCancelled else { return }
                            self.panelState.outputText = partial
                            self.panelController?.resizeToFit(near: capture.anchorCocoaRect)
                        }
                    }
                )

                guard !Task.isCancelled else { return }
                self.storeCache(key: cacheKey, result: result)
                self.panelState.outputText = result.outputText
                self.panelState.isStreaming = false
                self.panelState.latencyMs = result.latencyMs
                self.panelState.engineLabel = result.engineLabel
                self.panelState.isNoChangeNeeded = (taskKind == .polishEn && TextClassifier.isPracticallyEqual(result.outputText, textSnapshot))
                self.panelController?.resizeToFit(near: capture.anchorCocoaRect)
                self.lastStatusMessage = "\(taskKind.badgeLabel) · \(result.latencyMs) ms"
            } catch is CancellationError {
                return
            } catch {
                guard !Task.isCancelled else { return }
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

    private func setupPanelController() {
        let controller = FloatingPanelController(
            state: panelState,
            onAccept: { [weak self] in self?.acceptSuggestion() },
            onDismiss: { [weak self] in self?.dismissPanel(recordDismissed: true) },
            onCopy: { [weak self] in self?.copySuggestion() },
            onRegenerate: { [weak self] in self?.regenerate() },
            onSelectTone: { [weak self] tone in self?.switchTone(tone) },
            onOpenSettings: { [weak self] in self?.openSettingsWindow() },
            onRequestPermission: { [weak self] in self?.requestAccessibilityPermission() }
        )
        self.panelController = controller
    }

    private func setupHotkey() {
        hotkeyManager.register(preset: settings.hotkeyPreset) { [weak self] in
            self?.triggerManual()
        }
    }

    private func setupFocusMonitor() {
        focusMonitor.shouldMonitorAutoTrigger = { [weak self] in
            guard let self else { return false }
            return self.settings.autoTriggerEnabled && !self.isPerformingSyntheticOperation
        }
        focusMonitor.pauseDelayProvider = { [weak self] in
            self?.settings.pauseDelaySec ?? 1.0
        }
        focusMonitor.isPanelVisible = { [weak self] in
            self?.panelState.isVisible ?? false
        }
        focusMonitor.isPanelVisibleAndReadyToAccept = { [weak self] in
            self?.panelState.canAccept ?? false
        }
        focusMonitor.onPauseTriggered = { [weak self] in
            self?.triggerFromPause()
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
