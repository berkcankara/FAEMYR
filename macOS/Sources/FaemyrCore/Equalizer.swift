import Foundation

// Port of Equalizer.cs (0.10.54): parametric equalizer model, RBJ biquads, automatic headroom,
// presets and AutoEQ / Equalizer APO import. equalizer.json uses the Windows property names.

public enum EqualizerBandType: Int, CaseIterable, Codable {
    case peak, lowShelf, highShelf, lowPass, highPass
    static let names = ["Peak", "LowShelf", "HighShelf", "LowPass", "HighPass"]
    public var title: String { [tr("Tepe"), tr("Alçak raf"), tr("Yüksek raf"), tr("Alçak geçiren"), tr("Yüksek geçiren")][rawValue] }
    public init(from d: Decoder) throws {
        let c = try d.singleValueContainer()
        if let s = try? c.decode(String.self), let i = Self.names.firstIndex(of: s) { self = EqualizerBandType(rawValue: i)! }
        else if let i = try? c.decode(Int.self), let v = EqualizerBandType(rawValue: i) { self = v }
        else { throw DecodingError.dataCorruptedError(in: c, debugDescription: "band type") }
    }
    public func encode(to e: Encoder) throws { var c = e.singleValueContainer(); try c.encode(Self.names[rawValue]) }
}

public struct EqualizerBand: Codable, Equatable {
    public static let minFrequency = 10.0, maxFrequency = 40000.0, maxGain = 24.0, minQ = 0.1, maxQ = 20.0
    public var type: EqualizerBandType
    public var frequency: Double
    public var gainDb: Double
    public var q: Double
    public var enabled = true
    public init(_ type: EqualizerBandType, _ frequency: Double, _ gainDb: Double, _ q: Double, enabled: Bool = true) {
        self.type = type; self.frequency = frequency; self.gainDb = gainDb; self.q = q; self.enabled = enabled
    }
    enum CodingKeys: String, CodingKey { case type = "Type", frequency = "Frequency", gainDb = "GainDb", q = "Q", enabled = "Enabled" }
    public init(from d: Decoder) throws {
        let c = try d.container(keyedBy: CodingKeys.self)
        type = try c.decode(EqualizerBandType.self, forKey: .type); frequency = try c.decode(Double.self, forKey: .frequency)
        gainDb = try c.decode(Double.self, forKey: .gainDb); q = try c.decode(Double.self, forKey: .q)
        enabled = (try? c.decodeIfPresent(Bool.self, forKey: .enabled)) ?? true
    }
    public var valid: Bool {
        frequency.isFinite && gainDb.isFinite && q.isFinite && frequency >= Self.minFrequency && frequency <= Self.maxFrequency
            && abs(gainDb) <= Self.maxGain && q >= Self.minQ && q <= Self.maxQ
    }
    /// Pass filters always shape the signal; peak and shelf bands only with gain.
    public var shapes: Bool { enabled && (type == .lowPass || type == .highPass || abs(gainDb) > 1e-9) }
}

/// Immutable settings snapshot shared with the audio thread.
public struct EqualizerProfile: Equatable {
    public var enabled: Bool
    public var preampDb: Double
    public var bands: [EqualizerBand]
    public static let off = EqualizerProfile(enabled: false, preampDb: 0, bands: [])
    public init(enabled: Bool, preampDb: Double, bands: [EqualizerBand]) { self.enabled = enabled; self.preampDb = preampDb; self.bands = bands }
    public var changesSamples: Bool { enabled && (preampDb < -1e-9 || bands.contains { $0.shapes }) }
}

/// RBJ Audio EQ Cookbook biquad, normalized so a0 = 1.
public struct Biquad {
    public let b0, b1, b2, a1, a2: Double
    public init(_ b0: Double, _ b1: Double, _ b2: Double, _ a1: Double, _ a2: Double) { self.b0 = b0; self.b1 = b1; self.b2 = b2; self.a1 = a1; self.a2 = a2 }
    public static func design(_ band: EqualizerBand, _ sampleRate: Int) -> Biquad? {
        guard band.shapes, band.valid, sampleRate > 0 else { return nil }
        // Bands at or above Nyquist cannot be realized at this sample rate.
        if band.frequency >= Double(sampleRate) * 0.49 { return nil }
        let w = 2 * Double.pi * band.frequency / Double(sampleRate), cs = cos(w), sn = sin(w), alpha = sn / (2 * band.q)
        let a = pow(10, band.gainDb / 40), root = 2 * sqrt(a) * alpha
        let c: (Double, Double, Double, Double, Double, Double)
        switch band.type {
        case .peak: c = (1 + alpha * a, -2 * cs, 1 - alpha * a, 1 + alpha / a, -2 * cs, 1 - alpha / a)
        case .lowShelf: c = (a * ((a + 1) - (a - 1) * cs + root), 2 * a * ((a - 1) - (a + 1) * cs), a * ((a + 1) - (a - 1) * cs - root), (a + 1) + (a - 1) * cs + root, -2 * ((a - 1) + (a + 1) * cs), (a + 1) + (a - 1) * cs - root)
        case .highShelf: c = (a * ((a + 1) + (a - 1) * cs + root), -2 * a * ((a - 1) + (a + 1) * cs), a * ((a + 1) + (a - 1) * cs - root), (a + 1) - (a - 1) * cs + root, 2 * ((a - 1) - (a + 1) * cs), (a + 1) - (a - 1) * cs - root)
        case .lowPass: c = ((1 - cs) / 2, 1 - cs, (1 - cs) / 2, 1 + alpha, -2 * cs, 1 - alpha)
        case .highPass: c = ((1 + cs) / 2, -(1 + cs), (1 + cs) / 2, 1 + alpha, -2 * cs, 1 - alpha)
        }
        return Biquad(c.0 / c.3, c.1 / c.3, c.2 / c.3, c.4 / c.3, c.5 / c.3)
    }
    /// |H(e^jw)| at `frequency`.
    public func magnitude(_ frequency: Double, _ sampleRate: Int) -> Double {
        let w = -2 * Double.pi * frequency / Double(sampleRate)
        let z1r = cos(w), z1i = sin(w), z2r = cos(2 * w), z2i = sin(2 * w)
        let nr = b0 + b1 * z1r + b2 * z2r, ni = b1 * z1i + b2 * z2i
        let dr = 1 + a1 * z1r + a2 * z2r, di = a1 * z1i + a2 * z2i
        return sqrt((nr * nr + ni * ni) / max(1e-300, dr * dr + di * di))
    }
}

/// Filters and headroom for one profile at one sample rate. The preamp is lowered automatically so the
/// curve never boosts above full scale; there is no compressor or limiter.
public final class EqualizerDesign {
    public let profile: EqualizerProfile
    public let sampleRate: Int
    public let filters: [Biquad]
    public let peakBoostDb: Double
    public let effectivePreampDb: Double
    public let gain: Double
    init(_ profile: EqualizerProfile, _ sampleRate: Int, _ filters: [Biquad], _ peak: Double, _ preamp: Double) {
        self.profile = profile; self.sampleRate = sampleRate; self.filters = filters; peakBoostDb = peak; effectivePreampDb = preamp; gain = pow(10, preamp / 20)
    }
    public static func create(_ profile: EqualizerProfile, _ sampleRate: Int) -> EqualizerDesign {
        guard profile.enabled else { return EqualizerDesign(profile, sampleRate, [], 0, 0) }
        let filters = profile.bands.compactMap { Biquad.design($0, sampleRate) }
        var peak = 0.0
        if !filters.isEmpty {
            let top = Double(sampleRate) * 0.4995, low = 10.0
            var freqs = (0..<1024).map { low * pow(top / low, Double($0) / 1023) }
            freqs += profile.bands.filter { $0.shapes }.map(\.frequency).filter { $0 < top }
            for f in freqs { peak = max(peak, filtersDb(filters, f, sampleRate)) }
        }
        let pre = profile.preampDb.isFinite ? profile.preampDb.clamped(EqualizerPreferences.minPreamp, 0) : 0
        return EqualizerDesign(profile, sampleRate, filters, peak, min(pre, -peak))
    }
    static func filtersDb(_ filters: [Biquad], _ f: Double, _ rate: Int) -> Double {
        var h = 1.0; for b in filters { h *= b.magnitude(f, rate) }
        return 20 * log10(max(h, 1e-12))
    }
    public func responseDb(_ frequency: Double) -> Double { Self.filtersDb(filters, frequency, sampleRate) + effectivePreampDb }
}

/// Transposed direct form II, double precision, independent state per channel. Used on the render thread:
/// it allocates only in init.
public final class EqualizerChain {
    let filters: [Biquad]
    let gain: Double
    let channels: Int
    public private(set) var state: [Double]
    public init(_ design: EqualizerDesign, channels: Int, from: [Double]?) {
        filters = design.filters; gain = design.gain; self.channels = channels
        state = [Double](repeating: 0, count: max(1, filters.count * channels * 2))
        // Same filter count: continue from the previous state so edits do not restart the filters.
        if let from, from.count == state.count { state = from }
    }
    @inline(__always) public func process(_ input: Double, _ channel: Int) -> Double {
        var x = input * gain
        var s = channel * filters.count * 2
        for i in 0..<filters.count {
            let c = filters[i]; let y = c.b0 * x + state[s]
            state[s] = c.b1 * x - c.a1 * y + state[s + 1]; state[s + 1] = c.b2 * x - c.a2 * y; x = y; s += 2
        }
        return x
    }
    /// Keep decaying tails out of the denormal range.
    public func flush() { for i in state.indices where abs(state[i]) < 1e-30 { state[i] = 0 } }
}

public struct EqualizerPreset: Codable, Equatable {
    public var name = ""
    public var preampDb = 0.0
    public var bands: [EqualizerBand] = []
    public init(name: String = "", preampDb: Double = 0, bands: [EqualizerBand] = []) { self.name = name; self.preampDb = preampDb; self.bands = bands }
    enum CodingKeys: String, CodingKey { case name = "Name", preampDb = "PreampDb", bands = "Bands" }
    public init(from d: Decoder) throws {
        let c = try d.container(keyedBy: CodingKeys.self)
        name = (try? c.decodeIfPresent(String.self, forKey: .name)) ?? ""; preampDb = (try? c.decodeIfPresent(Double.self, forKey: .preampDb)) ?? 0
        bands = ((try? c.decodeIfPresent([Lenient<EqualizerBand>].self, forKey: .bands)) ?? []).compactMap(\.value)
    }
}

struct Lenient<T: Decodable>: Decodable { let value: T?; init(from d: Decoder) throws { value = try? T(from: d) } }

/// equalizer.json in the data folder (EqualizerPreferences).
public struct EqualizerPreferences: Codable, Equatable {
    public static let maxBands = 10, minPreamp = -30.0
    public var enabled = false
    public var preampDb = 0.0
    public var bands: [EqualizerBand] = []
    public var presetName = ""
    public var presets: [EqualizerPreset] = []
    public init() {}
    enum CodingKeys: String, CodingKey { case enabled = "Enabled", preampDb = "PreampDb", bands = "Bands", presetName = "PresetName", presets = "Presets" }
    public init(from d: Decoder) throws {
        let c = try d.container(keyedBy: CodingKeys.self)
        enabled = (try? c.decodeIfPresent(Bool.self, forKey: .enabled)) ?? false
        preampDb = (try? c.decodeIfPresent(Double.self, forKey: .preampDb)) ?? 0
        bands = ((try? c.decodeIfPresent([Lenient<EqualizerBand>].self, forKey: .bands)) ?? []).compactMap(\.value)
        presetName = (try? c.decodeIfPresent(String.self, forKey: .presetName)) ?? ""
        presets = (try? c.decodeIfPresent([EqualizerPreset].self, forKey: .presets)) ?? []
    }
    public var profile: EqualizerProfile { EqualizerProfile(enabled: enabled, preampDb: preampDb, bands: bands) }
    static func preamp(_ v: Double) -> Double { v.isFinite ? v.clamped(minPreamp, 0) : 0 }
    static func clean(_ b: [EqualizerBand]) -> [EqualizerBand] { Array(b.filter(\.valid).prefix(maxBands)) }
    public mutating func normalize() {
        preampDb = Self.preamp(preampDb); bands = Self.clean(bands)
        var byName: [String: EqualizerPreset] = [:], order: [String] = []
        for p in presets where !p.name.trimmingCharacters(in: .whitespaces).isEmpty {
            let key = p.name.trimmingCharacters(in: .whitespaces).lowercased()
            if byName[key] == nil { order.append(key) }
            byName[key] = EqualizerPreset(name: p.name.trimmingCharacters(in: .whitespaces), preampDb: Self.preamp(p.preampDb), bands: Self.clean(p.bands))
        }
        presets = order.compactMap { byName[$0] }
    }
    public static var path: String { Paths.file("equalizer.json") }
    public static func load() -> EqualizerPreferences { var v = PlayerJson.read(EqualizerPreferences.self, path) ?? EqualizerPreferences(); v.normalize(); return v }
    public mutating func save() throws { normalize(); try PlayerJson.write(Self.path, self, pretty: true) }
}

/// Reads AutoEQ "ParametricEQ.txt" and Equalizer APO filter lines.
public enum ParametricEqualizerFile {
    static let filter = try! NSRegularExpression(pattern: #"^\s*Filter\s*\d*\s*:\s*(?<state>ON|OFF)\s+(?<type>[A-Z]+)(?:\s+-?[\d.]+\s*dB)?\s+Fc\s+(?<fc>[\d.]+)\s*Hz(?:\s+Gain\s+(?<gain>[-+]?[\d.]+)\s*dB)?(?:\s+Q\s+(?<q>[\d.]+))?"#, options: [.caseInsensitive])
    static let preampLine = try! NSRegularExpression(pattern: #"^\s*Preamp\s*:\s*(?<value>[-+]?[\d.]+)\s*dB"#, options: [.caseInsensitive])
    public static func parse(_ text: String, name: String) -> (preset: EqualizerPreset, warnings: [String]) {
        var preset = EqualizerPreset(name: name), warnings: [String] = [], ignored = 0
        for raw in text.split(separator: "\n", omittingEmptySubsequences: false) {
            let line = raw.trimmingCharacters(in: .whitespacesAndNewlines)
            if line.isEmpty || line.hasPrefix("#") { continue }
            let ns = line as NSString, range = NSRange(location: 0, length: ns.length)
            func group(_ m: NSTextCheckingResult, _ n: String) -> String? { let r = m.range(withName: n); return r.location == NSNotFound ? nil : ns.substring(with: r) }
            if let m = preampLine.firstMatch(in: line, range: range), let v = group(m, "value").flatMap(Double.init) {
                preset.preampDb = v.clamped(EqualizerPreferences.minPreamp, 0); continue
            }
            guard let m = filter.firstMatch(in: line, range: range) else { ignored += 1; continue }
            if group(m, "state")?.uppercased() == "OFF" { continue }
            let type: EqualizerBandType?
            switch group(m, "type")?.uppercased() ?? "" {
            case "PK", "PEQ": type = .peak; case "LS", "LSC": type = .lowShelf; case "HS", "HSC": type = .highShelf
            case "LP", "LPQ": type = .lowPass; case "HP", "HPQ": type = .highPass; default: type = nil
            }
            guard let type else { warnings.append(tr("Desteklenmeyen filtre atlandı: ") + line); continue }
            let band = EqualizerBand(type, Double(group(m, "fc") ?? "") ?? 0, group(m, "gain").flatMap(Double.init) ?? 0, group(m, "q").flatMap(Double.init) ?? 0.707)
            guard band.valid else { warnings.append(tr("Aralık dışındaki filtre atlandı: ") + line); continue }
            if preset.bands.count >= EqualizerPreferences.maxBands { warnings.append(trf("En fazla {} bant içe aktarılır; fazlası atlandı.", EqualizerPreferences.maxBands)); break }
            preset.bands.append(band)
        }
        if ignored > 0 { warnings.append(trf("{} satır filtre olarak tanınmadı ve atlandı.", ignored)) }
        var seen = Set<String>(); warnings = warnings.filter { seen.insert($0).inserted }
        return (preset, warnings)
    }
}
