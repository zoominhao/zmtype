import AppKit
import SwiftUI
import ZMTypeCore

final class AppDelegate: NSObject, NSApplicationDelegate {
    func applicationDidFinishLaunching(_ notification: Notification) {
        NSApp.setActivationPolicy(.accessory)
        Task { @MainActor in
            AppCoordinator.shared.start()
        }
    }

    func applicationShouldHandleReopen(_ sender: NSApplication, hasVisibleWindows flag: Bool) -> Bool {
        Task { @MainActor in
            AppCoordinator.shared.openSettingsWindow()
        }
        return true
    }

    func applicationWillTerminate(_ notification: Notification) {
        Task { @MainActor in
            AppCoordinator.shared.stop()
        }
    }
}

@main
struct ZMTypeApp: App {
    @NSApplicationDelegateAdaptor(AppDelegate.self) private var appDelegate
    @StateObject private var coordinator = AppCoordinator.shared
    @Environment(\.openWindow) private var openWindow

    var body: some Scene {
        MenuBarExtra {
            MenuBarView(coordinator: coordinator) {
                openSettingsWindow()
            }
            .onAppear {
                coordinator.onOpenSettingsRequested = {
                    openSettingsWindow()
                }
                coordinator.refreshAccessibilityStatus()
            }
        } label: {
            Image(systemName: coordinator.settings.autoTriggerEnabled ? "wand.and.sparkles" : "textformat.abc")
                .accessibilityLabel("ZMType")
        }
        .menuBarExtraStyle(.window)

        Window("ZMType 设置", id: "settings") {
            SettingsView(coordinator: coordinator)
                .onAppear {
                    coordinator.refreshAccessibilityStatus()
                }
        }
        .windowResizability(.contentSize)
    }

    private func openSettingsWindow() {
        openWindow(id: "settings")
        NSApp.activate(ignoringOtherApps: true)
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.05) {
            for window in NSApp.windows where window.title == "ZMType 设置" {
                window.makeKeyAndOrderFront(nil)
            }
        }
    }
}
