import Foundation

// Port of ListeningStatistics.cs and LocalRadio.cs (v0.10.55). Everything stays on this computer.

/// One listening session of one track (listening-log.jsonl). Title and artists are kept so a yearly summary
/// survives tracks that later leave the library.
public struct PlayEvent: Codable, Equatable {
    public var time: Int64
    public var path: String
    public var seconds: Double
    public var counted: Bool
    public var title = "", artist = "", albumArtist = "", album = ""
    enum CodingKeys: String, CodingKey { case time = "t", path = "p", seconds = "s", counted = "c", title = "ti", artist = "ar", albumArtist = "aa", album = "al" }
    public var started: Date { Date(timeIntervalSince1970: TimeInterval(time)) }
    public static func from(_ t: Track, started: Date, seconds: Double, counted: Bool) -> PlayEvent {
        PlayEvent(time: Int64(started.timeIntervalSince1970), path: t.path, seconds: (max(0, seconds) * 10).rounded() / 10, counted: counted,
                  title: t.title, artist: t.artist, albumArtist: t.albumArtist, album: t.album)
    }
}

/// Append-only play log. Read only when statistics are shown; recording just appends lines.
public final class PlayLog {
    public let path: String
    private var events: [PlayEvent]?
    private var pending: [PlayEvent] = []
    private var readFailed = false
    public init(directory: String) { path = (directory as NSString).appendingPathComponent("listening-log.jsonl") }
    public var allEvents: [PlayEvent] { load(); return events! }
    public var pendingCount: Int { pending.count }
    private func load() {
        guard events == nil else { return }
        var list: [PlayEvent] = []
        if FileManager.default.fileExists(atPath: path) {
            if let data = FileManager.default.contents(atPath: path) {
                for line in String(decoding: data, as: UTF8.self).split(separator: "\n") { if let e = Self.parse(String(line)) { list.append(e) } }
            } else { readFailed = true }
        }
        events = list + pending
    }
    /// A damaged line (for example cut off by a power loss) is skipped, never fatal.
    public static func parse(_ line: String) -> PlayEvent? {
        guard !line.trimmingCharacters(in: .whitespaces).isEmpty, let e = try? JSONDecoder().decode(PlayEvent.self, from: Data(line.utf8)) else { return nil }
        return e.time > 0 && !e.path.isEmpty && e.seconds.isFinite && e.seconds >= 0 ? e : nil
    }
    public func add(_ e: PlayEvent) { pending.append(e); events?.append(e) }
    public func save() throws {
        guard !pending.isEmpty else { return }
        try FileManager.default.createDirectory(atPath: (path as NSString).deletingLastPathComponent, withIntermediateDirectories: true)
        let enc = JSONEncoder(); enc.outputFormatting = [.withoutEscapingSlashes]
        var text = pending.compactMap { try? String(decoding: enc.encode($0), as: UTF8.self) }.joined(separator: "\n") + "\n"
        if !FileManager.default.fileExists(atPath: path) { FileManager.default.createFile(atPath: path, contents: nil) }
        let h = try FileHandle(forUpdating: URL(fileURLWithPath: path))
        defer { try? h.close() }
        let end = try h.seekToEnd()
        // Start on a fresh line if an earlier write was cut off, so that line stays isolated.
        if end > 0 { try h.seek(toOffset: end - 1); if h.readData(ofLength: 1) != Data([10]) { text = "\n" + text }; try h.seekToEnd() }
        try h.write(contentsOf: Data(text.utf8))
        pending.removeAll()
    }
}

public enum StatsRange: Hashable { case allTime, year(Int), last30Days }
public struct RankedTrack { public let track: Track?; public let path, title, artist, albumKey: String; public let plays: Int; public let seconds: Double }
public struct RankedAlbum { public let key, title, artist: String; public let sample: Track?; public let plays: Int; public let seconds: Double; public let inLibrary: Bool }
public struct RankedArtist { public let name: String; public let sample: Track?; public let plays: Int; public let seconds: Double; public let inLibrary: Bool }
public struct ListeningSummary {
    public var range: StatsRange = .allTime
    public var seconds = 0.0, plays = 0, tracks = 0, albums = 0, artists = 0
    public var topTracks: [RankedTrack] = [], topAlbums: [RankedAlbum] = [], topArtists: [RankedArtist] = []
    /// Listening seconds per month of the selected year; nil for other periods.
    public var months: [Double]?
    public var logStarted: Date?
    public var empty: Bool { plays == 0 && seconds < 1 }
    public init() {}
}

public enum ListeningStatistics {
    struct Part { let path, title, artist, albumArtist, album, albumKey: String; let track: Track?; let plays: Int; let seconds: Double }
    public static func years(_ log: [PlayEvent], now: Date) -> [Int] {
        let cal = Calendar.current
        return Array(Set(log.map { cal.component(.year, from: $0.started) } + [cal.component(.year, from: now)])).sorted(by: >)
    }
    public static func compute(library: [Track], totals: [String: ListeningStats], log: [PlayEvent], range: StatsRange, now: Date, top: Int = 10) -> ListeningSummary {
        var byPath: [String: Track] = [:]
        for t in library where byPath[t.path.lowercased()] == nil { byPath[t.path.lowercased()] = t }
        var parts: [Part] = []; var months: [Double]?
        let cal = Calendar.current
        switch range {
        case .allTime:
            // All-time figures come from the per-track totals, which predate the play log.
            for t in library { if let s = totals[t.path.lowercased()], s.playCount > 0 || s.seconds >= 1 {
                parts.append(Part(path: t.path, title: t.title, artist: t.artist, albumArtist: t.albumArtist, album: t.album, albumKey: t.albumKey, track: t, plays: s.playCount, seconds: s.seconds)) } }
        case .year, .last30Days:
            let from: Date, to: Date
            if case .year(let y) = range { from = cal.date(from: DateComponents(year: y, month: 1, day: 1))!; to = cal.date(byAdding: .year, value: 1, to: from)!; months = Array(repeating: 0, count: 12) }
            else { from = now.addingTimeInterval(-30 * 86400); to = now.addingTimeInterval(60) }
            let window = log.filter { $0.started >= from && $0.started < to }
            for (key, group) in Dictionary(grouping: window, by: { $0.path.lowercased() }) {
                let last = group.max { $0.time < $1.time }!, t = byPath[key]
                let albumArtist = t?.albumArtist ?? last.albumArtist, album = t?.album ?? last.album
                parts.append(Part(path: last.path, title: t?.title ?? last.title, artist: t?.artist ?? last.artist, albumArtist: albumArtist, album: album,
                                  albumKey: t?.albumKey ?? albumArtist + "\u{1f}" + album, track: t, plays: group.filter(\.counted).count, seconds: group.reduce(0) { $0 + $1.seconds }))
                if months != nil { for e in group { months![cal.component(.month, from: e.started) - 1] += e.seconds } }
            }
        }
        func before(_ a: String, _ b: String) -> Bool { a.compare(b, options: .caseInsensitive, locale: L.locale) == .orderedAscending }
        let played = parts.filter { $0.plays > 0 }
        let tracks = parts.sorted { ($0.plays, $0.seconds) != ($1.plays, $1.seconds) ? ($0.plays, $0.seconds) > ($1.plays, $1.seconds) : before($0.title, $1.title) }
            .prefix(top).map { RankedTrack(track: $0.track, path: $0.path, title: $0.title, artist: $0.artist, albumKey: $0.albumKey, plays: $0.plays, seconds: $0.seconds) }
        let albums = Dictionary(grouping: parts.filter { !$0.album.isEmpty }, by: \.albumKey).map { key, g -> RankedAlbum in
            let sample = g.compactMap(\.track).first, first = g[0]
            return RankedAlbum(key: key, title: first.album + ((sample?.editionLabel.isEmpty ?? true) ? "" : " · " + sample!.editionLabel),
                               artist: first.albumArtist.isEmpty ? first.artist : first.albumArtist, sample: sample,
                               plays: g.reduce(0) { $0 + $1.plays }, seconds: g.reduce(0) { $0 + $1.seconds }, inLibrary: sample != nil)
        }.sorted { ($0.plays, $0.seconds) != ($1.plays, $1.seconds) ? ($0.plays, $0.seconds) > ($1.plays, $1.seconds) : before($0.title, $1.title) }
        // Guest credits count toward the recording artists only, like artist profiles.
        var artistTotals: [String: (name: String, plays: Int, seconds: Double, sample: Track?)] = [:]
        for p in parts { for name in artistNames(p) {
            let k = name.lowercased(); let a = artistTotals[k] ?? (name, 0, 0, nil)
            artistTotals[k] = (a.name, a.plays + p.plays, a.seconds + p.seconds, a.sample ?? p.track)
        } }
        let profiles = ArtistCatalog.profileNames(library)
        let artists = artistTotals.map { k, v in RankedArtist(name: v.name, sample: v.sample, plays: v.plays, seconds: v.seconds, inLibrary: profiles.contains(k)) }
            .sorted { ($0.plays, $0.seconds) != ($1.plays, $1.seconds) ? ($0.plays, $0.seconds) > ($1.plays, $1.seconds) : before($0.name, $1.name) }
        var out = ListeningSummary()
        out.range = range; out.seconds = parts.reduce(0) { $0 + $1.seconds }; out.plays = parts.reduce(0) { $0 + $1.plays }; out.tracks = played.count
        out.albums = Set(played.filter { !$0.album.isEmpty }.map(\.albumKey)).count
        out.artists = Set(played.flatMap(artistNames).map { $0.lowercased() }).count
        out.topTracks = Array(tracks); out.topAlbums = Array(albums.prefix(top)); out.topArtists = Array(artists.prefix(top)); out.months = months
        out.logStarted = log.map(\.started).min()
        return out
    }
    static func artistNames(_ p: Part) -> [String] {
        let t = p.track ?? { let x = Track(); x.artist = p.artist.isEmpty ? p.albumArtist : p.artist; return x }()
        return ArtistCatalog.names(t).filter { !$0.isEmpty }
    }
}

/// Local radio: continuous playback of library tracks that resemble the playing one. Nothing is sent anywhere.
public enum LocalRadio {
    public struct Profile { public var path = "", genres: [String] = [], year = 0, artists: [String] = [], albumArtist = "", albumKey = "", identity = "" }
    static let separators = CharacterSet(charactersIn: ";/,|\0\\")
    public static func genres(_ t: Track) -> [String] {
        var seen = Set<String>()
        return t.fields.filter { f in (f.key.split(separator: "/").last.map(String.init) ?? f.key).trimmingCharacters(in: .whitespaces).uppercased() == "GENRE" }
            .flatMap { $0.value.components(separatedBy: separators) }.map { SearchText.fold($0).trimmingCharacters(in: .whitespaces) }
            .filter { !$0.isEmpty && seen.insert($0).inserted }
    }
    public static func describe(_ t: Track) -> Profile {
        let artists = ArtistCatalog.names(t).map(SearchText.fold)
        return Profile(path: t.path, genres: genres(t), year: AlbumSorting.year([t]), artists: artists, albumArtist: SearchText.fold(t.albumArtist), albumKey: t.albumKey,
                       identity: SearchText.fold(t.title.trimmingCharacters(in: .whitespaces)) + "\u{1f}" + (artists.first ?? ""))
    }
    /// Shared genre, close release year, same artist.
    public static func similarity(_ anchor: Profile, _ c: Profile) -> Double {
        var score = 0.0
        if !anchor.genres.isEmpty && !c.genres.isEmpty {
            let shared = c.genres.filter { anchor.genres.contains($0) }.count
            score += shared > 0 ? 3.0 * Double(shared) / Double(min(anchor.genres.count, c.genres.count)) : -1.5
        }
        if anchor.year > 0 && c.year > 0 {
            let gap = abs(anchor.year - c.year); score += gap <= 2 ? 2 : gap <= 5 ? 1.4 : gap <= 10 ? 0.7 : gap <= 20 ? 0 : -0.7
        }
        if c.artists.contains(where: anchor.artists.contains) { score += 2.2 }
        else if !anchor.albumArtist.isEmpty && anchor.albumArtist == c.albumArtist { score += 1 }
        return score
    }
    /// Often played, favorite and well rated tracks rise; 1–2 stars sink; heard in the last three hours is held back.
    public static func affinity(_ t: Track, plays: Int, lastPlayed: Date?, artistPlays: Double, now: Date) -> Double {
        var score = plays == 0 ? 0.4 : min(2, 0.6 * log2(1 + Double(plays)))
        if t.isFavorite { score += 1 }
        switch t.rating { case 1: score -= 4; case 2: score -= 1; case 4: score += 0.6; case 5: score += 1.2; default: break }
        if let last = lastPlayed, now.timeIntervalSince(last) < 3 * 3600 { score -= 6 }
        score += min(1.2, 0.3 * log2(1 + artistPlays))
        return score
    }
    /// Picks `count` tracks; the current track weighs 65 %, the radio's first track 35 %. An artist does not repeat
    /// within three tracks (relaxed only when nothing else is left); an album heard in the last eight loses points.
    public static func pick(library: [Track], current: Track, origin: Track, recent: [Track], exclude: Set<String>,
                            history: [String: ListeningStats], count: Int, random: inout some RandomNumberGenerator, now: Date,
                            available: (Track) -> Bool = { FileManager.default.fileExists(atPath: $0.audioPath) }) -> [Track] {
        let cur = describe(current)
        let org: Profile? = current === origin || current.path.caseInsensitiveCompare(origin.path) == .orderedSame ? nil : describe(origin)
        let recentProfiles = recent.map(describe)
        var heard = Set(recentProfiles.map(\.identity)); heard.insert(cur.identity)
        var artistPlays: [String: Double] = [:]
        for t in library { if let h = history[t.path.lowercased()], h.playCount > 0 { for a in ArtistCatalog.names(t).map(SearchText.fold) { artistPlays[a, default: 0] += Double(h.playCount) } } }
        var scored: [(track: Track, profile: Profile, score: Double)] = []
        for t in library {
            if t.path.caseInsensitiveCompare(current.path) == .orderedSame || exclude.contains(t.path.lowercased()) || t.seconds <= 0 { continue }
            let p = describe(t); if heard.contains(p.identity) { continue }
            let sim = org == nil ? similarity(cur, p) : 0.65 * similarity(cur, p) + 0.35 * similarity(org!, p)
            let h = history[t.path.lowercased()]
            let aff = affinity(t, plays: h?.playCount ?? 0, lastPlayed: h?.lastPlayed, artistPlays: p.artists.map { artistPlays[$0] ?? 0 }.max() ?? 0, now: now)
            scored.append((t, p, sim * 1.5 + aff))
        }
        scored.sort { $0.score > $1.score }
        var sequence = recentProfiles + [cur], chosen: [Track] = [], used = heard
        while chosen.count < count && !scored.isEmpty {
            var pick: (track: Track, profile: Profile, score: Double)?
            let lastAlbums = Set(sequence.suffix(8).map(\.albumKey))
            for gap in [3, 1, 0] {
                let lastArtists = Set(sequence.suffix(gap).flatMap(\.artists))
                let pool = scored.filter { !used.contains($0.profile.identity) && !$0.profile.artists.contains(where: lastArtists.contains) }.prefix(60)
                    .map { (c: $0, s: $0.score - (lastAlbums.contains($0.profile.albumKey) ? 3 : 0)) }.sorted { $0.s > $1.s }.prefix(30)
                guard let best = pool.first?.s else { continue }
                let weights = pool.map { exp($0.s - best) }, total = weights.reduce(0, +)
                var roll = Double.random(in: 0..<1, using: &random) * total, index = 0
                while index < weights.count - 1 { roll -= weights[index]; if roll <= 0 { break }; index += 1 }
                pick = Array(pool)[index].c; break
            }
            guard let found = pick else { break }
            scored.removeAll { $0.track === found.track }; used.insert(found.profile.identity)
            if !available(found.track) { continue }
            chosen.append(found.track); sequence.append(found.profile)
        }
        return chosen
    }
}

/// Seeded random source for reproducible radio tests (xorshift64*).
public struct SeededRandom: RandomNumberGenerator {
    var state: UInt64
    public init(seed: UInt64) { state = seed == 0 ? 0x9E3779B97F4A7C15 : seed }
    public mutating func next() -> UInt64 { state ^= state >> 12; state ^= state << 25; state ^= state >> 27; return state &* 2685821657736338717 }
}

/// Listening-session bookkeeping (ListeningHistory.cs), separated from the player so it can be tested with
/// positions alone. Only position deltas of 0–1.5 s while playing count, so pauses and seeks add nothing.
public final class ListeningTracker {
    public private(set) var track: Track?
    public private(set) var listened = 0.0
    public private(set) var counted = false
    public private(set) var started = Date()
    var lastPosition = 0.0
    public init() {}
    /// Closes the current session (returned as a log entry when at least 1 s was heard) and starts `t`.
    @discardableResult public func begin(_ t: Track?, position: Double, now: Date = Date()) -> PlayEvent? {
        let closed = finish()
        track = t; listened = 0; counted = false; started = now; lastPosition = position
        return closed
    }
    /// Returns (seconds heard since the last update, became counted now).
    public func update(position: Double, playing: Bool) -> (delta: Double, countedNow: Bool) {
        guard let t = track, playing else { lastPosition = position; return (0, false) }
        let delta = position - lastPosition; lastPosition = position
        guard delta > 0 && delta < 1.5 else { return (0, false) }
        listened += delta
        let now = !counted && listened >= min(30, max(0.05, t.seconds * 0.5))
        counted = counted || now
        return (delta, now)
    }
    public func finish() -> PlayEvent? {
        defer { listened = 0 }
        guard let t = track, listened >= 1 else { return nil }
        return .from(t, started: started, seconds: listened, counted: counted)
    }
}
