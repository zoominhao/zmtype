import AppKit
import SwiftUI

private final class NonActivatingBadgePanel: NSPanel {
    override var canBecomeKey: Bool { false }
    override var canBecomeMain: Bool { false }
}

@MainActor
final class SelectionBadgeController {
    private let panel: NonActivatingBadgePanel
    private var autoHideTimer: Timer?
    private let badgeSize = CGSize(width: 60, height: 34)

    init(onClick: @escaping () -> Void) {
        let rootView = SelectionBadgeView {
            onClick()
        }
        let hostingView = NSHostingView(rootView: rootView)

        let p = NonActivatingBadgePanel(
            contentRect: NSRect(origin: .zero, size: badgeSize),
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
        p.contentView = hostingView
        self.panel = p
    }

    func show(near mouseLocation: CGPoint) {
        let targetScreen = NSScreen.screens.first(where: { $0.frame.contains(mouseLocation) })
            ?? NSScreen.main
            ?? NSScreen.screens.first
        let visible = targetScreen?.visibleFrame ?? NSRect(x: 0, y: 0, width: 1440, height: 900)

        var x = mouseLocation.x + 10
        var y = mouseLocation.y - badgeSize.height - 10
        if x + badgeSize.width > visible.maxX - 6 {
            x = mouseLocation.x - badgeSize.width - 10
        }
        if y < visible.minY + 6 {
            y = mouseLocation.y + 10
        }
        x = max(visible.minX + 4, min(visible.maxX - badgeSize.width - 4, x))
        y = max(visible.minY + 4, min(visible.maxY - badgeSize.height - 4, y))

        panel.setFrame(NSRect(origin: CGPoint(x: round(x), y: round(y)), size: badgeSize), display: true)
        panel.orderFrontRegardless()

        autoHideTimer?.invalidate()
        autoHideTimer = Timer.scheduledTimer(withTimeInterval: 3.5, repeats: false) { [weak self] _ in
            Task { @MainActor [weak self] in
                self?.hide()
            }
        }
    }

    func hide() {
        autoHideTimer?.invalidate()
        autoHideTimer = nil
        panel.orderOut(nil)
    }

    func contains(cocoaPoint: CGPoint) -> Bool {
        panel.isVisible && panel.frame.contains(cocoaPoint)
    }
}

private struct SelectionBadgeView: View {
    let onClick: () -> Void

    var body: some View {
        Button(action: onClick) {
            HStack(spacing: 3) {
                Text("✦")
                    .font(.system(size: 11, weight: .bold))
                    .foregroundStyle(Color.teal)
                Text("译")
                    .font(.system(size: 11.5, weight: .semibold))
                    .foregroundStyle(.primary)
            }
            .padding(.horizontal, 10)
            .padding(.vertical, 5)
            .background(
                Capsule(style: .continuous)
                    .fill(.regularMaterial)
                    .overlay(
                        Capsule(style: .continuous)
                            .strokeBorder(Color.primary.opacity(0.14), lineWidth: 0.8)
                    )
            )
        }
        .buttonStyle(.plain)
        .help("点击翻译选中文本")
    }
}
