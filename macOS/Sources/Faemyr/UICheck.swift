import AppKit
import SwiftUI
import FaemyrCore

/// `Faemyr --snapshot out.png --view verify-ui` (temporary data directory only, no window on screen): guards
/// the layout fixes from hands-on testing.
/// - Every icon's path covers its drawing: no SVG command is skipped (S and Q were, which broke the
///   fullscreen visualizer and glass icons).
/// - The visualizer frame is cropped from the top of its surface (a bottom crop showed a black band).
/// - The settings window always fits the screen's visible area.
@MainActor enum UICheck {
    static func run() {
        setvbuf(stdout, nil, _IOLBF, 0)
        var failures = 0
        func check(_ ok: Bool, _ name: String) { print((ok ? "ok: " : "FAIL: ") + name); if !ok { failures += 1 } }

        // Icons: every command letter in every icon must be one the parser draws.
        let drawn = Set("MLHVCSQTAZmlhvcsqtaz")
        let dir = Paths.resource("visualizer", "svg", subdirectory: "Icons").map { ($0.path as NSString).deletingLastPathComponent } ?? ""
        let names = ((try? FileManager.default.contentsOfDirectory(atPath: dir)) ?? []).filter { $0.hasSuffix(".svg") }.sorted()
        check(names.count > 40, "icons found (\(names.count))")
        var unknown: [String] = []
        for n in names {
            let text = (try? String(contentsOfFile: dir + "/" + n, encoding: .utf8)) ?? ""
            for part in text.components(separatedBy: " d=\"").dropFirst() {
                let d = part.prefix { $0 != "\"" }
                for ch in d where ch.isLetter && ch != "e" && !drawn.contains(ch) { unknown.append("\(n):\(ch)") }
            }
        }
        check(unknown.isEmpty, "every icon path command is drawn" + (unknown.isEmpty ? "" : " — " + unknown.joined(separator: ", ")))
        // The visualizer wave (M C S S L) must span the icon's width, not stop after its first hump.
        let wave = SvgIcons.parse("M2,13 C4,7 6,7 8,13 S12,19 14,13 S18,7 20,13 L22,13").boundingRect
        check(abs(wave.minX - 2) < 0.01 && abs(wave.maxX - 22) < 0.01 && wave.maxY > 16, "visualizer wave spans 2…22 and dips below the line (\(wave))")
        // S reflects the previous control point: the second hump's lowest point sits near y = 17.5.
        let hump = SvgIcons.parse("M2,13 C4,7 6,7 8,13 S12,19 14,13").boundingRect
        check(abs(hump.maxY - 17.5) < 0.3, "smooth curve reflects the previous control point (max y \(hump.maxY))")
        let quad = SvgIcons.parse("M0,0 Q10,20 20,0 T40,0").boundingRect
        check(abs(quad.maxX - 40) < 0.01 && abs(quad.minY + 10) < 0.3 && abs(quad.maxY - 10) < 0.3, "quadratic and smooth quadratic curves (\(quad))")

        // Visualizer: a 1470×956 frame in a 1600×1000 surface is the top-left corner, measured from the image's bottom.
        let r = VisualizerHostView.visibleRect(width: 1470, height: 956, capacityWidth: 1600, capacityHeight: 1000)
        check(abs(r.minY - 0.044) < 0.0001 && abs(r.maxY - 1) < 0.0001 && abs(r.width - 1470.0 / 1600) < 0.0001, "visualizer crop is the surface's top rows (\(r))")
        let full = VisualizerHostView.visibleRect(width: 1600, height: 1000, capacityWidth: 1600, capacityHeight: 1000)
        check(full == CGRect(x: 0, y: 0, width: 1, height: 1), "a full-size frame uses the whole surface")

        // Settings window: fits every visible area, centred on the main window when there is room.
        let screens = [NSRect(x: 0, y: 0, width: 1470, height: 923), NSRect(x: 0, y: 0, width: 1280, height: 775), NSRect(x: 0, y: 38, width: 1920, height: 1042), NSRect(x: -1440, y: 0, width: 1440, height: 875)]
        for v in screens {
            for main in [nil, NSRect(x: v.minX + 40, y: v.minY + 30, width: 1120, height: 720), NSRect(x: v.maxX - 300, y: v.maxY - 200, width: 1120, height: 720)] as [NSRect?] {
                let f = SettingsController.frame(near: main, visible: v)
                check(v.contains(f), "settings \(Int(f.width))×\(Int(f.height)) at \(Int(f.minX)),\(Int(f.minY)) fits \(Int(v.width))×\(Int(v.height))" + (main == nil ? "" : " near the main window"))
            }
        }
        let big = SettingsController.frame(near: nil, visible: NSRect(x: 0, y: 0, width: 2560, height: 1415))
        check(big.size == NSSize(width: 1060, height: 860), "settings keeps 1060×860 when there is room")

        // Hero layout: album pages stack under 850 pt like Windows; a playlist page stacks only when its title
        // would get under 160 pt (the minimum window), and keeps the side-by-side layout at the default size.
        let ui = InterfacePreferences()
        check(HeroHeader.compact(view: "album", width: 849, coverMaximum: ui.coverMaximum, actionHeight: ui.albumActionHeight)
              && !HeroHeader.compact(view: "album", width: 850, coverMaximum: ui.coverMaximum, actionHeight: ui.albumActionHeight), "album hero stacks under 850 pt, as on Windows")
        check(HeroHeader.compact(view: "playlist", width: 532, coverMaximum: ui.coverMaximum, actionHeight: ui.albumActionHeight)
              && !HeroHeader.compact(view: "playlist", width: 852, coverMaximum: ui.coverMaximum, actionHeight: ui.albumActionHeight), "playlist hero stacks at the minimum window, not at the default size")

        // Stacked or not, the playlist's action row fits the text column at every main-column width from the
        // minimum (500 pt) to a wide window.
        let tooWide = stride(from: 500.0, through: 1400, by: 10).filter { w in
            let compact = HeroHeader.compact(view: "playlist", width: w, coverMaximum: ui.coverMaximum, actionHeight: ui.albumActionHeight)
            let cover = HeroHeader.cover(view: "playlist", width: w, coverMaximum: ui.coverMaximum, actionHeight: ui.albumActionHeight)
            let room = compact ? w - 52 - cover - 22 : w - 52 - cover - 22 - 20
            let actions = HeroHeader.actionsWidth(roundPlay: HeroHeader.roundPlay(view: "playlist", width: w, coverMaximum: ui.coverMaximum, actionHeight: ui.albumActionHeight), actionHeight: ui.albumActionHeight)
            return actions > room
        }
        check(tooWide.isEmpty, "playlist hero actions fit their column from 500 to 1400 pt" + (tooWide.isEmpty ? "" : " — too wide at \(tooWide.prefix(5))"))

        // A music folder that is not there (unmounted disk) is marked in Settings; one that exists is not.
        check(FoldersControl.status(NSTemporaryDirectory()) == nil && FoldersControl.status("/Volumes/Faemyr-Check-Missing-\(UUID().uuidString)/Müzik") != nil,
              "Settings marks a missing music folder and leaves an existing one plain")

        // Lyrics status line: synced lyrics have no "Zamanlı sözler" text ("• Senkron" by the title says it), so
        // synced lyrics found online leave it empty; local ones keep their source; plain and instrumental keep
        // their kind.
        do {
            func doc(_ source: String, synced: Bool = false, instrumental: Bool = false) -> LyricsDocument {
                var d = LyricsDocument(); d.source = source; d.plain = "satır"; d.instrumental = instrumental
                if synced { d.synced = "[00:01.00]satır" }
                return d
            }
            let onlineSynced = AppModel.lyricsDescription(doc("LRCLIB", synced: true))
            let localSynced = AppModel.lyricsDescription(doc("Dosyadan", synced: true))
            check(onlineSynced.isEmpty && localSynced == tr("Dosyadan")
                  && AppModel.lyricsDescription(doc("LRCLIB")) == String(tr(" · Düz sözler").dropFirst(3))
                  && AppModel.lyricsDescription(doc("LRCLIB", instrumental: true)) == String(tr(" · Enstrümantal").dropFirst(3)),
                  "lyrics status: no \"Zamanlı sözler\" for synced lyrics (online: \"\(onlineSynced)\", file: \"\(localSynced)\"); plain and instrumental keep their label")
        }

        // Track list headers fit their columns in both languages, wide and narrow ("Dura…" in English).
        for lang in ["tr", "en"] {
            L.apply(lang)
            for narrow in [false, true] {
                let c = TrackColumns(favorite: true, number: true, artist: true, format: true, bitrate: true, waveform: false, duration: true, narrow: narrow, waveformWidth: 100, artistWidth: 150)
                let fits = [(tr("Biçim"), c.formatWidth), (tr("Süre"), c.durationWidth), ("Bitrate", c.bitrateWidth)].allSatisfy { TrackColumns.fit($0.0, 14) <= $0.1 }
                check(fits, "track headers fit their columns (\(lang)\(narrow ? ", narrow" : ""))")
            }
        }
        L.load()

        print(failures == 0 ? "UI CHECK PASSED" : "UI CHECK FAILED (\(failures))")
        exit(failures == 0 ? 0 : 1)
    }
}
