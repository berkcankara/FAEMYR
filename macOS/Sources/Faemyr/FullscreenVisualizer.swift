import SwiftUI
import AppKit
import QuartzCore
import IOSurface
import IOKit.ps
import FaemyrCore

// Fullscreen visualizer mode (FullscreenVisualizer.cs, FullscreenVisualizerLyrics.cs, 0.10.55): the
// feedback visualizer fills the screen in place of the cover and lyrics; the player stays, the top
// buttons fade with the cursor, and the lyrics can open beside it on a frosted panel.
//
// Signal path: the visualizer reads the copy the output unit's post-render notify already makes for the
// player visualizers (ScopeBuffer.capture). It adds no node to the audio graph, never writes samples and
// never waits for the audio thread.

/// Hosts the frames: a display link bound to the window's screen hands the newest samples to the
/// rendering thread and shows each finished frame through two IOSurfaces that are allocated once.
final class VisualizerHostView: NSView {
    weak var model: AppModel?
    var playing = false
    var onScene: ((Int) -> Void)?
    private(set) var worker: VisualizerWorker?
    private var link: CADisplayLink?
    private var surfaces: [IOSurface] = []
    private var front = 0
    private let left = UnsafeMutablePointer<Float>.allocate(capacity: VisualizerWorker.maxSamples)
    private let right = UnsafeMutablePointer<Float>.allocate(capacity: VisualizerWorker.maxSamples)
    private var lastFrame: CFTimeInterval = 0, lastPower: CFTimeInterval = 0, lastTick: CFTimeInterval = 0
    private var appliedFps: Float = 0
    private var late = false
    private var observers: [NSObjectProtocol] = []
    /// The scene this Mac showed last, and the rate it held, for the next time fullscreen opens.
    static var lastScene = -1, lastStride = 0
    /// Diagnostics: turns where the frame was not ready.
    private(set) var turns = 0, misses = 0
    var snapshotImage: CGImage?

    override init(frame: NSRect) {
        super.init(frame: frame)
        wantsLayer = true
        left.initialize(repeating: 0, count: VisualizerWorker.maxSamples); right.initialize(repeating: 0, count: VisualizerWorker.maxSamples)
    }
    required init?(coder: NSCoder) { fatalError() }
    deinit { left.deallocate(); right.deallocate() }

    override var wantsUpdateLayer: Bool { snapshotImage == nil }
    override func makeBackingLayer() -> CALayer {
        let l = CALayer()
        l.backgroundColor = NSColor.black.cgColor; l.contentsGravity = .resize; l.magnificationFilter = .linear; l.minificationFilter = .linear
        l.actions = ["contents": NSNull(), "contentsRect": NSNull(), "bounds": NSNull(), "position": NSNull()]
        return l
    }
    override func updateLayer() {}
    override func draw(_ dirtyRect: NSRect) {
        // Offscreen snapshots cannot see IOSurface layer contents; they draw the frame as an image.
        guard let img = snapshotImage, let ctx = NSGraphicsContext.current?.cgContext else { return }
        ctx.setFillColor(NSColor.black.cgColor); ctx.fill(bounds)
        ctx.interpolationQuality = .high; ctx.draw(img, in: bounds)
    }

    override func viewDidMoveToWindow() {
        super.viewDidMoveToWindow()
        for o in observers { NotificationCenter.default.removeObserver(o); NSWorkspace.shared.notificationCenter.removeObserver(o) }; observers = []
        guard let window, snapshotImage == nil else { stop(); return }
        for name in [NSWindow.didChangeOcclusionStateNotification, NSWindow.didMiniaturizeNotification, NSWindow.didDeminiaturizeNotification, NSWindow.didChangeScreenNotification] {
            observers.append(NotificationCenter.default.addObserver(forName: name, object: window, queue: .main) { [weak self] _ in MainActor.assumeIsolated { self?.updateRunning() } })
        }
        observers.append(NSWorkspace.shared.notificationCenter.addObserver(forName: NSWorkspace.accessibilityDisplayOptionsDidChangeNotification, object: nil, queue: .main) { [weak self] _ in
            MainActor.assumeIsolated { self?.worker?.reduceMotion = SystemA11y.reduceMotion }
        })
        start()
    }
    override func viewDidHide() { super.viewDidHide(); updateRunning() }
    override func viewDidUnhide() { super.viewDidUnhide(); updateRunning() }

    func start() {
        guard worker == nil, let window else { return }
        let screen = window.screen ?? NSScreen.main
        let scale = screen?.backingScaleFactor ?? 2, size = screen?.frame.size ?? CGSize(width: 1440, height: 900)
        let w = VisualizerWorker(screenWidth: size.width * scale, screenHeight: size.height * scale, scene: Self.lastScene)
        w.startStride = Self.lastStride
        w.reduceMotion = SystemA11y.reduceMotion
        w.sceneChanged = { [weak self] i in DispatchQueue.main.async { self?.onScene?(i) } }
        let maximum = w.maximumSize
        surfaces = (0..<2).compactMap { _ in
            IOSurface(properties: [.width: maximum.width, .height: maximum.height, .bytesPerElement: 4, .pixelFormat: kCVPixelFormatType_32BGRA])
        }
        worker = w; w.start()
        let l = displayLink(target: self, selector: #selector(tick(_:)))
        l.add(to: .main, forMode: .common)
        link = l; lastFrame = 0; appliedFps = 0
        onScene?(w.sceneIndex)
        updateRunning()
    }

    func stop() {
        link?.invalidate(); link = nil
        if let w = worker { Self.lastScene = w.sceneIndex; if w.stride > 0 { Self.lastStride = w.stride }; w.stop() }
        worker = nil; surfaces = []; if snapshotImage == nil { layer?.contents = nil }
    }

    /// Stops the link entirely when the picture cannot be seen (hidden, occluded, minimised) or no longer
    /// changes (paused and settled); restarts it otherwise.
    func updateRunning() {
        guard let link else { return }
        let visible = window.map { $0.occlusionState.contains(.visible) && !$0.isMiniaturized } ?? false
        let settled = !playing && (worker?.settled ?? false)
        let run = visible && !isHiddenOrHasHiddenAncestor && !settled
        if link.isPaused == run { link.isPaused = !run; if run { lastFrame = 0; lastTick = 0 } }
    }
    var isRunning: Bool { link.map { !$0.isPaused } ?? false }

    func next() { worker?.next() }
    func previous() { worker?.previous() }

    @objc func tick(_ link: CADisplayLink) {
        guard let worker, let model else { return }
        let now = link.timestamp
        let screen = window?.screen ?? NSScreen.main
        let refreshFps = Double(max(30, screen?.maximumFramesPerSecond ?? 60))
        // Every two seconds: on battery or in Low Power Mode the rate stays near 60 fps.
        if lastPower == 0 || now - lastPower > 2 {
            lastPower = now
            worker.maxFps = Self.onBattery() || ProcessInfo.processInfo.isLowPowerModeEnabled ? 60 : VisualizerRateGovernor.maxRate
        }
        worker.refreshMs = 1000 / refreshFps
        // The governor's stride becomes the link's requested rate (120 Hz on ProMotion when frames are cheap).
        let stride = worker.stride > 0 ? worker.stride : VisualizerFramePacer.strideFor(refreshMs: 1000 / refreshFps, targetMs: 1000.0 / 60)
        let fps = Float(refreshFps / Double(stride))
        if abs(fps - appliedFps) > 0.5 { appliedFps = fps; link.preferredFrameRateRange = CAFrameRateRange(minimum: min(fps, 30), maximum: fps, preferred: fps) }
        // Never faster than the chosen rate, even if the link delivers more.
        let due = lastFrame == 0 || now - lastFrame >= 1 / Double(fps) * 0.85
        if !due { if late && present(worker) { late = false }; return }
        let seconds = lastFrame == 0 ? 1.0 / Double(fps) : now - lastFrame
        lastFrame = now

        let shown = present(worker)
        late = !shown && worker.framesRendered > 0
        if late { misses += 1 }
        if worker.framesRendered > 0 { worker.reportTurn(missed: late) }
        turns += 1

        var count = 0, rate = 48000
        if model.audio.isPlaying {
            // About 40 ms of the latest output: enough for the bass bands and the waveform.
            let scopeRate = model.audio.scope.sampleRate
            let wanted = Int(scopeRate * 0.04).clamped(256, VisualizerWorker.maxSamples)
            let got = model.audio.scope.copyLatest(into: left, right, count: wanted)
            count = got.count; rate = Int(got.rate)
        }
        worker.submit(left, right, count: count, channels: 2, rate: rate, dt: seconds)
        if count == 0 && worker.settled { updateRunning() }
    }

    /// Copies the newest finished frame into the surface that is not on screen and shows it.
    private func present(_ worker: VisualizerWorker) -> Bool {
        guard surfaces.count == 2 else { return false }
        let surface = surfaces[1 - front]
        surface.lock(options: [], seed: nil)
        let size = worker.present(into: surface.baseAddress, bytesPerRow: surface.bytesPerRow, capacityWidth: surface.width, capacityHeight: surface.height)
        surface.unlock(options: [], seed: nil)
        guard let size else { return false }
        front = 1 - front
        CATransaction.begin(); CATransaction.setDisableActions(true)
        layer?.contents = surface
        // The frame fills the surface's top-left corner (rows from the top). macOS measures contentsRect from the
        // image's bottom, so the crop starts at 1 − h; y = 0 showed the unused bottom rows as a black band.
        layer?.contentsRect = Self.visibleRect(width: size.width, height: size.height, capacityWidth: surface.width, capacityHeight: surface.height)
        CATransaction.commit()
        return true
    }

    static func visibleRect(width: Int, height: Int, capacityWidth: Int, capacityHeight: Int) -> CGRect {
        let w = CGFloat(width) / CGFloat(max(1, capacityWidth)), h = CGFloat(height) / CGFloat(max(1, capacityHeight))
        return CGRect(x: 0, y: 1 - h, width: w, height: h)
    }

    static func onBattery() -> Bool {
        guard let info = IOPSCopyPowerSourcesInfo()?.takeRetainedValue(), let type = IOPSGetProvidingPowerSourceType(info)?.takeUnretainedValue() else { return false }
        return (type as String) == kIOPMBatteryPowerKey
    }

    override func mouseUp(with event: NSEvent) { next() }
    override var acceptsFirstResponder: Bool { false }
}

/// Lets the fullscreen page reach the host view (keys) without observing it.
final class VisualizerHandle { weak var host: VisualizerHostView? }

struct TitleFade { var opacity = 0.0; var y = 14.0 }

/// The lyrics beside the visualizer on a frosted panel: the picture behind is blurred and tinted with the
/// theme so the lines stay readable over any scene (FullscreenVisualizerLyrics.cs). Reduce Transparency
/// makes the panel opaque.
struct FrostedLyrics<Content: View>: View {
    @Environment(\.theme) var theme
    @Environment(\.accessibilityReduceTransparency) var systemReduceTransparency
    var reduceTransparency: Bool { systemReduceTransparency || SystemA11y.forced("transparency") }
    @Environment(\.colorSchemeContrast) var contrast
    let fontSize: Double
    let content: Content
    var body: some View {
        let shape = RoundedRectangle(cornerRadius: theme.panelRadius, style: .continuous)
        content
            .padding(EdgeInsets(top: 22, leading: 28, bottom: 22, trailing: 24))
            .background {
                if reduceTransparency { shape.fill(theme.c("Canvas")) }
                else { ZStack { shape.fill(.ultraThinMaterial); shape.fill(theme.c("Canvas").opacity(contrast == .increased ? 0.8 : 0.6)) } }
            }
            .overlay { shape.strokeBorder(theme.c("Line").opacity(contrast == .increased ? 1 : 0.7), lineWidth: contrast == .increased ? 1.5 : 1) }
            .clipShape(shape)
            .contentShape(shape)
            .accessibilityElement(children: .contain).accessibilityLabel(tr("Şarkı sözleri"))
    }
}

struct VisualizerSurface: NSViewRepresentable {
    @Environment(AppModel.self) var model
    var playing: Bool
    var onScene: (Int) -> Void
    var hostRef: (VisualizerHostView) -> Void
    func makeNSView(context: Context) -> VisualizerHostView {
        let v = VisualizerHostView(frame: .zero)
        v.model = model; v.onScene = onScene; v.playing = playing
        // Offscreen snapshots render layers, which cannot read IOSurface contents: a still image is shown.
        if Snapshot.running, let img = Self.snapshotFrame() { v.snapshotImage = img; v.layer?.contents = img }
        hostRef(v)
        return v
    }
    func updateNSView(_ v: VisualizerHostView, context: Context) {
        v.onScene = onScene
        // Playback starting again wakes a link that stopped once the picture settled.
        if v.playing != playing { v.playing = playing; v.updateRunning() }
    }
    static func dismantleNSView(_ v: VisualizerHostView, coordinator: ()) { v.stop() }

    /// Snapshots: a few seconds of synthetic music rendered directly, so the picture is the real one.
    static func snapshotFrame() -> CGImage? {
        let scene = Int(ProcessInfo.processInfo.environment["FAEMYR_SNAPSHOT_SCENE"] ?? "") ?? 0
        let v = FeedbackVisualizer(width: 960, height: 600, seed: 21); v.autoAdvance = false; v.select(scene); v.parallelism = 4
        let n = 1920, l = UnsafeMutablePointer<Float>.allocate(capacity: n), r = UnsafeMutablePointer<Float>.allocate(capacity: n)
        defer { l.deallocate(); r.deallocate() }
        for f in 0..<240 {
            for i in 0..<n {
                let t = Double(f) / 60 + Double(i) / 48000, beat = t.truncatingRemainder(dividingBy: 0.5)
                let kick = beat < 0.12 ? sin(2 * .pi * 60 * beat) * exp(-beat * 20) : 0
                l[i] = Float(0.7 * kick + 0.2 * sin(2 * .pi * 440 * t)); r[i] = Float(0.7 * kick + 0.18 * sin(2 * .pi * 554 * t))
            }
            v.render(l, r, count: n, channels: 2, sampleRate: 48000, dt: 1.0 / 60)
        }
        let data = Data(bytes: v.pixels, count: v.width * v.height * 4)
        guard let provider = CGDataProvider(data: data as CFData) else { return nil }
        return CGImage(width: v.width, height: v.height, bitsPerComponent: 8, bitsPerPixel: 32, bytesPerRow: v.width * 4, space: CGColorSpaceCreateDeviceRGB(),
                       bitmapInfo: CGBitmapInfo(rawValue: CGImageAlphaInfo.noneSkipFirst.rawValue | CGBitmapInfo.byteOrder32Little.rawValue), provider: provider, decode: nil, shouldInterpolate: true, intent: .defaultIntent)
    }
}

extension AppModel {
    /// The fullscreen toggles are remembered at once, also while the settings window is open: Cancel
    /// there keeps this choice, and other previewed settings stay unsaved (as on Windows).
    func rememberFullscreen(_ change: (inout InterfacePreferences) -> Void) {
        change(&ui)
        SettingsController.shared.rememberFullscreen(change, model: self)
    }
}

extension SettingsController {
    func rememberFullscreen(_ change: (inout InterfacePreferences) -> Void, model: AppModel) {
        if window != nil, var s = snapshot {
            change(&s.2); snapshot = s
            var stored = InterfacePreferences.load(); change(&stored); stored.save()
        } else { model.ui.save() }
    }
}

/// Glass behind the fullscreen player modules (FullscreenGlass.cs): a translucent tinted pane with frost,
/// a sheen and a specular rim (no backdrop blur, as on Windows), dense enough to keep the controls readable
/// in the light, dark and OLED themes. Over the visualizer the light behind is bright, so the tint takes
/// the densest value Windows allows. Reduce Transparency turns it into an opaque card; Increase Contrast
/// makes it denser with a clear edge.
struct GlassModule: ViewModifier {
    @Environment(\.theme) var theme
    @Environment(\.accessibilityReduceTransparency) var systemReduceTransparency
    var reduceTransparency: Bool { systemReduceTransparency || SystemA11y.forced("transparency") }
    @Environment(\.colorSchemeContrast) var contrast
    @Environment(\.fullscreenGlassBright) var bright
    let light: Bool
    /// FullscreenGlassAlpha: light 0.50…0.72, dark 0.34…0.68 depending on the light behind.
    static func tintAlpha(light: Bool, bright: Bool, increased: Bool) -> Double {
        let base = light ? (bright ? 0.72 : 0.60) : (bright ? 0.68 : 0.48)
        return increased ? min(0.9, base + 0.16) : base
    }
    func body(content: Content) -> some View {
        let shape = RoundedRectangle(cornerRadius: theme.panelRadius, style: .continuous)
        let increased = contrast == .increased
        let tint = light ? Color.white : theme.c("Canvas")
        let alpha = Self.tintAlpha(light: light, bright: bright, increased: increased)
        return content
            .background {
                if reduceTransparency {
                    shape.fill(light ? Color.white : theme.c("Canvas"))
                } else {
                    ZStack {
                        // Slightly clearer at the top, denser at the bottom, as thick glass reads.
                        shape.fill(LinearGradient(colors: [tint.opacity(alpha - (light ? 0.04 : 0.07)), tint.opacity(alpha + (light ? 0.04 : 0.05))], startPoint: .top, endPoint: .bottom))
                        if !light { shape.fill(Color.white.opacity(12.0 / 255)) }
                        shape.fill(LinearGradient(stops: [.init(color: .white.opacity(light ? 80.0 / 255 : 44.0 / 255), location: 0), .init(color: .white.opacity(light ? 18.0 / 255 : 10.0 / 255), location: 0.55), .init(color: .clear, location: 1)],
                                                  startPoint: .top, endPoint: .bottom))
                    }
                    .shadow(color: .black.opacity(light ? 0.10 : 0.30), radius: 12, y: 5)
                }
            }
            .overlay {
                if increased || reduceTransparency {
                    shape.strokeBorder(theme.ink.opacity(increased ? 0.6 : 0.22), lineWidth: increased ? 1.5 : 1)
                } else {
                    ZStack {
                        if light { shape.strokeBorder(Color.black.opacity(30.0 / 255), lineWidth: 1) }
                        // Specular rim: bright where light enters (top left), faint along the sides, catching again at the bottom right.
                        shape.strokeBorder(LinearGradient(stops: [.init(color: .white.opacity(light ? 250.0 / 255 : 205.0 / 255), location: 0), .init(color: .white.opacity(light ? 140.0 / 255 : 52.0 / 255), location: 0.36),
                                                                   .init(color: .white.opacity(light ? 110.0 / 255 : 26.0 / 255), location: 0.66), .init(color: .white.opacity(light ? 210.0 / 255 : 120.0 / 255), location: 1)],
                                                          startPoint: .topLeading, endPoint: .bottomTrailing), lineWidth: 1)
                    }
                }
            }
    }
}

struct FullscreenGlassKey: EnvironmentKey { static let defaultValue = false }
struct FullscreenGlassBrightKey: EnvironmentKey { static let defaultValue = false }
extension EnvironmentValues {
    var fullscreenGlass: Bool { get { self[FullscreenGlassKey.self] } set { self[FullscreenGlassKey.self] = newValue } }
    var fullscreenGlassBright: Bool { get { self[FullscreenGlassBrightKey.self] } set { self[FullscreenGlassBrightKey.self] = newValue } }
}
