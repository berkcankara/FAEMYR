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
        let w = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 1060, height: 860), styleMask: [.titled, .closable, .resizable, .fullSizeContentView], backing: .buffered, defer: false)
        w.title = tr("Faemyr — Ayarlar"); w.titlebarAppearsTransparent = true; w.minSize = NSSize(width: 820, height: 600)
        w.contentView = NSHostingView(rootView: SettingsView(close: { [weak self] save in self?.finish(save) }).environment(model).environment(EqualizerDraft(model)))
        w.delegate = self; w.isReleasedWhenClosed = false
        if let main = NSApp.mainWindow { let f = main.frame; w.setFrameOrigin(NSPoint(x: f.midX - 530, y: max(f.minY, f.midY - 430))) } else { w.center() }
        window = w; w.makeKeyAndOrderFront(nil)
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
