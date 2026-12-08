import Foundation
import FaemyrCore
import AVFoundation

// Command-line checks for the portable core. Usage: FaemyrSelfTest <audio-or-cue files...>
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
        let fa = SampleFader(), fb = SampleFader(), eq = EqualizerProcessor(), out = OutputGain()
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
                me.eq.process(abl, frames: Int(frames)); me.out.process(abl, frames: Int(frames)); return noErr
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
// Album quality tiers (AlbumQualityTests.cs essentials)
do {
    func t(_ codec: String, _ bits: Int, _ rate: Int) -> Track { let x = Track(); x.codec = codec; x.bits = bits; x.sampleRate = rate; x.path = "/a." + codec; return x }
    check(QualityTier.of(t("flac", 16, 44100)) == .bronze && QualityTier.of(t("flac", 16, 48000)) == .bronze, "bronze up to 16-bit / 48 kHz")
    check(QualityTier.of(t("flac", 24, 96000)) == .silver && QualityTier.of(t("flac", 16, 96000)) == .silver && QualityTier.of(t("flac", 24, 48000)) == .silver, "silver in between")
    check(QualityTier.of(t("flac", 24, 192000)) == .gold && QualityTier.of(t("flac", 32, 384000)) == .gold, "gold from 24-bit / 192 kHz")
    let dsd = Track(); dsd.path = "/a.dsf"; dsd.codec = "dsd_lsbf"; check(QualityTier.of(dsd) == .gold, "DSD is gold")
    check(QualityTier.of(t("mp3", 16, 44100)) == .none && QualityTier.of(t("flac", 0, 0)) == .none, "lossy and unknown keep the plain rim")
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
print(failures == 0 ? "ALL PASSED" : "\(failures) FAILURE(S)")
exit(failures == 0 ? 0 : 1)
