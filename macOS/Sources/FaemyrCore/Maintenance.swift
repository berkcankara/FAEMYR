import Foundation
import CryptoKit

// Port of ErrorLog.cs, UpdateChecker.cs, DataBackup.cs and DiagnosticsPackage.cs (v0.10.55), adapted to macOS.

// MARK: - Error log

/// A small rotating log of unexpected errors (data/logs/faemyr.log, at most three files of 1 MB). Writes happen on a
/// background queue and never throw: a log that cannot be written must not break a scan or playback.
/// The home folder, the account name and music folders are replaced by placeholders.
public enum ErrorLog {
    public static let maxBytes: Int64 = 1024 * 1024
    public static let keep = 3
    static let queue = DispatchQueue(label: "Faemyr.ErrorLog", qos: .utility)
    nonisolated(unsafe) public static var folderOverride: String?
    nonisolated(unsafe) public static var musicRoots: [String] = []
    public static var folder: String { folderOverride ?? Paths.file("logs") }
    public static var filePath: String { (folder as NSString).appendingPathComponent("faemyr.log") }

    public static func write(_ kind: String, _ error: Error, context: String? = nil) {
        append(kind, (context.map { $0 + "\n" } ?? "") + String(describing: error) + " — " + error.localizedDescription)
    }
    public static func note(_ kind: String, _ message: String) { append(kind, message) }
    /// Waits for pending writes (tests, quitting).
    public static func flush() { queue.sync {} }

    static func append(_ kind: String, _ text: String) {
        let stamp = ISO8601DateFormatter.string(from: Date(), timeZone: .current, formatOptions: [.withInternetDateTime, .withFractionalSeconds])
        let roots = musicRoots, path = filePath, dir = folder
        queue.async {
            let entry = "\(stamp) | \(AppBrand.version) | \(kind)\n\(redact(text, musicFolders: roots))\n\n"
            do {
                try FileManager.default.createDirectory(atPath: dir, withIntermediateDirectories: true)
                rotate(path)
                if let h = FileHandle(forWritingAtPath: path) { defer { try? h.close() }; try h.seekToEnd(); try h.write(contentsOf: Data(entry.utf8)) }
                else { try Data(entry.utf8).write(to: URL(fileURLWithPath: path)) }
            } catch { /* never let logging fail the caller */ }
        }
    }
    static func rotate(_ path: String) {
        guard let size = (try? FileManager.default.attributesOfItem(atPath: path))?[.size] as? Int64, size >= maxBytes else { return }
        func name(_ i: Int) -> String { path + "." + String(i) }
        try? FileManager.default.removeItem(atPath: name(keep - 1))
        if keep > 2 { for i in stride(from: keep - 2, through: 1, by: -1) { try? FileManager.default.moveItem(atPath: name(i), toPath: name(i + 1)) } }
        try? FileManager.default.moveItem(atPath: path, toPath: name(1))
    }
    public static var files: [String] { (0..<keep).map { $0 == 0 ? filePath : filePath + "." + String($0) }.filter { $0.fileExists } }

    /// Inside a music folder nothing but the file type is kept: folder and file names say what someone listens to.
    public static func redact(_ text: String, musicFolders: [String] = []) -> String {
        var out = text
        let folders = musicFolders.map { $0.hasSuffix("/") ? String($0.dropLast()) : $0 }.enumerated().filter { $0.element.count > 3 }.sorted { $0.element.count > $1.element.count }
        for (i, folder) in folders {
            let label = "<music folder \(i + 1)>"
            let pattern = NSRegularExpression.escapedPattern(for: folder) + #"(?:/[^\r\n:|"<>]*?\.([A-Za-z0-9]{2,5})(?=$|[\s:|"<>,;)\]])|/[^\r\n:|"<>]*)?"#
            guard let re = try? NSRegularExpression(pattern: pattern, options: [.caseInsensitive, .anchorsMatchLines]) else { continue }
            let ns = out as NSString; var result = ""; var last = 0
            for m in re.matches(in: out, range: NSRange(location: 0, length: ns.length)) {
                result += ns.substring(with: NSRange(location: last, length: m.range.location - last))
                let rest = ns.substring(with: m.range).dropFirst(folder.count).trimmingCharacters(in: .whitespaces)
                let ext = m.range(at: 1).location != NSNotFound ? "." + ns.substring(with: m.range(at: 1)) : ""
                result += rest.isEmpty ? label : label + "/…" + ext
                last = m.range.location + m.range.length
            }
            out = result + ns.substring(from: last)
        }
        let home = NSHomeDirectory()
        if home.count > 3 { out = out.replacingOccurrences(of: home, with: "~", options: .caseInsensitive) }
        // The account name and every word of the full name ("Ada's AirPods" is a device name too).
        let full = NSFullUserName()
        if full.count >= 3 { out = out.replacingOccurrences(of: full, with: "<user>", options: .caseInsensitive) }
        let words = [NSUserName()] + full.split(whereSeparator: { $0 == " " || $0 == "-" }).map(String.init)
        for word in Set(words) where word.count >= 3 && word != "<user>" {
            guard let re = try? NSRegularExpression(pattern: #"(?<![\p{L}\p{N}])"# + NSRegularExpression.escapedPattern(for: word) + #"(?![\p{L}\p{N}])"#, options: .caseInsensitive) else { continue }
            out = re.stringByReplacingMatches(in: out, range: NSRange(location: 0, length: (out as NSString).length), withTemplate: "<user>")
        }
        return out
    }
}

// MARK: - Update check

public struct UpdateInfo: Sendable, Equatable {
    public let version: String, tag: String, pageURL: String
    public let assetURL: String?, assetName: String?, assetBytes: Int64, sumsURL: String?
    public let prerelease: Bool
    public init(version: String, tag: String, pageURL: String, assetURL: String?, assetName: String?, assetBytes: Int64, sumsURL: String?, prerelease: Bool) {
        self.version = version; self.tag = tag; self.pageURL = pageURL; self.assetURL = assetURL; self.assetName = assetName
        self.assetBytes = assetBytes; self.sumsURL = sumsURL; self.prerelease = prerelease
    }
}

public struct UpdatePreferences: Codable {
    public var autoCheck = true
    public var lastCheck: Date?
    public var latest: String?, skipped: String?
    enum CodingKeys: String, CodingKey { case autoCheck = "AutoCheck", lastCheck = "LastCheck", latest = "Latest", skipped = "Skipped" }
    public init() {}
    public init(from d: Decoder) throws {
        let c = try d.container(keyedBy: CodingKeys.self)
        autoCheck = (try? c.decodeIfPresent(Bool.self, forKey: .autoCheck)) ?? true
        lastCheck = try? c.decodeIfPresent(Date.self, forKey: .lastCheck)
        latest = try? c.decodeIfPresent(String.self, forKey: .latest); skipped = try? c.decodeIfPresent(String.self, forKey: .skipped)
    }
    public static var path: String { Paths.file("update-settings.json") }
    public static func load() -> UpdatePreferences { PlayerJson.read(UpdatePreferences.self, path) ?? UpdatePreferences() }
    public func save() { do { try PlayerJson.write(Self.path, self, pretty: true) } catch { ErrorLog.write("Settings", error) } }
}

/// Asks GitHub for the release list, at most once a day and only when the user allows it. Windows and macOS share one
/// repository, so "latest" may be a Windows-only release: the macOS check walks the list and takes the newest release
/// that has a macOS package and a SHA256SUMS.txt. Nothing about the user, the library or the Mac is sent.
public enum UpdateChecker {
    public static let repository = "berkcankara/FAEMYR"
    public static var listURL: URL { URL(string: "https://api.github.com/repos/\(repository)/releases?per_page=30")! }
    public static var releasesPage: String { "https://github.com/\(repository)/releases" }
    public static let userAgent = "Faemyr-update-check"
    /// Final builds (FaemyrPreview false, from 1.0.0) are offered final releases only, as on Windows; a preview build
    /// would also take pre-releases.
    public static var currentIsPreview: Bool { (Bundle.main.object(forInfoDictionaryKey: "FaemyrPreview") as? Bool) ?? false }
    /// A tag such as "macos-v1.0.1-beta" or "-rc.1" is a pre-release even when the GitHub flag was left unticked.
    public static func preReleaseTag(_ tag: String) -> Bool {
        tag.range(of: #"\d+\.\d+(\.\d+)?[-.+]?(alpha|beta|rc|preview|pre|dev)"#, options: [.regularExpression, .caseInsensitive]) != nil
    }
    public static var architecture: String {
        #if arch(arm64)
        return "arm64"
        #else
        return "x86_64"
        #endif
    }
    public typealias Transport = @Sendable (URLRequest) async throws -> (Data, Int)
    public static let urlSessionTransport: Transport = { request in
        let config = URLSessionConfiguration.ephemeral; config.timeoutIntervalForRequest = 15; config.httpCookieStorage = nil; config.urlCache = nil
        let (data, response) = try await URLSession(configuration: config).data(for: request)
        return (data, (response as? HTTPURLResponse)?.statusCode ?? 0)
    }

    /// "v0.10.55", "macos-v0.10.54-preview", "0.10" → comparable [major, minor, patch].
    public static func parse(_ tag: String?) -> [Int]? {
        guard let tag, let r = tag.range(of: #"\d+\.\d+(\.\d+)?"#, options: .regularExpression) else { return nil }
        var parts = tag[r].split(separator: ".").compactMap { Int($0) }
        while parts.count < 3 { parts.append(0) }
        return Array(parts.prefix(3))
    }
    public static func isNewer(_ a: [Int], than b: [Int]) -> Bool { a.lexicographicallyPrecedes(b) == false && a != b }
    /// The version the title-bar badge offers, or nil to hide it: only a release newer than this build that the
    /// user has not skipped. Final builds only ever store final releases (check() skips pre-releases); a version
    /// that still names one ("1.0.2-beta") is ignored as well, so the badge appears only for a newer final release.
    public static func badgeVersion(found: String?, stored: String?, skipped: String?, current: String = AppBrand.version, allowPrerelease: Bool = currentIsPreview) -> String? {
        guard let v = found ?? stored, v != skipped, allowPrerelease || !preReleaseTag(v),
              let a = parse(v), let b = parse(current), isNewer(a, than: b) else { return nil }
        return v
    }
    static func ownDownload(_ url: String) -> Bool {
        url.lowercased().hasPrefix("https://github.com/" + repository.split(separator: "/")[0].lowercased() + "/")
    }

    /// Picks the update from a /releases response. Nil when nothing newer exists for this Mac.
    public static func choose(_ data: Data, current: String, allowPrerelease: Bool, arch: String = architecture) throws -> UpdateInfo? {
        guard let list = try JSONSerialization.jsonObject(with: data) as? [[String: Any]] else { throw MetadataError.message(tr("GitHub'dan anlaşılamayan bir yanıt geldi.")) }
        guard let now = parse(current) else { return nil }
        var best: (version: [Int], info: UpdateInfo)?
        for r in list {
            if r["draft"] as? Bool == true { continue }
            let tag = r["tag_name"] as? String ?? ""
            let pre = r["prerelease"] as? Bool == true || preReleaseTag(tag)
            if pre && !allowPrerelease { continue }
            guard let v = parse(tag), isNewer(v, than: now) else { continue }
            var asset: (String, String, Int64, Int)?; var sums: String?
            for a in r["assets"] as? [[String: Any]] ?? [] {
                let name = a["name"] as? String ?? "", link = a["browser_download_url"] as? String ?? ""
                guard ownDownload(link) else { continue }
                let lower = name.lowercased()
                if lower == "sha256sums.txt" { sums = link; continue }
                guard lower.contains("-macos-"), lower.hasSuffix(".zip") || lower.hasSuffix(".dmg") else { continue }
                // Prefer this Mac's architecture, then a universal package.
                let rank = lower.contains("-" + arch.lowercased() + "-") ? 0 : lower.contains("universal") ? 1 : 2
                if rank == 2 { continue }
                if asset == nil || rank < asset!.3 { asset = (link, name, (a["size"] as? NSNumber)?.int64Value ?? 0, rank) }
            }
            guard let asset, let sums else { continue }
            let info = UpdateInfo(version: v.map(String.init).joined(separator: "."), tag: tag, pageURL: (r["html_url"] as? String).flatMap { ownDownload($0) ? $0 : nil } ?? releasesPage,
                                  assetURL: asset.0, assetName: asset.1, assetBytes: asset.2, sumsURL: sums, prerelease: pre)
            if best == nil || isNewer(v, than: best!.version) { best = (v, info) }
        }
        return best?.info
    }

    public static func check(transport: Transport = urlSessionTransport, current: String = AppBrand.version, allowPrerelease: Bool = currentIsPreview) async throws -> UpdateInfo? {
        var request = URLRequest(url: listURL)
        request.setValue(userAgent, forHTTPHeaderField: "User-Agent"); request.setValue("application/vnd.github+json", forHTTPHeaderField: "Accept")
        let (data, code) = try await transport(request)
        guard (200..<300).contains(code) else { throw MetadataError.message(trn("GitHub yanıt vermedi ({0}).", code)) }
        return try choose(data, current: current, allowPrerelease: allowPrerelease)
    }

    public static func expectedHash(_ sums: String, for name: String) -> String? {
        for line in sums.split(whereSeparator: \.isNewline) {
            let parts = line.trimmingCharacters(in: .whitespaces).split(separator: " ", maxSplits: 1, omittingEmptySubsequences: true)
            guard parts.count == 2 else { continue }
            let file = parts[1].trimmingCharacters(in: .whitespaces).trimmingCharacters(in: CharacterSet(charactersIn: "*"))
            if file.caseInsensitiveCompare(name) == .orderedSame, parts[0].count == 64 { return parts[0].lowercased() }
        }
        return nil
    }

    /// Streams a download into a file and returns the HTTP status. `progress` gets 0…1 when the size is known.
    public typealias FileTransport = @Sendable (URLRequest, URL, @escaping @Sendable (Double) -> Void) async throws -> Int
    public static let urlSessionFileTransport: FileTransport = { request, target, progress in
        let config = URLSessionConfiguration.ephemeral; config.timeoutIntervalForRequest = 60; config.httpCookieStorage = nil; config.urlCache = nil
        let (bytes, response) = try await URLSession(configuration: config).bytes(for: request)
        let code = (response as? HTTPURLResponse)?.statusCode ?? 0
        guard (200..<300).contains(code) else { return code }
        FileManager.default.createFile(atPath: target.path, contents: nil, attributes: [.posixPermissions: 0o600])
        let out = try FileHandle(forWritingTo: target)
        defer { try? out.close() }
        let total = response.expectedContentLength
        var buffer = Data(); buffer.reserveCapacity(1 << 16); var done: Int64 = 0, reported = -1
        for try await byte in bytes {
            buffer.append(byte)
            if buffer.count >= 1 << 16 {
                try out.write(contentsOf: buffer); done += Int64(buffer.count); buffer.removeAll(keepingCapacity: true)
                if total > 0 { let p = Int(Double(done) / Double(total) * 100); if p != reported { reported = p; progress(Double(done) / Double(total)) } }
            }
        }
        if !buffer.isEmpty { try out.write(contentsOf: buffer) }
        progress(1)
        return code
    }
    /// A FileTransport over an in-memory Transport (tests, small files).
    public static func fileTransport(_ t: @escaping Transport) -> FileTransport {
        { request, target, progress in
            let (d, code) = try await t(request)
            if (200..<300).contains(code) { try d.write(to: target); progress(1) }
            return code
        }
    }

    /// Downloads the package to `destination`, checks it against SHA256SUMS.txt from the same release and only then
    /// gives it its real name; a file that does not match is deleted. Nothing is opened or installed.
    /// `files` streams the package itself (the app passes urlSessionFileTransport); nil fetches it through `transport`.
    public static func download(_ u: UpdateInfo, to destination: String, transport: @escaping Transport = urlSessionTransport, files: FileTransport? = nil,
                                progress: @escaping @Sendable (Double) -> Void = { _ in }) async throws -> String {
        guard let url = u.assetURL, let name = u.assetName, let sumsURL = u.sumsURL, ownDownload(url), ownDownload(sumsURL),
              !name.contains("/"), !name.hasPrefix("."), !name.isEmpty else { throw MetadataError.message(tr("Bu sürümde sağlama toplamıyla birlikte bir macOS paketi yok.")) }
        func request(_ s: String) -> URLRequest { var r = URLRequest(url: URL(string: s)!); r.setValue(userAgent, forHTTPHeaderField: "User-Agent"); r.timeoutInterval = 600; return r }
        let (sums, sumsCode) = try await transport(request(sumsURL))
        guard (200..<300).contains(sumsCode) else { throw MetadataError.message(trn("İndirme başarısız ({0}).", sumsCode)) }
        guard let expected = expectedHash(String(decoding: sums, as: UTF8.self), for: name) else {
            throw MetadataError.message(tr("Paket SHA256SUMS.txt içinde listelenmiyor; indirilmedi."))
        }
        try FileManager.default.createDirectory(atPath: destination, withIntermediateDirectories: true)
        let part = URL(fileURLWithPath: (destination as NSString).appendingPathComponent(".\(name).\(UUID().uuidString.prefix(8)).part"))
        defer { try? FileManager.default.removeItem(at: part) }
        let code = try await (files ?? fileTransport(transport))(request(url), part, progress)
        guard (200..<300).contains(code) else { throw MetadataError.message(trn("İndirme başarısız ({0}).", code)) }
        guard try sha256(file: part.path) == expected else { throw MetadataError.message(tr("İndirilen paket yayımlanan sağlama toplamıyla eşleşmedi; silindi.")) }
        var target = (destination as NSString).appendingPathComponent(name)
        if target.fileExists { target = (destination as NSString).appendingPathComponent((name as NSString).deletingPathExtension + "-" + String(UUID().uuidString.prefix(4)) + "." + (name as NSString).pathExtension) }
        try FileManager.default.moveItem(at: part, to: URL(fileURLWithPath: target))
        return target
    }

    public static func sha256(file path: String) throws -> String {
        guard let h = FileHandle(forReadingAtPath: path) else { throw CocoaError(.fileReadNoSuchFile) }
        defer { try? h.close() }
        var hasher = SHA256()
        while let chunk = try h.read(upToCount: 1 << 20), !chunk.isEmpty { hasher.update(data: chunk) }
        return hasher.finalize().map { String(format: "%02x", $0) }.joined()
    }
}

// MARK: - Backups

public struct BackupInfo: Identifiable, Sendable {
    public var id: String { path }
    public let path: String, created: Date, version: String, reason: String, bytes: Int64
    /// Made by the Windows app: only path-free files are restored from it (see DataBackup.portableFiles).
    public var fromWindows = false
    public init(path: String, created: Date, version: String, reason: String, bytes: Int64, fromWindows: Bool = false) {
        self.path = path; self.created = created; self.version = version; self.reason = reason; self.bytes = bytes; self.fromWindows = fromWindows
    }
}

/// Daily compressed copies of what cannot be rebuilt from the music files: the library database (ratings, play counts),
/// favourites, playlists, listening history and log, the queue, tag edits, scrobble settings and all settings.
/// Artwork, lyrics, waveforms and other caches are left out. The ListenBrainz token is in the Keychain, never in a file.
public enum DataBackup {
    public static let keep = 7
    public static func folder(_ data: String = Paths.data) -> String { (data as NSString).appendingPathComponent("backups") }
    static func marker(_ data: String) -> String { (data as NSString).appendingPathComponent("restore-pending.json") }
    static let lock = NSLock()

    /// Plain top-level data files only (.json, .jsonl, .db).
    static func personalFiles(_ data: String) -> [String] {
        ((try? FileManager.default.contentsOfDirectory(atPath: data)) ?? []).filter { n in
            ["json", "jsonl", "db"].contains(n.pathExtLower) && n != "restore-pending.json" && !n.hasPrefix(".")
        }.sorted().map { (data as NSString).appendingPathComponent($0) }
    }

    struct Manifest: Codable {
        var app: String? = AppBrand.name
        var platform: String? = "macOS"
        var created: Date; var version: String?; var reason: String?; var files: [String] = []
        enum CodingKeys: String, CodingKey { case app = "App", platform = "Platform", created = "Created", version = "Version", reason = "Reason", files = "Files" }
        /// Windows manifests carry neither App nor Platform.
        var fromWindows: Bool { platform.map { $0 != "macOS" } ?? (app == nil) }
    }

    /// Files of a Windows backup that hold no file paths, device ids or Windows versions and so mean the same on a
    /// Mac. The library database, session, queue, playlists, favourites (track paths), play history and tag edits
    /// are keyed by Windows paths (D:\Music\…) and are skipped; so are audio-settings.json (a Windows device id)
    /// and update-settings.json (Windows release numbers).
    public static let portableFiles: Set<String> = ["appearance.json", "theme.json", "language.json", "interface-settings.json", "player-settings.json",
        "playback-settings.json", "equalizer.json", "lyrics-settings.json", "visualizer.json", "artist-photo-settings.json", "album-sort.json",
        "panel-settings.json", "signal-display.json", "desktop-player.json", "tag-editing.json", "scrobble-settings.json", "listening-log.jsonl"]

    /// Behaviour keys taken from a Windows file whose other fields are account state. Windows encrypts the
    /// ListenBrainz token and the Last.fm session with DPAPI (useless here), and its user names describe the Windows
    /// connection: only these keys are merged into the Mac's own file, whose account fields stay as they are.
    static let portableKeys: [String: Set<String>] = ["scrobble-settings.json": ["NowPlaying"]]

    static func mergePortable(_ name: String, windows: Data, mac: Data?) -> Data? {
        guard let keys = portableKeys[name.lowercased()] else { return windows }
        guard let incoming = try? JSONSerialization.jsonObject(with: windows) as? [String: Any] else { return nil }
        var merged = mac.flatMap { try? JSONSerialization.jsonObject(with: $0) as? [String: Any] } ?? [:]
        for key in keys { if let v = incoming[key] { merged[key] = v } }
        return try? JSONSerialization.data(withJSONObject: merged, options: [.prettyPrinted, .sortedKeys])
    }

    /// What a restore of `path` would put in place, after validation.
    public static func restorePlan(_ path: String) throws -> (fromWindows: Bool, restored: [String], skipped: [String]) {
        let m = try validateBackup(path)
        let files = m.files.filter { $0 != "manifest.json" }
        guard m.fromWindows else { return (false, files, []) }
        return (true, files.filter { portableFiles.contains($0.lowercased()) }, files.filter { !portableFiles.contains($0.lowercased()) })
    }

    /// A restore never trusts the archive: the central directory is read here (not by an extractor) and the whole
    /// backup is refused if any entry is not a plain top-level data file named in its own manifest.
    public static let maxRestoreBytes: Int64 = 2 * 1024 * 1024 * 1024
    public struct ZipEntry: Sendable { public let name: String; public let size: Int64; public let mode: UInt32; public let unix: Bool }

    public static func zipEntries(_ path: String, maxEntries: Int = 256, invalid: String = "Bu dosya geçerli bir Faemyr yedeği değil.") throws -> [ZipEntry] {
        func bad(_ why: String) -> Error { MetadataError.message(tr(invalid) + " (" + why + ")") }
        guard let h = FileHandle(forReadingAtPath: path) else { throw bad("unreadable") }
        defer { try? h.close() }
        let length = try h.seekToEnd()
        guard length >= 22 else { throw bad("too short") }
        let tailLength = min(length, 22 + 65535)
        try h.seek(toOffset: length - tailLength)
        let tail = [UInt8](h.readData(ofLength: Int(tailLength)))
        func u16(_ b: [UInt8], _ i: Int) -> Int { Int(b[i]) | Int(b[i + 1]) << 8 }
        func u32(_ b: [UInt8], _ i: Int) -> Int64 { Int64(b[i]) | Int64(b[i + 1]) << 8 | Int64(b[i + 2]) << 16 | Int64(b[i + 3]) << 24 }
        guard let eocd = stride(from: tail.count - 22, through: 0, by: -1).first(where: { tail[$0] == 0x50 && tail[$0 + 1] == 0x4b && tail[$0 + 2] == 5 && tail[$0 + 3] == 6 }) else { throw bad("no directory") }
        let count = u16(tail, eocd + 10), size = u32(tail, eocd + 12), offset = u32(tail, eocd + 16)
        guard count != 0xFFFF, size != 0xFFFF_FFFF, offset != 0xFFFF_FFFF, offset + size <= length, count <= maxEntries else { throw bad("unsupported directory") }
        try h.seek(toOffset: UInt64(offset))
        let cd = [UInt8](h.readData(ofLength: Int(size)))
        guard cd.count == Int(size) else { throw bad("truncated") }
        var entries: [ZipEntry] = []; var i = 0
        for _ in 0..<count {
            guard i + 46 <= cd.count, cd[i] == 0x50, cd[i + 1] == 0x4b, cd[i + 2] == 1, cd[i + 3] == 2 else { throw bad("broken directory") }
            let host = cd[i + 5], compressed = u32(cd, i + 20), plain = u32(cd, i + 24)
            let nameLength = u16(cd, i + 28), extra = u16(cd, i + 30), comment = u16(cd, i + 32)
            let attributes = UInt32(truncatingIfNeeded: u32(cd, i + 38))
            guard compressed != 0xFFFF_FFFF, plain != 0xFFFF_FFFF, i + 46 + nameLength <= cd.count else { throw bad("unsupported entry") }
            let name = String(decoding: cd[(i + 46)..<(i + 46 + nameLength)], as: UTF8.self)
            entries.append(ZipEntry(name: name, size: plain, mode: attributes >> 16, unix: host == 3))
            i += 46 + nameLength + extra + comment
        }
        return entries
    }

    /// Checks a backup before anything is extracted or written. Returns its manifest.
    static func validateBackup(_ path: String) throws -> Manifest {
        func bad(_ why: String) -> Error { MetadataError.message(tr("Bu dosya geçerli bir Faemyr yedeği değil.") + " (" + why + ")") }
        let entries = try zipEntries(path)
        var total: Int64 = 0; var seen = Set<String>()
        for e in entries {
            let n = e.name
            if n.isEmpty || n.hasPrefix("/") || n.contains("\\") || n.contains("/") || n == "." || n == ".." || n.hasPrefix(".") || n.contains("\0") { throw bad("unsafe name: " + n) }
            if n.split(separator: ":").count > 1 { throw bad("unsafe name: " + n) }
            if e.unix && (e.mode & 0o170000) != 0 && (e.mode & 0o170000) != 0o100000 { throw bad("not a plain file: " + n) }
            if !seen.insert(n.lowercased()).inserted { throw bad("duplicate entry: " + n) }
            total += e.size
            if e.size > maxRestoreBytes || total > maxRestoreBytes { throw bad("too large") }
        }
        guard seen.contains("manifest.json") else { throw bad("no manifest") }
        guard let raw = try? tool("/usr/bin/unzip", ["-p", path, "manifest.json"]), raw.count < 1_000_000,
              let manifest = try? PlayerJson.decoder.decode(Manifest.self, from: raw) else { throw bad("unreadable manifest") }
        // Windows backups (same files) carry no App field but use the same file name pattern.
        let named = (path as NSString).lastPathComponent.lowercased().hasPrefix("faemyr-backup-")
        guard manifest.app == AppBrand.name || (manifest.app == nil && named), !(manifest.version ?? "").isEmpty, !manifest.files.isEmpty else { throw bad("not a Faemyr manifest") }
        let allowed = Set(manifest.files.filter { ["json", "jsonl", "db"].contains($0.pathExtLower) && !$0.contains("/") && !$0.hasPrefix(".") && $0 != "restore-pending.json" }.map { $0.lowercased() })
        for n in seen where n != "manifest.json" && !allowed.contains(n) { throw bad("unexpected entry: " + n) }
        return manifest
    }
    static func tool(_ path: String, _ args: [String]) throws -> Data {
        let p = Process(); p.executableURL = URL(fileURLWithPath: path); p.arguments = args
        let out = Pipe(); p.standardOutput = out; p.standardError = Pipe()
        try p.run()
        let data = out.fileHandleForReading.readDataToEndOfFile()
        p.waitUntilExit()
        guard p.terminationStatus == 0 else { throw MetadataError.message((path as NSString).lastPathComponent + " failed (\(p.terminationStatus))") }
        return data
    }
    static func manifest(_ zip: String) -> Manifest? {
        guard let data = try? tool("/usr/bin/unzip", ["-p", zip, "manifest.json"]) else { return nil }
        return try? PlayerJson.decoder.decode(Manifest.self, from: data)
    }

    public static func list(_ data: String = Paths.data) -> [BackupInfo] {
        let dir = folder(data)
        let names = ((try? FileManager.default.contentsOfDirectory(atPath: dir)) ?? []).filter { $0.hasPrefix("faemyr-backup-") && $0.hasSuffix(".zip") }
        return names.compactMap { n -> BackupInfo? in
            let p = (dir as NSString).appendingPathComponent(n)
            guard let m = manifest(p) else { return nil }
            let size = ((try? FileManager.default.attributesOfItem(atPath: p))?[.size] as? Int64) ?? 0
            return BackupInfo(path: p, created: m.created, version: m.version ?? "", reason: m.reason ?? "", bytes: size, fromWindows: m.fromWindows)
        }.sorted { $0.created > $1.created }
    }

    /// Due once a day, and when the app version changed since the last one.
    public static func due(_ now: Date = Date(), data: String = Paths.data) -> Bool {
        guard let newest = list(data).first else { return true }
        return now.timeIntervalSince(newest.created) > 20 * 3600 || newest.version != AppBrand.version
    }

    /// Runs on the caller's thread: call it from a background task. Returns the new file, or nil with nothing to save.
    @discardableResult public static func create(_ reason: String, data: String = Paths.data, now: Date = Date()) throws -> String? {
        lock.lock(); defer { lock.unlock() }
        let files = personalFiles(data); if files.isEmpty { return nil }
        let dir = folder(data)
        try FileManager.default.createDirectory(atPath: dir, withIntermediateDirectories: true)
        let stage = (dir as NSString).appendingPathComponent(".stage-" + UUID().uuidString)
        defer { try? FileManager.default.removeItem(atPath: stage) }
        try FileManager.default.createDirectory(atPath: stage, withIntermediateDirectories: true)
        var manifest = Manifest(created: now, version: AppBrand.version, reason: reason)
        for f in files {
            let name = (f as NSString).lastPathComponent, target = (stage as NSString).appendingPathComponent(name)
            do {
                // The database may be in use: take a consistent snapshot through SQLite.
                if name.pathExtLower == "db" { try LibraryStore.snapshot(f, to: target) } else { try FileManager.default.copyItem(atPath: f, toPath: target) }
                manifest.files.append(name)
            } catch { ErrorLog.write("Backup", error, context: name) }   // a file being rewritten this instant is skipped
        }
        try PlayerJson.encoder.encode(manifest).write(to: URL(fileURLWithPath: (stage as NSString).appendingPathComponent("manifest.json")))
        let f = DateFormatter(); f.locale = Locale(identifier: "en_US_POSIX"); f.dateFormat = "yyyyMMdd-HHmmss"
        let target = (dir as NSString).appendingPathComponent("faemyr-backup-\(f.string(from: now))-v\(AppBrand.version).zip")
        let temp = target + ".tmp"
        defer { try? FileManager.default.removeItem(atPath: temp) }
        let names = try FileManager.default.contentsOfDirectory(atPath: stage)
        let p = Process(); p.executableURL = URL(fileURLWithPath: "/usr/bin/zip"); p.currentDirectoryURL = URL(fileURLWithPath: stage)
        p.arguments = ["-q", "-X", "-9", temp] + names; p.standardOutput = Pipe(); p.standardError = Pipe()
        try p.run(); p.waitUntilExit()
        guard p.terminationStatus == 0 else { throw MetadataError.message("zip failed (\(p.terminationStatus))") }
        try? FileManager.default.removeItem(atPath: target)
        try FileManager.default.moveItem(atPath: temp, toPath: target)
        prune(data)
        return target
    }
    static func prune(_ data: String) { for old in list(data).dropFirst(keep) { try? FileManager.default.removeItem(atPath: old.path) } }

    /// Restoring replaces files the running app holds open, so it happens at the next start, before anything loads.
    public static func scheduleRestore(_ backup: String, data: String = Paths.data) throws {
        guard backup.fileExists else { throw MetadataError.message(tr("Yedek bulunamadı.")) }
        _ = try validateBackup(backup)
        try JSONSerialization.data(withJSONObject: ["Backup": backup]).write(to: URL(fileURLWithPath: marker(data)), options: .atomic)
    }
    public static func restorePending(_ data: String = Paths.data) -> Bool { marker(data).fileExists }
    public static func cancelRestore(_ data: String = Paths.data) { try? FileManager.default.removeItem(atPath: marker(data)) }

    /// The second look, at what an extractor actually wrote into `stage`: only plain top-level files named in the
    /// manifest, each with a single link and resolving inside the folder. Anything else (a link, a folder, a pipe,
    /// a hard link to a file elsewhere, an unlisted name) refuses the whole restore. Only reads. Returns the
    /// files to put in place (manifest.json excluded).
    public static func checkExtracted(_ stage: String, allowed listed: [String]) throws -> [String] {
        let base = URL(fileURLWithPath: stage).resolvingSymlinksInPath().path + "/"
        let allowed = Set(listed.map { $0.lowercased() } + ["manifest.json"])
        var files: [String] = []
        guard let walk = FileManager.default.enumerator(atPath: stage) else { throw MetadataError.message("restore folder") }
        for case let relative as String in walk {
            let full = (stage as NSString).appendingPathComponent(relative)
            let attributes = try FileManager.default.attributesOfItem(atPath: full)
            guard relative == (relative as NSString).lastPathComponent, attributes[.type] as? FileAttributeType == .typeRegular,
                  (attributes[.referenceCount] as? Int ?? 1) == 1,
                  URL(fileURLWithPath: full).resolvingSymlinksInPath().path.hasPrefix(base), allowed.contains(relative.lowercased()) else {
                throw MetadataError.message(tr("Bu dosya geçerli bir Faemyr yedeği değil.") + " (" + relative + ")")
            }
            if relative != "manifest.json" { files.append(relative) }
        }
        return files
    }

    /// At startup: back up the current state first, then put the chosen backup's files in place. Files the backup
    /// does not contain are left as they are. Returns the restored backup.
    @discardableResult public static func applyPendingRestore(_ data: String = Paths.data) -> String? {
        let m = marker(data)
        guard let raw = FileManager.default.contents(atPath: m) else { return nil }
        try? FileManager.default.removeItem(atPath: m)
        guard let backup = (try? JSONSerialization.jsonObject(with: raw) as? [String: Any])?["Backup"] as? String, backup.fileExists else { return nil }
        let stage = NSTemporaryDirectory() + "faemyr-restore-" + UUID().uuidString
        defer { try? FileManager.default.removeItem(atPath: stage) }
        do {
            // 1. The archive is checked entry by entry before anything is extracted (zip-slip, links, size, manifest).
            let manifest = try validateBackup(backup)
            // 2. Extract into a fresh private folder (also before the safety copy, whose pruning could remove the
            //    chosen backup) and check again what actually landed there.
            try FileManager.default.createDirectory(atPath: stage, withIntermediateDirectories: false, attributes: [.posixPermissions: 0o700])
            _ = try tool("/usr/bin/ditto", ["-x", "-k", "--norsrc", "--noextattr", backup, stage])
            let files = try checkExtracted(stage, allowed: manifest.files).filter { !manifest.fromWindows || portableFiles.contains($0.lowercased()) }
            // 3. Only now: back up the current state, then put the files in place.
            try create("before-restore", data: data)
            for name in files {
                let source = (stage as NSString).appendingPathComponent(name)
                let destination = (data as NSString).appendingPathComponent(name)
                if manifest.fromWindows, portableKeys[name.lowercased()] != nil {
                    guard let raw = FileManager.default.contents(atPath: source),
                          let merged = mergePortable(name, windows: raw, mac: FileManager.default.contents(atPath: destination)) else { continue }
                    try merged.write(to: URL(fileURLWithPath: source))
                }
                _ = try FileManager.default.replaceItemAt(URL(fileURLWithPath: destination), withItemAt: URL(fileURLWithPath: source))
                    ?? { try FileManager.default.moveItem(atPath: source, toPath: destination); return nil }()
                for side in ["-wal", "-shm"] { try? FileManager.default.removeItem(atPath: destination + side) }
            }
            ErrorLog.note("Restore", "Restored " + (backup as NSString).lastPathComponent)
            return backup
        } catch { ErrorLog.write("Restore", error, context: (backup as NSString).lastPathComponent); return nil }
    }
}

// MARK: - Diagnostics

/// A ZIP the user can attach to a bug report. It holds what helps to find a problem and nothing personal: no library
/// database, favourites, playlists, listening history, lyrics, artwork, tokens or account names; music folders and
/// the home folder are replaced by placeholders in every text. Nothing is uploaded.
public enum DiagnosticsPackage {
    public struct Context: Sendable {
        public var library: [Track], roots: [String], signal: String, device: String, devices: [String], system: [String]
        public init(library: [Track], roots: [String], signal: String, device: String, devices: [String], system: [String]) {
            self.library = library; self.roots = roots; self.signal = signal; self.device = device; self.devices = devices; self.system = system
        }
    }
    /// Settings that describe behaviour, not the user's music or accounts.
    public static let settingsFiles = ["interface-settings.json", "player-settings.json", "playback-settings.json", "audio-settings.json", "equalizer.json", "appearance.json",
                                       "theme.json", "language.json", "lyrics-settings.json", "desktop-player.json", "signal-display.json", "visualizer.json",
                                       "artist-photo-settings.json", "album-sort.json", "update-settings.json", "panel-settings.json", "tag-editing.json"]
    public static let contents = ["README.txt", "system.txt", "audio.txt", "library.txt", "settings/…", "logs/…"]

    public static func readme() -> String {
        """
        Faemyr diagnostics · \(AppBrand.version) (macOS) · \(ISO8601DateFormatter().string(from: Date()))

        Included: macOS and display details, audio devices and the current signal path,
        a statistical summary of the library (counts by format only), behaviour settings,
        and the error logs. Music folders and the home folder are written as
        <music folder N> and ~.

        Not included: the library database, file and track names, favourites, ratings,
        playlists, listening history, the queue, tag edits, lyrics, artwork, music,
        account names or tokens.
        """
    }
    public static func libraryReport(_ c: Context, data: String = Paths.data) -> String {
        let t = c.library
        var b = "Tracks: \(t.count) · albums: \(Set(t.map(\.albumKey)).count) · music folders: \(c.roots.count) · CUE tracks: \(t.filter(\.isCue).count) · DSD: \(t.filter { $0.dsdRate > 0 }.count)\n"
        func group(_ title: String, _ key: (Track) -> String) {
            b += "\n\(title):\n"
            for (k, n) in Dictionary(grouping: t, by: key).map({ ($0.key, $0.value.count) }).sorted(by: { $0.1 > $1.1 }).prefix(12) { b += "  \(k): \(n)\n" }
        }
        group("Codec") { $0.codec.isEmpty ? "?" : $0.codec }
        group("Sample rate") { $0.sampleRate > 0 ? String(format: "%g kHz", Double($0.sampleRate) / 1000) : "?" }
        group("Bit depth") { $0.bits > 0 ? "\($0.bits) bit" : "?" }
        group("Channels") { String($0.channels) }
        func size(_ dir: String) -> Double {
            guard let e = FileManager.default.enumerator(atPath: dir) else { return 0 }
            var total: Int64 = 0
            for case let f as String in e { total += ((try? FileManager.default.attributesOfItem(atPath: (dir as NSString).appendingPathComponent(f)))?[.size] as? Int64) ?? 0 }
            return Double(total) / 1_048_576
        }
        b += "\n" + String(format: "Database: %.1f MB\n", (((try? FileManager.default.attributesOfItem(atPath: (data as NSString).appendingPathComponent("library.db")))?[.size] as? Int64).map(Double.init) ?? 0) / 1_048_576)
        for cache in ["covers", "waveforms", "lyrics", "artist-photos", "artist-biographies", "tag-covers", "backups"] { b += String(format: "%@: %.1f MB\n", cache, size((data as NSString).appendingPathComponent(cache))) }
        return b
    }
    static func tail(_ path: String, _ bytes: Int) -> String {
        guard let h = FileHandle(forReadingAtPath: path) else { return "" }
        defer { try? h.close() }
        let end = (try? h.seekToEnd()) ?? 0
        try? h.seek(toOffset: end > UInt64(bytes) ? end - UInt64(bytes) : 0)
        return String(decoding: h.readDataToEndOfFile(), as: UTF8.self)
    }

    public static func create(_ target: String, _ c: Context, data: String = Paths.data) throws {
        let stage = NSTemporaryDirectory() + "faemyr-diagnostics-" + UUID().uuidString
        defer { try? FileManager.default.removeItem(atPath: stage) }
        let root = (stage as NSString).appendingPathComponent("Faemyr-diagnostics")
        try FileManager.default.createDirectory(atPath: root + "/settings", withIntermediateDirectories: true)
        try FileManager.default.createDirectory(atPath: root + "/logs", withIntermediateDirectories: true)
        func text(_ name: String, _ body: String) throws { try ErrorLog.redact(body, musicFolders: c.roots).write(toFile: (root as NSString).appendingPathComponent(name), atomically: true, encoding: .utf8) }
        try text("README.txt", readme())
        try text("system.txt", c.system.joined(separator: "\n") + "\n")
        try text("audio.txt", "Current device: \(c.device)\n\nSignal path:\n\(c.signal)\n\nOutput devices (no device is opened):\n" + c.devices.map { "- " + $0 }.joined(separator: "\n") + "\n")
        try text("library.txt", libraryReport(c, data: data))
        for name in settingsFiles {
            let p = (data as NSString).appendingPathComponent(name)
            if let d = FileManager.default.contents(atPath: p) { try text("settings/" + name, String(decoding: d, as: UTF8.self)) }
        }
        ErrorLog.flush()
        for log in ErrorLog.files + [(data as NSString).appendingPathComponent("scan-errors.txt")] where log.fileExists {
            try text("logs/" + (log as NSString).lastPathComponent, tail(log, 512 * 1024))
        }
        let temp = target + ".tmp"
        defer { try? FileManager.default.removeItem(atPath: temp) }
        _ = try DataBackup.tool("/usr/bin/ditto", ["-c", "-k", "--keepParent", "--norsrc", "--noextattr", root, temp])
        try? FileManager.default.removeItem(atPath: target)
        try FileManager.default.moveItem(atPath: temp, toPath: target)
    }
}
