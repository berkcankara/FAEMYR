import SwiftUI
import AppKit
import FaemyrCore

/// `Faemyr --snapshot out.png --view verify-a11y` (temporary data directory only, made-up tracks, nothing read
/// or played): renders the main window on an album page with the right panel, fullscreen with the
/// visualizer, the mini player and Settings, walks the accessibility tree SwiftUI builds for VoiceOver and
/// lists every button that has no name; also checks the Space key's text-field rule.
@MainActor enum AccessibilityCheck {
    struct Found { var buttons = 0; var unnamed: [String] = []; var names: [String] = []; var frames: [String: NSRect] = [:] }

    /// Asks a node by selector: SwiftUI's AccessibilityNode answers the NSAccessibility methods without
    /// declaring the protocol, and not the old attribute API.
    static func ask(_ o: NSObject, _ name: String) -> Any? {
        let sel = NSSelectorFromString(name)
        guard o.responds(to: sel) else { return nil }
        return o.perform(sel)?.takeUnretainedValue()
    }

    static func walk(_ element: Any, _ found: inout Found, _ path: String, parentRole: String = "", depth: Int = 0) {
        guard depth < 80, let o = element as? NSObject else { return }
        func text(_ sel: String, _ a: NSAccessibility.Attribute) -> String {
            ((ask(o, sel) as? String) ?? (o.accessibilityAttributeValue(a) as? String) ?? "").trimmingCharacters(in: .whitespaces)
        }
        let role = text("accessibilityRole", .role), label = text("accessibilityLabel", .description), title = text("accessibilityTitle", .title)
        let buttonRoles: Set<String> = [NSAccessibility.Role.button.rawValue, NSAccessibility.Role.popUpButton.rawValue,
                                         NSAccessibility.Role.menuButton.rawValue, NSAccessibility.Role.checkBox.rawValue,
                                         NSAccessibility.Role.radioButton.rawValue, NSAccessibility.Role.slider.rawValue]
        // Scroll-bar arrows and page areas are AppKit's own, named by their subrole.
        if buttonRoles.contains(role) && parentRole != NSAccessibility.Role.scrollBar.rawValue {
            found.buttons += 1; found.names.append(label.isEmpty ? title : label)
            if o.responds(to: NSSelectorFromString("accessibilityFrame")), let f = o.value(forKey: "accessibilityFrame") as? NSRect { found.frames[label.isEmpty ? title : label] = f }
            if label.isEmpty && title.isEmpty {
                let help = text("accessibilityHelp", .help)
                found.unnamed.append(path + " [" + role + (help.isEmpty ? "" : " help: " + help) + "]")
            }
        }
        let name = label.isEmpty ? title : label
        if !name.isEmpty, found.frames[name] == nil, o.responds(to: NSSelectorFromString("accessibilityFrame")), let f = o.value(forKey: "accessibilityFrame") as? NSRect { found.frames[name] = f }
        if ProcessInfo.processInfo.environment["FAEMYR_AX_DUMP"] != nil { print(String(repeating: " ", count: depth) + role + " '" + name + "'") }
        let kids = (ask(o, "accessibilityChildren") as? [Any]) ?? (o.accessibilityAttributeValue(.children) as? [Any]) ?? []
        for (i, c) in kids.enumerated() {
            walk(c, &found, path + "/" + (name.isEmpty ? "\(i)" : String(name.prefix(24))), parentRole: role, depth: depth + 1)
        }
    }

    static func host<V: View>(_ view: V, _ size: NSSize) -> (NSWindow, NSView) {
        let host = NSHostingView(rootView: view)
        let window = NSWindow(contentRect: NSRect(origin: .zero, size: size), styleMask: [.borderless], backing: .buffered, defer: false)
        window.contentView = host; host.frame = NSRect(origin: .zero, size: size)
        window.setFrameOrigin(NSPoint(x: -20000, y: -20000)); window.orderFrontRegardless()
        return (window, host)
    }

    static func run(_ model: AppModel, size: NSSize) async {
        var failures = 0
        // SwiftUI builds its accessibility nodes only once an assistive client is attached; these are the
        // attributes such a client sets on the application (the same switch VoiceOver flips).
        NSApp.accessibilitySetValue(true, forAttribute: NSAccessibility.Attribute(rawValue: "AXEnhancedUserInterface"))
        NSApp.accessibilitySetValue(true, forAttribute: NSAccessibility.Attribute(rawValue: "AXManualAccessibility"))
        func check(_ ok: Bool, _ name: String) { print((ok ? "ok: " : "FAIL: ") + name); if !ok { failures += 1 } }
        for _ in 0..<300 where !model.libraryReady { try? await Task.sleep(nanoseconds: 50_000_000) }
        model.ui.showWaveforms = false
        let album = AlbumPageCheck.tracks(album: "Erişim", artist: "Örnek", count: 20, codec: "flac", bits: 24, rate: 96000)
        model.library = album; model.now = album[0]; model.ui.showRightPanel = true
        model.openAlbum(album[0].albumKey)
        func settle(_ s: Double = 1.2) async { try? await Task.sleep(nanoseconds: UInt64(s * 1e9)) }

        let screens: [(String, AnyView, NSSize)] = [
            ("main window, album page", AnyView(MainWindowView().environment(model)), size),
            ("mini player", AnyView(MiniPlayerView().environment(model)), NSSize(width: 430, height: 196)),
            ("settings", AnyView(SettingsView(close: { _ in }, initialQuery: "", initialJump: "").environment(model).environment(EqualizerDraft(model))), NSSize(width: 1100, height: 760)),
        ]
        for (name, view, sz) in screens {
            let (window, host) = host(view, sz); await settle()
            var found = Found(); walk(host, &found, name)
            check(found.buttons > 5 && found.unnamed.isEmpty, "VoiceOver: every button has a name — \(name) (\(found.buttons) buttons)" + (found.unnamed.isEmpty ? "" : ":\n    " + found.unnamed.joined(separator: "\n    ")))
            window.orderOut(nil)
        }
        // The queue page carries the radio switch (a text button, named by its text).
        model.queue = album; model.navigate("queue")
        do {
            let (window, host) = host(MainWindowView().environment(model), size); await settle()
            var found = Found(); walk(host, &found, "queue")
            check(found.buttons > 5 && found.unnamed.isEmpty && found.names.contains(where: { $0.hasPrefix(tr("Radyo")) }), "VoiceOver: every button has a name — queue page with the radio switch (\(found.buttons) buttons)" + (found.unnamed.isEmpty ? "" : ":\n    " + found.unnamed.joined(separator: "\n    ")))
            window.orderOut(nil)
        }
        // Fullscreen with the visualizer, glass and lyrics on (the top-right switches).
        model.ui.fullscreenVisualizer = true; model.ui.fullscreenStyle = "glass"; model.ui.fullscreenVisualizerLyrics = true
        do {
            let (window, host) = host(FullscreenPlayer().environment(model).environment(\.theme, model.theme), size); await settle()
            var found = Found(); walk(host, &found, "fullscreen")
            check(found.buttons > 5 && found.unnamed.isEmpty, "VoiceOver: every button has a name — fullscreen with visualizer (\(found.buttons) buttons)" + (found.unnamed.isEmpty ? "" : ":\n    " + found.unnamed.joined(separator: "\n    ")))
            window.orderOut(nil)
        }
        // The update badge: absent without a newer release; with one, a short "Update available" pill in the top
        // bar whose VoiceOver name carries the version (Windows 1.0.0 badge).
        model.navigate("albums")
        for offered in [false, true] {
            model.update = offered ? UpdateInfo(version: "9.9.9", tag: "macos-v9.9.9", pageURL: "", assetURL: nil, assetName: nil, assetBytes: 0, sumsURL: nil, prerelease: false) : nil
            let (window, host) = host(MainWindowView().environment(model), NSSize(width: 1120, height: 720)); await settle()
            var found = Found(); walk(host, &found, "update badge")
            let name = UpdateBadge.accessibilityName("9.9.9")
            let any = found.names.contains { $0.hasPrefix(UpdateBadge.label) }
            if offered {
                let f = found.frames[name] ?? .zero
                check(model.availableUpdate == "9.9.9" && f.height >= 24 && f.height <= 30 && f.width >= 100 && f.width <= 200 && window.frame.contains(f),
                      "update badge: shown in the top bar as a pill (\(Int(f.width))×\(Int(f.height)) pt), VoiceOver name \"\(name)\"")
            } else {
                check(model.availableUpdate == nil && !any, "update badge: hidden when there is no newer release")
            }
            window.orderOut(nil)
        }
        model.update = nil
        check(!UpdateBadge.label.contains("9") && UpdateBadge.tooltip("9.9.9").contains("9.9.9"), "update badge: the label has no version number; the tooltip has it")

        // All tracks has the page's shuffle Play button too, and it plays exactly the rows the page shows. Its
        // filter row fits the column: at the minimum window the help button turns into a round "?" instead of
        // being cut to "F…", and it never reaches past the Play button's right edge.
        model.navigate("tracks")
        for sz in [NSSize(width: 1120, height: 720), NSSize(width: 1440, height: 900)] {
            let (window, host) = host(MainWindowView().environment(model), sz); await settle()
            var found = Found(); walk(host, &found, "all tracks")
            let play = found.frames[tr("Karışık sırayla oynat")], help = found.frames[tr("Filtre yardımı")]
            let rows = model.trackRows.map(\.path), plays = model.pagePlayTracks().map(\.path)
            check(play.map { window.frame.contains($0) } == true && !rows.isEmpty && plays == rows,
                  "All tracks \(Int(sz.width))×\(Int(sz.height)): the shuffle Play button is in the page header and plays the \(rows.count) rows shown")
            let fits = help.map { h in play.map { h.maxX <= $0.maxX + 1 } ?? false } ?? false
            // Either the round "?" (44 pt) or the whole "Filtre yardımı" label (over 100 pt); anything between is
            // a squeezed, cut-off label.
            let hw = help?.width ?? 0
            let full = sz.width >= 1440 ? hw > 100 : (abs(hw - 44) < 1 || hw > 100)
            check(fits && full, "All tracks \(Int(sz.width))×\(Int(sz.height)): the filter row fits (help button \(Int(help?.width ?? 0)) pt wide, ends at \(Int(help?.maxX ?? 0)), Play ends at \(Int(play?.maxX ?? 0)))" + (sz.width >= 1440 ? ", full label at the default size" : ""))
            window.orderOut(nil)
        }

        // The sidebar at the minimum window size (1120×720) and the default height: every page button sits
        // fully above Settings (walkthrough: "Statistics" was half hidden at 720 pt).
        for height in [720.0, 900.0] {
            let sz = NSSize(width: 1120, height: height)
            model.navigate("albums")
            let (window, host) = host(MainWindowView().environment(model), sz); await settle()
            var found = Found(); walk(host, &found, "sidebar")
            let rail = ["Albümler", "Sanatçılar", "Tüm parçalar", "Favoriler", "Çalma listeleri", "Çalma kuyruğu", "Göz at", "İstatistikler"].map { tr($0) }
            let floor = found.frames[tr("Ayarlar")]?.maxY ?? .infinity
            let hidden = rail.filter { n in guard let f = found.frames[n] else { return true }; return f.minY < floor + 4 || !window.frame.contains(f) }
            check(hidden.isEmpty, "sidebar at 1120×\(Int(height)): every page button visible above Settings" + (hidden.isEmpty ? "" : " — cut off: " + hidden.joined(separator: ", ")))
            window.orderOut(nil)
        }
        // The smart playlist editor at its window size shows every control unscrolled (walkthrough: "Filter
        // examples" sat below the fold at 620×730).
        for smart in [true, false] {
            let p = LocalPlaylist(); p.name = "Akıllı: Caz"; if smart { p.smartQuery = "genre:Caz" }
            let sz = PlaylistEditor.size(smart: smart)
            let (window, host) = host(PlaylistEditorView(draft: p, existing: nil, smart: smart, initial: [], title: tr("Çalma listesi oluştur"), close: {}).environment(model).environment(\.theme, model.theme), sz); await settle()
            var found = Found(); walk(host, &found, "editor")
            let wanted = smart ? [tr("Filtre örnekleri"), tr("Oluştur"), tr("Vazgeç")] : [tr("Kapak seç…"), tr("Oluştur"), tr("Vazgeç")]
            // The form scrolls above the footer: its last control must end above the footer's buttons
            // (screen coordinates grow upwards), not merely inside the window.
            let footerTop = found.frames[tr("Vazgeç")].map { $0.maxY } ?? .infinity
            let outside = wanted.filter { n in
                guard let f = found.frames[n] else { return true }
                return !window.frame.insetBy(dx: -1, dy: -1).contains(f) || (n != tr("Oluştur") && n != tr("Vazgeç") && f.minY < footerTop + 4)
            }
            if ProcessInfo.processInfo.environment["FAEMYR_AX_DUMP"] != nil { print(wanted.map { "\($0) \(found.frames[$0].map { NSStringFromRect($0) } ?? "-")" }) }
            check(outside.isEmpty, "playlist editor\(smart ? " (smart)" : ""): every control visible at \(Int(sz.width))×\(Int(sz.height))" + (outside.isEmpty ? "" : " — hidden or missing: " + outside.joined(separator: ", ")))
            window.orderOut(nil)
        }
        // Space: a text field being edited keeps it (typing), anything else plays or pauses.
        do {
            let (window, _) = host(Color.clear, NSSize(width: 300, height: 100))
            let field = NSTextField(frame: NSRect(x: 10, y: 10, width: 200, height: 24)); window.contentView?.addSubview(field)
            window.makeFirstResponder(nil)
            let idle = KeyFocus.typing(in: window)
            window.makeFirstResponder(field)
            let editing = KeyFocus.typing(in: window)
            let fka = NSApp.isFullKeyboardAccessEnabled
            check(editing && (fka ? idle : !idle), "Space: a text field being edited keeps the key; otherwise it plays or pauses" + (fka ? " (keyboard navigation is on here: Space then presses the focused control)" : ""))
            window.orderOut(nil)
        }
        print(failures == 0 ? "accessibility: ALL PASSED" : "accessibility: \(failures) FAILURE(S)")
        model.audio.shutdown()
        exit(failures == 0 ? 0 : 1)
    }
}
