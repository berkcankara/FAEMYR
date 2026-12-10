import SwiftUI
import AppKit
import FaemyrCore

// Settings → Bakım (MaintenanceSettings.cs): updates, backups, diagnostics, licences. Actions here apply at once.

extension AppModel {
    /// The daily update check 20 s after start (when allowed and due), then a backup 10 s later.
    func startMaintenance() {
        guard !maintenanceStarted else { return }
        maintenanceStarted = true
        Task { @MainActor [weak self] in
            try? await Task.sleep(for: .seconds(20))
            guard let self else { return }
            // A finished update leaves the previous app and the unpacked copy behind (30 s after start, as on Windows).
            if !AppBrand.offline("UPDATE") { let bundle = Bundle.main.bundlePath; Task.detached(priority: .utility) { try? await Task.sleep(for: .seconds(10)); AppUpdater.cleanUp(bundle: bundle) } }
            if updatePrefs.autoCheck, !AppBrand.offline("UPDATE"), Date().timeIntervalSince(updatePrefs.lastCheck ?? .distantPast) > 20 * 3600 {
                await checkForUpdates()
            }
            try? await Task.sleep(for: .seconds(10))
            if await Task.detached(operation: { DataBackup.due() }).value { await backupNow("daily") }
        }
    }

    /// A newer macOS release that the user has not skipped.
    var availableUpdate: String? {
        let _ = maintenanceRevision
        return UpdateChecker.badgeVersion(found: update?.version, stored: updatePrefs.latest, skipped: updatePrefs.skipped)
    }

    @discardableResult func checkForUpdates() async -> String {
        do {
            let found = try await UpdateChecker.check()
            update = found
            updatePrefs.lastCheck = Date(); updatePrefs.latest = found?.version; updatePrefs.save()
            maintenanceRevision += 1
            return found.map { trn("Faemyr {0} kullanılabilir.", $0.version) } ?? tr("Faemyr güncel.")
        } catch {
            ErrorLog.write("Update", error)
            maintenanceRevision += 1
            return trn("Güncellemeler denetlenemedi: {0}", error.localizedDescription)
        }
    }

    /// Tests answer the question, catch the helper and the quit, and point the downloads at a fake GitHub.
    struct UpdateHooks {
        var confirm: ((String, String) -> Bool)?
        var launch: ((String, [String]) -> Void)?
        var quit: (() -> Void)?
        var openPage: ((URL) -> Void)?
        var transport: UpdateChecker.Transport?
        var bundle: String?
    }
    static var updateHooks = UpdateHooks()

    var updateBundle: String { Self.updateHooks.bundle ?? Bundle.main.bundlePath }
    /// How a click on the badge or the Settings button takes the update: in place, or on the download page.
    var updateMethod: AppUpdater.Method {
        if updateReplaceable == nil { updateReplaceable = AppUpdater.canReplace(updateBundle) }
        guard updateReplaceable == true else { return .page }
        // Before the first check of this run only the stored version is known; the click checks again.
        return update.map { AppUpdater.installable($0) ? .install : .page } ?? .install
    }

    /// One click from the badge or Settings: ask once, download and check the new version, hand over to the
    /// unpacked Faemyr and quit. It replaces this app, opens the new one and keeps every setting and the library.
    @discardableResult func startUpdate() async -> String? {
        guard updateProgress == nil else { return nil }
        let hooks = Self.updateHooks
        func openPage(_ s: String) { if let u = URL(string: s) { if let o = hooks.openPage { o(u) } else { NSWorkspace.shared.open(u) } } }
        if update == nil, availableUpdate != nil { _ = await checkForUpdates() }
        guard let u = update, availableUpdate == u.version else { openPage(update?.pageURL ?? UpdateChecker.releasesPage); return nil }
        guard updateMethod == .install else { openPage(u.pageURL); return nil }
        let question = trn("Faemyr {0} indirilip kurulsun mu?", u.version)
        let detail = tr("İndirme bitince Faemyr kısa bir süre kapanıp yeniden açılır. Kütüphanen, favorilerin, çalma listelerin ve ayarların korunur.")
        let yes = hooks.confirm?(question, detail) ?? {
            let a = NSAlert(); a.messageText = question; a.informativeText = detail
            a.addButton(withTitle: tr("Güncelle")); a.addButton(withTitle: tr("Vazgeç"))
            return a.runModal() == .alertFirstButtonReturn
        }()
        guard yes else { return nil }
        let downloading = tr("İndiriliyor")
        updateProgress = downloading + " · 0 %"
        do {
            let transport = hooks.transport ?? UpdateChecker.urlSessionTransport
            let files = hooks.transport.map { UpdateChecker.fileTransport($0) } ?? UpdateChecker.urlSessionFileTransport
            let zip = try await UpdateChecker.download(u, to: AppUpdater.downloadFolder, transport: transport, files: files) { p in
                Task { @MainActor [weak self] in
                    guard let self, self.updateProgress?.hasPrefix(downloading) == true else { return }
                    self.updateProgress = downloading + " · \(Int((p * 100).rounded())) %"
                }
            }
            updateProgress = tr("Hazırlanıyor…")
            let bundle = updateBundle, version = u.version
            let app = try await Task.detached { () -> String in
                defer { try? FileManager.default.removeItem(atPath: zip) }
                return try AppUpdater.unpack(zip, version: version, requirement: AppUpdater.designatedRequirement(bundle))
            }.value
            updateProgress = tr("Kuruluyor…")
            let command = AppUpdater.helperCommand(app: app, target: bundle, pid: ProcessInfo.processInfo.processIdentifier, version: version)
            if let launch = hooks.launch { launch(command.executable, command.arguments) }
            else {
                let p = Process(); p.executableURL = URL(fileURLWithPath: command.executable); p.arguments = command.arguments
                try p.run()
            }
            if let quit = hooks.quit { quit() } else { audio.stop(); isPlaying = false; isPaused = false; NSApp.terminate(nil) }
            return tr("Kuruluyor…")
        } catch {
            ErrorLog.write("Update download", error, context: u.assetName)
            updateProgress = nil
            return tr("Güncelleme indirilemedi: ") + error.localizedDescription
        }
    }

    func skipUpdate() {
        guard let v = availableUpdate else { return }
        updatePrefs.skipped = v; updatePrefs.save(); maintenanceRevision += 1
    }

    @discardableResult func backupNow(_ reason: String) async -> String {
        saveSession(); saveListening(); playerPrefs.save()
        let result = await Task.detached { () -> Result<String?, Error> in
            do { return .success(try DataBackup.create(reason)) } catch { return .failure(error) }
        }.value
        maintenanceRevision += 1
        switch result {
        case .success(let path): return path.map { trn("Yedek kaydedildi: {0}", ($0 as NSString).lastPathComponent) } ?? tr("Yedeklenecek veri yok.")
        case .failure(let error): ErrorLog.write("Backup", error); return trn("Yedek alınamadı: {0}", error.localizedDescription)
        }
    }

    /// Restoring replaces open files, so Faemyr stops playback, quits and applies the backup at its next start
    /// (after a safety copy of the current state).
    func restoreBackup(_ b: BackupInfo) {
        do { try DataBackup.scheduleRestore(b.path) } catch { alert(error.localizedDescription); return }
        audio.stop(); isPlaying = false; isPaused = false
        restartApp()
    }

    func restartApp() {
        let bundle = Bundle.main.bundlePath
        if bundle.hasSuffix(".app") {
            let p = Process()
            p.executableURL = URL(fileURLWithPath: "/bin/sh")
            p.arguments = ["-c", "while /bin/kill -0 \(ProcessInfo.processInfo.processIdentifier) 2>/dev/null; do sleep 0.2; done; /usr/bin/open \"$0\"", bundle]
            try? p.run()
        }
        NSApp.terminate(nil)
    }

    func diagnosticsContext() -> DiagnosticsPackage.Context {
        func sysctl(_ name: String) -> String {
            var size = 0
            guard sysctlbyname(name, nil, &size, nil, 0) == 0, size > 0 else { return "?" }
            var buffer = [CChar](repeating: 0, count: size)
            guard sysctlbyname(name, &buffer, &size, nil, 0) == 0 else { return "?" }
            return String(cString: buffer)
        }
        let info = ProcessInfo.processInfo
        var system = [
            "Faemyr \(AppBrand.version) (macOS \(UpdateChecker.currentIsPreview ? "preview" : "release"), \(UpdateChecker.architecture))",
            "macOS \(info.operatingSystemVersionString)",
            "Model: \(sysctl("hw.model"))",
            "CPU: \(sysctl("machdep.cpu.brand_string")) · \(info.activeProcessorCount) cores",
            String(format: "Memory: %.0f GB", Double(info.physicalMemory) / 1_073_741_824),
            "Language: \(L.current) · system locale \(Locale.current.identifier)",
            "Theme: \(themeId)",
            "Data folder: \(Paths.data)",
        ]
        for s in NSScreen.screens { system.append(String(format: "Screen: %.0f×%.0f pt @%.0fx", s.frame.width, s.frame.height, s.backingScaleFactor)) }
        let deviceName = audioPrefs.automaticOutput
            ? "Automatic (system default: \(AudioDevices.name(AudioDevices.defaultOutput())))"
            : (devices.first { $0.uid == audioPrefs.deviceId }?.name ?? "missing device")
        let deviceList = devices.map { d in d.name + (d.rates.isEmpty ? "" : " · " + d.rates.map { String(format: "%g", $0 / 1000) }.joined(separator: "/") + " kHz") }
        let signal = now != nil && (isPlaying || isPaused) ? signalRaw : "Nothing is playing."
        return .init(library: library, roots: roots, signal: signal, device: deviceName, devices: deviceList, system: system)
    }

    func diagnosticsConfirmation() -> NSAlert {
        let confirm = NSAlert()
        confirm.messageText = tr("Tanılama paketi")
        confirm.informativeText = tr("Pakete girecekler:") + "\n" + DiagnosticsPackage.contents.map { "• " + $0 }.joined(separator: "\n")
            + "\n\n" + tr("macOS ve ekran bilgisi, ses aygıtları ve sinyal yolu, arşivin yalnızca biçim sayıları, davranış ayarları ve hata günlükleri. Arşiv veritabanı, dosya ve parça adları, favoriler, çalma listeleri, dinleme geçmişi, hesaplar ve token'lar eklenmez; müzik klasörleri ve ev klasörü yer tutucuyla yazılır. Paket hiçbir yere gönderilmez.")
        confirm.addButton(withTitle: tr("Kaydet") + "…"); confirm.addButton(withTitle: tr("Vazgeç"))
        return confirm
    }

    func saveDiagnostics() async -> String? {
        let confirm = diagnosticsConfirmation()
        guard confirm.runModal() == .alertFirstButtonReturn else { return nil }
        let panel = NSSavePanel()
        let f = DateFormatter(); f.locale = Locale(identifier: "en_US_POSIX"); f.dateFormat = "yyyyMMdd-HHmm"
        panel.nameFieldStringValue = "Faemyr-diagnostics-\(f.string(from: Date())).zip"
        panel.directoryURL = FileManager.default.urls(for: .desktopDirectory, in: .userDomainMask).first
        guard panel.runModal() == .OK, let target = panel.url else { return nil }
        let context = diagnosticsContext()
        let error = await Task.detached { () -> Error? in
            do { try DiagnosticsPackage.create(target.path, context); return nil } catch { return error }
        }.value
        if let error { ErrorLog.write("Diagnostics", error); return trn("Tanılama paketi kaydedilemedi: {0}", error.localizedDescription) }
        NSWorkspace.shared.activateFileViewerSelecting([target])
        return trn("Tanılama paketi kaydedildi: {0}", target.lastPathComponent)
    }
}

// MARK: - Update helper

/// `Faemyr --apply-update <installed Faemyr.app> <pid> <version>`, run from the unpacked new version
/// (RunApply in AppUpdater.cs). Offline test runs (FAEMYR_UPDATE_OFFLINE=1) neither show an alert nor relaunch.
enum UpdateHelper {
    @MainActor static func run(_ args: [String]) -> Int32 {
        guard args.count >= 3, let pid = Int32(args[1]), !args[0].isEmpty else {
            FileHandle.standardError.write(Data("Faemyr: --apply-update needs <app> <pid> <version>.\n".utf8)); return 2
        }
        let target = (args[0] as NSString).standardizingPath, version = args[2]
        let error = AppUpdater.runApply(target: target, pid: pid, version: version)
        let test = AppBrand.offline("UPDATE")
        if let error {
            let text = tr("Güncelleme tamamlanamadı; Faemyr'in önceki sürümü olduğu gibi duruyor. Ayrıntılar hata günlüğünde.") + "\n\n" + error.localizedDescription
            if test { FileHandle.standardError.write(Data(("Faemyr: " + text + "\n").utf8)) }
            else {
                NSApplication.shared.setActivationPolicy(.accessory); NSApp.activate(ignoringOtherApps: true)
                let a = NSAlert(); a.alertStyle = .warning; a.messageText = "Faemyr"; a.informativeText = text; a.runModal()
            }
        }
        // Open whatever is now installed: the new version, or the old one after a rollback.
        if !test, AppUpdater.isFaemyr(target, version: nil) {
            var open = ["-n", target]
            // A data folder chosen for this run (FAEMYR_DATA_DIRECTORY) travels with it; otherwise the normal one is used.
            if let data = ProcessInfo.processInfo.environment["FAEMYR_DATA_DIRECTORY"], !data.isEmpty { open = ["--env", "FAEMYR_DATA_DIRECTORY=" + data] + open }
            let p = Process(); p.executableURL = URL(fileURLWithPath: "/usr/bin/open"); p.arguments = open
            do { try p.run(); p.waitUntilExit() } catch { ErrorLog.write("Update restart", error); ErrorLog.flush(); return 1 }
        }
        return error == nil ? 0 : 1
    }
}

// MARK: - Licences

enum LicenceText {
    /// Bundled as Contents/Resources/LICENSE.txt and THIRD-PARTY-NOTICES.txt; development runs read the repository.
    static func url(_ bundled: String, _ repository: String) -> URL? {
        if let u = Bundle.main.url(forResource: bundled, withExtension: "txt") { return u }
        let repo = URL(fileURLWithPath: #filePath).deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent()
        let u = repo.appendingPathComponent(repository)
        return FileManager.default.fileExists(atPath: u.path) ? u : nil
    }
    static var licence: URL? { url("LICENSE", "LICENSE.md") }
    static var notices: URL? { url("THIRD-PARTY-NOTICES", "macOS/THIRD-PARTY-NOTICES-macOS.md") }
    static var licenceFolder: URL? { Bundle.main.url(forResource: "LICENSE", withExtension: "txt")?.deletingLastPathComponent() }
    static func text(_ url: URL?) -> String { url.flatMap { try? String(contentsOf: $0, encoding: .utf8) } ?? tr("Bu derlemede lisans dosyası bulunamadı.") }

    /// About panel credits: the third-party notices and the licence in full (scrollable).
    static func aboutCredits() -> NSAttributedString {
        let body: [NSAttributedString.Key: Any] = [.font: NSFont.systemFont(ofSize: 11), .foregroundColor: NSColor.secondaryLabelColor]
        let head: [NSAttributedString.Key: Any] = [.font: NSFont.boldSystemFont(ofSize: 11), .foregroundColor: NSColor.labelColor]
        let s = NSMutableAttributedString(string: tr("Üçüncü taraf bildirimleri") + "\n", attributes: head)
        s.append(NSAttributedString(string: text(notices) + "\n\n", attributes: body))
        s.append(NSAttributedString(string: tr("Faemyr lisansı") + "\n", attributes: head))
        s.append(NSAttributedString(string: text(licence), attributes: body))
        return s
    }

    @MainActor static func show(_ title: String, _ url: URL?) {
        let w = NSPanel(contentRect: NSRect(x: 0, y: 0, width: 720, height: 640), styleMask: [.titled, .closable, .resizable, .utilityWindow], backing: .buffered, defer: false)
        w.title = title; w.isReleasedWhenClosed = false
        let scroll = NSTextView.scrollableTextView()
        if let tv = scroll.documentView as? NSTextView {
            tv.isEditable = false; tv.font = .monospacedSystemFont(ofSize: 12, weight: .regular); tv.string = text(url)
            tv.textContainerInset = NSSize(width: 14, height: 14)
        }
        w.contentView = scroll; w.center(); w.makeKeyAndOrderFront(nil)
        windows.append(w)
    }
    @MainActor static var windows: [NSPanel] = []
}

// MARK: - Settings rows (Settings → Bakım)

let maintenanceDate: DateFormatter = { let f = DateFormatter(); f.dateStyle = .medium; f.timeStyle = .short; return f }()
func maintenanceDateText(_ d: Date) -> String { maintenanceDate.locale = L.locale; return maintenanceDate.string(from: d) }

struct UpdateControl: View {
    @Environment(AppModel.self) var model
    @Environment(\.theme) var theme
    @Local private var note: String?
    @Local private var busy = false

    var status: String {
        let _ = model.maintenanceRevision
        var lines = [trn("Bu sürüm: {0}", AppBrand.version)]
        if let v = model.availableUpdate { lines.append(trn("Yeni sürüm: Faemyr {0}", v)) }
        if let p = model.updateProgress { lines.append(p) }
        else if model.updatePrefs.lastCheck != nil { lines.append(tr("Faemyr güncel.")) }
        if let last = model.updatePrefs.lastCheck { lines.append(trn("Son denetim: {0}", maintenanceDateText(last))) }
        if let s = model.updatePrefs.skipped { lines.append(trn("Atlanan sürüm: {0}", s)) }
        return lines.joined(separator: "\n")
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            Text(status + (note.map { "\n" + $0 } ?? "")).font(.system(size: 12.5)).foregroundStyle(theme.muted).fixedSize(horizontal: false, vertical: true)
            HStack(spacing: 8) {
                Button(tr("Şimdi kontrol et")) { run { note = await model.checkForUpdates() } }.buttonStyle(FButtonStyle()).disabled(busy)
                if let v = model.availableUpdate {
                    Button(model.updateMethod == .page ? tr("İndirme sayfasını aç") : trn("Faemyr {0} sürümüne güncelle", v)) { run { if let n = await model.startUpdate() { note = n } } }
                        .buttonStyle(FButtonStyle(background: theme.accent, foreground: theme.onAccent)).disabled(busy || model.updateProgress != nil)
                    Button(tr("Sürüm notları")) { if let u = URL(string: model.update?.pageURL ?? UpdateChecker.releasesPage) { NSWorkspace.shared.open(u) } }.buttonStyle(FButtonStyle())
                    Button(tr("Bu sürümü atla")) { model.skipUpdate() }.buttonStyle(FButtonStyle())
                }
            }
        }
    }
    func run(_ work: @escaping @MainActor () async -> Void) { busy = true; Task { @MainActor in await work(); busy = false } }
}

struct BackupControl: View {
    @Environment(AppModel.self) var model
    @Environment(\.theme) var theme
    @Local private var note: String?
    @Local private var busy = false
    @Local private var backups: [BackupInfo] = []
    @Local private var selected: String?
    @Local private var confirmRestore = false

    var body: some View {
        let _ = model.maintenanceRevision
        VStack(alignment: .leading, spacing: 10) {
            if DataBackup.restorePending() {
                Text(tr("Bir geri yükleme bekliyor; Faemyr yeniden açıldığında uygulanacak.")).font(.system(size: 12.5)).foregroundStyle(theme.accent)
            }
            VStack(spacing: 0) {
                if backups.isEmpty { Text(tr("Henüz yedek yok.")).font(.system(size: 12.5)).foregroundStyle(theme.muted).padding(10).frame(maxWidth: .infinity, alignment: .leading) }
                ForEach(backups) { b in
                    let active = selected == b.path
                    HStack {
                        Text(maintenanceDateText(b.created)).font(.system(size: 13, weight: active ? .semibold : .regular))
                        Text("v" + b.version + " · " + reasonLabel(b.reason) + (b.fromWindows ? " · Windows" : "")).font(.system(size: 12)).foregroundStyle(active ? theme.onAccent.opacity(0.85) : theme.muted)
                        Spacer()
                        Text(ByteCountFormatter.string(fromByteCount: b.bytes, countStyle: .file)).font(.system(size: 12)).foregroundStyle(active ? theme.onAccent.opacity(0.85) : theme.muted)
                    }
                    .foregroundStyle(active ? theme.onAccent : theme.ink)
                    .padding(.horizontal, 12).frame(height: 34)
                    .background(RoundedRectangle(cornerRadius: 6).fill(active ? theme.accent : Color.clear))
                    .contentShape(Rectangle())
                    .onTapGesture { selected = b.path }
                    .accessibilityElement(children: .combine).accessibilityAddTraits(active ? [.isSelected, .isButton] : .isButton)
                }
            }
            .padding(4).background(RoundedRectangle(cornerRadius: theme.buttonRadius).fill(theme.control))
            HStack(spacing: 8) {
                Button(tr("Şimdi yedekle")) { busy = true; Task { @MainActor in note = await model.backupNow("manual"); await reload(); busy = false } }.buttonStyle(FButtonStyle()).disabled(busy)
                Button(tr("Seçili yedeği geri yükle") + "…") { confirmRestore = true }.buttonStyle(FButtonStyle()).disabled(busy || selected == nil)
                Button(tr("Yedek klasörünü aç")) {
                    try? FileManager.default.createDirectory(atPath: DataBackup.folder(), withIntermediateDirectories: true)
                    NSWorkspace.shared.open(URL(fileURLWithPath: DataBackup.folder()))
                }.buttonStyle(FButtonStyle())
                if DataBackup.restorePending() { Button(tr("Geri yüklemeyi iptal et")) { DataBackup.cancelRestore(); model.maintenanceRevision += 1 }.buttonStyle(FButtonStyle()) }
            }
            if let note { Text(note).font(.system(size: 12.5)).foregroundStyle(theme.muted) }
        }
        .task(id: model.maintenanceRevision) { await reload() }
        .alert("Faemyr", isPresented: $confirmRestore) {
            Button(tr("Geri yükle ve yeniden başlat"), role: .destructive) { if let b = backups.first(where: { $0.path == selected }) { model.restoreBackup(b) } }
            Button(tr("Vazgeç"), role: .cancel) {}
        } message: {
            Text(restoreMessage)
        }
    }

    var restoreMessage: String {
        guard let b = backups.first(where: { $0.path == selected }) else { return "" }
        return Self.restoreMessage(for: b)
    }
    static func restoreMessage(for b: BackupInfo) -> String {
        var text = trn("{0} tarihli yedek geri yüklensin mi? Çalma durdurulur ve Faemyr yeniden başlar. Şu anki durum önce ayrıca yedeklenir; bu yedekte olmayan dosyalar olduğu gibi kalır.", maintenanceDateText(b.created))
        if b.fromWindows {
            text += "\n\n" + tr("Bu yedek Windows'ta alınmış. Yalnızca dosya yolu içermeyen ayarlar, ekolayzır, “şu an dinleniyor” tercihi ve dinleme günlüğü geri yüklenir. Windows'taki ListenBrainz ve Last.fm bağlantıları ile gönderilmeyi bekleyen dinlemeler taşınmaz; bu Mac'teki hesap bağlantısı olduğu gibi kalır. Arşiv veritabanı (puanlar, çalma sayıları), çalma listeleri, favoriler, kuyruk, dinleme geçmişi ve etiket düzenlemeleri Windows yollarına bağlı olduğu için atlanır; bu Mac'teki halleri korunur.")
        }
        return text
    }

    func reasonLabel(_ r: String) -> String {
        switch r {
        case "daily": return tr("günlük")
        case "manual": return tr("elle")
        case "before-restore": return tr("geri yükleme öncesi")
        default: return r
        }
    }

    func reload() async {
        let list = await Task.detached { DataBackup.list() }.value
        backups = list
        if let s = selected, !list.contains(where: { $0.path == s }) { selected = nil }
    }
}

struct DiagnosticsControl: View {
    @Environment(AppModel.self) var model
    @Environment(\.theme) var theme
    @Local private var note: String?
    @Local private var busy = false
    var body: some View {
        VStack(alignment: .trailing, spacing: 6) {
            HStack(spacing: 8) {
                Button(tr("Tanılama paketini kaydet") + "…") { busy = true; Task { @MainActor in if let n = await model.saveDiagnostics() { note = n }; busy = false } }.buttonStyle(FButtonStyle()).disabled(busy)
                Button(tr("Günlük klasörünü aç")) {
                    try? FileManager.default.createDirectory(atPath: ErrorLog.folder, withIntermediateDirectories: true)
                    NSWorkspace.shared.open(URL(fileURLWithPath: ErrorLog.folder))
                }.buttonStyle(FButtonStyle())
            }
            if let note { Text(note).font(.system(size: 12)).foregroundStyle(theme.muted) }
        }
    }
}

struct LicenceControl: View {
    var body: some View {
        HStack(spacing: 8) {
            Button(tr("Faemyr lisansı")) { LicenceText.show(tr("Faemyr lisansı"), LicenceText.licence) }.buttonStyle(FButtonStyle())
            Button(tr("Üçüncü taraf bildirimleri")) { LicenceText.show(tr("Üçüncü taraf bildirimleri"), LicenceText.notices) }.buttonStyle(FButtonStyle())
            if let folder = LicenceText.licenceFolder { Button(tr("Lisans klasörünü aç")) { NSWorkspace.shared.activateFileViewerSelecting([folder.appendingPathComponent("LICENSE.txt")]) }.buttonStyle(FButtonStyle()) }
        }
    }
}
