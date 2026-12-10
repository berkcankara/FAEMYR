import Foundation
import FaemyrCore
import AVFoundation
import CryptoKit
typealias MallocLogger = @convention(c) (UInt32, UInt, UInt, UInt, UInt, UInt32) -> Void
nonisolated(unsafe) var mallocCallCount: Int64 = 0
#if DEBUG
let isDebugBuild = true
#else
let isDebugBuild = false
#endif

// Command-line checks for the portable core. Usage: FaemyrSelfTest <audio-or-cue files...>
// Never run against the real data folder: anything that reaches Paths.data lands in a fresh temp folder.
if !DevRunGuard.isTemporary(ProcessInfo.processInfo.environment["FAEMYR_DATA_DIRECTORY"] ?? "") {
    let isolated = NSTemporaryDirectory() + "faemyr-selftest-data-" + UUID().uuidString
    try? FileManager.default.createDirectory(atPath: isolated, withIntermediateDirectories: true)
    setenv("FAEMYR_DATA_DIRECTORY", isolated, 1)
}
let covers = NSTemporaryDirectory() + "faemyr-selftest-covers"
var failures = 0
func check(_ ok: Bool, _ what: String) { if !ok { failures += 1; print("FAIL:", what) } else { print("ok:", what) } }

// Playback order mirrors PlaybackOrderTests on Windows.
let order = PlaybackOrder(seed: 1)
order.reset(4, 0)
check(order.next(4, 0, true) == 1, "sequential next")
order.repeat = .all
check(order.peek(4, 3, true) == 0, "repeat all wraps")
order.repeat = .one
check(order.peek(4, 2, true) == 2, "repeat one")

var err = ""
let match = TrackQuery.compile("artist:\"Tiesto\" year:2000..2010 -format:mp3", nil, &err)
check(err.isEmpty, "query compiles")
let probe = Track(); probe.artist = "Tiesto"; probe.codec = "flac"; probe.path = "/x.flac"; probe.fields = [MetadataField("Vorbis / DATE", "2004")]
check(match(probe), "query matches")
check(SearchText.contains("EGOIST", "egoist"), "egoist finds EGOIST")
check(SearchText.contains("İSTANBUL", "istanbul"), "istanbul finds İSTANBUL")
check(SearchText.contains("ılık", "ILIK") && SearchText.contains("IŞIK", "ışık"), "I/ı/İ/i fold together")
check(!SearchText.contains("Tiësto", "tiesto"), "accents still must match (Windows parity)")
check(ArtistCatalog.credits("AC/DC").map(\.profile) == ["AC/DC"], "AC/DC kept")
check(ArtistCatalog.credits("Tiësto feat. Kirsty Hawkshaw").map(\.profile) == ["Tiësto"], "feature split")
check(ArtistCatalog.credits("Above & Beyond & Zoë Johnston").map(\.profile) == ["Above & Beyond"], "compound artist")

// Playback experience (PlaybackExperienceTests.cs essentials) — sample level, no audio device.
do {
    func tr(_ album: String, _ secs: Double) -> Track { let t = Track(); t.album = album; t.albumArtist = "A"; t.seconds = secs; t.path = "/" + album; return t }
    check(!AudioEngine.crossfadeApplies(tr("X", 300), tr("X", 300), seconds: 6), "no crossfade inside one album")
    check(AudioEngine.crossfadeApplies(tr("X", 300), tr("Y", 300), seconds: 6), "crossfade between albums")
    check(!AudioEngine.crossfadeApplies(tr("X", 12), tr("Y", 300), seconds: 6) && !AudioEngine.crossfadeApplies(tr("X", 300), tr("Y", 12.9), seconds: 6), "short tracks are not faded")
    check(!AudioEngine.crossfadeApplies(tr("X", 300), tr("Y", 300), seconds: 0), "crossfade off by default")
    var sumOK = true
    for i in 0...100 { let t = Double(i) / 100, a = AudioEngine.crossfadeIn(t); if abs(a + (1 - a) - 1) > 1e-12 || a < 0 || a > 1 { sumOK = false } }
    check(sumOK && AudioEngine.crossfadeIn(0) == 0 && abs(AudioEngine.crossfadeIn(1) - 1) < 1e-12 && abs(AudioEngine.crossfadeIn(0.5) - 0.5) < 1e-12, "equal-gain sin² curve")
    for rate in [44100, 96000, 192000] {
        for level in [CrossfeedLevel.light, .chuMoy, .janMeier] {
            let d = CrossfeedDesign.create(level, rate)!
            // Steady-state DC with only the left channel: right/left is the stated feed level.
            var st = [Double](repeating: 0, count: 6), l = 0.0, r = 0.0
            for _ in 0..<(rate * 2) { l = 1; r = 0; d.process(&l, &r, &st) }
            let feed = 20 * log10(l / r)
            // Full-scale identical stereo never exceeds 1; a sweep of sines is never boosted.
            var st2 = [Double](repeating: 0, count: 6), peak = 0.0
            for i in 0..<(rate / 2) { var a = 1.0, b = 1.0; if i % 2 == 1 { a = -1; b = -1 }; d.process(&a, &b, &st2); peak = max(peak, abs(a), abs(b)) }
            var boosted = false
            for f in [50.0, 300, 700, 2000, 8000, 15000] {
                var s3 = [Double](repeating: 0, count: 6), inE = 0.0, outE = 0.0
                for i in 0..<(rate / 2) { let x = sin(2 * Double.pi * f * Double(i) / Double(rate)); var a = x, b = x; d.process(&a, &b, &s3); if i > rate / 10 { inE += x * x; outE += a * a } }
                if outE > inE * 1.0001 { boosted = true }
            }
            check(abs(feed - d.feedDb) < 0.6 && peak <= 1.0000001 && !boosted, "crossfeed \(level.name) @\(rate): feed \(String(format: "%.2f", feed)) dB, no boost, no clip")
        }
    }
    let sleep = SleepTimer(); let t0 = Date()
    sleep.set(.minutes, minutes: 15, now: t0)
    check(abs((sleep.remaining(now: t0, trackRemaining: 5, lastOfAlbum: false, lastOfQueue: false) ?? 0) - 900) < 0.01, "sleep: minutes")
    sleep.set(.endOfAlbum, now: t0)
    check(sleep.remaining(now: t0, trackRemaining: 30, lastOfAlbum: false, lastOfQueue: false) == nil && sleep.remaining(now: t0, trackRemaining: 30, lastOfAlbum: true, lastOfQueue: false) == 30, "sleep: end of album")
    check(SleepTimer.gain(nil) == 1 && SleepTimer.gain(9) == 1 && abs(SleepTimer.gain(4) - 0.25) < 1e-12 && SleepTimer.gain(0) == 0, "sleep: squared fade over the last 8 s")
    var pp = PlaybackPreferences(); pp.crossfadeSeconds = 6
    let ppj = try PlayerJson.decoder.decode(PlaybackPreferences.self, from: try PlayerJson.encoder.encode(pp))
    check(ppj.crossfadeSeconds == 6 && ppj.gapless && PlaybackPreferences().crossfadeSeconds == 0, "playback-settings.json round-trips; crossfade off by default")
    var eq = EqualizerPreferences(); eq.crossfeed = .chuMoy
    let eqj = String(decoding: try PlayerJson.encoder.encode(eq), as: UTF8.self)
    check(eqj.contains("\"ChuMoy\"") && EqualizerPreferences().crossfeed == .off && eq.profile.changesSamples(channels: 2) && !eq.profile.changesSamples(channels: 1), "crossfeed saved by name, off by default, stereo only")
}
// Offline render of the real node graph (two player/gain pairs → mixer → output processor) with
// AVAudioEngine manual rendering: no audio device is opened or changed.
do {
    let rate = 48000.0
    let fmt = AVAudioFormat(standardFormatWithSampleRate: rate, channels: 2)!
    func buffer(_ frames: Int, _ value: (Int, Int) -> Float) -> AVAudioPCMBuffer {
        let b = AVAudioPCMBuffer(pcmFormat: fmt, frameCapacity: AVAudioFrameCount(frames))!; b.frameLength = AVAudioFrameCount(frames)
        for c in 0..<2 { let p = b.floatChannelData![c]; for i in 0..<frames { p[i] = value(i, c) } }
        return b
    }
    final class Rig {
        let engine = AVAudioEngine(); let a = AVAudioPlayerNode(), b = AVAudioPlayerNode()
        let ga = AVAudioUnitEQ(numberOfBands: 0), gb = AVAudioUnitEQ(numberOfBands: 0)
        let fa = SampleFader(), fb = SampleFader(), eq = EqualizerProcessor(), out = OutputGain(), scope = ScopeBuffer()
        let tap = AVAudioUnitEQ(numberOfBands: 0)   // stands in for the output unit that hosts the processor
        init(_ fmt: AVAudioFormat) throws {
            for n in [a, b, ga, gb, tap] as [AVAudioNode] { engine.attach(n) }
            engine.connect(a, to: ga, format: fmt); engine.connect(ga, to: engine.mainMixerNode, format: fmt)
            engine.connect(b, to: gb, format: fmt); engine.connect(gb, to: engine.mainMixerNode, format: fmt)
            engine.disconnectNodeOutput(engine.mainMixerNode)
            engine.connect(engine.mainMixerNode, to: tap, format: fmt); engine.connect(tap, to: engine.outputNode, format: fmt)
            ga.bypass = true; gb.bypass = true; tap.bypass = true
            try engine.enableManualRenderingMode(.offline, format: fmt, maximumFrameCount: 4800)
            SampleFader.install(fa, on: ga.audioUnit); SampleFader.install(fb, on: gb.audioUnit)
            let ctx = Unmanaged.passUnretained(self).toOpaque()
            AudioUnitAddRenderNotify(tap.audioUnit, { ref, flags, _, _, frames, data in
                guard flags.pointee.contains(.unitRenderAction_PostRender), let data else { return noErr }
                let me = Unmanaged<Rig>.fromOpaque(ref).takeUnretainedValue(); let abl = UnsafeMutableAudioBufferListPointer(data)
                me.eq.process(abl, frames: Int(frames)); me.out.process(abl, frames: Int(frames))
                me.scope.capture(abl, frames: Int(frames), rate: 48000)   // the visualizers' read-only copy, as in AudioEngine
                return noErr
            }, ctx)
            try engine.start()
        }
        func render(_ frames: Int) throws -> [[Float]] {
            var l: [Float] = [], r: [Float] = []
            let out = AVAudioPCMBuffer(pcmFormat: engine.manualRenderingFormat, frameCapacity: 4800)!
            var left = frames
            while left > 0 {
                let n = AVAudioFrameCount(min(4800, left))
                _ = try engine.renderOffline(n, to: out)
                for i in 0..<Int(out.frameLength) { l.append(out.floatChannelData![0][i]); r.append(out.floatChannelData![1][i]) }
                left -= Int(n)
            }
            return [l, r]
        }
    }
    // 1. Same-album tracks back to back, EQ/crossfeed off, unity gains: bit-identical and gapless.
    var seed: UInt64 = 0x9E3779B97F4A7C15
    func rnd() -> Float { seed ^= seed << 13; seed ^= seed >> 7; seed ^= seed << 17; return Float(Int16(truncatingIfNeeded: Int(seed & 0xFFFF))) / 32768 }
    let x = buffer(48000) { _, _ in rnd() }, y = buffer(24000) { _, _ in rnd() }
    let rig = try Rig(fmt)
    rig.eq.publish(nil)
    rig.a.scheduleBuffer(x); rig.a.scheduleBuffer(y); rig.a.play()
    let o = try rig.render(72000)
    var identical = true
    for i in 0..<72000 { for c in 0..<2 { let src = i < 48000 ? x.floatChannelData![c][i] : y.floatChannelData![c][i - 48000]; if o[c][i] != src { identical = false } } }
    check(identical, "offline render: same-album tracks gapless and bit-identical with EQ/crossfeed off")
    // 1b. The same render with the fullscreen visualizer running: it reads the scope copy on its own
    //     thread while the graph renders. The graph gains no node and the output stays bit-identical.
    do {
        let rigV = try Rig(fmt); rigV.eq.publish(nil)
        let nodesBefore = rigV.engine.attachedNodes.count
        let worker = VisualizerWorker(screenWidth: 1920, screenHeight: 1080, seed: 7); worker.start()
        let l = UnsafeMutablePointer<Float>.allocate(capacity: 4096), r = UnsafeMutablePointer<Float>.allocate(capacity: 4096)
        defer { l.deallocate(); r.deallocate() }
        let reading = DispatchSemaphore(value: 0); var keepReading = true; let gate = NSLock()
        Thread {
            while gate.withLock({ keepReading }) {
                let got = rigV.scope.copyLatest(into: l, r, count: 1920)
                worker.submit(l, r, count: got.count, channels: 2, rate: Int(got.rate), dt: 1.0 / 120); usleep(2000)
            }
            reading.signal()
        }.start()
        rigV.a.scheduleBuffer(x); rigV.a.scheduleBuffer(y); rigV.a.play()
        let ov = try rigV.render(72000)
        gate.withLock { keepReading = false }; reading.wait(); _ = worker.waitIdle(milliseconds: 500)
        let drawn = worker.framesRendered; worker.stop()
        var same = true
        for i in 0..<72000 { for c in 0..<2 { let src = i < 48000 ? x.floatChannelData![c][i] : y.floatChannelData![c][i - 48000]; if ov[c][i] != src { same = false } } }
        check(same, "visualizer running: offline render still bit-identical (visualizer drew \(drawn) frames from the scope copy)")
        check(rigV.scope.written > 0, "visualizer running: the scope copy is filled from the post-processing signal (\(rigV.scope.written) frames; blocks are skipped, never waited for, while a reader holds the lock)")
        check(rigV.engine.attachedNodes.count == nodesBefore, "visualizer adds no node to the audio graph (\(nodesBefore) nodes before and after)")
    }
    // 2. Flat or disabled EQ adds nothing to the path.
    check(!EqualizerProfile(enabled: true, preampDb: 0, bands: [EqualizerBand(.peak, 1000, 0, 1)]).changesSamples(channels: 2), "flat EQ is not inserted")
    // 3. Crossfade: both sides DC 0.5 → output stays 0.5 (equal gain); with the incoming side silent the fade-out
    //    curve is measured for its largest sample-to-sample step.
    for silentIncoming in [false, true] {
        let r2 = try Rig(fmt); r2.eq.publish(nil)
        r2.a.scheduleBuffer(buffer(48000 * 4) { _, _ in 0.5 }); r2.a.play()
        _ = try r2.render(48000)
        let fadeFrames = 2 * 48000
        r2.fa.start(.fadeOut, frames: fadeFrames); r2.fb.start(.fadeIn, frames: fadeFrames)
        r2.b.scheduleBuffer(buffer(48000 * 4) { _, _ in silentIncoming ? 0 : 0.5 }); r2.b.play()
        let f = try r2.render(fadeFrames + 4800)
        if !silentIncoming {
            let dev = (0..<fadeFrames).map { abs(Double(f[0][$0]) - 0.5) }.max() ?? 1
            check(dev < 1e-6, "offline crossfade sums to an equal-gain envelope (max deviation \(String(format: "%.1e", dev)))")
            check(f[0][fadeFrames + 100] == 0.5, "after the crossfade the incoming track is at unity")
        } else {
            var step = 0.0
            for i in 1..<fadeFrames { step = max(step, abs(Double(f[0][i]) - Double(f[0][i - 1])) / 0.5) }
            check(step < 1e-4 && abs(f[0][fadeFrames + 10]) < 1e-9, "per-sample fade-out: largest gain step \(String(format: "%.1e", step)) (10 ms node steps were ~7.9e-3 for 2 s), silent at the end")
        }
    }
    // 4. Sleep fade: targets from the 0.1 s tick over the last 8 s ramp per sample to silence; then unity returns.
    let r3 = try Rig(fmt); r3.eq.publish(nil); r3.out.rampFrames = 4800
    r3.a.scheduleBuffer(buffer(48000 * 12) { _, _ in 0.5 }); r3.a.play()
    var tail: [Float] = [], prev: Float = 0.5, maxStep = 0.0
    var left = 8.4
    while left > -0.2 {
        r3.out.setTarget(SleepTimer.gain(max(0, left)))
        let f = try r3.render(4800)
        for v in f[0] { maxStep = max(maxStep, Double(abs(v - prev)) / 0.5); prev = v }
        tail = f[0]; left -= 0.1
    }
    check(tail.last.map { abs($0) < 1e-9 } ?? false, "sleep fade reaches silence at 8 s (largest per-sample step \(String(format: "%.1e", maxStep)))")
    r3.out.setTarget(1)
    let back = try r3.render(9600)
    check(back[0].last == 0.5 && r3.out.currentGain == 1, "after the sleep stop the stream gain returns to 1 (volume setting untouched)")
    // 5. DSD never crossfades (macOS has no DoP path; DSD is decoded to PCM).
    let dsd = Track(); dsd.path = "/x.dsf"; dsd.album = "D"; dsd.seconds = 300
    let pcm = Track(); pcm.path = "/y.flac"; pcm.album = "P"; pcm.seconds = 300
    check(dsd.isDsd && AudioEngine.crossfadeApplies(pcm, dsd, seconds: 6), "crossfade rule itself is format-neutral; AudioEngine.crossfade refuses DSD (checked below)")
    check(!AudioEngine().crossfade(to: dsd, seconds: 6), "AudioEngine.crossfade refuses a DSD track (and never runs while nothing plays)")
}
// Listening log and statistics core (ListeningStatsTests.cs essentials), isolated temp directory.
do {
    let dir = NSTemporaryDirectory() + "faemyr-selftest-log-" + UUID().uuidString
    let log = PlayLog(directory: dir)
    let t = Track(); t.path = "/m/a.flac"; t.title = "A"; t.artist = "Above & Beyond"; t.album = "X"; t.albumArtist = "Above & Beyond"; t.seconds = 200
    log.add(.from(t, started: Date(), seconds: 120, counted: true)); try log.save()
    try FileHandle(forWritingTo: URL(fileURLWithPath: log.path)).seekToEnd()
    let h = try FileHandle(forWritingTo: URL(fileURLWithPath: log.path)); try h.seekToEnd(); try h.write(contentsOf: Data("{\"t\":12,\"p\"".utf8)); try h.close()
    let reread = PlayLog(directory: dir); reread.add(.from(t, started: Date(), seconds: 60, counted: false)); try reread.save()
    let again = PlayLog(directory: dir).allEvents
    check(again.count == 2 && again[0].seconds == 120 && again[1].counted == false, "play log appends, skips a cut-off line, starts a fresh line")
    let sum = ListeningStatistics.compute(library: [t], totals: [:], log: again, range: .last30Days, now: Date())
    check(sum.plays == 1 && abs(sum.seconds - 180) < 0.01 && sum.topArtists.first?.name == "Above & Beyond", "30-day summary counts plays and seconds; compound artist stays whole")
    try? FileManager.default.removeItem(atPath: dir)
}
// Local radio scoring (ListeningStatsTests.cs radio part), seeded and offline.
do {
    func track(_ i: Int, artist: String, genre: String, year: Int, album: String) -> Track {
        let t = Track(); t.path = "/r/\(i).flac"; t.title = "T\(i)"; t.artist = artist; t.albumArtist = artist; t.album = album; t.seconds = 200
        t.fields = [MetadataField("Vorbis / GENRE", genre), MetadataField("Vorbis / DATE", "\(year)")]; return t
    }
    let seed = track(0, artist: "A", genre: "Trance", year: 2004, album: "S")
    let same = track(1, artist: "B", genre: "Trance", year: 2005, album: "X")
    let far = track(2, artist: "C", genre: "Jazz", year: 1960, album: "Y")
    let ps = LocalRadio.describe(seed)
    check(LocalRadio.similarity(ps, LocalRadio.describe(same)) > LocalRadio.similarity(ps, LocalRadio.describe(far)), "radio: shared genre and close year score higher")
    let liked = track(3, artist: "D", genre: "Trance", year: 2004, album: "Z"); liked.rating = 5; liked.isFavorite = true
    let disliked = track(4, artist: "E", genre: "Trance", year: 2004, album: "W"); disliked.rating = 1
    let now = Date()
    check(LocalRadio.affinity(liked, plays: 5, lastPlayed: nil, artistPlays: 0, now: now) > LocalRadio.affinity(disliked, plays: 5, lastPlayed: nil, artistPlays: 0, now: now), "radio: favourite 5-star rises, 1-star sinks")
    check(LocalRadio.affinity(same, plays: 3, lastPlayed: now.addingTimeInterval(-3600), artistPlays: 0, now: now) < LocalRadio.affinity(same, plays: 3, lastPlayed: now.addingTimeInterval(-5 * 3600), artistPlays: 0, now: now) - 5, "radio: heard in the last three hours is held back")
    var lib: [Track] = [seed]
    for i in 1...60 { lib.append(track(i, artist: "Artist \(i % 6)", genre: i % 3 == 0 ? "Jazz" : "Trance", year: 2000 + i % 10, album: "Album \(i % 12)")) }
    var r1 = SeededRandom(seed: 42), r2 = SeededRandom(seed: 42)
    let a = LocalRadio.pick(library: lib, current: seed, origin: seed, recent: [], exclude: [lib[5].path.lowercased()], history: [:], count: 8, random: &r1, now: now, available: { _ in true })
    let b = LocalRadio.pick(library: lib, current: seed, origin: seed, recent: [], exclude: [lib[5].path.lowercased()], history: [:], count: 8, random: &r2, now: now, available: { _ in true })
    check(a.count == 8 && a.map(\.path) == b.map(\.path), "radio: 8 picks, reproducible with the same seed")
    check(!a.contains { $0 === seed || $0 === lib[5] }, "radio: current and excluded tracks are skipped")
    var spaced = true
    for i in 0..<a.count { let window = a[max(0, i - 3)..<i].map(\.artist); if window.contains(a[i].artist) { spaced = false } }
    check(spaced, "radio: an artist does not repeat within three tracks")
    var big: [Track] = []
    for i in 0..<20000 { big.append(track(i, artist: "Artist \(i % 900)", genre: ["Trance", "House", "Rock", "Jazz"][i % 4], year: 1970 + i % 50, album: "Album \(i % 2000)")) }
    var r3 = SeededRandom(seed: 7); let t0 = Date()
    let batch = LocalRadio.pick(library: big, current: big[0], origin: big[0], recent: [], exclude: [], history: [:], count: 8, random: &r3, now: now, available: { _ in true })
    let elapsed = Date().timeIntervalSince(t0)
    check(batch.count == 8 && elapsed < 3, "radio: 20,000-track batch in \(String(format: "%.2f", elapsed)) s")
}
// Crossfade handover in the listening log: drive the tracker with the positions the engine reports.
do {
    let a = Track(); a.path = "/h/a.flac"; a.title = "A"; a.artist = "X"; a.album = "One"; a.seconds = 300
    let b = Track(); b.path = "/h/b.flac"; b.title = "B"; b.artist = "Y"; b.album = "Two"; b.seconds = 300
    let tr = ListeningTracker(); var log: [PlayEvent] = []
    let t0 = Date()
    if let e = tr.begin(a, position: 0, now: t0) { log.append(e) }
    var pos = 0.0
    for _ in 0..<2940 { pos += 0.1; _ = tr.update(position: pos, playing: true) }   // 294 s of A, then a 6 s crossfade starts
    let handover = t0.addingTimeInterval(294)
    if let e = tr.begin(b, position: 0, now: handover) { log.append(e) }            // B becomes current at the handover
    pos = 0; for _ in 0..<100 { pos += 0.1; _ = tr.update(position: pos, playing: true) }
    if let e = tr.finish() { log.append(e) }
    check(log.count == 2 && abs(log[0].seconds - 294) < 0.05 && log[0].counted && log[0].path == a.path, "handover: outgoing listen closes with its heard seconds (\(log.first.map { String($0.seconds) } ?? "-"))")
    check(log.count == 2 && log[1].path == b.path && log[1].time == Int64(handover.timeIntervalSince1970) && abs(log[1].seconds - 10) < 0.05, "handover: incoming track counts from its own start")
    // Pause and seek: paused time and position jumps add nothing.
    let p = ListeningTracker(); _ = p.begin(a, position: 0)
    pos = 0; for _ in 0..<50 { pos += 0.1; _ = p.update(position: pos, playing: true) }
    for _ in 0..<50 { _ = p.update(position: pos, playing: false) }                // paused 5 s
    pos = 200; _ = p.update(position: pos, playing: true)                            // seek forward
    for _ in 0..<30 { pos += 0.1; _ = p.update(position: pos, playing: true) }
    pos = 20; _ = p.update(position: pos, playing: true)                             // seek back
    let e = p.finish()
    check(e.map { abs($0.seconds - 8) < 0.05 } ?? false, "listening: pause and seeks are not counted (\(e.map { String($0.seconds) } ?? "-") s)")
}
// Browse and M3U (LibraryToolsTests.cs essentials), isolated temp folder.
do {
    let dir = NSTemporaryDirectory() + "faemyr-selftest-m3u-" + UUID().uuidString
    try FileManager.default.createDirectory(atPath: dir + "/Music/Artist/Album", withIntermediateDirectories: true)
    func t(_ name: String, genre: String, year: String, composer: String = "") -> Track {
        let x = Track(); x.path = dir + "/Music/Artist/Album/" + name; x.title = name; x.artist = "Artist"; x.albumArtist = "Artist"; x.album = "Album"; x.seconds = 181
        x.fields = [MetadataField("Vorbis / GENRE", genre), MetadataField("Vorbis / DATE", year)] + (composer.isEmpty ? [] : [MetadataField("Vorbis / COMPOSER", composer)]); return x
    }
    let lib = [t("01 Bir.flac", genre: "Rock", year: "1999", composer: "Ilık"), t("02 İki.flac", genre: "rock; Pop", year: "2004"), t("03 Üç.flac", genre: "", year: "")]
    let genres = LibraryBrowser.genres(lib)
    check(genres.map(\.name) == ["Pop", "Rock", "Tür bilgisi olmayanlar"] || genres.map(\.name) == ["Pop", "Rock", "Tracks without a genre"], "browse: genres merge spelling variants, unknown last (\(genres.map(\.name)))")
    check(LibraryBrowser.years(lib).map(\.key) == ["2004", "1999", LibraryBrowser.unknown], "browse: years newest first, unknown last")
    let top = LibraryBrowser.folders(lib, parent: "", roots: [dir + "/Music"])
    check(top.count == 1 && top[0].hasChildren && LibraryBrowser.folders(lib, parent: top[0].key, roots: [dir + "/Music"]).first?.name == "Artist", "browse: folders start at the library root and drill down")
    var err = ""; let q = TrackQuery.compile("genre:pop composer:ilik folder:Album", nil, &err)
    check(err.isEmpty && lib.filter(q).isEmpty && lib.filter(TrackQuery.compile("composer:ILIK", nil, &err)).count == 1, "query: genre:, composer:, folder: rules")
    // Import: relative, absolute, file://, Windows path tail, BOM, a stream and a missing file.
    let m3u = dir + "/list.m3u8"
    let body = "#EXTM3U\n#EXTINF:181,Artist - Bir\nMusic/Artist/Album/01 Bir.flac\n" + lib[1].path + "\n" + URL(fileURLWithPath: lib[2].path).absoluteString + "\nD:\\Old\\Album\\01 Bir.flac\nhttp://radio.example/stream\nMusic/Missing.flac\n"
    try (Data([0xEF, 0xBB, 0xBF]) + Data(body.utf8)).write(to: URL(fileURLWithPath: m3u))
    let r = try M3u.read(m3u, library: lib)
    check(r.matched == lib.map(\.path) && r.duplicates == 1 && r.unmatched.count == 2, "m3u: relative, absolute, file:// and BOM read; duplicate once; stream and missing reported (\(r.unmatched))")
    // Legacy Turkish code page .m3u.
    let legacy = dir + "/eski.m3u"
    try ("Music/Artist/Album/02 İki.flac\n".data(using: .windowsCP1254)!).write(to: URL(fileURLWithPath: legacy))
    check((try M3u.read(legacy, library: lib)).matched == [lib[1].path], "m3u: non-UTF-8 .m3u read with the legacy code page")
    // Round trip: export (relative), import, same order; CUE tracks are skipped.
    let cue = Track(); cue.path = dir + "/x.cue#1"; cue.cueSheetPath = dir + "/x.cue"; cue.title = "Cue"
    let order = [lib[2], lib[0], cue, lib[1]]
    let out = dir + "/export.m3u8"
    let w = try M3u.write(order, to: out, relative: true)
    let text = String(decoding: FileManager.default.contents(atPath: out)!, as: UTF8.self)
    check(w.written == 3 && w.skipped == 1 && text.hasPrefix("#EXTM3U\n#EXTINF:181,Artist - 03 Üç.flac\nMusic/Artist/Album/03"), "m3u: export writes #EXTINF and relative paths as UTF-8, skips CUE")
    check((try M3u.read(out, library: lib)).matched == [lib[2].path, lib[0].path, lib[1].path], "m3u: export → import keeps the track order")
    try? FileManager.default.removeItem(atPath: dir)
}
// Tag editing, safe FLAC writing, cover search and ListenBrainz (LibraryToolsTests.cs / ScrobblingTests.cs essentials).
// Everything runs in an isolated temp folder with synthetic files; no network, no Keychain, no real library.
final class FakeHTTP: @unchecked Sendable {
    let lock = NSLock()
    var requests: [URLRequest] = []
    var reply: (URLRequest) throws -> (Data, Int, [String: String]) = { _ in (Data("{}".utf8), 200, [:]) }
    func handle(_ r: URLRequest) throws -> (Data, Int, [String: String]) { lock.lock(); requests.append(r); let f = reply; lock.unlock(); return try f(r) }
    func clear() { lock.lock(); requests.removeAll(); lock.unlock() }
    var bodies: [String] { lock.lock(); defer { lock.unlock() }; return requests.compactMap { $0.httpBody.map { String(decoding: $0, as: UTF8.self) } } }
}
func SHA256Hex(_ d: Data) -> String { SHA256.hash(data: d).map { String(format: "%02x", $0) }.joined() }
extension Process {
    static func run(_ tool: String, _ args: [String]) throws -> Data {
        let p = Process(); p.executableURL = URL(fileURLWithPath: tool); p.arguments = args
        let out = Pipe(); p.standardOutput = out; p.standardError = Pipe(); try p.run()
        let d = out.fileHandleForReading.readDataToEndOfFile(); p.waitUntilExit(); return d
    }
}
/// Minimal stored-entry ZIP writer for crafted archives (zip-slip, links, lying sizes).
func craftZip(_ path: String, _ entries: [(name: String, data: Data, mode: UInt32, claimedSize: UInt32?)]) throws {
    var table = [UInt32](repeating: 0, count: 256)
    for i in 0..<256 { var c = UInt32(i); for _ in 0..<8 { c = c & 1 != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1 }; table[i] = c }
    func crc(_ d: Data) -> UInt32 { var c: UInt32 = 0xFFFFFFFF; for b in d { c = table[Int((c ^ UInt32(b)) & 0xFF)] ^ (c >> 8) }; return c ^ 0xFFFFFFFF }
    func le16(_ v: Int) -> Data { Data([UInt8(v & 0xFF), UInt8(v >> 8 & 0xFF)]) }
    func le32(_ v: UInt32) -> Data { Data((0..<4).map { UInt8(truncatingIfNeeded: v >> (8 * $0)) }) }
    var out = Data(), central = Data()
    for e in entries {
        let name = Data(e.name.utf8), offset = UInt32(out.count), sum = crc(e.data), size = e.claimedSize ?? UInt32(e.data.count)
        let count = UInt32(e.data.count)
        let local: [Data] = [le32(0x04034b50), le16(20), le16(0), le16(0), le16(0), le16(0), le32(sum), le32(count), le32(count), le16(name.count), le16(0), name, e.data]
        let entry: [Data] = [le32(0x02014b50), le16(3 << 8 | 20), le16(20), le16(0), le16(0), le16(0), le16(0), le32(sum), le32(count), le32(size),
                             le16(name.count), le16(0), le16(0), le16(0), le16(0), le32(e.mode << 16), le32(offset), name]
        for d in local { out.append(d) }
        for d in entry { central.append(d) }
    }
    let cdOffset = UInt32(out.count)
    let end: [Data] = [central, le32(0x06054b50), le16(0), le16(0), le16(entries.count), le16(entries.count), le32(UInt32(central.count)), le32(cdOffset), le16(0)]
    for d in end { out.append(d) }
    try out.write(to: URL(fileURLWithPath: path))
}
final class Clock: @unchecked Sendable { var now = Date(timeIntervalSince1970: 1_800_000_000) }
func makeFlac(_ dir: String, _ name: String, seconds: Double = 2) throws -> String {
    let rate = 44100, frames = Int(Double(rate) * seconds)
    var pcm = Data(); pcm.reserveCapacity(frames * 4)
    for i in 0..<frames { let v = Int16(8000 * sin(Double(i) * 2 * .pi * 440 / Double(rate))); for _ in 0..<2 { withUnsafeBytes(of: v.littleEndian) { pcm.append(contentsOf: $0) } } }
    func le(_ v: Int, _ n: Int) -> Data { Data((0..<n).map { UInt8(truncatingIfNeeded: v >> (8 * $0)) }) }
    var wav = Data("RIFF".utf8)
    for part in [le(36 + pcm.count, 4), Data("WAVEfmt ".utf8), le(16, 4), le(1, 2), le(2, 2), le(rate, 4), le(rate * 4, 4), le(4, 2), le(16, 2), Data("data".utf8), le(pcm.count, 4), pcm] { wav.append(part) }
    let w = dir + "/" + name + ".wav", f = dir + "/" + name + ".flac"
    try wav.write(to: URL(fileURLWithPath: w))
    let p = Process(); p.executableURL = URL(fileURLWithPath: "/usr/bin/afconvert"); p.arguments = ["-f", "flac", "-d", "flac", w, f]
    try p.run(); p.waitUntilExit(); try? FileManager.default.removeItem(atPath: w)
    guard p.terminationStatus == 0 else { throw MetadataError.message("afconvert failed") }
    return f
}
do {
    let dir = NSTemporaryDirectory() + "faemyr-selftest-tags-" + UUID().uuidString
    try FileManager.default.createDirectory(atPath: dir, withIntermediateDirectories: true)
    defer { try? FileManager.default.removeItem(atPath: dir) }
    // Values
    var a = TagValues(); a.title = "A"; a.genre = ""
    var b = TagValues(); b.artist = "X"; b.genre = "Rock"
    check(a.merged(b).names == ["TITLE", "ARTIST", "GENRE"] && a.merged(b).genre == "Rock" && a.merged(b).without(b).names == ["TITLE"], "tags: merge and without")
    check(TagValues.validYear("") && TagValues.validYear("1997") && !TagValues.validYear("97") && !TagValues.validYear("0999") && !TagValues.validYear("２０００"), "tags: year must be four ASCII digits or empty")
    // Apply: replaces values, keeps the file's fields under a Faemyr key, idempotent.
    let t = Track(); t.path = dir + "/Song.flac"; t.title = "File title"; t.artist = "File artist"; t.album = "Album"; t.albumArtist = "File artist"
    t.fields = [MetadataField("Vorbis / GENRE", "Pop"), MetadataField("Vorbis / DATE", "2001")]
    var o = TagValues(); o.title = "Edited"; o.genre = "Jazz; Soul"; o.year = ""
    TagFields.apply(t, o); let once = t.fields; TagFields.apply(t, o)
    check(t.title == "Edited" && TagFields.genres(t) == ["Jazz", "Soul"] && TagFields.yearText(t).isEmpty && t.fields == once && t.fields.contains { $0.key == TagFields.marker }, "tags: app-only values apply, empty year clears, idempotent")
    // Store: Windows JSON shape, case-insensitive paths, relocation, managed covers, refuses to overwrite an unreadable file.
    let store = TagOverrideStore(directory: dir)
    try store.set([t.path: o])
    let json = String(decoding: FileManager.default.contents(atPath: dir + "/tag-overrides.json")!, as: UTF8.self)
    check(json.contains("\"Title\" : \"Edited\"") && json.contains("\"Year\" : \"\"") && !json.contains("Artist") && !json.contains("null"), "tags: tag-overrides.json uses the Windows keys and omits unset fields")
    check(TagOverrideStore(directory: dir).get(t.path.uppercased())?.title == "Edited", "tags: overrides reload and match paths case-insensitively")
    try store.relocate([t.path: dir + "/Moved/Song.flac"])
    check(!store.has(t.path) && TagOverrideStore(directory: dir).get(dir + "/Moved/Song.flac")?.genre == "Jazz; Soul", "tags: overrides follow a moved file")
    let png = Data([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]) + Data(repeating: 7, count: 64)
    try png.write(to: URL(fileURLWithPath: dir + "/pick.png"))
    let managed = try store.importCover(dir + "/pick.png")
    check(managed.hasPrefix(dir + "/tag-covers/") && managed.hasSuffix(".img") && (managed as NSString).lastPathComponent.count == 36, "tags: chosen cover is copied into managed storage")
    try "{broken".write(toFile: dir + "/bad/tag-overrides.json".replacingOccurrences(of: "/bad/", with: "/"), atomically: true, encoding: .utf8)
    let broken = TagOverrideStore(directory: dir)
    check(!broken.loadError.isEmpty && (try? broken.set([t.path: o])) == nil && String(decoding: FileManager.default.contents(atPath: dir + "/tag-overrides.json")!, as: UTF8.self) == "{broken", "tags: an unreadable overrides file is never overwritten")
    try FileManager.default.removeItem(atPath: dir + "/tag-overrides.json")
    // History: newest blocks older on the same track; Windows timestamps read.
    let history = TagHistory(directory: dir)
    let first = TagHistoryEntry(summary: "one", items: [TagHistoryItem(path: "p1"), TagHistoryItem(path: "p2")])
    let second = TagHistoryEntry(summary: "two", items: [TagHistoryItem(path: "P2")])
    try history.add(first); try history.add(second)
    check(history.undoBlocker(first) != nil && history.undoBlocker(second) == nil, "history: a newer change on the same track blocks undo")
    second.undone = true; try history.save()
    check(TagHistory(directory: dir).entries.count == 2 && history.undoBlocker(first) == nil, "history: after undoing the newer change the older one can be undone")
    let winJson = #"[{"Id":"abc","Time":"2026-12-08T10:00:00.1234567+03:00","Files":false,"Summary":"w","Undone":false,"BackupRemoved":false,"Items":[{"Path":"C:\\M\\a.flac","Before":{"Title":"T"},"OriginalHash":"","EditedHash":"","Backup":"","AudioStart":0,"AudioEnd":0,"FullCopy":false}]}]"#
    let winDir = dir + "/win"; try FileManager.default.createDirectory(atPath: winDir, withIntermediateDirectories: true)
    try winJson.write(toFile: winDir + "/tag-history.json", atomically: true, encoding: .utf8)
    let wh = TagHistory(directory: winDir)
    check(wh.loadError.isEmpty && wh.entries.first?.time == Date(timeIntervalSince1970: 1796713200.123) && wh.entries.first?.items.first?.before?.title == "T", "history: a Windows tag-history.json is read (7-digit fractions, offset)")
    // Moves are found by content fingerprint; ambiguous ones are left alone.
    func sig(_ p: String, _ s: String) -> Track { let x = Track(); x.path = p; x.fileSignature = s; return x }
    let moves = TrackRelocation.moves(gone: [sig("/old/a", "S1"), sig("/old/b", "S2"), sig("/old/c", "S3")], added: [sig("/new/a", "S1"), sig("/new/b1", "S2"), sig("/new/b2", "S2")])
    check(moves == ["/old/a": "/new/a"], "tags: moved files are matched by fingerprint, duplicates are not guessed")

    // Safe FLAC writing on a synthetic file.
    let flac = try makeFlac(dir, "Synthetic")
    let originalHash = try TagFileWriter.fileHash(flac)
    let region = TagFileWriter.audioRegion(flac)!
    let audioBefore = FileManager.default.contents(atPath: flac)!.subdata(in: Int(region.start)..<Int(region.end))
    var change = TagValues(); change.title = "Yeni başlık"; change.artist = "Ayşe; Ömer"; change.genre = "Türkü"; change.year = "1997"; change.number = 3
    let jpeg = Data([0xFF, 0xD8, 0xFF, 0xE0]) + Data(repeating: 1, count: 200)
    try jpeg.write(to: URL(fileURLWithPath: dir + "/cover.jpg")); change.cover = dir + "/cover.jpg"
    let backups = dir + "/tag-backups/e1"
    let outcome = TagFileWriter.write(flac, change, backupFolder: backups, index: 0)
    check(outcome.written, "flac: tags written (\(outcome.message))")
    let reread = try await MetadataReader.read(flac, covers: dir + "/covers")
    check(reread.title == "Yeni başlık" && reread.artist == "Ayşe / Ömer" && TagFields.genres(reread) == ["Türkü"] && TagFields.yearText(reread) == "1997" && reread.number == 3, "flac: values read back (\(reread.title) | \(reread.artist))")
    let newRegion = TagFileWriter.audioRegion(flac)!
    check(FileManager.default.contents(atPath: flac)!.subdata(in: Int(newRegion.start)..<Int(newRegion.end)) == audioBefore, "flac: audio frames are byte-identical after the write")
    check(TagFileWriter.streamInfo(flac) != nil && FileManager.default.fileExists(atPath: backups + "/0.head") && FileManager.default.fileExists(atPath: backups + "/0.tail"), "flac: STREAMINFO kept and the original tag regions backed up")
    check(!(try FileManager.default.contentsOfDirectory(atPath: dir)).contains { $0.hasSuffix(".tmp") }, "flac: no work copy left beside the file")
    // Second edit on the now-tagged file replaces values instead of adding them.
    var again = TagValues(); again.artist = "Tek sanatçı"; again.year = ""
    let second2 = TagFileWriter.write(flac, again, backupFolder: dir + "/tag-backups/e2", index: 0)
    let reread2 = try await MetadataReader.read(flac, covers: dir + "/covers")
    check(second2.written && reread2.artist == "Tek sanatçı" && TagFields.yearText(reread2).isEmpty && reread2.title == "Yeni başlık", "flac: a second edit replaces and clears values")
    // Undo restores the exact original bytes, newest first.
    let undo2 = TagFileWriter.restore(second2.item!, backupFolder: dir + "/tag-backups/e2"), undo1 = TagFileWriter.restore(outcome.item!, backupFolder: backups)
    let restoredHash = try TagFileWriter.fileHash(flac)
    check(undo2 == nil && undo1 == nil && restoredHash == originalHash, "flac: undo restores the original file byte for byte")
    // A file changed by someone else after the edit is not restored.
    let third = TagFileWriter.write(flac, change, backupFolder: dir + "/tag-backups/e3", index: 0)
    let h = FileHandle(forWritingAtPath: flac)!; try h.seekToEnd(); try h.write(contentsOf: Data([0])); try h.close()
    check(third.written && TagFileWriter.restore(third.item!, backupFolder: dir + "/tag-backups/e3") != nil, "flac: undo refuses a file changed after Faemyr's edit")
    // Refusals: other formats, read-only files.
    let mp3 = dir + "/x.mp3"; try Data([0xFF, 0xFB, 0x90, 0x00]).write(to: URL(fileURLWithPath: mp3))
    check(!TagFileWriter.write(mp3, change, backupFolder: dir + "/b", index: 0).written, "flac: other formats are not written on macOS")
    let ro = try makeFlac(dir, "ReadOnly", seconds: 0.5); try FileManager.default.setAttributes([.posixPermissions: 0o444], ofItemAtPath: ro)
    let roHash = try TagFileWriter.fileHash(ro)
    let roWritten = TagFileWriter.write(ro, change, backupFolder: dir + "/b2", index: 0).written, roAfter = try TagFileWriter.fileHash(ro)
    check(!roWritten && roAfter == roHash, "flac: a read-only file is left alone")
    try? FileManager.default.setAttributes([.posixPermissions: 0o644], ofItemAtPath: ro)

    // Cover search: only album and artist go to MusicBrainz, with the app's user agent; images from Cover Art Archive.
    let fake = FakeHTTP()
    let mbid = "f5093c06-23e3-404f-aeaa-40f72885ee3a"
    let client = CoverArtClient(transport: { r in
        let (d, c, _) = try fake.handle(r)
        if r.url?.host == "musicbrainz.org" { return (Data(#"{"release-groups":[{"id":"\#(mbid)","title":"Album","first-release-date":"1997-05-01","primary-type":"Album","artist-credit":[{"name":"Ayşe","joinphrase":" & "},{"name":"Ömer"}]},{"id":"bad"}]}"#.utf8), 200) }
        return (r.url!.path.hasSuffix("-250") ? jpeg : d, r.url!.path.hasSuffix("-250") ? 200 : 404)
    })
    let started = Date()
    let found = try await client.search(album: "Album: \"Live\"", artist: "Ayşe")
    _ = try await client.search(album: "Album", artist: "")
    let elapsed = Date().timeIntervalSince(started)
    let img = try await client.image(mbid, size: 250), missing = try await client.image(mbid, size: 1200)
    let ua = fake.requests.first?.value(forHTTPHeaderField: "User-Agent") ?? ""
    check(found.count == 1 && found[0].artist == "Ayşe & Ömer" && found[0].year == "1997" && img == jpeg && missing == nil, "cover: candidates parsed, invalid ids skipped, missing cover is nil")
    check(ua.hasPrefix("Faemyr/") && ua.contains("github.com/berkcankara/FAEMYR") && !ua.contains("@"), "cover: user agent names the app and the repository only")
    check(client.requests.allSatisfy { $0.hasPrefix("https://musicbrainz.org/") || $0.hasPrefix("https://coverartarchive.org/") } && client.requests[0].contains("releasegroup%3A%22Album%5C%3A%20%5C%22Live%5C%22%22"), "cover: requests go only to MusicBrainz and Cover Art Archive, query escaped (\(client.requests[0]))")
    check(elapsed >= 0.95, "cover: MusicBrainz requests are spaced one second apart (\(String(format: "%.2f", elapsed)) s)")

    // Scrobbling rule and session.
    let song = Track(); song.path = dir + "/Moved/Song.flac"; song.title = "File title"; song.artist = "File artist"; song.albumArtist = "File artist"; song.album = "Album"; song.seconds = 600; song.number = 2
    song.fields = [MetadataField("Vorbis / MUSICBRAINZ_TRACKID", "AAAAAAAA-BBBB-CCCC-DDDD-EEEEEEEEEEEE"), MetadataField("ID3 / MusicBrainz Artist Id", "11111111-2222-3333-4444-555555555555/66666666-7777-8888-9999-000000000000")]
    check(ScrobbleRule.threshold(600) == 240 && ScrobbleRule.threshold(100) == 50 && !ScrobbleRule.eligible({ let x = Track(); x.artist = "a"; x.title = "b"; x.seconds = 30; return x }()), "scrobble: half or four minutes; 30 s and shorter never count")
    let session = ScrobbleSession(song)
    let s1 = session.update(listened: 1), s2 = session.update(listened: 2.5), s3 = session.update(listened: 239), s4 = session.update(listened: 240), s5 = session.update(listened: 500)
    check(!s1.nowPlaying && s2.nowPlaying && !s3.nowPlaying && !s3.scrobble && s4.scrobble && !s5.scrobble && !s5.nowPlaying, "scrobble: now playing after 2 s and the scrobble at the threshold, each once")
    store.apply(song)   // the moved file's app-only edit (title "Edited")
    let item = ScrobbleRule.from(song, started: Date(timeIntervalSince1970: 1_800_000_000))
    check(item.title == "Edited" && item.albumArtist.isEmpty && item.recordingId == "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee" && item.artistIds?.count == 2 && item.started == 1_800_000_000, "scrobble: sends the app-only title and MusicBrainz ids")

    // ScrobbleCenter against a fake endpoint, with an in-memory token store.
    let sdir = dir + "/scrobble"; try FileManager.default.createDirectory(atPath: sdir, withIntermediateDirectories: true)
    let http = FakeHTTP(), clock = Clock(), tokens = MemoryTokenStore()
    let transport: ScrobbleTransport = { try http.handle($0) }
    let center = ScrobbleCenter(directory: sdir, tokens: tokens, transport: transport, clock: { clock.now })
    await center.enqueue(item); await center.nowPlaying(item); await center.send()
    let pending0 = await center.pendingCount
    check(pending0 == 0 && http.requests.isEmpty, "scrobble: nothing is queued or sent before an account is connected")
    http.reply = { r in r.url!.path == "/1/validate-token" ? (Data(#"{"valid":true,"user_name":"tester"}"#.utf8), 200, [:]) : (Data(#"{"status":"ok"}"#.utf8), 200, [:]) }
    let user = try await center.connect(token: "  secret-token  ")
    let settingsText = String(decoding: FileManager.default.contents(atPath: sdir + "/scrobble-settings.json") ?? Data(), as: UTF8.self)
    check(user == "tester" && tokens.read() == "secret-token" && !settingsText.contains("secret-token") && http.requests.last?.value(forHTTPHeaderField: "Authorization") == "Token secret-token", "scrobble: token validated, kept in the token store, never in the settings file")
    http.reply = { _ in throw URLError(.notConnectedToInternet) }
    var older = item; older.started -= 600; older.title = "Older"
    await center.enqueue(item); await center.enqueue(item); await center.enqueue(older)
    await center.send()
    let st = await center.status()
    let pending2 = await center.pendingCount
    check(pending2 == 2 && st.retryAt != nil && st.problem != nil, "scrobble: offline listens wait in the queue (deduplicated) with a backoff")
    let restarted = ScrobbleCenter(directory: sdir, tokens: tokens, transport: transport, clock: { clock.now })
    let rp = await restarted.pendingCount, ri = await restarted.items
    check(rp == 2 && ri.allSatisfy { $0.pending == .listenBrainz }, "scrobble: the queue file survives a restart")
    http.clear()
    http.reply = { _ in (Data(#"{"status":"ok"}"#.utf8), 200, [:]) }
    await center.send()
    check(http.requests.isEmpty, "scrobble: no retry before the backoff ends")
    clock.now += 120; await center.send()
    let body = http.bodies.first ?? ""
    let pendingSent = await center.pendingCount
    check(pendingSent == 0 && !FileManager.default.fileExists(atPath: sdir + "/scrobble-queue.json") && body.contains("\"listen_type\":\"import\"") && body.contains("\"listened_at\":1799999400") && !body.contains(dir) && !body.contains(".flac"), "scrobble: queue sent oldest first after the backoff; no paths in the payload")
    check(body.range(of: "\"track_name\":\"Older\"")!.lowerBound < body.range(of: "\"track_name\":\"Edited\"")!.lowerBound, "scrobble: oldest listen first")
    // Rate limit, a refused listen in a batch, and a revoked token.
    http.reply = { _ in (Data(), 429, ["retry-after": "30"]) }
    var x1 = item; x1.started += 1000; await center.enqueue(x1); await center.send()
    let limited = await center.status()
    check(limited.retryAt.map { abs($0.timeIntervalSince(clock.now) - 30) < 1 } == true, "scrobble: 429 waits as long as the service asks")
    clock.now += 31
    var bad = item; bad.started += 2000; bad.title = "Bad"; await center.enqueue(bad)
    http.reply = { r in String(decoding: r.httpBody ?? Data(), as: UTF8.self).contains("\"import\"") || String(decoding: r.httpBody ?? Data(), as: UTF8.self).contains("Bad") ? (Data(#"{"error":"bad"}"#.utf8), 400, [:]) : (Data("{}".utf8), 200, [:]) }
    await center.send()
    let afterBatch = await center.status()
    let pendingBatch = await center.pendingCount
    check(pendingBatch == 0 && afterBatch.dropped == 1, "scrobble: a refused batch is retried one by one; only the bad listen is dropped")
    http.reply = { _ in (Data(), 401, [:]) }
    var x2 = item; x2.started += 3000; await center.enqueue(x2); await center.send()
    let revoked = await center.status(), pendingRevoked = await center.pendingCount
    check(revoked.reconnect && pendingRevoked == 1, "scrobble: a revoked token asks to reconnect and keeps the listen")
    await center.disconnect()
    let pendingGone = await center.pendingCount, stillConnected = await center.connected
    check(tokens.read() == nil && pendingGone == 0 && !stillConnected, "scrobble: disconnect forgets the token and the listens waiting for it")
}
// Album quality tiers (AlbumQualityTests.cs essentials)
do {
    func t(_ codec: String, _ bits: Int, _ rate: Int) -> Track { let x = Track(); x.codec = codec; x.bits = bits; x.sampleRate = rate; x.path = "/a." + codec; return x }
    check(QualityTier.of(t("flac", 16, 44100)) == .bronze && QualityTier.of(t("flac", 16, 48000)) == .bronze, "bronze up to 16-bit / 48 kHz")
    check(QualityTier.of(t("flac", 24, 96000)) == .silver && QualityTier.of(t("flac", 16, 96000)) == .silver && QualityTier.of(t("flac", 24, 48000)) == .silver, "silver in between")
    check(QualityTier.of(t("flac", 24, 192000)) == .gold && QualityTier.of(t("flac", 32, 384000)) == .gold, "gold from 24-bit / 192 kHz")
    let dsd = Track(); dsd.path = "/a.dsf"; dsd.codec = "dsd_lsbf"; check(QualityTier.of(dsd) == .gold, "DSD is gold")
    check(QualityTier.of(t("mp3", 16, 44100)) == .none && QualityTier.of(t("flac", 0, 0)) == .none, "lossy and unknown keep the plain rim")
    do {
        // Increase Contrast: secondary text and lines move toward the text colour; surfaces become solid.
        func lum(_ c: RGBA) -> Double { func ch(_ v: UInt8) -> Double { let x = Double(v) / 255; return x <= 0.04045 ? x / 12.92 : pow((x + 0.055) / 1.055, 2.4) }; return 0.2126 * ch(c.r) + 0.7152 * ch(c.g) + 0.0722 * ch(c.b) }
        func ratio(_ a: RGBA, _ b: RGBA) -> Double { let x = lum(a), y = lum(b); return (max(x, y) + 0.05) / (min(x, y) + 0.05) }
        var ok = true, notes: [String] = []
        for id in ["dark", "light", "warm", "oled"] {
            let p = Themes.resolve(theme: id, appearance: AppearancePreferences()), q = Themes.increasedContrast(p)
            let before = ratio(p["Muted"], p["Canvas"]), after = ratio(q["Muted"], q["Canvas"])
            ok = ok && after > before && after >= 4.5 && q["Accent"] == p["Accent"] && q["Canvas"] == p["Canvas"] && ["GlassSurface", "HeaderSurface", "AlternateSurface"].allSatisfy { q.colors[$0] == nil || q[$0].a == 255 }
            // Rows keep readable text: an alternate row stays close to the list backdrop, never a different
            // brightness class (walkthrough: solid black rows in the light theme).
            ok = ok && ratio(q["Ink"], q["AlternateSurface"]) >= 7 && ratio(q["AlternateSurface"], q["GlassSurface"]) < 1.3
            notes.append(id + String(format: " %.1f→%.1f, row text %.1f", before, after, ratio(q["Ink"], q["AlternateSurface"])))
        }
        check(ok, "Increase Contrast: secondary text reaches at least 4.5:1 on the canvas in every theme, surfaces solid, rows readable, accent kept (" + notes.joined(separator: ", ") + ")")
    }
    check(QualityTier.of([t("flac", 24, 192000), t("flac", 16, 44100)]) == .bronze, "mixed album shows the lowest tier")
}
// Equalizer (EqualizerTests.cs essentials)
do {
    let boost = EqualizerProfile(enabled: true, preampDb: 0, bands: [EqualizerBand(.peak, 1000, 6, 1)])
    let d = EqualizerDesign.create(boost, 48000)
    check(abs(d.peakBoostDb - 6) < 0.05 && abs(d.effectivePreampDb + d.peakBoostDb) < 1e-9, "preamp lowered to cancel the peak boost")
    check(abs(d.responseDb(1000)) < 0.05 && d.responseDb(100) < -5.5, "response: 0 dB at the boosted peak, preamp elsewhere")
    check(!EqualizerProfile(enabled: true, preampDb: 0, bands: [EqualizerBand(.peak, 1000, 0, 1)]).changesSamples, "flat profile changes nothing")
    check(!EqualizerProfile(enabled: false, preampDb: -6, bands: [EqualizerBand(.lowPass, 200, 0, 0.7)]).changesSamples, "disabled profile changes nothing")
    check(Biquad.design(EqualizerBand(.peak, 30000, 6, 1), 44100) == nil, "band above Nyquist is skipped")
    let file = "Preamp: -6.2 dB\nFilter 1: ON LSC Fc 105 Hz Gain 5.5 dB Q 0.70\nFilter 2: ON PK Fc 2500 Hz Gain -3.4 dB Q 1.41\nFilter 3: OFF PK Fc 400 Hz Gain 2 dB Q 1\nFilter 4: ON XX Fc 400 Hz Gain 2 dB Q 1\n# comment"
    let r = ParametricEqualizerFile.parse(file, name: "Test")
    check(r.preset.bands.count == 2 && abs(r.preset.preampDb + 6.2) < 1e-9 && r.preset.bands[0].type == .lowShelf && r.warnings.count == 1, "AutoEQ ParametricEQ.txt import")
    var prefs = EqualizerPreferences(); prefs.enabled = true; prefs.bands = r.preset.bands; prefs.presets = [r.preset]
    let json = String(decoding: try PlayerJson.encoder.encode(prefs), as: UTF8.self)
    check(json.contains("\"LowShelf\"") && json.contains("\"GainDb\"") && json.contains("\"Presets\""), "equalizer.json uses the Windows names")
    let back = try PlayerJson.decoder.decode(EqualizerPreferences.self, from: Data(json.utf8))
    check(back.bands == prefs.bands && back.enabled, "equalizer.json round-trips")
    // A 300 Hz low-pass at 48 kHz must strongly attenuate a 5 kHz sine.
    let lp = EqualizerChain(EqualizerDesign.create(EqualizerProfile(enabled: true, preampDb: 0, bands: [EqualizerBand(.lowPass, 300, 0, 0.707)]), 48000), channels: 1, from: nil)
    var inE = 0.0, outE = 0.0
    for i in 0..<48000 { let x = sin(2 * Double.pi * 5000 * Double(i) / 48000); let y = lp.process(x, 0); if i > 4800 { inE += x * x; outE += y * y } }
    check(10 * log10(outE / inE) < -25, "low-pass chain attenuates 5 kHz")
}
// Maintenance (UpdateCheckerTests.cs / DataBackupTests.cs / DiagnosticsTests.cs essentials). Isolated temp folders,
// a fake GitHub endpoint and synthetic data; the real data folder, network and audio devices are never touched.
do {
    let root = NSTemporaryDirectory() + "faemyr-selftest-maint-" + UUID().uuidString
    defer { try? FileManager.default.removeItem(atPath: root) }
    ErrorLog.folderOverride = root + "/logs"

    // Update check: the newest eligible macOS release, never a Windows-only, foreign-host, unverifiable or draft one.
    func asset(_ name: String, _ url: String? = nil) -> [String: Any] { ["name": name, "size": 1234, "browser_download_url": url ?? "https://github.com/berkcankara/FAEMYR/releases/download/x/" + name] }
    func release(_ tag: String, pre: Bool = false, draft: Bool = false, _ assets: [[String: Any]]) -> [String: Any] {
        ["tag_name": tag, "prerelease": pre, "draft": draft, "html_url": "https://github.com/berkcankara/FAEMYR/releases/tag/" + tag, "assets": assets]
    }
    let sums = asset("SHA256SUMS.txt")
    let list: [[String: Any]] = [
        release("v0.10.61", [asset("Faemyr-Setup-0.10.61-x64.exe"), asset("Faemyr-0.10.61-win-x64.zip"), sums]),                       // Windows-only latest
        release("v0.11.0", draft: true, [asset("Faemyr-macOS-arm64-0.11.0.zip"), sums]),                                                 // draft
        release("macos-v0.10.60-preview", pre: true, [asset("Faemyr-macOS-arm64-0.10.60.zip", "https://evil.example/Faemyr-macOS-arm64-0.10.60.zip"), sums]), // foreign host
        release("macos-v0.10.59", [asset("Faemyr-macOS-arm64-0.10.59.zip", "https://github.com/berkcankara.evil.com/x/Faemyr-macOS-arm64-0.10.59.zip"), sums]), // look-alike host
        release("macos-v0.10.58", [asset("Faemyr-macOS-arm64-0.10.58.zip")]),                                                           // no SHA256SUMS
        release("macos-v0.10.57-preview", pre: true, [asset("Faemyr-macOS-x86_64-0.10.57.zip"), asset("Faemyr-macOS-arm64-0.10.57.zip"), sums]),
        release("macos-v0.10.56", [asset("Faemyr-macOS-arm64-0.10.56.dmg"), sums]),
        release("v0.10.53", [asset("Faemyr-macOS-arm64-0.10.53.zip"), sums]),                                                            // older
    ]
    let body = try JSONSerialization.data(withJSONObject: list)
    let preview = try UpdateChecker.choose(body, current: "0.10.54", allowPrerelease: true, arch: "arm64")
    check(preview?.version == "0.10.57" && preview?.assetName == "Faemyr-macOS-arm64-0.10.57.zip" && preview?.prerelease == true, "update: preview build gets the newest verifiable macOS pre-release for its architecture")
    let intel = try UpdateChecker.choose(body, current: "0.10.54", allowPrerelease: true, arch: "x86_64")
    check(intel?.assetName == "Faemyr-macOS-x86_64-0.10.57.zip", "update: Intel Mac gets the Intel package")
    let final = try UpdateChecker.choose(body, current: "0.10.54", allowPrerelease: false, arch: "arm64")
    check(final?.version == "0.10.56" && final?.prerelease == false, "update: a final build is never offered a pre-release")
    check(try UpdateChecker.choose(body, current: "0.10.57", allowPrerelease: true, arch: "arm64") == nil, "update: nothing newer → nil (Windows-only, draft, foreign host, no checksum skipped)")
    check(try UpdateChecker.choose(Data(#"[{"tag_name":"v0.10.62","assets":[]}]"#.utf8), current: "0.10.54", allowPrerelease: true) == nil, "update: Windows-only latest alone offers nothing")
    // The planned release next to the Windows ones: exact tag and asset names.
    let planned = try JSONSerialization.data(withJSONObject: [
        release("v0.10.56", [asset("Faemyr-0.10.56-Windows-x64-Setup.exe"), sums]),                    // Windows, newer, no mac asset
        release("macos-v0.10.55-preview", pre: true, [asset("Faemyr-macOS-arm64-0.10.55.zip"), sums]),
        release("v0.10.55", [asset("Faemyr-0.10.55-Windows-x64-Setup.exe"), sums]),
    ] as [[String: Any]])
    let next = try UpdateChecker.choose(planned, current: "0.10.54", allowPrerelease: true, arch: "arm64")
    check(UpdateChecker.parse("macos-v0.10.55-preview") == [0, 10, 55] && next?.tag == "macos-v0.10.55-preview" && next?.version == "0.10.55"
          && next?.assetName == "Faemyr-macOS-arm64-0.10.55.zip", "update: \"macos-v0.10.55-preview\" reads as 0.10.55 and is offered; Windows v0.10.56 without a mac asset is ignored")
    // 1.0.0 is a final build: it takes the next final macOS release and nothing else: not a pre-release (ticked, or
    // only named "-beta"/"-rc"), not a Windows release without a macOS package.
    let afterOne = try JSONSerialization.data(withJSONObject: [
        release("v1.0.4", [asset("Faemyr-1.0.4-Windows-x64-Setup.exe"), sums]),                          // Windows only
        release("macos-v1.0.3-rc.1", [asset("Faemyr-macOS-arm64-1.0.3.zip"), sums]),                     // pre-release by name, flag unticked
        release("macos-v1.0.2-beta", pre: true, [asset("Faemyr-macOS-arm64-1.0.2.zip"), sums]),           // pre-release
        release("macos-v1.0.1", [asset("Faemyr-macOS-arm64-1.0.1.zip"), sums]),                          // final
        release("v1.0.0", [asset("Faemyr-1.0.0-Windows-x64-Setup.exe"), sums]),
        release("macos-v1.0.0", [asset("Faemyr-macOS-arm64-1.0.0.zip"), sums]),
    ] as [[String: Any]])
    let finalNext = try UpdateChecker.choose(afterOne, current: "1.0.0", allowPrerelease: false, arch: "arm64")
    check(finalNext?.tag == "macos-v1.0.1" && finalNext?.assetName == "Faemyr-macOS-arm64-1.0.1.zip" && finalNext?.prerelease == false,
          "update: a 1.0.0 final build is offered \"macos-v1.0.1\" and ignores \"macos-v1.0.2-beta\", \"macos-v1.0.3-rc.1\" and Windows \"v1.0.4\" (got \(finalNext?.tag ?? "nil"))")
    check(try UpdateChecker.choose(afterOne, current: "1.0.1", allowPrerelease: false, arch: "arm64") == nil, "update: a 1.0.1 final build sees nothing newer that is final")
    check(UpdateChecker.preReleaseTag("macos-v1.0.2-beta") && UpdateChecker.preReleaseTag("macos-v1.0.3-RC.1") && UpdateChecker.preReleaseTag("macos-v0.10.55-preview")
          && !UpdateChecker.preReleaseTag("macos-v1.0.1") && !UpdateChecker.preReleaseTag("v1.0.0"), "update: pre-release tag names are recognised")
    // Title-bar badge: shown only for a newer release the user has not skipped; a final build never shows it
    // for a pre-release, and nothing is shown when the check found nothing.
    do {
        func badge(_ found: String?, _ stored: String? = nil, skipped: String? = nil, pre: Bool = false) -> String? {
            UpdateChecker.badgeVersion(found: found, stored: stored, skipped: skipped, current: "1.0.0", allowPrerelease: pre)
        }
        check(badge("1.0.1") == "1.0.1" && badge(nil, "1.0.1") == "1.0.1", "update badge: a newer final release (just found or remembered) shows the badge")
        check(badge(nil) == nil && badge("1.0.0") == nil && badge("0.10.55") == nil && badge(nil, "0.10.55") == nil,
              "update badge: hidden with no update, the same version or an older one")
        check(badge("1.0.1", skipped: "1.0.1") == nil && badge("1.0.2", skipped: "1.0.1") == "1.0.2", "update badge: a skipped version is hidden, a later one shows again")
        check(badge(nil, "1.0.2-beta") == nil && badge(nil, "1.0.2-beta", pre: true) == "1.0.2-beta", "update badge: a final build ignores a pre-release version; a preview build would show it")
        let finalOffer = try UpdateChecker.choose(afterOne, current: "1.0.0", allowPrerelease: false, arch: "arm64")
        check(badge(finalOffer?.version) == "1.0.1", "update badge: with the release list above, a 1.0.0 build shows the badge for 1.0.1 only")
    }
    // The shipped Info.plist is a final build from 1.0.0 on: build.sh reads the version from it and FaemyrPreview
    // decides the channel.
    do {
        let plist = URL(fileURLWithPath: #filePath).deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent().appendingPathComponent("Info.plist")
        let info = (try? PropertyListSerialization.propertyList(from: Data(contentsOf: plist), format: nil)) as? [String: Any] ?? [:]
        let v = info["CFBundleShortVersionString"] as? String ?? ""
        let parsed = UpdateChecker.parse(v)
        check(parsed != nil && !UpdateChecker.isNewer([1, 0, 0], than: parsed!) && info["FaemyrPreview"] as? Bool == false && !UpdateChecker.preReleaseTag("macos-v" + v),
              "Info.plist: final version \(v) (1.0.0 or later), FaemyrPreview false (final releases only)")
    }
    // build.sh writes Faemyr-macOS-<arch>-<version>.zip and the matcher needs "-macOS-<arch>-": the two must agree.
    // (No released build carries the updater yet, so a rename would change build.sh, matcher and this test together.)
    let renamed = try JSONSerialization.data(withJSONObject: [release("macos-v0.10.55-preview", pre: true, [asset("Faemyr-0.10.55-macOS-arm64.zip"), sums])] as [[String: Any]])
    check(try UpdateChecker.choose(renamed, current: "0.10.54", allowPrerelease: true, arch: "arm64") == nil, "update: the matcher and build.sh agree on \"-macOS-<arch>-\" (a Windows-style \"Faemyr-0.10.55-macOS-arm64.zip\" is not matched)")
    check(UpdateChecker.parse("macos-v0.10.54-preview") == [0, 10, 54] && UpdateChecker.parse("v1.2") == [1, 2, 0] && UpdateChecker.parse("preview") == nil, "update: tag versions parse")
    check((try? UpdateChecker.choose(Data("{\"message\":\"rate limited\"}".utf8), current: "0.10.54", allowPrerelease: true)) == nil, "update: an error object is refused")

    let http = FakeHTTP()
    let payload = Data("pretend zip".utf8)
    let goodHash = SHA256Hex(payload)
    http.reply = { r in
        let u = r.url!.absoluteString
        if u.contains("api.github.com") { return (body, 200, [:]) }
        if u.hasSuffix("SHA256SUMS.txt") { return (Data("\(goodHash) *Faemyr-macOS-arm64-0.10.57.zip\n\(String(repeating: "0", count: 64))  Faemyr-macOS-arm64-0.10.56.dmg\n".utf8), 200, [:]) }
        return (payload, 200, [:])
    }
    let transport: UpdateChecker.Transport = { let r = try http.handle($0); return (r.0, r.1) }
    let checked = try await UpdateChecker.check(transport: transport, current: "0.10.54", allowPrerelease: true)
    let listRequest = http.requests.first
    check(listRequest?.url?.absoluteString == "https://api.github.com/repos/berkcankara/FAEMYR/releases?per_page=30" && listRequest?.value(forHTTPHeaderField: "User-Agent") == "Faemyr-update-check", "update: asks /releases?per_page=30 with a generic User-Agent")
    check(!(listRequest?.allHTTPHeaderFields ?? [:]).values.contains { $0.contains("@") || $0.contains(NSUserName()) }, "update: no personal data in the request")
    let downloads = root + "/downloads"
    let saved = try await UpdateChecker.download(checked!, to: downloads, transport: transport)
    check(FileManager.default.contents(atPath: saved) == payload, "update: verified package saved")
    do { _ = try await UpdateChecker.download(final!, to: downloads, transport: transport); check(false, "update: checksum mismatch must fail") }
    catch { check(!FileManager.default.fileExists(atPath: downloads + "/Faemyr-macOS-arm64-0.10.56.dmg"), "update: checksum mismatch → nothing saved") }
    let unlisted = UpdateInfo(version: "0.10.57", tag: "t", pageURL: "", assetURL: "https://github.com/berkcankara/FAEMYR/x/Other.zip", assetName: "Other.zip", assetBytes: 1, sumsURL: "https://github.com/berkcankara/FAEMYR/x/SHA256SUMS.txt", prerelease: true)
    do { _ = try await UpdateChecker.download(unlisted, to: downloads, transport: transport); check(false, "update: unlisted package must fail") } catch { check(true, "update: a package missing from SHA256SUMS.txt is refused") }
    let evil = UpdateInfo(version: "0.10.57", tag: "t", pageURL: "", assetURL: "https://evil.example/Faemyr-macOS-arm64-0.10.57.zip", assetName: "Faemyr-macOS-arm64-0.10.57.zip", assetBytes: 1, sumsURL: "https://github.com/berkcankara/FAEMYR/x/SHA256SUMS.txt", prerelease: true)
    http.clear()
    do { _ = try await UpdateChecker.download(evil, to: downloads, transport: transport); check(false, "update: foreign host must fail") } catch { check(http.requests.isEmpty, "update: a foreign download host is never contacted") }
    check(UpdateChecker.expectedHash("\(goodHash)  a.zip\nbad line\n", for: "A.ZIP") == goodHash, "update: SHA256SUMS lines parse")

    // One-click update (AppUpdateTests.cs, adapted to a bundle swap). Scratch folders only: fake apps made from
    // /usr/bin/true, signed ad-hoc; a fake GitHub; injected failures for the rollback. Nothing real is replaced.
    do {
        let fm = FileManager.default
        let up = root + "/app-update"
        AppUpdater.downloadFolderOverride = up + "/tmp"
        defer { AppUpdater.downloadFolderOverride = nil; AppUpdater.failStep = nil }
        func fakeApp(_ path: String, _ version: String, id: String = AppUpdater.bundleIdentifier, sign: Bool = true) throws {
            try fm.createDirectory(atPath: path + "/Contents/MacOS", withIntermediateDirectories: true)
            try fm.createDirectory(atPath: path + "/Contents/Resources", withIntermediateDirectories: true)
            let info: [String: Any] = ["CFBundleIdentifier": id, "CFBundleExecutable": "Faemyr", "CFBundleShortVersionString": version, "CFBundlePackageType": "APPL", "CFBundleName": "Faemyr"]
            try PropertyListSerialization.data(fromPropertyList: info, format: .xml, options: 0).write(to: URL(fileURLWithPath: path + "/Contents/Info.plist"))
            try fm.copyItem(atPath: "/usr/bin/true", toPath: path + "/Contents/MacOS/Faemyr")
            try Data("v\(version)".utf8).write(to: URL(fileURLWithPath: path + "/Contents/Resources/marker.txt"))
            if sign { _ = try Process.run("/usr/bin/codesign", ["--force", "--sign", "-", path]) }
        }
        func zipApp(_ app: String, _ zip: String) throws { _ = try Process.run("/usr/bin/ditto", ["-c", "-k", "--norsrc", "--noextattr", "--keepParent", app, zip]) }
        /// Every file below `path` with its contents' hash: "exactly as it was".
        func tree(_ path: String) -> [String: String] {
            var out: [String: String] = [:]
            if let walk = fm.enumerator(atPath: path) { while let rel = walk.nextObject() as? String { let full = path + "/" + rel; var dir: ObjCBool = false
                if fm.fileExists(atPath: full, isDirectory: &dir), !dir.boolValue { out[rel] = (try? UpdateChecker.sha256(file: full)) ?? "?" } } }
            return out
        }
        func refused(_ body: () throws -> Void) -> Bool { do { try body(); return false } catch { return true } }
        let apps = up + "/Applications", installed = apps + "/Faemyr.app", data = up + "/Application Support/Faemyr"
        try fakeApp(installed, "1.0.0")
        try fm.createDirectory(atPath: data, withIntermediateDirectories: true)
        try Data("{\"Volume\":0.3}".utf8).write(to: URL(fileURLWithPath: data + "/player-settings.json"))
        let dataBefore = tree(data)

        // How a copy takes the update.
        let zipInfo = UpdateInfo(version: "9.9.9", tag: "macos-v9.9.9", pageURL: "https://github.com/berkcankara/FAEMYR/releases/tag/macos-v9.9.9",
                                 assetURL: "https://github.com/berkcankara/FAEMYR/releases/download/macos-v9.9.9/Faemyr-macOS-arm64-9.9.9.zip", assetName: "Faemyr-macOS-arm64-9.9.9.zip",
                                 assetBytes: 1, sumsURL: "https://github.com/berkcankara/FAEMYR/releases/download/macos-v9.9.9/SHA256SUMS.txt", prerelease: false)
        let dmgInfo = UpdateInfo(version: "9.9.9", tag: "t", pageURL: "", assetURL: zipInfo.assetURL, assetName: "Faemyr-macOS-arm64-9.9.9.dmg", assetBytes: 1, sumsURL: zipInfo.sumsURL, prerelease: false)
        let noSums = UpdateInfo(version: "9.9.9", tag: "t", pageURL: "", assetURL: zipInfo.assetURL, assetName: zipInfo.assetName, assetBytes: 1, sumsURL: nil, prerelease: false)
        check(AppUpdater.method(zipInfo, bundle: installed) == .install && AppUpdater.method(dmgInfo, bundle: installed) == .page && AppUpdater.method(noSums, bundle: installed) == .page,
              "app update: a writable Faemyr.app takes a release ZIP in place; a disk image or a release without SHA256SUMS.txt opens the page")
        let translocated = up + "/private/var/folders/x/AppTranslocation/ABC/d/Faemyr.app"
        try fakeApp(translocated, "1.0.0", sign: false)
        let locked = up + "/Locked", lockedApp = locked + "/Faemyr.app"
        try fakeApp(lockedApp, "1.0.0", sign: false)
        try fm.setAttributes([.posixPermissions: 0o555], ofItemAtPath: locked)
        let lockedMethod = AppUpdater.method(zipInfo, bundle: lockedApp)
        try fm.setAttributes([.posixPermissions: 0o755], ofItemAtPath: locked)
        check(AppUpdater.method(zipInfo, bundle: translocated) == .page && lockedMethod == .page && AppUpdater.method(zipInfo, bundle: up + "/.build/release/Faemyr") == .page,
              "app update: a translocated app, a folder this account cannot write and a development build open the page instead")
        check(AppUpdater.designatedRequirement(installed) == nil, "app update: an ad-hoc signature gives no signer requirement (only an intact signature is checked)")

        // Download with progress and checksum.
        let newApp = up + "/build/Faemyr.app", goodZip = up + "/build/Faemyr-macOS-arm64-9.9.9.zip"
        try fakeApp(newApp, "9.9.9"); try zipApp(newApp, goodZip)
        let zipData = try Data(contentsOf: URL(fileURLWithPath: goodZip))
        let ghttp = FakeHTTP()
        var published = SHA256Hex(zipData)
        ghttp.reply = { r in r.url!.absoluteString.hasSuffix("SHA256SUMS.txt") ? (Data("\(published)  Faemyr-macOS-arm64-9.9.9.zip\n".utf8), 200, [:]) : (zipData, 200, [:]) }
        let gtransport: UpdateChecker.Transport = { let r = try ghttp.handle($0); return (r.0, r.1) }
        final class Seen: @unchecked Sendable { var values: [Double] = []; let lock = NSLock(); func add(_ v: Double) { lock.lock(); values.append(v); lock.unlock() } }
        let seen = Seen()
        let dl = up + "/tmp"
        let zip = try await UpdateChecker.download(zipInfo, to: dl, transport: gtransport, files: UpdateChecker.fileTransport(gtransport)) { seen.add($0) }
        check(FileManager.default.contents(atPath: zip) == zipData && seen.values.last == 1 && !((try? fm.contentsOfDirectory(atPath: dl)) ?? []).contains { $0.hasSuffix(".part") },
              "app update: the ZIP is downloaded with progress, verified and kept under its own name (no .part left)")
        published = String(repeating: "0", count: 64)
        let before = Set(try fm.contentsOfDirectory(atPath: dl))
        var mismatchRefused = false
        do { _ = try await UpdateChecker.download(zipInfo, to: dl, transport: gtransport, files: UpdateChecker.fileTransport(gtransport)) } catch { mismatchRefused = true }
        check(mismatchRefused && Set((try? fm.contentsOfDirectory(atPath: dl)) ?? []) == before,
              "app update: a ZIP that does not match SHA256SUMS.txt is refused and deleted")

        // Unpack and check.
        let unpacked = try AppUpdater.unpack(zip, version: "9.9.9", requirement: nil)
        check(AppUpdater.isFaemyr(unpacked, version: "9.9.9") && unpacked.hasPrefix(dl + "/") && !AppUpdater.hasQuarantine(unpacked), "app update: the checked ZIP unpacks to Faemyr 9.9.9 in the private temporary folder")
        check(refused { _ = try AppUpdater.unpack(zip, version: "9.9.8", requirement: nil) }, "app update: an archive whose app is not the release's version is refused")
        let quarantined = up + "/q.zip"; try fm.copyItem(atPath: zip, toPath: quarantined)
        let flag = "0081;00000000;Safari;"
        _ = flag.withCString { setxattr(quarantined, "com.apple.quarantine", $0, strlen($0), 0, 0) }
        let fromQuarantined = try AppUpdater.unpack(quarantined, version: "9.9.9", requirement: nil, into: up + "/q")
        check(getxattr(quarantined, "com.apple.quarantine", nil, 0, 0, 0) > 0 && !AppUpdater.hasQuarantine(fromQuarantined), "app update: the unpacked app carries no quarantine flag (the relaunch is not blocked)")
        check(refused { _ = try AppUpdater.unpack(zip, version: "9.9.9", requirement: "identifier \"com.example.other\"", into: up + "/r1") }
              && (try? AppUpdater.unpack(zip, version: "9.9.9", requirement: "identifier \"\(AppUpdater.bundleIdentifier)\"", into: up + "/r2")) != nil,
              "app update: a signer requirement is enforced (another identity is refused, the same one passes)")
        let tampered = up + "/build2/Faemyr.app", tamperedZip = up + "/build2/t.zip"
        try fakeApp(tampered, "9.9.9"); try Data("changed".utf8).write(to: URL(fileURLWithPath: tampered + "/Contents/Resources/marker.txt")); try zipApp(tampered, tamperedZip)
        check(refused { _ = try AppUpdater.unpack(tamperedZip, version: "9.9.9", requirement: nil, into: up + "/t") }, "app update: an app changed after signing is refused (signature checked, never re-signed)")
        let withData = up + "/build3"; try fakeApp(withData + "/Faemyr.app", "9.9.9")
        try fm.createDirectory(atPath: withData + "/data", withIntermediateDirectories: true); try Data("x".utf8).write(to: URL(fileURLWithPath: withData + "/data/library.db"))
        _ = try Process.run("/usr/bin/ditto", ["-c", "-k", "--norsrc", withData, up + "/data.zip"])
        check(refused { _ = try AppUpdater.unpack(up + "/data.zip", version: "9.9.9", requirement: nil, into: up + "/d") } && !fm.fileExists(atPath: up + "/d/data"),
              "app update: an archive with anything beside Faemyr.app (a data folder) is refused before extracting")
        let file: UInt32 = 0o100644
        try craftZip(up + "/slip.zip", [("Faemyr.app/Contents/Info.plist", Data("x".utf8), file, nil), ("Faemyr.app/../../escaped.txt", Data("x".utf8), file, nil)])
        check(refused { _ = try AppUpdater.unpack(up + "/slip.zip", version: "9.9.9", requirement: nil, into: up + "/s/x") } && !fm.fileExists(atPath: up + "/escaped.txt") && !fm.fileExists(atPath: up + "/s/escaped.txt"),
              "app update: zip-slip (\"Faemyr.app/../../\") is refused and nothing is written outside")
        try craftZip(up + "/link.zip", [("Faemyr.app/Contents/Info.plist", Data("x".utf8), file, nil), ("Faemyr.app/Contents/Resources/link", Data("/etc/passwd".utf8), 0o120777, nil)])
        try craftZip(up + "/empty.zip", [("Faemyr.app/readme.txt", Data("x".utf8), file, nil)])
        check(refused { _ = try AppUpdater.unpack(up + "/link.zip", version: "9.9.9", requirement: nil, into: up + "/l") } && refused { _ = try AppUpdater.unpack(up + "/empty.zip", version: "9.9.9", requirement: nil, into: up + "/e") },
              "app update: links are refused, and an archive without a complete Faemyr.app is refused")

        // Swap: success keeps the previous app aside; every injected failure puts the old app back exactly.
        let oldTree = tree(installed)
        for step in ["copy", "swap", "check"] {
            AppUpdater.failStep = { $0 == step }
            let failed = refused { try AppUpdater.apply(source: unpacked, target: installed, version: "9.9.9") }
            AppUpdater.failStep = nil
            let leftovers = (try fm.contentsOfDirectory(atPath: apps)).filter { $0 != "Faemyr.app" }
            check(failed && tree(installed) == oldTree && AppUpdater.version(of: installed) == "1.0.0" && leftovers.isEmpty,
                  "app update: a failure at \"\(step)\" restores the old app exactly and leaves nothing behind" + (leftovers.isEmpty ? "" : " (\(leftovers))"))
        }
        check(refused { try AppUpdater.apply(source: unpacked, target: installed, version: "9.9.8") } && refused { try AppUpdater.apply(source: installed, target: installed, version: "1.0.0") }
              && refused { try AppUpdater.apply(source: unpacked, target: translocated + "/../Other.app", version: "9.9.9") } && tree(installed) == oldTree,
              "app update: a wrong version, replacing itself or a target that is not Faemyr is refused untouched")
        let other = up + "/OtherApps/Faemyr.app"; try fakeApp(other, "1.0.0", id: "com.example.other", sign: false)
        check(refused { try AppUpdater.apply(source: unpacked, target: other, version: "9.9.9") } && AppUpdater.version(of: other) == "1.0.0", "app update: an app with another bundle identifier is never replaced")
        // The helper: waits for the old process, then swaps.
        let sleeper = Process(); sleeper.executableURL = URL(fileURLWithPath: "/bin/sleep"); sleeper.arguments = ["0.6"]; try sleeper.run()
        let started = Date()
        let result = AppUpdater.runApply(target: installed, pid: sleeper.processIdentifier, version: "9.9.9", source: unpacked, timeout: 10)
        sleeper.waitUntilExit()
        check(result == nil && Date().timeIntervalSince(started) >= 0.4 && AppUpdater.isFaemyr(installed, version: "9.9.9") && tree(installed) == tree(unpacked)
              && AppUpdater.version(of: apps + "/" + AppUpdater.previousName) == "1.0.0" && tree(data) == dataBefore,
              "app update: the helper waits for the old Faemyr to quit, puts 9.9.9 in place, keeps 1.0.0 aside; the data folder is untouched")
        let long = Process(); long.executableURL = URL(fileURLWithPath: "/bin/sleep"); long.arguments = ["30"]; try long.run()
        let timedOut = AppUpdater.runApply(target: installed, pid: long.processIdentifier, version: "9.9.9", source: unpacked, timeout: 0.3)
        long.terminate(); long.waitUntilExit()
        check(timedOut != nil && AppUpdater.isFaemyr(installed, version: "9.9.9"), "app update: if the old Faemyr does not quit, nothing is changed")
        let cmd = AppUpdater.helperCommand(app: unpacked, target: installed, pid: 4321, version: "9.9.9")
        check(cmd.executable == unpacked + "/Contents/MacOS/Faemyr" && cmd.arguments == ["--apply-update", installed, "4321", "9.9.9"], "app update: the helper is the unpacked Faemyr with --apply-update <app> <pid> <version>")
        // Clean-up on the next start: the previous app, a half-made copy and the temporary folder; nothing else.
        try fm.createDirectory(atPath: apps + "/.Faemyr-update-dead.app", withIntermediateDirectories: true)
        try fm.createDirectory(atPath: apps + "/Keep.app", withIntermediateDirectories: true)
        AppUpdater.cleanUp(bundle: installed)
        check(!fm.fileExists(atPath: apps + "/" + AppUpdater.previousName) && !fm.fileExists(atPath: apps + "/.Faemyr-update-dead.app") && !fm.fileExists(atPath: dl)
              && fm.fileExists(atPath: apps + "/Keep.app") && AppUpdater.isFaemyr(installed, version: "9.9.9") && tree(data) == dataBefore,
              "app update: the next start removes the previous app, an interrupted copy and the download folder, and nothing else")
    }

    // Backups.
    let data = root + "/data"
    try FileManager.default.createDirectory(atPath: data + "/covers", withIntermediateDirectories: true)
    do {
        let store = try LibraryStore(directory: data)
        let t = Track(); t.path = "/m/a.flac"; t.title = "Original"; store.save(t)
        try "{\"Volume\":0.5}".write(toFile: data + "/player-settings.json", atomically: true, encoding: .utf8)
        try "{\"Enabled\":true}".write(toFile: data + "/scrobble-settings.json", atomically: true, encoding: .utf8)
        try "{}\n".write(toFile: data + "/listening-log.jsonl", atomically: true, encoding: .utf8)
        try Data(repeating: 1, count: 100).write(to: URL(fileURLWithPath: data + "/covers/x.jpg"))
        let start = Date().addingTimeInterval(-3 * 86400)   // in the past, so the safety copy is the newest
        let first = try DataBackup.create("daily", data: data, now: start)
        let listed = DataBackup.list(data)
        let names = String(decoding: try Process.run("/usr/bin/unzip", ["-Z1", first!]), as: UTF8.self).split(separator: "\n").map(String.init)
        check(listed.count == 1 && listed[0].reason == "daily" && Set(names) == ["library.db", "player-settings.json", "scrobble-settings.json", "listening-log.jsonl", "manifest.json"], "backup: data files and manifest, no covers or caches")
        check(!DataBackup.due(start.addingTimeInterval(3600), data: data) && DataBackup.due(start.addingTimeInterval(21 * 3600), data: data), "backup: due after 20 hours")
        for i in 1...8 { try DataBackup.create("daily", data: data, now: start.addingTimeInterval(Double(i) * 60)) }
        check(DataBackup.list(data).count == DataBackup.keep && !first!.fileExists, "backup: only the last \(DataBackup.keep) are kept")
        // Restore: change things, pick a backup, apply at "startup".
        let chosen = DataBackup.list(data)[2]
        try "{\"Volume\":0.9}".write(toFile: data + "/player-settings.json", atomically: true, encoding: .utf8)
        let changed = Track(); changed.path = "/m/a.flac"; changed.title = "Changed"; store.save(changed)
        try DataBackup.scheduleRestore(chosen.path, data: data)
        check(DataBackup.restorePending(data), "restore: marker written, nothing replaced yet")
        check(String(decoding: FileManager.default.contents(atPath: data + "/player-settings.json")!, as: UTF8.self).contains("0.9"), "restore: running state untouched until restart")
    }
    try "x".write(toFile: data + "/library.db-wal", atomically: true, encoding: .utf8)
    check(DataBackup.applyPendingRestore(data) != nil && !DataBackup.restorePending(data), "restore: applied at startup, marker removed")
    check(String(decoding: FileManager.default.contents(atPath: data + "/player-settings.json")!, as: UTF8.self).contains("0.5"), "restore: settings back")
    check(!FileManager.default.fileExists(atPath: data + "/library.db-wal"), "restore: stale WAL removed")
    check((try LibraryStore(directory: data)).load().first?.title == "Original", "restore: library database back")
    let safety = DataBackup.list(data).first { $0.reason == "before-restore" }
    let safetySettings = safety.flatMap { try? Process.run("/usr/bin/unzip", ["-p", $0.path, "player-settings.json"]) }.map { String(decoding: $0, as: UTF8.self) }
    check(safetySettings?.contains("0.9") == true, "restore: the state before the restore was backed up first")
    check((try? DataBackup.scheduleRestore(data + "/missing.zip", data: data)) == nil, "restore: a missing backup is refused")

    // Crafted archives: each must be refused before anything is extracted or written.
    func fingerprint(_ dir: String) -> [String: String] {
        var r: [String: String] = [:]
        for case let f as String in FileManager.default.enumerator(atPath: dir)! {
            let p = (dir as NSString).appendingPathComponent(f)
            var isDir: ObjCBool = false
            if FileManager.default.fileExists(atPath: p, isDirectory: &isDir), !isDir.boolValue { r[f] = SHA256Hex(FileManager.default.contents(atPath: p) ?? Data()) }
        }
        return r
    }
    let file: UInt32 = 0o100644, link: UInt32 = 0o120777
    func manifestData(_ files: [String], app: String? = "Faemyr") -> Data {
        var m: [String: Any] = ["Created": "2026-12-01T10:00:00.000Z", "Version": "0.10.54", "Reason": "daily", "Files": files]
        if let app { m["App"] = app }
        return try! JSONSerialization.data(withJSONObject: m)
    }
    let crafted: [(String, [(name: String, data: Data, mode: UInt32, claimedSize: UInt32?)])] = [
        ("../escape.json", [("manifest.json", manifestData(["../escape.json"]), file, nil), ("../escape.json", Data("{}".utf8), file, nil)]),
        ("absolute path", [("manifest.json", manifestData(["/tmp/faemyr-abs.json"]), file, nil), ("/tmp/faemyr-abs.json", Data("{}".utf8), file, nil)]),
        ("symlink entry", [("manifest.json", manifestData(["player-settings.json"]), file, nil), ("player-settings.json", Data("/etc/passwd".utf8), link, nil)]),
        ("oversized entry", [("manifest.json", manifestData(["player-settings.json"]), file, nil), ("player-settings.json", Data("{}".utf8), file, 0xFFFF_FFF0)]),
        ("backslash path", [("manifest.json", manifestData(["..\\escape.json"]), file, nil), ("..\\escape.json", Data("{}".utf8), file, nil)]),
        ("entry not in manifest", [("manifest.json", manifestData(["player-settings.json"]), file, nil), ("player-settings.json", Data("{}".utf8), file, nil), ("evil.json", Data("{}".utf8), file, nil)]),
        ("subfolder entry", [("manifest.json", manifestData(["covers/x.json"]), file, nil), ("covers/x.json", Data("{}".utf8), file, nil)]),
        ("no manifest", [("player-settings.json", Data("{}".utf8), file, nil)]),
        ("foreign manifest", [("manifest.json", manifestData(["player-settings.json"], app: "Other"), file, nil), ("player-settings.json", Data("{}".utf8), file, nil)]),
    ]
    let backupsBefore = fingerprint(DataBackup.folder(data))
    for (label, entries) in crafted {
        let zip = DataBackup.folder(data) + "/faemyr-backup-crafted.zip"
        try craftZip(zip, entries)
        let before = fingerprint(data).filter { !$0.key.hasPrefix("backups/") }
        let scheduled = (try? DataBackup.scheduleRestore(zip, data: data)) != nil
        // Even if a marker were planted by hand, startup must refuse it.
        try JSONSerialization.data(withJSONObject: ["Backup": zip]).write(to: URL(fileURLWithPath: data + "/restore-pending.json"))
        let applied = DataBackup.applyPendingRestore(data) != nil
        let after = fingerprint(data).filter { !$0.key.hasPrefix("backups/") }
        try FileManager.default.removeItem(atPath: zip)
        check(!scheduled && !applied && before == after && !DataBackup.restorePending(data) && !FileManager.default.fileExists(atPath: root + "/escape.json")
              && !FileManager.default.fileExists(atPath: "/tmp/faemyr-abs.json") && fingerprint(DataBackup.folder(data)) == backupsBefore, "restore refuses crafted zip (\(label)); data folder byte-identical, no marker")
    }
    // The second look, after extraction: what an extractor might write even though the archive passed the first
    // check (a different extractor, or an archive swapped between the two looks). Crafted folders stand in for it.
    do {
        let outside = root + "/outside.json"; try Data("{}".utf8).write(to: URL(fileURLWithPath: outside))
        let listed = ["player-settings.json", "favorites.json"]
        func stage(_ label: String, _ build: (String) throws -> Void) throws -> (String, String) {
            let dir = root + "/stage-" + UUID().uuidString; try FileManager.default.createDirectory(atPath: dir, withIntermediateDirectories: false)
            try Data("{}".utf8).write(to: URL(fileURLWithPath: dir + "/manifest.json"))
            try build(dir); return (label, dir)
        }
        let fm = FileManager.default
        let cases = [
            try stage("a symlink to a file outside") { try fm.createSymbolicLink(atPath: $0 + "/player-settings.json", withDestinationPath: outside) },
            try stage("a symlink to a file inside") { try Data("{}".utf8).write(to: URL(fileURLWithPath: $0 + "/favorites.json")); try fm.createSymbolicLink(atPath: $0 + "/player-settings.json", withDestinationPath: $0 + "/favorites.json") },
            try stage("a folder where a file is listed") { try fm.createDirectory(atPath: $0 + "/player-settings.json", withIntermediateDirectories: false) },
            try stage("a file inside a subfolder") { try fm.createDirectory(atPath: $0 + "/sub", withIntermediateDirectories: false); try Data("{}".utf8).write(to: URL(fileURLWithPath: $0 + "/sub/player-settings.json")) },
            try stage("a named pipe") { _ = mkfifo($0 + "/player-settings.json", 0o600) },
            try stage("a hard link to a file outside") { try fm.linkItem(atPath: outside, toPath: $0 + "/player-settings.json") },
            try stage("an unlisted file") { try Data("{}".utf8).write(to: URL(fileURLWithPath: $0 + "/evil.json")) },
        ]
        let outsideBefore = SHA256Hex(fm.contents(atPath: outside)!)
        for (label, dir) in cases {
            check((try? DataBackup.checkExtracted(dir, allowed: listed)) == nil, "restore, after extraction: refuses \(label)")
            try? fm.removeItem(atPath: dir)
        }
        let (_, good) = try stage("plain") { try Data("{}".utf8).write(to: URL(fileURLWithPath: $0 + "/player-settings.json")); try Data("{}".utf8).write(to: URL(fileURLWithPath: $0 + "/favorites.json")) }
        let accepted = (try? DataBackup.checkExtracted(good, allowed: listed)) ?? []
        check(Set(accepted) == Set(listed) && SHA256Hex(fm.contents(atPath: outside)!) == outsideBefore, "restore, after extraction: plain listed files pass, manifest.json is not restored, nothing outside touched")
        try? fm.removeItem(atPath: good); try? fm.removeItem(atPath: outside)
    }
    let legit = DataBackup.folder(data) + "/faemyr-backup-ok.zip"
    try craftZip(legit, [("manifest.json", manifestData(["player-settings.json"], app: nil), file, nil), ("player-settings.json", Data("{\"Volume\":0.25}".utf8), file, nil)])
    check((try? DataBackup.scheduleRestore(legit, data: data)) != nil && DataBackup.applyPendingRestore(data) != nil
          && String(decoding: FileManager.default.contents(atPath: data + "/player-settings.json")!, as: UTF8.self).contains("0.25"), "restore: a well-formed backup (Windows manifest without App) still restores")
    // A Windows backup: only path-free files come back; library.db and path-keyed files never replace the Mac's.
    let macDb = SHA256Hex(FileManager.default.contents(atPath: data + "/library.db")!)
    try "{\"Tracks\":[\"D:\\\\Music\\\\a.flac\"]}".write(toFile: data + "/favorites.json", atomically: true, encoding: .utf8)
    let macFavorites = SHA256Hex(FileManager.default.contents(atPath: data + "/favorites.json")!)
    try "{\"NowPlaying\":true,\"ListenBrainzUser\":\"mac-user\"}".write(toFile: data + "/scrobble-settings.json", atomically: true, encoding: .utf8)
    try? FileManager.default.removeItem(atPath: data + "/scrobble-queue.json")
    let windowsScrobble = Data(#"{"NowPlaying":false,"ListenBrainzUser":"win-user","ListenBrainzToken":"AQAAANCMnd8BFdERjHoAwE/Cl+sBAAAA-dpapi","LastFmUser":"win","LastFmSession":"AQAAANCMnd8-dpapi","LastFmReconnect":false}"#.utf8)
    let windows = DataBackup.folder(data) + "/faemyr-backup-20261201-100000-v0.10.55.zip"
    try craftZip(windows, [("manifest.json", manifestData(["library.db", "favorites.json", "session.json", "player-settings.json", "listening-log.jsonl", "scrobble-settings.json", "scrobble-queue.json"], app: nil), file, nil),
                           ("library.db", Data("not the mac database".utf8), file, nil), ("favorites.json", Data("{\"Tracks\":[\"D:\\\\x.flac\"]}".utf8), file, nil),
                           ("session.json", Data("{\"TrackPath\":\"D:\\\\x.flac\"}".utf8), file, nil), ("player-settings.json", Data("{\"Volume\":0.75}".utf8), file, nil),
                           ("listening-log.jsonl", Data("{}\n".utf8), file, nil), ("scrobble-settings.json", windowsScrobble, file, nil),
                           ("scrobble-queue.json", Data(#"[{"Artist":"a","Title":"b"}]"#.utf8), file, nil)])
    let plan = try DataBackup.restorePlan(windows)
    check(plan.fromWindows && Set(plan.restored) == ["player-settings.json", "listening-log.jsonl", "scrobble-settings.json"] && Set(plan.skipped) == ["library.db", "favorites.json", "session.json", "scrobble-queue.json"], "restore: a Windows backup plans only path-free files")
    check(DataBackup.list(data).contains { $0.path == windows && $0.fromWindows }, "restore: the list marks a Windows backup")
    check((try? DataBackup.scheduleRestore(windows, data: data)) != nil && DataBackup.applyPendingRestore(data) != nil, "restore: a Windows backup is accepted")
    check(SHA256Hex(FileManager.default.contents(atPath: data + "/library.db")!) == macDb && SHA256Hex(FileManager.default.contents(atPath: data + "/favorites.json")!) == macFavorites
          && !FileManager.default.fileExists(atPath: data + "/session.json") && String(decoding: FileManager.default.contents(atPath: data + "/player-settings.json")!, as: UTF8.self).contains("0.75"),
          "restore: a Windows backup never replaces library.db or path-keyed files; settings come back")
    let scrobbleAfter = String(decoding: FileManager.default.contents(atPath: data + "/scrobble-settings.json")!, as: UTF8.self)
    check(scrobbleAfter.contains("\"NowPlaying\" : false") && scrobbleAfter.contains("mac-user") && !scrobbleAfter.contains("win") && !scrobbleAfter.contains("dpapi") && !scrobbleAfter.contains("LastFm"),
          "restore: from Windows scrobble settings only NowPlaying comes over; no Windows account, token or session blob")
    check(!FileManager.default.fileExists(atPath: data + "/scrobble-queue.json"), "restore: the Windows scrobble queue is never brought over")
    do { _ = try DataBackup.zipEntries(data + "/player-settings.json"); check(false, "arbitrary file must be refused") }
    catch { check(error.localizedDescription.contains("Faemyr"), "restore: an arbitrary file is refused with a clear message") }

    // Error log: redaction, rotation, and a log that cannot be written.
    let music = "/Volumes/Music Drive/Lossless"
    let redacted = ErrorLog.redact("open failed: \(music)/Secret Artist/Hidden Album/01 Song.flac: bad\nhome \(NSHomeDirectory())/Documents\nroot \(music)", musicFolders: [music])
    check(redacted.contains("<music folder 1>/….flac") && !redacted.contains("Secret") && !redacted.contains("Hidden") && redacted.contains("~/Documents") && !redacted.contains(NSHomeDirectory()) && redacted.contains("root <music folder 1>"), "log: music folders and home redacted, file type kept")
    check(!ErrorLog.redact("user \(NSUserName()) here").contains(NSUserName()), "log: account name redacted")
    ErrorLog.musicRoots = [music]
    ErrorLog.note("Scan", "failed \(music)/A/B.flac")
    let chunk = String(repeating: "x", count: 600 * 1024)
    for _ in 0..<6 { ErrorLog.note("Test", chunk) }
    ErrorLog.flush()
    let logs = ErrorLog.files
    let sizes = logs.map { ((try? FileManager.default.attributesOfItem(atPath: $0))?[.size] as? Int64) ?? 0 }
    check(logs.count == ErrorLog.keep && sizes.allSatisfy { $0 < 2 * ErrorLog.maxBytes } && !FileManager.default.fileExists(atPath: ErrorLog.filePath + ".3"), "log: rotates at 1 MB and keeps three files")
    ErrorLog.folderOverride = "/dev/null/not-a-folder"
    ErrorLog.note("Test", "cannot be written"); ErrorLog.write("Test", CocoaError(.fileWriteNoPermission)); ErrorLog.flush()
    check(true, "log: an unwritable log never throws or crashes")
    ErrorLog.folderOverride = root + "/logs"
    ErrorLog.note("Scan", "failed \(music)/Secret Artist/B.flac"); ErrorLog.flush()

    // Diagnostics: what helps, nothing personal.
    try "{\"Favorites\":[\"Secret Artist\"]}".write(toFile: data + "/favorites.json", atomically: true, encoding: .utf8)
    try "{\"Volume\":0.5,\"OutputDevice\":\"x\"}".write(toFile: data + "/player-settings.json", atomically: true, encoding: .utf8)
    let secret = Track(); secret.path = music + "/Secret Artist/Secret Song.flac"; secret.title = "Secret Song"; secret.artist = "Secret Artist"; secret.codec = "flac"; secret.sampleRate = 96000; secret.bits = 24; secret.channels = 2
    let ctx = DiagnosticsPackage.Context(library: [secret], roots: [music], signal: "FLAC 24/96 → Test DAC (bit-perfect)", device: "Test DAC", devices: ["Test DAC · 44.1/96 kHz"],
                                         system: ["Data folder: " + NSHomeDirectory() + "/Library/Application Support/Faemyr"])
    let zip = root + "/diag.zip"
    try DiagnosticsPackage.create(zip, ctx, data: data)
    let entries = String(decoding: try Process.run("/usr/bin/unzip", ["-Z1", zip]), as: UTF8.self)
    let all = String(decoding: try Process.run("/usr/bin/unzip", ["-p", zip]), as: UTF8.self)
    check(["README.txt", "system.txt", "audio.txt", "library.txt", "settings/player-settings.json", "logs/faemyr.log"].allSatisfy { entries.contains("Faemyr-diagnostics/" + $0) }, "diagnostics: expected contents")
    check(!entries.contains("scrobble-settings") && !entries.contains("favorites") && !entries.contains("library.db") && !entries.contains("backups"), "diagnostics: no accounts, favourites, database or backups")
    check(!all.contains("Secret") && !all.contains(NSHomeDirectory()) && all.contains("bit-perfect") && all.contains("flac: 1") && all.contains("96 kHz: 1"), "diagnostics: redacted, signal path and format counts present")
}
// Settings window (SettingsWindowTests.cs essentials): nine categories, every setting the app reads has exactly one
// row and search finds it in Turkish and English. Keys come from encoding the real preference types.
do {
    func keys<T: Encodable>(_ file: String, _ value: T) -> [String] {
        let data = try! PlayerJson.encoder.encode(value)
        let dict = (try? JSONSerialization.jsonObject(with: data)) as? [String: Any] ?? [:]
        return dict.keys.map { file + ":" + $0 }
    }
    var ui = InterfacePreferences(); ui.visualizerMode = 0; ui.rightPanelWidth = 364
    var look = AppearancePreferences(); look.accent = "#FFFFFF"; look.playingColor = "#FFFFFF"
    var audio = AudioPreferences(); audio.deviceId = "x"
    var update = UpdatePreferences(); update.lastCheck = Date(); update.latest = "1"; update.skipped = "1"
    var scrobble = ScrobbleSettings(); scrobble.lastFmUser = "a"; scrobble.lastFmSession = "a"; scrobble.lastFmReconnect = false; scrobble.listenBrainzUser = "a"; scrobble.listenBrainzToken = "a"
    var all = keys("interface-settings.json", ui) + keys("appearance.json", look) + keys("panel-settings.json", PanelPreferences()) + keys("signal-display.json", SignalDisplayPreferences())
    all += keys("audio-settings.json", audio) + keys("playback-settings.json", PlaybackPreferences()) + keys("equalizer.json", EqualizerPreferences()) + keys("lyrics-settings.json", LyricsPreferences())
    all += keys("artist-photo-settings.json", ArtistPhotoPreferences()) + keys("player-settings.json", PlayerPreferences()) + keys("tag-editing.json", TagEditingPreferences())
    all += keys("update-settings.json", update) + keys("scrobble-settings.json", scrobble) + keys("visualizer.json", VisualizerPreferences()) + keys("album-sort.json", AlbumSortSettings())
    all += ["theme.json:*", "language.json:*"]
    let real = Set(all)
    var owners: [String: [String]] = [:]
    for e in SettingsCatalog.entries { for k in e.keys { owners[k, default: []].append(e.id) } }
    let unreachable = real.filter { owners[$0] == nil && SettingsCatalog.notSettings[$0] == nil }.sorted()
    let duplicated = owners.filter { $0.value.count > 1 }.map { $0.key + " → " + $0.value.joined(separator: ",") }.sorted()
    let unknown = (Set(owners.keys).union(SettingsCatalog.notSettings.keys)).subtracting(real).sorted()
    let both = Set(owners.keys).intersection(SettingsCatalog.notSettings.keys).sorted()
    check(real.count > 120, "settings: \(real.count) preference keys enumerated from 17 files")
    check(unreachable.isEmpty, "settings: every preference the app reads has a row" + (unreachable.isEmpty ? "" : " — unreachable: " + unreachable.joined(separator: ", ")))
    check(duplicated.isEmpty, "settings: each preference is in exactly one row" + (duplicated.isEmpty ? "" : " — " + duplicated.joined(separator: "; ")))
    check(unknown.isEmpty && both.isEmpty, "settings: catalog names only real keys, none both a row and an exception" + (unknown.isEmpty && both.isEmpty ? "" : " — " + (unknown + both).joined(separator: ", ")))
    check(SettingsCatalog.categories.map(\.id) == ["general", "appearance", "layout", "player", "audio", "equalizer", "library", "accounts", "maintenance"], "settings: nine categories in the Windows order")
    check(SettingsCatalog.categories.allSatisfy { c in !SettingsCatalog.groups(in: c.id).isEmpty } && SettingsCatalog.entries.allSatisfy { SettingsCatalog.group($0.group) != nil }
          && SettingsCatalog.groups.allSatisfy { !SettingsCatalog.entries(in: $0.id).isEmpty }, "settings: no empty category or group, every row in a known group")
    check(Set(SettingsCatalog.entries.map(\.id)).count == SettingsCatalog.entries.count, "settings: row ids are unique")
    let missTr = SettingsCatalog.entries.filter { e in !SettingsCatalog.search(e.title).contains { $0.id == e.id } }.map(\.id)
    let missEn = SettingsCatalog.entries.filter { e in let en = L.current == "en" ? e.displayTitle : { L.apply("en"); defer { L.apply("tr") }; return e.displayTitle }(); return !SettingsCatalog.search(en).contains { $0.id == e.id } }.map(\.id)
    let untranslated = SettingsCatalog.entries.filter { e in L.apply("en"); defer { L.apply("tr") }; return e.displayTitle == e.title && e.title.unicodeScalars.contains { "çğıöşüÇĞİÖŞÜ".unicodeScalars.contains($0) } }.map(\.id)
    check(missTr.isEmpty, "settings: every row is found by its Turkish title" + (missTr.isEmpty ? "" : " — " + missTr.joined(separator: ",")))
    check(missEn.isEmpty && untranslated.isEmpty, "settings: every row has an English title and is found by it" + (missEn.isEmpty && untranslated.isEmpty ? "" : " — " + (missEn + untranslated).joined(separator: ",")))
    check(Paths.resource("en", "json")?.lastPathComponent == "en.json" && L.inEnglish("Genel") == "General" && L.inEnglish("Görünüm") == "Appearance",
          "localization: en.json (Windows table) and en-macos.json both load")
    do {
        let tmp = NSTemporaryDirectory() + "x"
        let home = NSHomeDirectory() + "/Library/Application Support/Faemyr"
        check(DevRunGuard.isTemporary(Paths.data), "self-test: data folder is a temp folder (" + Paths.data + ")")
        check(DevRunGuard.refusal(arguments: ["Faemyr"], environment: [:]) == nil, "dev guard: a normal launch is allowed")
        check(DevRunGuard.refusal(arguments: ["Faemyr", "--view", "verify-settings"], environment: ["FAEMYR_DATA_DIRECTORY": tmp]) != nil, "dev guard: --view without --snapshot is refused")
        check(DevRunGuard.refusal(arguments: ["Faemyr", "--snapshot", "o.png"], environment: [:]) != nil
              && DevRunGuard.refusal(arguments: ["Faemyr", "--snapshot", "o.png"], environment: ["FAEMYR_DATA_DIRECTORY": home]) != nil
              && DevRunGuard.refusal(arguments: ["Faemyr", "--snapshot", "o.png"], environment: ["FAEMYR_DATA_DIRECTORY": "/tmp/../Users"]) != nil
              && DevRunGuard.refusal(arguments: ["Faemyr", "--snapshot", "o.png"], environment: ["FAEMYR_DATA_DIRECTORY": "/tmp"]) != nil, "dev guard: snapshots refuse the real, missing or non-temp data folder")
        check(DevRunGuard.refusal(arguments: ["Faemyr", "--snapshot", "o.png", "--view", "settings"], environment: ["FAEMYR_DATA_DIRECTORY": tmp]) == nil
              && DevRunGuard.refusal(arguments: ["Faemyr", "--snapshot", "--view"], environment: ["FAEMYR_DATA_DIRECTORY": tmp]) != nil, "dev guard: a well-formed snapshot run is allowed, a missing output path is not")
    }
    // Every visible Turkish text of the page (category, group, summary, details) has an English form.
    let turkishLetters = "çğıöşüÇĞİÖŞÜ".unicodeScalars
    let sameInEnglish: Set<String> = ["Scrobbling", "Last.fm", "ListenBrainz", "Crossfade", "ReplayGain", "Hog Mode", "AirPlay", "FFmpeg"]
    func needsEnglish(_ s: String) -> Bool { !s.isEmpty && L.inEnglish(s) == s && !sameInEnglish.contains(s) && (s.unicodeScalars.contains { turkishLetters.contains($0) } || s.split(separator: " ").count <= 3) }
    var noEnglish = SettingsCatalog.categories.flatMap { [$0.title, $0.summary] }.filter(needsEnglish) + SettingsCatalog.groups.map(\.title).filter(needsEnglish)
    noEnglish += SettingsCatalog.entries.flatMap { e in L.apply("en"); defer { L.apply("tr") }; return [e.displaySummary == e.summary ? e.summary : "", e.displayDetails == e.details ? e.details : ""].filter(needsEnglish) }
    check(noEnglish.isEmpty, "settings: every category, group, summary and details text has an English form" + (noEnglish.isEmpty ? "" : " — " + noEnglish.prefix(40).joined(separator: " | ")))
    check(SettingsCatalog.search("crossfade").map(\.id).contains("crossfade") && SettingsCatalog.search("bit-perfect").count >= 3 && SettingsCatalog.search("qqqzzz").isEmpty, "settings: search by summary words and no false matches")
    check(SettingsCatalog.search("kaydırma").contains { $0.id == "autoHideScrollbars" } && SettingsCatalog.search("scroll bars").contains { $0.id == "autoHideScrollbars" }, "settings: search reaches rows inside Advanced (TR and EN)")
    check(SettingsCatalog.search("ekolayzır kapalı").contains { $0.id == "eqEnabled" } && SettingsCatalog.search("Keychain").contains { $0.id == "listenbrainz" }, "settings: multi-word and English summary search")
    check(SettingsCatalog.resolve("panel") == ("layout", "panel") && SettingsCatalog.resolve("audio") == ("audio", "") && SettingsCatalog.resolve("bogus") == ("general", ""), "settings: older section names open the category that holds them")
}
if CommandLine.arguments.count > 2 && CommandLine.arguments[1] == "--bio" {
    for lang in ["tr", "en"] {
        let bio = try await ArtistBiographyService.shared.get(CommandLine.arguments[2], lang)
        print(lang, "→", bio?.title ?? "nil", "| chars:", bio?.text.count ?? 0, "|", bio?.url ?? "")
        print(String((bio?.text ?? "").prefix(160)))
    }
    exit(0)
}
if CommandLine.arguments.count > 2 && CommandLine.arguments[1] == "--lyrics" {
    let tracks = try await MetadataReader.readLibraryFile(CommandLine.arguments[2], covers: covers)
    let service = LyricsService(directory: NSTemporaryDirectory() + "faemyr-selftest-lyrics")
    let doc = try await service.fetch(tracks[0])
    print(tracks[0].title, "|", tracks[0].artist, "→", doc?.source ?? "nil", "synced:", !(doc?.synced.isEmpty ?? true), "remoteId:", doc?.remoteId ?? 0)
    exit(doc?.synced.isEmpty == false ? 0 : 1)
}
if CommandLine.arguments.count > 2 && CommandLine.arguments[1] == "--eq-play" {
    // Measures the treble band of the output buffer (after the equalizer, as sent to the device).
    let tracks = try await MetadataReader.readLibraryFile(CommandLine.arguments[2], covers: covers)
    let engine = AudioEngine(); engine.volume = 0.05
    try engine.play(tracks[0], start: 60, preferences: AudioPreferences(), deviceUID: nil)
    func treble() async throws -> Double {
        var sum = 0.0
        for _ in 0..<8 {
            try await Task.sleep(nanoseconds: 150_000_000)
            let s = engine.scope.latest(4096)
            if ProcessInfo.processInfo.environment["EQ_DEBUG"] != nil { print("written", engine.scope.written, "rate", s.rate, "peak", s.left.map { abs($0) }.max() ?? 0, "playing", engine.isPlaying, engine.position) }
            let hp = EqualizerChain(EqualizerDesign.create(EqualizerProfile(enabled: true, preampDb: 0, bands: [EqualizerBand(.highPass, 3000, 0, 0.707)]), Int(s.rate)), channels: 1, from: nil)
            for x in s.left { let y = hp.process(Double(x), 0); sum += y * y }
        }
        return sum
    }
    try await Task.sleep(nanoseconds: 800_000_000)
    let before = try await treble()
    engine.applyEqualizer(EqualizerProfile(enabled: true, preampDb: 0, bands: [EqualizerBand(.lowPass, 300, 0, 0.707)]))
    try await Task.sleep(nanoseconds: 400_000_000)
    let during = try await treble()
    engine.applyEqualizer(.off)
    try await Task.sleep(nanoseconds: 400_000_000)
    let after = try await treble()
    print(String(format: "treble energy: off %.3g → low-pass 300 Hz %.3g (%.1f dB) → off %.3g", before, during, 10 * log10(max(during, 1e-30) / max(before, 1e-30)), after))
    print(engine.signal.split(separator: "\n").filter { $0.contains("Ekolayzır") }.first ?? "(no equalizer line after turning it off)")
    engine.shutdown()
    exit(before > 0 && during < before * 0.05 && after > before * 0.3 ? 0 : 1)
}
// Fullscreen visualizer (FeedbackVisualizer.cs, VisualizerRateGovernor.cs, VisualizerWorker.cs).
// Everything here renders offscreen from synthetic music; no audio device and no window is involved.
do {
    let rate = 48000, perFrame = 800   // 60 fps worth of samples
    let total = rate * 12
    let sigL = UnsafeMutablePointer<Float>.allocate(capacity: total), sigR = UnsafeMutablePointer<Float>.allocate(capacity: total)
    defer { sigL.deallocate(); sigR.deallocate() }
    var noise: UInt32 = 12345
    for i in 0..<total {
        let t = Double(i) / Double(rate), beatT = t.truncatingRemainder(dividingBy: 0.5)
        let kick = beatT < 0.12 ? sin(2 * .pi * (55 + 90 * (0.12 - beatT)) * beatT) * exp(-beatT * 22) : 0
        noise = noise &* 1664525 &+ 1013904223
        let hat = (Double(noise >> 8) / Double(1 << 24) - 0.5) * (t.truncatingRemainder(dividingBy: 0.25) < 0.03 ? 0.35 : 0.04)
        let pad = 0.18 * sin(2 * .pi * 440 * t) + 0.1 * sin(2 * .pi * 660 * t + sin(t))
        sigL[i] = Float(0.75 * kick + hat + pad); sigR[i] = Float(0.75 * kick - hat + pad * 0.9)
    }
    let zeros = UnsafeMutablePointer<Float>.allocate(capacity: 4096); zeros.initialize(repeating: 0, count: 4096); defer { zeros.deallocate() }
    func cpuSeconds() -> Double { var ts = timespec(); clock_gettime(CLOCK_PROCESS_CPUTIME_ID, &ts); return Double(ts.tv_sec) + Double(ts.tv_nsec) / 1e9 }
    func wall() -> Double { Double(DispatchTime.now().uptimeNanoseconds) / 1e9 }
    func mallocBlocks() -> Int { var st = malloc_statistics_t(); malloc_zone_statistics(nil, &st); return Int(st.blocks_in_use) }
    /// Every malloc call in the process while `body` runs, including ones freed again (the system's
    /// malloc_logger hook, which Instruments uses); nil if the hook cannot be found.
    func mallocCalls(_ body: () -> Void) -> Int? {
        guard let sym = dlsym(UnsafeMutableRawPointer(bitPattern: -2), "malloc_logger") else { body(); return nil }
        let slot = sym.assumingMemoryBound(to: Optional<MallocLogger>.self)
        guard slot.pointee == nil else { body(); return nil }
        mallocCallCount = 0
        slot.pointee = { type, _, _, _, _, _ in if type & 2 != 0 { OSAtomicIncrement64(&mallocCallCount) } }
        body()
        slot.pointee = nil
        return Int(mallocCallCount)
    }

    #if DEBUG
    let vw = 320, vh = 180   // unoptimized builds are ~30× slower; the release self-test measures the real size
    #else
    let vw = 960, vh = 540
    #endif
    check(VisualizerScene.all.count == 8 && Set(VisualizerScene.all.map(\.name)).count == 8, "visualizer: eight distinct scenes")
    // Every scene follows the music: it lights up while playing and settles to black within 4 s of silence.
    var report: [String] = [], silentOK = true, litOK = true
    var worstMs = 0.0, cpuTotal = 0.0, wallTotal = 0.0, frames = 0
    for (index, scene) in VisualizerScene.all.enumerated() {
        let v = FeedbackVisualizer(width: vw, height: vh, seed: 3); v.autoAdvance = false; v.select(index); v.parallelism = 1
        for f in 0..<90 { v.render(sigL + f * perFrame, sigR + f * perFrame, count: 1920, channels: 2, sampleRate: rate, dt: 1.0 / 60) }   // blend in
        let c0 = cpuSeconds(), w0 = wall(); var sum = 0.0
        for f in 90..<330 {
            let b = wall(); v.render(sigL + f * perFrame, sigR + f * perFrame, count: 1920, channels: 2, sampleRate: rate, dt: 1.0 / 60); let ms = (wall() - b) * 1000
            sum += ms; worstMs = max(worstMs, ms)
        }
        cpuTotal += cpuSeconds() - c0; wallTotal += wall() - w0; frames += 240
        let lit = v.meanBrightness(); if lit < 0.01 { litOK = false }
        var quiet = 0
        while !v.settled && quiet < 300 { v.render(zeros, zeros, count: 0, channels: 2, sampleRate: rate, dt: 1.0 / 60); quiet += 1 }
        let dark = v.meanBrightness(); if dark > 0.004 || !v.settled || quiet > 240 { silentOK = false }
        report.append(String(format: "%@ %.2f ms lit %.3f → %.4f", scene.name, sum / 240, lit, dark))
    }
    print("  visualizer \(vw)×\(vh), one thread: " + report.joined(separator: " · "))
    let avgMs = wallTotal / Double(frames) * 1000, cpuPerFrame = cpuTotal / Double(frames) * 1000
    let cores = Double(ProcessInfo.processInfo.activeProcessorCount)
    print(String(format: "  visualizer timing: average %.2f ms/frame, worst %.2f ms, CPU %.2f ms/frame → %.1f%% of one core at 60 fps, %.1f%% at 120 fps (%.0f cores: %.1f%% of the Mac at 120 fps)",
                 avgMs, worstMs, cpuPerFrame, cpuPerFrame * 6, cpuPerFrame * 12, cores, cpuPerFrame * 12 / cores))
    check(litOK, "visualizer: every scene draws the music (mean brightness above 1% while playing)")
    check(silentOK, "visualizer: every scene is black when it reports settled, within 4 s of silence (the display link can stop)")
    // At 120 fps the rate governor draws with more threads (half the cores, at most 6); measure that too.
    let fastThreads = (ProcessInfo.processInfo.activeProcessorCount / 2).clamped(1, 6)
    var fastMs = 0.0, fastCpu = 0.0
    do {
        let v = FeedbackVisualizer(width: vw, height: vh, seed: 3); v.parallelism = fastThreads
        for f in 0..<60 { v.render(sigL + f * perFrame, sigR + f * perFrame, count: 1920, channels: 2, sampleRate: rate, dt: 1.0 / 120) }
        let c0 = cpuSeconds(), w0 = wall()
        for f in 60..<540 { v.render(sigL + f * perFrame / 2, sigR + f * perFrame / 2, count: 1920, channels: 2, sampleRate: rate, dt: 1.0 / 120) }
        fastMs = (wall() - w0) / 480 * 1000; fastCpu = (cpuSeconds() - c0) / 480 * 1000
    }
    print(String(format: "  visualizer at 120 fps with %d threads: %.2f ms/frame wall, %.2f ms CPU → %.1f%% of the Mac", fastThreads, fastMs, fastCpu, fastCpu * 120 / 10 / cores))
    #if DEBUG
    print("  (debug build: frame-time limits not checked; run the release self-test for timing)")
    #else
    // The governor's own rule (frame under 70% of its turn): 60 fps on one thread, 120 fps with its threads.
    check(avgMs < 1000.0 / 60 * 0.7, String(format: "visualizer: 960×540 at 60 fps on one thread (%.2f ms average, limit 11.7)", avgMs))
    check(fastMs < 1000.0 / 120 * 0.7, String(format: "visualizer: 960×540 at 120 fps with %d threads (%.2f ms average, limit 5.83)", fastThreads, fastMs))
    #endif

    // No allocation per frame, on one thread and on several.
    for threads in [1, 3] {
        let v = FeedbackVisualizer(width: vw, height: vh, seed: 5); v.parallelism = threads; v.sceneSeconds = 0.5
        for f in 0..<30 { v.render(sigL + f * perFrame, sigR + f * perFrame, count: 1920, channels: 2, sampleRate: rate, dt: 1.0 / 60) }
        let before = mallocBlocks()
        let calls = mallocCalls { for f in 30..<330 { v.render(sigL + f * perFrame, sigR + f * perFrame, count: 1920, channels: 2, sampleRate: rate, dt: 1.0 / 60) } }
        let after = mallocBlocks()
        // Unoptimized builds box temporaries on the heap; the shipped (release) build is what is checked.
        check(isDebugBuild || (calls != nil && calls! <= 2 && after - before <= 2),
              (isDebugBuild ? "(debug build, not checked) " : "") + "visualizer: no allocation per frame with \(threads) thread(s) (300 frames incl. scene changes: \(calls.map(String.init) ?? "?") malloc calls, blocks in use \(before) → \(after))")
    }
    do {
        let v = FeedbackVisualizer(width: 640, height: 360, seed: 9); v.autoAdvance = false
        var changed: [Int] = []; v.sceneChanged = { changed.append($0) }
        let first = v.sceneIndex; v.selectNext(); v.selectPrevious(); v.select(first + 8)
        check(changed == [(first + 1) % 8, first] && v.sceneIndex == first, "visualizer: next/previous wrap around and report the scene")
    }
    // Reduce Motion: no automatic scene changes, and a requested change cuts instead of crossfading.
    do {
        // Control: the same 60 s with Reduce Motion off does change scenes by itself.
        let c = VisualizerWorker(screenWidth: 640, screenHeight: 360, scene: 2, seed: 4)
        var auto = Set<Int>(); c.sceneChanged = { auto.insert($0) }
        c.start()
        for f in 0..<600 { c.submit(sigL + (f % 600) * perFrame, sigR + (f % 600) * perFrame, count: 1920, channels: 2, rate: rate, dt: 1.0 / 10); _ = c.waitIdle(milliseconds: 3000) }
        c.stop()
        check(!auto.isEmpty, "visualizer control: with Reduce Motion off, scenes advance by themselves (\(auto.sorted()))")
        let w = VisualizerWorker(screenWidth: 640, screenHeight: 360, scene: 2, seed: 4)
        w.reduceMotion = true
        var seen = Set<Int>(); w.sceneChanged = { seen.insert($0) }
        w.start()
        for f in 0..<600 { w.submit(sigL + (f % 600) * perFrame, sigR + (f % 600) * perFrame, count: 1920, channels: 2, rate: rate, dt: 1.0 / 10); _ = w.waitIdle(milliseconds: 3000) }
        let held = w.sceneIndex == 2 && seen.isEmpty
        w.next(); w.submit(sigL, sigR, count: 1920, channels: 2, rate: rate, dt: 1.0 / 60); _ = w.waitIdle(milliseconds: 3000)
        w.stop()
        let v = FeedbackVisualizer(width: 320, height: 180, seed: 1); v.autoAdvance = false; v.instantScenes = true; v.selectNext()
        check(held && w.sceneIndex == 3 && !v.blending, "visualizer, Reduce Motion: no automatic scene change in \(600 / 10) s of music, ← → still change it, and the change cuts (no crossfade)")
        var beats = 0; let beat = VisualizerBeat()
        for f in 0..<600 { let a = FullscreenAura.bands(sigL + f * perFrame, sigR + f * perFrame, count: 1920, channels: 2, sampleRate: rate); if beat.step(a.bass, (a.bass + a.mid + a.treble) / 3, 1.0 / 60) { beats += 1 } }
        check((16...22).contains(beats), "visualizer: kicks at 120 bpm give one beat each (\(beats) in 10 s)")
    }

    // Rate governor: a 120 Hz ProMotion display starts near 60 fps, rises to 120 when frames are cheap,
    // steps back down under load, and stays at 60 when the cap is 60 (battery).
    do {
        func run(_ g: VisualizerRateGovernor, refresh: Double, maxFps: Double, frameMs: Double, cpu: Double, seconds: Double) -> [Int] {
            var path: [Int] = [], t = 0.0
            while t < seconds { let s = g.stride > 0 ? g.stride : 2; let dt = refresh * Double(s) / 1000; if g.update(refresh: refresh, maxFps: maxFps, frameMs: frameMs, missRate: 0, cpuShare: cpu, dt: dt) { path.append(g.stride) }; t += dt }
            return path
        }
        let g = VisualizerRateGovernor(processors: 10)
        let up = run(g, refresh: 1000.0 / 120, maxFps: 170, frameMs: 2.5, cpu: 0.03, seconds: 12)
        check(up == [2, 1] && abs(g.fps - 120) < 0.5, "rate governor: 120 Hz display starts at 60 fps and rises to 120 (\(up))")
        let down = run(g, refresh: 1000.0 / 120, maxFps: 170, frameMs: 7.5, cpu: 0.03, seconds: 6)
        check(down == [2] && abs(g.fps - 60) < 0.5, "rate governor: slow frames step back to 60 fps (\(down))")
        let battery = VisualizerRateGovernor(processors: 10)
        let capped = run(battery, refresh: 1000.0 / 120, maxFps: 60, frameMs: 1.5, cpu: 0.02, seconds: 12)
        check(capped == [2] && abs(battery.fps - 60) < 0.5, "rate governor: a 60 fps cap holds 60 on a 120 Hz display (\(capped))")
        let sixty = VisualizerRateGovernor(processors: 10)
        let plain = run(sixty, refresh: 1000.0 / 60, maxFps: 170, frameMs: 1.5, cpu: 0.02, seconds: 8)
        check(plain == [1] && abs(sixty.fps - 60) < 0.5, "rate governor: a 60 Hz display draws every refresh (\(plain))")
        check(VisualizerFramePacer.strideFor(refreshMs: 1000.0 / 165, targetMs: 1000.0 / 60) == 3 && VisualizerFramePacer.strideFor(refreshMs: 1000.0 / 120, targetMs: 1000.0 / 60) == 2, "frame pacer: 165 Hz → every 3rd, 120 Hz → every 2nd refresh")
    }

    // Worker: frames are drawn on its thread and copied out on request; scene steps arrive in order.
    do {
        let worker = VisualizerWorker(screenWidth: 1512, screenHeight: 982, seed: 11)
        let size = worker.maximumSize
        let surface = UnsafeMutableRawPointer.allocate(byteCount: size.width * size.height * 4, alignment: 64); defer { surface.deallocate() }
        worker.start()
        for f in 0..<40 { worker.submit(sigL + f * perFrame, sigR + f * perFrame, count: 1920, channels: 2, rate: rate, dt: 1.0 / 60); _ = worker.waitIdle(milliseconds: 3000) }
        let first = worker.sceneIndex; worker.next(); worker.submit(sigL, sigR, count: 1920, channels: 2, rate: rate, dt: 1.0 / 60); _ = worker.waitIdle(milliseconds: 3000)
        let shown = worker.present(into: surface, bytesPerRow: size.width * 4, capacityWidth: size.width, capacityHeight: size.height)
        let again = worker.present(into: surface, bytesPerRow: size.width * 4, capacityWidth: size.width, capacityHeight: size.height)
        check(worker.framesRendered >= 41 && shown != nil && again == nil && worker.sceneIndex == (first + 1) % 8 && size.width <= 960,
              "visualizer worker: renders off the main thread, hands each frame over once, steps scenes (\(worker.framesRendered) frames, \(shown.map { "\($0.width)×\($0.height)" } ?? "none"))")
        // The display link's turn (hand over samples, copy the finished frame out) allocates nothing either,
        // on the main thread or the worker's, unless the worker changes its resolution.
        var sizes = Set<Int>(), late = 0
        let calls = mallocCalls {
            for f in 0..<120 {
                worker.submit(sigL + f * perFrame, sigR + f * perFrame, count: 1920, channels: 2, rate: rate, dt: 1.0 / 60); _ = worker.waitIdle(milliseconds: 3000)
                if let s = worker.present(into: surface, bytesPerRow: size.width * 4, capacityWidth: size.width, capacityHeight: size.height) { sizes.insert(s.width) } else { late += 1 }
                worker.reportTurn(missed: false)
            }
        }
        check(isDebugBuild || (calls != nil && (calls! <= 2 || sizes.count > 1)),
              (isDebugBuild ? "(debug build, not checked) " : "") + "visualizer worker: no allocation per frame on either thread (120 turns: \(calls.map(String.init) ?? "?") malloc calls, widths \(sizes.sorted()), \(late) not ready)")
        worker.stop()
    }
}

if CommandLine.arguments.count > 2 && CommandLine.arguments[1] == "--play" {
    let tracks = try await MetadataReader.readLibraryFile(CommandLine.arguments[2], covers: covers)
    let engine = AudioEngine(); engine.volume = 0.05
    try engine.play(tracks[0], start: 20, preferences: AudioPreferences(), deviceUID: nil)
    for i in 0..<6 { try await Task.sleep(nanoseconds: 500_000_000); print("t=\(Double(i+1)/2) pos=\(engine.position) playing=\(engine.isPlaying) scope=\(engine.scope.written)") }
    print(engine.signal); engine.shutdown(); exit(0)
}
for path in CommandLine.arguments.dropFirst() {
    do {
        let tracks = try await MetadataReader.readLibraryFile(path, covers: covers)
        for t in tracks { print("•", t.title, "|", t.artist, "|", t.album, "|", t.quality, "|", t.duration, "|", t.bitRateLabel, "| cover:", t.cover.fileExists, "| fields:", t.fields.count) }
    } catch { failures += 1; print("FAIL:", path, error.localizedDescription) }
}
// English counts of one are singular (walkthrough: "1 albums · 10 tracks", "1 folders", "1 plays").
do {
    L.apply("en"); defer { L.apply("tr") }
    check(trn("{0:N0} albüm · {1:N0} parça", 1, 10) == "1 album · 10 tracks", "English: 1 album · 10 tracks (\(trn("{0:N0} albüm · {1:N0} parça", 1, 10)))")
    check(trn("{0:N0} albüm · {1:N0} parça", 11, 1) == "11 albums · 1 track", "English: 11 albums · 1 track, the 11 stays plural")
    check(trn("{0:N0} klasör", 1) == "1 folder" && trn("{0:N0} klasör", 21) == "21 folders", "English: 1 folder, 21 folders")
    check(trc(1, " favori parça · ") == "1 favorite track · " && trc(2, " parça sırada") == "2 tracks queued", "English: favorite track, tracks queued")
    check(trc(1, " kanal") == "1 channel" && trc(2, " kanal") == "2 channels", "English: a mono quality line says 1 channel")
    check(L.singularized("1.1 tracks · 0,1 albums") == "1.1 tracks · 0,1 albums", "English: decimals keep the plural")
    L.apply("tr")
    check(trc(1, " parça") == "1 parça" && trn("{0:N0} albüm · {1:N0} parça", 1, 1) == "1 albüm · 1 parça", "Turkish counts unchanged")
}

// Every Turkish text the macOS app shows through tr/trn/trf/trc/button has an English entry (walkthrough:
// "Yazıları sıfırla" and "Düzeni sıfırla" stayed Turkish in English).
do {
    let sources = URL(fileURLWithPath: #filePath).deletingLastPathComponent().deletingLastPathComponent()
    let turkish = Set("çğıöşüÇĞİÖŞÜ")
    let literal = try! NSRegularExpression(pattern: #""((?:[^"\\]|\\.)*)""#)
    let call = try! NSRegularExpression(pattern: #"\b(tr|trn|trf|trc|button)\("#)
    let internalOnly: Set<String> = ["Oluşturulamadı"]   // a prefix compared in code, never shown
    var missing: [String] = []
    for folder in ["Faemyr", "FaemyrCore"] {
        let dir = sources.appendingPathComponent(folder)
        for name in (try? FileManager.default.contentsOfDirectory(atPath: dir.path)) ?? [] where name.hasSuffix(".swift") && !name.hasSuffix("Check.swift") && !name.hasPrefix("Snapshot") {
            let text = (try? String(contentsOf: dir.appendingPathComponent(name), encoding: .utf8)) ?? ""
            for (i, line) in text.components(separatedBy: "\n").enumerated() {
                let ns = line as NSString
                guard call.firstMatch(in: line, range: NSRange(location: 0, length: ns.length)) != nil, !line.trimmingCharacters(in: .whitespaces).hasPrefix("//") else { continue }
                for m in literal.matches(in: line, range: NSRange(location: 0, length: ns.length)) {
                    let raw = ns.substring(with: m.range(at: 1))
                    guard !raw.contains("\\("), raw.contains(where: { turkish.contains($0) }), !internalOnly.contains(raw) else { continue }
                    let key = raw.replacingOccurrences(of: "\\\"", with: "\"").replacingOccurrences(of: "\\n", with: "\n")
                    let parts = key.replacingOccurrences(of: #"\{\d?(:N0)?\}"#, with: "\u{1f}", options: .regularExpression).components(separatedBy: "\u{1f}").filter { !$0.isEmpty }
                    if L.inEnglish(key) == key && parts.contains(where: { L.inEnglish($0) == $0 && $0.contains(where: { turkish.contains($0) }) }) { missing.append("\(name):\(i + 1) \(key)") }
                }
            }
        }
    }
    check(missing.isEmpty, "every Turkish label in the macOS sources has English" + (missing.isEmpty ? "" : ": " + missing.prefix(8).joined(separator: " | ")))
}

print(failures == 0 ? "ALL PASSED" : "\(failures) FAILURE(S)")
exit(failures == 0 ? 0 : 1)
