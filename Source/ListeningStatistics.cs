using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
namespace Faemyr;

// One listening session of one track: when it started, how long it was heard
// and whether it counted as a play. Title and artists are kept so a yearly
// summary survives tracks that later leave the library.
public sealed class PlayEvent
{
    [JsonPropertyName("t")] public long Time { get; set; }
    [JsonPropertyName("p")] public string Path { get; set; } = "";
    [JsonPropertyName("s")] public double Seconds { get; set; }
    [JsonPropertyName("c")] public bool Counted { get; set; }
    [JsonPropertyName("ti")] public string Title { get; set; } = "";
    [JsonPropertyName("ar")] public string Artist { get; set; } = "";
    [JsonPropertyName("aa")] public string AlbumArtist { get; set; } = "";
    [JsonPropertyName("al")] public string Album { get; set; } = "";
    [JsonIgnore] public DateTimeOffset Started => DateTimeOffset.FromUnixTimeSeconds(Time);
    public static PlayEvent From(Track track, DateTimeOffset started, double seconds, bool counted) => new() { Time = started.ToUnixTimeSeconds(), Path = track.Path, Seconds = Math.Round(Math.Max(0, seconds), 1), Counted = counted, Title = track.Title, Artist = track.Artist, AlbumArtist = track.AlbumArtist, Album = track.Album };
}

// Append-only, local only. The file is read only when statistics are shown;
// recording just appends new lines, so a long history costs nothing at startup.
public sealed class PlayLog
{
    readonly string path; List<PlayEvent>? events; readonly List<PlayEvent> pending = []; bool readFailed;
    public PlayLog(string directory) { path = System.IO.Path.Combine(directory, "listening-log.jsonl"); }
    public string FilePath => path;
    public IReadOnlyList<PlayEvent> Events { get { Load(); return events!; } }
    public int PendingCount => pending.Count;
    void Load()
    {
        if (events != null)
            return;
        var list = new List<PlayEvent>();
        try
        { if (File.Exists(path)) foreach (string line in File.ReadLines(path)) if (Parse(line) is { } e) list.Add(e); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { readFailed = true; }
        list.AddRange(pending);
        events = list;
    }
    // A damaged line (for example cut off by a power loss) is skipped, never fatal.
    internal static PlayEvent? Parse(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
            return null;
        try
        { var e = JsonSerializer.Deserialize<PlayEvent>(line); return e is { Time: > 0 } && !string.IsNullOrEmpty(e.Path) && double.IsFinite(e.Seconds) && e.Seconds >= 0 ? e : null; }
        catch (JsonException) { return null; }
    }
    public void Add(PlayEvent e) { pending.Add(e); events?.Add(e); }
    public void Save()
    {
        if (pending.Count == 0)
            return;
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        var text = new StringBuilder();
        foreach (var e in pending)
            text.Append(JsonSerializer.Serialize(e)).Append('\n');
        using (var stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read))
        {
            // Start on a fresh line if an earlier write was cut off, so that line stays isolated.
            if (stream.Length > 0)
            { stream.Seek(-1, SeekOrigin.End); if (stream.ReadByte() != '\n') text.Insert(0, '\n'); }
            stream.Seek(0, SeekOrigin.End);
            stream.Write(new UTF8Encoding(false).GetBytes(text.ToString()));
        }
        pending.Clear();
    }
    // Relinked files keep their history. An unreadable log is never rewritten.
    public void Relocate(IReadOnlyDictionary<string, string> mapping)
    {
        Load();
        if (readFailed || mapping.Count == 0)
            return;
        var moves = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in mapping)
            moves[pair.Key] = pair.Value;
        bool changed = false;
        foreach (var e in events!)
            if (moves.TryGetValue(e.Path, out var target))
            { e.Path = target; changed = true; }
        if (!changed)
            return;
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        { File.WriteAllText(temporary, string.Concat(events.Select(e => JsonSerializer.Serialize(e) + "\n")), new UTF8Encoding(false)); File.Move(temporary, path, true); pending.Clear(); }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}

public enum StatsRange { AllTime, Year, Last30Days }
public sealed record StatsPeriod(StatsRange Range, int Year = 0)
{
    public string Label => Range switch { StatsRange.AllTime => L.T("Tüm zamanlar"), StatsRange.Last30Days => L.T("Son 30 gün"), _ => Year.ToString(CultureInfo.InvariantCulture) };
}
public sealed record RankedTrack(Track? Track, string Path, string Title, string Artist, string AlbumKey, int Plays, double Seconds);
public sealed record RankedAlbum(string Key, string Title, string Artist, Track? Sample, int Plays, double Seconds, bool InLibrary);
public sealed record RankedArtist(string Name, Track? Sample, int Plays, double Seconds, bool InLibrary);
public sealed class ListeningSummary
{
    public StatsPeriod Period { get; init; } = new(StatsRange.AllTime);
    public double Seconds { get; init; }
    public int Plays { get; init; }
    public int Tracks { get; init; }
    public int Albums { get; init; }
    public int Artists { get; init; }
    public List<RankedTrack> TopTracks { get; init; } = []; public List<RankedAlbum> TopAlbums { get; init; } = []; public List<RankedArtist> TopArtists { get; init; } = [];
    // Listening seconds per month of the selected year; null for other periods.
    public double[]? Months { get; init; }
    public DateTimeOffset? LogStarted { get; init; }
    public bool Empty => Plays == 0 && Seconds < 1;
}
public static class ListeningStatistics
{
    sealed record Part(string Path, string Title, string Artist, string AlbumArtist, string Album, string AlbumKey, Track? Track, int Plays, double Seconds);
    public static IReadOnlyList<int> Years(IEnumerable<PlayEvent> log, DateTimeOffset now) => log.Select(e => e.Started.ToLocalTime().Year).Append(now.ToLocalTime().Year).Distinct().OrderByDescending(y => y).ToList();
    public static ListeningSummary Compute(IReadOnlyList<Track> library, IReadOnlyDictionary<string, ListeningStats> totals, IReadOnlyList<PlayEvent> log, StatsPeriod period, DateTimeOffset now, int top = 10)
    {
        var byPath = new Dictionary<string, Track>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in library)
            byPath.TryAdd(t.Path, t);
        var parts = new List<Part>();
        double[]? months = null;
        if (period.Range == StatsRange.AllTime)
        {
            // All-time figures come from the per-track totals, which predate the play log.
            foreach (var t in library)
                if (totals.TryGetValue(t.Path, out var s) && (s.PlayCount > 0 || s.Seconds >= 1))
                    parts.Add(new(t.Path, t.Title, t.Artist, t.AlbumArtist, t.Album, t.AlbumKey, t, s.PlayCount, s.Seconds));
        }
        else
        {
            var local = now.ToLocalTime();
            DateTimeOffset from, to;
            if (period.Range == StatsRange.Year)
            { var start = new DateTime(period.Year, 1, 1, 0, 0, 0, DateTimeKind.Local); from = new DateTimeOffset(start); to = new DateTimeOffset(start.AddYears(1)); months = new double[12]; }
            else
            { from = local.AddDays(-30); to = local.AddMinutes(1); }
            foreach (var group in log.Where(e => e.Started >= from && e.Started < to).GroupBy(e => e.Path, StringComparer.OrdinalIgnoreCase))
            {
                var last = group.MaxBy(e => e.Time)!;
                byPath.TryGetValue(group.Key, out var t);
                string albumArtist = t?.AlbumArtist ?? last.AlbumArtist, album = t?.Album ?? last.Album;
                parts.Add(new(group.Key, t?.Title ?? last.Title, t?.Artist ?? last.Artist, albumArtist, album, t?.AlbumKey ?? albumArtist + "\u001f" + album, t, group.Count(e => e.Counted), group.Sum(e => e.Seconds)));
                if (months != null)
                    foreach (var e in group)
                        months[e.Started.ToLocalTime().Month - 1] += e.Seconds;
            }
        }
        var played = parts.Where(p => p.Plays > 0).ToList();
        var comparer = StringComparer.CurrentCultureIgnoreCase;
        var tracks = parts.OrderByDescending(p => p.Plays).ThenByDescending(p => p.Seconds).ThenBy(p => p.Title, comparer).Take(top).Select(p => new RankedTrack(p.Track, p.Path, p.Title, p.Artist, p.AlbumKey, p.Plays, p.Seconds)).ToList();
        var albums = parts.Where(p => p.Album.Length > 0).GroupBy(p => p.AlbumKey, StringComparer.Ordinal)
         .Select(g => { var sample = g.Select(p => p.Track).FirstOrDefault(t => t != null); var first = g.First(); return new RankedAlbum(g.Key, first.Album + (sample?.EditionLabel.Length > 0 ? " · " + sample.EditionLabel : ""), first.AlbumArtist.Length > 0 ? first.AlbumArtist : first.Artist, sample, g.Sum(p => p.Plays), g.Sum(p => p.Seconds), sample != null); })
         .OrderByDescending(a => a.Plays).ThenByDescending(a => a.Seconds).ThenBy(a => a.Title, comparer).ToList();
        // Guest credits count toward the recording artists only, like artist profiles.
        var artistTotals = new Dictionary<string, (int Plays, double Seconds, Track? Sample)>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in parts)
            foreach (string name in ArtistNames(p))
            { artistTotals.TryGetValue(name, out var a); artistTotals[name] = (a.Plays + p.Plays, a.Seconds + p.Seconds, a.Sample ?? p.Track); }
        var profiles = ArtistCatalog.ProfileNames(library);
        var artists = artistTotals.Select(a => new RankedArtist(profiles.TryGetValue(a.Key, out var profile) ? profile : a.Key, a.Value.Sample, a.Value.Plays, a.Value.Seconds, profiles.Contains(a.Key)))
         .OrderByDescending(a => a.Plays).ThenByDescending(a => a.Seconds).ThenBy(a => a.Name, comparer).ToList();
        return new()
        {
            Period = period,
            Seconds = parts.Sum(p => p.Seconds),
            Plays = parts.Sum(p => p.Plays),
            Tracks = played.Count,
            Albums = played.Where(p => p.Album.Length > 0).Select(p => p.AlbumKey).Distinct(StringComparer.Ordinal).Count(),
            Artists = played.SelectMany(ArtistNames).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
            TopTracks = tracks,
            TopAlbums = albums.Take(top).ToList(),
            TopArtists = artists.Take(top).ToList(),
            Months = months,
            LogStarted = log.Count > 0 ? log.Min(e => e.Started) : null
        };
    }
    static IEnumerable<string> ArtistNames(Part p)
    {
        var track = p.Track ?? new Track { Artist = p.Artist.Length > 0 ? p.Artist : p.AlbumArtist };
        return ArtistCatalog.Names(track).Where(n => n.Length > 0);
    }
}
