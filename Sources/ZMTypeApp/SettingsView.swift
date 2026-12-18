import AppKit
import SwiftUI
import ZMTypeCore

struct SettingsView: View {
    @ObservedObject var coordinator: AppCoordinator

    @State private var revealSecret = false
    @State private var isTesting = false
    @State private var testResultMessage: String?
    @State private var testIsError = false
    @State private var isLoadingOllamaModels = false
    @State private var ollamaStatusMessage: String?
    @State private var newCustomBundleID = ""
    @State private var runningBundleIDs: Set<String> = []
    @State private var newProfileName = ""
    @State private var showAddProfileRow = false

    var body: some View {
        TabView {
            modelSettingsTab
                .tabItem {
                    Label("模型配置", systemImage: "cpu")
                }

            enabledAppsTab
                .tabItem {
                    Label("启用应用", systemImage: "checkmark.square")
                }

            triggerSettingsTab
                .tabItem {
                    Label("触发与交互", systemImage: "keyboard")
                }

            glossaryAndSystemTab
                .tabItem {
                    Label("术语与系统", systemImage: "shield.lefthalf.filled")
                }
        }
        .frame(width: 580, height: 600)
        .onAppear {
            refreshRunningBundleIDs()
        }
    }

    // MARK: - Tab 1: Model & Token Settings

    private var modelSettingsTab: some View {
        Form {
            Section("翻译与润色引擎") {
                Picker("AI 服务", selection: Binding(
                    get: { coordinator.settings.engineKind },
                    set: {
                        coordinator.settings.engineKind = $0
                        coordinator.saveSettings()
                    }
                )) {
                    ForEach(LLMEngineKind.allCases) { kind in
                        Text(kind.displayName).tag(kind)
                    }
                }

                switch coordinator.settings.engineKind {
                case .openAICompatible:
                    openAISection
                case .anthropic:
                    anthropicSection
                case .ollama:
                    ollamaSection
                }

                VStack(alignment: .leading, spacing: 8) {
                    Button {
                        runConnectionTest()
                    } label: {
                        if isTesting {
                            ProgressView().controlSize(.small)
                        } else {
                            Text("测试当前引擎连接")
                        }
                    }
                    .disabled(isTesting)

                    if let msg = testResultMessage {
                        Text(msg)
                            .font(.caption)
                            .foregroundStyle(testIsError ? .red : .green)
                            .textSelection(.enabled)
                            .fixedSize(horizontal: false, vertical: true)
                            .frame(maxWidth: .infinity, alignment: .leading)
                            .padding(8)
                            .background(
                                RoundedRectangle(cornerRadius: 6, style: .continuous)
                                    .fill((testIsError ? Color.red : Color.green).opacity(0.08))
                            )
                    }
                }
            }
        }
        .formStyle(.grouped)
    }

    @ViewBuilder
    private var openAISection: some View {
        // Multi-gateway local profile switcher (stored only in ~/Library/Application Support/ZMType/settings.json)
        HStack(spacing: 6) {
            Picker("配置方案", selection: Binding<UUID?>(
                get: { coordinator.settings.selectedProfileID },
                set: { newID in
                    coordinator.settings.selectProfile(newID)
                    coordinator.saveSettings()
                }
            )) {
                Text("直接填写（未保存方案）").tag(UUID?.none)
                ForEach(coordinator.settings.customProfiles) { profile in
                    Text(profile.name).tag(Optional(profile.id))
                }
            }

            Button {
                showAddProfileRow.toggle()
            } label: {
                Image(systemName: "plus")
            }
            .help("将当前网关、Key 和模型保存为一个新的配置方案")

            if coordinator.settings.selectedProfileID != nil {
                Button {
                    coordinator.settings.deleteSelectedProfile()
                    coordinator.saveSettings()
                } label: {
                    Image(systemName: "trash")
                }
                .help("删除当前选中的配置方案")
            }
        }

        if showAddProfileRow {
            HStack(spacing: 6) {
                TextField("方案名称（如：公司代理 / DeepSeek / OpenAI）", text: $newProfileName)
                    .textFieldStyle(.roundedBorder)
                Button("保存") {
                    coordinator.settings.saveCurrentAsProfile(named: newProfileName)
                    coordinator.saveSettings()
                    newProfileName = ""
                    showAddProfileRow = false
                }
                .buttonStyle(.borderedProminent)
                .controlSize(.small)
            }
        }

        TextField("Base URL", text: Binding(
            get: { coordinator.settings.openAIBaseURL },
            set: {
                coordinator.settings.openAIBaseURL = $0
                coordinator.settings.syncActiveProfileFromFields()
                coordinator.saveSettings()
            }
        ))
        .textFieldStyle(.roundedBorder)

        secretFieldRow(
            title: "API Key",
            binding: Binding(
                get: { coordinator.settings.openAIAPIKey },
                set: {
                    coordinator.settings.openAIAPIKey = $0
                    coordinator.settings.syncActiveProfileFromFields()
                    coordinator.saveSettings()
                }
            )
        )

        HStack(spacing: 6) {
            TextField("Model", text: Binding(
                get: { coordinator.settings.openAIModel },
                set: {
                    coordinator.settings.openAIModel = $0
                    coordinator.settings.syncActiveProfileFromFields()
                    coordinator.saveSettings()
                }
            ))
            .textFieldStyle(.roundedBorder)

            Menu("常用模型") {
                ForEach(coordinator.settings.openAIPresetModels, id: \.self) { preset in
                    Button {
                        coordinator.settings.openAIModel = preset
                        coordinator.settings.syncActiveProfileFromFields()
                        coordinator.saveSettings()
                    } label: {
                        HStack {
                            Text(preset)
                            if coordinator.settings.openAIModel == preset {
                                Image(systemName: "checkmark")
                            }
                        }
                    }
                }
                let trimmedModel = coordinator.settings.openAIModel.trimmingCharacters(in: .whitespacesAndNewlines)
                if !trimmedModel.isEmpty && !coordinator.settings.openAIPresetModels.contains(trimmedModel) {
                    Divider()
                    Button("将「\(trimmedModel)」加入常用模型") {
                        coordinator.settings.openAIPresetModels.append(trimmedModel)
                        coordinator.settings.syncActiveProfileFromFields()
                        coordinator.saveSettings()
                    }
                }
            }
            .fixedSize()
        }

        Text("支持 OpenAI、DeepSeek（https://api.deepseek.com/v1）、OpenRouter、企业内部 OpenAI 兼容代理等，可保存多套配置方案一键切换。")
            .font(.caption)
            .foregroundStyle(.secondary)
    }

    @ViewBuilder
    private var anthropicSection: some View {
        TextField("Base URL", text: Binding(
            get: { coordinator.settings.anthropicBaseURL },
            set: {
                coordinator.settings.anthropicBaseURL = $0
                coordinator.saveSettings()
            }
        ))
        .textFieldStyle(.roundedBorder)

        secretFieldRow(
            title: "Anthropic API Key",
            binding: Binding(
                get: { coordinator.settings.anthropicAPIKey },
                set: {
                    coordinator.settings.anthropicAPIKey = $0
                    coordinator.saveSettings()
                }
            )
        )

        TextField("Model", text: Binding(
            get: { coordinator.settings.anthropicModel },
            set: {
                coordinator.settings.anthropicModel = $0
                coordinator.saveSettings()
            }
        ))
        .textFieldStyle(.roundedBorder)

        Text("示例模型：claude-sonnet-4-5 / claude-haiku-4-5")
            .font(.caption)
            .foregroundStyle(.secondary)
    }

    @ViewBuilder
    private var ollamaSection: some View {
        TextField("Ollama 地址", text: Binding(
            get: { coordinator.settings.ollamaBaseURL },
            set: {
                coordinator.settings.ollamaBaseURL = $0
                coordinator.saveSettings()
            }
        ))
        .textFieldStyle(.roundedBorder)

        HStack(spacing: 6) {
            TextField("Model", text: Binding(
                get: { coordinator.settings.ollamaModel },
                set: {
                    coordinator.settings.ollamaModel = $0
                    coordinator.saveSettings()
                }
            ))
            .textFieldStyle(.roundedBorder)

            if !coordinator.ollamaModels.isEmpty {
                Menu("已装模型") {
                    ForEach(coordinator.ollamaModels, id: \.self) { model in
                        Button(model) {
                            coordinator.settings.ollamaModel = model
                            coordinator.saveSettings()
                        }
                    }
                }
                .fixedSize()
            }

            Button {
                fetchOllamaModels()
            } label: {
                if isLoadingOllamaModels {
                    ProgressView().controlSize(.small)
                } else {
                    Text("刷新列表")
                }
            }
            .disabled(isLoadingOllamaModels)
        }

        if let msg = ollamaStatusMessage {
            Text(msg)
                .font(.caption)
                .foregroundStyle(.secondary)
        }

        Text("本机安装 Ollama 后即可离线免费使用，推荐 qwen2.5:7b 或 gemma3:4b。")
            .font(.caption)
            .foregroundStyle(.secondary)
    }

    private func secretFieldRow(title: String, binding: Binding<String>) -> some View {
        HStack(spacing: 6) {
            Group {
                if revealSecret {
                    TextField(title, text: binding)
                } else {
                    SecureField(title, text: binding)
                }
            }
            .textFieldStyle(.roundedBorder)

            Button {
                revealSecret.toggle()
            } label: {
                Image(systemName: revealSecret ? "eye.slash" : "eye")
            }
            .help(revealSecret ? "隐藏 API Key" : "显示 API Key")
        }
    }

    // MARK: - Tab 2: Enabled Apps (Opt-in Allowlist)

    private var enabledAppsTab: some View {
        let totalApps = AppSettings.supportedApps.count + coordinator.settings.customSupportedBundleIDs.count
        let enabledCount = AppSettings.supportedApps.filter { coordinator.settings.isSupportedAppEnabled($0) }.count
            + coordinator.settings.customSupportedBundleIDs.filter { coordinator.settings.isBundleEnabledForAutoTrigger($0) }.count

        return VStack(alignment: .leading, spacing: 10) {
            VStack(alignment: .leading, spacing: 8) {
                HStack {
                    Text("按需勾选需要自动翻译的应用")
                        .font(.headline)
                    Spacer()
                    Text("已勾选 \(enabledCount) / \(totalApps)")
                        .font(.caption.weight(.semibold))
                        .foregroundStyle(Color.accentColor)
                        .padding(.horizontal, 8)
                        .padding(.vertical, 3)
                        .background(
                            Capsule(style: .continuous)
                                .fill(Color.accentColor.opacity(0.12))
                        )
                }

                Text("仅已勾选的应用会在打字停顿后自动弹出浮窗（密码框始终强制跳过）；未勾选的应用仍可随时按全局快捷键手动触发。")
                    .font(.caption)
                    .foregroundStyle(.secondary)

                HStack(spacing: 6) {
                    TextField("添加其他 App Bundle ID（如 com.example.app）", text: $newCustomBundleID)
                        .textFieldStyle(.roundedBorder)

                    Button("添加") {
                        addCustomSupportedApp(newCustomBundleID)
                        newCustomBundleID = ""
                    }
                    .disabled(newCustomBundleID.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty)

                    Menu("从已运行 App 添加") {
                        ForEach(runningAppsForPicker(), id: \.bundleID) { app in
                            Button("\(app.name) (\(app.bundleID))") {
                                addCustomSupportedApp(app.bundleID)
                            }
                        }
                    }
                    .fixedSize()
                }

                HStack(spacing: 8) {
                    Button("全选") {
                        for app in AppSettings.supportedApps {
                            coordinator.settings.setSupportedAppEnabled(app, enabled: true)
                        }
                        for custom in coordinator.settings.customSupportedBundleIDs {
                            coordinator.settings.setBundleEnabled(custom, enabled: true)
                        }
                        coordinator.saveSettings()
                    }
                    .controlSize(.small)

                    Button("全不选") {
                        coordinator.settings.enabledBundleIDs.removeAll()
                        coordinator.saveSettings()
                    }
                    .controlSize(.small)

                    Button("刷新运行状态") {
                        refreshRunningBundleIDs()
                    }
                    .controlSize(.small)

                    Spacer()
                }
            }
            .padding(.horizontal, 16)
            .padding(.top, 14)

            List {
                ForEach(AppSettings.supportedApps) { app in
                    let isRunning = app.bundleIDs.contains { runningBundleIDs.contains($0.lowercased()) }
                    HStack(spacing: 8) {
                        Toggle(isOn: Binding(
                            get: { coordinator.settings.isSupportedAppEnabled(app) },
                            set: { newValue in
                                coordinator.settings.setSupportedAppEnabled(app, enabled: newValue)
                                coordinator.saveSettings()
                            }
                        )) {
                            HStack(spacing: 6) {
                                Text(app.displayName)
                                    .font(.system(size: 12.5, weight: .medium))

                                Text(app.category)
                                    .font(.system(size: 10.5))
                                    .foregroundStyle(.secondary)
                                    .padding(.horizontal, 5)
                                    .padding(.vertical, 1.5)
                                    .background(
                                        RoundedRectangle(cornerRadius: 4, style: .continuous)
                                            .fill(Color.primary.opacity(0.06))
                                    )

                                if isRunning {
                                    Text("● 运行中")
                                        .font(.system(size: 10, weight: .semibold))
                                        .foregroundStyle(.green)
                                        .padding(.horizontal, 5)
                                        .padding(.vertical, 1.5)
                                        .background(
                                            Capsule(style: .continuous)
                                                .fill(Color.green.opacity(0.12))
                                        )
                                }
                            }
                        }
                        .toggleStyle(.checkbox)

                        Spacer(minLength: 6)

                        Text(app.bundleDisplayLabel)
                            .font(.system(size: 11, design: .monospaced))
                            .foregroundStyle(.tertiary)
                            .lineLimit(1)
                            .truncationMode(.middle)
                    }
                    .padding(.vertical, 2)
                }

                ForEach(coordinator.settings.customSupportedBundleIDs, id: \.self) { customID in
                    let isRunning = runningBundleIDs.contains(customID.lowercased())
                    HStack(spacing: 8) {
                        Toggle(isOn: Binding(
                            get: { coordinator.settings.isBundleEnabledForAutoTrigger(customID) },
                            set: { newValue in
                                coordinator.settings.setBundleEnabled(customID, enabled: newValue)
                                coordinator.saveSettings()
                            }
                        )) {
                            HStack(spacing: 6) {
                                Text(customID)
                                    .font(.system(size: 12.5, design: .monospaced))

                                Text("自定义")
                                    .font(.system(size: 10.5))
                                    .foregroundStyle(.secondary)
                                    .padding(.horizontal, 5)
                                    .padding(.vertical, 1.5)
                                    .background(
                                        RoundedRectangle(cornerRadius: 4, style: .continuous)
                                            .fill(Color.primary.opacity(0.06))
                                    )

                                if isRunning {
                                    Text("● 运行中")
                                        .font(.system(size: 10, weight: .semibold))
                                        .foregroundStyle(.green)
                                        .padding(.horizontal, 5)
                                        .padding(.vertical, 1.5)
                                        .background(
                                            Capsule(style: .continuous)
                                                .fill(Color.green.opacity(0.12))
                                        )
                                }
                            }
                        }
                        .toggleStyle(.checkbox)

                        Spacer(minLength: 6)

                        Button {
                            coordinator.settings.removeCustomSupportedApp(customID)
                            coordinator.saveSettings()
                        } label: {
                            Image(systemName: "minus.circle.fill")
                                .foregroundStyle(.secondary)
                        }
                        .buttonStyle(.plain)
                        .help("移除自定义应用")
                    }
                    .padding(.vertical, 2)
                }
            }
            .listStyle(.inset(alternatesRowBackgrounds: true))
        }
        .onAppear {
            refreshRunningBundleIDs()
        }
    }

    // MARK: - Tab 3: Trigger & Interaction

    private func pauseSlider(_ label: String, _ key: WritableKeyPath<AppSettings, Double>, range: ClosedRange<Double>) -> some View {
        VStack(alignment: .leading, spacing: 2) {
            HStack {
                Text(label)
                Spacer()
                Text(String(format: "%.1f 秒", coordinator.settings[keyPath: key]))
                    .monospacedDigit()
                    .foregroundStyle(.secondary)
            }
            Slider(value: Binding(
                get: { coordinator.settings[keyPath: key] },
                set: {
                    coordinator.settings[keyPath: key] = $0
                    coordinator.saveSettings()
                }
            ), in: range, step: 0.1)
            .disabled(!coordinator.settings.autoTriggerEnabled)
        }
    }

    private var triggerSettingsTab: some View {
        Form {
            Section("权限状态") {
                HStack {
                    if coordinator.accessibilityTrusted {
                        Label("已获得辅助功能（Accessibility）权限", systemImage: "checkmark.circle.fill")
                            .foregroundStyle(.green)
                    } else {
                        Label("尚未授予辅助功能权限", systemImage: "exclamationmark.triangle.fill")
                            .foregroundStyle(.orange)
                    }
                    Spacer()
                    Button("打开系统设置") {
                        coordinator.requestAccessibilityPermission()
                    }
                }
            }

            Section("触发方式") {
                Picker("全局快捷键（全应用通用）", selection: Binding(
                    get: { coordinator.settings.hotkeyPreset },
                    set: {
                        coordinator.settings.hotkeyPreset = $0
                        coordinator.saveSettings()
                    }
                )) {
                    ForEach(HotkeyPreset.allCases) { preset in
                        Text(preset.displayName).tag(preset)
                    }
                }

                Toggle("停顿后在后台翻译或润色，完成后弹出浮窗", isOn: Binding(
                    get: { coordinator.settings.autoTriggerEnabled },
                    set: {
                        coordinator.settings.autoTriggerEnabled = $0
                        coordinator.saveSettings()
                    }
                ))

                pauseSlider("普通停顿后等待", \.pauseDelaySec, range: AppSettings.pauseDelayRange)
                pauseSlider("句末标点后等待（中英文句号、感叹号、问号）", \.periodPauseDelaySec, range: AppSettings.periodPauseDelayRange)
            }

            Section("划词翻译（只读内容英译中 / 单词释义）") {
                Picker("鼠标划词触发方式", selection: Binding(
                    get: { coordinator.settings.selectionTriggerMode },
                    set: {
                        coordinator.settings.selectionTriggerMode = $0
                        coordinator.saveSettings()
                    }
                )) {
                    ForEach(SelectionTranslateTriggerMode.allCases) { mode in
                        Text(mode.displayName).tag(mode)
                    }
                }

                Toggle("仅在「启用应用」中响应鼠标划词（取消勾选则全应用生效）", isOn: Binding(
                    get: { coordinator.settings.selectionOnlyInEnabledApps },
                    set: {
                        coordinator.settings.selectionOnlyInEnabledApps = $0
                        coordinator.saveSettings()
                    }
                ))
                .disabled(coordinator.settings.selectionTriggerMode == .hotkeyOnly)

                Text("在 Slack 聊天记录、网页、邮件等只读区域划选英文即可翻译，点浮窗内「引用为回复上下文」可在下一次中文回复时自动带入语境。")
                    .font(.caption)
                    .foregroundStyle(.secondary)
            }

            Section("翻译与润色偏好") {
                Picker("默认英文语气", selection: Binding(
                    get: { coordinator.settings.defaultTone },
                    set: {
                        coordinator.settings.defaultTone = $0
                        coordinator.saveSettings()
                    }
                )) {
                    ForEach(WritingTone.allCases) { tone in
                        Text(tone.displayName).tag(tone)
                    }
                }

                Toggle("自动润色纯英文输入（停顿触发时）", isOn: Binding(
                    get: { coordinator.settings.autoPolishEnglish },
                    set: {
                        coordinator.settings.autoPolishEnglish = $0
                        coordinator.saveSettings()
                    }
                ))

                Stepper(
                    "停顿自动翻译最少中文字数：\(coordinator.settings.minChineseCharsForAutoTranslate)",
                    value: Binding(
                        get: { coordinator.settings.minChineseCharsForAutoTranslate },
                        set: {
                            coordinator.settings.minChineseCharsForAutoTranslate = $0
                            coordinator.saveSettings()
                        }
                    ),
                    in: 1...10
                )

                Stepper(
                    "停顿自动润色最少英文单词数：\(coordinator.settings.minEnglishWordsForAutoPolish)",
                    value: Binding(
                        get: { coordinator.settings.minEnglishWordsForAutoPolish },
                        set: {
                            coordinator.settings.minEnglishWordsForAutoPolish = $0
                            coordinator.saveSettings()
                        }
                    ),
                    in: 2...12
                )

                Toggle("始终通过剪贴板粘贴回填（保留 ⌘Z 撤销并兼容富文本）", isOn: Binding(
                    get: { coordinator.settings.preferPasteReplacement },
                    set: {
                        coordinator.settings.preferPasteReplacement = $0
                        coordinator.saveSettings()
                    }
                ))
            }
        }
        .formStyle(.grouped)
    }

    // MARK: - Tab 4: Glossary & System

    private var glossaryAndSystemTab: some View {
        Form {
            Section("全局常用术语表") {
                VStack(alignment: .leading, spacing: 6) {
                    Text("填写项目名、人名、技术缩写等，翻译与润色时自动保持准确拼写。")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                    TextEditor(text: Binding(
                        get: { coordinator.settings.globalGlossary },
                        set: {
                            coordinator.settings.globalGlossary = $0
                            coordinator.saveSettings()
                        }
                    ))
                    .font(.system(size: 12.5))
                    .frame(height: 96)
                    .scrollContentBackground(.hidden)
                    .padding(6)
                    .background(
                        RoundedRectangle(cornerRadius: 6, style: .continuous)
                            .fill(Color(nsColor: .textBackgroundColor))
                            .overlay(
                                RoundedRectangle(cornerRadius: 6, style: .continuous)
                                    .strokeBorder(Color.secondary.opacity(0.25), lineWidth: 1)
                            )
                    )
                    Text("示例：API / SDK / CI = Continuous Integration / PR = Pull Request")
                        .font(.caption2)
                        .foregroundStyle(.tertiary)
                }

                TextField(
                    "我的背景/角色（可选，如：游戏客户端程序，日常在 Slack 跨国协作）",
                    text: Binding(
                        get: { coordinator.settings.userProfileContext },
                        set: {
                            coordinator.settings.userProfileContext = $0
                            coordinator.saveSettings()
                        }
                    )
                )
                .textFieldStyle(.roundedBorder)
            }

            Section("系统集成") {
                Toggle("登录 macOS 时自动启动 ZMType", isOn: Binding(
                    get: { coordinator.launchAtLogin },
                    set: { coordinator.setLaunchAtLogin($0) }
                ))
            }
        }
        .formStyle(.grouped)
    }

    // MARK: - Helpers

    private func runConnectionTest() {
        isTesting = true
        testResultMessage = nil
        Task {
            let result = await coordinator.testConnection()
            isTesting = false
            switch result {
            case .success(let output):
                testIsError = false
                testResultMessage = output
            case .failure(let error):
                testIsError = true
                testResultMessage = error.localizedDescription
            }
        }
    }

    private func fetchOllamaModels() {
        isLoadingOllamaModels = true
        ollamaStatusMessage = nil
        Task {
            let result = await coordinator.refreshOllamaModels()
            isLoadingOllamaModels = false
            switch result {
            case .success(let models):
                ollamaStatusMessage = models.isEmpty
                    ? "已连接 Ollama，但未发现本地模型（可运行 ollama pull qwen2.5:7b）。"
                    : "已发现 \(models.count) 个本地模型。"
            case .failure(let error):
                ollamaStatusMessage = "无法连接 Ollama：\(error.localizedDescription)"
            }
        }
    }

    private func addCustomSupportedApp(_ raw: String) {
        let trimmed = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return }
        coordinator.settings.addCustomSupportedApp(trimmed, enableImmediately: true)
        coordinator.saveSettings()
    }

    private func refreshRunningBundleIDs() {
        runningBundleIDs = Set(
            NSWorkspace.shared.runningApplications
                .compactMap { $0.bundleIdentifier?.lowercased() }
        )
    }

    private func runningAppsForPicker() -> [(name: String, bundleID: String)] {
        NSWorkspace.shared.runningApplications
            .filter { $0.activationPolicy == .regular }
            .compactMap { app -> (String, String)? in
                guard let id = app.bundleIdentifier, id != "com.zoomin.zmtype" else { return nil }
                return (app.localizedName ?? id, id)
            }
            .sorted { $0.0.localizedCaseInsensitiveCompare($1.0) == .orderedAscending }
    }
}
