import Foundation
import CryptoKit

// Port of TagEditing.cs (v0.10.55): app-only tag values, the edit history and its files.
// The JSON files (tag-overrides.json, tag-history.json, tag-editing.json) keep the Windows shapes,
// so a data folder can move between the two apps.

/// A set of tag values. nil means "leave unchanged"; an empty string clears the value (genre, year and composer only).
public struct TagValues: Codable, Equatable, Sendable {
    public var title: String?, artist: String?, albumArtist: String?, album: String?
    public var genre: String?, year: String?, composer: String?
    public var number: UInt32?, disc: UInt32?
    /// App-only edits: a managed image in data/tag-covers. File edits: the image to embed.
    public var cover: String?
    public init() {}
    enum CodingKeys: String, CodingKey {
        case title = "Title", artist = "Artist", albumArtist = "AlbumArtist", album = "Album", genre = "Genre", year = "Year"
        case composer = "Composer", number = "Number", disc = "Disc", cover = "Cover"
    }
    public var isEmpty: Bool { names.isEmpty }
    @discardableResult public mutating func merge(_ c: TagValues) -> TagValues {
        if let v = c.title { title = v }; if let v = c.artist { artist = v }; if let v = c.albumArtist { albumArtist = v }; if let v = c.album { album = v }
        if let v = c.genre { genre = v }; if let v = c.year { year = v }; if let v = c.composer { composer = v }
        if let v = c.number { number = v }; if let v = c.disc { disc = v }; if let v = c.cover { cover = v }
        return self
    }
    public func merged(_ c: TagValues) -> TagValues { var n = self; n.merge(c); return n }
    /// Removes the fields that a file write has made redundant.
    public func without(_ w: TagValues) -> TagValues {
        var n = self
        if w.title != nil { n.title = nil }; if w.artist != nil { n.artist = nil }; if w.albumArtist != nil { n.albumArtist = nil }; if w.album != nil { n.album = nil }
        if w.genre != nil { n.genre = nil }; if w.year != nil { n.year = nil }; if w.composer != nil { n.composer = nil }
        if w.number != nil { n.number = nil }; if w.disc != nil { n.disc = nil }; if w.cover != nil { n.cover = nil }
        return n
    }
    /// Clears one field by its tag name (per-field revert).
    public func without(field: String) -> TagValues {
        var n = self
        switch field {
        case "TITLE": n.title = nil; case "ARTIST": n.artist = nil; case "ALBUMARTIST": n.albumArtist = nil; case "ALBUM": n.album = nil
        case "GENRE": n.genre = nil; case "DATE": n.year = nil; case "COMPOSER": n.composer = nil
        case "TRACKNUMBER": n.number = nil; case "DISCNUMBER": n.disc = nil; case "COVER": n.cover = nil
        default: break
        }
        return n
    }
    public var names: [String] {
        var out: [String] = []
        if title != nil { out.append("TITLE") }; if artist != nil { out.append("ARTIST") }; if albumArtist != nil { out.append("ALBUMARTIST") }
        if album != nil { out.append("ALBUM") }; if genre != nil { out.append("GENRE") }; if year != nil { out.append("DATE") }
        if composer != nil { out.append("COMPOSER") }; if number != nil { out.append("TRACKNUMBER") }; if disc != nil { out.append("DISCNUMBER") }
        if cover != nil { out.append("COVER") }
        return out
    }
    public static func validYear(_ v: String) -> Bool {
        if v.isEmpty { return true }
        guard v.count == 4, v.allSatisfy({ $0.isASCII && $0.isNumber }), let n = Int(v) else { return false }
        return (1000...9999).contains(n)
    }
    public static func label(_ name: String) -> String {
        switch name {
        case "TITLE": return tr("Başlık"); case "ARTIST": return tr("Sanatçı"); case "ALBUMARTIST": return tr("Albüm sanatçısı")
        case "ALBUM": return tr("Albüm"); case "GENRE": return tr("Müzik türü"); case "DATE": return tr("Yıl"); case "COMPOSER": return tr("Besteci")
        case "TRACKNUMBER": return tr("Parça no"); case "DISCNUMBER": return tr("Disk no"); case "COVER": return tr("Kapak")
        default: return name
        }
    }
}

extension TagFields {
    public static let marker = "Faemyr / Uygulama içi etiketler"
    /// The editable text of a list field: the first stored value as written.
    public static func text(_ t: Track, _ names: String...) -> String {
        t.fields.first { names.contains(name($0.key)) }?.value.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
    }
    public static func yearText(_ t: Track) -> String { let y = AlbumSorting.year([t]); return y > 0 ? String(y) : "" }
    public static func current(_ t: Track) -> TagValues {
        var v = TagValues()
        v.title = t.title; v.artist = t.artist; v.albumArtist = t.albumArtist; v.album = t.album
        v.genre = genres(t).joined(separator: "; "); v.year = yearText(t); v.composer = composers(t).joined(separator: "; ")
        v.number = t.number; v.disc = t.disc
        return v
    }
    /// Applies app-only values to a track that was just read from its file. The file is untouched; replaced
    /// fields are kept under a Faemyr key so the details panel shows where the value comes from. Idempotent.
    public static func apply(_ t: Track, _ o: TagValues) {
        if let v = o.title, !v.isEmpty { t.title = v }; if let v = o.artist, !v.isEmpty { t.artist = v }
        if let v = o.albumArtist, !v.isEmpty { t.albumArtist = v }; if let v = o.album, !v.isEmpty { t.album = v }
        if let v = o.number { t.number = v }; if let v = o.disc { t.disc = v }
        if let v = o.cover, !v.isEmpty, v.fileExists { t.cover = v }
        var fields = t.fields.filter { $0.key != marker }
        func replace(_ value: String?, _ key: String, _ names: [String]) {
            guard let value else { return }
            fields.removeAll { names.contains(name($0.key)) }
            let trimmed = value.trimmingCharacters(in: .whitespacesAndNewlines)
            if !trimmed.isEmpty { fields.append(MetadataField("Faemyr / " + key, trimmed)) }
        }
        replace(o.genre, "GENRE", ["GENRE"]); replace(o.year, "DATE", ["DATE", "YEAR"]); replace(o.composer, "COMPOSER", ["COMPOSER"])
        if !o.isEmpty { fields.append(MetadataField(marker, o.names.joined(separator: ", "))) }
        t.fields = fields
    }
}

public struct TagEditingPreferences: Codable, Equatable {
    /// On by default: the editor keeps every change inside Faemyr until this is turned off in Settings.
    public var appOnly = true
    enum CodingKeys: String, CodingKey { case appOnly = "AppOnly" }
    public init() {}
    public init(from d: Decoder) throws { appOnly = (try? d.container(keyedBy: CodingKeys.self).decodeIfPresent(Bool.self, forKey: .appOnly)) ?? true }
    public static func path(_ dir: String) -> String { (dir as NSString).appendingPathComponent("tag-editing.json") }
    public static func load(_ dir: String = Paths.data) -> TagEditingPreferences { PlayerJson.read(TagEditingPreferences.self, path(dir)) ?? TagEditingPreferences() }
    public func save(_ dir: String = Paths.data) { try? PlayerJson.write(Self.path(dir), self, pretty: false) }
}

enum TagJson {
    static let encoder: JSONEncoder = { let e = JSONEncoder(); e.outputFormatting = [.prettyPrinted, .sortedKeys, .withoutEscapingSlashes]; return e }()
    /// Atomic write: temp file beside the target, then replace.
    static func write(_ data: Data, to path: String) throws {
        try FileManager.default.createDirectory(atPath: (path as NSString).deletingLastPathComponent, withIntermediateDirectories: true)
        try data.write(to: URL(fileURLWithPath: path), options: .atomic)
    }
}

/// App-only tag values per track path, in data/tag-overrides.json (paths compared case-insensitively).
public final class TagOverrideStore {
    public let directory: String
    let path: String
    private var items: [String: (key: String, value: TagValues)] = [:]
    public private(set) var loadError = ""
    public init(directory: String = Paths.data) {
        self.directory = directory
        path = (directory as NSString).appendingPathComponent("tag-overrides.json")
        guard let data = FileManager.default.contents(atPath: path) else { return }
        do {
            let loaded = try JSONDecoder().decode([String: TagValues].self, from: data)
            for (k, v) in loaded where !k.trimmingCharacters(in: .whitespaces).isEmpty && !v.isEmpty { items[k.lowercased()] = (k, v) }
        } catch { loadError = error.localizedDescription }
    }
    public var count: Int { items.count }
    public var paths: [String] { items.values.map(\.key) }
    public func has(_ track: String) -> Bool { items[track.lowercased()] != nil }
    public func get(_ track: String) -> TagValues? { items[track.lowercased()]?.value }
    public func apply(_ t: Track) { if let v = items[t.path.lowercased()]?.value { TagFields.apply(t, v) } }
    private func guardLoaded() throws {
        if !loadError.isEmpty { throw MetadataError.message(tr("Uygulama içi etiket dosyası okunamadığı için üzerine yazılmadı: ") + loadError) }
    }
    /// Replaces the values of the given tracks in one write; nil removes the entry.
    public func set(_ changes: [String: TagValues?]) throws {
        try guardLoaded()
        var next = items
        for (k, v) in changes { if let v, !v.isEmpty { next[k.lowercased()] = (k, v) } else { next[k.lowercased()] = nil } }
        try commit(next)
    }
    public func relocate(_ mapping: [String: String]) throws {
        guard mapping.keys.contains(where: { items[$0.lowercased()] != nil }) else { return }
        try guardLoaded()
        var next = items
        for (old, new) in mapping { if let v = next.removeValue(forKey: old.lowercased()) { next[new.lowercased()] = (new, v.value) } }
        try commit(next)
    }
    private func commit(_ next: [String: (key: String, value: TagValues)]) throws {
        var out: [String: TagValues] = [:]; for (_, e) in next { out[e.key] = e.value }
        try TagJson.write(try TagJson.encoder.encode(out), to: path)
        items = next
    }
    /// Copies a chosen image into managed storage so the override survives the source image moving.
    public func importCover(_ image: String) throws -> String {
        let bytes = try Data(contentsOf: URL(fileURLWithPath: image))
        if bytes.isEmpty || bytes.count > 32 * 1024 * 1024 { throw MetadataError.message(tr("Kapak görseli boş veya çok büyük.")) }
        let folder = (directory as NSString).appendingPathComponent("tag-covers")
        try FileManager.default.createDirectory(atPath: folder, withIntermediateDirectories: true)
        let hex = SHA256.hash(data: bytes).map { String(format: "%02X", $0) }.joined()
        let target = (folder as NSString).appendingPathComponent(String(hex.prefix(32)) + ".img")
        if !target.fileExists { try bytes.write(to: URL(fileURLWithPath: target), options: .atomic) }
        return target
    }
}

public final class TagHistoryItem: Codable, Equatable {
    public var path = ""
    /// App-only values before the change (nil: none).
    public var before: TagValues?
    // File edits: the file hashes before and after, and the saved tag regions.
    public var originalHash = "", editedHash = "", backup = ""
    public var audioStart: Int64 = 0, audioEnd: Int64 = 0
    public var fullCopy = false
    public init(path: String = "", before: TagValues? = nil) { self.path = path; self.before = before }
    enum CodingKeys: String, CodingKey {
        case path = "Path", before = "Before", originalHash = "OriginalHash", editedHash = "EditedHash", backup = "Backup"
        case audioStart = "AudioStart", audioEnd = "AudioEnd", fullCopy = "FullCopy"
    }
    public required init(from d: Decoder) throws {
        let c = try d.container(keyedBy: CodingKeys.self)
        path = (try? c.decodeIfPresent(String.self, forKey: .path)) ?? ""; before = try? c.decodeIfPresent(TagValues.self, forKey: .before)
        originalHash = (try? c.decodeIfPresent(String.self, forKey: .originalHash)) ?? ""; editedHash = (try? c.decodeIfPresent(String.self, forKey: .editedHash)) ?? ""
        backup = (try? c.decodeIfPresent(String.self, forKey: .backup)) ?? ""
        audioStart = (try? c.decodeIfPresent(Int64.self, forKey: .audioStart)) ?? 0; audioEnd = (try? c.decodeIfPresent(Int64.self, forKey: .audioEnd)) ?? 0
        fullCopy = (try? c.decodeIfPresent(Bool.self, forKey: .fullCopy)) ?? false
    }
    public static func == (a: TagHistoryItem, b: TagHistoryItem) -> Bool { a === b }
}

public final class TagHistoryEntry: Codable, Identifiable {
    public var id = UUID().uuidString.replacingOccurrences(of: "-", with: "").lowercased()
    public var time = Date()
    public var files = false
    public var summary = ""
    public var undone = false
    public var backupRemoved = false
    public var items: [TagHistoryItem] = []
    public init(files: Bool = false, summary: String = "", items: [TagHistoryItem] = []) { self.files = files; self.summary = summary; self.items = items }
    enum CodingKeys: String, CodingKey { case id = "Id", time = "Time", files = "Files", summary = "Summary", undone = "Undone", backupRemoved = "BackupRemoved", items = "Items" }
    /// Windows writes DateTimeOffset as ISO 8601 with up to seven fractional digits and an offset.
    static func parseTime(_ s: String) -> Date? {
        let f = ISO8601DateFormatter(); f.formatOptions = [.withInternetDateTime, .withFractionalSeconds]
        if let d = f.date(from: s) { return d }
        f.formatOptions = [.withInternetDateTime]; if let d = f.date(from: s) { return d }
        // Trim the fraction to milliseconds and try again.
        if let dot = s.firstIndex(of: ".") {
            let rest = s[s.index(after: dot)...]; let digits = rest.prefix { $0.isNumber }
            let trimmed = String(s[..<dot]) + "." + String(digits.prefix(3)) + String(rest.dropFirst(digits.count))
            f.formatOptions = [.withInternetDateTime, .withFractionalSeconds]; return f.date(from: trimmed)
        }
        return nil
    }
    static func formatTime(_ d: Date) -> String {
        let f = ISO8601DateFormatter(); f.formatOptions = [.withInternetDateTime, .withFractionalSeconds]; f.timeZone = .current
        return f.string(from: d)
    }
    public init(from d: Decoder) throws {
        let c = try d.container(keyedBy: CodingKeys.self)
        id = (try? c.decodeIfPresent(String.self, forKey: .id)) ?? id
        time = ((try? c.decodeIfPresent(String.self, forKey: .time)) ?? nil).flatMap(Self.parseTime) ?? Date()
        files = (try? c.decodeIfPresent(Bool.self, forKey: .files)) ?? false
        summary = (try? c.decodeIfPresent(String.self, forKey: .summary)) ?? ""
        undone = (try? c.decodeIfPresent(Bool.self, forKey: .undone)) ?? false
        backupRemoved = (try? c.decodeIfPresent(Bool.self, forKey: .backupRemoved)) ?? false
        items = (try? c.decodeIfPresent([TagHistoryItem].self, forKey: .items)) ?? []
    }
    public func encode(to e: Encoder) throws {
        var c = e.container(keyedBy: CodingKeys.self)
        try c.encode(id, forKey: .id); try c.encode(Self.formatTime(time), forKey: .time); try c.encode(files, forKey: .files)
        try c.encode(summary, forKey: .summary); try c.encode(undone, forKey: .undone); try c.encode(backupRemoved, forKey: .backupRemoved)
        try c.encode(items, forKey: .items)
    }
}

/// The edit history, newest last, in data/tag-history.json. File backups live in data/tag-backups/<entry id>;
/// the oldest are pruned past the size limit.
public final class TagHistory {
    public static let maxEntries = 200
    public static var maxBackupBytes: Int64 = 2 * 1024 * 1024 * 1024
    public let directory: String
    let path: String
    public private(set) var entries: [TagHistoryEntry] = []
    public private(set) var loadError = ""
    public init(directory: String = Paths.data) {
        self.directory = directory
        path = (directory as NSString).appendingPathComponent("tag-history.json")
        guard let data = FileManager.default.contents(atPath: path) else { return }
        do { entries = try JSONDecoder().decode([TagHistoryEntry].self, from: data) } catch { loadError = error.localizedDescription }
    }
    public func backupFolder(_ e: TagHistoryEntry) -> String { ((directory as NSString).appendingPathComponent("tag-backups") as NSString).appendingPathComponent(e.id) }
    public func add(_ e: TagHistoryEntry) throws { try guardLoaded(); entries.append(e); prune(); try save() }
    /// Drops an entry that was added just before a failed store write.
    public func discard(_ e: TagHistoryEntry) { entries.removeAll { $0 === e }; try? save() }
    private func guardLoaded() throws {
        if !loadError.isEmpty { throw MetadataError.message(tr("Etiket geçmişi okunamadığı için üzerine yazılmadı: ") + loadError) }
    }
    public func save() throws { try guardLoaded(); try TagJson.write(try TagJson.encoder.encode(entries), to: path) }
    func prune() {
        while entries.count > Self.maxEntries { removeBackup(entries[0]); entries.removeFirst() }
        var total: Int64 = 0
        for i in stride(from: entries.count - 1, through: 0, by: -1) {
            let e = entries[i]; guard e.files, !e.backupRemoved else { continue }
            let folder = backupFolder(e)
            let size = ((try? FileManager.default.contentsOfDirectory(atPath: folder)) ?? []).reduce(Int64(0)) { s, n in
                s + ((try? FileManager.default.attributesOfItem(atPath: (folder as NSString).appendingPathComponent(n))[.size] as? Int64) ?? 0) }
            total += size
            if total > Self.maxBackupBytes && i < entries.count - 1 { removeBackup(e) }
        }
    }
    public func removeBackup(_ e: TagHistoryEntry) {
        guard e.files else { return }
        e.backupRemoved = true
        try? FileManager.default.removeItem(atPath: backupFolder(e))
    }
    /// An entry can be undone only while no newer active entry touches its tracks.
    public func undoBlocker(_ e: TagHistoryEntry) -> String? {
        if e.undone { return tr("Bu değişiklik zaten geri alındı.") }
        if e.files && e.backupRemoved { return tr("Bu değişikliğin yedeği yer açmak için silindi; geri alınamaz.") }
        let paths = Set(e.items.map { $0.path.lowercased() })
        guard let i = entries.firstIndex(where: { $0 === e }) else { return nil }
        if entries[(i + 1)...].contains(where: { !$0.undone && $0.items.contains { paths.contains($0.path.lowercased()) } }) {
            return tr("Bu parçalarda daha yeni değişiklikler var; önce onları geri al.")
        }
        return nil
    }
}

/// Finds files that moved inside the library: a vanished track and a new one with the same content
/// fingerprint (length + first/last 64 KiB). Ambiguous fingerprints are left alone.
public enum TrackRelocation {
    public static func moves(gone: [Track], added: [Track]) -> [String: String] {
        var bySignature: [String: [Track]] = [:]
        for t in added where !t.fileSignature.isEmpty && !t.isCue { bySignature[t.fileSignature, default: []].append(t) }
        var goneBySignature: [String: Int] = [:]
        for t in gone where !t.fileSignature.isEmpty && !t.isCue { goneBySignature[t.fileSignature, default: 0] += 1 }
        var out: [String: String] = [:]
        for t in gone where !t.isCue && !t.fileSignature.isEmpty {
            guard goneBySignature[t.fileSignature] == 1, let m = bySignature[t.fileSignature], m.count == 1 else { continue }
            out[t.path] = m[0].path
        }
        return out
    }
}
