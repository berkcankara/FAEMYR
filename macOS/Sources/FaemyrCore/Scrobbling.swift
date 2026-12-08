import Foundation
import Security

// Port of Scrobbling.cs (v0.10.55), ListenBrainz only on macOS. Last.fm needs an API key that belongs to the
// Windows build and is not in this one, so it stays disabled and Settings says so.
//
// A listen is recorded on this Mac first and sent from a background queue, so playback never waits for the
// network and nothing is lost while offline. Only track metadata and the start time are sent; never file names,
// folders, ratings or anything else about the library. Nothing is sent before an account is connected.

public struct ScrobbleTarget: OptionSet, Codable, Sendable {
    public let rawValue: Int
    public init(rawValue: Int) { self.rawValue = rawValue }
    public static let lastFm = ScrobbleTarget(rawValue: 1)
    public static let listenBrainz = ScrobbleTarget(rawValue: 2)
    public init(from d: Decoder) throws { rawValue = (try? d.singleValueContainer().decode(Int.self)) ?? 0 }
    public func encode(to e: Encoder) throws { var c = e.singleValueContainer(); try c.encode(rawValue) }
}

/// Same JSON as Windows (scrobble-queue.json).
public struct ScrobbleItem: Codable, Equatable, Sendable {
    public var id = UUID().uuidString.replacingOccurrences(of: "-", with: "").lowercased()
    public var started: Int64 = 0
    public var artist = "", title = "", album = "", albumArtist = ""
    public var number = 0, seconds = 0
    public var recordingId: String?, releaseId: String?, releaseTrackId: String?
    public var artistIds: [String]?
    public var pending = ScrobbleTarget()
    public init() {}
    enum CodingKeys: String, CodingKey {
        case id = "Id", started = "Started", artist = "Artist", title = "Title", album = "Album", albumArtist = "AlbumArtist"
        case number = "Number", seconds = "Seconds", recordingId = "RecordingId", releaseId = "ReleaseId", releaseTrackId = "ReleaseTrackId"
        case artistIds = "ArtistIds", pending = "Pending"
    }
    public init(from d: Decoder) throws {
        let c = try d.container(keyedBy: CodingKeys.self)
        id = (try? c.decodeIfPresent(String.self, forKey: .id)) ?? id
        started = (try? c.decodeIfPresent(Int64.self, forKey: .started)) ?? 0
        artist = (try? c.decodeIfPresent(String.self, forKey: .artist)) ?? ""; title = (try? c.decodeIfPresent(String.self, forKey: .title)) ?? ""
        album = (try? c.decodeIfPresent(String.self, forKey: .album)) ?? ""; albumArtist = (try? c.decodeIfPresent(String.self, forKey: .albumArtist)) ?? ""
        number = (try? c.decodeIfPresent(Int.self, forKey: .number)) ?? 0; seconds = (try? c.decodeIfPresent(Int.self, forKey: .seconds)) ?? 0
        recordingId = try? c.decodeIfPresent(String.self, forKey: .recordingId); releaseId = try? c.decodeIfPresent(String.self, forKey: .releaseId)
        releaseTrackId = try? c.decodeIfPresent(String.self, forKey: .releaseTrackId); artistIds = try? c.decodeIfPresent([String].self, forKey: .artistIds)
        pending = (try? c.decodeIfPresent(ScrobbleTarget.self, forKey: .pending)) ?? ScrobbleTarget()
    }
}

/// The rule both services publish: a track longer than 30 seconds counts once half of it or four minutes,
/// whichever comes first, has actually been heard.
public enum ScrobbleRule {
    public static let minimumLength = 30.0, maximumWait = 240.0, nowPlayingAfter = 2.0
    public static func eligible(_ t: Track) -> Bool {
        t.seconds > minimumLength && !t.artist.trimmingCharacters(in: .whitespaces).isEmpty && !t.title.trimmingCharacters(in: .whitespaces).isEmpty
    }
    public static func threshold(_ seconds: Double) -> Double { min(seconds / 2, maximumWait) }
    static func name(_ key: String) -> String {
        let last = key.split(separator: "/").last.map(String.init) ?? key
        return last.replacingOccurrences(of: " ", with: "").replacingOccurrences(of: "_", with: "").trimmingCharacters(in: .whitespaces).uppercased()
    }
    static func ids(_ t: Track, _ n: String) -> [String] {
        var out: [String] = []
        for f in t.fields where name(f.key) == n {
            for part in f.value.components(separatedBy: CharacterSet(charactersIn: ";/,\0")) {
                let v = part.trimmingCharacters(in: .whitespaces).lowercased()
                if v.count == 36, UUID(uuidString: v) != nil, !out.contains(v) { out.append(v) }
            }
        }
        return out
    }
    /// Uses the track as Faemyr shows it, so app-only tag edits are what the service receives.
    public static func from(_ t: Track, started: Date) -> ScrobbleItem {
        var i = ScrobbleItem()
        let artist = t.artist.trimmingCharacters(in: .whitespaces), albumArtist = t.albumArtist.trimmingCharacters(in: .whitespaces)
        i.started = Int64(started.timeIntervalSince1970.rounded(.down))
        i.artist = artist; i.title = t.title.trimmingCharacters(in: .whitespaces); i.album = t.album.trimmingCharacters(in: .whitespaces)
        i.albumArtist = albumArtist == artist ? "" : albumArtist
        i.number = Int(min(t.number, 9999)); i.seconds = Int(t.seconds.rounded())
        i.recordingId = ids(t, "MUSICBRAINZTRACKID").first; i.releaseId = ids(t, "MUSICBRAINZALBUMID").first
        i.releaseTrackId = ids(t, "MUSICBRAINZRELEASETRACKID").first
        let artists = ids(t, "MUSICBRAINZARTISTID"); i.artistIds = artists.isEmpty ? nil : artists
        return i
    }
}

/// One listening session: "now playing" after two seconds of real playback, the scrobble once the threshold is
/// reached; each at most once.
public final class ScrobbleSession {
    public let track: Track
    public private(set) var nowPlayingSent = false, scrobbled = false
    public init(_ t: Track) { track = t }
    public func update(listened: Double) -> (nowPlaying: Bool, scrobble: Bool) {
        let ok = ScrobbleRule.eligible(track)
        let now = !nowPlayingSent && ok && listened >= ScrobbleRule.nowPlayingAfter; nowPlayingSent = nowPlayingSent || now
        let sc = !scrobbled && ok && listened >= ScrobbleRule.threshold(track.seconds); scrobbled = scrobbled || sc
        return (now, sc)
    }
}

public enum ScrobbleFailure: Sendable { case retry, reconnect, rejected, configuration }
public struct ScrobbleError: LocalizedError, Sendable {
    public let message: String, kind: ScrobbleFailure, retryAfter: TimeInterval?, detail: String?
    public init(_ m: String, _ k: ScrobbleFailure, retryAfter: TimeInterval? = nil, detail: String? = nil) { message = m; kind = k; self.retryAfter = retryAfter; self.detail = detail }
    public var errorDescription: String? { tr(message) }
}

public struct ScrobbleResult: Sendable { public var accepted: [String], dropped: [String], later: [String] }

/// Where the ListenBrainz token lives. The app uses the Keychain; tests use memory.
public protocol ScrobbleTokenStore: Sendable {
    func read() -> String?
    func write(_ token: String) throws
    func delete()
}
public struct KeychainTokenStore: ScrobbleTokenStore {
    let service = "Faemyr ListenBrainz", account = "user-token"
    public init() {}
    var query: [String: Any] { [kSecClass as String: kSecClassGenericPassword, kSecAttrService as String: service, kSecAttrAccount as String: account] }
    public func read() -> String? {
        var q = query; q[kSecReturnData as String] = true; q[kSecMatchLimit as String] = kSecMatchLimitOne
        var out: CFTypeRef?
        guard SecItemCopyMatching(q as CFDictionary, &out) == errSecSuccess, let data = out as? Data else { return nil }
        return String(data: data, encoding: .utf8)
    }
    public func write(_ token: String) throws {
        SecItemDelete(query as CFDictionary)
        var q = query; q[kSecValueData as String] = Data(token.utf8); q[kSecAttrAccessible as String] = kSecAttrAccessibleAfterFirstUnlockThisDeviceOnly
        let status = SecItemAdd(q as CFDictionary, nil)
        if status != errSecSuccess { throw ScrobbleError("Token Anahtar Zinciri'ne kaydedilemedi.", .configuration, detail: "OSStatus \(status)") }
    }
    public func delete() { SecItemDelete(query as CFDictionary) }
}
public final class MemoryTokenStore: ScrobbleTokenStore, @unchecked Sendable {
    private let lock = NSLock(); private var value: String?
    public init(_ v: String? = nil) { value = v }
    public func read() -> String? { lock.lock(); defer { lock.unlock() }; return value }
    public func write(_ token: String) throws { lock.lock(); value = token; lock.unlock() }
    public func delete() { lock.lock(); value = nil; lock.unlock() }
}

/// HTTP transport: (request) → (body, status, headers). Tests inject a fake endpoint; the real one never follows redirects.
public typealias ScrobbleTransport = @Sendable (URLRequest) async throws -> (Data, Int, [String: String])

final class NoRedirect: NSObject, URLSessionTaskDelegate {
    func urlSession(_ session: URLSession, task: URLSessionTask, willPerformHTTPRedirection response: HTTPURLResponse, newRequest request: URLRequest) async -> URLRequest? { nil }
}

public struct ListenBrainzClient: Sendable {
    public static let root = "https://api.listenbrainz.org"
    public let batchSize = 100
    let transport: ScrobbleTransport
    public init(transport: @escaping ScrobbleTransport) { self.transport = transport }

    public static let urlSessionTransport: ScrobbleTransport = { request in
        let config = URLSessionConfiguration.ephemeral
        config.timeoutIntervalForRequest = 20; config.httpCookieStorage = nil; config.urlCache = nil
        config.httpAdditionalHeaders = ["User-Agent": "Faemyr/\(AppBrand.version)"]
        let session = URLSession(configuration: config, delegate: NoRedirect(), delegateQueue: nil)
        defer { session.finishTasksAndInvalidate() }
        let (data, response) = try await session.data(for: request)
        let http = response as? HTTPURLResponse
        var headers: [String: String] = [:]
        for (k, v) in http?.allHeaderFields ?? [:] { headers[String(describing: k).lowercased()] = String(describing: v) }
        return (data, http?.statusCode ?? 0, headers)
    }

    static func retryAfter(_ h: [String: String]) -> TimeInterval? {
        if let v = h["retry-after"], let s = Double(v.trimmingCharacters(in: .whitespaces)) { return s }
        if let v = h["x-ratelimit-reset-in"], let s = Int(v), s >= 0 { return Double(s + 1) }
        return nil
    }

    func send(_ method: String, _ path: String, token: String, body: Any?) async throws -> Any? {
        var request = URLRequest(url: URL(string: Self.root + path)!)
        request.httpMethod = method
        request.setValue("Token " + token, forHTTPHeaderField: "Authorization")
        if let body { request.httpBody = try JSONSerialization.data(withJSONObject: body, options: [.sortedKeys]); request.setValue("application/json; charset=utf-8", forHTTPHeaderField: "Content-Type") }
        let data: Data, status: Int, headers: [String: String]
        do { (data, status, headers) = try await transport(request) }
        catch let e as ScrobbleError { throw e }
        catch is CancellationError { throw CancellationError() }
        catch { throw ScrobbleError("ListenBrainz'e ulaşılamadı.", .retry, detail: error.localizedDescription) }
        let root = try? JSONSerialization.jsonObject(with: data)
        let detail = (root as? [String: Any])?["error"].map { "\($0)" } ?? "HTTP \(status)"
        if status == 401 { throw ScrobbleError("ListenBrainz token'ı artık geçerli değil; yeniden bağlaman gerekiyor.", .reconnect, detail: detail) }
        if status == 429 { throw ScrobbleError("ListenBrainz istek sınırına ulaşıldı; biraz sonra yeniden denenecek.", .retry, retryAfter: Self.retryAfter(headers) ?? 60, detail: detail) }
        if status >= 500 || status == 0 { throw ScrobbleError("ListenBrainz şu an yanıt vermiyor.", .retry, retryAfter: Self.retryAfter(headers), detail: detail) }
        if !(200..<300).contains(status) { throw ScrobbleError("ListenBrainz bu bilgileri kabul etmedi.", .rejected, detail: detail) }
        return root
    }
    /// The user name for a valid token; throws reconnect for an invalid one.
    public func validate(_ token: String) async throws -> String {
        let root = try await send("GET", "/1/validate-token", token: token, body: nil) as? [String: Any]
        if root?["valid"] as? Bool == true, let user = root?["user_name"] as? String, !user.isEmpty { return user }
        throw ScrobbleError("ListenBrainz bu token'ı tanımadı.", .reconnect)
    }
    public static func listen(_ i: ScrobbleItem, withTime: Bool) -> [String: Any] {
        var info: [String: Any] = ["media_player": "Faemyr", "media_player_version": AppBrand.version, "submission_client": "Faemyr", "submission_client_version": AppBrand.version]
        if i.seconds > 0 { info["duration_ms"] = i.seconds * 1000 }
        if i.number > 0 { info["tracknumber"] = i.number }
        if let v = i.recordingId { info["recording_mbid"] = v }
        if let v = i.releaseId { info["release_mbid"] = v }
        if let v = i.releaseTrackId { info["track_mbid"] = v }
        if let v = i.artistIds, !v.isEmpty { info["artist_mbids"] = v }
        var metadata: [String: Any] = ["artist_name": i.artist, "track_name": i.title, "additional_info": info]
        if !i.album.isEmpty { metadata["release_name"] = i.album }
        var listen: [String: Any] = ["track_metadata": metadata]
        if withTime { listen["listened_at"] = i.started }
        return listen
    }
    public func nowPlaying(_ token: String, _ item: ScrobbleItem) async throws {
        _ = try await send("POST", "/1/submit-listens", token: token, body: ["listen_type": "playing_now", "payload": [Self.listen(item, withTime: false)]])
    }
    public func submit(_ token: String, _ items: [ScrobbleItem]) async throws -> ScrobbleResult {
        _ = try await send("POST", "/1/submit-listens", token: token, body: ["listen_type": items.count == 1 ? "single" : "import", "payload": items.map { Self.listen($0, withTime: true) }])
        return ScrobbleResult(accepted: items.map(\.id), dropped: [], later: [])
    }
}

/// scrobble-settings.json. The ListenBrainz token is never written here on macOS (it lives in the Keychain);
/// Windows' Last.fm fields and DPAPI-protected token are kept as they are if the file came from Windows.
public struct ScrobbleSettings: Codable, Sendable {
    public var nowPlaying = true
    public var lastFmUser: String?, lastFmSession: String?, lastFmReconnect: Bool?
    public var listenBrainzUser: String?, listenBrainzToken: String?, listenBrainzReconnect = false
    public init() {}
    enum CodingKeys: String, CodingKey {
        case nowPlaying = "NowPlaying", lastFmUser = "LastFmUser", lastFmSession = "LastFmSession", lastFmReconnect = "LastFmReconnect"
        case listenBrainzUser = "ListenBrainzUser", listenBrainzToken = "ListenBrainzToken", listenBrainzReconnect = "ListenBrainzReconnect"
    }
    public init(from d: Decoder) throws {
        let c = try d.container(keyedBy: CodingKeys.self)
        nowPlaying = (try? c.decodeIfPresent(Bool.self, forKey: .nowPlaying)) ?? true
        lastFmUser = try? c.decodeIfPresent(String.self, forKey: .lastFmUser); lastFmSession = try? c.decodeIfPresent(String.self, forKey: .lastFmSession)
        lastFmReconnect = try? c.decodeIfPresent(Bool.self, forKey: .lastFmReconnect)
        listenBrainzUser = try? c.decodeIfPresent(String.self, forKey: .listenBrainzUser); listenBrainzToken = try? c.decodeIfPresent(String.self, forKey: .listenBrainzToken)
        listenBrainzReconnect = (try? c.decodeIfPresent(Bool.self, forKey: .listenBrainzReconnect)) ?? false
    }
}

public struct ScrobbleStatus: Sendable {
    public var connected: Bool, user: String?, reconnect: Bool, pending: Int, sent: Int, dropped: Int
    public var lastSent: Date?, problem: String?, detail: String?, retryAt: Date?
}

public actor ScrobbleCenter {
    public nonisolated let queuePath: String, settingsPath: String
    public var capacity = 10000
    let tokens: ScrobbleTokenStore
    let client: ListenBrainzClient
    let clock: @Sendable () -> Date
    public nonisolated let network: Bool
    var queue: [ScrobbleItem] = []
    var settings = ScrobbleSettings()
    var credential: String?, user: String?, reconnect = false
    var sent = 0, dropped = 0, failures = 0
    var lastSent: Date?, problem: String?, detail: String?, retryAt = Date.distantPast
    var onChange: (@Sendable () -> Void)?
    var sleeper: Task<Void, Never>?
    var worker: Task<Void, Never>?
    var sending = false

    public init(directory: String = Paths.data, tokens: ScrobbleTokenStore = KeychainTokenStore(), transport: ScrobbleTransport? = nil,
                clock: @escaping @Sendable () -> Date = { Date() }, network: Bool? = nil) {
        queuePath = (directory as NSString).appendingPathComponent("scrobble-queue.json")
        settingsPath = (directory as NSString).appendingPathComponent("scrobble-settings.json")
        self.tokens = tokens; self.clock = clock
        self.network = network ?? (transport != nil || !AppBrand.offline("SCROBBLE"))
        client = ListenBrainzClient(transport: transport ?? ListenBrainzClient.urlSessionTransport)
        settings = (try? FileManager.default.contents(atPath: settingsPath).map { try JSONDecoder().decode(ScrobbleSettings.self, from: $0) }) ?? ScrobbleSettings()
        let loaded = (try? FileManager.default.contents(atPath: queuePath).map { try JSONDecoder().decode([ScrobbleItem].self, from: $0) }) ?? nil
        queue = (loaded ?? []).filter { !$0.pending.isEmpty && !$0.artist.isEmpty && !$0.title.isEmpty && $0.started > 0 }
        if settings.listenBrainzUser != nil, let token = tokens.read() { credential = token; user = settings.listenBrainzUser; reconnect = settings.listenBrainzReconnect }
        // Last.fm cannot be used here; listens kept for an account that cannot be read are of no use.
        for i in queue.indices {
            queue[i].pending.remove(.lastFm)
            if credential == nil { queue[i].pending.remove(.listenBrainz) }
        }
        queue.removeAll { $0.pending.isEmpty }
    }

    /// Starts the background sender (the app; tests call `send()` themselves).
    public func start() { guard network, worker == nil else { return }; worker = Task { await run() } }
    public func stop() { worker?.cancel(); worker = nil; sleeper?.cancel(); saveQueue() }
    public func setOnChange(_ f: @escaping @Sendable () -> Void) { onChange = f }
    func changed() { onChange?() }

    public var connected: Bool { credential != nil }
    public var nowPlayingEnabled: Bool { settings.nowPlaying }
    public func setNowPlaying(_ on: Bool) { settings.nowPlaying = on; saveSettings() }
    public var pendingCount: Int { queue.count }
    public var items: [ScrobbleItem] { queue }
    public func status() -> ScrobbleStatus {
        ScrobbleStatus(connected: credential != nil, user: user, reconnect: reconnect, pending: queue.filter { $0.pending.contains(.listenBrainz) }.count,
                       sent: sent, dropped: dropped, lastSent: lastSent, problem: problem, detail: detail, retryAt: retryAt > clock() ? retryAt : nil)
    }

    /// Records a listen. Nothing is queued (and nothing will be sent) while no account is connected.
    public func enqueue(_ item: ScrobbleItem) {
        guard credential != nil else { return }
        var item = item; item.pending = .listenBrainz
        // The same listen (same start, artist and title) is never queued twice.
        if queue.contains(where: { $0.started == item.started && $0.artist == item.artist && $0.title == item.title }) { return }
        queue.append(item)
        if queue.count > capacity { queue.removeFirst(queue.count - capacity) }
        saveQueue(); changed(); wake()
    }
    /// A missed "now playing" is not worth a retry; it is shown only while the track plays.
    public func nowPlaying(_ item: ScrobbleItem) {
        guard network, settings.nowPlaying, let token = credential, !reconnect, retryAt <= clock() else { return }
        let client = self.client
        Task { try? await client.nowPlaying(token, item) }
    }
    public func wake() { sleeper?.cancel() }
    /// "Send now": forget the waiting time after a failure and try at once.
    public func flush() { retryAt = .distantPast; failures = 0; wake() }

    public func connect(token raw: String) async throws -> String {
        let token = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        if token.isEmpty { throw ScrobbleError("Önce ListenBrainz token'ını yapıştır.", .rejected) }
        if !network { throw ScrobbleError("Bu çalıştırmada ağ kapalı.", .configuration) }
        let name = try await client.validate(token)
        try tokens.write(token)
        credential = token; user = name; reconnect = false; problem = nil; detail = nil; failures = 0; retryAt = .distantPast
        settings.listenBrainzUser = name; settings.listenBrainzToken = nil; settings.listenBrainzReconnect = false
        saveSettings(); changed(); wake()
        return name
    }
    /// Forgets the account on this Mac, with the listens still waiting for it.
    public func disconnect() {
        tokens.delete()
        credential = nil; user = nil; problem = nil; detail = nil; reconnect = false; failures = 0; retryAt = .distantPast
        settings.listenBrainzUser = nil; settings.listenBrainzToken = nil; settings.listenBrainzReconnect = false
        for i in queue.indices { queue[i].pending.remove(.listenBrainz) }
        queue.removeAll { $0.pending.isEmpty }
        saveSettings(); saveQueue(); changed()
    }

    static let backoffs: [TimeInterval] = [60, 120, 300, 900, 1800]
    func backoff(_ p: String, _ d: String?, _ after: TimeInterval?) {
        problem = p; detail = d; retryAt = clock().addingTimeInterval(after ?? Self.backoffs[min(failures, Self.backoffs.count - 1)]); failures += 1
    }
    func fail(_ e: ScrobbleError) {
        switch e.kind {
        case .reconnect: reconnect = true; problem = e.message; detail = e.detail; settings.listenBrainzReconnect = true; saveSettings()
        case .configuration: backoff(e.message, e.detail, 6 * 3600)
        default: backoff(e.message, e.detail, e.retryAfter)
        }
    }

    /// Sends what waits, oldest first, in batches. A batch refused as a whole is retried one listen at a time,
    /// so one bad listen does not hold back the rest.
    public func send() async {
        guard !sending else { return }
        sending = true; defer { sending = false }
        while true {
            guard let token = credential, !reconnect, retryAt <= clock() else { return }
            let batch = Array(queue.filter { $0.pending.contains(.listenBrainz) }.sorted { $0.started < $1.started }.prefix(client.batchSize))
            if batch.isEmpty { return }
            var result: ScrobbleResult
            do { result = try await client.submit(token, batch) }
            catch let e as ScrobbleError where e.kind == .rejected && batch.count > 1 {
                var accepted: [String] = [], refused: [String] = []
                for item in batch {
                    do { accepted += try await client.submit(token, [item]).accepted }
                    catch let one as ScrobbleError where one.kind == .rejected { refused.append(item.id) }
                    catch let other as ScrobbleError { apply(ScrobbleResult(accepted: accepted, dropped: refused, later: [])); fail(other); changed(); return }
                    catch { return }
                }
                result = ScrobbleResult(accepted: accepted, dropped: refused, later: [])
            }
            catch let e as ScrobbleError where e.kind == .rejected { result = ScrobbleResult(accepted: [], dropped: [batch[0].id], later: []) }
            catch let e as ScrobbleError { fail(e); changed(); return }
            catch { return }
            apply(result)
            if !result.later.isEmpty { backoff("Günlük gönderim sınırına ulaşıldı; kalan dinlemeler sonra gönderilecek.", nil, 3600); changed(); return }
        }
    }
    func apply(_ r: ScrobbleResult) {
        let done = Set(r.accepted + r.dropped)
        for i in queue.indices where done.contains(queue[i].id) { queue[i].pending.remove(.listenBrainz) }
        queue.removeAll { $0.pending.isEmpty }
        sent += r.accepted.count; dropped += r.dropped.count
        if !r.accepted.isEmpty { lastSent = clock() }
        if !r.accepted.isEmpty || !r.dropped.isEmpty { failures = 0; problem = nil; detail = nil }
        saveQueue(); changed()
    }

    func run() async {
        while !Task.isCancelled {
            await send()
            let now = clock()
            var delay: TimeInterval = 600
            if credential != nil, !reconnect, retryAt > now, !queue.isEmpty { delay = retryAt.timeIntervalSince(now) }
            let t = Task<Void, Never> { try? await Task.sleep(nanoseconds: UInt64(max(1, delay) * 1e9)) }
            sleeper = t
            await t.value
            sleeper = nil
        }
    }

    func saveSettings() {
        guard let data = try? TagJson.encoder.encode(settings) else { return }
        try? TagJson.write(data, to: settingsPath)
    }
    func saveQueue() {
        if queue.isEmpty { try? FileManager.default.removeItem(atPath: queuePath); return }
        guard let data = try? TagJson.encoder.encode(queue) else { return }
        try? TagJson.write(data, to: queuePath)
    }
}
