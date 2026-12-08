import Foundation

// Port of CoverSearch.cs (v0.10.55). Album cover lookup, run only when the user asks for one album.
// MusicBrainz receives the album and artist name; Cover Art Archive serves the images. Nothing else is sent.

public struct CoverCandidate: Identifiable, Hashable, Sendable {
    public let id: String, title: String, artist: String, year: String, kind: String
    public var detail: String { [artist, year, kind].filter { !$0.isEmpty }.joined(separator: " · ") }
}

/// MusicBrainz asks for at most one request per second per client.
actor MusicBrainzGate {
    static let shared = MusicBrainzGate()
    private var next = Date.distantPast
    func wait() async {
        let delay = next.timeIntervalSinceNow
        next = max(next, Date()).addingTimeInterval(1.0)
        if delay > 0 { try? await Task.sleep(nanoseconds: UInt64(delay * 1e9)) }
    }
}

public final class CoverArtClient: @unchecked Sendable {
    /// GET transport: returns the body and the HTTP status. Tests inject a fake one; the real one is URLSession.
    public typealias Transport = @Sendable (URLRequest) async throws -> (Data, Int)
    public static let userAgent = "Faemyr/\(AppBrand.version) ( https://github.com/berkcankara/FAEMYR )"
    public static var offline: Bool { ProcessInfo.processInfo.environment["FAEMYR_COVER_ART_OFFLINE"] == "1" }
    let transport: Transport
    let injected: Bool
    private let lock = NSLock()
    private var sent: [String] = []
    /// Every URL this client requested, in order (shown in tests and diagnostics).
    public var requests: [String] { lock.lock(); defer { lock.unlock() }; return sent }

    public init(transport: Transport? = nil) {
        injected = transport != nil
        self.transport = transport ?? { request in
            let config = URLSessionConfiguration.ephemeral
            config.timeoutIntervalForRequest = 20; config.httpCookieStorage = nil; config.urlCache = nil
            let (data, response) = try await URLSession(configuration: config).data(for: request)
            return (data, (response as? HTTPURLResponse)?.statusCode ?? 0)
        }
    }

    static func escape(_ v: String) -> String {
        var out = ""; for c in v.trimmingCharacters(in: .whitespaces) { if "+-&|!(){}[]^\"~*?:\\/".contains(c) { out.append("\\") }; out.append(c) }
        return out
    }
    public static func searchURL(album: String, artist: String) -> URL {
        let a = artist.trimmingCharacters(in: .whitespaces)
        let query = "releasegroup:\"\(escape(album))\"" + (a.isEmpty ? "" : " AND artist:\"\(escape(a))\"")
        var allowed = CharacterSet.alphanumerics; allowed.insert(charactersIn: "-._~")
        return URL(string: "https://musicbrainz.org/ws/2/release-group/?fmt=json&limit=12&query=" + (query.addingPercentEncoding(withAllowedCharacters: allowed) ?? ""))!
    }
    public static func imageURL(_ id: String, size: Int) -> URL {
        URL(string: "https://coverartarchive.org/release-group/\(id)/front" + (size > 0 ? "-\(size)" : ""))!
    }

    func get(_ url: URL) async throws -> (Data, Int) {
        if Self.offline && !injected { throw MetadataError.message(tr("Bu çalıştırmada ağ kapalı.")) }
        guard url.scheme == "https", ["musicbrainz.org", "coverartarchive.org"].contains(url.host ?? "") else { throw MetadataError.message("Desteklenmeyen kaynak.") }
        if url.host == "musicbrainz.org" { await MusicBrainzGate.shared.wait() }
        var request = URLRequest(url: url)
        request.setValue(Self.userAgent, forHTTPHeaderField: "User-Agent")
        request.setValue(url.host == "musicbrainz.org" ? "application/json" : "image/*", forHTTPHeaderField: "Accept")
        lock.lock(); sent.append(url.absoluteString); lock.unlock()
        return try await transport(request)
    }

    public func search(album: String, artist: String) async throws -> [CoverCandidate] {
        let (data, code) = try await get(Self.searchURL(album: album, artist: artist))
        if code == 503 || code == 429 { throw MetadataError.message(tr("MusicBrainz şu an yoğun; biraz sonra yeniden dene.")) }
        guard (200..<300).contains(code) else { throw MetadataError.message(trn("MusicBrainz yanıt vermedi ({0}).", code)) }
        guard let root = try JSONSerialization.jsonObject(with: data) as? [String: Any], let groups = root["release-groups"] as? [[String: Any]] else { return [] }
        return groups.compactMap { g in
            guard let id = g["id"] as? String, UUID(uuidString: id) != nil else { return nil }
            let date = g["first-release-date"] as? String ?? ""
            let credit = (g["artist-credit"] as? [[String: Any]] ?? []).map { ($0["name"] as? String ?? "") + ($0["joinphrase"] as? String ?? "") }.joined()
            return CoverCandidate(id: id, title: g["title"] as? String ?? "", artist: credit, year: date.count >= 4 ? String(date.prefix(4)) : "", kind: g["primary-type"] as? String ?? "")
        }
    }

    /// The image, or nil when the release group has no front cover.
    public func image(_ id: String, size: Int) async throws -> Data? {
        let (data, code) = try await get(Self.imageURL(id, size: size))
        if code == 404 { return nil }
        guard (200..<300).contains(code) else { throw MetadataError.message(trn("Cover Art Archive yanıt vermedi ({0}).", code)) }
        if data.count > 32 * 1024 * 1024 { throw MetadataError.message(tr("Kapak görseli çok büyük.")) }
        let jpeg = data.count > 3 && data.starts(with: [0xFF, 0xD8]), png = data.count > 8 && data.starts(with: [0x89, 0x50, 0x4E, 0x47])
        guard jpeg || png else { throw MetadataError.message(tr("Gelen dosya bir görsel değil.")) }
        return data
    }
}
