import SwiftUI
import AppKit
import FaemyrCore

/// `Faemyr --snapshot out.png --view verify-album` (temporary data directory only): renders the real album
/// page offscreen with made-up tracks (no file is read or played) and checks the single-scroll page:
/// the quality pill's metal rim and round corners before and after scrolling, after reopening the album
/// and after switching albums; restored and reset scroll positions; lazy rows; the minimum-width header.
@MainActor enum AlbumPageCheck {
    static var failures = 0
    static func check(_ ok: Bool, _ name: String) { print((ok ? "ok: " : "FAIL: ") + name); if !ok { failures += 1 } }

    static func tracks(album: String, artist: String, count: Int, codec: String, bits: Int, rate: Int) -> [Track] {
        (0..<count).map { i in
            let t = Track(); t.path = "/nonexistent-faemyr-check/\(album)/\(String(format: "%04d", i + 1)).\(codec)"
            t.title = "Parça \(i + 1)"; t.artist = artist; t.albumArtist = artist; t.album = album; t.codec = codec
            t.bits = bits; t.sampleRate = rate; t.channels = 2; t.number = UInt32(i + 1); t.disc = 1; t.seconds = 200
            return t
        }
    }

    static func run(_ model: AppModel, size: NSSize) async {
        for _ in 0..<300 where !model.libraryReady { try? await Task.sleep(nanoseconds: 50_000_000) }
        model.ui.showWaveforms = false   // nothing to analyse: the files do not exist
        let gold = tracks(album: "Altın Plak", artist: "Örnek", count: 1500, codec: "flac", bits: 24, rate: 192000)
        let silver = tracks(album: "Gümüş Plak", artist: "Örnek", count: 14, codec: "flac", bits: 24, rate: 96000)
        model.library = gold + silver
        let goldKey = gold[0].albumKey, silverKey = silver[0].albumKey
        model.navigate("albums")

        let host = NSHostingView(rootView: MainWindowView().environment(model))
        let window = NSWindow(contentRect: NSRect(origin: .zero, size: size), styleMask: [.borderless], backing: .buffered, defer: false)
        window.contentView = host; host.frame = NSRect(origin: .zero, size: size)
        window.setFrameOrigin(NSPoint(x: -20000, y: -20000)); window.orderFrontRegardless()

        func settle(_ seconds: Double = 0.6) async { try? await Task.sleep(nanoseconds: UInt64(seconds * 1e9)); host.layoutSubtreeIfNeeded() }
        func render() -> NSBitmapImageRep? {
            host.layoutSubtreeIfNeeded()
            guard let rep = host.bitmapImageRepForCachingDisplay(in: host.bounds) else { return nil }
            host.cacheDisplay(in: host.bounds, to: rep); return rep
        }
        /// The track list's scroll view: the one whose document is tallest.
        func listClip() -> NSClipView? {
            var best: NSScrollView?
            func walk(_ v: NSView) { if let s = v as? NSScrollView, (s.documentView?.frame.height ?? 0) > (best?.documentView?.frame.height ?? 0) { best = s }; v.subviews.forEach(walk) }
            walk(host); return best?.contentView
        }
        func top() -> CGFloat { listClip().map { PageScrollKeeper.KeeperView.top($0) } ?? -1 }
        func scroll(to y: CGFloat) async {
            guard let clip = listClip() else { return }
            PageScrollKeeper.KeeperView.setTop(clip, y); clip.enclosingScrollView?.reflectScrolledClipView(clip)
            await settle(0.4)
        }
        /// Classifies the pill's rim from the bitmap: the nearest tier colour along the top edge, and whether
        /// the corner pixel is clear of the rim (a rounded end, not a square one).
        func pill(_ rep: NSBitmapImageRep?) -> (tier: QualityTier?, round: Bool, frame: CGRect?) {
            guard let rep, let f = QualityPill.lastFrame, f.minY >= 0, f.maxY <= size.height, f.width > 20 else { return (nil, false, QualityPill.lastFrame) }
            let scale = CGFloat(rep.pixelsWide) / host.bounds.width
            func color(_ x: CGFloat, _ y: CGFloat) -> RGBA? {
                guard let c = rep.colorAt(x: Int(x * scale), y: Int(y * scale))?.usingColorSpace(.sRGB) else { return nil }
                return RGBA(UInt8(c.redComponent * 255), UInt8(c.greenComponent * 255), UInt8(c.blueComponent * 255))
            }
            let palette: [(QualityTier, RGBA)] = [QualityTier.bronze, .silver, .gold].flatMap { t in t.rim.compactMap { RGBA(hex: $0) }.map { (t, $0) } }
            func nearest(_ c: RGBA) -> (QualityTier, Double) {
                palette.map { p in (p.0, Double((Int(p.1.r) - Int(c.r)) * (Int(p.1.r) - Int(c.r)) + (Int(p.1.g) - Int(c.g)) * (Int(p.1.g) - Int(c.g)) + (Int(p.1.b) - Int(c.b)) * (Int(p.1.b) - Int(c.b))).squareRoot()) }
                    .min { $0.1 < $1.1 }!
            }
            var votes: [QualityTier: Int] = [:]
            for i in 0..<9 {
                let x = f.minX + f.width * (0.3 + 0.05 * CGFloat(i))
                if let c = color(x, f.minY + 1), case let (t, d) = nearest(c), d < 45 { votes[t, default: 0] += 1 }
            }
            let tier = votes.max { $0.value < $1.value }.flatMap { $0.value >= 5 ? $0.key : nil }
            let corner = color(f.minX + 1.5, f.minY + 1.5).map { nearest($0).1 > 60 } ?? false
            return (tier, corner, f)
        }

        TrackRow.realized = 0
        model.openAlbum(goldKey); await settle(1.2)
        var p = pill(render())
        check(p.tier == .gold && p.round, "gold album: the pill has a gold rim and round ends (\(String(describing: p.tier)), round \(p.round))")
        check(abs(top()) < 1, "an album opens at the top (\(top()))")
        check(TrackRow.realized < 150, "1500-track album: only the visible rows are built (\(TrackRow.realized))")

        await scroll(to: 120)
        let pillAfter = QualityPill.lastFrame
        check(abs(top() - 120) < 1 && (pillAfter.map { $0.minY < (p.frame?.minY ?? 0) - 100 } ?? true), "one scroll moves the header up with the list (top \(top()))")
        await scroll(to: 30000)
        check(top() > 20000 && TrackRow.realized < 400, "far down the list rows stay lazy (top \(Int(top())), \(TrackRow.realized) rows built)")
        await scroll(to: 0)
        p = pill(render())
        check(p.tier == .gold && p.round, "scrolled back to the top: the gold rim and round ends are intact (\(String(describing: p.tier)), round \(p.round))")

        await scroll(to: 2400)
        model.navigate("albums"); await settle()
        model.openAlbum(goldKey); await settle(1.2)
        check(abs(top() - 2400) < 2, "reopening the album restores its scroll position (\(top()))")
        await scroll(to: 0)
        p = pill(render())
        check(p.tier == .gold && p.round, "after reopening: the gold rim and round ends are intact (\(String(describing: p.tier)), round \(p.round))")

        await scroll(to: 900)
        model.openAlbum(silverKey); await settle(1.2)
        p = pill(render())
        check(abs(top()) < 1, "switching albums starts at the top (\(top()))")
        check(p.tier == .silver && p.round, "silver album: silver rim and round ends (\(String(describing: p.tier)), round \(p.round))")
        model.navigate("albums"); await settle()
        model.openAlbum(silverKey); await settle(1.2)
        p = pill(render())
        check(p.tier == .silver && p.round, "silver album reopened: silver rim and round ends (\(String(describing: p.tier)), round \(p.round))")
        model.openAlbum(goldKey); await settle(1.2)
        check(abs(top()) < 1, "going back to the other album starts at its top (\(top()))")

        // Minimum window width (1120): the compact header keeps the pill and Play inside the frame.
        window.setContentSize(NSSize(width: 1120, height: 720)); host.frame = NSRect(x: 0, y: 0, width: 1120, height: 720)
        await settle(1.0)
        p = pill(render())
        check(p.frame.map { $0.minX >= 0 && $0.maxX <= 1120 && $0.maxY <= 720 } ?? false, "minimum width 1120: the header's pill fits inside the window (\(String(describing: p.frame)))")
        check(p.tier == .gold && p.round, "minimum width: the gold rim and round ends are intact (\(String(describing: p.tier)), round \(p.round))")
        if let rep = render(), let out = CommandLine.arguments.firstIndex(of: "--snapshot").map({ CommandLine.arguments[$0 + 1] }) {
            try? rep.representation(using: .png, properties: [:])?.write(to: URL(fileURLWithPath: out))
        }
        print(failures == 0 ? "album page: ALL PASSED" : "album page: \(failures) FAILURE(S)")
        model.audio.shutdown()
        exit(failures == 0 ? 0 : 1)
    }
}
