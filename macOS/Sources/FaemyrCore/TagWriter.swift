import Foundation
import CryptoKit
import ImageIO

// File tag writing (TagFileWriter in TagEditing.cs), FLAC only on macOS. Windows uses TagLib for FLAC, MP3, M4A and
// WavPack; there is no TagLib here, so the other formats stay app-only and the editor says so.
//
// Safety: the edit is made on a hidden copy beside the file, read back, and the audio frames of the copy are compared
// byte for byte with the original (STREAMINFO, which holds the audio MD5, is copied unchanged). The original tag
// regions are backed up first so undo restores the file byte for byte, and the copy replaces the file atomically
// only if the file did not change meanwhile.

public struct TagWriteOutcome {
    public let path: String
    public let written: Bool
    public let message: String
    public let item: TagHistoryItem?
}

public enum TagFileWriter {
    public static let extensions: Set<String> = ["flac"]
    public static func supports(_ t: Track) -> Bool { !t.isCue && extensions.contains(t.path.pathExtLower) }

    public static func fileHash(_ path: String) throws -> String {
        guard let h = FileHandle(forReadingAtPath: path) else { throw MetadataError.message(tr("Dosya açılamadı.")) }
        defer { try? h.close() }
        var hasher = SHA256()
        while true {
            let chunk = h.readData(ofLength: 1 << 20); if chunk.isEmpty { break }
            hasher.update(data: chunk)
        }
        return hasher.finalize().map { String(format: "%02X", $0) }.joined()
    }

    /// The bytes that hold audio frames: after FLAC metadata blocks (and a leading ID3v2), before APEv2 and ID3v1.
    public static func audioRegion(_ path: String) -> (start: Int64, end: Int64)? {
        guard let f = FileHandle(forReadingAtPath: path) else { return nil }
        defer { try? f.close() }
        guard let length = try? Int64(f.seekToEnd()) else { return nil }
        func read(_ at: Int64, _ n: Int) -> [UInt8]? {
            guard at >= 0, at + Int64(n) <= length, (try? f.seek(toOffset: UInt64(at))) != nil else { return nil }
            let d = f.readData(ofLength: n); return d.count == n ? [UInt8](d) : nil
        }
        var start: Int64 = 0
        while let b = read(start, 10), b[0] == 0x49, b[1] == 0x44, b[2] == 0x33 {
            let size = Int64(b[6] & 0x7f) << 21 | Int64(b[7] & 0x7f) << 14 | Int64(b[8] & 0x7f) << 7 | Int64(b[9] & 0x7f)
            start += 10 + size + (b[5] & 0x10 != 0 ? 10 : 0)
        }
        guard let magic = read(start, 4), magic == Array("fLaC".utf8) else { return nil }
        start += 4
        var last = false
        while !last {
            guard let h = read(start, 4) else { return nil }
            last = h[0] & 0x80 != 0
            start += 4 + (Int64(h[1]) << 16 | Int64(h[2]) << 8 | Int64(h[3]))
            if start > length { return nil }
        }
        var end = length
        for _ in 0..<8 {
            if end - start >= 128, let b = read(end - 128, 3), b == Array("TAG".utf8) { end -= 128; continue }
            if end - start >= 32, let b = read(end - 32, 32), Array(b[0..<8]) == Array("APETAGEX".utf8) {
                let size = Int64(b[12]) | Int64(b[13]) << 8 | Int64(b[14]) << 16 | Int64(b[15]) << 24
                let flags = UInt32(b[20]) | UInt32(b[21]) << 8 | UInt32(b[22]) << 16 | UInt32(b[23]) << 24
                let total = size + (flags & 0x8000_0000 != 0 ? 32 : 0)
                if size < 32 || total > end - start { return nil }
                end -= total; continue
            }
            break
        }
        return end > start ? (start, end) : nil
    }

    static func sameBytes(_ a: String, _ ra: (start: Int64, end: Int64), _ b: String, _ rb: (start: Int64, end: Int64)) -> Bool {
        guard ra.end - ra.start == rb.end - rb.start, let fa = FileHandle(forReadingAtPath: a), let fb = FileHandle(forReadingAtPath: b) else { return false }
        defer { try? fa.close(); try? fb.close() }
        guard (try? fa.seek(toOffset: UInt64(ra.start))) != nil, (try? fb.seek(toOffset: UInt64(rb.start))) != nil else { return false }
        var left = ra.end - ra.start
        while left > 0 {
            let want = Int(min(1 << 20, left))
            let x = fa.readData(ofLength: want), y = fb.readData(ofLength: want)
            if x.count != want || x != y { return false }
            left -= Int64(want)
        }
        return true
    }

    // MARK: FLAC metadata rewrite

    struct Block { var type: UInt8; var data: Data }

    /// Lists as TagLib splits them: "a; b", "a | b" and (for people) "a / b" become separate values.
    public static func split(_ value: String, slash: Bool = true) -> [String] {
        var parts = [value]
        for sep in slash ? [";", "|", "\0", " / "] : [";", "|", "\0"] { parts = parts.flatMap { $0.components(separatedBy: sep) } }
        return parts.map { $0.trimmingCharacters(in: .whitespaces) }.filter { !$0.isEmpty }
    }

    static func readBlocks(_ data: Data) throws -> (prefix: Int, blocks: [Block], audioStart: Int) {
        var pos = 0
        let bytes = [UInt8](data.prefix(16))
        if bytes.count >= 3 && bytes[0] == 0x49 && bytes[1] == 0x44 && bytes[2] == 0x33 {
            throw MetadataError.message(tr("Dosyanın başında ID3 etiketi var; bu FLAC dosyası güvenle yazılamaz."))
        }
        guard data.count >= 4, data.prefix(4) == Data("fLaC".utf8) else { throw MetadataError.message(tr("Geçerli bir FLAC dosyası değil.")) }
        pos = 4
        var blocks: [Block] = []; var last = false
        while !last {
            guard pos + 4 <= data.count else { throw MetadataError.message(tr("Eksik FLAC metadata bloğu.")) }
            let h = data[data.startIndex + pos]
            last = h & 0x80 != 0
            let n = Int(data[data.startIndex + pos + 1]) << 16 | Int(data[data.startIndex + pos + 2]) << 8 | Int(data[data.startIndex + pos + 3])
            pos += 4
            guard pos + n <= data.count else { throw MetadataError.message(tr("Eksik FLAC metadata bloğu.")) }
            blocks.append(Block(type: h & 0x7f, data: data.subdata(in: data.startIndex + pos ..< data.startIndex + pos + n)))
            pos += n
        }
        guard blocks.first?.type == 0 else { throw MetadataError.message(tr("FLAC STREAMINFO bloğu bulunamadı.")) }
        return (4, blocks, pos)
    }

    static func le32(_ v: Int) -> Data { var x = UInt32(v).littleEndian; return Data(bytes: &x, count: 4) }
    static func be32(_ v: Int) -> Data { var x = UInt32(v).bigEndian; return Data(bytes: &x, count: 4) }

    static func parseComments(_ d: Data) throws -> (vendor: String, comments: [String]) {
        var r = ByteReader(d)
        let vn = Int(try r.le(4)); let vendor = String(decoding: try r.bytes(vn), as: UTF8.self)
        let count = Int(try r.le(4)); var out: [String] = []
        for _ in 0..<count { let n = Int(try r.le(4)); out.append(String(decoding: try r.bytes(n), as: UTF8.self)) }
        return (vendor, out)
    }
    static func buildComments(_ vendor: String, _ comments: [String]) -> Data {
        var d = Data(); let v = Data(vendor.utf8); d += le32(v.count); d += v; d += le32(comments.count)
        for c in comments { let b = Data(c.utf8); d += le32(b.count); d += b }
        return d
    }

    /// The new comment list: changed fields replace every existing value of the same name.
    static func applyComments(_ comments: [String], _ change: TagValues) -> [String] {
        var out = comments
        func key(_ c: String) -> String { (c.split(separator: "=", maxSplits: 1).first.map(String.init) ?? c).uppercased() }
        func replace(_ names: [String], _ values: [String], as name: String) {
            out.removeAll { names.contains(key($0)) }
            out += values.map { name + "=" + $0 }
        }
        if let v = change.title { replace(["TITLE"], [v], as: "TITLE") }
        if let v = change.artist { replace(["ARTIST"], split(v), as: "ARTIST") }
        if let v = change.albumArtist { replace(["ALBUMARTIST", "ALBUM ARTIST", "ALBUM_ARTIST"], split(v), as: "ALBUMARTIST") }
        if let v = change.album { replace(["ALBUM"], [v], as: "ALBUM") }
        if let v = change.genre { replace(["GENRE"], split(v, slash: false), as: "GENRE") }
        if let v = change.composer { replace(["COMPOSER"], split(v), as: "COMPOSER") }
        if let v = change.year { replace(["DATE", "YEAR"], v.isEmpty ? [] : [v], as: "DATE") }
        if let v = change.number { replace(["TRACKNUMBER"], v == 0 ? [] : [String(v)], as: "TRACKNUMBER") }
        if let v = change.disc { replace(["DISCNUMBER"], v == 0 ? [] : [String(v)], as: "DISCNUMBER") }
        return out
    }

    static func pictureBlock(_ image: Data) throws -> Data {
        let mime: String
        if image.starts(with: [0xFF, 0xD8, 0xFF]) { mime = "image/jpeg" }
        else if image.starts(with: [0x89, 0x50, 0x4E, 0x47]) { mime = "image/png" }
        else { throw MetadataError.message(tr("Kapak JPEG ya da PNG olmalı.")) }
        var width = 0, height = 0, depth = 24
        if let src = CGImageSourceCreateWithData(image as CFData, nil), let p = CGImageSourceCopyPropertiesAtIndex(src, 0, nil) as? [CFString: Any] {
            width = p[kCGImagePropertyPixelWidth] as? Int ?? 0; height = p[kCGImagePropertyPixelHeight] as? Int ?? 0
            if let bits = p[kCGImagePropertyDepth] as? Int { depth = bits * ((p[kCGImagePropertyHasAlpha] as? Bool ?? false) ? 4 : 3) }
        }
        var d = Data(); d += be32(3); let m = Data(mime.utf8); d += be32(m.count); d += m
        d += be32(0); d += be32(width); d += be32(height); d += be32(depth); d += be32(0)
        d += be32(image.count); d += image
        return d
    }
    static func pictureType(_ d: Data) -> Int { d.count >= 4 ? Int(d[d.startIndex]) << 24 | Int(d[d.startIndex + 1]) << 16 | Int(d[d.startIndex + 2]) << 8 | Int(d[d.startIndex + 3]) : -1 }

    /// The rewritten metadata (from "fLaC" up to the first audio frame). Padding absorbs size changes when it can,
    /// so the audio usually stays at the same offset.
    static func rewrite(_ header: Data, _ change: TagValues) throws -> Data {
        let parsed = try readBlocks(header)
        var blocks = parsed.blocks
        let oldSize = parsed.audioStart - 4
        if let i = blocks.firstIndex(where: { $0.type == 4 }) {
            let c = try parseComments(blocks[i].data)
            blocks[i].data = buildComments(c.vendor, applyComments(c.comments, change))
        } else {
            blocks.insert(Block(type: 4, data: buildComments("Faemyr", applyComments([], change))), at: 1)
        }
        if let cover = change.cover, !cover.isEmpty {
            let image = try Data(contentsOf: URL(fileURLWithPath: cover))
            if image.isEmpty || image.count > 16 * 1024 * 1024 - 64 { throw MetadataError.message(tr("Kapak görseli boş veya çok büyük.")) }
            let block = Block(type: 6, data: try pictureBlock(image))
            let at = blocks.firstIndex { $0.type == 6 } ?? blocks.count
            blocks.removeAll { $0.type == 6 && pictureType($0.data) == 3 }
            blocks.insert(block, at: min(at, blocks.count))
        }
        if blocks.contains(where: { $0.data.count > 0xFF_FFFF }) { throw MetadataError.message(tr("FLAC metadata bloğu çok büyük.")) }
        let padding = blocks.filter { $0.type == 1 }.reduce(0) { $0 + 4 + $1.data.count }
        blocks.removeAll { $0.type == 1 }
        let content = blocks.reduce(0) { $0 + 4 + $1.data.count }
        var pad: Int
        if content + 4 <= oldSize { pad = oldSize - content - 4 }           // keep the audio offset
        else { pad = max(padding > 0 ? 1024 : 0, 4096) }
        pad = min(pad, 0xFF_FFFF)
        blocks.append(Block(type: 1, data: Data(count: pad)))
        var out = Data("fLaC".utf8)
        for (i, b) in blocks.enumerated() {
            out.append((i == blocks.count - 1 ? 0x80 : 0) | b.type)
            out.append(UInt8(b.data.count >> 16 & 0xff)); out.append(UInt8(b.data.count >> 8 & 0xff)); out.append(UInt8(b.data.count & 0xff))
            out += b.data
        }
        return out
    }

    /// Reads the written comments back and returns the first field that does not match.
    static func verify(_ file: String, _ change: TagValues) -> String? {
        guard let info = try? FLAC.read(file) else { return "FLAC" }
        func values(_ names: [String]) -> [String] {
            info.fields.filter { f in f.key.hasPrefix("Vorbis / ") && names.contains(String(f.key.dropFirst(9)).uppercased()) }.map(\.value)
        }
        if let v = change.title, values(["TITLE"]) != [v] { return "TITLE" }
        if let v = change.album, values(["ALBUM"]) != [v] { return "ALBUM" }
        if let v = change.artist, values(["ARTIST"]) != split(v) { return "ARTIST" }
        if let v = change.albumArtist, values(["ALBUMARTIST"]) != split(v) { return "ALBUMARTIST" }
        if let v = change.genre, values(["GENRE"]) != split(v, slash: false) { return "GENRE" }
        if let v = change.composer, values(["COMPOSER"]) != split(v) { return "COMPOSER" }
        if let v = change.year, values(["DATE", "YEAR"]) != (v.isEmpty ? [] : [v]) { return "DATE" }
        if let v = change.number, values(["TRACKNUMBER"]) != (v == 0 ? [] : [String(v)]) { return "TRACKNUMBER" }
        if let v = change.disc, values(["DISCNUMBER"]) != (v == 0 ? [] : [String(v)]) { return "DISCNUMBER" }
        if let c = change.cover, !c.isEmpty, info.picture != (try? Data(contentsOf: URL(fileURLWithPath: c))) { return "COVER" }
        return nil
    }

    static func tempBeside(_ path: String) -> String {
        let dir = (path as NSString).deletingLastPathComponent, name = (path as NSString).lastPathComponent
        return (dir as NSString).appendingPathComponent("." + (name as NSString).deletingPathExtension + ".faemyr-" + UUID().uuidString.prefix(8).lowercased() + "." + path.pathExtLower + ".tmp")
    }
    public static func streamInfo(_ path: String) -> Data? {
        guard let h = FileHandle(forReadingAtPath: path) else { return nil }
        defer { try? h.close() }
        let d = h.readData(ofLength: 42); return d.count == 42 && d.prefix(4) == Data("fLaC".utf8) ? d.subdata(in: 8..<42) : nil
    }
    static func copyRange(_ source: FileHandle, _ start: Int64, _ count: Int64, into out: FileHandle) throws {
        try source.seek(toOffset: UInt64(start)); var left = count
        while left > 0 {
            let d = source.readData(ofLength: Int(min(1 << 20, left))); if d.isEmpty { throw MetadataError.message(tr("Dosya beklenenden kısa.")) }
            try out.write(contentsOf: d); left -= Int64(d.count)
        }
    }
    static func attributes(_ path: String) -> (size: Int64, modified: Date, permissions: Int)? {
        guard let a = try? FileManager.default.attributesOfItem(atPath: path) else { return nil }
        return ((a[.size] as? Int64) ?? -1, (a[.modificationDate] as? Date) ?? .distantPast, (a[.posixPermissions] as? Int) ?? 0o644)
    }
    /// Atomic replace on the same volume; keeps the original permissions.
    static func replace(_ path: String, with temp: String, permissions: Int) throws {
        try? FileManager.default.setAttributes([.posixPermissions: permissions], ofItemAtPath: temp)
        if rename(temp, path) != 0 { throw MetadataError.message(String(cString: strerror(errno))) }
    }

    public static func write(_ path: String, _ change: TagValues, backupFolder: String, index: Int) -> TagWriteOutcome {
        func fail(_ m: String) -> TagWriteOutcome { TagWriteOutcome(path: path, written: false, message: m, item: nil) }
        guard path.pathExtLower == "flac" else { return fail(tr("Bu biçime macOS'ta henüz yazılamıyor; değişiklik yalnızca Faemyr'de tutulabilir.")) }
        guard let before = attributes(path) else { return fail(tr("Dosya bulunamadı.")) }
        guard FileManager.default.isWritableFile(atPath: path) else { return fail(tr("Dosya salt okunur.")) }
        var temp = ""
        defer { if !temp.isEmpty { try? FileManager.default.removeItem(atPath: temp) } }
        do {
            let originalHash = try fileHash(path)
            guard let region = audioRegion(path) else { return fail(tr("Ses verisinin yeri bulunamadı; dosyaya yazılmadı.")) }
            guard let source = FileHandle(forReadingAtPath: path) else { return fail(tr("Dosya açılamadı.")) }
            defer { try? source.close() }
            let header = source.readData(ofLength: Int(region.start))
            let metadata = try rewrite(header, change)
            temp = tempBeside(path)
            guard FileManager.default.createFile(atPath: temp, contents: nil), let out = FileHandle(forWritingAtPath: temp) else { return fail(tr("Geçici kopya oluşturulamadı.")) }
            do {
                try out.write(contentsOf: metadata)
                try copyRange(source, region.start, before.size - region.start, into: out)   // audio and any trailing tags, unchanged
                try out.synchronize(); try out.close()
            } catch { try? out.close(); throw error }
            if let field = verify(temp, change) { return fail(tr("Yazılan etiket geri okunamadı: ") + field) }
            guard let edited = audioRegion(temp), sameBytes(path, region, temp, edited) else { return fail(tr("Ses verisi değişeceği için dosyaya yazılmadı.")) }
            guard let s1 = streamInfo(path), s1 == streamInfo(temp) else { return fail(tr("STREAMINFO (ses MD5'i) değişeceği için dosyaya yazılmadı.")) }
            // Back up the original tag regions so undo can rebuild the file byte for byte.
            try FileManager.default.createDirectory(atPath: backupFolder, withIntermediateDirectories: true)
            let item = TagHistoryItem(path: path)
            item.originalHash = originalHash; item.backup = String(index)
            let head = (backupFolder as NSString).appendingPathComponent(item.backup + ".head")
            let tail = (backupFolder as NSString).appendingPathComponent(item.backup + ".tail")
            for (target, start, count) in [(head, Int64(0), region.start), (tail, region.end, before.size - region.end)] {
                guard FileManager.default.createFile(atPath: target, contents: nil), let o = FileHandle(forWritingAtPath: target) else { return fail(tr("Yedek yazılamadı.")) }
                do { try copyRange(source, start, count, into: o); try o.synchronize(); try o.close() } catch { try? o.close(); throw error }
            }
            item.audioStart = edited.start; item.audioEnd = edited.end
            item.editedHash = try fileHash(temp)
            guard let now = attributes(path), now.size == before.size, now.modified == before.modified else {
                return fail(tr("Dosya bu sırada başka bir uygulamada değişti; yazılmadı."))
            }
            try replace(path, with: temp, permissions: before.permissions); temp = ""
            return TagWriteOutcome(path: path, written: true, message: "", item: item)
        } catch {
            return fail(error.localizedDescription)
        }
    }

    /// Puts the original file back. The file must still be exactly what Faemyr wrote; the rebuilt file must hash
    /// to the original before it replaces it.
    public static func restore(_ item: TagHistoryItem, backupFolder: String) -> String? {
        let path = item.path
        guard let attrs = attributes(path) else { return tr("Dosya bulunamadı.") }
        var temp = ""
        defer { if !temp.isEmpty { try? FileManager.default.removeItem(atPath: temp) } }
        do {
            if try fileHash(path) != item.editedHash { return tr("Dosya Faemyr'in düzenlemesinden sonra değişmiş; geri alınmadı.") }
            temp = tempBeside(path)
            if item.fullCopy {
                let full = (backupFolder as NSString).appendingPathComponent(item.backup + ".full")
                guard full.fileExists else { return tr("Yedek bulunamadı.") }
                try FileManager.default.copyItem(atPath: full, toPath: temp)
            } else {
                let head = (backupFolder as NSString).appendingPathComponent(item.backup + ".head")
                let tail = (backupFolder as NSString).appendingPathComponent(item.backup + ".tail")
                guard head.fileExists, tail.fileExists else { return tr("Yedek bulunamadı.") }
                guard FileManager.default.createFile(atPath: temp, contents: nil), let out = FileHandle(forWritingAtPath: temp),
                      let current = FileHandle(forReadingAtPath: path), let h = FileHandle(forReadingAtPath: head), let t = FileHandle(forReadingAtPath: tail) else { return tr("Geçici kopya oluşturulamadı.") }
                defer { try? out.close(); try? current.close(); try? h.close(); try? t.close() }
                try copyRange(h, 0, Int64(try h.seekToEnd()), into: out)
                try copyRange(current, item.audioStart, item.audioEnd - item.audioStart, into: out)
                try copyRange(t, 0, Int64(try t.seekToEnd()), into: out)
                try out.synchronize()
            }
            if try fileHash(temp) != item.originalHash { return tr("Yedekten kurulan dosya özgün dosyayla eşleşmedi; geri alınmadı.") }
            try replace(path, with: temp, permissions: attrs.permissions); temp = ""
            return nil
        } catch { return error.localizedDescription }
    }
}
