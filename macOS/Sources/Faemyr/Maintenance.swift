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
        guard let v = update?.version ?? updatePrefs.latest, v != updatePrefs.skipped,
              let a = UpdateChecker.parse(v), let b = UpdateChecker.parse(AppBrand.version), UpdateChecker.isNewer(a, than: b) else { return nil }
        return v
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

    /// Downloads to a private folder, checks the SHA-256 and only then lets the user choose where to keep it.
    /// The package is shown in Finder; nothing is opened or installed.
    func downloadUpdate() async -> String {
        if update == nil { _ = await checkForUpdates() }
        guard let u = update else { return tr("İndirilecek bir macOS güncellemesi yok.") }
        let temp = NSTemporaryDirectory() + "faemyr-update-" + UUID().uuidString
        defer { try? FileManager.default.removeItem(atPath: temp) }
        do {
            let file = try await UpdateChecker.download(u, to: temp)
            let panel = NSSavePanel()
            panel.nameFieldStringValue = (file as NSString).lastPathComponent
            panel.directoryURL = FileManager.default.urls(for: .downloadsDirectory, in: .userDomainMask).first
            panel.message = tr("Paket indirildi ve SHA-256 sağlama toplamı doğrulandı. Nereye kaydedilsin?")
            guard panel.runModal() == .OK, let target = panel.url else { return tr("İndirme kaydedilmedi.") }
            try? FileManager.default.removeItem(at: target)
            try FileManager.default.moveItem(at: URL(fileURLWithPath: file), to: target)
            NSWorkspace.shared.activateFileViewerSelecting([target])
            return trn("{0} doğrulandı ve kaydedildi. Faemyr'ı kapatıp yeni sürümü Uygulamalar klasörüne taşıyabilirsin.", target.lastPathComponent)
        } catch {
            ErrorLog.write("Update", error, context: u.assetName)
            return error.localizedDescription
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

    func saveDiagnostics() async -> String? {
        let confirm = NSAlert()
        confirm.messageText = tr("Tanılama paketi")
        confirm.informativeText = tr("Pakete girecekler:") + "\n" + DiagnosticsPackage.contents.map { "• " + $0 }.joined(separator: "\n")
            + "\n\n" + tr("macOS ve ekran bilgisi, ses aygıtları ve sinyal yolu, arşivin yalnızca biçim sayıları, davranış ayarları ve hata günlükleri. Arşiv veritabanı, dosya ve parça adları, favoriler, çalma listeleri, dinleme geçmişi, hesaplar ve token'lar eklenmez; müzik klasörleri ve ev klasörü yer tutucuyla yazılır. Paket hiçbir yere gönderilmez.")
        confirm.addButton(withTitle: tr("Kaydet") + "…"); confirm.addButton(withTitle: tr("Vazgeç"))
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

    /// About panel credits: the preview note, then the licence and the third-party notices in full (scrollable).
    static func aboutCredits() -> NSAttributedString {
        let body: [NSAttributedString.Key: Any] = [.font: NSFont.systemFont(ofSize: 11), .foregroundColor: NSColor.secondaryLabelColor]
        let head: [NSAttributedString.Key: Any] = [.font: NSFont.boldSystemFont(ofSize: 11), .foregroundColor: NSColor.labelColor]
        let s = NSMutableAttributedString(string: tr("Faemyr'ın macOS sürümü hâlâ geliştirme aşamasında. Bazı özellikler eksik olabilir veya beklenmedik davranabilir.") + "\n\n", attributes: body)
        s.append(NSAttributedString(string: tr("Üçüncü taraf bildirimleri") + "\n", attributes: head))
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

// MARK: - Settings page

struct MaintenanceSettings: View {
    @Environment(AppModel.self) var model
    @Environment(\.theme) var theme
    @Local private var updateNote: String?
    @Local private var backupNote: String?
    @Local private var diagnosticsNote: String?
    @Local private var busy = false
    @Local private var backups: [BackupInfo] = []
    @Local private var selected: String?
    @Local private var confirmRestore = false

    static var date: DateFormatter { let f = DateFormatter(); f.locale = L.locale; f.dateStyle = .medium; f.timeStyle = .short; return f }

    var updateDescription: String {
        let _ = model.maintenanceRevision
        var lines = [trn("Bu sürüm: {0} (macOS önizleme)", AppBrand.version)]
        if let v = model.availableUpdate { lines.append(trn("Yeni sürüm: Faemyr {0}", v)) }
        else if model.updatePrefs.lastCheck != nil { lines.append(tr("Faemyr güncel.")) }
        if let last = model.updatePrefs.lastCheck { lines.append(trn("Son denetim: {0}", Self.date.string(from: last))) }
        if let s = model.updatePrefs.skipped { lines.append(trn("Atlanan sürüm: {0}", s)) }
        return lines.joined(separator: "\n")
    }

    func note(_ text: String) -> some View {
        Text(text).font(.system(size: 12.5)).foregroundStyle(theme.muted).fixedSize(horizontal: false, vertical: true)
    }

    var body: some View {
        @Bindable var model = model
        let _ = model.maintenanceRevision
        VStack(alignment: .leading, spacing: 12) {
            SettingsHeading(title: tr("Bakım"), subtitle: tr("Güncellemeler, yedekler, tanılama ve lisanslar"))

            SettingsGroup(title: tr("Güncellemeler")) {
                FSwitch(title: tr("Güncellemeleri günde bir kez denetle"), isOn: Binding(get: { model.updatePrefs.autoCheck }, set: { v in
                    model.updatePrefs.autoCheck = v; model.updatePrefs.save(); model.maintenanceRevision += 1
                }))
                note(tr("Yalnızca GitHub'daki Faemyr sürüm listesi okunur; senin, arşivinin ya da Mac'inin hiçbir bilgisi gönderilmez. Bir macOS paketi ve SHA256SUMS.txt içermeyen sürümler (ör. yalnızca Windows için olanlar) gösterilmez. İndirilen paket sağlama toplamıyla doğrulanır; Faemyr hiçbir şeyi kendiliğinden kurmaz."))
                note(updateDescription + (updateNote.map { "\n" + $0 } ?? ""))
                HStack(spacing: 8) {
                    Button(tr("Şimdi kontrol et")) { run { updateNote = await model.checkForUpdates() } }.buttonStyle(FButtonStyle()).disabled(busy)
                    if model.availableUpdate != nil {
                        Button(tr("İndir ve doğrula")) { run { updateNote = await model.downloadUpdate() } }
                            .buttonStyle(FButtonStyle(background: theme.accent, foreground: theme.onAccent)).disabled(busy)
                        Button(tr("Sürüm notları")) { if let u = URL(string: model.update?.pageURL ?? UpdateChecker.releasesPage) { NSWorkspace.shared.open(u) } }.buttonStyle(FButtonStyle())
                        Button(tr("Bu sürümü atla")) { model.skipUpdate() }.buttonStyle(FButtonStyle())
                    }
                }
            }

            SettingsGroup(title: tr("Yedekler")) {
                note(trn("Her gün ve her sürüm değişikliğinde arşiv veritabanı (puanlar, çalma sayıları), favoriler, çalma listeleri, dinleme geçmişi ve günlüğü, kuyruk, etiket düzenlemeleri, scrobble ayarları ve tüm ayarlar sıkıştırılarak yedeklenir. Son {0} yedek tutulur. Kapaklar, şarkı sözleri ve diğer önbellekler yedeklenmez; ListenBrainz token'ı Anahtar Zinciri'nde kalır ve yedeğe girmez.", DataBackup.keep))
                if DataBackup.restorePending() {
                    note(tr("Bir geri yükleme bekliyor; Faemyr yeniden açıldığında uygulanacak."))
                }
                VStack(spacing: 0) {
                    if backups.isEmpty { note(tr("Henüz yedek yok.")).padding(10).frame(maxWidth: .infinity, alignment: .leading) }
                    ForEach(backups) { b in
                        let active = selected == b.path
                        HStack {
                            Text(Self.date.string(from: b.created)).font(.system(size: 13, weight: active ? .semibold : .regular))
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
                    Button(tr("Şimdi yedekle")) { run { backupNote = await model.backupNow("manual"); await reload() } }.buttonStyle(FButtonStyle()).disabled(busy)
                    Button(tr("Seçili yedeği geri yükle") + "…") { confirmRestore = true }.buttonStyle(FButtonStyle()).disabled(busy || selected == nil)
                    Button(tr("Yedek klasörünü aç")) {
                        try? FileManager.default.createDirectory(atPath: DataBackup.folder(), withIntermediateDirectories: true)
                        NSWorkspace.shared.open(URL(fileURLWithPath: DataBackup.folder()))
                    }.buttonStyle(FButtonStyle())
                    if DataBackup.restorePending() { Button(tr("Geri yüklemeyi iptal et")) { DataBackup.cancelRestore(); model.maintenanceRevision += 1 }.buttonStyle(FButtonStyle()) }
                }
                if let backupNote { note(backupNote) }
            }

            SettingsGroup(title: tr("Tanılama")) {
                note(tr("Bir sorunu bildirirken eklemek için bir ZIP dosyası hazırlar: sürümler, ses aygıtları ve sinyal yolu, arşivin biçim istatistikleri, davranış ayarları (token'sız) ve hata günlüğü. Kaydetmeden önce içeriği gösterilir; hiçbir yere yüklenmez."))
                HStack(spacing: 8) {
                    Button(tr("Tanılama paketini kaydet") + "…") { run { if let n = await model.saveDiagnostics() { diagnosticsNote = n } } }.buttonStyle(FButtonStyle()).disabled(busy)
                    Button(tr("Günlük klasörünü aç")) {
                        try? FileManager.default.createDirectory(atPath: ErrorLog.folder, withIntermediateDirectories: true)
                        NSWorkspace.shared.open(URL(fileURLWithPath: ErrorLog.folder))
                    }.buttonStyle(FButtonStyle())
                }
                if let diagnosticsNote { note(diagnosticsNote) }
            }

            SettingsGroup(title: tr("Hakkında ve lisanslar")) {
                note(trn("Faemyr {0} · macOS önizleme. Faemyr'ın kendi kodu Faemyr lisansıyla dağıtılır; standart macOS paketi üçüncü taraf kod içermez. İsteğe bağlı FFmpeg yardımcılarıyla derlenen paketlerde LGPL lisans metni ve kaynak kodu teklifi de bulunur.", AppBrand.version))
                HStack(spacing: 8) {
                    Button(tr("Faemyr lisansı")) { LicenceText.show(tr("Faemyr lisansı"), LicenceText.licence) }.buttonStyle(FButtonStyle())
                    Button(tr("Üçüncü taraf bildirimleri")) { LicenceText.show(tr("Üçüncü taraf bildirimleri"), LicenceText.notices) }.buttonStyle(FButtonStyle())
                    if let folder = LicenceText.licenceFolder { Button(tr("Lisans klasörünü aç")) { NSWorkspace.shared.activateFileViewerSelecting([folder.appendingPathComponent("LICENSE.txt")]) }.buttonStyle(FButtonStyle()) }
                }
            }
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
        var text = trn("{0} tarihli yedek geri yüklensin mi? Çalma durdurulur ve Faemyr yeniden başlar. Şu anki durum önce ayrıca yedeklenir; bu yedekte olmayan dosyalar olduğu gibi kalır.", Self.date.string(from: b.created))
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

    func run(_ work: @escaping @MainActor () async -> Void) {
        busy = true
        Task { @MainActor in await work(); busy = false }
    }
}
