import SwiftUI
import AppKit
import FaemyrCore

/// Development aid: `Faemyr --snapshot out.png [--view albums|album|artists|artist|tracks|queue|fullscreen|settings] [--play] [--size 1440x900]`
/// renders the real window offscreen and writes a PNG, then exits. No screen-recording permission needed.
@MainActor enum Snapshot {
    /// True while an offscreen snapshot is being rendered (views that need a live display draw a still).
    static var running = false
    static func runIfRequested() -> Bool {
        let args = CommandLine.arguments
        guard let i = args.firstIndex(of: "--snapshot"), i + 1 < args.count else { return false }
        running = true
        let out = args[i + 1]
        func value(_ k: String) -> String? { args.firstIndex(of: k).flatMap { $0 + 1 < args.count ? args[$0 + 1] : nil } }
        let view = value("--view") ?? "albums"
        let dims = (value("--size") ?? "1440x900").split(separator: "x").compactMap { Double($0) }
        let size = NSSize(width: dims.first ?? 1440, height: dims.last ?? 900)
        let app = NSApplication.shared
        app.setActivationPolicy(.accessory)
        // The handover check renders into memory: no audio device is opened or changed.
        if view == "verify-handover" { AudioEngine.renderOfflineForTests = true }
        let model = AppModel()
        if view == "verify-handover" { Task { @MainActor in await HandoverCheck.run(model) }; app.run(); return true }
        if view == "verify-fullscreen-frame" { Task { @MainActor in await FullscreenFrameCheck.run(model) }; app.run(); return true }
        if view == "verify-ui" { Task { @MainActor in UICheck.run() }; app.run(); return true }
        if view == "verify-watch" { Task { @MainActor in await WatchCheck.run(model) }; app.run(); return true }
        if view == "verify-settings" {
            // Every catalog row must have a control (an empty one for information rows).
            let controls = SettingControls(model: model, draft: EqualizerDraft(model))
            let missing = SettingsCatalog.entries.filter { controls.make($0.id) == nil }.map(\.id)
            print(missing.isEmpty ? "settings controls: all \(SettingsCatalog.entries.count) rows have a control" : "settings controls missing: " + missing.joined(separator: ", "))
            exit(missing.isEmpty ? 0 : 1)
        }
        if view == "verify-a11y" { Task { @MainActor in await AccessibilityCheck.run(model, size: size) }; app.run(); return true }
        if view == "verify-album" { Task { @MainActor in await AlbumPageCheck.run(model, size: size) }; app.run(); return true }
        Task { @MainActor in
            for _ in 0..<300 where !model.libraryReady || model.scanning { try? await Task.sleep(nanoseconds: 100_000_000) }
            // FAEMYR_SNAPSHOT_SYNTHETIC=1: a made-up library (no files; every format and quality tier, Turkish
            // characters, a very long title). Nothing is read or played.
            if let kind = ProcessInfo.processInfo.environment["FAEMYR_SNAPSHOT_SYNTHETIC"] {
                model.library = SnapshotScenario.library(kind); model.ui.showWaveforms = false; model.refresh()
            }
            L.missLogging = true
            if args.contains("--play"), let first = AlbumDiscs.order(model.library.filter { $0.albumKey == (model.library.first?.albumKey ?? "") }).first {
                model.queue = AlbumDiscs.order(model.library.filter { $0.albumKey == first.albumKey }); model.queueIndex = 0; model.order.reset(model.queue.count, 0)
                try? await model.play(first, start: 30)
                try? await Task.sleep(nanoseconds: 1_500_000_000)
                model.tick()
                FileHandle.standardError.write("scope frames: \(model.audio.scope.written) rate: \(model.audio.scope.sampleRate)\n".data(using: .utf8)!)
            }
            switch view {
            case "album": if let k = model.library.first?.albumKey { model.openAlbum(k) }
            case "artist": if let a = model.library.first?.artist { model.openArtist(a) }
            case "fullscreen":
                model.fullscreen = true
                // A made-up track with timed lines (nothing is read or played) for the lyrics layouts.
                if ProcessInfo.processInfo.environment["FAEMYR_SNAPSHOT_LYRICS"] != nil {
                    let t = Track(); t.path = "/snapshot/track.flac"; t.title = "Gece Yarısı Treni"; t.artist = "Örnek Sanatçı"
                    model.now = t
                    model.lyricLines = ["Işıklar akar camda", "Şehir uyurken biz yoldayız", "Bir şarkı kalır geriye", "Rüzgâr taşır sesimizi", "Sabaha kadar sürer bu yol"].enumerated().map { LyricLine(seconds: Double($0.offset * 4), text: $0.element) }
                    model.lyricActive = 1
                }
            case "settings", "tageditor", "taghistory", "coversearch", "mini", "mini-expanded", "menu-track", "menu-album", "playlisteditor", "playlisteditor-smart", "rawmetadata": break
            default: if !view.hasPrefix("alert-") { model.navigate(view) }
            }
            let steps = args.indices.filter { args[$0] == "--do" && $0 + 1 < args.count }.map { args[$0 + 1] }
            await SnapshotScenario.apply(steps, model)
            func finish() {
                let misses = L.takeMisses()
                if !misses.isEmpty { try? misses.joined(separator: "\n").write(toFile: out + ".untranslated.txt", atomically: true, encoding: .utf8) }
                model.audio.shutdown(); exit(0)
            }
            if let alert = SnapshotScenario.alert(view, model) {
                alert.layout()
                let w = alert.window; w.setFrameOrigin(NSPoint(x: -20000, y: -20000)); w.orderFrontRegardless()
                try? await Task.sleep(nanoseconds: 500_000_000)
                if let v = w.contentView, let rep = v.bitmapImageRepForCachingDisplay(in: v.bounds) {
                    v.cacheDisplay(in: v.bounds, to: rep); try? rep.representation(using: .png, properties: [:])?.write(to: URL(fileURLWithPath: out))
                }
                finish()
            }
            if let sec = value("--section") { model.settingsSection = sec }
            if let q = value("--search") { model.search = q; model.searchFocused = true; model.updateSearchResults() }
            try? await Task.sleep(nanoseconds: 2_500_000_000)
            let albumTracks = AlbumDiscs.order(model.library.filter { $0.albumKey == (model.library.first?.albumKey ?? "") })
            let root: AnyView
            switch view {
            case "settings": root = AnyView(SettingsView(close: { _ in }, initialQuery: value("--settings-search") ?? "", initialJump: value("--jump") ?? "", initialAdvanced: args.contains("--advanced")).environment(model).environment(EqualizerDraft(model)))
            case "tageditor": root = AnyView(TagEditorView(tracks: args.contains("--single") ? Array(albumTracks.prefix(1)) : albumTracks, close: {}).environment(model).environment(\.theme, model.theme))
            case "taghistory": root = AnyView(TagHistoryView(close: {}).environment(model).environment(\.theme, model.theme))
            case "coversearch": root = AnyView(CoverSearchView(albumKey: albumTracks.first?.albumKey ?? "", album: albumTracks.first?.album ?? "", artist: albumTracks.first?.albumArtist ?? "", close: {}).environment(model).environment(\.theme, model.theme))
            default: root = SnapshotScenario.root(view, model, size) ?? AnyView(MainWindowView().environment(model))
            }
            let host = NSHostingView(rootView: root.frame(width: size.width, height: size.height))
            host.frame = NSRect(origin: .zero, size: size)
            let window = NSWindow(contentRect: host.frame, styleMask: [.borderless], backing: .buffered, defer: false)
            window.contentView = host
            window.setFrameOrigin(NSPoint(x: -20000, y: -20000))
            window.orderFrontRegardless()
            try? await Task.sleep(nanoseconds: 2_000_000_000)
            host.layoutSubtreeIfNeeded()
            if let rep = host.bitmapImageRepForCachingDisplay(in: host.bounds) {
                host.cacheDisplay(in: host.bounds, to: rep)
                try? rep.representation(using: .png, properties: [:])?.write(to: URL(fileURLWithPath: out))
            }
            finish()
        }
        app.run()
        return true
    }
}
