import SwiftUI
import AppKit
import FaemyrCore

final class AppDelegate: NSObject, NSApplicationDelegate {
    var model: AppModel?
    func applicationShouldTerminateAfterLastWindowClosed(_ sender: NSApplication) -> Bool { true }
    func applicationDidFinishLaunching(_ notification: Notification) {
        // A downloaded app opened in place runs from a random read-only copy (App Translocation); macOS
        // then treats each launch as a different location and may ask for folder access again.
        guard Bundle.main.bundlePath.contains("/AppTranslocation/") else { return }
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.8) {
            let a = NSAlert()
            a.messageText = tr("Faemyr'ı Uygulamalar klasörüne taşı")
            a.informativeText = tr("Faemyr indirildiği yerden açıldı. macOS bu durumda verdiğin klasör izinlerini her açılışta yeniden sorabilir. Faemyr'ı kapatıp Finder'da Uygulamalar klasörüne sürükle, sonra oradan aç; izinleri bir kez vermen yeter.")
            a.addButton(withTitle: tr("Uygulamalar klasörünü aç")); a.addButton(withTitle: tr("Tamam"))
            if a.runModal() == .alertFirstButtonReturn { NSWorkspace.shared.open(URL(fileURLWithPath: "/Applications")) }
        }
    }
    func applicationWillTerminate(_ notification: Notification) { MainActor.assumeIsolated { model?.shutdown() } }
    func application(_ application: NSApplication, open urls: [URL]) {
        // Finder → Open With: add the files' folder to the library and play the first file.
        MainActor.assumeIsolated {
            guard let model else { return }
            Task {
                for url in urls { if let tracks = try? await MetadataReader.readLibraryFile(url.path, covers: Paths.file("covers")) { model.applyImported(url.path, tracks) } }
                model.refresh()
                if let first = urls.first, let t = model.library.first(where: { $0.path == first.path || $0.cueSheetPath == first.path }) {
                    model.queue = [t]; model.queueIndex = 0; model.order.reset(1, 0); try? await model.play(t)
                }
            }
        }
    }
}

struct FaemyrApp: App {
    @NSApplicationDelegateAdaptor(AppDelegate.self) var delegate
    @Local private var model = AppModel()
    var body: some Scene {
        WindowGroup("Faemyr") {
            MainWindowView()
                .environment(model)
                .onAppear { delegate.model = model; MediaControls.shared.configure(model); KeyFocus.playPause = { Task { await model.togglePlayback() } } }
                .onChange(of: model.showSettings) { if model.showSettings { SettingsController.shared.open(model) } }
        }
        .windowStyle(.hiddenTitleBar)
        .defaultSize(width: 1440, height: 900)
        .commands {
            CommandGroup(replacing: .appInfo) {
                Button(tr("Faemyr Hakkında")) {
                    NSApp.orderFrontStandardAboutPanel(options: [
                        .applicationVersion: AppBrand.version,
                        .credits: LicenceText.aboutCredits()
                    ])
                }
            }
            CommandGroup(replacing: .appSettings) { Button(tr("Ayarlar") + "…") { model.showSettings = true }.keyboardShortcut(",") }
            CommandGroup(replacing: .newItem) {
                Button(tr("Müzik klasörünü seç") + "…") { model.addFolder() }.keyboardShortcut("o")
                Button(tr("Yeniden tara")) { model.rescan() }.keyboardShortcut("r")
            }
            CommandGroup(replacing: .undoRedo) { Button(tr("Kuyruk değişikliğini geri al")) { model.undoQueue() }.keyboardShortcut("z").disabled(model.queueUndo.isEmpty) }
            CommandMenu(tr("Oynatıcı")) {
                // Space is handled by the key monitor below so it can reach text fields (no key equivalent here).
                Button(tr("Oynat / duraklat") + "  (" + tr("Boşluk") + ")") { Task { await model.togglePlayback() } }
                Button(tr("Sonraki parça")) { Task { await model.advance(natural: false) } }.keyboardShortcut(.rightArrow, modifiers: .command)
                Button(tr("Önceki parça")) { Task { await model.previous() } }.keyboardShortcut(.leftArrow, modifiers: .command)
                Divider()
                Button(tr("Karışık çalma")) { model.toggleShuffle() }.keyboardShortcut("s", modifiers: [.command, .option])
                Button(tr("Tekrar")) { model.cycleRepeat() }.keyboardShortcut("r", modifiers: [.command, .option])
                Divider()
                Button(tr("Tam ekran oynatıcı")) { model.fullscreen.toggle() }.keyboardShortcut("f", modifiers: [.command, .control])
                Button(tr("Mini oynatıcı")) { MiniPlayerController.shared.toggle(model) }.keyboardShortcut("m", modifiers: [.command, .shift])
            }
            CommandMenu(tr("Görünüm")) {
                Button(tr("Ara")) { NotificationCenter.default.post(name: .faemyrFocusSearch, object: nil) }.keyboardShortcut("f")
                Button(tr("Geri")) { model.navigateBack() }.keyboardShortcut("[")
                Button(tr(model.ui.showRightPanel ? "Sağ paneli gizle" : "Sağ paneli göster")) { model.ui.showRightPanel.toggle(); model.saveInterface() }.keyboardShortcut("\\")
                Divider()
                Button(tr("Albümler")) { model.navigate("albums") }.keyboardShortcut("1")
                Button(tr("Sanatçılar")) { model.navigate("artists") }.keyboardShortcut("2")
                Button(tr("Tüm parçalar")) { model.navigate("tracks") }.keyboardShortcut("3")
                Button(tr("Favoriler")) { model.navigate("favorites") }.keyboardShortcut("4")
                Button(tr("Çalma listeleri")) { model.navigate("playlists") }.keyboardShortcut("5")
                Button(tr("Çalma kuyruğu")) { model.navigate("queue") }.keyboardShortcut("6")
            }
        }
    }
}

// Mac keys (accessibility, step 11): Space plays or pauses unless a text field has focus; ⌃F6 / ⌃⇧F6 move
// focus to the next / previous pane; Esc leaves fullscreen. ⌘← / ⌘→ are menu shortcuts.
NSEvent.addLocalMonitorForEvents(matching: .keyDown) { e in
    let mods = e.modifierFlags.intersection([.command, .option, .control, .shift])
    if e.keyCode == 53, let w = NSApp.keyWindow, w.styleMask.contains(.fullScreen) { w.toggleFullScreen(nil) }
    if e.keyCode == 49, mods.isEmpty, !KeyFocus.typing(in: e.window) {
        MainActor.assumeIsolated { KeyFocus.playPause?() }
        return nil
    }
    if e.keyCode == 97, mods == .control || mods == [.control, .shift] {
        NotificationCenter.default.post(name: .faemyrCyclePane, object: nil, userInfo: ["back": mods.contains(.shift)])
        return nil
    }
    return e
}
// The unpacked new version, started by the old one: replace the installed app and open it (no window of its own).
if let i = CommandLine.arguments.firstIndex(of: AppUpdater.applyArgument) {
    exit(MainActor.assumeIsolated { UpdateHelper.run(Array(CommandLine.arguments[(i + 1)...])) })
}
if let reason = DevRunGuard.refusal(arguments: CommandLine.arguments, environment: ProcessInfo.processInfo.environment) {
    FileHandle.standardError.write(Data(("Faemyr: " + reason + "\n").utf8))
    exit(2)
}
if !MainActor.assumeIsolated({ Snapshot.runIfRequested() }) {
    // A restore chosen in Settings → Bakım replaces data files before anything reads them.
    DataBackup.applyPendingRestore()
    FaemyrApp.main()
}
