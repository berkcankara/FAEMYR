import Foundation
import CryptoKit

/// Mirrors `Paths` in the Windows source. Data lives in Application Support on macOS;
/// FAEMYR_DATA_DIRECTORY / LYRA_DATA_DIRECTORY isolate it, exactly as on Windows.
public enum Paths {
    public static let appName = "Faemyr"
    public static var data: String {
        let env = ProcessInfo.processInfo.environment
        if let isolated = env["FAEMYR_DATA_DIRECTORY"] ?? env["LYRA_DATA_DIRECTORY"], !isolated.isEmpty {
            return (isolated as NSString).standardizingPath
        }
        let base = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask).first!
        return base.appendingPathComponent(appName).path
    }
    public static func file(_ name: String) -> String { (data as NSString).appendingPathComponent(name) }
    public static func hash(_ value: String) -> String {
        SHA256.hash(data: Data(value.utf8)).map { String(format: "%02X", $0) }.joined()
    }
    public static var resources: Bundle { Bundle.module }
    public static func resource(_ name: String, _ ext: String, subdirectory: String? = nil) -> URL? {
        let sub = subdirectory.map { "Resources/" + $0 } ?? "Resources"
        // Build the path directly: Bundle's lookup treats "en" as a language and can return
        // "en-macos.json" when asked for "en.json".
        for base in [Bundle.module.bundleURL, Bundle.module.bundleURL.appendingPathComponent("Contents/Resources")] {
            let url = base.appendingPathComponent(sub).appendingPathComponent(name + "." + ext)
            if FileManager.default.fileExists(atPath: url.path) { return url }
        }
        return Bundle.module.url(forResource: name, withExtension: ext, subdirectory: sub)
    }
}

/// Offline switches used by the Windows tests (FAEMYR_LYRICS_OFFLINE=1 etc.).
public enum AppBrand {
    public static let name = "Faemyr"
    public static var version: String { Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "0.10.54" }
    public static func offline(_ feature: String) -> Bool {
        let env = ProcessInfo.processInfo.environment
        return (env["FAEMYR_\(feature)_OFFLINE"] ?? env["LYRA_\(feature)_OFFLINE"]) == "1"
    }
}

/// .NET DateTime ticks so library.db rows stay interchangeable with the Windows build.
public enum Ticks {
    static let unixOffset: Int64 = 621_355_968_000_000_000
    public static func from(_ date: Date) -> Int64 { Int64(date.timeIntervalSince1970 * 10_000_000) + unixOffset }
    public static func date(_ ticks: Int64) -> Date { Date(timeIntervalSince1970: Double(ticks - unixOffset) / 10_000_000) }
    public static func modified(_ path: String) -> Int64 {
        guard let attrs = try? FileManager.default.attributesOfItem(atPath: path), let date = attrs[.modificationDate] as? Date else { return 0 }
        return from(date)
    }
}

public enum PlayerJson {
    public static let encoder: JSONEncoder = { let e = JSONEncoder(); e.dateEncodingStrategy = .custom(encodeDate); return e }()
    public static let pretty: JSONEncoder = { let e = JSONEncoder(); e.outputFormatting = [.prettyPrinted]; e.dateEncodingStrategy = .custom(encodeDate); return e }()
    public static let decoder: JSONDecoder = { let d = JSONDecoder(); d.dateDecodingStrategy = .custom(decodeDate); return d }()

    static let isoFractional: ISO8601DateFormatter = { let f = ISO8601DateFormatter(); f.formatOptions = [.withInternetDateTime, .withFractionalSeconds]; return f }()
    static let iso: ISO8601DateFormatter = { let f = ISO8601DateFormatter(); f.formatOptions = [.withInternetDateTime]; return f }()
    static func encodeDate(_ date: Date, _ encoder: Encoder) throws {
        var c = encoder.singleValueContainer(); try c.encode(isoFractional.string(from: date))
    }
    static func decodeDate(_ decoder: Decoder) throws -> Date {
        let c = try decoder.singleValueContainer()
        if let number = try? c.decode(Double.self) { return Date(timeIntervalSince1970: number) }
        var text = try c.decode(String.self)
        // .NET writes up to 7 fractional digits; ISO8601DateFormatter accepts at most 3.
        if let dot = text.firstIndex(of: "."), let end = text[dot...].firstIndex(where: { $0 == "Z" || $0 == "+" || $0 == "-" }) {
            let digits = text[text.index(after: dot)..<end]
            if digits.count > 3 { text.replaceSubrange(text.index(after: dot)..<end, with: digits.prefix(3)) }
        }
        if let d = isoFractional.date(from: text) ?? iso.date(from: text) { return d }
        if !text.contains("Z") && !text.contains("+"), let d = iso.date(from: text + "Z") { return d }
        throw DecodingError.dataCorruptedError(in: c, debugDescription: "Tarih okunamadı: \(text)")
    }

    public static func read<T: Decodable>(_ type: T.Type, _ path: String) -> T? {
        guard let data = FileManager.default.contents(atPath: path) else { return nil }
        return try? decoder.decode(T.self, from: data)
    }
    public static func write<T: Encodable>(_ path: String, _ value: T, pretty: Bool = false) throws {
        let data = try (pretty ? self.pretty : encoder).encode(value)
        try atomicWrite(path, data)
    }
    public static func atomicWrite(_ path: String, _ data: Data) throws {
        let dir = (path as NSString).deletingLastPathComponent
        try FileManager.default.createDirectory(atPath: dir, withIntermediateDirectories: true)
        let temp = path + "." + UUID().uuidString.replacingOccurrences(of: "-", with: "") + ".tmp"
        defer { try? FileManager.default.removeItem(atPath: temp) }
        try data.write(to: URL(fileURLWithPath: temp))
        if FileManager.default.fileExists(atPath: path) {
            _ = try FileManager.default.replaceItemAt(URL(fileURLWithPath: path), withItemAt: URL(fileURLWithPath: temp))
        } else {
            try FileManager.default.moveItem(atPath: temp, toPath: path)
        }
    }
}

public extension String {
    /// Case-insensitive comparison matching StringComparer.CurrentCultureIgnoreCase.
    func ciCompare(_ other: String) -> ComparisonResult {
        compare(other, options: [.caseInsensitive], range: nil, locale: L.locale)
    }
    func ciContains(_ other: String) -> Bool {
        range(of: other, options: [.caseInsensitive, .diacriticInsensitive], range: nil, locale: L.locale) != nil
    }
    var fileExists: Bool { !isEmpty && FileManager.default.fileExists(atPath: self) }
    var lastPathComponentNoExt: String { ((self as NSString).lastPathComponent as NSString).deletingPathExtension }
    var pathExtLower: String { (self as NSString).pathExtension.lowercased() }
}

public extension Comparable { func clamped(_ lo: Self, _ hi: Self) -> Self { min(max(self, lo), hi) } }

public func formatTime(_ seconds: Double) -> String {
    let s = max(0, seconds.isFinite ? seconds : 0)
    let total = Int(s)
    let h = total / 3600, m = (total % 3600) / 60, sec = total % 60
    return h > 0 ? String(format: "%d:%02d:%02d", h, m, sec) : String(format: "%d:%02d", m, sec)
}

public func numberText(_ value: Int) -> String {
    let f = NumberFormatter(); f.numberStyle = .decimal; f.locale = L.locale
    return f.string(from: NSNumber(value: value)) ?? "\(value)"
}

/// SearchText.cs: search matching independent of the interface language. Under a Turkish locale,
/// case-insensitive comparison keeps I/ı and İ/i apart, so "egoist" missed "EGOIST". Here all four
/// fold to "i"; every other character is lowercased without locale rules (accents still count).
public enum SearchText {
    public static func fold(_ value: String) -> String {
        var out = String.UnicodeScalarView()
        for u in value.unicodeScalars {
            switch u {
            case "I", "ı", "İ": out.append("i")
            default: out.append(contentsOf: String(u).lowercased().unicodeScalars)
            }
        }
        return String(out)
    }
    /// `folded` must already be folded.
    public static func containsFolded(_ text: String, _ folded: String) -> Bool {
        folded.isEmpty || fold(text).range(of: folded, options: .literal) != nil
    }
    public static func contains(_ text: String, _ query: String) -> Bool { containsFolded(text, fold(query)) }
}

/// Development runs (snapshots, settings checks) must never open the full app on the real data
/// folder: a missing `--snapshot` would otherwise start a normal session on the user's library.
public enum DevRunGuard {
    public static let devFlags: Set<String> = ["--snapshot", "--view", "--section", "--settings-search", "--jump", "--play", "--size"]

    /// True for a folder inside the system's temporary areas.
    public static func isTemporary(_ path: String) -> Bool {
        guard !path.isEmpty else { return false }
        func resolved(_ p: String) -> String { ((p as NSString).standardizingPath as NSString).resolvingSymlinksInPath }
        let p = resolved(path) + "/"
        let roots = [NSTemporaryDirectory(), "/tmp", "/private/tmp", "/var/folders", "/private/var/folders"].map { resolved($0) + "/" }
        return roots.contains { p.hasPrefix($0) && p != $0 }
    }

    /// Why this launch must not go on, or nil for a normal launch or a well-formed development run.
    public static func refusal(arguments: [String], environment: [String: String]) -> String? {
        let flags = arguments.dropFirst().filter { devFlags.contains($0) }
        guard !flags.isEmpty else { return nil }
        if let i = arguments.firstIndex(of: "--snapshot"), i + 1 >= arguments.count || arguments[i + 1].hasPrefix("--") {
            return "--snapshot needs an output path."
        }
        if !arguments.contains("--snapshot") {
            return "Development flags (\(flags.joined(separator: " "))) were given without --snapshot; refusing to open the full app."
        }
        let dir = environment["FAEMYR_DATA_DIRECTORY"] ?? environment["LYRA_DATA_DIRECTORY"] ?? ""
        if !isTemporary(dir) {
            return "Snapshot runs need FAEMYR_DATA_DIRECTORY set to a temporary folder (for example $(mktemp -d)); the real data folder is never used."
        }
        return nil
    }
}
