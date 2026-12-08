import AVFoundation
import FaemyrCore

/// `Faemyr --snapshot out.png --view verify-handover` (temporary data directory only): plays two made-up tone
/// files from different albums through the real engine and the app's own timer step, with the engine rendering
/// into memory (no audio device is opened or changed, nothing is heard). The 3 s album crossfade must hand over
/// at 17 s of the 20 s first track; the outgoing listen closes there with the seconds actually heard and the
/// incoming one counts from its own start, so the two add up to the time rendered.
@MainActor enum HandoverCheck {
    static func tone(_ path: String, hz: Double, seconds: Double) throws {
        let rate = 44100.0
        let settings: [String: Any] = [AVFormatIDKey: kAudioFormatLinearPCM, AVSampleRateKey: rate, AVNumberOfChannelsKey: 2,
                                       AVLinearPCMBitDepthKey: 16, AVLinearPCMIsFloatKey: false, AVLinearPCMIsBigEndianKey: false]
        let file = try AVAudioFile(forWriting: URL(fileURLWithPath: path), settings: settings)
        let frames = AVAudioFrameCount(rate * seconds)
        guard let buf = AVAudioPCMBuffer(pcmFormat: file.processingFormat, frameCapacity: frames), let d = buf.floatChannelData else { return }
        buf.frameLength = frames
        for i in 0..<Int(frames) { let v = Float(0.25 * sin(2 * Double.pi * hz * Double(i) / rate)); d[0][i] = v; d[1][i] = v }
        try file.write(from: buf)
    }

    static func track(_ path: String, title: String, album: String) -> Track {
        let t = Track(); t.path = path; t.title = title; t.artist = "Örnek"; t.albumArtist = "Örnek"; t.album = album
        t.codec = "wav"; t.bits = 16; t.sampleRate = 44100; t.channels = 2; t.number = 1; t.disc = 1; t.seconds = 20
        return t
    }

    static func run(_ model: AppModel) async {
        setvbuf(stdout, nil, _IOLBF, 0)
        var failures = 0
        func check(_ ok: Bool, _ name: String) { print((ok ? "ok: " : "FAIL: ") + name); if !ok { failures += 1 } }
        for _ in 0..<300 where !model.libraryReady { try? await Task.sleep(nanoseconds: 50_000_000) }
        let dir = (Paths.data as NSString).appendingPathComponent("handover-check")
        try? FileManager.default.createDirectory(atPath: dir, withIntermediateDirectories: true)
        let a = track(dir + "/a.wav", title: "A", album: "Bir"), b = track(dir + "/b.wav", title: "B", album: "İki")
        do { try tone(a.path, hz: 440, seconds: 20); try tone(b.path, hz: 660, seconds: 20) }
        catch { print("FAIL: tone files: \(error)"); exit(1) }

        model.library = [a, b]; model.queue = [a, b]; model.queueIndex = 0; model.order.reset(2, 0)
        model.playbackPrefs.crossfadeSeconds = 3; model.audio.setCrossfade(seconds: 3)
        do { try await model.play(a) } catch { print("FAIL: play: \(error)"); exit(1) }
        check(model.audio.signal.contains("Offline render"), "the engine renders into memory, not to a device")

        // Drive it as the device and the 10 Hz timer would: 0.1 s of audio, then one timer step.
        var rendered = 0.0, handoverAt = -1.0, peakDuringFade: Float = 0
        while rendered < 22.05 {
            let peak = model.audio.renderForTests(seconds: 0.1) ?? -1
            if peak < 0 { print("FAIL: offline render stopped at \(rendered) s"); exit(1) }
            rendered += 0.1
            if handoverAt >= 0 && rendered - handoverAt < 3 { peakDuringFade = max(peakDuringFade, peak) }
            model.tick()
            if handoverAt < 0, model.now === b { handoverAt = rendered }
            await Task.yield()
        }
        model.finishListening()
        let log = model.playLog.allEvents
        func secs(_ x: Double) -> String { String(format: "%.2f", x) }
        check(model.audio.crossfades == 1 && abs(handoverAt - 17) <= 0.15, "the crossfade hands over 3 s before the end of A (at \(secs(handoverAt)) s)")
        check(log.count == 2 && log.first?.path == a.path && abs((log.first?.seconds ?? 0) - 17) <= 0.15 && log.first?.counted == true,
              "outgoing listen closes at the handover with the seconds heard (\(log.first.map { secs($0.seconds) } ?? "-") s)")
        check(log.count == 2 && log.last?.path == b.path && abs((log.last?.seconds ?? 0) - (rendered - handoverAt)) <= 0.15,
              "incoming listen counts from its own start (\(log.last.map { secs($0.seconds) } ?? "-") s of \(secs(rendered - handoverAt)) s)")
        let total = log.reduce(0) { $0 + $1.seconds }
        check(abs(total - rendered) <= 0.25, "nothing counted twice or lost: \(secs(total)) s logged for \(secs(rendered)) s rendered")
        let statsA = model.listening.stats(a.path)?.seconds ?? 0, statsB = model.listening.stats(b.path)?.seconds ?? 0
        check(abs(statsA - 17) <= 0.15 && abs(statsB - (rendered - handoverAt)) <= 0.15, "listening totals follow the same split (A \(secs(statsA)) s, B \(secs(statsB)) s)")
        check(peakDuringFade > 0.2 && peakDuringFade <= 0.26, "the equal-gain mix never clips during the fade (peak \(String(format: "%.3f", peakDuringFade)))")
        print(failures == 0 ? "handover: ALL PASSED" : "handover: \(failures) FAILURE(S)")
        model.audio.shutdown()
        exit(failures == 0 ? 0 : 1)
    }
}
