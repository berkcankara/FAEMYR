import SwiftUI
import AppKit
import FaemyrCore

/// `Faemyr --snapshot out.png --view verify-fullscreen-frame` (temporary data directory only; shows a real window
/// and uses native fullscreen for a few seconds; the saved window frame in the preferences is never touched):
/// leaving fullscreen must put the window back at its previous state and size, as on Windows.
@MainActor enum FullscreenFrameCheck {
    static func run(_ model: AppModel) async {
        setvbuf(stdout, nil, _IOLBF, 0)
        var failures = 0
        func check(_ ok: Bool, _ name: String) { print((ok ? "ok: " : "FAIL: ") + name); if !ok { failures += 1 } }
        for _ in 0..<300 where !model.libraryReady { try? await Task.sleep(nanoseconds: 50_000_000) }
        model.ui.fullscreenVisualizer = false
        NSApp.setActivationPolicy(.regular); NSApp.activate(ignoringOtherApps: true)

        let screen = NSScreen.main?.visibleFrame ?? NSRect(x: 0, y: 0, width: 1440, height: 900)
        let start = NSRect(x: screen.minX + 60, y: screen.minY + 60, width: min(1180, screen.width - 120), height: min(740, screen.height - 120))
        let w = NSWindow(contentRect: start, styleMask: [.titled, .closable, .miniaturizable, .resizable, .fullSizeContentView], backing: .buffered, defer: false)
        w.collectionBehavior.insert(.fullScreenPrimary); w.isReleasedWhenClosed = false
        w.contentView = NSHostingView(rootView: MainWindowView().environment(model))
        w.setFrame(start, display: true); w.makeKeyAndOrderFront(nil)
        try? await Task.sleep(nanoseconds: 800_000_000)

        func full() -> Bool { w.styleMask.contains(.fullScreen) }
        func until(_ want: Bool, _ s: Double = 8) async -> Bool {
            let t0 = Date(); while full() != want && Date().timeIntervalSince(t0) < s { try? await Task.sleep(nanoseconds: 100_000_000) }
            try? await Task.sleep(nanoseconds: 700_000_000)   // the animation's last frame settles
            return full() == want
        }
        func same(_ a: NSRect, _ b: NSRect) -> Bool { abs(a.minX - b.minX) < 1 && abs(a.minY - b.minY) < 1 && abs(a.width - b.width) < 1 && abs(a.height - b.height) < 1 }
        func text(_ r: NSRect) -> String { "\(Int(r.minX)),\(Int(r.minY)) \(Int(r.width))×\(Int(r.height))" }

        // 1. A normal window, through the fullscreen player.
        let normal = w.frame
        model.fullscreen = true
        let entered = await until(true)
        model.fullscreen = false
        let left = await until(false)
        check(entered && left && same(w.frame, normal) && !w.isZoomed, "fullscreen player: a normal window comes back at its own frame, not zoomed (\(text(normal)) → \(text(w.frame)))")

        // 2. A zoomed window, through the fullscreen player.
        w.zoom(nil); try? await Task.sleep(nanoseconds: 700_000_000)
        let zoomed = w.frame, wasZoomed = w.isZoomed
        model.fullscreen = true; _ = await until(true)
        model.fullscreen = false; _ = await until(false)
        check(wasZoomed && same(w.frame, zoomed) && w.isZoomed, "fullscreen player: a zoomed window comes back zoomed (\(text(zoomed)) → \(text(w.frame)))")
        w.zoom(nil); try? await Task.sleep(nanoseconds: 700_000_000)
        w.setFrame(normal, display: true)

        // 3. Native fullscreen alone (the green button).
        w.toggleFullScreen(nil); _ = await until(true)
        w.toggleFullScreen(nil); let back = await until(false)
        check(back && same(w.frame, normal), "native fullscreen: the window comes back at its own frame (\(text(w.frame)))")

        // 4. Leaving native fullscreen another way (Esc, green button) while the player is open closes the player.
        model.fullscreen = true; _ = await until(true)
        w.toggleFullScreen(nil); _ = await until(false)
        check(!model.fullscreen && same(w.frame, normal), "leaving native fullscreen with the player open closes the player and restores the frame")

        // 5. A window already in native fullscreen stays there when the player closes.
        w.toggleFullScreen(nil); _ = await until(true)
        model.fullscreen = true; try? await Task.sleep(nanoseconds: 1_000_000_000)
        model.fullscreen = false; try? await Task.sleep(nanoseconds: 1_500_000_000)
        check(full() && !FullscreenWindowState.enteredByPlayer, "a window that was already fullscreen stays fullscreen when the player closes")
        w.toggleFullScreen(nil); _ = await until(false)
        check(same(w.frame, normal), "…and comes back at its own frame afterwards (\(text(w.frame)))")

        w.orderOut(nil)
        print(failures == 0 ? "fullscreen frame: ALL PASSED" : "fullscreen frame: \(failures) FAILURE(S)")
        model.audio.shutdown()
        exit(failures == 0 ? 0 : 1)
    }
}
