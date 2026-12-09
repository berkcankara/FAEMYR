import Foundation

/// Port of `L` in Localization.cs. The source strings are Turkish; en.json is the
/// same translation table the Windows build embeds.
public enum L {
    public private(set) static var current = "tr"
    /// en.json is copied from the Windows build on every macOS build; en-macos.json holds strings that
    /// only the macOS port uses and is merged on top.
    private static let english: [String: String] = {
        func load(_ name: String) -> [String: String] {
            guard let url = Paths.resource(name, "json"), let data = try? Data(contentsOf: url),
                  let table = try? JSONDecoder().decode([String: String].self, from: data) else { return [:] }
            return table
        }
        return load("en").merging(load("en-macos")) { _, mac in mac }
    }()
    private static let signalPairs: [(String, String)] = english.filter { $0.key.count > 3 }.sorted { $0.key.count > $1.key.count }.map { ($0.key, $0.value) }
    public static var locale: Locale { Locale(identifier: current == "en" ? "en_US" : "tr_TR") }

    public static func t(_ text: String) -> String {
        guard current == "en" else { return text }
        if let e = english[text] { return e }
        if missLogging { missLock.lock(); misses.insert(text); missLock.unlock() }
        return text
    }
    /// Development checks: every Turkish source string asked for in English that has no translation.
    public static var missLogging = false
    private static var misses: Set<String> = []
    private static let missLock = NSLock()
    public static func takeMisses() -> [String] { missLock.lock(); defer { missLock.unlock() }; return misses.sorted() }
    /// The English text whatever the current language is (settings search matches both).
    public static func inEnglish(_ text: String) -> String { english[text] ?? text }

    /// Translates a composed sentence by replacing every known literal fragment,
    /// which mirrors the interpolated-string handler used on Windows.
    public static func f(_ parts: Any...) -> String {
        parts.map { part in
            if let s = part as? LiteralPart { return t(s.text) }
            return "\(part)"
        }.joined()
    }
    public struct LiteralPart { public let text: String; public init(_ t: String) { text = t } }

    public static var languagePath: String { Paths.file("language.json") }
    public static func readLanguage() -> String { PlayerJson.read(String.self, languagePath) == "en" ? "en" : "tr" }
    public static func save(_ id: String) { try? PlayerJson.write(languagePath, id == "en" ? "en" : "tr") }
    public static func load() { apply(readLanguage()) }
    public static func apply(_ id: String) { current = id == "en" ? "en" : "tr" }

    /// English counts of one take the singular: "1 albums · 10 tracks" → "1 album · 10 tracks". Turkish
    /// nouns do not change after a number, so Turkish text is returned as it is.
    private static let pluralOne = try! NSRegularExpression(pattern: #"(?<![\d.,])1 ((?:favorite |matching |different )?)(albums|tracks|channels|hours|composers|covers|files|folders|genres|lines|listens|plays|results|years|artists|playlists|scrobbles)\b"#)
    public static func singularized(_ text: String) -> String {
        guard current == "en", text.contains("1 ") else { return text }
        let ns = text as NSString
        var out = text
        for m in pluralOne.matches(in: text, range: NSRange(location: 0, length: ns.length)).reversed() {
            let word = ns.substring(with: m.range(at: 2))
            out = (out as NSString).replacingCharacters(in: m.range, with: "1 " + ns.substring(with: m.range(at: 1)) + String(word.dropLast()))
        }
        return out
    }

    public static func signal(_ text: String) -> String {
        guard current == "en" else { return text }
        var result = text
        for (k, v) in signalPairs where result.contains(k) { result = result.replacingOccurrences(of: k, with: v) }
        return result
    }
}

/// `L.T($"...{x}...")` on Windows translates the literal pieces. In Swift we write
/// `tr("{0} parça", n)` with numbered placeholders, matching en.json keys that
/// contain `{0}` style holes when present; otherwise literal segments are translated.
public func tr(_ text: String) -> String { L.t(text) }

/// Translates `template` where `{}` marks values. The literal segments are looked up
/// individually, the way LocalizedStringHandler.AppendLiteral does.
public func trf(_ template: String, _ values: CustomStringConvertible...) -> String {
    let pieces = template.components(separatedBy: "{}")
    var out = ""
    for (i, piece) in pieces.enumerated() {
        out += piece.isEmpty ? "" : L.t(piece)
        if i < values.count && i < pieces.count - 1 { out += values[i].description }
    }
    return out
}

/// String.Format-style keys ("{0}", "{0:N0}", "{1}") from en.json: the whole key is translated, then the
/// numbered holes are filled; ":N0" formats with grouping in the UI culture.
/// A count and its unit, like "\(n)" + tr(" parça"), with English "1 track", not "1 tracks".
public func trc(_ n: Int, _ suffix: String, grouped: Bool = false) -> String {
    L.singularized((grouped ? numberText(n) : "\(n)") + L.t(suffix))
}

public func trn(_ key: String, _ values: Any...) -> String {
    L.singularized(trnRaw(key, values))
}
private func trnRaw(_ key: String, _ values: [Any]) -> String {
    var out = L.t(key)
    for (i, v) in values.enumerated() {
        let n: String
        if let d = v as? Int { n = numberText(d) } else if let d = v as? Double { n = numberText(Int(d.rounded())) } else { n = "\(v)" }
        out = out.replacingOccurrences(of: "{\(i):N0}", with: n).replacingOccurrences(of: "{\(i)}", with: v is String ? v as! String : n)
    }
    return out
}
