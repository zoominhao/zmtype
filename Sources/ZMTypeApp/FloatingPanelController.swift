import AppKit
import SwiftUI
import ZMTypeCore

private final class NonActivatingPanel: NSPanel {
    override var canBecomeKey: Bool { false }
    override var canBecomeMain: Bool { false }
}

@MainActor
final class FloatingPanelController {
    private let panel: NonActivatingPanel
    private let hostingView: NSHostingView<FloatingPreviewView>
    private let panelWidth: CGFloat = 430

    init(
        state: FloatingPanelState,
        onAccept: @escaping () -> Void,
        onDismiss: @escaping () -> Void,
        onCopy: @escaping () -> Void,
        onRegenerate: @escaping () -> Void,
        onSelectTone: @escaping (WritingTone) -> Void,
        onOpenSettings: @escaping () -> Void,
        onRequestPermission: @escaping () -> Void
    ) {
        let rootView = FloatingPreviewView(
            state: state,
            onAccept: onAccept,
            onDismiss: onDismiss,
            onCopy: onCopy,
            onRegenerate: onRegenerate,
            onSelectTone: onSelectTone,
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
        panel.orderFrontRegardless()
    }

    func resizeToFit(near anchorCocoaRect: CGRect?) {
        hostingView.layoutSubtreeIfNeeded()
        let fitting = hostingView.fittingSize
        let width = panelWidth
        let height = min(max(fitting.height, 112), 340)

        let origin = computeOrigin(panelSize: CGSize(width: width, height: height), near: anchorCocoaRect)
        panel.setFrame(NSRect(origin: origin, size: CGSize(width: width, height: height)), display: true)
    }

    func hide() {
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
    let onCopy: () -> Void
    let onRegenerate: () -> Void
    let onSelectTone: (WritingTone) -> Void
    let onOpenSettings: () -> Void
    let onRequestPermission: () -> Void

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
                        .fill(state.taskKind == .translateZhToEn ? Color.accentColor : Color.purple)
                )

                // Tone switcher pills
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

                Spacer(minLength: 4)

                if let ms = state.latencyMs, !state.isStreaming {
                    Text(ms == 0 ? "缓存" : "\(ms)ms")
                        .font(.system(size: 10, design: .monospaced))
                        .foregroundStyle(.tertiary)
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
                                Text(state.taskKind == .translateZhToEn ? "正在翻译为英文…" : "正在润色英文…")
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

                // Footer: keyboard hint + actions
                Divider().opacity(0.4)

                HStack(spacing: 8) {
                    HStack(spacing: 4) {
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
                        KeyCap("Esc")
                        Text("关闭")
                            .font(.system(size: 11))
                            .foregroundStyle(.secondary)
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
                        .disabled(!state.canAccept)
                        .help("复制结果")

                        Button("替换", action: onAccept)
                            .buttonStyle(.borderedProminent)
                            .controlSize(.small)
                            .disabled(!state.canAccept)
                    }
                }
            }
        }
        .padding(12)
        .frame(width: 430)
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
