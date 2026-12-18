import AppKit
import SwiftUI
import ZMTypeCore

struct MenuBarView: View {
    @ObservedObject var coordinator: AppCoordinator
    let onOpenSettings: () -> Void

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            // Header
            HStack {
                Image(systemName: "wand.and.sparkles")
                    .font(.system(size: 15, weight: .semibold))
                    .foregroundStyle(Color.accentColor)
                Text("ZMType")
                    .font(.headline)
                Spacer()
                Text(coordinator.settings.activeModelLabel)
                    .font(.caption2)
                    .foregroundStyle(.secondary)
                    .lineLimit(1)
            }

            if !coordinator.accessibilityTrusted {
                VStack(alignment: .leading, spacing: 6) {
                    Label("未开启辅助功能权限", systemImage: "exclamationmark.triangle.fill")
                        .font(.caption.weight(.semibold))
                        .foregroundStyle(.orange)
                    Text("需要授权后才能监听输入框与一键替换文本。")
                        .font(.caption2)
                        .foregroundStyle(.secondary)
                    Button("前往系统设置授权…") {
                        coordinator.requestAccessibilityPermission()
                    }
                    .buttonStyle(.borderedProminent)
                    .controlSize(.small)
                }
                .padding(8)
                .frame(maxWidth: .infinity, alignment: .leading)
                .background(
                    RoundedRectangle(cornerRadius: 8, style: .continuous)
                        .fill(Color.orange.opacity(0.12))
                )
            }

            if !coordinator.settings.isActiveEngineConfigured {
                VStack(alignment: .leading, spacing: 6) {
                    Label("当前模型未配置 API Key", systemImage: "key.fill")
                        .font(.caption.weight(.semibold))
                        .foregroundStyle(.red)
                    Button("打开设置填写 API Key…") {
                        onOpenSettings()
                    }
                    .buttonStyle(.bordered)
                    .controlSize(.small)
                }
                .padding(8)
                .frame(maxWidth: .infinity, alignment: .leading)
                .background(
                    RoundedRectangle(cornerRadius: 8, style: .continuous)
                        .fill(Color.red.opacity(0.08))
                )
            }

            if coordinator.isCurrentMessagePaused {
                HStack(spacing: 6) {
                    VStack(alignment: .leading, spacing: 2) {
                        Text("⏸ 当前消息已暂停自动翻译")
                            .font(.caption2.weight(.semibold))
                            .foregroundStyle(.orange)
                        Text("发送/切会话/切应用后自动恢复，或按快捷键呼出")
                            .font(.caption2)
                            .foregroundStyle(.secondary)
                    }
                    Spacer()
                    Button("恢复") {
                        coordinator.resumeCurrentMessageAutoTranslate()
                    }
                    .buttonStyle(.bordered)
                    .controlSize(.mini)
                }
                .padding(8)
                .frame(maxWidth: .infinity, alignment: .leading)
                .background(
                    RoundedRectangle(cornerRadius: 8, style: .continuous)
                        .fill(Color.orange.opacity(0.10))
                )
            }

            if !coordinator.activeQuotedReplyContext.isEmpty {
                HStack(spacing: 6) {
                    VStack(alignment: .leading, spacing: 2) {
                        Text("❝ 已引用回复上下文（下次输入自动带入）")
                            .font(.caption2.weight(.semibold))
                            .foregroundStyle(.teal)
                        Text(PromptBuilder.compact(coordinator.activeQuotedReplyContext.replacingOccurrences(of: "\n", with: " "), maxChars: 42))
                            .font(.caption2)
                            .foregroundStyle(.secondary)
                            .lineLimit(1)
                    }
                    Spacer()
                    Button("清除") {
                        coordinator.clearQuotedReplyContext()
                    }
                    .buttonStyle(.bordered)
                    .controlSize(.mini)
                }
                .padding(8)
                .frame(maxWidth: .infinity, alignment: .leading)
                .background(
                    RoundedRectangle(cornerRadius: 8, style: .continuous)
                        .fill(Color.teal.opacity(0.10))
                )
            }

            Divider()

            // Auto trigger toggle
            Toggle(isOn: Binding(
                get: { coordinator.settings.autoTriggerEnabled },
                set: {
                    coordinator.settings.autoTriggerEnabled = $0
                    coordinator.saveSettings()
                }
            )) {
                VStack(alignment: .leading, spacing: 1) {
                    Text("停顿自动浮窗")
                        .font(.system(size: 13))
                    Text(String(format: "普通 %.1f 秒 · 句末 %.1f 秒", coordinator.settings.pauseDelaySec, coordinator.settings.periodPauseDelaySec))
                        .font(.caption2)
                        .foregroundStyle(.secondary)
                }
            }
            .toggleStyle(.switch)

            // Default tone
            VStack(alignment: .leading, spacing: 4) {
                Text("默认语气")
                    .font(.caption)
                    .foregroundStyle(.secondary)
                Picker("默认语气", selection: Binding(
                    get: { coordinator.settings.defaultTone },
                    set: {
                        coordinator.settings.defaultTone = $0
                        coordinator.saveSettings()
                    }
                )) {
                    ForEach(WritingTone.allCases) { tone in
                        Text(tone.shortLabel).tag(tone)
                    }
                }
                .pickerStyle(.segmented)
                .labelsHidden()
            }

            Divider()

            // Quick info & actions
            HStack {
                Text("启用应用")
                    .font(.caption)
                    .foregroundStyle(.secondary)
                Spacer()
                Text(coordinator.settings.enabledAppsSummary)
                    .font(.caption)
                    .foregroundStyle(.primary)
                    .lineLimit(1)
            }

            HStack {
                Text("全局快捷键")
                    .font(.caption)
                    .foregroundStyle(.secondary)
                Spacer()
                Text(coordinator.settings.hotkeyPreset.shortLabel)
                    .font(.caption.monospaced())
                    .padding(.horizontal, 6)
                    .padding(.vertical, 2)
                    .background(
                        RoundedRectangle(cornerRadius: 4, style: .continuous)
                            .fill(Color.primary.opacity(0.08))
                    )
            }

            HStack {
                Text("状态")
                    .font(.caption)
                    .foregroundStyle(.secondary)
                Spacer()
                Text(coordinator.lastStatusMessage)
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .lineLimit(1)
            }

            Divider()

            HStack {
                Button {
                    onOpenSettings()
                } label: {
                    Label("设置…", systemImage: "gearshape")
                }
                .buttonStyle(.bordered)
                .controlSize(.small)

                Spacer()

                Button {
                    NSApp.terminate(nil)
                } label: {
                    Label("退出", systemImage: "power")
                }
                .buttonStyle(.bordered)
                .controlSize(.small)
            }
        }
        .padding(12)
        .frame(width: 280)
    }
}
