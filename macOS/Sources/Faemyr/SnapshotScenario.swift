import AppKit
import SwiftUI
import FaemyrCore

/// Offscreen walkthrough states for `--snapshot` (temporary data directory only; nothing is read from the
/// user's library and nothing is played).
///
/// FAEMYR_SNAPSHOT_SYNTHETIC=1 | one | big   made-up library: seven albums (every format and quality tier,
///     Turkish characters, a very long title), one album, or the seven plus a 1500-track album.
/// `--do step` (repeatable): favorites, favtab=albums|tracks, browse=genre|year|composer|folder, drill,
///     history, stats=all|30|<year>, now, queue, radio, playlists, open=playlist:<n>, missingroot, panellyrics=<line>,
///     accent=#RRGGBB, albumbg=on|off
/// Extra `--view` names: mini, mini-expanded, menu-track, menu-album, alert-restore, alert-diagnostics,
///     alert-deleteplaylist, playlisteditor, playlisteditor-smart, rawmetadata.
@MainActor enum SnapshotScenario {
    static let root = "/Snapshot/Müzik"

    static func library(_ kind: String) -> [Track] {
        func album(_ name: String, _ artist: String, _ count: Int, _ codec: String, _ bits: Int, _ rate: Int, year: Int, genre: String, composer: String = "") -> [Track] {
            AlbumPageCheck.tracks(album: name, artist: artist, count: count, codec: codec, bits: bits, rate: rate).enumerated().map { i, t in
                t.path = root + "/" + artist + "/" + name + "/" + String(format: "%04d", i + 1) + "." + codec
                t.fields = [MetadataField("Vorbis / GENRE", genre), MetadataField("Vorbis / DATE", String(year))] + (composer.isEmpty ? [] : [MetadataField("Vorbis / COMPOSER", composer)])
                if codec == "dsf" { t.dsdRate = rate; t.sampleRate = rate / 8; t.bits = 1 }
                t.title = ["Işıklar", "Gece Yarısı", "Şehir", "Ağır Çekim", "İlk Kar", "Rüzgâr", "Öğle Sıcağı", "Çınar"][i % 8] + " \(i + 1)"
                t.seconds = Double(180 + (i * 37) % 240); t.bitRate = Int64(codec == "mp3" ? 320_000 : bits * min(rate, 384000) * 2 * 6 / 10)
                t.addedAt = Date(timeIntervalSince1970: 1_700_000_000 + Double(year * 1000 + i))
                return t
            }
        }
        var all = album("Altın Plak", "Örnek Orkestra", 12, "flac", 24, 192000, year: 2021, genre: "Klasik", composer: "Itri")
        if kind == "one" { return withCovers(all) }
        all += album("Gümüş Işık", "Ayşe Gül", 10, "flac", 24, 96000, year: 2019, genre: "Caz")
            + album("Bronz Şehir", "Ilgaz", 10, "flac", 16, 44100, year: 2004, genre: "Elektronik")
            + album("Kayıp Kaset", "Ilgaz", 8, "mp3", 16, 44100, year: 1998, genre: "Pop")
            + album("DSD Gece", "İğneada Dörtlüsü", 6, "dsf", 1, 2822400, year: 2023, genre: "Caz")
            + album("Çok Uzun Bir Albüm Adı Olan ve Hiç Bitmeyecek Gibi Görünen Albüm İsmi (Genişletilmiş Sürüm)", "Şükrü Ağaoğlu ve Çok Uzun İsimli Topluluğu", 14, "aiff", 16, 48000, year: 2012, genre: "Rock", composer: "Şükrü Ağaoğlu")
            + album("Sessiz İğne", "Ayşe Gül", 9, "m4a", 24, 48000, year: 2016, genre: "Caz")
        if kind == "big" { all += album("Büyük Arşiv", "Çeşitli Sanatçılar", 1500, "flac", 16, 44100, year: 2010, genre: "Derleme") }
        return withCovers(all)
    }

    /// A gradient cover per album (except one, which keeps the placeholder) in the temporary data folder.
    static func withCovers(_ tracks: [Track]) -> [Track] {
        let dir = (Paths.data as NSString).appendingPathComponent("snapshot-covers")
        try? FileManager.default.createDirectory(atPath: dir, withIntermediateDirectories: true)
        let palette: [(NSColor, NSColor)] = [(.systemOrange, .systemRed), (.systemTeal, .systemBlue), (.systemPurple, .systemPink), (.systemGreen, .systemTeal), (.systemIndigo, .black), (.systemYellow, .systemBrown), (.systemGray, .darkGray), (.systemRed, .systemPurple)]
        var index: [String: Int] = [:]
        for t in tracks {
            let i = index[t.albumKey] ?? { let n = index.count; index[t.albumKey] = n; return n }()
            if i == 3 { continue }   // "Kayıp Kaset": no cover, the placeholder shows
            let file = dir + "/\(i).png"
            if !FileManager.default.fileExists(atPath: file) {
                let size = 600, cs = CGColorSpaceCreateDeviceRGB()
                guard let ctx = CGContext(data: nil, width: size, height: size, bitsPerComponent: 8, bytesPerRow: 0, space: cs, bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue) else { continue }
                let (a, b) = palette[i % palette.count]
                let g = CGGradient(colorsSpace: cs, colors: [a.cgColor, b.cgColor] as CFArray, locations: [0, 1])!
                ctx.drawLinearGradient(g, start: .zero, end: CGPoint(x: size, y: size), options: [])
                ctx.setFillColor(NSColor.white.withAlphaComponent(0.25).cgColor)
                ctx.fillEllipse(in: CGRect(x: 150, y: 150, width: 300, height: 300))
                if let img = ctx.makeImage() { try? NSBitmapImageRep(cgImage: img).representation(using: .png, properties: [:])?.write(to: URL(fileURLWithPath: file)) }
            }
            t.cover = file
        }
        return tracks
    }

    static func apply(_ steps: [String], _ model: AppModel) async {
        let albums = Dictionary(grouping: model.library, by: \.albumKey).values.map { AlbumDiscs.order($0) }.sorted { ($0.first?.album ?? "") < ($1.first?.album ?? "") }
        let first = albums.first?.first
        for step in steps {
            let parts = step.split(separator: "=", maxSplits: 1).map(String.init)
            let key = parts[0], value = parts.count > 1 ? parts[1] : ""
            switch key {
            case "favorites":
                for (i, t) in model.library.enumerated() where i % 4 == 0 { try? model.favorites.setTrackFavorite(t.path, true); t.isFavorite = true }
                for a in albums.prefix(3) { if let k = a.first?.albumKey { try? model.favorites.setAlbumFavorite(k, true) } }
            case "favtab": model.favoritesTab = value; model.navigate("favorites")
            case "browse":
                if value == "folder" { model.roots = [root] }
                model.setBrowseTab(value)
            case "drill": if let e = model.browseEntries.first { model.openBrowseEntry(e) }
            case "history":
                let now = Date()
                for (i, t) in model.library.prefix(60).enumerated() {
                    for k in 0..<(1 + i % 5) {
                        let when = now.addingTimeInterval(-Double((i * 11 + k * 97) % 700) * 86400)
                        model.playLog.add(PlayEvent.from(t, started: when, seconds: t.seconds, counted: true))
                        model.listening.add(t, t.seconds, counted: true)
                    }
                }
                model.refreshStatistics()
            case "stats":
                model.statsRange = value == "30" ? .last30Days : Int(value).map { StatsRange.year($0) } ?? .allTime
                model.navigate("stats")
            case "now": model.now = first
            case "queue", "radio":
                let q = albums.prefix(3).flatMap { $0 }
                model.queue = q; model.queueIndex = 0; model.order.reset(q.count, 0); model.now = q.first
                if key == "radio" { model.restoreRadio(q.first?.path) }
                model.navigate("queue")
            case "playlists":
                func make(_ name: String, _ tracks: [Track], smart: String? = nil, color: String) -> LocalPlaylist {
                    let p = LocalPlaylist(); p.name = name; p.tracks = tracks.map(\.path); p.smartQuery = smart; p.color = color; return p
                }
                model.playlists = [
                    make("Yol Şarkıları", Array(model.library.prefix(14)), color: "#7A4E2D"),
                    make("Büyük Arşiv Listesi", Array(model.library.filter { $0.album == "Büyük Arşiv" }.prefix(1500)), color: "#2D5A7A"),
                    make("Boş Liste", [], color: "#53504B"),
                    make("Akıllı: Caz", [], smart: "genre:Caz", color: "#4E2D7A"),
                ]
                model.refresh()
            case "open":
                if value.hasPrefix("playlist:"), let n = Int(value.dropFirst(9)), model.playlists.indices.contains(n) { model.openPlaylist(model.playlists[n].id) }
            case "openalbum": if let t = model.library.first(where: { $0.album.contains(value) }) { model.openAlbum(t.albumKey) }
            case "openartist": model.openArtist(value)
            case "fslyrics": model.fullscreenLyrics = value != "off"
            case "panellyrics":
                // A made-up playing track with 24 timed lines in the right panel; the value is the active line.
                if model.now == nil { model.now = model.library.first }
                model.ui.showRightPanel = true; model.panel.showLyrics = true
                var d = LyricsDocument(); d.source = "LRCLIB"; d.synced = "[00:00.00]x"
                model.lyricsDocument = d; model.lyricsStatus = AppModel.lyricsDescription(d)
                model.lyricLines = (0..<24).map { LyricLine(seconds: Double($0 * 4), text: ["Işıklar akar camda", "Şehir uyurken biz yoldayız", "Bir şarkı kalır geriye ve sabaha kadar sürer", "Rüzgâr taşır sesimizi"][$0 % 4] + " \($0 + 1)") }
                try? await Task.sleep(nanoseconds: 600_000_000)
                model.lyricActive = Int(value) ?? 0
            case "missingroot": model.roots = [root, "/Volumes/Çıkarılmış Disk/Müzik"]
            case "accent": model.appearance.accent = value; model.applyAppearance()
            case "albumbg": model.ui.albumArtworkBackground = value == "on"; model.refresh()
            default: FileHandle.standardError.write("unknown --do step: \(step)\n".data(using: .utf8)!)
            }
            try? await Task.sleep(nanoseconds: 150_000_000)
        }
    }

    /// Views that are not part of the main window; nil for the others.
    static func root(_ view: String, _ model: AppModel, _ size: NSSize) -> AnyView? {
        let theme = model.theme
        let t = model.library.first { $0.album == "Altın Plak" } ?? model.library.first ?? Track()
        func menu<V: View>(_ v: V) -> AnyView {
            // The context menu's items, drawn as a list (a real menu needs a click on screen).
            AnyView(VStack(alignment: .leading, spacing: 6) { v }.buttonStyle(.bordered).padding(20).frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
                .background(theme.surface).environment(model).environment(\.theme, theme))
        }
        switch view {
        case "mini", "mini-expanded": return AnyView(MiniPlayerView(expanded: view == "mini-expanded").environment(model).environment(\.theme, theme))
        case "menu-track": return menu(TrackMenu(track: t))
        case "menu-album": return menu(AlbumCardMenu(key: t.albumKey))
        case "playlisteditor", "playlisteditor-smart":
            let smart = view.hasSuffix("smart"), p = LocalPlaylist(); p.name = smart ? "Akıllı: Caz" : "Yol Şarkıları"; if smart { p.smartQuery = "genre:Caz" }
            return AnyView(PlaylistEditorView(draft: p, existing: nil, smart: smart, initial: [], title: tr(smart ? "Akıllı çalma listesi oluştur" : "Çalma listesi oluştur"), close: {}).environment(model).environment(\.theme, theme))
        case "rawmetadata": return AnyView(RawMetadataView(track: t).environment(\.theme, theme))
        default: return nil
        }
    }

    /// The app's confirmation dialogs, laid out without running them.
    static func alert(_ view: String, _ model: AppModel) -> NSAlert? {
        switch view {
        case "alert-diagnostics": return model.diagnosticsConfirmation()
        case "alert-deleteplaylist": let p = LocalPlaylist(); p.name = "Yol Şarkıları"; return AppModel.deletePlaylistConfirmation(p)
        case "alert-restore":
            let b = BackupInfo(path: "/snapshot/backup.zip", created: Date(timeIntervalSince1970: 1_765_000_000), version: "0.10.55", reason: "daily", bytes: 1_200_000, fromWindows: true)
            let a = NSAlert(); a.messageText = "Faemyr"; a.informativeText = BackupControl.restoreMessage(for: b)
            a.addButton(withTitle: tr("Geri yükle ve yeniden başlat")); a.addButton(withTitle: tr("Vazgeç")); return a
        default: return nil
        }
    }
}
