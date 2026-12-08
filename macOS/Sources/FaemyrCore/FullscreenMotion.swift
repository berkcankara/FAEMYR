import Foundation
import CoreGraphics

// Port of FullscreenAura.cs, FullscreenAmbience.cs and FullscreenPalette.Dominant (0.10.54).
// Visual analysis only: it reads the captured output and never changes samples or volume.

public struct AuraBands { public var bass = 0.0, mid = 0.0, treble = 0.0; public init(bass: Double = 0, mid: Double = 0, treble: Double = 0) { self.bass = bass; self.mid = mid; self.treble = treble } }
public struct AuraFrame {
    public var primaryScale, primaryOpacity, secondaryScale, secondaryOpacity, accentScale, accentOpacity, driftX, driftY, pulse: Double
}

public final class FullscreenAura {
    var bass = 0.0, mid = 0.0, treble = 0.0, average = 0.0, pulse = 0.0, phase = 0.0
    public private(set) var frame: AuraFrame
    public private(set) var settled = true
    public init() { frame = AuraFrame(primaryScale: 1, primaryOpacity: 0.3, secondaryScale: 1, secondaryOpacity: 0.2, accentScale: 1, accentOpacity: 0.12, driftX: 0, driftY: 0, pulse: 0); frame = compose(false) }

    /// Loudness of a band mapped to 0..1 on a decibel scale.
    static func level(_ power: Double, _ offsetDb: Double) -> Double {
        power <= 0 || !power.isFinite ? 0 : pow(((10 * log10(power) + offsetDb) / 40).clamped(0, 1), 1.3)
    }
    /// Second-order filters per channel: bass below 150 Hz, mid 250 Hz–2.5 kHz, treble above 3 kHz.
    public static func bands(_ left: [Float], _ right: [Float], channels: Int, sampleRate: Int) -> AuraBands {
        let count = channels > 1 ? min(left.count, right.count) : left.count
        return left.withUnsafeBufferPointer { l in right.withUnsafeBufferPointer { r in
            guard let lp = l.baseAddress else { return AuraBands() }
            return bands(lp, r.baseAddress ?? lp, count: count, channels: channels, sampleRate: sampleRate)
        } }
    }
    /// Same analysis on raw sample pointers; allocates nothing, so the visualizer can call it every frame.
    public static func bands(_ left: UnsafePointer<Float>, _ right: UnsafePointer<Float>, count: Int, channels: Int, sampleRate: Int) -> AuraBands {
        guard count > 0, sampleRate >= 8000 else { return AuraBands() }
        func filter(_ t: EqualizerBandType, _ f: Double) -> Biquad { Biquad.design(EqualizerBand(t, f, 0, 0.5.squareRoot()), sampleRate) ?? Biquad(1, 0, 0, 0, 0) }
        let lowPass = filter(.lowPass, 150), midHigh = filter(.highPass, 250), midLow = filter(.lowPass, 2500), highPass = filter(.highPass, 3000)
        @inline(__always) func run(_ f: Biquad, _ x: Double, _ s1: inout Double, _ s2: inout Double) -> Double {
            let y = f.b0 * x + s1; s1 = f.b1 * x - f.a1 * y + s2; s2 = f.b2 * x - f.a2 * y; return y
        }
        var bassP = 0.0, midP = 0.0, trebleP = 0.0
        let used = channels > 1 ? 2 : 1
        for c in 0..<used {
            let samples = c == 0 ? left : right
            var a1 = 0.0, a2 = 0.0, b1 = 0.0, b2 = 0.0, c1 = 0.0, c2 = 0.0, d1 = 0.0, d2 = 0.0
            for i in 0..<count {
                let raw = samples[i]; let x = raw.isFinite ? Double(raw).clamped(-1, 1) : 0
                let b = run(lowPass, x, &a1, &a2), m = run(midLow, run(midHigh, x, &b1, &b2), &c1, &c2), t = run(highPass, x, &d1, &d2)
                bassP += b * b; midP += m * m; trebleP += t * t
            }
        }
        let n = Double(count * used)
        // Music carries less energy in higher bands; the offsets balance them.
        return AuraBands(bass: level(bassP / n, 46), mid: level(midP / n, 50), treble: level(trebleP / n, 56))
    }

    @discardableResult public func step(_ bands: AuraBands, playing: Bool, light: Bool, seconds: Double) -> AuraFrame {
        let dt = seconds.isFinite ? seconds.clamped(0, 0.1) : 0
        func safe(_ v: Double) -> Double { v.isFinite ? v.clamped(0, 1) : 0 }
        let b = playing ? safe(bands.bass) : 0, m = playing ? safe(bands.mid) : 0, t = playing ? safe(bands.treble) : 0
        func follow(_ cur: Double, _ target: Double, _ attack: Double, _ release: Double) -> Double { cur + (target - cur) * (1 - exp(-dt / (target > cur ? attack : release))) }
        bass = follow(bass, b, 0.05, 0.28); mid = follow(mid, m, 0.06, 0.32); treble = follow(treble, t, 0.03, 0.18); average = follow(average, b, 1.2, 1.2)
        // A bass onset well above its recent average gives a short pulse.
        let onset = ((b - average - 0.04) * 4).clamped(0, 1)
        pulse = max(pulse * exp(-dt / 0.22), playing ? onset : 0)
        if playing { phase += dt * (0.22 + 0.55 * (bass + mid) / 2) }
        frame = compose(light)
        settled = !playing && bass < 0.002 && mid < 0.002 && treble < 0.002 && pulse < 0.002
        if settled { bass = 0; mid = 0; treble = 0; pulse = 0; frame = compose(light) }
        return frame
    }
    func compose(_ light: Bool) -> AuraFrame {
        let k = light ? 0.55 : 1
        return AuraFrame(primaryScale: 1 + 0.10 * bass + 0.16 * pulse, primaryOpacity: min(1, k * (0.30 + 0.45 * bass + 0.20 * pulse)),
                         secondaryScale: 1 + 0.14 * mid, secondaryOpacity: min(1, k * (0.20 + 0.50 * mid)),
                         accentScale: 1 + 0.12 * treble, accentOpacity: min(1, k * (0.12 + 0.55 * treble)),
                         driftX: sin(phase * 0.7) * 0.05 + sin(phase * 0.31) * 0.03, driftY: sin(phase * 0.53) * 0.04, pulse: pulse)
    }
    public func reset() { bass = 0; mid = 0; treble = 0; average = 0; pulse = 0; settled = true; frame = compose(false) }
}

/// Darkens the backdrop slightly in quiet passages; the album palette stays the brightest point.
public final class FullscreenAmbience {
    public private(set) var opacity = 0.0
    public init() {}
    public static func energy(_ left: [Float], _ right: [Float], channels: Int) -> Double {
        let count = channels > 1 ? min(left.count, right.count) : left.count
        guard count > 0 else { return 0 }
        var power = 0.0
        for i in 0..<count {
            let l = left[i].isFinite ? Double(left[i]).clamped(-1, 1) : 0; power += l * l
            if channels > 1 { let r = right[i].isFinite ? Double(right[i]).clamped(-1, 1) : 0; power += r * r }
        }
        power /= Double(count) * (channels > 1 ? 2 : 1)
        return power <= 0 ? 0 : pow(((10 * log10(power) + 50) / 42).clamped(0, 1), 1.2)
    }
    @discardableResult public func step(_ energy: Double, playing: Bool, light: Bool, seconds: Double) -> Double {
        let e = energy.isFinite ? energy.clamped(0, 1) : 0
        let target = playing ? (light ? 0.07 : 0.22) * (1 - e) : 0
        let dt = seconds.isFinite ? seconds.clamped(0, 0.1) : 0
        opacity += (target - opacity) * (1 - exp(-dt / (target < opacity ? 0.16 : 0.50)))
        if abs(opacity - target) < 0.0002 { opacity = target }
        return opacity
    }
    public func reset() { opacity = 0 }
}

public enum FullscreenPalette {
    /// The two most characteristic colors of the artwork: the strongest saturated area and a clearly
    /// different second color (FullscreenPalette.Dominant).
    public static func dominant(_ image: CGImage) -> (RGBA, RGBA)? {
        let w = 48, h = 48
        var px = [UInt8](repeating: 0, count: w * h * 4)
        guard let ctx = CGContext(data: &px, width: w, height: h, bitsPerComponent: 8, bytesPerRow: w * 4, space: CGColorSpaceCreateDeviceRGB(),
                                  bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue) else { return nil }
        ctx.interpolationQuality = .medium
        ctx.draw(image, in: CGRect(x: 0, y: 0, width: w, height: h))
        var bins: [Int: (r: Int, g: Int, b: Int, n: Int)] = [:]
        for i in stride(from: 0, to: px.count, by: 4) where px[i + 3] >= 128 {
            let r = Int(px[i]), g = Int(px[i + 1]), b = Int(px[i + 2]), key = (r >> 5) * 64 + (g >> 5) * 8 + (b >> 5)
            let o = bins[key] ?? (0, 0, 0, 0); bins[key] = (o.r + r, o.g + g, o.b + b, o.n + 1)
        }
        guard !bins.isEmpty else { return nil }
        let colors: [(c: RGBA, score: Double)] = bins.values.map { v in
            let c = RGBA(UInt8(v.r / v.n), UInt8(v.g / v.n), UInt8(v.b / v.n))
            let mx = Double(max(c.r, c.g, c.b)), mn = Double(min(c.r, c.g, c.b))
            return (c, Double(v.n) * (0.15 + (mx - mn) / max(1, mx)) * (mx < 30 ? 0.15 : 1))
        }.sorted { $0.score > $1.score }
        let first = colors[0].c
        func distance(_ c: RGBA) -> Int { abs(Int(c.r) - Int(first.r)) + abs(Int(c.g) - Int(first.g)) + abs(Int(c.b) - Int(first.b)) }
        let second = colors.first { distance($0.c) > 100 && $0.score >= colors[0].score * 0.1 }?.c ?? first
        return (first, second)
    }
    /// Album gradient stops (FullscreenPalette.Create): first → second at 58 % → first darker.
    public static func gradient(_ dominant: (RGBA, RGBA)?, light: Bool, fallback: RGBA) -> [RGBA] {
        guard let (first, second) = dominant else { return [fallback, fallback, fallback] }
        func shade(_ c: RGBA, _ amount: Double) -> RGBA {
            light ? RGBA(UInt8(205 + Double(c.r) * 0.16), UInt8(205 + Double(c.g) * 0.16), UInt8(205 + Double(c.b) * 0.16))
                  : RGBA(UInt8(6 + Double(c.r) * amount), UInt8(6 + Double(c.g) * amount), UInt8(6 + Double(c.b) * amount))
        }
        return [shade(first, 0.50), shade(second, 0.43), shade(first, 0.22)]
    }
    /// Bright, saturated light colors from the artwork (MainWindow.AuraColor).
    public static func auraColor(_ c: RGBA, light: Bool) -> RGBA {
        if light { return RGBA(UInt8(Double(c.r) + (255 - Double(c.r)) * 0.35), UInt8(Double(c.g) + (255 - Double(c.g)) * 0.35), UInt8(Double(c.b) + (255 - Double(c.b)) * 0.35)) }
        let mx = max(1.0, Double(max(c.r, c.g, c.b))), scale = min(2.4, 200 / mx)
        func lift(_ v: UInt8) -> UInt8 { UInt8(min(255, Double(v) * scale * 0.9 + 22)) }
        return RGBA(lift(c.r), lift(c.g), lift(c.b))
    }
}
