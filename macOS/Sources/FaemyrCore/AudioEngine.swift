import Foundation
import AVFoundation
import AudioToolbox
import CoreAudio
import os

/// Lock-protected ring of the most recent output frames (stereo, Float32) for the
/// oscilloscope / spectrum / VU / spectrogram views. The render thread never blocks:
/// it skips a block when the UI holds the lock.
/// Ring buffer filled on the real-time render thread and read by the visualizer on the main thread.
/// Storage and lock live in fixed heap memory: Swift arrays (copy-on-write, uniqueness checks) and an
/// `os_unfair_lock` stored property (whose address is not guaranteed stable) are unsafe to share between threads.
public final class ScopeBuffer: @unchecked Sendable {
    public let capacity = 1 << 15
    private let left: UnsafeMutablePointer<Float>, right: UnsafeMutablePointer<Float>
    private let lock: UnsafeMutablePointer<os_unfair_lock>
    private var write = 0
    private var rate: Double = 48000
    private var total = 0
    public init() {
        left = .allocate(capacity: 1 << 15); left.initialize(repeating: 0, count: 1 << 15)
        right = .allocate(capacity: 1 << 15); right.initialize(repeating: 0, count: 1 << 15)
        lock = .allocate(capacity: 1); lock.initialize(to: os_unfair_lock())
    }
    deinit { left.deallocate(); right.deallocate(); lock.deinitialize(count: 1); lock.deallocate() }

    public var sampleRate: Double { os_unfair_lock_lock(lock); defer { os_unfair_lock_unlock(lock) }; return rate }
    public var written: Int { os_unfair_lock_lock(lock); defer { os_unfair_lock_unlock(lock) }; return total }

    /// Real-time safe: never blocks (drops the block if the reader holds the lock) and never allocates.
    func push(_ l: UnsafePointer<Float>, _ r: UnsafePointer<Float>, _ count: Int, rate newRate: Double) {
        guard os_unfair_lock_trylock(lock) else { return }
        rate = newRate
        for i in 0..<count { left[write] = l[i]; right[write] = r[i]; write = (write + 1) & (capacity - 1) }
        total &+= count
        os_unfair_lock_unlock(lock)
    }
    /// Copies the post-processing output of one render cycle. Called from the output unit's post-render
    /// notify: it reads the buffers and never writes them, so the signal is untouched; it never blocks
    /// (try-lock) and never allocates (interleaved input is split through a stack buffer).
    public func capture(_ abl: UnsafeMutableAudioBufferListPointer, frames n: Int, rate: Double) {
        guard abl.count > 0, n > 0, let l = abl[0].mData?.assumingMemoryBound(to: Float.self) else { return }
        if abl.count >= 2, let r = abl[1].mData?.assumingMemoryBound(to: Float.self) {
            push(l, r, n, rate: rate)
        } else if abl[0].mNumberChannels >= 2 {
            let ch = Int(abl[0].mNumberChannels)
            withUnsafeTemporaryAllocation(of: Float.self, capacity: n * 2) { buf in
                for i in 0..<n { buf[i] = l[i * ch]; buf[n + i] = l[i * ch + 1] }
                push(buf.baseAddress!, buf.baseAddress! + n, n, rate: rate)
            }
        } else { push(l, l, n, rate: rate) }
    }
    /// Copies the newest `count` frames (oldest first) into caller-owned storage without allocating.
    /// Returns how many frames were copied and the sample rate they were played at.
    @discardableResult public func copyLatest(into l: UnsafeMutablePointer<Float>, _ r: UnsafeMutablePointer<Float>, count: Int) -> (count: Int, rate: Double, total: Int) {
        let n = max(0, min(count, capacity))
        os_unfair_lock_lock(lock)
        var p = (write - n + capacity) & (capacity - 1)
        for i in 0..<n { l[i] = left[p]; r[i] = right[p]; p = (p + 1) & (capacity - 1) }
        let sr = rate, t = total
        os_unfair_lock_unlock(lock)
        return (n, sr, t)
    }
    public func reset() {
        os_unfair_lock_lock(lock); left.update(repeating: 0, count: capacity); right.update(repeating: 0, count: capacity); total = 0; os_unfair_lock_unlock(lock)
    }
    /// Copies the newest `count` frames (oldest first).
    public func latest(_ count: Int) -> (left: [Float], right: [Float], rate: Double, total: Int) {
        let n = min(count, capacity)
        var l = [Float](repeating: 0, count: n), r = l
        os_unfair_lock_lock(lock)
        var p = (write - n + capacity) & (capacity - 1)
        for i in 0..<n { l[i] = left[p]; r[i] = right[p]; p = (p + 1) & (capacity - 1) }
        let sr = rate, t = total
        os_unfair_lock_unlock(lock)
        return (l, r, sr, t)
    }
}

/// Applies the equalizer on the render thread, in double precision, as the last stage before the device
/// (EqualizerSource). The main thread publishes a new design under a heap lock; the render thread only
/// try-locks to pick it up, so it never waits. Profile changes crossfade over 20 ms so edits do not click.
public final class EqualizerProcessor: @unchecked Sendable {
    private let lock: UnsafeMutablePointer<os_unfair_lock>
    private var pending: EqualizerDesign?
    private var pendingGeneration = 0
    // Render-thread state.
    private var seenGeneration = 0
    private var design: EqualizerDesign?
    private var chain: EqualizerChain?
    private var fading: EqualizerChain?
    private var fadeLeft = 0, fadeTotal = 1, channels = 2
    public private(set) var clippedSamples = 0
    public init() { lock = .allocate(capacity: 1); lock.initialize(to: os_unfair_lock()) }
    deinit { lock.deinitialize(count: 1); lock.deallocate() }

    /// Main thread: nil (or a profile that changes nothing) removes the equalizer from the path.
    public func publish(_ next: EqualizerDesign?) {
        os_unfair_lock_lock(lock); pending = next; pendingGeneration &+= 1; os_unfair_lock_unlock(lock)
    }
    public func process(_ abl: UnsafeMutableAudioBufferListPointer, frames: Int) {
        if os_unfair_lock_trylock(lock) {
            if pendingGeneration != seenGeneration {
                seenGeneration = pendingGeneration
                let next = pending, count = abl.count >= 2 ? abl.count : Int(abl.first?.mNumberChannels ?? 2)
                if let next, next.profile.changesSamples(channels: count) {
                    let replacement = EqualizerChain(next, channels: count, from: chain?.state, crossfeedFrom: chain?.crossfeedState)
                    if chain != nil { fading = chain; fadeTotal = max(1, next.sampleRate / 50); fadeLeft = fadeTotal }
                    chain = replacement; design = next; channels = count
                } else { chain = nil; fading = nil; design = nil }
            }
            os_unfair_lock_unlock(lock)
        }
        guard let chain, frames > 0 else { return }
        let planar = abl.count >= 2
        @inline(__always) func pointer(_ ch: Int) -> UnsafeMutablePointer<Float>? { (planar ? abl[ch] : abl[0]).mData?.assumingMemoryBound(to: Float.self) }
        @inline(__always) func clip(_ y: Double) -> Float {
            if y > 1 { clippedSamples &+= 1; return 1 }
            if y < -1 { clippedSamples &+= 1; return -1 }
            return Float(y)
        }
        if channels == 2, let lp = pointer(0), let rp = planar ? pointer(1) : pointer(0) {
            // Stereo: equalizer per channel, then crossfeed across the pair.
            for frame in 0..<frames {
                let li = planar ? frame : frame * 2, ri = planar ? frame : frame * 2 + 1
                var xl = Double(lp[li]), xr = Double(rp[ri]); if !xl.isFinite { xl = 0 }; if !xr.isFinite { xr = 0 }
                var yl = xl, yr = xr; chain.processStereo(&yl, &yr)
                if let f = fading {
                    let mix = 1 - Double(fadeLeft) / Double(fadeTotal)
                    var ol = xl, or = xr; f.processStereo(&ol, &or)
                    yl = ol + (yl - ol) * mix; yr = or + (yr - or) * mix
                    fadeLeft -= 1; if fadeLeft <= 0 { fading = nil }
                }
                lp[li] = clip(yl); rp[ri] = clip(yr)
            }
        } else {
            for frame in 0..<frames {
                let mix = fading != nil ? 1 - Double(fadeLeft) / Double(fadeTotal) : 0
                for ch in 0..<channels {
                    guard let ptr = pointer(planar ? min(ch, abl.count - 1) : 0) else { continue }
                    let index = planar ? frame : frame * channels + ch
                    var x = Double(ptr[index]); if !x.isFinite { x = 0 }
                    var y = chain.process(x, ch)
                    if let f = fading { let old = f.process(x, ch); y = old + (y - old) * mix }
                    ptr[index] = clip(y)
                }
                if fading != nil { fadeLeft -= 1; if fadeLeft <= 0 { fading = nil } }
            }
        }
        chain.flush(); fading?.flush()
    }
}

public final class AudioEngine: @unchecked Sendable {
    struct Segment {
        let track: Track
        let file: AVAudioFile
        let startFrame: AVAudioFramePosition
        let frameCount: AVAudioFrameCount
        let timelineStart: AVAudioFramePosition
        let offsetSeconds: Double      // track position at the start of the segment
        let gain: GainDecision
    }

    public let scope = ScopeBuffer()
    public var onEnded: (() -> Void)?
    public var onAdvanced: ((Track) -> Void)?
    public var onFailed: ((String) -> Void)?

    public private(set) var isPlaying = false
    public private(set) var isPaused = false
    public private(set) var signal = ""
    public private(set) var currentTrack: Track?
    public var volume: Float = 1 { didSet { applyVolume() } }
    public var muted = false { didSet { applyVolume() } }

    private let engine = AVAudioEngine()
    private var player = AVAudioPlayerNode()
    private var gainUnit = AVAudioUnitEQ(numberOfBands: 0)
    // Second player/gain pair for album crossfades (PlaybackStreaming.cs): the incoming track plays on it while
    // the outgoing node fades out; then the pairs swap roles.
    private var sparePlayer = AVAudioPlayerNode()
    private var spareGain = AVAudioUnitEQ(numberOfBands: 0)
    private var outgoing: AVAudioPlayerNode?
    // Sample-accurate crossfade gains, one per pair; they swap with the pairs.
    private var fader = SampleFader()
    private var spareFader = SampleFader()
    private var outgoingFader: SampleFader?
    /// Per-sample stream gain for the sleep fade, after the equalizer.
    let outputGain = OutputGain()
    private var fadeTimer: DispatchSourceTimer?
    public private(set) var crossfades = 0
    private var connectedFormat: AVAudioFormat?
    private var segments: [Segment] = []
    private var generation = 0
    private var nextTimeline: AVAudioFramePosition = 0
    private var currentDevice: AudioDeviceID = 0
    private var restoreRate: (AudioDeviceID, Double)?
    private var hogged: AudioDeviceID?
    private var notifyInstalled = false
    private var pausedPosition: Double = 0
    private var transport = ""
    private var preferences = AudioPreferences()
    private var deviceUID: String?
    public private(set) var lastFailurePosition: Double = 0
    let equalizer = EqualizerProcessor()
    /// Extra signal-path line while an album crossfade is configured (set by the crossfade step).
    var crossfadeSignal = ""
    /// The profile the user chose; applied live to the running output.
    public private(set) var equalizerProfile = EqualizerProfile.off
    public private(set) var equalizerDesign: EqualizerDesign?
    private var lastSignal: (Track, AVAudioFile, GainDecision)?

    public init() {
        engine.attach(player); engine.attach(gainUnit); engine.attach(sparePlayer); engine.attach(spareGain)
        SampleFader.install(fader, on: gainUnit.audioUnit); SampleFader.install(spareFader, on: spareGain.audioUnit)
        NotificationCenter.default.addObserver(forName: .AVAudioEngineConfigurationChange, object: engine, queue: .main) { [weak self] _ in self?.configurationChanged() }
    }

    // MARK: Position

    public var duration: Double { currentTrack?.seconds ?? 0 }
    public var position: Double {
        get {
            guard let seg = segments.first else { return pausedPosition }
            if !isPlaying { return pausedPosition }
            // Offline only: asking a player that has not rendered since it started blocks the manual-rendering engine.
            if offline && offlineRendered == offlinePlayerStart { return seg.offsetSeconds }
            guard let node = player.lastRenderTime, let pt = player.playerTime(forNodeTime: node) else { return seg.offsetSeconds }
            let rate = seg.file.processingFormat.sampleRate
            let elapsed = Double(pt.sampleTime - seg.timelineStart) / rate
            return (seg.offsetSeconds + max(0, elapsed)).clamped(0, max(0, seg.track.seconds))
        }
        set { seek(newValue) }
    }

    // MARK: Playback

    public func play(_ track: Track, start: Double = 0, paused: Bool = false, preferences: AudioPreferences, deviceUID: String?) throws {
        stopPlayer(keepTrack: false)
        self.preferences = preferences; self.deviceUID = deviceUID
        let url = try playableURL(track)
        let file = try AVAudioFile(forReading: url)
        let gain = ReplayGain.decide(track, preferences)
        try configure(for: file, track: track)
        currentTrack = track
        nextTimeline = 0
        try schedule(track, file: file, from: start, gain: gain)
        applyVolume()
        if !engine.isRunning { try engine.start() }
        refreshOutputRate()
        if paused { isPlaying = false; isPaused = true; pausedPosition = start }
        else { offlinePlayerStart = offlineRendered; player.play(); isPlaying = true; isPaused = false }
        updateSignal(track, file: file, gain: gain)
    }

    /// Queues the following track for a sample-accurate gapless transition when its
    /// processing format and gain match the current one (GaplessPlayback.cs rules).
    @discardableResult public func preloadNext(_ track: Track?) -> Bool {
        guard let track, let current = segments.last, segments.count == 1, !track.isDsd else { return false }
        guard let url = try? playableURL(track, decodeIfNeeded: false), let file = try? AVAudioFile(forReading: url) else { return false }
        let a = file.processingFormat, b = current.file.processingFormat
        guard a.sampleRate == b.sampleRate && a.channelCount == b.channelCount else { return false }
        let gain = ReplayGain.decide(track, preferences)
        guard abs(gain.multiplier - current.gain.multiplier) < 1e-9 else { return false }
        return (try? schedule(track, file: file, from: 0, gain: gain)) != nil
    }
    public var hasPreloaded: Bool { segments.count > 1 }
    public func cancelPreload() {
        guard segments.count > 1 else { return }
        let pos = position, playing = isPlaying, track = currentTrack
        if let track { try? play(track, start: pos, paused: !playing, preferences: preferences, deviceUID: deviceUID) }
    }

    public func toggle() { isPlaying ? pause() : resume() }
    public func pause() {
        guard isPlaying else { return }
        finishCrossfade()
        pausedPosition = position; player.pause(); isPlaying = false; isPaused = true
    }
    public func resume() {
        guard isPaused, let track = currentTrack else { return }
        if !engine.isRunning { try? engine.start() }
        refreshOutputRate()
        if segments.isEmpty { try? play(track, start: pausedPosition, preferences: preferences, deviceUID: deviceUID); return }
        offlinePlayerStart = offlineRendered; player.play(); isPlaying = true; isPaused = false
    }
    public func stop() { stopPlayer(keepTrack: false); releaseDevice() }

    public func seek(_ seconds: Double) {
        guard let track = currentTrack, let seg = segments.first else { pausedPosition = seconds; return }
        let wasPlaying = isPlaying
        let target = seconds.clamped(0, max(0, track.seconds - 0.01))
        let file = seg.file, gain = seg.gain
        finishCrossfade()
        generation += 1; player.stop(); segments.removeAll(); nextTimeline = 0
        try? schedule(track, file: file, from: target, gain: gain)
        pausedPosition = target
        if wasPlaying { offlinePlayerStart = offlineRendered; player.play() }
    }

    // MARK: Crossfade

    /// Equal-gain curve: fade-in sin², fade-out 1 − sin²; the two always add up to one, so the mix never clips.
    public static func crossfadeIn(_ t: Double) -> Double { let s = sin(t.clamped(0, 1) * Double.pi / 2); return s * s }
    /// Only between different albums, and only when both tracks are long enough (Crossfade.Applies).
    public static func crossfadeApplies(_ outgoing: Track, _ incoming: Track, seconds: Int) -> Bool {
        seconds > 0 && outgoing.albumKey != incoming.albumKey && outgoing.seconds >= Double(2 * seconds + 1) && incoming.seconds >= Double(2 * seconds + 1)
    }
    /// Starts `next` on the spare node and fades the current track out over `seconds`. The next track becomes
    /// current at once (positions follow the incoming track). Refused when formats differ: the device rate is
    /// matched to the source, so such a change starts a new stream as before.
    public func crossfade(to next: Track, seconds: Int) -> Bool {
        guard isPlaying, outgoing == nil, let current = segments.first, segments.count == 1, !next.isDsd,
              let url = try? playableURL(next, decodeIfNeeded: false), let file = try? AVAudioFile(forReading: url) else { return false }
        let a = file.processingFormat, b = current.file.processingFormat
        guard a.sampleRate == b.sampleRate, a.channelCount == b.channelCount else { return false }
        let gain = ReplayGain.decide(next, preferences)
        generation += 1                         // the outgoing node's completion no longer advances anything
        let old = player, oldFader = fader
        swap(&player, &sparePlayer); swap(&gainUnit, &spareGain); swap(&fader, &spareFader)
        outgoing = old; outgoingFader = oldFader
        segments.removeAll(); nextTimeline = 0
        do { try schedule(next, file: file, from: 0, gain: gain) } catch {
            swap(&player, &sparePlayer); swap(&gainUnit, &spareGain); swap(&fader, &spareFader); outgoing = nil; outgoingFader = nil; return false
        }
        currentTrack = next
        // Per-sample equal-gain ramps on both pairs, counted in the pairs' own (source) frames.
        let frames = Int(Double(seconds) * a.sampleRate)
        fader.start(.fadeIn, frames: frames); oldFader.start(.fadeOut, frames: frames)
        applyVolume(); offlinePlayerStart = offlineRendered; player.play()
        crossfades += 1
        let timer = DispatchSource.makeTimerSource(queue: .main)
        timer.schedule(deadline: .now() + .milliseconds(seconds * 1000 + 200))
        timer.setEventHandler { [weak self] in self?.finishCrossfade() }
        fadeTimer = timer; timer.resume()
        updateSignal(next, file: file, gain: gain)
        return true
    }
    public var crossfading: Bool { outgoing != nil }
    /// The signal path names the crossfade length while it is configured (Windows wording).
    public func setCrossfade(seconds: Int) {
        crossfadeSignal = seconds > 0 ? "\nCrossfade \(seconds) sn · otomatik geçişte iki parça karışır, bu sürede bit-perfect değil · aynı albümde boşluksuz" : ""
        if let (t, f, g) = lastSignal { updateSignal(t, file: f, gain: g) }
    }
    private func finishCrossfade() {
        fadeTimer?.cancel(); fadeTimer = nil
        guard outgoing != nil || outgoingFader != nil else { return }
        outgoing?.stop(); outgoing = nil
        outgoingFader?.start(.unity, frames: 1); outgoingFader = nil
        fader.start(.unity, frames: 1)
    }

    private func stopPlayer(keepTrack: Bool) {
        generation += 1
        finishCrossfade()
        player.stop(); segments.removeAll(); isPlaying = false; isPaused = false; nextTimeline = 0
        if !keepTrack { currentTrack = nil }
        scope.reset()
    }

    private func schedule(_ track: Track, file: AVAudioFile, from seconds: Double, gain: GainDecision) throws {
        let rate = file.processingFormat.sampleRate
        var first: AVAudioFramePosition = 0
        var last = file.length
        if track.isCue {
            // CUE frames are stored at the source sample rate.
            let scale = rate / Double(max(1, track.sampleRate))
            first = AVAudioFramePosition(Double(track.cueStartFrame) * scale)
            if let e = track.cueEndFrame { last = min(file.length, AVAudioFramePosition(Double(e) * scale)) }
        }
        let start = min(last, first + AVAudioFramePosition(max(0, seconds) * rate))
        let count = AVAudioFrameCount(max(0, last - start))
        guard count > 0 else { throw MetadataError.message("Parça aralığı boş.") }
        let seg = Segment(track: track, file: file, startFrame: start, frameCount: count, timelineStart: nextTimeline, offsetSeconds: seconds, gain: gain)
        segments.append(seg); nextTimeline += AVAudioFramePosition(count)
        let gen = generation
        player.scheduleSegment(file, startingFrame: start, frameCount: count, at: nil, completionCallbackType: .dataPlayedBack) { [weak self] _ in
            DispatchQueue.main.async { self?.segmentFinished(gen) }
        }
    }

    private func segmentFinished(_ gen: Int) {
        guard gen == generation, !segments.isEmpty else { return }
        segments.removeFirst()
        if let next = segments.first {
            currentTrack = next.track
            updateSignal(next.track, file: next.file, gain: next.gain)
            onAdvanced?(next.track)
        } else {
            isPlaying = false; isPaused = false; pausedPosition = 0
            onEnded?()
        }
    }

    /// Stream gain for fades (sleep timer); the user's volume and its saved value are never changed by it.
    public var streamGain: Float = 1 { didSet { outputGain.setTarget(Double(streamGain)) } }
    private func applyVolume() {
        let base = muted ? 0 : volume
        player.volume = base
        outgoing?.volume = base
        let m = segments.first?.gain.multiplier ?? 1
        gainUnit.globalGain = Float(20 * log10(max(1e-6, m)))
        gainUnit.bypass = abs(m - 1) < 1e-12
    }

    // MARK: Output configuration

    private func configure(for file: AVAudioFile, track: Track) throws {
        let format = file.processingFormat
        let needsReconnect = connectedFormat == nil || connectedFormat!.sampleRate != format.sampleRate || connectedFormat!.channelCount != format.channelCount
        if offline { try configureOffline(format, reconnect: needsReconnect); return }
        let device = AudioDevices.device(uid: deviceUID)
        let sourceRate = format.sampleRate
        var wantRate: Double?
        if preferences.automaticOutput || preferences.exclusive {
            let uid = deviceUID ?? ""
            let limited = Double(preferences.pcmRate(uid, Int(sourceRate)))
            let rates = AudioDevices.rates(device)
            if rates.contains(limited) { wantRate = limited }
            else if let best = rates.filter({ $0 >= limited }).first ?? rates.last { wantRate = best }
        }
        let deviceChanged = device != currentDevice
        let rateChange = wantRate.map { abs(AudioDevices.nominalRate(device) - $0) > 0.5 } ?? false
        if needsReconnect || deviceChanged || rateChange || !engine.isRunning {
            engine.stop()
            if deviceChanged { releaseDevice() }
            if let out = engine.outputNode.audioUnit {
                var id = device
                AudioUnitSetProperty(out, kAudioOutputUnitProperty_CurrentDevice, kAudioUnitScope_Global, 0, &id, UInt32(MemoryLayout<AudioDeviceID>.size))
            }
            currentDevice = device
            if let wantRate, rateChange {
                if restoreRate == nil || restoreRate!.0 != device { restoreRate = (device, AudioDevices.nominalRate(device)) }
                AudioDevices.setNominalRate(device, wantRate)
            }
            if preferences.exclusive && preferences.hogMode && hogged != device { if AudioDevices.setHog(device, true) { hogged = device } }
            finishCrossfade()
            for n in [player, gainUnit, sparePlayer, spareGain] as [AVAudioNode] { engine.disconnectNodeOutput(n) }
            engine.connect(player, to: gainUnit, format: format)
            engine.connect(gainUnit, to: engine.mainMixerNode, format: format)
            engine.connect(sparePlayer, to: spareGain, format: format)
            engine.connect(spareGain, to: engine.mainMixerNode, format: format)
            let outFormat = engine.outputNode.outputFormat(forBus: 0)
            engine.connect(engine.mainMixerNode, to: engine.outputNode, format: outFormat.sampleRate > 0 ? outFormat : nil)
            connectedFormat = format
            installScopeNotify()
            engine.prepare()
        }
        let outRate = AudioDevices.nominalRate(device)
        let bits = AudioDevices.physicalBits(device)
        let resampled = abs(outRate - sourceRate) > 0.5
        let rateText = trimmedNumber(outRate / 1000, 3)
        transport = "Core Audio " + (preferences.exclusive ? (hogged == device ? "Özel (Hog Mode)" : "Uyumlu çıkış") : "Paylaşımlı") + " · \(bits > 0 ? "\(bits) bit" : "Float32") / macOS: \(rateText) kHz · "
            + (resampled ? "macOS biçimine dönüşüm · bit-perfect değil" : "yeniden örnekleme yok")
    }

    // MARK: Offline rendering (tests)

    /// Tests only: the graph renders into memory (AVAudioEngine manual rendering) instead of a device. No device
    /// is selected, opened or hogged, its rate is never changed and nothing is heard. Set before the first play.
    public static var renderOfflineForTests = false
    private let offline = AudioEngine.renderOfflineForTests
    private var offlineRendered: AVAudioFramePosition = 0, offlinePlayerStart: AVAudioFramePosition = 0

    private func configureOffline(_ format: AVAudioFormat, reconnect: Bool) throws {
        if reconnect || !engine.isRunning {
            engine.stop()
            finishCrossfade()
            for n in [player, gainUnit, sparePlayer, spareGain] as [AVAudioNode] { engine.disconnectNodeOutput(n) }
            if engine.isInManualRenderingMode { engine.disableManualRenderingMode() }
            guard let out = AVAudioFormat(standardFormatWithSampleRate: format.sampleRate, channels: format.channelCount) else { throw MetadataError.message("format") }
            try engine.enableManualRenderingMode(.offline, format: out, maximumFrameCount: 4096)
            engine.connect(player, to: gainUnit, format: format)
            engine.connect(gainUnit, to: engine.mainMixerNode, format: format)
            engine.connect(sparePlayer, to: spareGain, format: format)
            engine.connect(spareGain, to: engine.mainMixerNode, format: format)
            engine.connect(engine.mainMixerNode, to: engine.outputNode, format: out)
            connectedFormat = format
            engine.prepare()
        }
        transport = "Offline render (test) · "
    }
    /// Tests only: pulls `seconds` of audio through the graph, as the device would; returns the peak sample.
    @discardableResult public func renderForTests(seconds: Double) -> Float? {
        guard offline, engine.isRunning, engine.isInManualRenderingMode else { return nil }
        let fmt = engine.manualRenderingFormat
        guard let buf = AVAudioPCMBuffer(pcmFormat: fmt, frameCapacity: engine.manualRenderingMaximumFrameCount) else { return nil }
        var left = AVAudioFrameCount(max(0, seconds * fmt.sampleRate).rounded()), peak: Float = 0
        while left > 0 {
            let n = min(left, buf.frameCapacity)
            guard (try? engine.renderOffline(n, to: buf)) == .success, let data = buf.floatChannelData else { return nil }
            for c in 0..<Int(fmt.channelCount) { for i in 0..<Int(buf.frameLength) { peak = max(peak, abs(data[c][i])) } }
            left -= n; offlineRendered += AVAudioFramePosition(n)
        }
        return peak
    }

    private func releaseDevice() {
        if let h = hogged { AudioDevices.setHog(h, false); hogged = nil }
        if let (dev, rate) = restoreRate { AudioDevices.setNominalRate(dev, rate); restoreRate = nil }
    }
    public func shutdown() { stop(); engine.stop(); releaseDevice() }

    private func installScopeNotify() {
        guard !notifyInstalled, let unit = engine.outputNode.audioUnit else { return }
        notifyInstalled = true
        let ctx = Unmanaged.passUnretained(self).toOpaque()
        AudioUnitAddRenderNotify(unit, { ref, flags, _, _, frames, data in
            guard flags.pointee.contains(.unitRenderAction_PostRender), let data else { return noErr }
            let me = Unmanaged<AudioEngine>.fromOpaque(ref).takeUnretainedValue()
            let abl = UnsafeMutableAudioBufferListPointer(data)
            guard abl.count > 0, let l = abl[0].mData?.assumingMemoryBound(to: Float.self) else { return noErr }
            let n = Int(frames)
            _ = l
            me.equalizer.process(abl, frames: n)
            me.outputGain.process(abl, frames: n)
            // Read-only copy for the visualizers, after the last processing stage.
            me.scope.capture(abl, frames: n, rate: me.outputRate)
            return noErr
        }, ctx)
    }
    /// Written on the main thread whenever the engine (re)starts; the render callback only reads this Double.
    private var outputRate: Double = 48000
    private func refreshOutputRate() {
        let r = engine.outputNode.outputFormat(forBus: 0).sampleRate
        if r > 0 { outputGain.rampFrames = Int(r * 0.1) }
        if r > 0 && r != outputRate { outputRate = r; publishEqualizer() } else if r > 0 { outputRate = r }
    }
    /// Band edits are heard within the next device buffer; no restart is needed on macOS.
    public func applyEqualizer(_ profile: EqualizerProfile) {
        equalizerProfile = profile; publishEqualizer()
        if let (t, f, g) = lastSignal { updateSignal(t, file: f, gain: g) }
    }
    private func publishEqualizer() {
        let design = equalizerProfile.changesSamples(channels: 2) ? EqualizerDesign.create(equalizerProfile, Int(outputRate)) : nil
        equalizerDesign = design; equalizer.publish(design)
    }

    private func configurationChanged() {
        // Device unplugged or format changed underneath us: rebuild at the same position.
        guard let track = currentTrack else { return }
        let pos = position, playing = isPlaying
        // Rebuild the graph on the same device. Resetting currentDevice here made configure() restore the
        // device's previous rate and then switch it again, which posted another change: an endless loop
        // whenever the device started at a different rate (e.g. 96 kHz speakers, 44.1 kHz track).
        let device = AudioDevices.device(uid: deviceUID)
        if device != currentDevice { currentDevice = 0 }
        connectedFormat = nil
        do { try play(track, start: pos, paused: !playing, preferences: preferences, deviceUID: deviceUID) }
        catch { lastFailurePosition = pos; signal = "Ses çıkışı durdu: " + error.localizedDescription; onFailed?(signal) }
    }

    private func updateSignal(_ t: Track, file: AVAudioFile, gain: GainDecision) {
        let devName = AudioDevices.name(currentDevice)
        let bits = t.bits > 0 ? "\(t.bits) bit" : tr("kodlanmış ses")
        var text = "Kaynak: \(bits) / \(trimmedNumber(Double(t.sampleRate) / 1000, 3)) kHz / \(t.channels) kanal → \(devName)\n" + transport + "\n" + gain.description
        if decodedWithFFmpeg.contains(t.audioPath) { text += "\nAkış decoder: FFmpeg → Float32 PCM" }
        if !t.wavPackMode.isEmpty { text += "\nWavPack: " + t.wavPackMode }
        if let d = equalizerDesign {
            let pre = String(format: "%+.1f", locale: Locale(identifier: "en_US_POSIX"), d.effectivePreampDb).replacingOccurrences(of: "+0.0", with: "0.0").replacingOccurrences(of: "-0.0", with: "0.0")
            if d.profile.equalizerChanges || d.crossfeed == nil { text += "\nEkolayzır açık · \(d.filters.count) bant · ön kazanç \(pre) dB · bit-perfect değil" }
            if let c = d.crossfeed {
                text += "\nKulaklık crossfeed'i · \(c.level.name) · \(Int(c.cutHz)) Hz / " + String(format: "%.1f", locale: Locale(identifier: "en_US_POSIX"), c.feedDb) + " dB · bit-perfect değil"
            }
        }
        if crossfadeSignal.count > 0 { text += crossfadeSignal }
        lastSignal = (t, file, gain)
        signal = text
    }

    // MARK: Decoding fallbacks

    private var decodedWithFFmpeg = Set<String>()
    public static var cacheDirectory: String { Paths.file("cache") }

    func playableURL(_ t: Track, decodeIfNeeded: Bool = true) throws -> URL {
        let (url, ffmpeg) = try AudioDecoding.playableURL(t, decodeIfNeeded: decodeIfNeeded)
        if ffmpeg { decodedWithFFmpeg.insert(t.audioPath) }
        return url
    }

    /// Keeps the decode cache bounded (AudioEngine.TrimCache).
    public static func trimCache(keep: String? = nil, limit: Int64 = 2 * 1024 * 1024 * 1024) {
        let dir = cacheDirectory
        guard let names = try? FileManager.default.contentsOfDirectory(atPath: dir) else { return }
        var files = names.map { (dir as NSString).appendingPathComponent($0) }.compactMap { p -> (String, Date, Int64)? in
            guard let a = try? FileManager.default.attributesOfItem(atPath: p) else { return nil }
            return (p, a[.modificationDate] as? Date ?? .distantPast, a[.size] as? Int64 ?? 0)
        }.sorted { $0.1 > $1.1 }
        var total = files.reduce(0) { $0 + $1.2 }
        while total > limit, let last = files.popLast() { if last.0 != keep { try? FileManager.default.removeItem(atPath: last.0); total -= last.2 } }
    }
}

public enum AudioDecoding {
    /// Returns a URL AVAudioFile can read: the original file, or an FFmpeg-decoded
    /// Float32 CAF in the cache for formats macOS cannot decode (DSD, Vorbis, APE, WavPack…).
    public static func playableURL(_ t: Track, decodeIfNeeded: Bool = true) throws -> (URL, Bool) {
        let path = t.audioPath
        guard path.fileExists else { throw MetadataError.message(tr("Dosya bulunamadı: ") + path) }
        if !t.isDsd, (try? AVAudioFile(forReading: URL(fileURLWithPath: path))) != nil { return (URL(fileURLWithPath: path), false) }
        guard decodeIfNeeded else { throw MetadataError.message("decode") }
        guard let ffmpeg = FFmpegTools.ffmpeg else {
            throw MetadataError.message(t.isDsd ? tr("DSD oynatmak için FFmpeg gerekli (brew install ffmpeg).") : tr("Bu biçim için macOS çözücüsü yok. FFmpeg yüklendiğinde (örneğin Homebrew: brew install ffmpeg) bu dosyalar da okunur."))
        }
        try FileManager.default.createDirectory(atPath: AudioEngine.cacheDirectory, withIntermediateDirectories: true)
        let out = (AudioEngine.cacheDirectory as NSString).appendingPathComponent(Paths.hash(path + String(t.modified)) + ".caf")
        if !out.fileExists {
            let sem = DispatchSemaphore(value: 0)
            final class Box: @unchecked Sendable { var error: Error? }
            let box = Box()
            let rate = t.isDsd ? ["-ar", String(min(352800, max(88200, t.dsdRate / 16)))] : []
            let part = out + "." + UUID().uuidString + ".part"
            Task.detached {
                do { _ = try await ProcessTool.run(ffmpeg, ["-v", "error", "-y", "-i", path, "-vn"] + rate + ["-c:a", "pcm_f32le", "-f", "caf", part]) } catch { box.error = error }
                sem.signal()
            }
            sem.wait()
            if let e = box.error { try? FileManager.default.removeItem(atPath: part); throw e }
            try? FileManager.default.moveItem(atPath: part, toPath: out)
        }
        return (URL(fileURLWithPath: out), true)
    }
}
