import SwiftUI
import AppKit
import FaemyrCore

@MainActor final class SettingsController: NSObject, NSWindowDelegate {
    static let shared = SettingsController()
    var window: NSWindow?
    weak var model: AppModel?
    var snapshot: (String, AppearancePreferences, InterfacePreferences, PanelPreferences, AudioPreferences, LyricsPreferences, ArtistPhotoPreferences, VisualizerMode, PlayerPreferences, EqualizerPreferences, PlaybackPreferences)?
    var committed = false

    func open(_ model: AppModel) {
        self.model = model
        if let w = window { model.settingsJump += 1; w.makeKeyAndOrderFront(nil); return }
        snapshot = (model.themeId, model.appearance, model.ui, model.panel, model.audioPrefs, model.lyricsPrefs, model.photoPrefs, model.visualizerMode, model.playerPrefs, model.equalizerPrefs, model.playbackPrefs)
        committed = false
        let screen = (NSApp.mainWindow?.screen ?? NSScreen.main)?.visibleFrame ?? NSRect(x: 0, y: 0, width: 1440, height: 900)
        let frame = Self.frame(near: NSApp.mainWindow?.frame, visible: screen)
        let w = NSWindow(contentRect: NSRect(origin: .zero, size: frame.size), styleMask: [.titled, .closable, .resizable, .fullSizeContentView], backing: .buffered, defer: false)
        w.title = tr("Faemyr — Ayarlar"); w.titlebarAppearsTransparent = true
        w.minSize = NSSize(width: min(820, screen.width), height: min(600, screen.height))
        let host = NSHostingView(rootView: SettingsView(close: { [weak self] save in self?.finish(save) }).environment(model).environment(EqualizerDraft(model)))
        host.sizingOptions = []   // the content scrolls; it must never grow the window past the screen
        w.contentView = host
        w.delegate = self; w.isReleasedWhenClosed = false
        w.setFrame(frame, display: false)
        window = w; w.makeKeyAndOrderFront(nil)
    }
    /// 1060 × 860 when there is room, otherwise the screen's visible area less a margin, so Save and Cancel at
    /// the bottom are always on screen; centred on the main window and kept inside the visible area.
    static func frame(near main: NSRect?, visible: NSRect) -> NSRect {
        let width = min(1060, (visible.width - 40).rounded(.down)), height = min(860, (visible.height - 24).rounded(.down))
        let center = main.map { NSPoint(x: $0.midX, y: $0.midY) } ?? NSPoint(x: visible.midX, y: visible.midY)
        let x = (center.x - width / 2).clamped(visible.minX + 20, visible.maxX - 20 - width)
        let y = (center.y - height / 2).clamped(visible.minY + 12, visible.maxY - 12 - height)
        return NSRect(x: x.rounded(.down), y: y.rounded(.down), width: width, height: height)
    }
    func finish(_ save: Bool) {
        guard let model else { return }
        if save {
            model.ui.validate(); model.ui.save(); model.appearance.save(); Themes.saveThemeId(model.themeId); model.panel.save(); model.audioPrefs.save()
            model.lyricsPrefs.save(); model.photoPrefs.save(); model.playerPrefs.save()
            try? model.equalizerPrefs.save(); model.applyEqualizerLive(model.equalizerPrefs.profile)
            model.playbackPrefs.save()
            var v = VisualizerPreferences(); v.mode = model.visualizerMode; v.save()
            committed = true
        }
        window?.close()
    }
    func windowWillClose(_ notification: Notification) {
        if !committed, let s = snapshot, let model {
            model.themeId = s.0; model.appearance = s.1; model.ui = s.2; model.panel = s.3; model.audioPrefs = s.4; model.lyricsPrefs = s.5; model.photoPrefs = s.6; model.visualizerMode = s.7; model.playerPrefs = s.8
            model.equalizerPrefs = s.9; model.applyEqualizerLive(s.9.profile)
            model.playbackPrefs = s.10; model.audio.setCrossfade(seconds: s.10.crossfadeSeconds)
            model.applyAppearance()
        }
        model?.showSettings = false
        model?.refresh()
        window = nil
    }
}
