import Foundation

// Port of BrowseView.cs (LibraryBrowser), TagFields genre/composer lists and M3uPlaylists.cs (v0.10.55).

public enum TagFields {
    static let genreSeparators = CharacterSet(charactersIn: ";/,|\0\\")
    static func name(_ key: String) -> String { (key.split(separator: "/").last.map(String.init) ?? key).trimmingCharacters(in: .whitespaces).uppercased() }
    static func distinct(_ values: [String]) -> [String] {
        var seen = Set<String>()
        return values.map { $0.trimmingCharacters(in: .whitespaces) }.filter { !$0.isEmpty && seen.insert(SearchText.fold($0)).inserted }
    }
    public static func genres(_ t: Track) -> [String] { distinct(t.fields.filter { name($0.key) == "GENRE" }.flatMap { $0.value.components(separatedBy: genreSeparators) }) }
    public static func composers(_ t: Track) -> [String] {
        distinct(t.fields.filter { name($0.key) == "COMPOSER" }.flatMap { f -> [String] in
            var parts = [f.value]; for sep in [";", "|", "\0", " / "] { parts = parts.flatMap { $0.components(separatedBy: sep) } }; return parts })
    }
}

public struct BrowseEntry: Identifiable, Hashable {
    public var id: String { kind + "\u{1f}" + key }
    public let kind, key, name, detail: String
    public let cover: String?
    public let hasChildren: Bool
}

/// Genre, year, composer and folder browsing, computed from the loaded library (the folder tree reads no disk).
public enum LibraryBrowser {
    public static let unknown = "\u{1}"
    static func fold(_ v: String) -> String { SearchText.fold(v).trimmingCharacters(in: .whitespaces) }
    static func detail(_ tracks: [Track]) -> String { trn("{0:N0} albüm · {1:N0} parça", Set(tracks.map(\.albumKey)).count, tracks.count) }
    static func cover(_ tracks: [Track]) -> String? { tracks.lazy.map(\.cover).first { $0.fileExists } }
    static func grouped(_ library: [Track], _ kind: String, _ values: (Track) -> [String], _ unknownName: String) -> [BrowseEntry] {
        var groups: [String: (names: [String: Int], tracks: [Track])] = [:], missing: [Track] = []
        for t in library {
            let names = values(t); if names.isEmpty { missing.append(t); continue }
            for n in names { let k = fold(n); if k.isEmpty { continue }; var g = groups[k] ?? ([:], []); g.names[n, default: 0] += 1; g.tracks.append(t); groups[k] = g }
        }
        var out = groups.map { k, g in
            BrowseEntry(kind: kind, key: k, name: g.names.sorted { $0.value != $1.value ? $0.value > $1.value : $0.key < $1.key }.first!.key, detail: detail(g.tracks), cover: cover(g.tracks), hasChildren: false)
        }.sorted { $0.name.compare($1.name, options: .caseInsensitive, locale: L.locale) == .orderedAscending }
        if !missing.isEmpty { out.append(BrowseEntry(kind: kind, key: unknown, name: unknownName, detail: detail(missing), cover: cover(missing), hasChildren: false)) }
        return out
    }
    public static func genres(_ l: [Track]) -> [BrowseEntry] { grouped(l, "genre", TagFields.genres, tr("Tür bilgisi olmayanlar")) }
    public static func composers(_ l: [Track]) -> [BrowseEntry] { grouped(l, "composer", TagFields.composers, tr("Besteci bilgisi olmayanlar")) }
    public static func years(_ l: [Track]) -> [BrowseEntry] {
        let groups: [Int: [Track]] = Dictionary(grouping: l, by: { AlbumSorting.year([$0]) })
        // Newest first; unknown years last.
        let keys: [Int] = groups.keys.sorted { a, b in a == 0 ? false : b == 0 ? true : a > b }
        return keys.map { y in
            let tracks = groups[y]!
            let name = y == 0 ? tr("Yılı bilinmeyenler") : String(y)
            return BrowseEntry(kind: "year", key: y == 0 ? unknown : String(y), name: name, detail: detail(tracks), cover: cover(tracks), hasChildren: false)
        }
    }
    public static func matches(_ t: Track, kind: String, key: String) -> Bool {
        switch kind {
        case "genre": return key == unknown ? TagFields.genres(t).isEmpty : TagFields.genres(t).contains { fold($0) == key }
        case "composer": return key == unknown ? TagFields.composers(t).isEmpty : TagFields.composers(t).contains { fold($0) == key }
        case "year": return AlbumSorting.year([t]) == (key == unknown ? 0 : Int(key) ?? -1)
        case "folder": return inFolder(t, key)
        default: return false
        }
    }
    static func directory(_ t: Track) -> String { (t.audioPath as NSString).deletingLastPathComponent }
    static func trimSlash(_ s: String) -> String { s.count > 1 && s.hasSuffix("/") ? String(s.dropLast()) : s }
    public static func inFolder(_ t: Track, _ folder: String) -> Bool {
        let dir = directory(t); if folder.isEmpty { return true }
        let f = trimSlash(folder)
        return dir.caseInsensitiveCompare(f) == .orderedSame || dir.lowercased().hasPrefix(f.lowercased() + "/")
    }
    /// The top level is the library roots; tracks outside them fall under "/".
    public static func topFolders(_ library: [Track], roots: [String]) -> [String] {
        let known = Array(Set(roots.map(trimSlash).filter { !$0.isEmpty })).sorted { $0.count > $1.count }
        var top = Set<String>()
        for dir in Set(library.map(directory)) {
            let root = known.first { dir.caseInsensitiveCompare($0) == .orderedSame || dir.lowercased().hasPrefix($0.lowercased() + "/") }
            top.insert(root ?? "/")
        }
        return top.filter { f in !top.contains { o in o != f && o != "/" && f.lowercased().hasPrefix(o.lowercased() + "/") } }
            .sorted { $0.compare($1, options: .caseInsensitive, locale: L.locale) == .orderedAscending }
    }
    public static func folders(_ library: [Track], parent: String, roots: [String]) -> [BrowseEntry] {
        if parent.isEmpty { return topFolders(library, roots: roots).map { f in folder(f, f, library.filter { inFolder($0, f) }) } }
        let prefix = trimSlash(parent) == "/" ? "/" : trimSlash(parent) + "/"
        var children: [String: [Track]] = [:]
        for t in library {
            let dir = directory(t); guard dir.lowercased().hasPrefix(prefix.lowercased()) else { continue }
            let rest = String(dir.dropFirst(prefix.count)); let child = prefix + (rest.split(separator: "/").first.map(String.init) ?? rest)
            children[child, default: []].append(t)
        }
        return children.sorted { ($0.key as NSString).lastPathComponent.compare(($1.key as NSString).lastPathComponent, options: .caseInsensitive, locale: L.locale) == .orderedAscending }
            .map { folder($0.key, ($0.key as NSString).lastPathComponent, $0.value) }
    }
    static func folder(_ path: String, _ name: String, _ inside: [Track]) -> BrowseEntry {
        BrowseEntry(kind: "folder", key: path, name: name, detail: detail(inside), cover: cover(inside),
                    hasChildren: inside.contains { directory($0).caseInsensitiveCompare(trimSlash(path)) != .orderedSame })
    }
    public static func order(_ tracks: [Track], kind: String) -> [Track] {
        func lt(_ a: String, _ b: String) -> Bool { a.compare(b, options: .caseInsensitive, locale: L.locale) == .orderedAscending }
        if kind == "folder" {
            return tracks.sorted { a, b in
                let da = directory(a), db = directory(b)
                if da.caseInsensitiveCompare(db) != .orderedSame { return lt(da, db) }
                if a.disc != b.disc { return a.disc < b.disc }
                if a.number != b.number { return a.number < b.number }
                return lt(a.audioPath, b.audioPath)
            }
        }
        return tracks.sorted { a, b in
            if a.albumArtist.caseInsensitiveCompare(b.albumArtist) != .orderedSame { return lt(a.albumArtist, b.albumArtist) }
            if a.album.caseInsensitiveCompare(b.album) != .orderedSame { return lt(a.album, b.album) }
            if a.albumKey != b.albumKey { return a.albumKey < b.albumKey }
            if a.disc != b.disc { return a.disc < b.disc }
            return a.number < b.number
        }
    }
}

public struct M3uReport { public let name: String; public let matched: [String]; public let unmatched: [String]; public let duplicates: Int }

/// M3U / M3U8 playlists: entries are matched to library tracks; nothing is opened or played from the list itself.
public enum M3u {
    public static func decode(_ bytes: Data, utf8Name: Bool) -> String {
        if bytes.starts(with: [0xEF, 0xBB, 0xBF]) { return String(decoding: bytes.dropFirst(3), as: UTF8.self) }
        if bytes.starts(with: [0xFF, 0xFE]) { return String(data: bytes.dropFirst(2), encoding: .utf16LittleEndian) ?? "" }
        if utf8Name { return String(decoding: bytes, as: UTF8.self) }
        if let s = String(data: bytes, encoding: .utf8) { return s }
        // Not UTF-8: the legacy code page lists from Windows were written in (Turkish or Western).
        return String(data: bytes, encoding: L.current == "tr" ? .windowsCP1254 : .windowsCP1252) ?? String(decoding: bytes, as: UTF8.self)
    }
    public static func entries(_ text: String) -> [String] {
        text.components(separatedBy: CharacterSet.newlines).map { $0.trimmingCharacters(in: .whitespaces) }.filter { !$0.isEmpty && !$0.hasPrefix("#") }
    }
    static func resolve(_ entry: String, folder: String) -> String? {
        if entry.lowercased().hasPrefix("file:") { return URL(string: entry).flatMap { $0.isFileURL ? $0.standardizedFileURL.path : nil } }
        if let u = URL(string: entry), let scheme = u.scheme, scheme.count > 1, !u.isFileURL { return nil }   // streams
        var e = entry.replacingOccurrences(of: "\\", with: "/")
        if e.count >= 2, e.dropFirst().first == ":" { e = "/" + e.dropFirst(2).trimmingCharacters(in: CharacterSet(charactersIn: "/")) }   // C:\… from Windows
        let full = e.hasPrefix("/") ? e : (folder as NSString).appendingPathComponent(e)
        return (full as NSString).standardizingPath
    }
    static func tail(_ path: String, _ parts: Int) -> String {
        path.replacingOccurrences(of: "\\", with: "/").split(separator: "/").suffix(parts).joined(separator: "/").lowercased()
    }
    public static func read(_ file: String, library: [Track]) throws -> M3uReport {
        let size = (try FileManager.default.attributesOfItem(atPath: file)[.size] as? Int) ?? 0
        if size > 16 * 1024 * 1024 { throw MetadataError.message(tr("Çalma listesi dosyası çok büyük.")) }
        guard let data = FileManager.default.contents(atPath: file) else { throw MetadataError.message(tr("Çalma listesi okunamadı: ") + file) }
        let text = decode(data, utf8Name: file.pathExtLower == "m3u8")
        let folder = ((file as NSString).standardizingPath as NSString).deletingLastPathComponent
        var byPath: [String: Track] = [:]
        for t in library { if byPath[t.path.lowercased()] == nil { byPath[t.path.lowercased()] = t }; if !t.isCue && byPath[t.audioPath.lowercased()] == nil { byPath[t.audioPath.lowercased()] = t } }
        // A list made on another computer or drive still matches by folder and file name.
        let byTail = Dictionary(grouping: library.filter { !$0.isCue }, by: { tail($0.path, 2) })
        var matched: [String] = [], unmatched: [String] = [], seen = Set<String>(), duplicates = 0
        for entry in entries(text) {
            let path = resolve(entry, folder: folder)
            var hit: Track?
            if let p = path { hit = byPath[p.lowercased()] ?? (byTail[tail(p, 2)].flatMap { $0.count == 1 ? $0[0] : nil }) }
            guard let t = hit else { unmatched.append(entry); continue }
            if seen.insert(t.path.lowercased()).inserted { matched.append(t.path) } else { duplicates += 1 }
        }
        return M3uReport(name: ((file as NSString).lastPathComponent as NSString).deletingPathExtension, matched: matched, unmatched: unmatched, duplicates: duplicates)
    }
    /// Extended M3U; paths relative to the list's folder when possible. CUE tracks have no file and are left out.
    @discardableResult public static func write(_ tracks: [Track], to target: String, relative: Bool) throws -> (written: Int, skipped: Int) {
        let folder = ((target as NSString).standardizingPath as NSString).deletingLastPathComponent
        var text = "#EXTM3U\n", written = 0, skipped = 0
        for t in tracks {
            if t.isCue { skipped += 1; continue }
            let path = relative ? relativePath(t.path, from: folder) : t.path
            let label = ((t.artist.isEmpty ? "" : t.artist + " - ") + t.title).replacingOccurrences(of: "\n", with: " ").replacingOccurrences(of: "\r", with: " ")
            text += "#EXTINF:\(Int(t.seconds.rounded())),\(label)\n\(path)\n"; written += 1
        }
        // .m3u8 is UTF-8 by definition; a BOM lets players read a .m3u as UTF-8 too.
        var data = Data(text.utf8); if target.pathExtLower != "m3u8" { data = Data([0xEF, 0xBB, 0xBF]) + data }
        let temp = target + "." + UUID().uuidString.prefix(8) + ".tmp"
        try data.write(to: URL(fileURLWithPath: temp))
        if FileManager.default.fileExists(atPath: target) { _ = try FileManager.default.replaceItemAt(URL(fileURLWithPath: target), withItemAt: URL(fileURLWithPath: temp)) }
        else { try FileManager.default.moveItem(atPath: temp, toPath: target) }
        return (written, skipped)
    }
    static func relativePath(_ path: String, from folder: String) -> String {
        let a = (path as NSString).standardizingPath.split(separator: "/").map(String.init), b = (folder as NSString).standardizingPath.split(separator: "/").map(String.init)
        var i = 0; while i < a.count - 1 && i < b.count && a[i] == b[i] { i += 1 }
        if i == 0 { return path }   // nothing in common: keep it absolute
        return (Array(repeating: "..", count: b.count - i) + a[i...]).joined(separator: "/")
    }
}
