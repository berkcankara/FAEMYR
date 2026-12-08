import Foundation
import FaemyrCore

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
