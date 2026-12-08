import SwiftUI
import AppKit
import FaemyrCore

/// `Faemyr --snapshot out.png --view verify-a11y` (temporary data directory only, made-up tracks, nothing read
/// or played): renders the main window on an album page with the right panel, fullscreen with the
/// visualizer, the mini player and Settings, walks the accessibility tree SwiftUI builds for VoiceOver and
/// lists every button that has no name; also checks the Space key's text-field rule.
@MainActor enum AccessibilityCheck {
    struct Found { var buttons = 0; var unnamed: [String] = []; var names: [String] = [] }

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
            if label.isEmpty && title.isEmpty {
                let help = text("accessibilityHelp", .help)
                found.unnamed.append(path + " [" + role + (help.isEmpty ? "" : " help: " + help) + "]")
            }
        }
        let name = label.isEmpty ? title : label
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
