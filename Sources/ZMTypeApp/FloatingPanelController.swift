import AppKit
import SwiftUI
import ZMTypeCore

private final class NonActivatingPanel: NSPanel {
    var allowActivation: Bool = false
    override var canBecomeKey: Bool { allowActivation }
    override var canBecomeMain: Bool { false }
}

@MainActor
final class FloatingPanelController {
    private let panel: NonActivatingPanel
    private let hostingView: NSHostingView<FloatingPreviewView>
    private let panelWidth: CGFloat = 450

    init(
        state: FloatingPanelState,
        onAccept: @escaping () -> Void,
        onDismiss: @escaping () -> Void,
        onPauseCurrentMessage: @escaping () -> Void,
        onCopy: @escaping () -> Void,
        onRegenerate: @escaping () -> Void,
        onSelectTone: @escaping (WritingTone) -> Void,
        onToggleAdvanced: @escaping () -> Void,
        onApplyExtraContext: @escaping (String) -> Void,
        onQuoteAsReplyContext: @escaping () -> Void,
        onClearQuotedReplyContext: @escaping () -> Void,
        onOpenSettings: @escaping () -> Void,
        onRequestPermission: @escaping () -> Void
    ) {
        let rootView = FloatingPreviewView(
            state: state,
            onAccept: onAccept,
            onDismiss: onDismiss,
            onPauseCurrentMessage: onPauseCurrentMessage,
            onCopy: onCopy,
            onRegenerate: onRegenerate,
            onSelectTone: onSelectTone,
            onToggleAdvanced: onToggleAdvanced,
            onApplyExtraContext: onApplyExtraContext,
            onQuoteAsReplyContext: onQuoteAsReplyContext,
            onClearQuotedReplyContext: onClearQuotedReplyContext,
            onOpenSettings: onOpenSettings,
            onRequestPermission: onRequestPermission
        )
        self.hostingView = NSHostingView(rootView: rootView)

        let p = NonActivatingPanel(
            contentRect: NSRect(x: 0, y: 0, width: panelWidth, height: 140),
            styleMask: [.borderless, .nonactivatingPanel],
            backing: .buffered,
            defer: false
        )
        p.isFloatingPanel = true
        p.level = .floating
        p.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .transient]
        p.backgroundColor = .clear
        p.isOpaque = false
        p.hasShadow = true
        p.hidesOnDeactivate = false
        p.isMovableByWindowBackground = true
        p.contentView = hostingView
        self.panel = p
    }

    func show(near anchorCocoaRect: CGRect?) {
        resizeToFit(near: anchorCocoaRect)
        if panel.allowActivation {
            panel.makeKeyAndOrderFront(nil)
        } else {
            panel.orderFrontRegardless()
        }
    }

    func setActivationAllowed(_ allowed: Bool, near anchorCocoaRect: CGRect?) {
        panel.allowActivation = allowed
        resizeToFit(near: anchorCocoaRect)
        if allowed {
            NSApp.activate(ignoringOtherApps: true)
            panel.makeKeyAndOrderFront(nil)
        }
    }

    func resizeToFit(near anchorCocoaRect: CGRect?) {
        hostingView.layoutSubtreeIfNeeded()
        let fitting = hostingView.fittingSize
        let width = panelWidth
        let maxHeight: CGFloat = panel.allowActivation ? 470 : 340
        let height = min(max(fitting.height, 112), maxHeight)

        let origin = computeOrigin(panelSize: CGSize(width: width, height: height), near: anchorCocoaRect)
        panel.setFrame(NSRect(origin: origin, size: CGSize(width: width, height: height)), display: true)
    }

    func hide() {
        panel.allowActivation = false
        panel.orderOut(nil)
    }

    private func computeOrigin(panelSize: CGSize, near anchor: CGRect?) -> CGPoint {
        let refPoint: CGPoint
        let anchorRect: CGRect
        if let anchor {
            anchorRect = anchor
            refPoint = CGPoint(x: anchor.midX, y: anchor.midY)
        } else {
            let mouse = NSEvent.mouseLocation
            anchorRect = CGRect(x: mouse.x, y: mouse.y - 12, width: 12, height: 24)
            refPoint = mouse
        }

        let targetScreen = NSScreen.screens.first(where: { $0.frame.contains(refPoint) })
            ?? NSScreen.main
            ?? NSScreen.screens.first
        let visible = targetScreen?.visibleFrame ?? NSRect(x: 0, y: 0, width: 1440, height: 900)
        let margin: CGFloat = 10

        var x = anchorRect.minX
        if x + panelSize.width > visible.maxX - margin {
            x = visible.maxX - margin - panelSize.width
        }
        if x < visible.minX + margin {
            x = visible.minX + margin
        }

        // Prefer right below the caret / text field; flip above if not enough space below
        let belowY = anchorRect.minY - panelSize.height - 8
        let aboveY = anchorRect.maxY + 8
        var y: CGFloat
        if belowY >= visible.minY + margin {
            y = belowY
        } else if aboveY + panelSize.height <= visible.maxY - margin {
            y = aboveY
        } else {
            y = max(visible.minY + margin, min(visible.maxY - margin - panelSize.height, belowY))
        }

        return CGPoint(x: round(x), y: round(y))
    }
}

struct FloatingPreviewView: View {
    @ObservedObject var state: FloatingPanelState
    let onAccept: () -> Void
    let onDismiss: () -> Void
    let onPauseCurrentMessage: () -> Void
    let onCopy: () -> Void
    let onRegenerate: () -> Void
    let onSelectTone: (WritingTone) -> Void
    let onToggleAdvanced: () -> Void
    let onApplyExtraContext: (String) -> Void
    let onQuoteAsReplyContext: () -> Void
    let onClearQuotedReplyContext: () -> Void
    let onOpenSettings: () -> Void
    let onRequestPermission: () -> Void

    @FocusState private var isAdvancedFieldFocused: Bool

    private var badgeFillColor: Color {
        switch state.taskKind {
        case .translateZhToEn: return Color.accentColor
        case .polishEn: return Color.purple
        case .translateEnToZh: return Color.teal
        case .explainWordEnToZh: return Color.cyan
        }
    }

    private var loadingHintText: String {
        switch state.taskKind {
        case .translateZhToEn: return "正在翻译为英文…"
        case .polishEn: return "正在润色英文…"
        case .translateEnToZh: return "正在翻译为中文…"
        case .explainWordEnToZh: return "正在解析词义…"
        }
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            // Header: Task badge + Tone pills + Close
            HStack(spacing: 8) {
                HStack(spacing: 4) {
                    Image(systemName: state.taskKind.iconName)
                        .font(.system(size: 11, weight: .semibold))
                    Text(state.taskKind.badgeLabel)
                        .font(.system(size: 11, weight: .semibold))
                }
                .foregroundStyle(.white)
                .padding(.horizontal, 7)
                .padding(.vertical, 3)
                .background(
                    Capsule(style: .continuous)
                        .fill(badgeFillColor)
                )

                // Tone switcher pills (write mode only)
                if !state.isReadOnly {
                    HStack(spacing: 3) {
                        ForEach(WritingTone.allCases) { tone in
                            Button {
                                onSelectTone(tone)
                            } label: {
                                Text(tone.shortLabel)
                                    .font(.system(size: 11, weight: state.selectedTone == tone ? .semibold : .regular))
                                    .padding(.horizontal, 7)
                                    .padding(.vertical, 2.5)
                                    .background(
                                        Capsule(style: .continuous)
                                            .fill(state.selectedTone == tone ? Color.primary.opacity(0.14) : Color.clear)
                                    )
                            }
                            .buttonStyle(.plain)
                            .foregroundStyle(state.selectedTone == tone ? .primary : .secondary)
                        }
                    }
                    .padding(2)
                    .background(
                        Capsule(style: .continuous)
                            .fill(Color.primary.opacity(0.05))
                    )
                }

                Spacer(minLength: 4)

                if let ms = state.latencyMs, !state.isStreaming {
                    Text(ms == 0 ? "缓存" : "\(ms)ms")
                        .font(.system(size: 10, design: .monospaced))
                        .foregroundStyle(.tertiary)
                }

                if !state.isReadOnly {
                    Button(action: onPauseCurrentMessage) {
                        Image(systemName: "pause")
                            .font(.system(size: 10, weight: .semibold))
                            .foregroundStyle(.secondary)
                            .frame(width: 20, height: 20)
                            .background(Circle().fill(Color.primary.opacity(0.06)))
                    }
                    .buttonStyle(.plain)
                    .help("暂停当前消息自动翻译（发完清空 / 切会话 / 切应用后自动恢复，写完可按快捷键呼出）")
                }

                Button(action: onDismiss) {
                    Image(systemName: "xmark")
                        .font(.system(size: 10, weight: .semibold))
                        .foregroundStyle(.secondary)
                        .frame(width: 20, height: 20)
                        .background(Circle().fill(Color.primary.opacity(0.06)))
                }
                .buttonStyle(.plain)
                .help("关闭 (Esc)")
            }

            // Quoted Reply Context Banner (Write mode when quoting a read message)
            if !state.isReadOnly, !state.quotedReplyContext.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
                let preview = PromptBuilder.compact(
                    state.quotedReplyContext.replacingOccurrences(of: "\n", with: " "),
                    maxChars: 54
                )
                HStack(spacing: 6) {
                    Text("❝ 已引用回复上下文：\(preview)")
                        .font(.system(size: 11))
                        .foregroundStyle(.teal)
                        .lineLimit(1)
                    Spacer(minLength: 4)
                    Button(action: onClearQuotedReplyContext) {
                        Image(systemName: "xmark")
                            .font(.system(size: 9, weight: .semibold))
                            .foregroundStyle(.secondary)
                    }
                    .buttonStyle(.plain)
                    .help("清除引用的回复上下文并重新翻译")
                }
                .padding(.horizontal, 8)
                .padding(.vertical, 5)
                .background(
                    RoundedRectangle(cornerRadius: 7, style: .continuous)
                        .fill(Color.teal.opacity(0.10))
                )
            }

            // Content area
            if let err = state.errorMessage {
                VStack(alignment: .leading, spacing: 8) {
                    Text(err)
                        .font(.system(size: 12.5))
                        .foregroundStyle(.red)
                        .fixedSize(horizontal: false, vertical: true)
                    HStack(spacing: 8) {
                        if err.contains("辅助功能") {
                            Button("前往系统设置授权", action: onRequestPermission)
                                .buttonStyle(.borderedProminent)
                                .controlSize(.small)
                        } else {
                            Button("打开设置", action: onOpenSettings)
                                .buttonStyle(.borderedProminent)
                                .controlSize(.small)
                            Button("重试", action: onRegenerate)
                                .buttonStyle(.bordered)
                                .controlSize(.small)
                        }
                    }
                }
            } else {
                ScrollView {
                    VStack(alignment: .leading, spacing: 6) {
                        if state.outputText.isEmpty && state.isStreaming {
                            HStack(spacing: 8) {
                                ProgressView()
                                    .controlSize(.small)
                                Text(loadingHintText)
                                    .font(.system(size: 13))
                                    .foregroundStyle(.secondary)
                            }
                            .padding(.vertical, 6)
                        } else {
                            Text(state.outputText)
                                .font(.system(size: 14, weight: .regular))
                                .foregroundStyle(.primary)
                                .textSelection(.enabled)
                                .fixedSize(horizontal: false, vertical: true)
                                .frame(maxWidth: .infinity, alignment: .leading)

                            if state.isNoChangeNeeded && !state.isStreaming {
                                Label("原句表达已很自然，可切换上方语气获取不同风格", systemImage: "checkmark.circle")
                                    .font(.system(size: 11))
                                    .foregroundStyle(.secondary)
                            }
                        }
                    }
                }
                .frame(maxHeight: 190)

                // Expandable Advanced context prompt (per-message)
                if state.isAdvancedExpanded {
                    VStack(alignment: .leading, spacing: 6) {
                        TextField(
                            "补充语境或提示词（如粘贴对方刚才说的话），按 Enter 重新翻译…",
                            text: $state.extraContext,
                            axis: .vertical
                        )
                        .textFieldStyle(.plain)
                        .font(.system(size: 12.5))
                        .lineLimit(2...4)
                        .focused($isAdvancedFieldFocused)
                        .onSubmit {
                            onApplyExtraContext(state.extraContext)
                        }

                        HStack(spacing: 6) {
                            Text("Enter 重新翻译 · Tab 替换")
                                .font(.system(size: 10.5))
                                .foregroundStyle(.tertiary)
                            Spacer()
                            if !state.extraContext.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
                                Button("清空") {
                                    state.extraContext = ""
                                    onApplyExtraContext("")
                                }
                                .buttonStyle(.bordered)
                                .controlSize(.mini)
                            }
                            Button("重新翻译") {
                                onApplyExtraContext(state.extraContext)
                            }
                            .buttonStyle(.borderedProminent)
                            .controlSize(.mini)
                            .disabled(state.isStreaming)
                        }
                    }
                    .padding(8)
                    .background(
                        RoundedRectangle(cornerRadius: 8, style: .continuous)
                            .fill(Color(nsColor: .textBackgroundColor).opacity(0.85))
                            .overlay(
                                RoundedRectangle(cornerRadius: 8, style: .continuous)
                                    .strokeBorder(Color.secondary.opacity(0.25), lineWidth: 0.8)
                            )
                    )
                    .onAppear {
                        DispatchQueue.main.asyncAfter(deadline: .now() + 0.05) {
                            isAdvancedFieldFocused = true
                        }
                    }
                }

                // Footer: Advanced toggle + keyboard hint + actions
                Divider().opacity(0.4)

                HStack(spacing: 6) {
                    let hasExtra = !state.extraContext.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty
                    Button(action: onToggleAdvanced) {
                        Text("\(state.isAdvancedExpanded ? "▾" : "▸") Advanced\(hasExtra ? " ●" : "")")
                            .font(.system(size: 10.5, weight: (state.isAdvancedExpanded || hasExtra) ? .semibold : .regular))
                            .padding(.horizontal, 6)
                            .padding(.vertical, 2.5)
                            .background(
                                Capsule(style: .continuous)
                                    .fill((state.isAdvancedExpanded || hasExtra) ? Color.accentColor.opacity(0.14) : Color.primary.opacity(0.06))
                            )
                            .foregroundStyle((state.isAdvancedExpanded || hasExtra) ? Color.accentColor : .secondary)
                    }
                    .buttonStyle(.plain)
                    .help("展开补充上下文或额外提示词（如粘贴对方刚才说的话）")

                    HStack(spacing: 3) {
                        if !state.isReadOnly {
                            KeyCap("Tab")
                            Text("/")
                                .font(.system(size: 10))
                                .foregroundStyle(.tertiary)
                            KeyCap("⏎")
                            Text("替换")
                                .font(.system(size: 11))
                                .foregroundStyle(.secondary)
                            Text("·")
                                .foregroundStyle(.tertiary)
                        }
                        KeyCap("Esc")
                        if state.isReadOnly {
                            Text("关闭")
                                .font(.system(size: 11))
                                .foregroundStyle(.secondary)
                        }
                    }

                    Spacer(minLength: 4)

                    if state.isStreaming {
                        ProgressView().controlSize(.mini)
                    } else {
                        Button(action: onRegenerate) {
                            Image(systemName: "arrow.clockwise")
                                .font(.system(size: 11))
                        }
                        .buttonStyle(.borderless)
                        .help("重新生成")

                        Button(action: onCopy) {
                            Image(systemName: "doc.on.doc")
                                .font(.system(size: 11))
                        }
                        .buttonStyle(.borderless)
                        .disabled(!state.canCopy)
                        .help("复制结果")

                        if state.isReadOnly {
                            Button("引用为回复上下文", action: onQuoteAsReplyContext)
                                .buttonStyle(.borderedProminent)
                                .tint(.teal)
                                .controlSize(.small)
                                .disabled(state.sourceText.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty)
                        } else {
                            Button("替换", action: onAccept)
                                .buttonStyle(.borderedProminent)
                                .controlSize(.small)
                                .disabled(!state.canAccept)
                        }
                    }
                }
            }
        }
        .padding(12)
        .frame(width: 450)
        .background(
            RoundedRectangle(cornerRadius: 12, style: .continuous)
                .fill(.regularMaterial)
                .overlay(
                    RoundedRectangle(cornerRadius: 12, style: .continuous)
                        .strokeBorder(Color.primary.opacity(0.12), lineWidth: 0.8)
                )
        )
    }
}

private struct KeyCap: View {
    let label: String
    init(_ label: String) { self.label = label }

    var body: some View {
        Text(label)
            .font(.system(size: 10, weight: .medium, design: .rounded))
            .foregroundStyle(.secondary)
            .padding(.horizontal, 4.5)
            .padding(.vertical, 1.5)
            .background(
                RoundedRectangle(cornerRadius: 4, style: .continuous)
                    .fill(Color.primary.opacity(0.08))
            )
    }
}
