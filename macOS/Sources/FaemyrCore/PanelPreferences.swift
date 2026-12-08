import Foundation

/// panel-settings.json (PanelCustomization.cs).
public struct PanelPreferences: Codable, Equatable, Sendable {
    public var width: Double = 364
    public var showCover = true, showTitle = true, showArtist = true, showLyrics = true, showTechnicalButton = true, showAudioOutput = true
    public var hiddenFields: [String] = []
    enum CodingKeys: String, CodingKey { case width = "Width", showCover = "ShowCover", showTitle = "ShowTitle", showArtist = "ShowArtist", showLyrics = "ShowLyrics", showTechnicalButton = "ShowTechnicalButton", showAudioOutput = "ShowAudioOutput", hiddenFields = "HiddenFields" }
    public init() {}
    public init(from d: Decoder) throws {
        let c = try d.container(keyedBy: CodingKeys.self)
        width = ((try? c.decode(Double.self, forKey: .width)) ?? 364).clamped(280, 640)
        showCover = (try? c.decode(Bool.self, forKey: .showCover)) ?? true; showTitle = (try? c.decode(Bool.self, forKey: .showTitle)) ?? true
        showArtist = (try? c.decode(Bool.self, forKey: .showArtist)) ?? true; showLyrics = (try? c.decode(Bool.self, forKey: .showLyrics)) ?? true
        showTechnicalButton = (try? c.decode(Bool.self, forKey: .showTechnicalButton)) ?? true; showAudioOutput = (try? c.decode(Bool.self, forKey: .showAudioOutput)) ?? true
        hiddenFields = (try? c.decode([String].self, forKey: .hiddenFields)) ?? []
    }
    public func isVisible(_ key: String) -> Bool { !hiddenFields.contains { $0.caseInsensitiveCompare(key) == .orderedSame } }
    public static var path: String { Paths.file("panel-settings.json") }
    public static func load() -> PanelPreferences { PlayerJson.read(PanelPreferences.self, path) ?? PanelPreferences() }
    public func save() { try? PlayerJson.write(Self.path, self, pretty: true) }
}

/// signal-display.json (SignalPresentation.cs).
public struct SignalDisplayPreferences: Codable, Equatable, Sendable {
    public var showHeading = true
    public var hidden: [String] = ["gain", "decoder", "volume", "wavpack", "notes"]
    enum CodingKeys: String, CodingKey { case showHeading = "ShowHeading", hidden = "Hidden" }
    public init() {}
    public static let choices: [(String, String)] = [("source", "Kaynak ses biçimi"), ("device", "Çıkış aygıtı"), ("output", "Çıkış modu ve Windows biçimi"), ("gain", "ReplayGain"), ("decoder", "Decoder ve kesintisiz oynatma"), ("volume", "Ses seviyesi"), ("wavpack", "WavPack bilgisi"), ("notes", "Ek teknik notlar")]
    public func shows(_ k: String) -> Bool { !hidden.contains(k) }
    public static var path: String { Paths.file("signal-display.json") }
    public func format(_ raw: String) -> String {
        let lines = raw.components(separatedBy: "\n")
        guard lines.contains(where: { $0.hasPrefix("Kaynak:") || $0.hasPrefix("DSD:") || $0.hasPrefix("Core Audio") }) else { return L.signal(raw) }
        var visible: [String] = []
        for line in lines {
            if line.hasPrefix("Kaynak:") || line.hasPrefix("DSD:") {
                if let arrow = line.firstIndex(of: "→") {
                    let src = shows("source"), dev = shows("device")
                    if src && dev { visible.append(line) } else if src { visible.append(String(line[..<arrow]).trimmingCharacters(in: .whitespaces)) }
                    else if dev { visible.append("Çıkış: " + line[line.index(after: arrow)...].trimmingCharacters(in: .whitespaces)) }
                } else if shows("source") { visible.append(line) }
                continue
            }
            let cat = line.hasPrefix("Core Audio") ? "output" : line.hasPrefix("ReplayGain") ? "gain" : line.hasPrefix("Akış decoder") ? "decoder" : line.hasPrefix("Ses %") || line.hasPrefix("Sessiz ·") ? "volume" : line.hasPrefix("WavPack:") ? "wavpack" : "notes"
            if shows(cat) { visible.append(line) }
        }
        return visible.isEmpty ? tr("Bilgileri seçmek için sağ tıkla.") : L.signal(visible.joined(separator: "\n"))
    }
}
