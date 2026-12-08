import Foundation
import Darwin

// Frame pacing, rate governor and the rendering thread of the fullscreen visualizer
// (VisualizerFramePacer.StrideFor, VisualizerRateGovernor.cs, VisualizerWorker.cs in 0.10.55).

public enum VisualizerFramePacer {
    /// Display refreshes per frame that come closest to `targetMs` without being much faster.
    public static func strideFor(refreshMs: Double, targetMs: Double) -> Int {
        guard refreshMs.isFinite, refreshMs > 0, refreshMs * 1.08 < targetMs else { return 1 }
        var best = 1, bestError = Double.greatestFiniteMagnitude
        for k in 1...8 {
            let interval = refreshMs * Double(k)
            if k > 1 && interval > targetMs / 0.85 { break }
            let error = abs(interval - targetMs) / interval
            if error < bestError - 1e-9 { best = k; bestError = error }
        }
        return best
    }
}

/// Chooses the visualizer's frame rate for this Mac. It starts near 60 fps and steps up to every 2nd and
/// then every refresh (up to 120 Hz on ProMotion) while frames stay on time and the CPU cost stays
/// modest; late frames or a busy CPU step it back down, and a rate that failed is retried only after a
/// while. No setting is needed: a fast Mac ends up at the display's full rate, a busy one near 60.
public final class VisualizerRateGovernor {
    public static let probeSeconds = 3.0, raiseAfterSeconds = 5.0, retrySeconds = 30.0
    /// Above this many frames a second only adds cost.
    public static let maxRate = 170.0
    /// Share of all logical processors (for the whole app) a faster rate may use.
    public var cpuLimit = 0.22
    let maxThreads: Int
    public init(processors: Int) { maxThreads = (processors / 2).clamped(1, 6) }
    /// Display refreshes per visualizer frame; 0 until the refresh rate is known.
    public private(set) var stride = 0
    public private(set) var threads = 1
    /// The stride to begin with, such as the one this Mac held last time.
    public var start = 0
    public private(set) var floor = 0, fastest = 0
    public var fps: Double { stride > 0 && refreshMs > 0 ? 1000 / (refreshMs * Double(stride)) : 0 }
    var refreshMs = 0.0, since = 0.0, clock = 0.0, failedAt = -Double.greatestFiniteMagnitude, candidate = 0.0, stableFor = 0.0, failedStride = 0
    public func reset() { stride = 0; threads = 1; since = 0; failedStride = 0; failedAt = -Double.greatestFiniteMagnitude; candidate = 0; stableFor = 0 }
    static func speed(_ t: Int) -> Double { 1 + 0.5 * Double(max(1, t) - 1) }
    func threadsFor(_ s: Int) -> Int { let f = 1000 / (refreshMs * Double(s)); return f <= 66 ? 1 : f <= 100 ? min(2, maxThreads) : maxThreads }

    /// Called after every frame. Returns true when `stride` or `threads` changed.
    @discardableResult public func update(refresh: Double, maxFps maxIn: Double, frameMs: Double, missRate: Double, cpuShare: Double, dt dtIn: Double) -> Bool {
        let dt = dtIn.isFinite ? dtIn.clamped(0, 0.25) : 0; clock += dt; since += dt
        guard refresh.isFinite, refresh > 1 else { return false }
        // Decide only once the refresh estimate has held for a moment; start over from the floor if the
        // display's rate really changes (another display, a new mode).
        if abs(refresh - candidate) > candidate * 0.1 { candidate = refresh; stableFor = 0 } else { stableFor += dt }
        let anchor = stride == 0 ? stableFor >= 0.75 : stableFor >= 1 && abs(candidate - refreshMs) > refreshMs * 0.1
        if stride == 0 && !anchor { return false }
        if anchor { refreshMs = candidate }
        let maxFps = maxIn.isFinite ? maxIn.clamped(30, Self.maxRate) : 60
        floor = VisualizerFramePacer.strideFor(refreshMs: refreshMs, targetMs: 1000 / 60)
        fastest = Int((1000 / (maxFps * refreshMs) - 0.02).rounded(.up)).clamped(1, floor)
        if anchor { stride = (stride == 0 && start > 0 ? start : floor).clamped(fastest, floor); failedStride = 0; return changed() }
        if stride > floor || stride < fastest { stride = stride.clamped(fastest, floor); return changed() }
        if since < Self.probeSeconds { return false }
        let interval = refreshMs * Double(stride)
        if frameMs > interval * 0.7 || missRate > 0.06 || cpuShare > cpuLimit * 1.35 {
            // At the floor the worker lowers its resolution instead.
            if stride >= floor { return false }
            failedStride = stride; failedAt = clock; stride += 1; return changed()
        }
        if stride <= fastest || since < Self.raiseAfterSeconds || missRate > 0.02 { return false }
        let next = stride - 1
        if next == failedStride && clock - failedAt < Self.retrySeconds { return false }
        if cpuShare * Double(stride) / Double(next) > cpuLimit { return false }
        if frameMs * Self.speed(threads) / Self.speed(threadsFor(next)) > refreshMs * Double(next) * 0.5 { return false }
        stride = next; return changed()
    }
    func changed() -> Bool { threads = threadsFor(stride); since = 0; return true }
}

/// Renders the fullscreen visualizer on its own thread, so lyrics and the rest of the window never wait
/// for it. The display link only hands over the latest samples and copies the finished frame to the
/// screen. The resolution adapts to a time budget so the load on the CPU stays bounded. Every buffer is
/// allocated up front; a frame allocates nothing.
public final class VisualizerWorker: @unchecked Sendable {
    /// Width steps (16:9: 640×360 … 1280×720). It starts at the highest step the screen allows, at most 960.
    public static let widths = [480, 640, 800, 960, 1120, 1280]
    public static let maxSamples = 16384
    public var budgetMs = 12.0, growBelowMs = 10.0
    public var fixedSize = false
    let governor = VisualizerRateGovernor(processors: ProcessInfo.processInfo.activeProcessorCount)
    let lock = NSLock()
    let wake = DispatchSemaphore(value: 0)
    var thread: Thread?
    var stopping = false
    var renderer: FeedbackVisualizer
    var spare: [FeedbackVisualizer] = []
    let aspect: Double, maxWidth: Int
    var step: Int
    var threads = 1
    // Input, written by the display link under the lock and swapped with the work buffers.
    var inLeft = UnsafeMutablePointer<Float>.allocate(capacity: maxSamples), inRight = UnsafeMutablePointer<Float>.allocate(capacity: maxSamples)
    var workLeft = UnsafeMutablePointer<Float>.allocate(capacity: maxSamples), workRight = UnsafeMutablePointer<Float>.allocate(capacity: maxSamples)
    var inCount = 0, inChannels = 2, inRate = 48000, inDt = 0.0, requested = false, sceneSteps = 0, submitted = 0, taken = 0
    // Output: a finished frame waiting for the display, sized for the largest step.
    let presented: UnsafeMutablePointer<UInt32>
    public private(set) var presentedWidth = 0, presentedHeight = 0
    var ready = false
    var averageMsValue = 0.0, sinceResize = 0.0, missRateValue = 0.0, cpuShareValue = 0.0, fpsValue = 0.0, timeValue = 0.0
    var rendered = 0
    var cpuStart = 0.0, cpuWall = 0.0
    public var refreshMs = 0.0
    public var maxFps = VisualizerRateGovernor.maxRate
    /// Raised on the rendering thread.
    public var sceneChanged: ((Int) -> Void)?

    public init(screenWidth: Double, screenHeight: Double, scene: Int = -1, startWidth: Int = 960, seed: UInt64 = 0) {
        aspect = screenWidth > 0 && screenHeight > 0 ? screenHeight / screenWidth : 9.0 / 16
        // Never more pixels than about two thirds of the screen's width.
        let widest = Self.widths.filter { $0 <= max(Self.widths[0], Int(screenWidth / 1.45)) }.max() ?? Self.widths[0]
        maxWidth = widest
        let start = Self.widths.filter { $0 <= min(startWidth, widest) }.max() ?? Self.widths[0]
        step = Self.widths.firstIndex(of: start) ?? 0
        let largest = widest * Int((Double(widest) * aspect).rounded().clamped(180, 720))
        presented = .allocate(capacity: max(largest, 1280 * 720)); presented.initialize(repeating: 0xFF00_0000, count: max(largest, 1280 * 720))
        renderer = FeedbackVisualizer(width: start, height: Self.height(start, aspect), seed: seed)
        for p in [inLeft, inRight, workLeft, workRight] { p.initialize(repeating: 0, count: Self.maxSamples) }
        if scene >= 0 { renderer.autoAdvance = false; renderer.select(scene); renderer.autoAdvance = true }
        renderer.sceneChanged = { [weak self] i in self?.sceneChanged?(i) }
    }
    deinit { inLeft.deallocate(); inRight.deallocate(); workLeft.deallocate(); workRight.deallocate(); presented.deallocate() }
    static func height(_ w: Int, _ aspect: Double) -> Int { Int((Double(w) * aspect).rounded().clamped(180, 720)) }

    func locked<T>(_ body: () -> T) -> T { lock.lock(); defer { lock.unlock() }; return body() }
    public var sceneIndex: Int { locked { renderer.sceneIndex } }
    /// Reduce Motion: scenes change only when asked (click, ← →) and cut instead of crossfading.
    public var reduceMotion: Bool {
        get { locked { renderer.instantScenes } }
        set { locked { renderer.autoAdvance = !newValue; renderer.instantScenes = newValue } }
    }
    public var width: Int { locked { renderer.width } }
    public var height: Int { locked { renderer.height } }
    public var averageMs: Double { locked { averageMsValue } }
    public var missRate: Double { locked { missRateValue } }
    public var cpuShare: Double { locked { cpuShareValue } }
    public var fps: Double { locked { fpsValue } }
    public var time: Double { locked { timeValue } }
    public var framesRendered: Int { locked { rendered } }
    /// The picture has faded out after playback stopped; drawing more frames would not change it.
    public var settled: Bool { locked { settledValue } }
    var settledValue = false
    public var stride: Int { locked { governor.stride } }
    public var fastestStride: Int { locked { governor.fastest } }
    public var startStride: Int { get { locked { governor.start } } set { locked { governor.start = newValue } } }
    public var parallelism: Int { locked { max(threads, governor.threads) } }

    public func start() {
        guard thread == nil else { return }
        let t = Thread { [unowned self] in self.run() }
        t.name = "Faemyr visualizer"; t.qualityOfService = .userInitiated; t.stackSize = 1 << 20
        thread = t; t.start()
    }
    /// Stops the thread; rendering one frame takes a few milliseconds, so this returns quickly.
    public func stop() {
        locked { stopping = true }; wake.signal()
        let deadline = Date().addingTimeInterval(0.3)
        while thread?.isFinished == false && Date() < deadline { usleep(1000) }
        thread = nil
    }

    public func next() { locked { sceneSteps += 1 }; wake.signal() }
    public func previous() { locked { sceneSteps -= 1 }; wake.signal() }

    /// Hands over the latest samples. If the previous frame is still being drawn, the time is added to
    /// the next one, so the motion keeps its speed.
    public func submit(_ left: UnsafePointer<Float>, _ right: UnsafePointer<Float>, count: Int, channels: Int, rate: Int, dt: Double) {
        lock.lock()
        let n = max(0, min(count, Self.maxSamples))
        inLeft.update(from: left, count: n); inRight.update(from: right, count: n)
        inCount = n; inChannels = channels; inRate = rate
        inDt = min(0.1, inDt + (dt.isFinite ? dt.clamped(0, 0.1) : 0)); requested = true; submitted += 1
        lock.unlock()
        // Also while a frame is being drawn: the thread then starts the next one at once.
        wake.signal()
    }
    /// The display reports each turn: was the frame ready? A share of late frames is the real measure
    /// of "too slow here", whatever the average says.
    public func reportTurn(missed: Bool) { locked { missRateValue += ((missed ? 1 : 0) - missRateValue) * 0.03 } }

    /// Copies a finished frame into `destination` (BGRA rows of `bytesPerRow`, at least `width`×`height`).
    /// Returns the frame's size, or nil when no new frame is ready.
    public func present(into destination: UnsafeMutableRawPointer, bytesPerRow: Int, capacityWidth: Int, capacityHeight: Int) -> (width: Int, height: Int)? {
        lock.lock(); defer { lock.unlock() }
        guard ready, presentedWidth <= capacityWidth, presentedHeight <= capacityHeight else { return nil }
        for y in 0..<presentedHeight {
            (destination + y * bytesPerRow).copyMemory(from: presented + y * presentedWidth, byteCount: presentedWidth * 4)
        }
        ready = false
        return (presentedWidth, presentedHeight)
    }
    /// Largest frame this worker can produce, for sizing the display surfaces once.
    public var maximumSize: (width: Int, height: Int) { (maxWidth, Self.height(maxWidth, aspect)) }

    /// Tests: wait until the submitted frame has been drawn.
    public func waitIdle(milliseconds: Int) -> Bool {
        let deadline = Date().addingTimeInterval(Double(milliseconds) / 1000)
        while Date() < deadline { if locked({ !requested && taken == submitted }) { return true }; usleep(500) }
        return false
    }

    static func processCpuSeconds() -> Double { var ts = timespec(); clock_gettime(CLOCK_PROCESS_CPUTIME_ID, &ts); return Double(ts.tv_sec) + Double(ts.tv_nsec) / 1e9 }
    static func wallSeconds() -> Double { Double(DispatchTime.now().uptimeNanoseconds) / 1e9 }

    func run() {
        while true {
            wake.wait()
            lock.lock()
            if stopping { lock.unlock(); return }
            guard requested else { lock.unlock(); continue }
            let count = inCount, channels = inChannels, rate = inRate, dt = inDt
            inDt = 0; taken = submitted
            swap(&inLeft, &workLeft); swap(&inRight, &workRight)
            let steps = sceneSteps; sceneSteps = 0
            let refresh = refreshMs, maxFps = maxFps, misses = missRateValue
            lock.unlock()

            if steps != 0 { renderer.select(renderer.sceneIndex + steps) }
            let begin = Self.wallSeconds()
            renderer.render(workLeft, workRight, count: count, channels: channels, sampleRate: rate, dt: dt)
            let ms = (Self.wallSeconds() - begin) * 1000

            lock.lock()
            averageMsValue = averageMsValue == 0 ? ms : averageMsValue + (ms - averageMsValue) * 0.05
            sinceResize += dt
            measureCpu()
            if governor.update(refresh: refresh, maxFps: maxFps, frameMs: averageMsValue, missRate: misses, cpuShare: cpuShareValue, dt: dt) {
                // A new rate is judged on its own frames.
                renderer.parallelism = max(threads, governor.threads); fpsValue = governor.fps; averageMsValue = 0; missRateValue = 0; sinceResize = 0
            } else { adapt() }
            let w = renderer.width, h = renderer.height
            presented.update(from: renderer.pixels, count: w * h); presentedWidth = w; presentedHeight = h; ready = true
            // Samples that arrived meanwhile keep the request open for the next frame.
            requested = taken != submitted
            timeValue = renderer.time; rendered += 1; settledValue = renderer.settled
            let again = requested
            lock.unlock()
            if again { wake.signal() }
        }
    }

    /// Called under the lock, about once a second: the app's CPU use as a share of all processors.
    func measureCpu() {
        let now = Self.wallSeconds()
        if cpuWall == 0 { cpuWall = now; cpuStart = Self.processCpuSeconds(); return }
        guard now - cpuWall >= 1 else { return }
        let used = Self.processCpuSeconds()
        cpuShareValue = (used - cpuStart) / (now - cpuWall) / Double(ProcessInfo.processInfo.activeProcessorCount)
        cpuStart = used; cpuWall = now
    }

    /// One step down when over budget for a while; one step up only when the larger image is expected to
    /// stay under the lower mark. Resizing allocates a new renderer, which happens only on a step change.
    func adapt() {
        guard !fixedSize, sinceResize >= 3 else { return }
        var target = step
        let budget = governor.stride > 0 && refreshMs > 0 ? min(budgetMs, refreshMs * Double(governor.stride) * 0.8) : budgetMs, grow = budget * growBelowMs / budgetMs
        if averageMsValue > budget || missRateValue > 0.1 {
            if step > 0 { target = step - 1 }
            else if threads < 2 { threads = 2; renderer.parallelism = max(threads, governor.threads); sinceResize = 0; averageMsValue = 0; missRateValue = 0; return }
        } else if missRateValue < 0.02 && governor.stride <= governor.fastest && step + 1 < Self.widths.count && Self.widths[step + 1] <= maxWidth && sinceResize > 6
                    && averageMsValue * pow(Double(Self.widths[step + 1]) / Double(Self.widths[step]), 2) < grow {
            target = step + 1
        }
        guard target != step else { return }
        step = target
        let next = renderer.resized(width: Self.widths[step], height: Self.height(Self.widths[step], aspect))
        next.parallelism = max(threads, governor.threads)
        renderer = next; sinceResize = 0; averageMsValue = 0; missRateValue = 0
    }
}
