import Foundation

// Port of FeedbackVisualizer.cs (0.10.55). A feedback visualizer in the style of classic music-player
// visualizers: every frame the previous image is warped (zoomed, rotated, rippled), faded and slightly
// recoloured, and the music's waveform and beats are drawn on top. The motion and the scenes are
// Faemyr's own. It only reads copied samples; the audio signal is never touched.
//
// Every buffer is allocated once in `init`; `render` allocates nothing, so a frame costs only arithmetic.

public enum VisualizerWave { case line, circle, stereo, dots }
public enum VisualizerMirror { case none, horizontal, quad }

public struct VisualizerInput { public var time, bass, mid, treble, energy, pulse: Double }

public struct VisualizerMotion {
    public var zoom = 1.0, zoomRadial = 0.0, rotation = 0.0, swirl = 0.0, warp = 0.0, warpSpeed = 0.0, warpScale = 0.0, ripple = 0.0
    public var centerX = 0.0, centerY = 0.0, driftX = 0.0, driftY = 0.0, decay = 0.97, hueShift = 0.0, waveScale = 1.0, waveGlow = 1.0, beatRing = 0.0
    static func lerp(_ a: VisualizerMotion, _ b: VisualizerMotion, _ t: Double) -> VisualizerMotion {
        func l(_ x: Double, _ y: Double) -> Double { x + (y - x) * t }
        var m = VisualizerMotion()
        m.zoom = l(a.zoom, b.zoom); m.zoomRadial = l(a.zoomRadial, b.zoomRadial); m.rotation = l(a.rotation, b.rotation); m.swirl = l(a.swirl, b.swirl)
        m.warp = l(a.warp, b.warp); m.warpSpeed = l(a.warpSpeed, b.warpSpeed); m.warpScale = l(a.warpScale, b.warpScale); m.ripple = l(a.ripple, b.ripple)
        m.centerX = l(a.centerX, b.centerX); m.centerY = l(a.centerY, b.centerY); m.driftX = l(a.driftX, b.driftX); m.driftY = l(a.driftY, b.driftY)
        m.decay = l(a.decay, b.decay); m.hueShift = l(a.hueShift, b.hueShift); m.waveScale = l(a.waveScale, b.waveScale); m.waveGlow = l(a.waveGlow, b.waveGlow); m.beatRing = l(a.beatRing, b.beatRing)
        return m
    }
}

public struct VisualizerScene {
    /// Turkish name; the interface translates it.
    public let name: String
    let wave: VisualizerWave, mirror: VisualizerMirror, wrap: Bool, hueSpeed: Double
    let motion: (VisualizerInput) -> VisualizerMotion

    public static let all: [VisualizerScene] = [
        VisualizerScene(name: "Tünel", wave: .circle, mirror: .none, wrap: false, hueSpeed: 0.035) { i in
            var m = VisualizerMotion(); m.zoom = 1.032 + 0.03 * i.bass + 0.03 * i.pulse; m.rotation = 0.004 * sin(i.time * 0.21); m.warp = 0.35; m.warpSpeed = 1; m.warpScale = 1
            m.decay = 0.972; m.hueShift = 0.004; m.waveScale = 1 + 0.6 * i.energy; m.waveGlow = 1; m.beatRing = 0.8; return m },
        VisualizerScene(name: "Girdap", wave: .stereo, mirror: .none, wrap: true, hueSpeed: 0.05) { i in
            var m = VisualizerMotion(); m.zoom = 1.008 + 0.01 * i.bass; m.swirl = 0.045 + 0.035 * i.mid; m.rotation = 0.006; m.warp = 0.2; m.warpSpeed = 0.7; m.warpScale = 1.4
            m.decay = 0.968; m.hueShift = 0.006; m.waveScale = 1.1; m.waveGlow = 1; m.beatRing = 0.4; return m },
        VisualizerScene(name: "Dalgalanma", wave: .line, mirror: .horizontal, wrap: false, hueSpeed: 0.03) { i in
            var m = VisualizerMotion(); m.zoom = 1.004 + 0.02 * i.bass; m.ripple = 1 + 0.8 * i.treble; m.warp = 0.25; m.warpSpeed = 0.8; m.warpScale = 1
            m.decay = 0.962; m.hueShift = 0.003; m.waveScale = 1.2; m.waveGlow = 1.1; m.beatRing = 0.3; return m },
        VisualizerScene(name: "Bulutsu", wave: .dots, mirror: .none, wrap: true, hueSpeed: 0.07) { i in
            var m = VisualizerMotion(); m.zoom = 0.988 - 0.01 * i.bass; m.warp = 1.3 + 0.6 * i.mid; m.warpSpeed = 0.55; m.warpScale = 1.6
            m.driftX = 0.25 * sin(i.time * 0.17); m.driftY = 0.2 * cos(i.time * 0.13); m.decay = 0.984; m.hueShift = 0.009; m.waveScale = 1; m.waveGlow = 1.5; m.beatRing = 0.35; return m },
        VisualizerScene(name: "Kaleydoskop", wave: .stereo, mirror: .quad, wrap: false, hueSpeed: 0.06) { i in
            var m = VisualizerMotion(); m.zoom = 1.02 + 0.025 * i.bass; m.rotation = 0.012 * sin(i.time * 0.15) + 0.004; m.warp = 0.5; m.warpSpeed = 1.2; m.warpScale = 1.2
            m.decay = 0.95; m.hueShift = 0.008; m.waveScale = 1.2; m.waveGlow = 0.6; m.beatRing = 0.4; return m },
        VisualizerScene(name: "Yörünge", wave: .circle, mirror: .none, wrap: false, hueSpeed: 0.04) { i in
            var m = VisualizerMotion(); m.zoom = 1.024 + 0.02 * i.bass; m.rotation = 0.018 + 0.01 * i.mid; m.centerX = 0.12 * sin(i.time * 0.4); m.centerY = 0.08 * cos(i.time * 0.33)
            m.warp = 0.3; m.warpSpeed = 1; m.warpScale = 1; m.decay = 0.97; m.hueShift = 0.005; m.waveScale = 0.9 + 0.5 * i.energy; m.waveGlow = 1; m.beatRing = 0.7; return m },
        VisualizerScene(name: "Akıntı", wave: .line, mirror: .none, wrap: true, hueSpeed: 0.045) { i in
            var m = VisualizerMotion(); m.zoom = 1.0; m.driftY = -1.1 - 0.8 * i.bass; m.driftX = 0.3 * sin(i.time * 0.3); m.warp = 0.9; m.warpSpeed = 0.9; m.warpScale = 1.3
            m.decay = 0.976; m.hueShift = 0.006; m.waveScale = 1.1; m.waveGlow = 1; m.beatRing = 0.3; return m },
        VisualizerScene(name: "Nabız", wave: .circle, mirror: .quad, wrap: false, hueSpeed: 0.08) { i in
            var m = VisualizerMotion(); m.zoom = 1.05 + 0.06 * i.pulse; m.zoomRadial = 0.7; m.rotation = 0.002; m.warp = 0.15; m.warpSpeed = 1; m.warpScale = 1
            m.decay = 0.93; m.hueShift = 0.012; m.waveScale = 1.4 + 0.6 * i.energy; m.waveGlow = 1.3; m.beatRing = 1.2; return m },
    ]
}

/// Bass onsets well above the recent average, at most about four per second.
public final class VisualizerBeat {
    var average = 0.0, since = 1.0, last = 0.0
    public private(set) var pulse = 0.0, energy = 0.0
    public init() {}
    public func step(_ bassIn: Double, _ levelIn: Double, _ dtIn: Double) -> Bool {
        let bass = bassIn.isFinite ? bassIn.clamped(0, 1) : 0, level = levelIn.isFinite ? levelIn.clamped(0, 1) : 0, dt = dtIn.isFinite ? dtIn.clamped(0, 0.1) : 0
        since += dt; energy += (level - energy) * (1 - exp(-dt / 0.25))
        // Only a rise counts, so the decaying tail of one kick is not a second beat.
        let beat = since > 0.24 && bass > 0.18 && bass > average * 1.3 + 0.04 && bass - last > 0.025; last = bass
        average += (bass - average) * (1 - exp(-dt / 0.9))
        pulse *= exp(-dt / 0.18); if beat { since = 0; pulse = 1 }
        return beat
    }
}

/// Small seeded generator: scene choices and ring sizes need no system randomness and no allocation.
struct VisualizerRandom {
    var state: UInt64
    init(_ seed: UInt64) { state = seed == 0 ? UInt64.random(in: 1...UInt64.max) : seed }
    mutating func next() -> UInt64 { state ^= state << 13; state ^= state >> 7; state ^= state << 17; return state }
    mutating func double() -> Double { Double(next() >> 11) / Double(1 << 53) }
    mutating func int(_ n: Int) -> Int { Int(next() % UInt64(max(1, n))) }
}

public final class FeedbackVisualizer {
    static let gridX = 40, gridY = 24
    public let width: Int, height: Int
    /// BGRA, premultiplied, one UInt32 per pixel (B | G<<8 | R<<16 | A<<24), refreshed by every frame.
    public let pixels: UnsafeMutablePointer<UInt32>
    var current: UnsafeMutablePointer<Float>, previous: UnsafeMutablePointer<Float>
    let nodeU: UnsafeMutablePointer<Float>, nodeV: UnsafeMutablePointer<Float>
    let cellX: UnsafeMutablePointer<Int32>, cellY: UnsafeMutablePointer<Int32>
    let weightX: UnsafeMutablePointer<Float>, weightY: UnsafeMutablePointer<Float>
    let vignette: UnsafeMutablePointer<Float>
    let wavePoints: UnsafeMutablePointer<Float>
    static let tone: UnsafeMutablePointer<UInt8> = {
        // Soft highlight roll-off: values above 1 approach white instead of clipping.
        let lut = UnsafeMutablePointer<UInt8>.allocate(capacity: 4096)
        for i in 0..<4096 { let c = Double(i) / 1023; let v = (1 - exp(-1.9 * c)) / (1 - exp(-1.9 * 1.6)); lut[i] = UInt8((v.clamped(0, 1) * 255).rounded()) }
        return lut
    }()
    var beat = VisualizerBeat()
    var random: VisualizerRandom
    /// Lines keep their share of the screen at any resolution: about 1 pixel at 640 wide.
    let stroke: Float
    public private(set) var time = 0.0
    var sceneTime = 0.0, blend = 1.0, bass = 0.0, mid = 0.0, treble = 0.0, hueOffset = 0.0
    public private(set) var sceneIndex: Int
    var previousScene: Int
    var waveScale: Float = 1
    public var scene: VisualizerScene { VisualizerScene.all[sceneIndex] }
    public var blending: Bool { blend < 1 }
    var silentSeconds = 0.0
    /// No samples for 3.5 s: every scene's trails have faded to black by then (checked by the
    /// self-test), so the picture no longer changes and the display link can stop.
    public var settled: Bool { silentSeconds >= 3.5 }
    public var pulse: Double { beat.pulse }
    /// Scenes change on their own after this long, at the next beat or at most 9 s later.
    public var sceneSeconds = 24.0
    public var autoAdvance = true
    /// Reduce Motion: scene changes cut instead of crossfading over 2.6 s.
    public var instantScenes = false
    /// Raised on the rendering thread when the scene changes.
    public var sceneChanged: ((Int) -> Void)?
    /// Threads for one frame; 1 costs the least CPU in total.
    public var parallelism = 1
    /// Wall time of the last frame's stages, for diagnostics and tests.
    public private(set) var warpMs = 0.0, drawMs = 0.0, composeMs = 0.0

    public init(width: Int, height: Int, seed: UInt64 = 0) {
        self.width = width.clamped(32, 1280); self.height = height.clamped(18, 720)
        let w = self.width, h = self.height, n = w * h
        random = VisualizerRandom(seed)
        func floats(_ c: Int) -> UnsafeMutablePointer<Float> { let p = UnsafeMutablePointer<Float>.allocate(capacity: c); p.initialize(repeating: 0, count: c); return p }
        current = floats(n * 3); previous = floats(n * 3)
        pixels = .allocate(capacity: n); pixels.initialize(repeating: 0xFF00_0000, count: n)
        let nodes = (Self.gridX + 1) * (Self.gridY + 1)
        nodeU = floats(nodes); nodeV = floats(nodes)
        cellX = .allocate(capacity: w); cellY = .allocate(capacity: h); weightX = floats(w); weightY = floats(h)
        for x in 0..<w { let g = (Double(x) + 0.5) / Double(w) * Double(Self.gridX); let c = min(Self.gridX - 1, Int(g)); cellX[x] = Int32(c); weightX[x] = Float(g - Double(c)) }
        for y in 0..<h { let g = (Double(y) + 0.5) / Double(h) * Double(Self.gridY); let c = min(Self.gridY - 1, Int(g)); cellY[y] = Int32(c); weightY[y] = Float(g - Double(c)) }
        // A soft vignette keeps the edges, and the controls at the bottom, calm.
        vignette = floats(n)
        for y in 0..<h {
            for x in 0..<w {
                let dx = (Double(x) + 0.5) / Double(w) - 0.5, dy = (Double(y) + 0.5) / Double(h) - 0.5
                let r = (dx * dx * 1.2 + dy * dy).squareRoot(); let bottom = (((Double(y) + 0.5) / Double(h) - 0.72) / 0.28).clamped(0, 1)
                vignette[y * w + x] = Float((1.12 - r * 0.9).clamped(0, 1) * (1 - 0.45 * bottom * bottom))
            }
        }
        wavePoints = floats(512 * 2)
        sceneIndex = random.int(VisualizerScene.all.count); previousScene = sceneIndex; hueOffset = random.double()
        stroke = max(1, Float(w) / 640)
    }
    private var pool: BandPool?
    deinit {
        pool?.stop()
        current.deallocate(); previous.deallocate(); pixels.deallocate(); nodeU.deallocate(); nodeV.deallocate()
        cellX.deallocate(); cellY.deallocate(); weightX.deallocate(); weightY.deallocate(); vignette.deallocate(); wavePoints.deallocate()
    }

    /// The same visualizer at another resolution: scene, motion and beat state carry over and the
    /// current image is resampled, so nothing jumps.
    public func resized(width w2: Int, height h2: Int) -> FeedbackVisualizer {
        let next = FeedbackVisualizer(width: w2, height: h2, seed: 1)
        next.parallelism = parallelism; next.random = random; next.beat = beat; next.time = time; next.sceneTime = sceneTime; next.blend = blend
        next.bass = bass; next.mid = mid; next.treble = treble; next.hueOffset = hueOffset; next.sceneIndex = sceneIndex; next.previousScene = previousScene
        next.sceneSeconds = sceneSeconds; next.autoAdvance = autoAdvance; next.instantScenes = instantScenes; next.sceneChanged = sceneChanged
        for y in 0..<next.height {
            for x in 0..<next.width {
                let u = (Float(x) + 0.5) * Float(width) / Float(next.width) - 0.5, v = (Float(y) + 0.5) * Float(height) / Float(next.height) - 0.5
                let x0 = Int(u.rounded(.down)).clamped(0, width - 1), y0 = Int(v.rounded(.down)).clamped(0, height - 1), x1 = min(x0 + 1, width - 1), y1 = min(y0 + 1, height - 1)
                let ax = (u - Float(x0)).clamped(0, 1), ay = (v - Float(y0)).clamped(0, 1); let o = (y * next.width + x) * 3
                for c in 0..<3 {
                    let top = current[(y0 * width + x0) * 3 + c] * (1 - ax) + current[(y0 * width + x1) * 3 + c] * ax
                    let low = current[(y1 * width + x0) * 3 + c] * (1 - ax) + current[(y1 * width + x1) * 3 + c] * ax
                    next.current[o + c] = top * (1 - ay) + low * ay
                }
            }
        }
        return next
    }

    public func selectNext() { select(sceneIndex + 1) }
    public func selectPrevious() { select(sceneIndex - 1) }
    public func select(_ index: Int) {
        let n = VisualizerScene.all.count, i = ((index % n) + n) % n
        guard i != sceneIndex else { return }
        previousScene = sceneIndex; sceneIndex = i; blend = instantScenes ? 1 : 0; sceneTime = 0; sceneChanged?(i)
    }

    /// One frame. `left`/`right` hold the latest `count` samples (right may equal left for mono).
    public func render(_ left: UnsafePointer<Float>, _ right: UnsafePointer<Float>, count: Int, channels: Int, sampleRate: Int, dt dtIn: Double) {
        let dt = dtIn.isFinite ? dtIn.clamped(0, 0.1) : 0
        time += dt; sceneTime += dt
        // Trails add up every frame's lines; above 60 fps each frame draws them weaker in proportion,
        // so the image looks the same at any frame rate.
        waveScale = Float((dt * 60).clamped(0.2, 1))
        let bands = count > 0 && sampleRate >= 8000 ? FullscreenAura.bands(left, right, count: count, channels: channels, sampleRate: sampleRate) : AuraBands()
        func follow(_ c: Double, _ t: Double, _ attack: Double, _ release: Double) -> Double { c + (t - c) * (1 - exp(-dt / (t > c ? attack : release))) }
        bass = follow(bass, bands.bass, 0.04, 0.25); mid = follow(mid, bands.mid, 0.05, 0.3); treble = follow(treble, bands.treble, 0.03, 0.2)
        let onset = beat.step(bands.bass, (bands.bass + bands.mid + bands.treble) / 3, dt)
        if autoAdvance && blend >= 1 && (sceneTime > sceneSeconds && onset || sceneTime > sceneSeconds + 9) {
            let n = random.int(VisualizerScene.all.count - 1); select(n >= sceneIndex ? n + 1 : n)
        }
        if blend < 1 { blend = min(1, blend + dt / 2.6) }
        let w = blend * blend * (3 - 2 * blend)
        let input = VisualizerInput(time: time, bass: bass, mid: mid, treble: treble, energy: beat.energy, pulse: beat.pulse)
        let a = VisualizerScene.all[previousScene], b = scene
        let motion = w >= 1 ? b.motion(input) : VisualizerMotion.lerp(a.motion(input), b.motion(input), w)
        swap(&previous, &current)
        let t0 = DispatchTime.now().uptimeNanoseconds
        buildMesh(motion, dt)
        warp(motion, wrap: w > 0.5 ? b.wrap : a.wrap, dt)
        let t1 = DispatchTime.now().uptimeNanoseconds
        let hueBase = hueOffset + time * (a.hueSpeed + (b.hueSpeed - a.hueSpeed) * w) + bass * 0.08
        // Without samples (paused, stopped) nothing new is drawn, so the trails fade to black and the
        // display can stop asking for frames.
        if count > 0 {
            if w < 1 { drawWave(a.wave, left, right, count, channels, motion, hueBase, 1 - w) }
            drawWave(b.wave, left, right, count, channels, motion, hueBase, w)
        }
        silentSeconds = count > 0 ? 0 : silentSeconds + dt
        if count > 0 && onset && motion.beatRing > 0 {
            ring(Double(width) / 2 + motion.centerX * Double(width), Double(height) / 2 + motion.centerY * Double(height), Double(height) * (0.08 + 0.12 * random.double()), hueBase + 0.5, Float(0.55 * motion.beatRing))
        }
        let t2 = DispatchTime.now().uptimeNanoseconds
        compose(a.mirror, b.mirror, Float(w))
        let t3 = DispatchTime.now().uptimeNanoseconds
        warpMs = Double(t1 - t0) / 1e6; drawMs = Double(t2 - t1) / 1e6; composeMs = Double(t3 - t2) / 1e6
    }

    func buildMesh(_ m: VisualizerMotion, _ dt: Double) {
        let frames = dt * 60, aspect = Double(width) / Double(height)
        let zoom = pow(max(0.5, m.zoom), frames), rotation = m.rotation * frames, swirl = m.swirl * frames
        for j in 0...Self.gridY {
            for i in 0...Self.gridX {
                let px = (Double(i) / Double(Self.gridX) - 0.5 - m.centerX) * aspect, py = Double(j) / Double(Self.gridY) - 0.5 - m.centerY
                let r = (px * px + py * py).squareRoot()
                var z = zoom; if m.zoomRadial != 0 { z = pow(zoom, 1 + m.zoomRadial * (r * 1.6 - 0.5)) }
                if m.ripple != 0 { z *= 1 + m.ripple * 0.012 * sin(r * 22 - time * 3.6) * frames }
                let angle = -(rotation + swirl * max(0, 1 - r * 1.4)); let c = cos(angle), s = sin(angle)
                var sx = (px * c - py * s) / z, sy = (px * s + py * c) / z
                sx += m.warp * 0.006 * frames * sin(time * m.warpSpeed * 1.13 + py * m.warpScale * 6.1 + 1.3)
                sy += m.warp * 0.006 * frames * cos(time * m.warpSpeed * 0.91 + px * m.warpScale * 5.3)
                sx += m.driftX * 0.004 * frames; sy += m.driftY * 0.004 * frames
                let k = j * (Self.gridX + 1) + i
                nodeU[k] = Float((sx / aspect + 0.5 + m.centerX) * Double(width) - 0.5); nodeV[k] = Float((sy + 0.5 + m.centerY) * Double(height) - 0.5)
            }
        }
    }

    /// Runs `row` for every row, in a few large bands when more than one thread is allowed.
    enum Stage: Int { case warp, composeMirrored, compose }
    /// Runs one stage over `count` rows, split across the band threads. The row bodies are methods and
    /// the frame's parameters are fields, so handing out a frame allocates nothing (closures that capture
    /// would be boxed on the heap; DispatchQueue.concurrentPerform also allocates on every call).
    func rows(_ count: Int, _ stage: Stage) {
        let bands = parallelism.clamped(1, max(1, count))
        if bands == 1 { for y in 0..<count { row(stage, y) }; return }
        if pool?.helpers != bands - 1 { pool?.stop(); pool = BandPool(helpers: bands - 1) { [unowned self] stage, y in row(Stage(rawValue: stage)!, y) } }
        pool!.rows(count, bands: bands, stage: stage.rawValue)
    }
    @inline(__always) func row(_ stage: Stage, _ y: Int) {
        switch stage {
        case .warp: warpRow(y)
        case .composeMirrored: composeMirroredRow(y)
        case .compose: composeRow(y)
        }
    }

    func warp(_ m: VisualizerMotion, wrap: Bool, _ dt: Double) {
        let frames = dt * 60, decay = Float(pow(m.decay.clamped(0.5, 0.999), frames))
        // Rotate colours around the grey axis, a little each frame.
        let angle = m.hueShift * frames * Double.pi * 2, c = cos(angle), s = sin(angle), k = (1 - c) / 3, q = (1 / 3.0).squareRoot() * s
        let m00 = Float(c + k) * decay, m01 = Float(k - q) * decay, m02 = Float(k + q) * decay
        let m10 = Float(k + q) * decay, m11 = Float(c + k) * decay, m12 = Float(k - q) * decay
        let m20 = Float(k - q) * decay, m21 = Float(k + q) * decay, m22 = Float(c + k) * decay
        // The haze removed per frame scales with the frame's length, like the decay.
        let haze = Float(0.0015 * frames.clamped(0, 6))
        warpMatrix = (m00, m01, m02, m10, m11, m12, m20, m21, m22); warpHaze = haze; warpWrap = wrap
        rows(height, .warp)
    }
    private var warpMatrix: (Float, Float, Float, Float, Float, Float, Float, Float, Float) = (1, 0, 0, 0, 1, 0, 0, 0, 1)
    private var warpHaze: Float = 0, warpWrap = false
    @inline(__always) func warpRow(_ y: Int) {
        let (m00, m01, m02, m10, m11, m12, m20, m21, m22) = warpMatrix, haze = warpHaze, wrap = warpWrap
        let width = width, height = height, src = previous, dst = current, nu = nodeU, nv = nodeV, cx = cellX, wx = weightX, cy = cellY, wy = weightY
        let gx = Self.gridX
        do {
            // Interpolate the mesh vertically once per row; per pixel only along x.
            withUnsafeTemporaryAllocation(of: Float.self, capacity: (gx + 1) * 2) { buf in
                let rowU = buf.baseAddress!, rowV = rowU + gx + 1
                let cell = Int(cy[y]), fy = wy[y], top = cell * (gx + 1), bottom = top + gx + 1
                for i in 0...gx { rowU[i] = nu[top + i] + (nu[bottom + i] - nu[top + i]) * fy; rowV[i] = nv[top + i] + (nv[bottom + i] - nv[top + i]) * fy }
                var o = y * width * 3
                for x in 0..<width {
                    let col = Int(cx[x]), fx = wx[x]
                    let u = rowU[col] + (rowU[col + 1] - rowU[col]) * fx, v = rowV[col] + (rowV[col + 1] - rowV[col]) * fx
                    var x0 = Int(u.rounded(.down)), y0 = Int(v.rounded(.down)); let ax = u - Float(x0), ay = v - Float(y0); var x1: Int, y1: Int
                    if wrap {
                        x0 = Self.wrapIndex(x0, width); y0 = Self.wrapIndex(y0, height); x1 = x0 + 1 == width ? 0 : x0 + 1; y1 = y0 + 1 == height ? 0 : y0 + 1
                    } else {
                        x1 = min(max(x0 + 1, 0), width - 1); y1 = min(max(y0 + 1, 0), height - 1); x0 = min(max(x0, 0), width - 1); y0 = min(max(y0, 0), height - 1)
                    }
                    let i00 = (y0 * width + x0) * 3, i10 = (y0 * width + x1) * 3, i01 = (y1 * width + x0) * 3, i11 = (y1 * width + x1) * 3
                    let w00 = (1 - ax) * (1 - ay), w10 = ax * (1 - ay), w01 = (1 - ax) * ay, w11 = ax * ay
                    let r = src[i00] * w00 + src[i10] * w10 + src[i01] * w01 + src[i11] * w11
                    let g = src[i00 + 1] * w00 + src[i10 + 1] * w10 + src[i01 + 1] * w01 + src[i11 + 1] * w11
                    let b = src[i00 + 2] * w00 + src[i10 + 2] * w10 + src[i01 + 2] * w01 + src[i11 + 2] * w11
                    // Subtract a little so trails reach true black instead of a faint haze.
                    dst[o] = max(0, r * m00 + g * m01 + b * m02 - haze); dst[o + 1] = max(0, r * m10 + g * m11 + b * m12 - haze); dst[o + 2] = max(0, r * m20 + g * m21 + b * m22 - haze)
                    o += 3
                }
            }
        }
    }
    @inline(__always) static func wrapIndex(_ value: Int, _ size: Int) -> Int {
        if value >= 0 && value < size { return value }
        let v = value % size; return v < 0 ? v + size : v
    }

    static func hue(_ hIn: Double, _ saturation: Double = 0.85) -> (Float, Float, Float) {
        let h = (hIn.truncatingRemainder(dividingBy: 1) + 1).truncatingRemainder(dividingBy: 1) * 6
        let sector = Int(h), f = h - Double(sector), p = Float(1 - saturation), qv = Float(1 - saturation * f), t = Float(1 - saturation * (1 - f))
        switch sector { case 0: return (1, t, p); case 1: return (qv, 1, p); case 2: return (p, 1, t); case 3: return (p, qv, 1); case 4: return (t, p, 1); default: return (1, p, qv) }
    }

    @inline(__always) func splat(_ x: Float, _ y: Float, _ r: Float, _ g: Float, _ b: Float) {
        let fx = x.rounded(.down), fy = y.rounded(.down)
        guard fx >= 0, fy >= 0, fx < Float(width - 1), fy < Float(height - 1) else { return }
        let x0 = Int(fx), y0 = Int(fy), ax = x - fx, ay = y - fy
        @inline(__always) func add(_ px: Int, _ py: Int, _ weight: Float) { let o = (py * width + px) * 3; current[o] += r * weight; current[o + 1] += g * weight; current[o + 2] += b * weight }
        add(x0, y0, (1 - ax) * (1 - ay)); add(x0 + 1, y0, ax * (1 - ay)); add(x0, y0 + 1, (1 - ax) * ay); add(x0 + 1, y0 + 1, ax * ay)
    }

    func line(_ x0: Float, _ y0: Float, _ x1: Float, _ y1: Float, _ rIn: Float, _ gIn: Float, _ bIn: Float) {
        // Splats 0.35 px apart, each weaker in proportion, so the line is even instead of beading where
        // the spacing beats against the pixel grid.
        let dx = x1 - x0, dy = y1 - y0, length = (dx * dx + dy * dy).squareRoot()
        let steps = min(max(Int(length / 0.35), 1), 3200)
        let r = rIn * 0.5, g = gIn * 0.5, b = bIn * 0.5
        // Wider lines at higher resolutions: parallel passes about 0.9 px apart.
        let passes = max(1, Int(stroke.rounded())); let nx = length > 0 ? -dy / length : 0, ny = length > 0 ? dx / length : 0
        for p in 0..<passes {
            let offset = (Float(p) - Float(passes - 1) / 2) * 0.9, ox = nx * offset, oy = ny * offset
            for i in 0...steps { let t = Float(i) / Float(steps); splat(x0 + dx * t + ox, y0 + dy * t + oy, r, g, b) }
        }
    }

    func drawWave(_ wave: VisualizerWave, _ left: UnsafePointer<Float>, _ rightIn: UnsafePointer<Float>, _ length: Int, _ channels: Int, _ m: VisualizerMotion, _ hueValue: Double, _ weight: Double) {
        guard weight > 0.01 else { return }
        let n = min(256, max(2, length)); let scale = Float(m.waveScale)
        var (cr, cg, cb) = Self.hue(hueValue); let intensity = Float(0.5 * m.waveGlow * weight) * waveScale; cr *= intensity; cg *= intensity; cb *= intensity
        let right = channels > 1 ? rightIn : left
        @inline(__always) func sample(_ s: UnsafePointer<Float>, _ i: Int) -> Float {
            guard length > 0 else { return 0 }
            let v = s[i * (length - 1) / max(1, n - 1)]; return v.isFinite ? min(max(v, -1), 1) : 0
        }
        let fw = Float(width), fh = Float(height)
        let centerX = fw / 2 + Float(m.centerX) * fw, centerY = fh / 2 + Float(m.centerY) * fh
        var count = 0
        for i in 0..<n {
            let l = sample(left, i), r = sample(right, i); var x: Float, y: Float
            switch wave {
            case .line: x = Float(i) / Float(n - 1) * fw; y = centerY + (l + r) * 0.5 * fh * 0.3 * scale
            case .stereo: x = centerX + l * fh * 0.42 * scale; y = centerY - r * fh * 0.42 * scale
            default:
                let angle = Double(i) / Double(n) * Double.pi * 2
                let radius = fh * (0.2 + 0.08 * Float(bass)) + (l + r) * 0.5 * fh * 0.12 * scale
                x = centerX + Float(cos(angle)) * radius; y = centerY + Float(sin(angle)) * radius
            }
            wavePoints[count * 2] = x; wavePoints[count * 2 + 1] = y; count += 1
        }
        if wave == .dots {
            let s = stroke * 0.7
            for i in 0..<count {
                let x = wavePoints[i * 2], y = wavePoints[i * 2 + 1]
                splat(x, y, cr * 3, cg * 3, cb * 3)
                splat(x + s, y, cr * 1.5, cg * 1.5, cb * 1.5); splat(x, y + s, cr * 1.5, cg * 1.5, cb * 1.5)
                splat(x - s, y, cr * 1.5, cg * 1.5, cb * 1.5); splat(x, y - s, cr * 1.5, cg * 1.5, cb * 1.5)
            }
            return
        }
        for i in 1..<count { line(wavePoints[i * 2 - 2], wavePoints[i * 2 - 1], wavePoints[i * 2], wavePoints[i * 2 + 1], cr, cg, cb) }
        if wave == .circle { line(wavePoints[count * 2 - 2], wavePoints[count * 2 - 1], wavePoints[0], wavePoints[1], cr, cg, cb) }
    }

    func ring(_ cx: Double, _ cy: Double, _ radius: Double, _ hueValue: Double, _ intensity: Float) {
        var (r, g, b) = Self.hue(hueValue, 0.7); r *= intensity; g *= intensity; b *= intensity
        let steps = min(max(Int(radius * 2 * Double.pi / 0.8), 24), 6000), passes = max(1, Int(stroke.rounded()))
        for p in 0..<passes {
            let rr = radius + (Double(p) - Double(passes - 1) / 2) * 0.9
            for i in 0..<steps { let a = Double(i) * Double.pi * 2 / Double(steps); splat(Float(cx + cos(a) * rr), Float(cy + sin(a) * rr), r, g, b) }
        }
    }

    @inline(__always) static func toneIndex(_ v: Float) -> Int { v > 0 ? (v < 4095 ? Int(v) : 4095) : 0 }
    @inline(__always) static func pack(_ r: Float, _ g: Float, _ b: Float, _ vig: Float, _ t: UnsafeMutablePointer<UInt8>) -> UInt32 {
        let v = vig * 1023
        return UInt32(t[toneIndex(b * v)]) | UInt32(t[toneIndex(g * v)]) << 8 | UInt32(t[toneIndex(r * v)]) << 16 | 0xFF00_0000
    }
    @inline(__always) func mirrored(_ mirror: VisualizerMirror, _ x: Int, _ y: Int) -> (Float, Float, Float) {
        let img = current, i = (y * width + x) * 3
        var r = img[i], g = img[i + 1], b = img[i + 2]
        if mirror == .none { return (r, g, b) }
        let j = (y * width + width - 1 - x) * 3
        r = max(r, img[j]); g = max(g, img[j + 1]); b = max(b, img[j + 2])
        if mirror == .quad {
            let my = height - 1 - y, k = (my * width + x) * 3, l = (my * width + width - 1 - x) * 3
            r = max(r, max(img[k], img[l])); g = max(g, max(img[k + 1], img[l + 1])); b = max(b, max(img[k + 2], img[l + 2]))
        }
        return (r, g, b)
    }

    /// Tone-maps the float image into `pixels`. Mirrors keep the brightest of the symmetric pixels, so
    /// everything drawn shows in every quarter; mirror changes crossfade while scenes blend.
    func compose(_ from: VisualizerMirror, _ to: VisualizerMirror, _ weight: Float) {
        let width = width, height = height, out = pixels, vig = vignette, img = current, lut = Self.tone
        let single = from == to || weight >= 1
        composeFrom = from; composeTo = to; composeWeight = weight; composeSingle = single
        if to != .none && single {
            // A settled mirrored scene computes each group of symmetric pixels once.
            rows(to == .quad ? (height + 1) / 2 : height, .composeMirrored)
            return
        }
        rows(height, .compose)
    }
    private var composeFrom = VisualizerMirror.none, composeTo = VisualizerMirror.none, composeWeight: Float = 1, composeSingle = true
    @inline(__always) func composeMirroredRow(_ y: Int) {
        let width = width, height = height, out = pixels, vig = vignette, lut = Self.tone, to = composeTo, quad = to == .quad
        do {
                let half = (width + 1) / 2, my = height - 1 - y
                for x in 0..<half {
                    let mx = width - 1 - x; let (r, g, b) = mirrored(to, x, y)
                    out[y * width + x] = Self.pack(r, g, b, vig[y * width + x], lut); if mx != x { out[y * width + mx] = Self.pack(r, g, b, vig[y * width + mx], lut) }
                    if quad && my != y { out[my * width + x] = Self.pack(r, g, b, vig[my * width + x], lut); if mx != x { out[my * width + mx] = Self.pack(r, g, b, vig[my * width + mx], lut) } }
                }
        }
    }
    @inline(__always) func composeRow(_ y: Int) {
        let width = width, out = pixels, vig = vignette, img = current, lut = Self.tone
        let from = composeFrom, to = composeTo, weight = composeWeight, single = composeSingle
        do {
            var p = y * width
            if single && to == .none {
                // Most scenes: no mirror, no blend. One pass, one 32-bit write per pixel.
                var i = p * 3
                for _ in 0..<width { out[p] = Self.pack(img[i], img[i + 1], img[i + 2], vig[p], lut); p += 1; i += 3 }
                return
            }
            for x in 0..<width {
                var (r, g, b) = mirrored(to, x, y)
                if !single { let (ar, ag, ab) = mirrored(from, x, y); r = ar + (r - ar) * weight; g = ag + (g - ag) * weight; b = ab + (b - ab) * weight }
                out[p] = Self.pack(r, g, b, vig[p], lut); p += 1
            }
        }
    }

    /// Average output brightness 0…1, for tests and diagnostics.
    public func meanBrightness() -> Double {
        var sum = 0
        for i in 0..<(width * height) { let p = pixels[i]; sum += Int(p & 0xFF) + Int((p >> 8) & 0xFF) + Int((p >> 16) & 0xFF) }
        return Double(sum) / Double(width * height * 3 * 255)
    }
}

/// Fixed helper threads that split one frame's rows: the caller runs band 0, each helper one more band.
/// The handler is stored once; a frame is handed out with plain fields and semaphores.
final class BandPool: @unchecked Sendable {
    let helpers: Int
    private let handler: (Int, Int) -> Void
    private var count = 0, bands = 1, stage = 0
    private var stopping = false
    private let starts: [DispatchSemaphore]
    private let done = DispatchSemaphore(value: 0)
    init(helpers: Int, handler: @escaping (Int, Int) -> Void) {
        self.helpers = helpers; self.handler = handler
        starts = (0..<helpers).map { _ in DispatchSemaphore(value: 0) }
        for i in 0..<helpers {
            let t = Thread { [self] in
                while true {
                    starts[i].wait()
                    if stopping { return }
                    band(i + 1)
                    done.signal()
                }
            }
            t.name = "Faemyr visualizer band \(i + 1)"; t.qualityOfService = .userInitiated
            t.start()
        }
    }
    private func band(_ band: Int) {
        let count = count, bands = bands, stage = stage
        for y in band * count / bands..<(band + 1) * count / bands { handler(stage, y) }
    }
    func rows(_ count: Int, bands: Int, stage: Int) {
        self.count = count; self.bands = bands; self.stage = stage
        for s in starts { s.signal() }
        band(0)
        for _ in 0..<helpers { done.wait() }
    }
    /// The threads end; the handler (and what it holds) is released with them.
    func stop() { stopping = true; for s in starts { s.signal() } }
}
