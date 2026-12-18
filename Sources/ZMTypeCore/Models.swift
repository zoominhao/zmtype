import Foundation

public enum LLMEngineKind: String, CaseIterable, Codable, Identifiable, Sendable {
    case openAICompatible
    case anthropic
    case ollama

    public var id: String { rawValue }

    public var displayName: String {
        switch self {
        case .openAICompatible: return "OpenAI 兼容 API（支持自定义代理）"
        case .anthropic: return "Anthropic Claude API"
        case .ollama: return "本地 Ollama（离线免 Key）"
        }
    }

    public var shortName: String {
        switch self {
        case .openAICompatible: return "OpenAI API"
        case .anthropic: return "Claude"
        case .ollama: return "Ollama"
        }
    }
}

public struct CustomAPIProfile: Identifiable, Codable, Equatable, Sendable {
    public var id: UUID
    public var name: String
    public var baseURL: String
    public var apiKey: String
    public var model: String
    public var presetModels: [String]

    public init(
        id: UUID = UUID(),
        name: String,
        baseURL: String,
        apiKey: String = "",
        model: String,
        presetModels: [String] = []
    ) {
        self.id = id
        self.name = name
        self.baseURL = baseURL
        self.apiKey = apiKey
        self.model = model
        self.presetModels = presetModels
    }

    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        id = try c.decodeIfPresent(UUID.self, forKey: .id) ?? UUID()
        name = try c.decodeIfPresent(String.self, forKey: .name) ?? "自定义配置"
        baseURL = try c.decodeIfPresent(String.self, forKey: .baseURL) ?? "https://api.openai.com/v1"
        apiKey = try c.decodeIfPresent(String.self, forKey: .apiKey) ?? ""
        model = try c.decodeIfPresent(String.self, forKey: .model) ?? "gpt-4o-mini"
        presetModels = try c.decodeIfPresent([String].self, forKey: .presetModels) ?? []
    }
}

public enum WritingTone: String, CaseIterable, Codable, Identifiable, Sendable {
    case casual
    case professional
    case concise

    public var id: String { rawValue }

    public var shortLabel: String {
        switch self {
        case .casual: return "日常"
        case .professional: return "正式"
        case .concise: return "精简"
        }
    }

    public var displayName: String {
        switch self {
        case .casual: return "Casual · 日常自然（Slack / 聊天）"
        case .professional: return "Professional · 职场正式（邮件 / 文档）"
        case .concise: return "Concise · 精简直接（短消息 / 评论）"
        }
    }

    public var promptGuidance: String {
        switch self {
        case .casual:
            return "Natural, friendly, conversational English suitable for Slack or daily team chat."
        case .professional:
            return "Clear, polite, polished professional English suitable for emails, PRs, or cross-team docs."
        case .concise:
            return "Brief, direct, crisp English with zero filler words while keeping the exact meaning."
        }
    }
}

public enum TextTaskKind: String, Codable, Equatable, Sendable {
    case translateZhToEn
    case polishEn
    case translateEnToZh
    case explainWordEnToZh

    public var badgeLabel: String {
        switch self {
        case .translateZhToEn: return "中 → 英"
        case .polishEn: return "英文润色"
        case .translateEnToZh: return "英 → 中"
        case .explainWordEnToZh: return "词义解析"
        }
    }

    public var iconName: String {
        switch self {
        case .translateZhToEn: return "character.book.closed"
        case .polishEn: return "sparkles"
        case .translateEnToZh: return "globe"
        case .explainWordEnToZh: return "text.book.closed"
        }
    }

    public var isReadMode: Bool {
        self == .translateEnToZh || self == .explainWordEnToZh
    }
}

public enum SelectionTranslateTriggerMode: String, CaseIterable, Codable, Identifiable, Sendable {
    case hotkeyOnly
    case miniIcon
    case directPopup

    public var id: String { rawValue }

    public var displayName: String {
        switch self {
        case .hotkeyOnly: return "仅全局快捷键触发（不自动弹划词浮窗）"
        case .miniIcon: return "划词后显示迷你角标 ✦，点击翻译（推荐）"
        case .directPopup: return "划词后直接弹出翻译浮窗"
        }
    }

    public var shortLabel: String {
        switch self {
        case .hotkeyOnly: return "仅快捷键"
        case .miniIcon: return "迷你角标"
        case .directPopup: return "直接浮窗"
        }
    }
}

public enum HotkeyPreset: String, CaseIterable, Codable, Identifiable, Sendable {
    case optionSpace
    case commandShiftE
    case controlOptionSpace
    case commandShiftJ

    public var id: String { rawValue }

    public var displayName: String {
        switch self {
        case .optionSpace: return "⌥ Space（推荐）"
        case .commandShiftE: return "⌘ ⇧ E"
        case .controlOptionSpace: return "⌃ ⌥ Space"
        case .commandShiftJ: return "⌘ ⇧ J"
        }
    }

    public var shortLabel: String {
        switch self {
        case .optionSpace: return "⌥Space"
        case .commandShiftE: return "⌘⇧E"
        case .controlOptionSpace: return "⌃⌥Space"
        case .commandShiftJ: return "⌘⇧J"
        }
    }

    /// Carbon virtual key code (kVK_*)
    public var keyCode: UInt32 {
        switch self {
        case .optionSpace, .controlOptionSpace: return 49 // kVK_Space
        case .commandShiftE: return 14 // kVK_ANSI_E
        case .commandShiftJ: return 38 // kVK_ANSI_J
        }
    }

    /// Carbon modifier flags (cmdKey=256, shiftKey=512, optionKey=2048, controlKey=4096)
    public var carbonModifiers: UInt32 {
        switch self {
        case .optionSpace: return 2048
        case .commandShiftE, .commandShiftJ: return 256 | 512
        case .controlOptionSpace: return 4096 | 2048
        }
    }
}

public struct SupportedAppDefinition: Identifiable, Equatable, Sendable {
    public let id: String
    public let displayName: String
    public let category: String
    public let bundleIDs: [String]

    public var bundleDisplayLabel: String {
        bundleIDs.joined(separator: " / ")
    }

    public init(id: String, displayName: String, category: String, bundleIDs: [String]) {
        self.id = id
        self.displayName = displayName
        self.category = category
        self.bundleIDs = bundleIDs
    }
}

public struct AppSettings: Codable, Equatable, Sendable {
    public static let supportedApps: [SupportedAppDefinition] = [
        // 沟通聊天
        SupportedAppDefinition(id: "slack", displayName: "Slack", category: "沟通聊天", bundleIDs: ["com.tinyspeck.slackmacgap"]),
        SupportedAppDefinition(id: "teams", displayName: "Microsoft Teams", category: "沟通聊天", bundleIDs: ["com.microsoft.teams2", "com.microsoft.teams"]),
        SupportedAppDefinition(id: "discord", displayName: "Discord", category: "沟通聊天", bundleIDs: ["com.hnc.Discord"]),
        SupportedAppDefinition(id: "wechat", displayName: "微信 / WeChat", category: "沟通聊天", bundleIDs: ["com.tencent.xinWeChat"]),
        SupportedAppDefinition(id: "feishu", displayName: "飞书 / Lark", category: "沟通聊天", bundleIDs: ["com.electron.lark", "com.bytedance.lark"]),
        SupportedAppDefinition(id: "dingtalk", displayName: "钉钉 / DingTalk", category: "沟通聊天", bundleIDs: ["com.alibaba.DingTalkMac"]),
        SupportedAppDefinition(id: "telegram", displayName: "Telegram", category: "沟通聊天", bundleIDs: ["ru.keepcoder.Telegram", "org.telegram.desktop"]),
        SupportedAppDefinition(id: "whatsapp", displayName: "WhatsApp", category: "沟通聊天", bundleIDs: ["net.whatsapp.WhatsApp"]),
        SupportedAppDefinition(id: "messages", displayName: "信息 / Messages", category: "沟通聊天", bundleIDs: ["com.apple.MobileSMS"]),
        SupportedAppDefinition(id: "qq", displayName: "QQ", category: "沟通聊天", bundleIDs: ["com.tencent.qq"]),

        // 浏览器
        SupportedAppDefinition(id: "safari", displayName: "Safari", category: "浏览器", bundleIDs: ["com.apple.Safari"]),
        SupportedAppDefinition(id: "chrome", displayName: "Google Chrome", category: "浏览器", bundleIDs: ["com.google.Chrome"]),
        SupportedAppDefinition(id: "edge", displayName: "Microsoft Edge", category: "浏览器", bundleIDs: ["com.microsoft.edgemac"]),
        SupportedAppDefinition(id: "arc", displayName: "Arc", category: "浏览器", bundleIDs: ["company.thebrowser.Browser"]),
        SupportedAppDefinition(id: "firefox", displayName: "Mozilla Firefox", category: "浏览器", bundleIDs: ["org.mozilla.firefox"]),
        SupportedAppDefinition(id: "brave", displayName: "Brave", category: "浏览器", bundleIDs: ["com.brave.Browser"]),

        // 邮件与文档
        SupportedAppDefinition(id: "mail", displayName: "邮件 / Mail", category: "邮件与文档", bundleIDs: ["com.apple.mail"]),
        SupportedAppDefinition(id: "outlook", displayName: "Microsoft Outlook", category: "邮件与文档", bundleIDs: ["com.microsoft.Outlook"]),
        SupportedAppDefinition(id: "notion", displayName: "Notion", category: "邮件与文档", bundleIDs: ["notion.id"]),
        SupportedAppDefinition(id: "linear", displayName: "Linear", category: "邮件与文档", bundleIDs: ["com.linear"]),
        SupportedAppDefinition(id: "obsidian", displayName: "Obsidian", category: "邮件与文档", bundleIDs: ["md.obsidian"]),
        SupportedAppDefinition(id: "notes", displayName: "备忘录 / Notes", category: "邮件与文档", bundleIDs: ["com.apple.Notes"]),
        SupportedAppDefinition(id: "word", displayName: "Microsoft Word", category: "邮件与文档", bundleIDs: ["com.microsoft.Word"]),
        SupportedAppDefinition(id: "powerpoint", displayName: "Microsoft PowerPoint", category: "邮件与文档", bundleIDs: ["com.microsoft.Powerpoint"]),
        SupportedAppDefinition(id: "wps", displayName: "WPS Office", category: "邮件与文档", bundleIDs: ["com.kingsoft.wpsoffice.mac"]),

        // 开发工具
        SupportedAppDefinition(id: "vscode", displayName: "Visual Studio Code", category: "开发工具", bundleIDs: ["com.microsoft.VSCode"]),
        SupportedAppDefinition(id: "cursor", displayName: "Cursor", category: "开发工具", bundleIDs: ["com.todesktop.230313mzl4w4u92"]),
        SupportedAppDefinition(id: "xcode", displayName: "Xcode", category: "开发工具", bundleIDs: ["com.apple.dt.Xcode"]),
        SupportedAppDefinition(id: "rider", displayName: "JetBrains Rider", category: "开发工具", bundleIDs: ["com.jetbrains.rider"]),
        SupportedAppDefinition(id: "idea", displayName: "IntelliJ IDEA", category: "开发工具", bundleIDs: ["com.jetbrains.intellij"]),
        SupportedAppDefinition(id: "sublime", displayName: "Sublime Text", category: "开发工具", bundleIDs: ["com.sublimetext.4", "com.sublimetext.3"])
    ]

    public static let defaultEnabledBundleIDs: [String] = [
        "com.tinyspeck.slackmacgap"
    ]

    public static let defaultOpenAIPresetModels: [String] = [
        "gpt-4o-mini",
        "gpt-4.1-mini",
        "gpt-4.1",
        "deepseek-chat"
    ]

    // Engine configuration
    public var engineKind: LLMEngineKind = .openAICompatible

    // OpenAI-compatible active fields + saved multi-gateway profiles (stored locally only)
    public var openAIBaseURL: String = "https://api.openai.com/v1"
    public var openAIAPIKey: String = ""
    public var openAIModel: String = "gpt-4o-mini"
    public var openAIPresetModels: [String] = AppSettings.defaultOpenAIPresetModels
    public var customProfiles: [CustomAPIProfile] = []
    public var selectedProfileID: UUID? = nil

    public var anthropicBaseURL: String = "https://api.anthropic.com"
    public var anthropicAPIKey: String = ""
    public var anthropicModel: String = "claude-sonnet-4-5"

    public var ollamaBaseURL: String = "http://127.0.0.1:11434"
    public var ollamaModel: String = "qwen2.5:7b"

    // Trigger & interaction
    public var autoTriggerEnabled: Bool = true
    public static let pauseDelayRange = 0.5...15.0
    public static let periodPauseDelayRange = 0.1...10.0
    public var pauseDelaySec: Double = 3.0
    public var periodPauseDelaySec: Double = 1.0

    public var firstPauseCheckSec: Double { min(pauseDelaySec, periodPauseDelaySec) }

    public func remainingPauseSec(for text: String, elapsed: Double) -> Double {
        let last = text.trimmingCharacters(in: .whitespacesAndNewlines).last
        let delay: Double
        switch last {
        case "。", ".", "！", "!", "？", "?": delay = periodPauseDelaySec
        default: delay = pauseDelaySec
        }
        return max(0, delay - elapsed)
    }

    public var hotkeyPreset: HotkeyPreset = .optionSpace
    public var defaultTone: WritingTone = .casual
    public var preferPasteReplacement: Bool = false
    public var autoPolishEnglish: Bool = true
    public var minEnglishWordsForAutoPolish: Int = 3
    public var minChineseCharsForAutoTranslate: Int = 2
    public var selectionTriggerMode: SelectionTranslateTriggerMode = .miniIcon
    public var selectionOnlyInEnabledApps: Bool = true

    // Context & opt-in app allowlist
    public var globalGlossary: String = ""
    public var userProfileContext: String = ""
    public var enabledBundleIDs: [String] = AppSettings.defaultEnabledBundleIDs
    public var customSupportedBundleIDs: [String] = []

    public init() {}

    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        let d = AppSettings()

        if let rawKind = try c.decodeIfPresent(String.self, forKey: .engineKind),
           let parsedKind = LLMEngineKind(rawValue: rawKind) {
            engineKind = parsedKind
        } else {
            engineKind = d.engineKind
        }

        openAIBaseURL = try c.decodeIfPresent(String.self, forKey: .openAIBaseURL) ?? d.openAIBaseURL
        openAIAPIKey = try c.decodeIfPresent(String.self, forKey: .openAIAPIKey) ?? d.openAIAPIKey
        openAIModel = try c.decodeIfPresent(String.self, forKey: .openAIModel) ?? d.openAIModel
        openAIPresetModels = try c.decodeIfPresent([String].self, forKey: .openAIPresetModels) ?? d.openAIPresetModels
        customProfiles = try c.decodeIfPresent([CustomAPIProfile].self, forKey: .customProfiles) ?? d.customProfiles
        selectedProfileID = try c.decodeIfPresent(UUID.self, forKey: .selectedProfileID)

        anthropicBaseURL = try c.decodeIfPresent(String.self, forKey: .anthropicBaseURL) ?? d.anthropicBaseURL
        anthropicAPIKey = try c.decodeIfPresent(String.self, forKey: .anthropicAPIKey) ?? d.anthropicAPIKey
        anthropicModel = try c.decodeIfPresent(String.self, forKey: .anthropicModel) ?? d.anthropicModel
        ollamaBaseURL = try c.decodeIfPresent(String.self, forKey: .ollamaBaseURL) ?? d.ollamaBaseURL
        ollamaModel = try c.decodeIfPresent(String.self, forKey: .ollamaModel) ?? d.ollamaModel
        autoTriggerEnabled = try c.decodeIfPresent(Bool.self, forKey: .autoTriggerEnabled) ?? d.autoTriggerEnabled
        let pauseDelay = try c.decodeIfPresent(Double.self, forKey: .pauseDelaySec) ?? d.pauseDelaySec
        pauseDelaySec = min(Self.pauseDelayRange.upperBound, max(Self.pauseDelayRange.lowerBound, pauseDelay))
        let periodDelay = try c.decodeIfPresent(Double.self, forKey: .periodPauseDelaySec) ?? d.periodPauseDelaySec
        periodPauseDelaySec = min(Self.periodPauseDelayRange.upperBound, max(Self.periodPauseDelayRange.lowerBound, periodDelay))
        hotkeyPreset = try c.decodeIfPresent(HotkeyPreset.self, forKey: .hotkeyPreset) ?? d.hotkeyPreset
        defaultTone = try c.decodeIfPresent(WritingTone.self, forKey: .defaultTone) ?? d.defaultTone
        preferPasteReplacement = try c.decodeIfPresent(Bool.self, forKey: .preferPasteReplacement) ?? d.preferPasteReplacement
        autoPolishEnglish = try c.decodeIfPresent(Bool.self, forKey: .autoPolishEnglish) ?? d.autoPolishEnglish
        minEnglishWordsForAutoPolish = try c.decodeIfPresent(Int.self, forKey: .minEnglishWordsForAutoPolish) ?? d.minEnglishWordsForAutoPolish
        minChineseCharsForAutoTranslate = try c.decodeIfPresent(Int.self, forKey: .minChineseCharsForAutoTranslate) ?? d.minChineseCharsForAutoTranslate
        selectionTriggerMode = try c.decodeIfPresent(SelectionTranslateTriggerMode.self, forKey: .selectionTriggerMode) ?? d.selectionTriggerMode
        selectionOnlyInEnabledApps = try c.decodeIfPresent(Bool.self, forKey: .selectionOnlyInEnabledApps) ?? d.selectionOnlyInEnabledApps
        globalGlossary = try c.decodeIfPresent(String.self, forKey: .globalGlossary) ?? d.globalGlossary
        userProfileContext = try c.decodeIfPresent(String.self, forKey: .userProfileContext) ?? d.userProfileContext
        enabledBundleIDs = try c.decodeIfPresent([String].self, forKey: .enabledBundleIDs) ?? d.enabledBundleIDs
        customSupportedBundleIDs = try c.decodeIfPresent([String].self, forKey: .customSupportedBundleIDs) ?? d.customSupportedBundleIDs
    }

    public var activeProfile: CustomAPIProfile? {
        guard let selectedProfileID else { return nil }
        return customProfiles.first(where: { $0.id == selectedProfileID })
    }

    public mutating func selectProfile(_ profileID: UUID?) {
        selectedProfileID = profileID
        guard let profileID,
              let profile = customProfiles.first(where: { $0.id == profileID }) else {
            return
        }
        openAIBaseURL = profile.baseURL
        openAIAPIKey = profile.apiKey
        openAIModel = profile.model
        if !profile.presetModels.isEmpty {
            openAIPresetModels = profile.presetModels
        }
    }

    /// Keeps the currently selected profile synchronized when the user edits Base URL, API Key, or Model.
    public mutating func syncActiveProfileFromFields() {
        guard let selectedProfileID,
              let idx = customProfiles.firstIndex(where: { $0.id == selectedProfileID }) else {
            return
        }
        customProfiles[idx].baseURL = openAIBaseURL
        customProfiles[idx].apiKey = openAIAPIKey
        customProfiles[idx].model = openAIModel
        customProfiles[idx].presetModels = openAIPresetModels
    }

    @discardableResult
    public mutating func saveCurrentAsProfile(named rawName: String) -> CustomAPIProfile {
        let trimmedName = rawName.trimmingCharacters(in: .whitespacesAndNewlines)
        let name = trimmedName.isEmpty ? "自定义配置 \(customProfiles.count + 1)" : trimmedName
        let profile = CustomAPIProfile(
            name: name,
            baseURL: openAIBaseURL,
            apiKey: openAIAPIKey,
            model: openAIModel,
            presetModels: openAIPresetModels
        )
        customProfiles.append(profile)
        selectedProfileID = profile.id
        return profile
    }

    public mutating func deleteSelectedProfile() {
        guard let selectedProfileID else { return }
        customProfiles.removeAll { $0.id == selectedProfileID }
        self.selectedProfileID = customProfiles.first?.id
        if let nextID = self.selectedProfileID {
            selectProfile(nextID)
        }
    }

    public var activeModelLabel: String {
        switch engineKind {
        case .openAICompatible:
            let m = openAIModel.trimmingCharacters(in: .whitespacesAndNewlines)
            let modelName = m.isEmpty ? "OpenAI API" : m
            if let profileName = activeProfile?.name, !profileName.isEmpty {
                return "\(profileName) · \(modelName)"
            }
            return modelName
        case .anthropic:
            let m = anthropicModel.trimmingCharacters(in: .whitespacesAndNewlines)
            return m.isEmpty ? "Claude" : m
        case .ollama:
            let m = ollamaModel.trimmingCharacters(in: .whitespacesAndNewlines)
            return "Ollama · \(m.isEmpty ? "qwen2.5:7b" : m)"
        }
    }

    public var isActiveEngineConfigured: Bool {
        switch engineKind {
        case .openAICompatible:
            return !openAIAPIKey.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty
                && !openAIBaseURL.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty
        case .anthropic:
            return !anthropicAPIKey.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty
        case .ollama:
            return !ollamaBaseURL.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty
                && !ollamaModel.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty
        }
    }

    public func isBundleEnabledForAutoTrigger(_ bundleID: String?) -> Bool {
        guard let id = bundleID?.trimmingCharacters(in: .whitespacesAndNewlines), !id.isEmpty else {
            return false
        }
        if id.caseInsensitiveCompare("com.zoomin.zmtype") == .orderedSame {
            return false
        }
        return enabledBundleIDs.contains { $0.caseInsensitiveCompare(id) == .orderedSame }
    }

    public func isSupportedAppEnabled(_ app: SupportedAppDefinition) -> Bool {
        app.bundleIDs.contains { isBundleEnabledForAutoTrigger($0) }
    }

    public mutating func setSupportedAppEnabled(_ app: SupportedAppDefinition, enabled: Bool) {
        for bundleID in app.bundleIDs {
            setBundleEnabled(bundleID, enabled: enabled)
        }
    }

    public mutating func setBundleEnabled(_ rawBundleID: String, enabled: Bool) {
        let trimmed = rawBundleID.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty,
              trimmed.caseInsensitiveCompare("com.zoomin.zmtype") != .orderedSame else {
            return
        }
        if enabled {
            if !enabledBundleIDs.contains(where: { $0.caseInsensitiveCompare(trimmed) == .orderedSame }) {
                enabledBundleIDs.append(trimmed)
            }
        } else {
            enabledBundleIDs.removeAll { $0.caseInsensitiveCompare(trimmed) == .orderedSame }
        }
    }

    public mutating func addCustomSupportedApp(_ rawBundleID: String, enableImmediately: Bool = true) {
        let trimmed = rawBundleID.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty,
              trimmed.caseInsensitiveCompare("com.zoomin.zmtype") != .orderedSame else {
            return
        }

        if let builtin = AppSettings.supportedApps.first(where: { app in
            app.bundleIDs.contains { $0.caseInsensitiveCompare(trimmed) == .orderedSame }
        }) {
            if enableImmediately {
                setSupportedAppEnabled(builtin, enabled: true)
            }
            return
        }

        if !customSupportedBundleIDs.contains(where: { $0.caseInsensitiveCompare(trimmed) == .orderedSame }) {
            customSupportedBundleIDs.append(trimmed)
        }
        if enableImmediately {
            setBundleEnabled(trimmed, enabled: true)
        }
    }

    public mutating func removeCustomSupportedApp(_ rawBundleID: String) {
        let trimmed = rawBundleID.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return }
        customSupportedBundleIDs.removeAll { $0.caseInsensitiveCompare(trimmed) == .orderedSame }
        setBundleEnabled(trimmed, enabled: false)
    }

    public var enabledAppsSummary: String {
        var names: [String] = []
        for app in AppSettings.supportedApps where isSupportedAppEnabled(app) {
            names.append(app.displayName)
        }
        for custom in customSupportedBundleIDs where isBundleEnabledForAutoTrigger(custom) {
            names.append(custom)
        }
        if names.isEmpty {
            return "未勾选任何应用"
        }
        if names.count <= 2 {
            return names.joined(separator: "、")
        }
        return "\(names[0])、\(names[1]) 等 \(names.count) 个"
    }

    public static var appSupportDirectory: URL {
        let base = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask).first
            ?? URL(fileURLWithPath: NSHomeDirectory()).appendingPathComponent("Library/Application Support")
        return base.appendingPathComponent("ZMType", isDirectory: true)
    }

    public static var settingsFileURL: URL {
        appSupportDirectory.appendingPathComponent("settings.json")
    }

    public static func load(from fileURL: URL = AppSettings.settingsFileURL) -> AppSettings {
        if let data = try? Data(contentsOf: fileURL),
           let decoded = try? JSONDecoder().decode(AppSettings.self, from: data) {
            return decoded
        }
        return AppSettings()
    }

    public func save(to fileURL: URL = AppSettings.settingsFileURL) {
        let dir = fileURL.deletingLastPathComponent()
        do {
            try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
            let encoder = JSONEncoder()
            encoder.outputFormatting = [.prettyPrinted, .sortedKeys]
            let data = try encoder.encode(self)
            try data.write(to: fileURL, options: .atomic)
            try FileManager.default.setAttributes([.posixPermissions: 0o600], ofItemAtPath: fileURL.path)
        } catch {
            // Non-fatal persistence failure
        }
    }
}
