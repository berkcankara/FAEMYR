using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Faemyr;
// Scrobbling: listens are sent to Last.fm and/or ListenBrainz, only for the
// accounts the user connected. A listen is recorded on this computer first and
// sent from a background queue, so playback never waits for the network and
// nothing is lost while offline. Only track metadata and the start time are
// sent; never file names, folders, ratings or anything else about the library.
[Flags] public enum ScrobbleTarget { None = 0, LastFm = 1, ListenBrainz = 2 }
public sealed class ScrobbleItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public long Started { get; set; }
    public string Artist { get; set; } = ""; public string Title { get; set; } = ""; public string Album { get; set; } = ""; public string AlbumArtist { get; set; } = "";
    public int Number { get; set; }
    public int Seconds { get; set; }
    public string? RecordingId { get; set; }
    public string? ReleaseId { get; set; }
    public string? ReleaseTrackId { get; set; }
    public string[]? ArtistIds { get; set; }
    public ScrobbleTarget Pending { get; set; }
}
// The rule both services publish: a track longer than 30 seconds counts once
// half of it or four minutes, whichever comes first, has actually been heard.
public static class ScrobbleRule
{
    public const double MinimumLength = 30, MaximumWait = 240, NowPlayingAfter = 2;
    public static bool Eligible(Track t) => t.Seconds > MinimumLength && t.Artist.Trim().Length > 0 && t.Title.Trim().Length > 0;
    public static double Threshold(double seconds) => Math.Min(seconds / 2, MaximumWait);
    static string Name(string key) => key[(key.LastIndexOf('/') + 1)..].Replace(" ", "").Replace("_", "").Trim().ToUpperInvariant();
    static IEnumerable<string> Ids(Track t, string name) => t.Fields.Where(f => Name(f.Key) == name).SelectMany(f => f.Value.Split([';', '/', ',', '\0'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
     .Where(v => Guid.TryParseExact(v, "D", out _)).Select(v => v.ToLowerInvariant()).Distinct();
    public static ScrobbleItem From(Track t, DateTimeOffset started)
    {
        string artist = t.Artist.Trim(), albumArtist = t.AlbumArtist.Trim();
        var artistIds = Ids(t, "MUSICBRAINZARTISTID").ToArray();
        return new()
        {
            Started = started.ToUnixTimeSeconds(),
            Artist = artist,
            Title = t.Title.Trim(),
            Album = t.Album.Trim(),
            AlbumArtist = albumArtist.Equals(artist, StringComparison.Ordinal) ? "" : albumArtist,
            Number = (int)Math.Min(t.Number, 9999),
            Seconds = (int)Math.Round(t.Seconds),
            RecordingId = Ids(t, "MUSICBRAINZTRACKID").FirstOrDefault(),
            ReleaseId = Ids(t, "MUSICBRAINZALBUMID").FirstOrDefault(),
            ReleaseTrackId = Ids(t, "MUSICBRAINZRELEASETRACKID").FirstOrDefault(),
            ArtistIds = artistIds.Length > 0 ? artistIds : null
        };
    }
}
// One listening session: "now playing" after two seconds of real playback,
// the scrobble once the threshold is reached; each at most once.
public sealed class ScrobbleSession(Track track)
{
    public Track Track { get; } = track; public bool NowPlayingSent { get; private set; }
    public bool Scrobbled { get; private set; }
    public (bool NowPlaying, bool Scrobble) Update(double listened)
    {
        bool now = !NowPlayingSent && listened >= ScrobbleRule.NowPlayingAfter && ScrobbleRule.Eligible(Track);
        NowPlayingSent |= now;
        bool scrobble = !Scrobbled && ScrobbleRule.Eligible(Track) && listened >= ScrobbleRule.Threshold(Track.Seconds);
        Scrobbled |= scrobble;
        return (now, scrobble);
    }
}
public enum ScrobbleFailure { Retry, Reconnect, Rejected, Configuration }
public sealed class ScrobbleException(string message, ScrobbleFailure kind, TimeSpan? retryAfter = null, string? detail = null) : Exception(message)
{
    public ScrobbleFailure Kind { get; } = kind; public TimeSpan? RetryAfter { get; } = retryAfter; public string? Detail { get; } = detail;
}
// Ids the service accepted, ids it refused for good (too old, ignored artist)
// and ids to try again later (a daily limit).
public sealed record ScrobbleResult(IReadOnlyList<string> Accepted, IReadOnlyList<string> Dropped, IReadOnlyList<string> Later);
interface IScrobbleClient
{
    int BatchSize { get; }
    Task NowPlaying(string credential, ScrobbleItem item, CancellationToken ct);
    Task<ScrobbleResult> Submit(string credential, IReadOnlyList<ScrobbleItem> items, CancellationToken ct);
}
static class ScrobbleHttp
{
    public static HttpClient Create(HttpMessageHandler? handler)
    {
        var client = handler == null ? new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.All }) : new HttpClient(handler, false);
        // Responses are buffered whole; HttpClient stops reading past this limit.
        client.Timeout = TimeSpan.FromSeconds(20);
        client.MaxResponseContentBufferSize = 1024 * 1024;
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"Faemyr/{AppBrand.Version}");
        return client;
    }
    public static TimeSpan? RetryAfter(HttpResponseMessage response)
    {
        if (response.Headers.RetryAfter?.Delta is { } delta)
            return delta;
        if (response.Headers.TryGetValues("X-RateLimit-Reset-In", out var values) && int.TryParse(values.FirstOrDefault(), out int seconds) && seconds >= 0)
            return TimeSpan.FromSeconds(seconds + 1);
        return null;
    }
}
public sealed record LastFmKeys(string ApiKey, string Secret)
{
    // The key belongs to the build: Source/Secrets/lastfm-api.json, embedded when
    // present and kept out of Git. Without it Last.fm cannot be connected.
    public static LastFmKeys? Embedded { get; } = Load();
    static LastFmKeys? Load()
    {
        try
        {
            using var stream = typeof(LastFmKeys).Assembly.GetManifestResourceStream("Faemyr.LastFmApi");
            if (stream == null)
                return null;
            using var json = JsonDocument.Parse(stream);
            var root = json.RootElement;
            string key = root.GetProperty("apiKey").GetString() ?? "", secret = root.GetProperty("secret").GetString() ?? "";
            return key.Length > 0 && secret.Length > 0 ? new(key, secret) : null;
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { return null; }
    }
}
public sealed class LastFmClient(LastFmKeys keys, HttpClient client) : IScrobbleClient
{
    public const string Root = "https://ws.audioscrobbler.com/2.0/";
    public int BatchSize => 50;
    // Parameters sorted by name (ordinal), each name followed by its value, then
    // the shared secret; MD5 of the UTF-8 bytes. format and callback are not signed.
    public static string Signature(IEnumerable<KeyValuePair<string, string>> parameters, string secret)
    {
        var text = new StringBuilder();
        foreach (var p in parameters.Where(p => p.Key != "format" && p.Key != "callback").OrderBy(p => p.Key, StringComparer.Ordinal))
            text.Append(p.Key).Append(p.Value);
        text.Append(secret);
        return Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(text.ToString()))).ToLowerInvariant();
    }
    public string AuthorizeUrl(string token) => $"https://www.last.fm/api/auth/?api_key={Uri.EscapeDataString(keys.ApiKey)}&token={Uri.EscapeDataString(token)}";
    async Task<JsonElement> Call(string method, Dictionary<string, string> parameters, bool post, CancellationToken ct)
    {
        parameters["method"] = method;
        parameters["api_key"] = keys.ApiKey;
        parameters["api_sig"] = Signature(parameters, keys.Secret);
        parameters["format"] = "json";
        HttpResponseMessage response;
        try
        {
            response = post ? await client.PostAsync(Root, new FormUrlEncodedContent(parameters), ct)
             : await client.GetAsync(Root + "?" + string.Join("&", parameters.Select(p => Uri.EscapeDataString(p.Key) + "=" + Uri.EscapeDataString(p.Value))), ct);
        }
        catch (HttpRequestException ex) { throw new ScrobbleException("Last.fm'e ulaşılamadı.", ScrobbleFailure.Retry, detail: ex.Message); }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested) { throw new ScrobbleException("Last.fm zamanında yanıt vermedi.", ScrobbleFailure.Retry, detail: ex.Message); }
        using (response)
        {
            string body = await response.Content.ReadAsStringAsync(ct);
            JsonElement? root = null;
            try
            { root = JsonDocument.Parse(body).RootElement.Clone(); }
            catch (JsonException) { }
            if (root is { ValueKind: JsonValueKind.Object } r && r.TryGetProperty("error", out var error))
            {
                int code = error.ValueKind == JsonValueKind.Number ? error.GetInt32() : int.TryParse(error.GetString(), out int c) ? c : 0;
                string message = r.TryGetProperty("message", out var m) ? m.GetString() ?? "" : "";
                throw Failure(code, message, ScrobbleHttp.RetryAfter(response));
            }
            if ((int)response.StatusCode == 429 || (int)response.StatusCode >= 500)
                throw new ScrobbleException("Last.fm şu an yanıt vermiyor.", ScrobbleFailure.Retry, ScrobbleHttp.RetryAfter(response), $"HTTP {(int)response.StatusCode}");
            if (!response.IsSuccessStatusCode)
                throw new ScrobbleException("Last.fm isteği reddetti.", ScrobbleFailure.Rejected, detail: $"HTTP {(int)response.StatusCode}");
            return root ?? throw new ScrobbleException("Last.fm'den anlaşılamayan bir yanıt geldi.", ScrobbleFailure.Retry);
        }
    }
    public const int NotAuthorized = 14;
    static ScrobbleException Failure(int code, string message, TimeSpan? retryAfter) => code switch
    {
        9 => new("Last.fm oturumu artık geçerli değil; hesabı yeniden bağlaman gerekiyor.", ScrobbleFailure.Reconnect, detail: message),
        11 or 16 => new("Last.fm geçici olarak kullanılamıyor.", ScrobbleFailure.Retry, retryAfter, message),
        29 => new("Last.fm istek sınırına ulaşıldı; biraz sonra yeniden denenecek.", ScrobbleFailure.Retry, retryAfter ?? TimeSpan.FromMinutes(5), message),
        4 or 10 or 13 or 26 => new("Last.fm bu Faemyr derlemesinin API anahtarını kabul etmedi.", ScrobbleFailure.Configuration, detail: $"{code}: {message}"),
        NotAuthorized => new("Last.fm'de izin henüz verilmedi.", ScrobbleFailure.Retry, detail: message) { Data = { ["code"] = code } },
        15 => new("Last.fm bağlantı isteğinin süresi doldu; yeniden dene.", ScrobbleFailure.Rejected, detail: message),
        6 or 7 => new("Last.fm bu bilgileri kabul etmedi.", ScrobbleFailure.Rejected, detail: $"{code}: {message}"),
        _ => new("Last.fm bir hata bildirdi.", ScrobbleFailure.Retry, retryAfter, $"{code}: {message}")
    };
    public async Task<string> GetToken(CancellationToken ct)
    {
        var root = await Call("auth.getToken", new(), false, ct);
        return root.TryGetProperty("token", out var token) && token.GetString() is { Length: > 0 } t ? t : throw new ScrobbleException("Last.fm'den bağlantı anahtarı alınamadı.", ScrobbleFailure.Retry);
    }
    // Null while the user has not approved the request in the browser yet.
    public async Task<(string User, string Key)?> GetSession(string token, CancellationToken ct)
    {
        try
        {
            var root = await Call("auth.getSession", new() { ["token"] = token }, false, ct);
            var session = root.GetProperty("session");
            return (session.GetProperty("name").GetString() ?? "", session.GetProperty("key").GetString() ?? throw new ScrobbleException("Last.fm oturum anahtarı gelmedi.", ScrobbleFailure.Retry));
        }
        catch (ScrobbleException ex) when (ex.Data["code"] is NotAuthorized) { return null; }
        catch (KeyNotFoundException) { throw new ScrobbleException("Last.fm'den anlaşılamayan bir yanıt geldi.", ScrobbleFailure.Retry); }
    }
    static void Describe(Dictionary<string, string> p, ScrobbleItem item, string suffix, bool withTime)
    {
        p["artist" + suffix] = item.Artist;
        p["track" + suffix] = item.Title;
        if (withTime)
            p["timestamp" + suffix] = item.Started.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (item.Album.Length > 0)
            p["album" + suffix] = item.Album;
        if (item.AlbumArtist.Length > 0)
            p["albumArtist" + suffix] = item.AlbumArtist;
        if (item.Number > 0)
            p["trackNumber" + suffix] = item.Number.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (item.Seconds > 0)
            p["duration" + suffix] = item.Seconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (item.RecordingId != null)
            p["mbid" + suffix] = item.RecordingId;
    }
    public async Task NowPlaying(string session, ScrobbleItem item, CancellationToken ct)
    {
        var p = new Dictionary<string, string> { ["sk"] = session };
        Describe(p, item, "", false);
        await Call("track.updateNowPlaying", p, true, ct);
    }
    public async Task<ScrobbleResult> Submit(string session, IReadOnlyList<ScrobbleItem> items, CancellationToken ct)
    {
        var p = new Dictionary<string, string> { ["sk"] = session };
        for (int i = 0; i < items.Count; i++)
            Describe(p, items[i], $"[{i}]", true);
        var root = await Call("track.scrobble", p, true, ct);
        List<string> accepted = [], dropped = [], later = [];
        JsonElement[] results = [];
        if (root.TryGetProperty("scrobbles", out var scrobbles) && scrobbles.TryGetProperty("scrobble", out var list))
            results = list.ValueKind == JsonValueKind.Array ? list.EnumerateArray().ToArray() : list.ValueKind == JsonValueKind.Object ? [list] : [];
        for (int i = 0; i < items.Count; i++)
        {
            // Without a per-item answer the request as a whole succeeded.
            string code = i < results.Length && results[i].TryGetProperty("ignoredMessage", out var ignored) && ignored.TryGetProperty("code", out var c) ? c.ToString() : "0";
            (code == "0" ? accepted : code == "5" ? later : dropped).Add(items[i].Id);
        }
        return new(accepted, dropped, later);
    }
}
public sealed class ListenBrainzClient(HttpClient client) : IScrobbleClient
{
    public const string Root = "https://api.listenbrainz.org";
    public int BatchSize => 100;
    async Task<JsonElement?> Send(HttpMethod method, string path, string token, JsonNode? body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, Root + path);
        request.Headers.TryAddWithoutValidation("Authorization", "Token " + token);
        if (body != null)
            request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        HttpResponseMessage response;
        try
        { response = await client.SendAsync(request, ct); }
        catch (HttpRequestException ex) { throw new ScrobbleException("ListenBrainz'e ulaşılamadı.", ScrobbleFailure.Retry, detail: ex.Message); }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested) { throw new ScrobbleException("ListenBrainz zamanında yanıt vermedi.", ScrobbleFailure.Retry, detail: ex.Message); }
        using (response)
        {
            string text = await response.Content.ReadAsStringAsync(ct);
            JsonElement? root = null;
            try
            { root = JsonDocument.Parse(text).RootElement.Clone(); }
            catch (JsonException) { }
            string detail = root is { ValueKind: JsonValueKind.Object } r && r.TryGetProperty("error", out var e) ? e.ToString() : $"HTTP {(int)response.StatusCode}";
            int status = (int)response.StatusCode;
            if (status == 401)
                throw new ScrobbleException("ListenBrainz token'ı artık geçerli değil; yeniden bağlaman gerekiyor.", ScrobbleFailure.Reconnect, detail: detail);
            if (status == 429)
                throw new ScrobbleException("ListenBrainz istek sınırına ulaşıldı; biraz sonra yeniden denenecek.", ScrobbleFailure.Retry, ScrobbleHttp.RetryAfter(response) ?? TimeSpan.FromMinutes(1), detail);
            if (status >= 500)
                throw new ScrobbleException("ListenBrainz şu an yanıt vermiyor.", ScrobbleFailure.Retry, ScrobbleHttp.RetryAfter(response), detail);
            if (!response.IsSuccessStatusCode)
                throw new ScrobbleException("ListenBrainz bu bilgileri kabul etmedi.", ScrobbleFailure.Rejected, detail: detail);
            return root;
        }
    }
    // The user name for a valid token; throws Reconnect for an invalid one.
    public async Task<string> Validate(string token, CancellationToken ct)
    {
        var root = await Send(HttpMethod.Get, "/1/validate-token", token, null, ct);
        if (root is { ValueKind: JsonValueKind.Object } r && r.TryGetProperty("valid", out var valid) && valid.ValueKind == JsonValueKind.True && r.TryGetProperty("user_name", out var name) && name.GetString() is { Length: > 0 } user)
            return user;
        throw new ScrobbleException("ListenBrainz bu token'ı tanımadı.", ScrobbleFailure.Reconnect);
    }
    public static JsonObject Listen(ScrobbleItem item, bool withTime)
    {
        var info = new JsonObject { ["media_player"] = "Faemyr", ["media_player_version"] = AppBrand.Version, ["submission_client"] = "Faemyr", ["submission_client_version"] = AppBrand.Version };
        if (item.Seconds > 0)
            info["duration_ms"] = item.Seconds * 1000;
        if (item.Number > 0)
            info["tracknumber"] = item.Number;
        if (item.RecordingId != null)
            info["recording_mbid"] = item.RecordingId;
        if (item.ReleaseId != null)
            info["release_mbid"] = item.ReleaseId;
        if (item.ReleaseTrackId != null)
            info["track_mbid"] = item.ReleaseTrackId;
        if (item.ArtistIds is { Length: > 0 } ids)
            info["artist_mbids"] = new JsonArray(ids.Select(i => (JsonNode?)JsonValue.Create(i)).ToArray());
        var metadata = new JsonObject { ["artist_name"] = item.Artist, ["track_name"] = item.Title };
        if (item.Album.Length > 0)
            metadata["release_name"] = item.Album;
        metadata["additional_info"] = info;
        var listen = new JsonObject();
        if (withTime)
            listen["listened_at"] = item.Started;
        listen["track_metadata"] = metadata;
        return listen;
    }
    public async Task NowPlaying(string token, ScrobbleItem item, CancellationToken ct) =>
     await Send(HttpMethod.Post, "/1/submit-listens", token, new JsonObject { ["listen_type"] = "playing_now", ["payload"] = new JsonArray(Listen(item, false)) }, ct);
    public async Task<ScrobbleResult> Submit(string token, IReadOnlyList<ScrobbleItem> items, CancellationToken ct)
    {
        var body = new JsonObject { ["listen_type"] = items.Count == 1 ? "single" : "import", ["payload"] = new JsonArray(items.Select(i => (JsonNode?)Listen(i, true)).ToArray()) };
        await Send(HttpMethod.Post, "/1/submit-listens", token, body, ct);
        return new(items.Select(i => i.Id).ToList(), [], []);
    }
}
// What is kept on disk: which accounts are connected, with their session key
// or token encrypted for this Windows account (DPAPI). The queue is separate.
public sealed class ScrobbleSettings
{
    public bool NowPlaying { get; set; } = true;
    public string? LastFmUser { get; set; }
    public string? LastFmSession { get; set; }
    public bool LastFmReconnect { get; set; }
    public string? ListenBrainzUser { get; set; }
    public string? ListenBrainzToken { get; set; }
    public bool ListenBrainzReconnect { get; set; }
    static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Faemyr scrobbling");
    public static string Protect(string value) => Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(value), Entropy, DataProtectionScope.CurrentUser));
    // Null when the value cannot be read here (another Windows account or computer).
    public static string? Unprotect(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return null;
        try
        { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(value), Entropy, DataProtectionScope.CurrentUser)); }
        catch (Exception ex) when (ex is CryptographicException or FormatException) { return null; }
    }
}
public sealed record ScrobbleStatus(bool Connected, string? User, bool Reconnect, int Pending, int Sent, int Dropped, DateTimeOffset? LastSent, string? Problem, string? Detail, DateTimeOffset? RetryAt);
public sealed class ScrobbleCenter : IDisposable
{
    sealed class Service(ScrobbleTarget target)
    {
        public ScrobbleTarget Target = target; public IScrobbleClient? Client; public string? Credential; public string? User; public bool Reconnect;
        public int Sent, Dropped, Failures; public DateTimeOffset? LastSent; public string? Problem, Detail; public DateTimeOffset RetryAt;
    }
    internal int Capacity { get; set; } = 10000;
    // Tests replace the network.
    public static Func<HttpMessageHandler>? HandlerFactory { get; set; }
    public string QueuePath { get; }
    public string SettingsPath { get; }
    public LastFmKeys? Keys { get; }
    public event Action? Changed;
    readonly object gate = new(), saving = new(); readonly HttpClient http; readonly Func<DateTimeOffset> clock; readonly bool network;
    readonly List<ScrobbleItem> queue; readonly ScrobbleSettings settings; readonly Service lastFm = new(ScrobbleTarget.LastFm), listenBrainz = new(ScrobbleTarget.ListenBrainz);
    readonly SemaphoreSlim wake = new(0); readonly CancellationTokenSource life = new(); readonly Task? worker; bool disposed; long queueVersion, writtenVersion = -1;
    public ScrobbleCenter(string directory, LastFmKeys? keys, HttpMessageHandler? handler = null, Func<DateTimeOffset>? clock = null, bool? network = null, bool background = true)
    {
        QueuePath = Path.Combine(directory, "scrobble-queue.json");
        SettingsPath = Path.Combine(directory, "scrobble-settings.json");
        Keys = keys;
        this.clock = clock ?? (() => DateTimeOffset.UtcNow);
        handler ??= HandlerFactory?.Invoke();
        this.network = network ?? (handler != null || !AppBrand.Offline("SCROBBLE"));
        http = ScrobbleHttp.Create(handler);
        settings = PlayerJson.Read<ScrobbleSettings>(SettingsPath) ?? new();
        queue = (PlayerJson.Read<List<ScrobbleItem>>(QueuePath) ?? []).Where(i => i != null && i.Pending != ScrobbleTarget.None && i.Artist.Length > 0 && i.Title.Length > 0 && i.Started > 0).ToList();
        if (keys != null && ScrobbleSettings.Unprotect(settings.LastFmSession) is { } session)
        { lastFm.Credential = session; lastFm.User = settings.LastFmUser; lastFm.Reconnect = settings.LastFmReconnect; }
        lastFm.Client = keys == null ? null : new LastFmClient(keys, http);
        if (ScrobbleSettings.Unprotect(settings.ListenBrainzToken) is { } token)
        { listenBrainz.Credential = token; listenBrainz.User = settings.ListenBrainzUser; listenBrainz.Reconnect = settings.ListenBrainzReconnect; }
        listenBrainz.Client = new ListenBrainzClient(http);
        // Listens kept for an account that can no longer be read are of no use.
        foreach (var item in queue)
        { if (lastFm.Credential == null) item.Pending &= ~ScrobbleTarget.LastFm; if (listenBrainz.Credential == null) item.Pending &= ~ScrobbleTarget.ListenBrainz; }
        queue.RemoveAll(i => i.Pending == ScrobbleTarget.None);
        if (this.network && background)
            worker = Task.Run(Run);
    }
    Service Of(ScrobbleTarget target) => target == ScrobbleTarget.LastFm ? lastFm : listenBrainz;
    public ScrobbleTarget Connected { get { lock (gate) return (lastFm.Credential != null ? ScrobbleTarget.LastFm : 0) | (listenBrainz.Credential != null ? ScrobbleTarget.ListenBrainz : 0); } }
    public bool Active => Connected != ScrobbleTarget.None;
    public bool NowPlayingEnabled { get { lock (gate) return settings.NowPlaying; } set { lock (gate) settings.NowPlaying = value; SaveSettings(); } }
    public ScrobbleStatus Status(ScrobbleTarget target)
    {
        lock (gate)
        { var s = Of(target); return new(s.Credential != null, s.User, s.Reconnect, queue.Count(i => i.Pending.HasFlag(target)), s.Sent, s.Dropped, s.LastSent, s.Problem, s.Detail, s.RetryAt > clock() ? s.RetryAt : null); }
    }
    public int Pending { get { lock (gate) return queue.Count; } }
    public void Enqueue(ScrobbleItem item)
    {
        lock (gate)
        {
            item.Pending = (lastFm.Credential != null ? ScrobbleTarget.LastFm : 0) | (listenBrainz.Credential != null ? ScrobbleTarget.ListenBrainz : 0);
            if (item.Pending == ScrobbleTarget.None)
                return;
            queue.Add(item);
            if (queue.Count > Capacity)
                queue.RemoveRange(0, queue.Count - Capacity);
            queueVersion++;
        }
        SaveQueueSoon();
        Changed?.Invoke();
        Wake();
    }
    public void NowPlaying(ScrobbleItem item)
    {
        if (!network)
            return;
        var services = new List<(IScrobbleClient Client, string Credential)>();
        lock (gate)
        {
            if (!settings.NowPlaying)
                return;
            foreach (var s in new[] { lastFm, listenBrainz })
                if (s.Client != null && s.Credential != null && !s.Reconnect && s.RetryAt <= clock())
                    services.Add((s.Client, s.Credential));
        }
        // A missed "now playing" is not worth a retry; it is shown only while the track plays.
        foreach (var (client, credential) in services)
            _ = Task.Run(async () => { try { await client.NowPlaying(credential, item, life.Token); } catch (Exception ex) when (ex is ScrobbleException or OperationCanceledException or IOException) { } });
    }
    public void Wake() { if (wake.CurrentCount == 0) wake.Release(); }
    // "Send now": forget the waiting time after a failure and try at once.
    public void Flush() { lock (gate) { lastFm.RetryAt = listenBrainz.RetryAt = default; lastFm.Failures = listenBrainz.Failures = 0; } Wake(); }
    public async Task<string> ConnectListenBrainz(string token, CancellationToken ct)
    {
        token = token.Trim();
        if (token.Length == 0)
            throw new ScrobbleException("Önce ListenBrainz token'ını yapıştır.", ScrobbleFailure.Rejected);
        if (!network)
            throw new ScrobbleException("Bu çalıştırmada ağ kapalı.", ScrobbleFailure.Configuration);
        string user = await new ListenBrainzClient(http).Validate(token, ct);
        lock (gate)
        { listenBrainz.Credential = token; listenBrainz.User = user; listenBrainz.Reconnect = false; listenBrainz.Problem = listenBrainz.Detail = null; listenBrainz.Failures = 0; listenBrainz.RetryAt = default; settings.ListenBrainzUser = user; settings.ListenBrainzToken = ScrobbleSettings.Protect(token); settings.ListenBrainzReconnect = false; }
        SaveSettings();
        Changed?.Invoke();
        Wake();
        return user;
    }
    // Opens Last.fm's approval page and waits (up to ten minutes) until the user
    // has allowed Faemyr there.
    public async Task<string> ConnectLastFm(Action<string> openBrowser, CancellationToken ct, TimeSpan? poll = null)
    {
        if (Keys == null || lastFm.Client is not LastFmClient client)
            throw new ScrobbleException("Bu Faemyr derlemesinde Last.fm API anahtarı yok.", ScrobbleFailure.Configuration);
        if (!network)
            throw new ScrobbleException("Bu çalıştırmada ağ kapalı.", ScrobbleFailure.Configuration);
        string token = await client.GetToken(ct);
        openBrowser(client.AuthorizeUrl(token));
        var until = DateTimeOffset.UtcNow + TimeSpan.FromMinutes(10);
        while (true)
        {
            await Task.Delay(poll ?? TimeSpan.FromSeconds(3), ct);
            if (await client.GetSession(token, ct) is { } session)
            {
                lock (gate)
                { lastFm.Credential = session.Key; lastFm.User = session.User; lastFm.Reconnect = false; lastFm.Problem = lastFm.Detail = null; lastFm.Failures = 0; lastFm.RetryAt = default; settings.LastFmUser = session.User; settings.LastFmSession = ScrobbleSettings.Protect(session.Key); settings.LastFmReconnect = false; }
                SaveSettings();
                Changed?.Invoke();
                Wake();
                return session.User;
            }
            if (DateTimeOffset.UtcNow > until)
                throw new ScrobbleException("Last.fm'de izin verilmedi; bağlantı isteğinin süresi doldu.", ScrobbleFailure.Rejected);
        }
    }
    // Forgets the account on this computer, with the listens still waiting for it.
    public void Disconnect(ScrobbleTarget target)
    {
        lock (gate)
        {
            var s = Of(target);
            s.Credential = s.User = s.Problem = s.Detail = null;
            s.Reconnect = false;
            s.Failures = 0;
            s.RetryAt = default;
            if (target == ScrobbleTarget.LastFm)
            { settings.LastFmUser = settings.LastFmSession = null; settings.LastFmReconnect = false; }
            else
            { settings.ListenBrainzUser = settings.ListenBrainzToken = null; settings.ListenBrainzReconnect = false; }
            foreach (var item in queue)
                item.Pending &= ~target;
            queue.RemoveAll(i => i.Pending == ScrobbleTarget.None);
            queueVersion++;
        }
        SaveSettings();
        SaveQueue();
        Changed?.Invoke();
    }
    async Task Run()
    {
        var ct = life.Token;
        while (!ct.IsCancellationRequested)
        {
            foreach (var s in new[] { lastFm, listenBrainz })
            {
                try
                { await Send(s, ct); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
                catch (Exception ex) { ErrorLog.Write("Scrobbling", ex); lock (gate) Backoff(s, "Gönderim sırasında beklenmeyen bir hata oluştu.", ex.Message, null); }
            }
            TimeSpan delay;
            lock (gate)
            {
                var now = clock();
                var waits = new[] { lastFm, listenBrainz }.Where(s => s.Credential != null && !s.Reconnect && s.RetryAt > now && queue.Any(i => i.Pending.HasFlag(s.Target))).Select(s => s.RetryAt - now).ToList();
                delay = waits.Count > 0 ? waits.Min() : TimeSpan.FromMinutes(10);
            }
            try
            { await wake.WaitAsync(delay < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : delay, ct); }
            catch (OperationCanceledException) { return; }
        }
    }
    static readonly TimeSpan[] Backoffs = [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15), TimeSpan.FromMinutes(30)];
    void Backoff(Service s, string problem, string? detail, TimeSpan? after)
    {
        s.Problem = problem;
        s.Detail = detail;
        s.RetryAt = clock() + (after ?? Backoffs[Math.Min(s.Failures, Backoffs.Length - 1)]);
        s.Failures++;
    }
    void Fail(Service s, ScrobbleException ex)
    {
        lock (gate)
        {
            switch (ex.Kind)
            {
                case ScrobbleFailure.Reconnect:
                    s.Reconnect = true;
                    s.Problem = ex.Message;
                    s.Detail = ex.Detail;
                    if (s.Target == ScrobbleTarget.LastFm)
                        settings.LastFmReconnect = true;
                    else
                        settings.ListenBrainzReconnect = true;
                    break;
                case ScrobbleFailure.Configuration:
                    Backoff(s, ex.Message, ex.Detail, TimeSpan.FromHours(6));
                    break;
                default:
                    Backoff(s, ex.Message, ex.Detail, ex.RetryAfter);
                    break;
            }
        }
        if (ex.Kind == ScrobbleFailure.Reconnect)
            SaveSettings();
    }
    // Sends what waits for one service, oldest first, in batches. A batch the
    // service refuses as a whole is retried one listen at a time, so one bad
    // listen does not hold back the rest.
    internal async Task Send(ScrobbleTarget target, CancellationToken ct) => await Send(Of(target), ct);
    async Task Send(Service s, CancellationToken ct)
    {
        while (true)
        {
            IScrobbleClient client;
            string credential;
            List<ScrobbleItem> batch;
            lock (gate)
            {
                if (s.Client == null || s.Credential == null || s.Reconnect || s.RetryAt > clock())
                    return;
                client = s.Client;
                credential = s.Credential;
                batch = queue.Where(i => i.Pending.HasFlag(s.Target)).OrderBy(i => i.Started).Take(client.BatchSize).ToList();
            }
            if (batch.Count == 0)
                return;
            ScrobbleResult result;
            try
            { result = await client.Submit(credential, batch, ct); }
            catch (ScrobbleException ex) when (ex.Kind == ScrobbleFailure.Rejected && batch.Count > 1)
            {
                List<string> accepted = [], dropped = [];
                foreach (var item in batch)
                {
                    try
                    { var single = await client.Submit(credential, [item], ct); accepted.AddRange(single.Accepted); dropped.AddRange(single.Dropped); }
                    catch (ScrobbleException one) when (one.Kind == ScrobbleFailure.Rejected) { dropped.Add(item.Id); ErrorLog.Note("Scrobbling", $"{s.Target} refused a listen: {one.Detail}"); }
                    catch (ScrobbleException other) { Apply(s, new(accepted, dropped, [])); Fail(s, other); return; }
                }
                result = new(accepted, dropped, []);
            }
            catch (ScrobbleException ex) when (ex.Kind == ScrobbleFailure.Rejected) { result = new([], [batch[0].Id], []); ErrorLog.Note("Scrobbling", $"{s.Target} refused a listen: {ex.Detail}"); }
            catch (ScrobbleException ex) { Fail(s, ex); Changed?.Invoke(); return; }
            Apply(s, result);
            if (result.Later.Count > 0)
            { lock (gate) Backoff(s, "Günlük gönderim sınırına ulaşıldı; kalan dinlemeler sonra gönderilecek.", null, TimeSpan.FromHours(1)); Changed?.Invoke(); return; }
        }
    }
    void Apply(Service s, ScrobbleResult result)
    {
        lock (gate)
        {
            var done = result.Accepted.Concat(result.Dropped).ToHashSet();
            foreach (var item in queue)
                if (done.Contains(item.Id))
                    item.Pending &= ~s.Target;
            queue.RemoveAll(i => i.Pending == ScrobbleTarget.None);
            queueVersion++;
            s.Sent += result.Accepted.Count;
            s.Dropped += result.Dropped.Count;
            if (result.Accepted.Count > 0)
                s.LastSent = clock();
            if (result.Accepted.Count + result.Dropped.Count > 0)
            { s.Failures = 0; s.Problem = s.Detail = null; }
        }
        SaveQueue();
        Changed?.Invoke();
    }
    void SaveSettings()
    {
        ScrobbleSettings copy;
        lock (gate)
            copy = new() { NowPlaying = settings.NowPlaying, LastFmUser = settings.LastFmUser, LastFmSession = settings.LastFmSession, LastFmReconnect = settings.LastFmReconnect, ListenBrainzUser = settings.ListenBrainzUser, ListenBrainzToken = settings.ListenBrainzToken, ListenBrainzReconnect = settings.ListenBrainzReconnect };
        try
        { lock (saving) PlayerJson.Write(SettingsPath, copy); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ErrorLog.Write("Scrobbling", ex); }
    }
    public void SaveQueue()
    {
        // Saves run in the background; a snapshot older than the last one written is skipped.
        List<ScrobbleItem> copy;
        long version;
        lock (gate)
        { copy = queue.ToList(); version = queueVersion; }
        try
        {
            lock (saving)
            {
                if (version <= writtenVersion)
                    return;
                if (copy.Count == 0)
                { if (File.Exists(QueuePath)) File.Delete(QueuePath); }
                else
                    PlayerJson.Write(QueuePath, copy);
                writtenVersion = version;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ErrorLog.Write("Scrobbling", ex); }
    }
    void SaveQueueSoon() => _ = Task.Run(SaveQueue);
    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        life.Cancel();
        try
        { worker?.Wait(TimeSpan.FromSeconds(1)); }
        catch (AggregateException) { }
        SaveQueue();
        http.Dispose();
    }
}
