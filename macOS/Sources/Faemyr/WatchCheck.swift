import Foundation
import FaemyrCore

/// `Faemyr --snapshot out.png --view verify-watch` (temporary data directory only): a temporary music root with
/// made-up FLAC tone files, watched by the app's own FSEvents watcher. An album folder moved in from outside and
/// one moved between subfolders inside must appear (or move) with no rescan asked for, an app-only tag edit must
/// follow the moved file, and a change seen while a scan runs must not be lost.
@MainActor enum WatchCheck {
    /// A short stereo 16/44.1 FLAC; `hz` makes each file's audio (and so its fingerprint) different.
    static func flac(_ dir: String, _ name: String, hz: Double) throws -> String {
        let rate = 44100, frames = rate
        var pcm = Data(); pcm.reserveCapacity(frames * 4)
        for i in 0..<frames { let v = Int16(8000 * sin(Double(i) * 2 * .pi * hz / Double(rate))); for _ in 0..<2 { withUnsafeBytes(of: v.littleEndian) { pcm.append(contentsOf: $0) } } }
        func le(_ v: Int, _ n: Int) -> Data { Data((0..<n).map { UInt8(truncatingIfNeeded: v >> (8 * $0)) }) }
        var wav = Data("RIFF".utf8)
        for part in [le(36 + pcm.count, 4), Data("WAVEfmt ".utf8), le(16, 4), le(1, 2), le(2, 2), le(rate, 4), le(rate * 4, 4), le(4, 2), le(16, 2), Data("data".utf8), le(pcm.count, 4), pcm] { wav.append(part) }
        try FileManager.default.createDirectory(atPath: dir, withIntermediateDirectories: true)
        let w = dir + "/" + name + ".wav", f = dir + "/" + name + ".flac"
        try wav.write(to: URL(fileURLWithPath: w))
        let p = Process(); p.executableURL = URL(fileURLWithPath: "/usr/bin/afconvert"); p.arguments = ["-f", "flac", "-d", "flac", w, f]
        try p.run(); p.waitUntilExit(); try? FileManager.default.removeItem(atPath: w)
        guard p.terminationStatus == 0 else { throw MetadataError.message("afconvert failed") }
        return f
    }

    static func run(_ model: AppModel) async {
        setvbuf(stdout, nil, _IOLBF, 0)
        var failures = 0
        func check(_ ok: Bool, _ name: String) { print((ok ? "ok: " : "FAIL: ") + name); if !ok { failures += 1 } }
        for _ in 0..<300 where !model.libraryReady { try? await Task.sleep(nanoseconds: 50_000_000) }
        let fm = FileManager.default
        // Both folders sit on the same volume as the temporary data folder, so moves are real renames.
        let root = (Paths.data as NSString).appendingPathComponent("music"), outside = (Paths.data as NSString).appendingPathComponent("outside")
        func has(_ path: String) -> Bool { model.library.contains { $0.path.caseInsensitiveCompare(path) == .orderedSame } }
        func track(_ path: String) -> Track? { model.library.first { $0.path.caseInsensitiveCompare(path) == .orderedSame } }
        func wait(_ what: String, seconds: Double = 25, _ done: () -> Bool) async -> Double {
            let start = Date()
            while !done() && Date().timeIntervalSince(start) < seconds { try? await Task.sleep(nanoseconds: 200_000_000) }
            return done() ? Date().timeIntervalSince(start) : -1
        }
        do {
            _ = try flac(root + "/Inside/Album A", "01 Bir", hz: 330); _ = try flac(root + "/Inside/Album A", "02 İki", hz: 392)
            _ = try flac(outside + "/Album B", "01 Üç", hz: 440); _ = try flac(outside + "/Album B", "02 Dört", hz: 494)
            _ = try flac(outside + "/Album C", "01 Beş", hz: 523)
        } catch { print("FAIL: test files: \(error)"); exit(1) }

        // The root is given as /var/… (a symlink to /private/var/…); the library lists the real location.
        let real = AppModel.realPath(root)
        check(real != root, "the test root is reached through a symlink (\(root.prefix(12))… → \(real.prefix(20))…)")
        model.store?.addRoot(root); model.roots = model.store?.roots() ?? []
        await model.scan([root], quiet: true)
        model.startWatching()
        let a1 = real + "/Inside/Album A/01 Bir.flac", a2 = real + "/Inside/Album A/02 İki.flac"
        check(has(a1) && has(a2) && model.library.count == 2, "first scan finds the album already in the root (\(model.library.count) tracks)")

        // An app-only tag edit on a track that will move.
        var edit = TagValues(); edit.title = "Düzenlenmiş başlık"
        do { try model.tagOverrides.set([a1: edit]) } catch { print("FAIL: tag edit: \(error)"); exit(1) }
        model.applyTagOverridesInPlace(model.library.filter { $0.path == a1 })
        check(track(a1)?.title == "Düzenlenmiş başlık", "an app-only title edit is applied")
        try? await Task.sleep(nanoseconds: 1_000_000_000)   // let the watcher settle after the first scan

        // 1. An album folder moved in from outside the root.
        let b1 = real + "/Album B/01 Üç.flac", b2 = real + "/Album B/02 Dört.flac"
        do { try fm.moveItem(atPath: outside + "/Album B", toPath: root + "/Album B") } catch { print("FAIL: move in: \(error)"); exit(1) }
        let tIn = await wait("move in") { has(b1) && has(b2) }
        check(tIn >= 0, "an album folder moved into the root appears with no rescan asked for" + (tIn >= 0 ? " (\(String(format: "%.1f", tIn)) s)" : ""))

        // 2. An album folder moved from one subfolder to another inside the root.
        let m1 = real + "/Moved/Album A/01 Bir.flac", m2 = real + "/Moved/Album A/02 İki.flac"
        do { try fm.createDirectory(atPath: root + "/Moved", withIntermediateDirectories: true); try fm.moveItem(atPath: root + "/Inside/Album A", toPath: root + "/Moved/Album A") }
        catch { print("FAIL: move inside: \(error)"); exit(1) }
        let tMove = await wait("move inside") { has(m1) && has(m2) && !has(a1) && !has(a2) }
        check(tMove >= 0, "an album folder moved inside the root moves in the library, old paths gone" + (tMove >= 0 ? " (\(String(format: "%.1f", tMove)) s)" : ""))
        check(track(m1)?.title == "Düzenlenmiş başlık" && model.tagOverrides.has(m1) && !model.tagOverrides.has(a1)
              && TagOverrideStore(directory: Paths.data).get(m1)?.title == "Düzenlenmiş başlık",
              "the app-only tag edit follows the moved file (in the library and in tag-overrides.json)")
        check(track(m2).map { !$0.title.contains("Düzenlenmiş") } == true, "the edit stays on its own track only")
        check(model.library.count == 4, "no duplicates or leftovers (\(model.library.count) tracks)")

        // 3. A change seen while a scan runs is remembered and scanned after it.
        let c1 = real + "/Album C/01 Beş.flac"
        let running = Task { await model.scan([root], quiet: true) }
        while !model.scanning { await Task.yield() }
        do { try fm.moveItem(atPath: outside + "/Album C", toPath: root + "/Album C") } catch { print("FAIL: move during scan: \(error)"); exit(1) }
        model.foldersChanged()          // what the watcher does when its debounce fires mid-scan
        let remembered = model.rescanAfterScan
        await running.value
        let tAfter = await wait("after scan", seconds: 10) { has(c1) && !model.scanning }
        check(remembered && !model.rescanAfterScan && tAfter >= 0, "a change during a scan is remembered and scanned afterwards, not dropped")

        // Removing the root (given through the symlink) takes its tracks with it.
        model.removeRoot(root)
        check(model.library.isEmpty && model.roots.isEmpty, "removing a root reached through a symlink removes its tracks (\(model.library.count) left)")
        print(failures == 0 ? "watch: ALL PASSED" : "watch: \(failures) FAILURE(S)")
        model.watcher?.stop()
        exit(failures == 0 ? 0 : 1)
    }
}
