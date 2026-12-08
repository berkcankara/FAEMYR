import SwiftUI
import AppKit
import FaemyrCore

// Port of TagEditorView.cs (v0.10.55): the tag editor, the edit history and the actions behind them.

extension AppModel {
    var tagPrefs: TagEditingPreferences { TagEditingPreferences.load() }

    /// The library rows for a selection (queue rows may be stale copies).
    func libraryTracks(_ selection: [Track]) -> [Track] {
        var byPath: [String: Track] = [:]; for t in library where byPath[t.path.lowercased()] == nil { byPath[t.path.lowercased()] = t }
        var seen = Set<String>(); var out: [Track] = []
        for t in selection { let k = t.path.lowercased(); if let row = byPath[k], seen.insert(k).inserted { out.append(row) } }
        return out
    }
    static func common(_ values: [String]) -> String? {
        guard let first = values.first else { return "" }
        return values.allSatisfy { $0 == first } ? first : nil
    }
    func tagSummary(_ tracks: [Track], _ change: TagValues) -> String {
        let who: String
        if tracks.count == 1 { who = tracks[0].title }
        else if let album = Self.common(tracks.map(\.album)), !album.isEmpty { who = trn("{0} · {1} parça", album, tracks.count) }
        else { who = trn("{0} parça", tracks.count) }
        return who + " · " + change.names.map(TagValues.label).joined(separator: ", ")
    }
    var playerHoldsFile: Bool { isPlaying || isPaused }

    func editTags(_ selection: [Track]) {
        let tracks = libraryTracks(selection)
        guard !tracks.isEmpty else { return }
        if tagWorkBusy { status = tr("Önceki etiket işlemi sürüyor."); return }
        TagEditorWindow.open(self, tracks)
    }

    /// App-only edit: values go to data/tag-overrides.json; files are untouched.
    func saveAppTags(_ tracks: [Track], _ change: TagValues) -> (String, Bool) {
        do {
            var change = change
            if let image = change.cover { change.cover = try tagOverrides.importCover(image) }
            var next: [String: TagValues?] = [:]
            for t in tracks { next[t.path] = (tagOverrides.get(t.path) ?? TagValues()).merged(change) }
            let entry = TagHistoryEntry(files: false, summary: tagSummary(tracks, change), items: tracks.map { TagHistoryItem(path: $0.path, before: tagOverrides.get($0.path)) })
            try tagHistory.add(entry)
            do { try tagOverrides.set(next) } catch { tagHistory.discard(entry); throw error }
            applyTagOverridesInPlace(tracks)
            return (tracks.count == 1 ? tr("Etiketler yalnızca Faemyr'de değiştirildi; müzik dosyası aynı kaldı.")
                    : trn("{0} parçanın etiketleri yalnızca Faemyr'de değiştirildi; müzik dosyaları aynı kaldı.", tracks.count), true)
        } catch { return (tr("Etiketler kaydedilemedi: ") + error.localizedDescription, false) }
    }

    /// Adds app-only values to the loaded tracks without reading the files again.
    func applyTagOverridesInPlace(_ edited: [Track]) {
        let paths = Set(edited.map { $0.path.lowercased() })
        var targets: [Track] = []
        for t in library + queue + (now.map { [$0] } ?? []) where paths.contains(t.path.lowercased()) && !targets.contains(where: { $0 === t }) { targets.append(t) }
        var oldKeys: [String: String] = [:]; var affected = Set<String>()
        for t in targets {
            if oldKeys[t.path.lowercased()] == nil { oldKeys[t.path.lowercased()] = t.albumKey }
            affected.insert(t.albumArtist + "\u{1f}" + t.album); tagOverrides.apply(t); affected.insert(t.albumArtist + "\u{1f}" + t.album)
        }
        let inLibrary = library.filter { paths.contains($0.path.lowercased()) }
        let regrouped = AlbumGrouping.apply(library.filter { affected.contains($0.albumArtist + "\u{1f}" + $0.album) })
        var save = inLibrary; for t in regrouped where !save.contains(where: { $0 === t }) { save.append(t) }
        store?.saveMany(save)
        syncStaleCopies(paths)
        finishTagChange(oldKeys)
    }

    /// Queue and now-playing rows that are separate objects take the library row's tags.
    func syncStaleCopies(_ paths: Set<String>) {
        var byPath: [String: Track] = [:]; for t in library { byPath[t.path.lowercased()] = t }
        for t in queue + (now.map { [$0] } ?? []) where paths.contains(t.path.lowercased()) {
            guard let row = byPath[t.path.lowercased()], row !== t else { continue }
            t.title = row.title; t.artist = row.artist; t.albumArtist = row.albumArtist; t.album = row.album; t.number = row.number; t.disc = row.disc
            t.cover = row.cover; t.fields = row.fields; t.albumEditionKey = row.albumEditionKey; t.editionLabel = row.editionLabel
            t.modified = row.modified; t.sourceModified = row.sourceModified; t.fileSize = row.fileSize; t.fileSignature = row.fileSignature
        }
    }

    func finishTagChange(_ oldKeys: [String: String]) {
        // Album favorites and the open album follow a renamed album.
        var byPath: [String: Track] = [:]; for t in library { byPath[t.path.lowercased()] = t }
        var moves: [String: [String: Int]] = [:]
        for (path, old) in oldKeys { if let new = byPath[path]?.albumKey, new != old { moves[old, default: [:]][new, default: 0] += 1 } }
        for (old, targets) in moves {
            guard let target = targets.max(by: { $0.value < $1.value })?.key else { continue }
            let left = library.contains { $0.albumKey == old }
            if favorites.isAlbumFavorite(old) { try? favorites.setAlbumFavorite(target, true); if !left { try? favorites.setAlbumFavorite(old, false) } }
            if view == "album" && albumKey == old && !left { albumKey = target }
        }
        revision += 1
        refresh()
        if let i = inspected, oldKeys[i.path.lowercased()] != nil { showDetails(byPath[i.path.lowercased()] ?? i) }
        updateNextTrack()
        updateNowPlayingInfo()
    }

    /// Reads tracks from their files again (after a file write, undo or reset).
    func reloadTracks(_ paths: [String]) async {
        let set = Set(paths.map { $0.lowercased() })
        let known = library.filter { set.contains($0.path.lowercased()) || set.contains($0.audioPath.lowercased()) }
        var oldKeys: [String: String] = [:]; for t in known where oldKeys[t.path.lowercased()] == nil { oldKeys[t.path.lowercased()] = t.albumKey }
        var inputs: [String] = []
        for p in known.map({ $0.isCue ? $0.cueSheetPath : $0.path }) + paths.filter({ p in !known.contains { $0.path.lowercased() == p.lowercased() } })
            where !inputs.contains(where: { $0.lowercased() == p.lowercased() }) { inputs.append(p) }
        let covers = Paths.file("covers")
        var touched = Set<String>()
        for input in inputs where input.fileExists {
            do {
                let read = try await Task.detached { try await MetadataReader.readLibraryFile(input, covers: covers) }.value
                applyImported(input, read)
                for t in read { touched.insert(t.path.lowercased()) }
            } catch { status = tr("Dosya yeniden okunamadı: ") + error.localizedDescription }
        }
        syncStaleCopies(touched)
        finishTagChange(oldKeys)
    }

    func resetAppTags(_ selection: [String]) async -> (String, Bool) {
        var paths: [String] = []
        for p in selection where tagOverrides.has(p) && !paths.contains(where: { $0.lowercased() == p.lowercased() }) { paths.append(p) }
        if paths.isEmpty { return (tr("Bu parçalarda Faemyr'e özel etiket değişikliği yok."), true) }
        do {
            let entry = TagHistoryEntry(files: false, summary: trn("Faemyr değişiklikleri sıfırlandı · {0} parça", paths.count), items: paths.map { TagHistoryItem(path: $0, before: tagOverrides.get($0)) })
            try tagHistory.add(entry)
            var clear: [String: TagValues?] = [:]; for p in paths { clear[p] = .some(nil) }
            do { try tagOverrides.set(clear) } catch { tagHistory.discard(entry); throw error }
        } catch { return (tr("Sıfırlanamadı: ") + error.localizedDescription, false) }
        await reloadTracks(paths)
        return (trn("{0} parçanın Faemyr'e özel etiketleri kaldırıldı; değerler dosyadan yeniden okundu.", paths.count), true)
    }

    /// Per-field revert: drops one app-only field so the value comes from the file again. One undoable entry.
    func revertTagField(_ tracks: [Track], _ field: String) async -> (String, Bool) {
        let affected = tracks.filter { tagOverrides.get($0.path)?.names.contains(field) == true }
        if affected.isEmpty { return (tr("Bu alanda Faemyr'e özel bir değer yok."), true) }
        do {
            let entry = TagHistoryEntry(files: false, summary: (affected.count == 1 ? affected[0].title : trn("{0} parça", affected.count)) + " · " + trn("{0} dosyadaki değere döndü", TagValues.label(field)),
                                        items: affected.map { TagHistoryItem(path: $0.path, before: tagOverrides.get($0.path)) })
            try tagHistory.add(entry)
            var next: [String: TagValues?] = [:]; for t in affected { next[t.path] = tagOverrides.get(t.path)?.without(field: field) }
            do { try tagOverrides.set(next) } catch { tagHistory.discard(entry); throw error }
        } catch { return (tr("Geri alınamadı: ") + error.localizedDescription, false) }
        await reloadTracks(affected.map(\.path))
        return (trn("{0}: dosyadaki değer yeniden kullanılıyor.", TagValues.label(field)), true)
    }

    func undoTagEntry(_ entry: TagHistoryEntry) async -> (String, Bool) {
        if let reason = tagHistory.undoBlocker(entry) { return (reason, false) }
        var restored: [TagHistoryItem] = []; var failed: [String] = []
        if entry.files {
            let folder = tagHistory.backupFolder(entry)
            for item in entry.items {
                if playerHoldsFile, let now, now.audioPath.caseInsensitiveCompare(item.path) == .orderedSame {
                    failed.append((item.path as NSString).lastPathComponent + ": " + tr("Çalan parça atlandı; durdurup yeniden dene.")); continue
                }
                let error = await Task.detached { TagFileWriter.restore(item, backupFolder: folder) }.value
                if let error { failed.append((item.path as NSString).lastPathComponent + ": " + error) } else { restored.append(item) }
            }
        } else { restored = entry.items }
        do {
            if !restored.isEmpty { var next: [String: TagValues?] = [:]; for i in restored { next[i.path] = i.before }; try tagOverrides.set(next) }
            entry.items.removeAll { restored.contains($0) }
            if entry.items.isEmpty { entry.undone = true; entry.items = restored; tagHistory.removeBackup(entry); entry.backupRemoved = false }
            try tagHistory.save()
        } catch { failed.append(error.localizedDescription) }
        if !restored.isEmpty { await reloadTracks(restored.map(\.path)) }
        var message = restored.isEmpty ? tr("Hiçbir şey geri alınmadı.") : trn("{0} parçadaki değişiklik geri alındı.", restored.count)
        if !failed.isEmpty { message += "\n" + failed.prefix(6).joined(separator: "\n") }
        return (message, failed.isEmpty)
    }

    func writeTagsToFiles(_ tracks: [Track], _ change: TagValues, progress: @escaping (String) -> Void) async -> (String, Bool) {
        if tagPrefs.appOnly { return (tr("Ayarlarda “Etiketleri yalnızca Faemyr'de değiştir” açık; dosyalara yazılmadı."), false) }
        var notes: [String] = []
        var writable = tracks.filter(TagFileWriter.supports)
        if writable.count < tracks.count { notes.append(trn("{0} parça dosyaya yazılamadığı için atlandı (CUE parçası ya da macOS'ta henüz yazılamayan biçim).", tracks.count - writable.count)) }
        if playerHoldsFile, let now {
            let before = writable.count; writable.removeAll { $0.path.caseInsensitiveCompare(now.audioPath) == .orderedSame }
            if writable.count < before { notes.append(tr("Çalan parça atlandı; durdurup yeniden dene.")) }
        }
        if writable.isEmpty { return (notes.isEmpty ? tr("Dosyaya yazılabilecek parça yok.") : notes.joined(separator: " "), false) }
        let entry = TagHistoryEntry(files: true, summary: tagSummary(writable, change))
        let folder = tagHistory.backupFolder(entry)
        var written: [TagHistoryItem] = []; var failed: [String] = []
        for (i, t) in writable.enumerated() {
            let path = t.path
            progress(trn("Yazılıyor {0}/{1}: {2}", i + 1, writable.count, (path as NSString).lastPathComponent))
            let outcome = await Task.detached { TagFileWriter.write(path, change, backupFolder: folder, index: i) }.value
            if outcome.written, let item = outcome.item { item.before = tagOverrides.get(path); written.append(item) }
            else { failed.append((path as NSString).lastPathComponent + ": " + outcome.message) }
        }
        if written.isEmpty { try? FileManager.default.removeItem(atPath: folder) }
        else {
            entry.items = written
            do {
                try tagHistory.add(entry)
                // A value now in the file must not stay hidden behind an older app-only value.
                var cleared: [String: TagValues?] = [:]; for item in written { if let b = item.before { cleared[item.path] = b.without(change) } }
                if !cleared.isEmpty { try tagOverrides.set(cleared) }
            } catch { notes.append(tr("Etiket geçmişi kaydedilemedi: ") + error.localizedDescription) }
            await reloadTracks(written.map(\.path))
        }
        var message = written.isEmpty ? tr("Hiçbir dosyaya yazılmadı.") : trn("{0} dosyaya yazıldı. Ses verisi değişmedi; özgün etiketler yedeklendi.", written.count)
        if !failed.isEmpty { message += "\n" + trn("{0} dosyaya yazılamadı:", failed.count) + "\n" + failed.prefix(6).joined(separator: "\n") + (failed.count > 6 ? "\n…" : "") }
        if !notes.isEmpty { message += "\n" + notes.joined(separator: "\n") }
        return (message, failed.isEmpty && !written.isEmpty)
    }

    /// Files that moved inside the library keep their app-only tags.
    func relocateTagOverrides(_ mapping: [String: String]) {
        guard !mapping.isEmpty, mapping.keys.contains(where: tagOverrides.has) else { return }
        do { try tagOverrides.relocate(mapping) } catch { status = tr("Etiketler taşınamadı: ") + error.localizedDescription; return }
        let moved = Set(mapping.values.map { $0.lowercased() })
        let rows = library.filter { moved.contains($0.path.lowercased()) }
        applyTagOverridesInPlace(rows)
    }
}

// MARK: - Editor window

@MainActor enum TagEditorWindow {
    static var windows: [NSWindow] = []
    static func open(_ model: AppModel, _ tracks: [Track]) {
        let w = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 640, height: 820), styleMask: [.titled, .closable, .resizable, .fullSizeContentView], backing: .buffered, defer: false)
        w.titlebarAppearsTransparent = true; w.isReleasedWhenClosed = false; w.title = tr("Etiketleri düzenle")
        w.minSize = NSSize(width: 520, height: 560)
        w.contentView = NSHostingView(rootView: TagEditorView(tracks: tracks) { [weak w] in
            w?.close(); windows.removeAll { $0 === w }
        }.environment(model).environment(\.theme, model.theme))
        w.center(); windows.append(w); w.makeKeyAndOrderFront(nil)
    }
}

struct TagFieldInput: Identifiable {
    var id: String { name }
    let name: String
    let initial: String?          // nil: the selected tracks differ
    var text: String
    var typed = false
    var edited: Bool { initial == nil ? typed : text.trimmingCharacters(in: .whitespacesAndNewlines) != initial }
}

struct TagEditorView: View {
    @Environment(AppModel.self) var model
    @Environment(\.theme) var theme
    let tracks: [Track]
    let close: () -> Void
    @Local private var inputs: [TagFieldInput] = []
    @Local private var writeFiles = false
    @Local private var chosenCover: String?
    @Local private var message = ""
    @Local private var messageIsError = false
    @Local private var busy = false
    @Local private var overridden: [String: Bool] = [:]

    var single: Bool { tracks.count == 1 }
    var writable: Int { tracks.filter(TagFileWriter.supports).count }
    var appOnly: Bool { model.tagPrefs.appOnly }
    var existingCover: String? { tracks.lazy.map(\.cover).first { $0.fileExists } }

    var subtitle: String {
        if single { return tracks[0].artist + " — " + tracks[0].title }
        let albums = Set(tracks.map(\.albumKey)).count
        return albums == 1 ? trn("{0} parça · {1}", tracks.count, tracks[0].album) : trn("{0} parça · {1} albüm", tracks.count, albums)
    }
    var note: String {
        if appOnly { return tr("Ayarlarda “Etiketleri yalnızca Faemyr'de değiştir” açık. Dosyalara yazmak için Ayarlar → Müzik arşivi bölümünden kapatabilirsin.") }
        if writable == 0 { return tr("Bu parçalar dosyaya yazılamaz: macOS sürümü şimdilik yalnızca FLAC dosyalarına güvenle yazabiliyor (CUE parçaları hariç). Değişiklikler yalnızca Faemyr'de tutulur.") }
        if writeFiles && writable < tracks.count { return trn("Seçimdeki {0} parça dosyaya yazılamaz (CUE parçası ya da macOS'ta henüz yazılamayan biçim); bu parçalar atlanır.", tracks.count - writable) }
        return ""
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            Text(tr("Etiketleri düzenle")).font(.system(size: 25, weight: .bold))
            Text(subtitle).font(.system(size: 13)).foregroundStyle(theme.muted).padding(.top, 6).padding(.bottom, 16).lineLimit(2)
            modeCard.padding(.bottom, 18)
            ScrollView {
                VStack(alignment: .leading, spacing: 10) {
                    ForEach($inputs) { $input in fieldRow($input) }
                    coverRow
                }.padding(.trailing, 10)
            }
            if !message.isEmpty {
                Text(message).font(.system(size: 12.5)).foregroundStyle(messageIsError ? theme.accent : theme.muted).padding(.top, 12).fixedSize(horizontal: false, vertical: true)
            }
            HStack {
                if tracks.contains(where: { model.tagOverrides.has($0.path) }) {
                    Button(tr("Faemyr değişikliklerini sıfırla")) { reset() }.buttonStyle(FButtonStyle())
                        .help(tr("Bu parçalar için yalnızca Faemyr'de yapılan etiket değişikliklerini kaldırır; değerler yeniden dosyadan okunur."))
                }
                Spacer()
                Button(tr("Vazgeç"), action: close).buttonStyle(FButtonStyle()).keyboardShortcut(.cancelAction)
                Button(writeFiles ? tr("Dosyalara yaz") : tr("Faemyr'de kaydet")) { save() }
                    .buttonStyle(FButtonStyle(background: theme.accent, foreground: theme.onAccent)).keyboardShortcut(.defaultAction)
            }.padding(.top, 16).disabled(busy)
        }
        .padding(EdgeInsets(top: 30, leading: 28, bottom: 22, trailing: 28))
        .background(theme.canvas).foregroundStyle(theme.ink)
        .onAppear(perform: load)
    }

    var modeCard: some View {
        VStack(alignment: .leading, spacing: 8) {
            Text(writeFiles ? tr("DOSYALARA YAZILACAK") : tr("YALNIZCA FAEMYR'DE")).font(.system(size: 11, weight: .bold)).foregroundStyle(theme.accent)
            Toggle(isOn: $writeFiles) { Text(tr("Müzik dosyalarına yaz")).font(.system(size: 15, weight: .semibold)) }
                .toggleStyle(FCheckboxStyle()).disabled(appOnly || writable == 0 || busy)
            Text(writeFiles ? tr("Değişiklikler müzik dosyalarının içine yazılır ve başka uygulamalarda da görünür. Yazmadan önce her dosyanın özgün etiketleri yedeklenir ve ses verisinin değişmediği denetlenir; Ayarlar → Müzik arşivi → Etiket geçmişi'nden geri alabilirsin.")
                 : tr("Değişiklikler yalnızca Faemyr'in arşivinde tutulur. Müzik dosyalarına dokunulmaz; bu değişiklikler başka uygulamalarda görünmez ve istediğin zaman sıfırlanabilir."))
                .font(.system(size: 12.5)).foregroundStyle(theme.muted).fixedSize(horizontal: false, vertical: true)
            if !note.isEmpty { Text(note).font(.system(size: 12)).foregroundStyle(theme.muted).fixedSize(horizontal: false, vertical: true) }
        }
        .padding(EdgeInsets(top: 14, leading: 16, bottom: 14, trailing: 16))
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(RoundedRectangle(cornerRadius: 14).fill(theme.control))
        .overlay(RoundedRectangle(cornerRadius: 14).strokeBorder(writeFiles ? theme.accent : theme.muted.opacity(0.6), lineWidth: 1.5))
    }

    func fieldRow(_ input: Binding<TagFieldInput>) -> some View {
        let name = input.wrappedValue.name
        return HStack(alignment: .top, spacing: 12) {
            Text(TagValues.label(name)).frame(width: 138, alignment: .leading).padding(.top, 10)
            VStack(alignment: .leading, spacing: 4) {
                FTextField(placeholder: input.wrappedValue.initial == nil ? tr("Farklı değerler") : "", text: Binding(get: { input.wrappedValue.text }, set: { input.wrappedValue.text = $0; input.wrappedValue.typed = true }))
                    .disabled(busy)
                if input.wrappedValue.initial == nil {
                    Text(tr("Seçili parçalarda farklı değerler var; yazarsan hepsi değişir, boş bırakırsan dokunulmaz.")).font(.system(size: 11.5)).foregroundStyle(theme.muted).fixedSize(horizontal: false, vertical: true)
                }
                if overridden[name] == true {
                    HStack(spacing: 6) {
                        Text(tr("Faemyr'de değiştirildi")).font(.system(size: 11.5)).foregroundStyle(theme.accent)
                        Button(tr("Dosyadaki değere dön")) { revert(name) }.buttonStyle(.plain).font(.system(size: 11.5, weight: .semibold)).foregroundStyle(theme.ink).underline().disabled(busy)
                    }
                }
            }
        }
    }

    var coverRow: some View {
        HStack(alignment: .top, spacing: 12) {
            Text(TagValues.label("COVER")).frame(width: 138, alignment: .leading).padding(.top, 10)
            HStack(spacing: 14) {
                ZStack {
                    RoundedRectangle(cornerRadius: 8).fill(theme.surface)
                    if (chosenCover ?? existingCover) == nil { Text("♫").font(.system(size: 34)).foregroundStyle(.gray) }
                    Thumb(path: chosenCover ?? existingCover, pixels: 240, radius: 8)
                }.frame(width: 92, height: 92).clipShape(RoundedRectangle(cornerRadius: 8))
                VStack(alignment: .leading, spacing: 8) {
                    Button(tr("Kapak seç…")) { pickCover() }.buttonStyle(FButtonStyle())
                    if chosenCover != nil { Button(tr("Kapağı değiştirme")) { chosenCover = nil }.buttonStyle(FButtonStyle(background: .clear)) }
                    if overridden["COVER"] == true {
                        Button(tr("Dosyadaki kapağa dön")) { revert("COVER") }.buttonStyle(.plain).font(.system(size: 11.5, weight: .semibold)).underline().disabled(busy)
                    }
                }
            }
        }
    }

    func load() {
        let current = tracks.map(TagFields.current)
        var rows: [TagFieldInput] = []
        func add(_ name: String, _ value: (TagValues) -> String) {
            let initial = AppModel.common(current.map(value))
            rows.append(TagFieldInput(name: name, initial: initial, text: initial ?? ""))
        }
        func number(_ n: UInt32?) -> String { (n ?? 0) > 0 ? String(n!) : "" }
        if single { add("TITLE") { $0.title ?? "" } }
        add("ARTIST") { $0.artist ?? "" }; add("ALBUMARTIST") { $0.albumArtist ?? "" }; add("ALBUM") { $0.album ?? "" }
        add("GENRE") { $0.genre ?? "" }; add("DATE") { $0.year ?? "" }; add("COMPOSER") { $0.composer ?? "" }
        if single { add("TRACKNUMBER") { number($0.number) } }
        add("DISCNUMBER") { number($0.disc) }
        inputs = rows
        var o: [String: Bool] = [:]
        for t in tracks { for n in model.tagOverrides.get(t.path)?.names ?? [] { o[n] = true } }
        overridden = o
    }

    func report(_ text: String, _ error: Bool) { message = text; messageIsError = error }

    func pickCover() {
        let p = NSOpenPanel(); p.allowedContentTypes = [.jpeg, .png]; p.title = tr("Kapak görseli seç")
        guard p.runModal() == .OK, let url = p.url else { return }
        chosenCover = url.path
    }

    func change() -> TagValues? {
        var c = TagValues()
        for input in inputs where input.edited {
            let text = input.text.trimmingCharacters(in: .whitespacesAndNewlines)
            if ["TITLE", "ARTIST", "ALBUMARTIST", "ALBUM"].contains(input.name) && text.isEmpty {
                report(tr("Başlık, sanatçı, albüm sanatçısı ve albüm boş bırakılamaz."), true); return nil
            }
            switch input.name {
            case "TITLE": c.title = text
            case "ARTIST": c.artist = text
            case "ALBUMARTIST": c.albumArtist = text
            case "ALBUM": c.album = text
            case "GENRE": c.genre = text
            case "COMPOSER": c.composer = text
            case "DATE":
                guard TagValues.validYear(text) else { report(tr("Yıl dört haneli olmalı (örneğin 1997) ya da boş bırakılmalı."), true); return nil }
                c.year = text
            case "TRACKNUMBER", "DISCNUMBER":
                var n: UInt32 = 0
                if !text.isEmpty { guard text.allSatisfy({ $0.isASCII && $0.isNumber }), let v = UInt32(text), v <= 9999 else { report(tr("Parça ve disk numarası 0–9999 arasında bir sayı olmalı."), true); return nil }; n = v }
                if input.name == "TRACKNUMBER" { c.number = n } else { c.disc = n }
            default: break
            }
        }
        if let chosenCover { c.cover = chosenCover }
        return c
    }

    func save() {
        guard !busy, !model.tagWorkBusy, let c = change() else { return }
        if c.isEmpty { report(tr("Değiştirilen bir alan yok."), false); return }
        busy = true; model.tagWorkBusy = true
        Task {
            let (text, ok) = writeFiles ? await model.writeTagsToFiles(tracks, c) { report($0, false) } : model.saveAppTags(tracks, c)
            busy = false; model.tagWorkBusy = false
            report(text, !ok); model.status = text
            if ok { close() }
        }
    }

    func reset() {
        guard !busy, !model.tagWorkBusy else { return }
        busy = true; model.tagWorkBusy = true
        Task {
            let (text, ok) = await model.resetAppTags(tracks.map(\.path))
            busy = false; model.tagWorkBusy = false; report(text, !ok); model.status = text
            if ok { close() }
        }
    }

    func revert(_ field: String) {
        guard !busy, !model.tagWorkBusy else { return }
        busy = true; model.tagWorkBusy = true
        Task {
            let (text, ok) = await model.revertTagField(model.libraryTracks(tracks), field)
            busy = false; model.tagWorkBusy = false; report(text, !ok); model.status = text
            if ok { load() }
        }
    }
}

// MARK: - History window

@MainActor enum TagHistoryWindow {
    static var window: NSWindow?
    static func open(_ model: AppModel) {
        if let window { window.makeKeyAndOrderFront(nil); return }
        let w = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 720, height: 620), styleMask: [.titled, .closable, .resizable, .fullSizeContentView], backing: .buffered, defer: false)
        w.titlebarAppearsTransparent = true; w.isReleasedWhenClosed = false; w.title = tr("Etiket geçmişi"); w.minSize = NSSize(width: 520, height: 420)
        w.contentView = NSHostingView(rootView: TagHistoryView { [weak w] in w?.close(); window = nil }.environment(model).environment(\.theme, model.theme))
        w.center(); window = w; w.makeKeyAndOrderFront(nil)
    }
}

struct TagHistoryView: View {
    @Environment(AppModel.self) var model
    @Environment(\.theme) var theme
    let close: () -> Void
    @Local private var selected: String?
    @Local private var message = ""
    @Local private var tick = 0
    @Local private var confirmReset = false

    static let timeFormat: DateFormatter = { let f = DateFormatter(); f.dateStyle = .short; f.timeStyle = .short; return f }()

    var body: some View {
        let _ = tick
        let entries = Array(model.tagHistory.entries.reversed())
        VStack(alignment: .leading, spacing: 0) {
            Text(tr("Etiket geçmişi")).font(.system(size: 24, weight: .bold))
            Text(tr("Son etiket değişiklikleri. Yalnızca Faemyr'de yapılanlar her zaman, dosyalara yazılanlar yedekleri durdukça geri alınabilir. Bir parçada daha yeni bir değişiklik varsa önce o geri alınır."))
                .font(.system(size: 12.5)).foregroundStyle(theme.muted).padding(.top, 6).padding(.bottom, 14).fixedSize(horizontal: false, vertical: true)
            ScrollView {
                LazyVStack(alignment: .leading, spacing: 2) {
                    ForEach(entries) { e in
                        let state = e.undone ? tr("Geri alındı") : e.files && e.backupRemoved ? tr("Yedek silindi · geri alınamaz") : tr("Geri alınabilir")
                        VStack(alignment: .leading, spacing: 3) {
                            Text(e.summary).font(.system(size: 13, weight: .semibold)).fixedSize(horizontal: false, vertical: true)
                            Text(Self.timeFormat.string(from: e.time) + " · " + (e.files ? tr("Dosyalara yazıldı") : tr("Yalnızca Faemyr'de")) + " · " + state)
                                .font(.system(size: 12)).foregroundStyle(theme.muted)
                        }
                        .padding(EdgeInsets(top: 8, leading: 10, bottom: 8, trailing: 10)).frame(maxWidth: .infinity, alignment: .leading)
                        .background(RoundedRectangle(cornerRadius: 8).fill(selected == e.id ? theme.selected : Color.clear))
                        .contentShape(Rectangle()).onTapGesture { selected = e.id }
                    }
                }
            }
            .background(RoundedRectangle(cornerRadius: 10).fill(theme.surface))
            Text(entries.isEmpty ? tr("Henüz etiket değişikliği yok.") : message).font(.system(size: 12.5)).foregroundStyle(theme.muted).padding(.top, 12).fixedSize(horizontal: false, vertical: true)
            HStack {
                Button(tr("Tüm Faemyr değişikliklerini sıfırla…")) { confirmReset = true }.buttonStyle(FButtonStyle())
                    .disabled(model.tagOverrides.count == 0 || model.tagWorkBusy).help(trn("{0} parçada Faemyr'e özel etiket var.", model.tagOverrides.count))
                Spacer()
                Button(tr("Kapat"), action: close).buttonStyle(FButtonStyle()).keyboardShortcut(.cancelAction)
                Button(tr("Seçileni geri al")) { undo() }.buttonStyle(FButtonStyle(background: theme.accent, foreground: theme.onAccent)).disabled(model.tagWorkBusy)
            }.padding(.top, 14)
        }
        .padding(EdgeInsets(top: 30, leading: 26, bottom: 20, trailing: 26))
        .background(theme.canvas).foregroundStyle(theme.ink)
        .alert(tr("Faemyr değişikliklerini sıfırla"), isPresented: $confirmReset) {
            Button(tr("Sıfırla"), role: .destructive) { resetAll() }
            Button(tr("Vazgeç"), role: .cancel) {}
        } message: {
            Text(trn("{0} parçadaki Faemyr'e özel etiket değişiklikleri kaldırılsın mı? Değerler yeniden müzik dosyalarından okunur. Bu işlem Etiket geçmişi'nden geri alınabilir.", model.tagOverrides.count))
        }
    }

    func undo() {
        guard !model.tagWorkBusy else { return }
        guard let id = selected, let entry = model.tagHistory.entries.first(where: { $0.id == id }) else { message = tr("Önce listeden bir değişiklik seç."); return }
        model.tagWorkBusy = true; message = tr("Geri alınıyor…")
        Task { let (text, _) = await model.undoTagEntry(entry); model.tagWorkBusy = false; message = text; model.status = text; tick += 1 }
    }
    func resetAll() {
        guard !model.tagWorkBusy, model.tagOverrides.count > 0 else { return }
        model.tagWorkBusy = true; message = tr("Sıfırlanıyor…")
        Task { let (text, _) = await model.resetAppTags(model.tagOverrides.paths); model.tagWorkBusy = false; message = text; model.status = text; tick += 1 }
    }
}

// MARK: - Album cover search (CoverSearch.cs)

extension AppModel {
    /// Uses downloaded image bytes as the album's cover inside Faemyr only.
    func applyAlbumCover(_ key: String, _ image: Data) -> (String, Bool) {
        let tracks = library.filter { $0.albumKey == key }
        guard !tracks.isEmpty else { return (tr("Albüm arşivde bulunamadı."), false) }
        let temp = (NSTemporaryDirectory() as NSString).appendingPathComponent("faemyr-cover-" + UUID().uuidString + ".img")
        defer { try? FileManager.default.removeItem(atPath: temp) }
        do {
            try image.write(to: URL(fileURLWithPath: temp))
            var change = TagValues(); change.cover = temp
            let (message, ok) = saveAppTags(tracks, change)
            return ok ? (tr("Kapak bu albüm için Faemyr'de kullanılıyor; müzik dosyaları değişmedi."), true) : (message, false)
        } catch { return (tr("Kapak kaydedilemedi: ") + error.localizedDescription, false) }
    }
    func editAlbumTags(_ key: String) { editTags(AlbumDiscs.order(library.filter { $0.albumKey == key })) }
    func albumHasCover(_ key: String) -> Bool { library.contains { $0.albumKey == key && $0.cover.fileExists } }
}

@MainActor enum CoverSearchWindow {
    static var windows: [NSWindow] = []
    static func open(_ model: AppModel, albumKey: String) {
        guard let first = model.library.first(where: { $0.albumKey == albumKey }) else { return }
        let w = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 760, height: 720), styleMask: [.titled, .closable, .resizable, .fullSizeContentView], backing: .buffered, defer: false)
        w.titlebarAppearsTransparent = true; w.isReleasedWhenClosed = false; w.title = tr("Albüm kapağı ara"); w.minSize = NSSize(width: 560, height: 520)
        w.contentView = NSHostingView(rootView: CoverSearchView(albumKey: albumKey, album: first.album, artist: first.albumArtist) { [weak w] in
            w?.close(); windows.removeAll { $0 === w }
        }.environment(model).environment(\.theme, model.theme))
        w.center(); windows.append(w); w.makeKeyAndOrderFront(nil)
    }
}

struct CoverResult: Identifiable { let candidate: CoverCandidate; let image: NSImage; var id: String { candidate.id } }

struct CoverSearchView: View {
    @Environment(AppModel.self) var model
    @Environment(\.theme) var theme
    let albumKey: String
    @Local var album: String
    @Local var artist: String
    let close: () -> Void
    @Local private var results: [CoverResult] = []
    @Local private var selected: String?
    @Local private var status = ""
    @Local private var searching = false
    @Local private var task: Task<Void, Never>?

    init(albumKey: String, album: String, artist: String, close: @escaping () -> Void) {
        self.albumKey = albumKey; self._album = Local(initialValue: album); self._artist = Local(initialValue: artist); self.close = close
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            Text(tr("Albüm kapağı ara")).font(.system(size: 24, weight: .bold))
            Text(tr("Ara'ya bastığında yalnızca aşağıdaki albüm adı ve sanatçı adı MusicBrainz'e gönderilir; bulunan kapaklar Cover Art Archive'dan indirilir. Dosya adları, klasörler veya arşivinle ilgili başka bir bilgi gönderilmez. Seçtiğin kapak yalnızca Faemyr'de kullanılır; müzik dosyalarına yazılmaz ve Etiket geçmişi'nden geri alınabilir."))
                .font(.system(size: 12.5)).foregroundStyle(theme.muted).fixedSize(horizontal: false, vertical: true)
                .padding(EdgeInsets(top: 12, leading: 14, bottom: 12, trailing: 14)).frame(maxWidth: .infinity, alignment: .leading)
                .background(RoundedRectangle(cornerRadius: 12).fill(theme.control)).padding(.top, 10).padding(.bottom, 14)
            HStack(spacing: 12) {
                FTextField(placeholder: tr("Albüm"), text: $album)
                FTextField(placeholder: tr("Sanatçı"), text: $artist)
                Button(tr("Ara")) { search() }.buttonStyle(FButtonStyle(background: theme.accent, foreground: theme.onAccent)).keyboardShortcut(.defaultAction).disabled(searching)
            }.padding(.bottom, 12)
            ScrollView {
                LazyVGrid(columns: [GridItem(.adaptive(minimum: 168, maximum: 190), spacing: 10)], alignment: .leading, spacing: 10) {
                    ForEach(results) { r in
                        Button { selected = r.id } label: {
                            VStack(alignment: .leading, spacing: 2) {
                                Image(nsImage: r.image).resizable().aspectRatio(contentMode: .fill).frame(width: 168, height: 168).clipShape(RoundedRectangle(cornerRadius: 8))
                                Text(r.candidate.title).font(.system(size: 13, weight: .semibold)).lineLimit(1).padding(.top, 6)
                                Text(r.candidate.detail).font(.system(size: 11.5)).foregroundStyle(theme.muted).lineLimit(2)
                            }
                            .padding(8).frame(width: 184, alignment: .leading)
                            .overlay(RoundedRectangle(cornerRadius: 10).strokeBorder(selected == r.id ? theme.accent : Color.clear, lineWidth: 2))
                            .contentShape(Rectangle())
                        }.buttonStyle(.plain).help(r.candidate.title)
                    }
                }
            }
            Text(status.isEmpty ? tr("Henüz arama yapılmadı.") : status).font(.system(size: 12.5)).foregroundStyle(theme.muted).padding(.top, 12).fixedSize(horizontal: false, vertical: true)
            HStack {
                Spacer()
                Button(tr("Kapat")) { task?.cancel(); close() }.buttonStyle(FButtonStyle()).keyboardShortcut(.cancelAction)
                Button(tr("Bu kapağı kullan")) { use() }.buttonStyle(FButtonStyle(background: theme.accent, foreground: theme.onAccent)).disabled(selected == nil || searching)
            }.padding(.top, 14)
        }
        .padding(EdgeInsets(top: 30, leading: 26, bottom: 20, trailing: 26))
        .background(theme.canvas).foregroundStyle(theme.ink)
        .onDisappear { task?.cancel() }
    }

    func search() {
        let a = album.trimmingCharacters(in: .whitespaces)
        guard !a.isEmpty else { status = tr("Albüm adı boş olamaz."); return }
        searching = true; selected = nil; results = []; status = tr("MusicBrainz'de aranıyor…")
        let who = artist
        task = Task {
            defer { searching = false }
            let client = CoverArtClient()
            do {
                let found = try await client.search(album: a, artist: who)
                if found.isEmpty { status = tr("Eşleşen albüm bulunamadı. Albüm veya sanatçı adını değiştirip yeniden deneyebilirsin."); return }
                status = trn("{0} sonuç bulundu; kapaklar yükleniyor…", found.count)
                for c in found {
                    if Task.isCancelled { return }
                    guard let data = try? await client.image(c.id, size: 250), let image = NSImage(data: data) else { continue }
                    results.append(CoverResult(candidate: c, image: image))
                }
                status = results.isEmpty ? tr("Bulunan albümlerin Cover Art Archive'da kapağı yok.") : trn("{0} kapak bulundu. Birini seçip “Bu kapağı kullan”a bas.", results.count)
            } catch { if !Task.isCancelled { status = error.localizedDescription } }
        }
    }

    func use() {
        guard let id = selected, !model.tagWorkBusy else { return }
        searching = true; status = tr("Kapak indiriliyor…")
        task = Task {
            defer { searching = false }
            let client = CoverArtClient()
            var image: Data?
            do { for size in [1200, 500, 0] { image = try await client.image(id, size: size); if image != nil { break } } }
            catch { status = error.localizedDescription; return }
            guard let image else { status = tr("Bu albümün büyük kapağı indirilemedi."); return }
            let (message, ok) = model.applyAlbumCover(albumKey, image)
            status = message; model.status = message
            if ok { close() }
        }
    }
}
