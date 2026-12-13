using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
namespace Faemyr;

// Offline: the scrobble rule, Last.fm signing, both services against a fake
// server, the queue (batches, refusals, retries, reconnects, persistence) and
// the settings page. Nothing reaches the real services and no audio device opens.
public static class ScrobblingTests
{
    const string Key = "KEY", Secret = "SECRET", LastFmSession = "SK-SECRET-123", GoodToken = "LB-GOOD-TOKEN";
    sealed record Request(string Method, string Url, string Body, string? Auth, Dictionary<string, string> Form);
    // Answers like Last.fm and ListenBrainz do; individual answers can be forced.
    sealed class FakeServices : HttpMessageHandler
    {
        public readonly List<Request> Requests = []; public bool Down; public int SessionPolls; public int BadSignatures;
        public readonly Queue<Func<HttpResponseMessage>> Forced = new();
        public static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) => new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        static Dictionary<string, string> Form(string text) => text.Split('&', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split('=', 2)).ToDictionary(p => Uri.UnescapeDataString(p[0].Replace('+', ' ')), p => p.Length > 1 ? Uri.UnescapeDataString(p[1].Replace('+', ' ')) : "");
        public Request[] Snapshot() { lock (Requests) return Requests.ToArray(); }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            string body = request.Content == null ? "" : await request.Content.ReadAsStringAsync(ct);
            string url = request.RequestUri!.ToString();
            string? auth = request.Headers.TryGetValues("Authorization", out var values) ? values.First() : null;
            var form = request.RequestUri.Host == "ws.audioscrobbler.com" ? Form(request.Method == HttpMethod.Post ? body : request.RequestUri.Query.TrimStart('?')) : new();
            lock (Requests)
                Requests.Add(new(request.Method.Method, url, body, auth, form));
            if (Down)
                throw new HttpRequestException("No route to host");
            if (Forced.Count > 0)
                return Forced.Dequeue()();
            if (request.RequestUri.Host == "ws.audioscrobbler.com")
            {
                string signature = LastFmClient.Signature(form.Where(p => p.Key != "api_sig"), Secret);
                if (!form.TryGetValue("api_sig", out var sig) || sig != signature || form.GetValueOrDefault("api_key") != Key)
                { BadSignatures++; return Json("{\"error\":13,\"message\":\"Invalid method signature supplied\"}", HttpStatusCode.Forbidden); }
                switch (form["method"])
                {
                    case "auth.getToken":
                        return Json("{\"token\":\"TOK\"}");
                    case "auth.getSession":
                        return ++SessionPolls < 2 ? Json("{\"error\":14,\"message\":\"Unauthorized Token - This token has not been authorized\"}", HttpStatusCode.Forbidden) : Json("{\"session\":{\"name\":\"lastuser\",\"key\":\"" + LastFmSession + "\",\"subscriber\":0}}");
                    case "track.updateNowPlaying":
                        return Json("{\"nowplaying\":{}}");
                    case "track.scrobble":
                        if (form["sk"] != LastFmSession)
                            return Json("{\"error\":9,\"message\":\"Invalid session key - Please re-authenticate\"}", HttpStatusCode.Forbidden);
                        int count = form.Keys.Count(k => k.StartsWith("artist[", StringComparison.Ordinal));
                        if (Enumerable.Range(0, count).Any(i => form[$"artist[{i}]"] == "Bad"))
                            return Json("{\"error\":6,\"message\":\"Invalid parameters\"}", HttpStatusCode.BadRequest);
                        var items = Enumerable.Range(0, count).Select(i => form[$"artist[{i}]"] switch { "TooOld" => "3", "Limit" => "5", _ => "0" }).Select(code => "{\"ignoredMessage\":{\"code\":\"" + code + "\",\"#text\":\"\"}}");
                        return Json("{\"scrobbles\":{\"scrobble\":" + (count == 1 ? items.Single() : "[" + string.Join(",", items) + "]") + ",\"@attr\":{\"accepted\":0,\"ignored\":0}}}");
                }
                return Json("{\"error\":3,\"message\":\"Invalid Method\"}", HttpStatusCode.BadRequest);
            }
            if (url == "https://api.listenbrainz.org/1/validate-token")
                return auth == "Token " + GoodToken ? Json("{\"code\":200,\"message\":\"Token valid.\",\"valid\":true,\"user_name\":\"lbuser\"}") : Json("{\"code\":200,\"message\":\"Token invalid.\",\"valid\":false}");
            if (url == "https://api.listenbrainz.org/1/submit-listens")
            {
                if (auth != "Token " + GoodToken)
                    return Json("{\"code\":401,\"error\":\"Invalid authorization token.\"}", HttpStatusCode.Unauthorized);
                var json = JsonNode.Parse(body)!;
                if (json["payload"]!.AsArray().Any(p => (string?)p!["track_metadata"]!["artist_name"] == "Bad"))
                    return Json("{\"code\":400,\"error\":\"Bad listen\"}", HttpStatusCode.BadRequest);
                return Json("{\"status\":\"ok\"}");
            }
            return Json("{}", HttpStatusCode.NotFound);
        }
    }
    static Track Make(string artist, string title, double seconds = 300, string? albumArtist = null) => new() { Path = $@"D:\Müzik\Secret Folder\{artist} - {title}.flac", Title = title, Artist = artist, AlbumArtist = albumArtist ?? artist, Album = "Album of " + artist, Number = 3, Seconds = seconds };
    static ScrobbleItem Item(string artist, string title, long started) => ScrobbleRule.From(Make(artist, title), DateTimeOffset.FromUnixTimeSeconds(started));
    static async Task Until(Func<bool> ready, int ms = 4000) { for (int i = 0; i < ms / 10; i++) { if (ready()) return; await Task.Delay(10); } }
    static T Field<T>(MainWindow owner, string name) => (T)typeof(MainWindow).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(owner)!;
    static void Set(MainWindow owner, string name, object? value) => typeof(MainWindow).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(owner, value);
    static object? Call(MainWindow owner, string name, params object?[] args) => typeof(MainWindow).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(owner, args);
    static IEnumerable<T> Find<T>(DependencyObject root) where T : DependencyObject
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        { if (child is T match) yield return match; foreach (var nested in Find<T>(child)) yield return nested; }
    }
    public static async Task Run(string directory)
    {
        Directory.CreateDirectory(directory);
        var checks = new List<object>();
        void Check(bool value, string name)
        { checks.Add(new { name, passed = value }); if (!value) throw new Exception(name); }
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Themes.Load();
        MainWindow? window = null;
        var keys = new LastFmKeys(Key, Secret);
        try
        {
            // ---- Rule ---------------------------------------------------------------
            Check(!ScrobbleRule.Eligible(Make("A", "B", 30)) && ScrobbleRule.Eligible(Make("A", "B", 31)) && !ScrobbleRule.Eligible(Make(" ", "B")) && !ScrobbleRule.Eligible(Make("A", "")), "Only tracks longer than 30 seconds with an artist and a title are scrobbled");
            Check(ScrobbleRule.Threshold(31) == 15.5 && ScrobbleRule.Threshold(420) == 210 && ScrobbleRule.Threshold(600) == 240, "Half of the track or four minutes, whichever comes first");
            var session = new ScrobbleSession(Make("A", "B", 100));
            var steps = new[] { session.Update(1), session.Update(2), session.Update(49.9), session.Update(50), session.Update(80) };
            Check(steps[0] == (false, false) && steps[1] == (true, false) && steps[2] == (false, false) && steps[3] == (false, true) && steps[4] == (false, false), "A session reports now playing after 2 s and the scrobble once, at the threshold");
            var tagged = Make("Above & Beyond", "Sun & Moon", 327.6, "Above & Beyond");
            tagged.Fields = [new("FLAC / MUSICBRAINZ_TRACKID", "0B9A5E5D-1111-4222-8333-944455556666"), new("Format / MusicBrainz Album Id", "11111111-2222-3333-4444-555555555555"), new("FLAC / MUSICBRAINZ_ARTISTID", "aaaaaaaa-0000-0000-0000-000000000001; aaaaaaaa-0000-0000-0000-000000000002"), new("FLAC / MUSICBRAINZ_RELEASETRACKID", "not-a-guid")];
            var started = new DateTimeOffset(2026, 12, 5, 10, 0, 0, TimeSpan.Zero);
            var item = ScrobbleRule.From(tagged, started);
            Check(item.Artist == "Above & Beyond" && item.AlbumArtist == "" && item.Seconds == 328 && item.Number == 3 && item.Started == started.ToUnixTimeSeconds(), "Metadata, rounded duration and start time; album artist only when it differs");
            Check(item.RecordingId == "0b9a5e5d-1111-4222-8333-944455556666" && item.ReleaseId == "11111111-2222-3333-4444-555555555555" && item.ArtistIds!.Length == 2 && item.ReleaseTrackId == null, "MusicBrainz ids from Vorbis and ID3-style tags; invalid ids are ignored");
            Check(ScrobbleRule.From(Make("Artist", "Song", 200, "Various Artists"), started).AlbumArtist == "Various Artists", "A different album artist is sent");

            // ---- Last.fm signature ---------------------------------------------------
            Check(LastFmClient.Signature(new Dictionary<string, string> { ["method"] = "auth.getSession", ["token"] = "yyyyyy", ["api_key"] = "xxxxxxxxxx", ["format"] = "json" }, "ilovecher") == "b87d61da3cda91a8b6746c4aef55d6f8", "Signature matches Last.fm's documented example (format not signed)");
            Check(LastFmClient.Signature(new Dictionary<string, string> { ["artist[0]"] = "ABC", ["track[0]"] = "Şarkı", ["timestamp[0]"] = "1700000000", ["album[0]"] = "Çalışma", ["albumArtist[0]"] = "Ünlü Grup", ["api_key"] = "K", ["method"] = "track.scrobble", ["sk"] = "SESS" }, "SECRET") == "a0fd680d7422d0c6b5260b9e2fbadf08", "Signature uses ordinal name order and UTF-8 for Turkish text");

            var now = new DateTimeOffset(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);
            DateTimeOffset Clock() => now;
            string Dir(string name)
            { string d = Path.Combine(directory, name); if (Directory.Exists(d)) Directory.Delete(d, true); Directory.CreateDirectory(d); return d; }

            // ---- Not connected and offline ---------------------------------------------
            var net = new FakeServices();
            using (var idle = new ScrobbleCenter(Dir("idle"), keys, net, Clock, background: false))
            {
                idle.Enqueue(Item("A", "B", 1000));
                idle.NowPlaying(Item("A", "B", 1000));
                await idle.Send(ScrobbleTarget.LastFm, default);
                await idle.Send(ScrobbleTarget.ListenBrainz, default);
                await Task.Delay(100);
                Check(!idle.Active && idle.Pending == 0 && net.Snapshot().Length == 0, "Without a connected account nothing is queued or sent");
            }
            using (var offline = new ScrobbleCenter(Dir("offline"), keys, null, Clock, network: false))
            {
                bool refused = false;
                try
                { await offline.ConnectListenBrainz(GoodToken, default); }
                catch (ScrobbleException ex) { refused = ex.Kind == ScrobbleFailure.Configuration; }
                Check(refused, "With the network off (test runs) no account can be connected");
            }
            using (var keyless = new ScrobbleCenter(Dir("keyless"), null, new FakeServices(), Clock, background: false))
            {
                bool refused = false;
                try
                { await keyless.ConnectLastFm(_ => { }, default, TimeSpan.FromMilliseconds(5)); }
                catch (ScrobbleException ex) { refused = ex.Kind == ScrobbleFailure.Configuration; }
                Check(refused && keyless.Keys == null, "A build without a Last.fm API key cannot connect Last.fm");
            }

            // ---- Connecting ----------------------------------------------------------
            string main = Dir("main");
            net = new FakeServices();
            var center = new ScrobbleCenter(main, keys, net, Clock, background: false);
            bool badToken = false;
            try
            { await center.ConnectListenBrainz("wrong", default); }
            catch (ScrobbleException) { badToken = true; }
            Check(badToken && !center.Status(ScrobbleTarget.ListenBrainz).Connected, "An unknown ListenBrainz token is refused");
            Check(await center.ConnectListenBrainz(" " + GoodToken + " ", default) == "lbuser" && center.Status(ScrobbleTarget.ListenBrainz).User == "lbuser", "A valid token connects ListenBrainz with the user's name");
            string? opened = null;
            string lastUser = await center.ConnectLastFm(url => opened = url, default, TimeSpan.FromMilliseconds(5));
            Check(opened == "https://www.last.fm/api/auth/?api_key=KEY&token=TOK" && lastUser == "lastuser" && net.SessionPolls == 2, "Last.fm opens its approval page and connects once the user allows it");
            Check(net.BadSignatures == 0, "Every Last.fm request carries a valid signature");
            string saved = File.ReadAllText(center.SettingsPath);
            Check(!saved.Contains(GoodToken) && !saved.Contains(LastFmSession) && saved.Contains("lbuser"), "The token and session key are stored encrypted, not as plain text");
            center.Dispose();
            center = new ScrobbleCenter(main, keys, net, Clock, background: false);
            Check(center.Connected == (ScrobbleTarget.LastFm | ScrobbleTarget.ListenBrainz), "Both accounts stay connected after a restart");

            // ---- Batches ---------------------------------------------------------------
            for (int i = 0; i < 120; i++)
                center.Enqueue(Item($"Artist {i}", $"Song {i}", 1_700_000_000 + i * 300));
            Check(center.Pending == 120 && center.Status(ScrobbleTarget.LastFm).Pending == 120 && center.Status(ScrobbleTarget.ListenBrainz).Pending == 120, "A listen waits for every connected account");
            int before = net.Snapshot().Length;
            await center.Send(ScrobbleTarget.LastFm, default);
            var lastRequests = net.Snapshot().Skip(before).ToArray();
            Check(lastRequests.Length == 3 && lastRequests.Select(r => r.Form.Keys.Count(k => k.StartsWith("artist[", StringComparison.Ordinal))).SequenceEqual([50, 50, 20]) && net.BadSignatures == 0, "Last.fm gets signed batches of at most 50");
            Check(lastRequests[0].Form["timestamp[0]"] == "1700000000" && lastRequests[0].Form["album[0]"] == "Album of Artist 0" && lastRequests[0].Form["trackNumber[0]"] == "3" && lastRequests[0].Form["duration[0]"] == "300" && !lastRequests[0].Form.ContainsKey("albumArtist[0]"), "Last.fm receives start time, album, track number and duration");
            Check(center.Status(ScrobbleTarget.LastFm).Pending == 0 && center.Status(ScrobbleTarget.LastFm).Sent == 120 && center.Status(ScrobbleTarget.ListenBrainz).Pending == 120, "Sent listens leave the Last.fm queue only");
            before = net.Snapshot().Length;
            await center.Send(ScrobbleTarget.ListenBrainz, default);
            var lbRequests = net.Snapshot().Skip(before).ToArray();
            var firstBody = JsonNode.Parse(lbRequests[0].Body)!;
            Check(lbRequests.Length == 2 && lbRequests.All(r => r.Auth == "Token " + GoodToken) && (string?)firstBody["listen_type"] == "import" && firstBody["payload"]!.AsArray().Count == 100, "ListenBrainz gets authorised imports of at most 100");
            var listen = firstBody["payload"]![0]!;
            var info = listen["track_metadata"]!["additional_info"]!;
            Check((long)listen["listened_at"]! == 1_700_000_000 && (string?)listen["track_metadata"]!["release_name"] == "Album of Artist 0" && (string?)info["media_player"] == "Faemyr" && (int)info["duration_ms"]! == 300000 && (int)info["tracknumber"]! == 3, "A ListenBrainz listen has its time, release, duration and player");
            Check(center.Pending == 0 && !File.Exists(center.QueuePath), "An empty queue leaves no file behind");
            Check(net.Snapshot().All(r => !r.Body.Contains("Secret Folder") && !r.Body.Contains(".flac") && !r.Url.Contains("Secret")), "No file name or folder is ever sent");

            center.Enqueue(ScrobbleRule.From(tagged, started));
            before = net.Snapshot().Length;
            await center.Send(ScrobbleTarget.ListenBrainz, default);
            await center.Send(ScrobbleTarget.LastFm, default);
            var tagRequests = net.Snapshot().Skip(before).ToArray();
            var single = JsonNode.Parse(tagRequests[0].Body)!;
            var singleInfo = single["payload"]![0]!["track_metadata"]!["additional_info"]!;
            Check((string?)single["listen_type"] == "single" && (string?)singleInfo["recording_mbid"] == "0b9a5e5d-1111-4222-8333-944455556666" && (string?)singleInfo["release_mbid"] == "11111111-2222-3333-4444-555555555555" && singleInfo["artist_mbids"]!.AsArray().Count == 2, "A single listen carries its MusicBrainz ids to ListenBrainz");
            Check(tagRequests[1].Form["mbid[0]"] == "0b9a5e5d-1111-4222-8333-944455556666" && tagRequests[1].Form["artist[0]"] == "Above & Beyond", "Last.fm receives the recording id and the compound artist name whole");

            // ---- Refusals --------------------------------------------------------------
            center.Enqueue(Item("TooOld", "Song", 1_700_100_000));
            center.Enqueue(Item("Fine", "Song", 1_700_100_300));
            center.Enqueue(Item("Limit", "Song", 1_700_100_600));
            await center.Send(ScrobbleTarget.LastFm, default);
            var lastStatus = center.Status(ScrobbleTarget.LastFm);
            Check(lastStatus.Pending == 1 && lastStatus.Dropped == 1 && lastStatus.RetryAt == now + TimeSpan.FromHours(1), "Last.fm: a listen it ignores is dropped, one over the daily limit waits an hour");
            before = net.Snapshot().Length;
            await center.Send(ScrobbleTarget.LastFm, default);
            Check(net.Snapshot().Length == before, "Nothing is sent before the waiting time is over");
            center.Flush();
            await center.Send(ScrobbleTarget.LastFm, default);
            Check(center.Status(ScrobbleTarget.LastFm).Pending == 1, "Send now tries again at once");
            await center.Send(ScrobbleTarget.ListenBrainz, default);
            center.Disconnect(ScrobbleTarget.LastFm);
            center.Dispose();
            // A batch refused as a whole is retried one listen at a time.
            center = new ScrobbleCenter(main, keys, net, Clock, background: false);
            string? reopened = null;
            net.SessionPolls = 0;
            await center.ConnectLastFm(url => reopened = url, default, TimeSpan.FromMilliseconds(5));
            center.Enqueue(Item("Good 1", "Song", 1_700_200_000));
            center.Enqueue(Item("Bad", "Song", 1_700_200_300));
            center.Enqueue(Item("Good 2", "Song", 1_700_200_600));
            await center.Send(ScrobbleTarget.LastFm, default);
            await center.Send(ScrobbleTarget.ListenBrainz, default);
            var afterSplit = (Last: center.Status(ScrobbleTarget.LastFm), Listen: center.Status(ScrobbleTarget.ListenBrainz));
            Check(afterSplit.Last.Pending == 0 && afterSplit.Last.Sent == 2 && afterSplit.Last.Dropped == 1 && afterSplit.Listen.Pending == 0 && afterSplit.Listen.Dropped >= 1, "One refused listen does not hold back the rest of its batch on either service");

            // ---- Temporary failures -----------------------------------------------------
            center.Enqueue(Item("Later", "Song", 1_700_300_000));
            net.Down = true;
            await center.Send(ScrobbleTarget.LastFm, default);
            var down = center.Status(ScrobbleTarget.LastFm);
            Check(down.Pending == 1 && down.RetryAt == now + TimeSpan.FromMinutes(1) && down.Problem != null, "Offline: the listen waits and is retried after a minute");
            now += TimeSpan.FromSeconds(61);
            net.Down = false;
            net.Forced.Enqueue(() => FakeServices.Json("{\"error\":16,\"message\":\"Temporary error\"}", HttpStatusCode.ServiceUnavailable));
            await center.Send(ScrobbleTarget.LastFm, default);
            Check(center.Status(ScrobbleTarget.LastFm).RetryAt == now + TimeSpan.FromMinutes(2), "Repeated failures wait longer");
            now += TimeSpan.FromMinutes(3);
            await center.Send(ScrobbleTarget.LastFm, default);
            Check(center.Status(ScrobbleTarget.LastFm).Pending == 0 && center.Status(ScrobbleTarget.LastFm).Problem == null, "Once the service answers, waiting listens are sent and the problem clears");
            net.Forced.Enqueue(() => { var r = FakeServices.Json("{\"code\":429,\"error\":\"Too many requests\"}", (HttpStatusCode)429); r.Headers.Add("X-RateLimit-Reset-In", "7"); return r; });
            await center.Send(ScrobbleTarget.ListenBrainz, default);
            Check(center.Status(ScrobbleTarget.ListenBrainz).RetryAt == now + TimeSpan.FromSeconds(8), "ListenBrainz's rate limit is respected");
            now += TimeSpan.FromSeconds(9);
            await center.Send(ScrobbleTarget.ListenBrainz, default);
            Check(center.Status(ScrobbleTarget.ListenBrainz).Pending == 0, "After the rate limit the listen is sent");

            // ---- Revoked access -------------------------------------------------------
            center.Enqueue(Item("Kept", "Song", 1_700_400_000));
            net.Forced.Enqueue(() => FakeServices.Json("{\"error\":9,\"message\":\"Invalid session key - Please re-authenticate\"}", HttpStatusCode.Forbidden));
            await center.Send(ScrobbleTarget.LastFm, default);
            var revoked = center.Status(ScrobbleTarget.LastFm);
            before = net.Snapshot().Length;
            center.Flush();
            await center.Send(ScrobbleTarget.LastFm, default);
            Check(revoked.Reconnect && revoked.Pending == 1 && net.Snapshot().Length == before, "A revoked Last.fm session keeps its listens and stops sending until reconnected");
            Check(File.ReadAllText(center.SettingsPath).Contains("\"LastFmReconnect\":true"), "The need to reconnect is remembered");
            net.SessionPolls = 0;
            await center.ConnectLastFm(_ => { }, default, TimeSpan.FromMilliseconds(5));
            await center.Send(ScrobbleTarget.LastFm, default);
            Check(!center.Status(ScrobbleTarget.LastFm).Reconnect && center.Status(ScrobbleTarget.LastFm).Pending == 0, "After reconnecting, the kept listens are sent");
            net.Forced.Enqueue(() => FakeServices.Json("{\"code\":401,\"error\":\"Invalid authorization token.\"}", HttpStatusCode.Unauthorized));
            await center.Send(ScrobbleTarget.ListenBrainz, default);
            Check(center.Status(ScrobbleTarget.ListenBrainz).Reconnect && center.Status(ScrobbleTarget.ListenBrainz).Pending == 1, "A revoked ListenBrainz token keeps its listens");
            await center.ConnectListenBrainz(GoodToken, default);
            await center.Send(ScrobbleTarget.ListenBrainz, default);
            Check(center.Status(ScrobbleTarget.ListenBrainz).Pending == 0, "A new token sends them");

            // ---- Now playing ------------------------------------------------------------
            before = net.Snapshot().Length;
            center.NowPlaying(Item("Now", "Playing", 1_700_500_000));
            await Until(() => net.Snapshot().Length >= before + 2);
            var nowRequests = net.Snapshot().Skip(before).ToArray();
            var lastNow = nowRequests.FirstOrDefault(r => r.Form.GetValueOrDefault("method") == "track.updateNowPlaying");
            var lbNow = nowRequests.FirstOrDefault(r => r.Url.EndsWith("submit-listens"));
            Check(lastNow != null && !lastNow.Form.ContainsKey("timestamp") && lbNow != null && (string?)JsonNode.Parse(lbNow.Body)!["listen_type"] == "playing_now" && JsonNode.Parse(lbNow.Body)!["payload"]![0]!["listened_at"] == null, "Now playing goes to both services without a time");
            Check(center.Pending == 0, "Now playing never enters the queue");
            center.NowPlayingEnabled = false;
            before = net.Snapshot().Length;
            center.NowPlaying(Item("Now", "Playing", 1_700_500_000));
            await Task.Delay(200);
            Check(net.Snapshot().Length == before && File.ReadAllText(center.SettingsPath).Contains("\"NowPlaying\":false"), "Now playing can be turned off");

            // ---- Persistence and disconnecting --------------------------------------------
            net.Down = true;
            center.Enqueue(Item("Saved", "One", 1_700_600_000));
            center.Enqueue(Item("Saved", "Two", 1_700_600_300));
            center.Dispose();
            center = new ScrobbleCenter(main, keys, net, Clock, background: false);
            Check(center.Status(ScrobbleTarget.LastFm).Pending == 2 && center.Status(ScrobbleTarget.ListenBrainz).Pending == 2, "Waiting listens survive a restart");
            center.Disconnect(ScrobbleTarget.LastFm);
            Check(!center.Status(ScrobbleTarget.LastFm).Connected && center.Status(ScrobbleTarget.LastFm).Pending == 0 && center.Status(ScrobbleTarget.ListenBrainz).Pending == 2, "Disconnecting Last.fm drops only its waiting listens");
            center.Disconnect(ScrobbleTarget.ListenBrainz);
            Check(!center.Active && !File.Exists(center.QueuePath) && !File.ReadAllText(center.SettingsPath).Contains("lbuser"), "Disconnecting both forgets the accounts and empties the queue");
            center.Dispose();
            string broken = Dir("broken");
            File.WriteAllText(Path.Combine(broken, "scrobble-queue.json"), "[{\"Artist\":\"Half");
            File.WriteAllText(Path.Combine(broken, "scrobble-settings.json"), "{\"ListenBrainzUser\":\"x\",\"ListenBrainzToken\":\"bm90LWVuY3J5cHRlZA==\"}");
            using (var damaged = new ScrobbleCenter(broken, keys, net, Clock, background: false))
                Check(damaged.Pending == 0 && !damaged.Active, "A damaged queue or an unreadable token is ignored without an error");
            using (var small = new ScrobbleCenter(Dir("capacity"), keys, new FakeServices(), Clock, background: false) { Capacity = 5 })
            {
                await small.ConnectListenBrainz(GoodToken, default);
                for (int i = 0; i < 8; i++)
                    small.Enqueue(Item("Cap", $"Song {i}", 1_700_700_000 + i));
                Check(small.Pending == 5, "The queue is bounded; the oldest listens give way");
            }

            // ---- Background sending ---------------------------------------------------------
            var live = new FakeServices();
            using (var background = new ScrobbleCenter(Dir("background"), keys, live, null))
            {
                await background.ConnectListenBrainz(GoodToken, default);
                background.Enqueue(Item("Live", "Song", DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
                await Until(() => background.Pending == 0);
                Check(background.Pending == 0 && live.Snapshot().Any(r => r.Url.EndsWith("submit-listens")), "The background sender sends a new listen by itself");
            }

            // ---- Window ---------------------------------------------------------------------
            Environment.SetEnvironmentVariable("FAEMYR_ARTIST_PHOTOS_OFFLINE", "1");
            window = new MainWindow { Opacity = 0, ShowInTaskbar = false, Width = 1400, Height = 900 };
            window.Show();
            await Until(() => Field<bool>(window, "libraryReady") && Field<bool>(window, "sessionReady"), 10000);
            var own = Field<ScrobbleCenter?>(window, "scrobbler");
            Check(own != null && !own.Active, "The window starts with no account connected");
            own!.Dispose();
            var ui = new FakeServices();
            var windowCenter = new ScrobbleCenter(Paths.Data, keys, ui, null, background: false);
            Call(window, "AttachScrobbler", windowCenter);
            Call(window, "OpenSettings", "scrobbling");
            var dialog = Field<Window>(window, "settingsWindow");
            dialog.UpdateLayout();
            var texts = Find<TextBlock>(dialog).Select(t => t.Text).ToList();
            Check(Find<Button>(dialog).Any(b => AutomationProperties.GetAutomationId(b) == "SettingsNav_accounts" && AutomationProperties.GetName(b) == "Hesaplar") && texts.Contains("Scrobbling"), "Settings has an Accounts section with Scrobbling");
            Check(texts.Contains("Ne gönderilir") && texts.Any(t => t.Contains("Dosya adları, klasörler")) && texts.Any(t => t == "Bağlı değil."), "The page says what is sent and that nothing is connected");
            var tokenBox = Find<PasswordBox>(dialog).Single();
            tokenBox.Password = GoodToken;
            Find<Button>(dialog).Single(b => AutomationProperties.GetAutomationId(b) == "ScrobbleListenBrainzConnect").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => windowCenter.Status(ScrobbleTarget.ListenBrainz).Connected);
            dialog.UpdateLayout();
            await Task.Delay(50);
            Check(windowCenter.Status(ScrobbleTarget.ListenBrainz).User == "lbuser" && tokenBox.Password.Length == 0 && Find<TextBlock>(dialog).Any(t => t.Text.StartsWith("Bağlı: lbuser")), "Connecting ListenBrainz from the page shows the account and clears the token box");
            // Playback hook: now playing after 2 s, the scrobble at the threshold.
            var played = Make("Hook", "Track", 100);
            played.Path = Path.Combine(directory, "hook.flac");
            Set(window, "listeningTrack", played);
            Set(window, "listenStarted", now);
            Set(window, "scrobbleSession", null);
            foreach (double heard in new[] { 1.0, 2.5, 30, 50, 70 })
            { Set(window, "listened", heard); Call(window, "UpdateScrobble"); }
            await Until(() => ui.Snapshot().Any(r => r.Body.Contains("playing_now")));
            Check(ui.Snapshot().Count(r => r.Body.Contains("playing_now")) == 1 && windowCenter.Pending == 1, "Playback reports now playing once and queues one scrobble at half the track");
            await windowCenter.Send(ScrobbleTarget.ListenBrainz, default);
            await Until(() => Find<TextBlock>(dialog).Any(t => t.Text.Contains("bu oturumda 1 dinleme gönderildi")));
            Check(Find<TextBlock>(dialog).Any(t => t.Text.Contains("bu oturumda 1 dinleme gönderildi")), "The page shows what was sent");
            dialog.Close();
            L.Apply("en");
            Call(window, "OpenSettings", "scrobbling");
            dialog = Field<Window>(window, "settingsWindow");
            dialog.UpdateLayout();
            texts = Find<TextBlock>(dialog).Select(t => t.Text).ToList();
            Check(texts.Contains("What is sent") && texts.Any(t => t.StartsWith("Connected: lbuser")) && Find<Button>(dialog).Any(b => b.Content as string == "Find the token on ListenBrainz"), "The page is translated into English");
            Check(texts.Any(t => t.Contains(LastFmKeys.Embedded == null ? "This Faemyr build has no Last.fm API key" : "Connect Last.fm account") || Find<Button>(dialog).Any(b => b.Content as string == "Connect Last.fm account")), "The Last.fm part matches whether this build has an API key");
            dialog.Close();
            L.Apply("tr");
            checks.Add(new { name = "Last.fm API key embedded in this build", passed = true, embedded = LastFmKeys.Embedded != null });
        }
        finally { window?.Close(); L.Apply("tr"); File.WriteAllText(Path.Combine(directory, "scrobbling-results.json"), JsonSerializer.Serialize(checks, new JsonSerializerOptions { WriteIndented = true })); }
    }
}
