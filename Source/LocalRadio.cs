using System.IO;
namespace Faemyr;

// Local radio: continuous playback of tracks that resemble the playing one,
// chosen only from the library. Nothing is sent anywhere.
public sealed record RadioListening(int Plays, DateTimeOffset? LastPlayed);
public static class LocalRadio
{
    public sealed class Profile
    {
        public string Path = ""; public string[] Genres = []; public int Year; public string[] Artists = []; public string AlbumArtist = ""; public string AlbumKey = ""; public string Identity = "";
    }
    static readonly char[] GenreSeparators = [';', '/', ',', '|', '\0', '\\'];
    public static string[] Genres(Track t) => t.Fields.Where(f => f.Key[(f.Key.LastIndexOf('/') + 1)..].Trim().Equals("GENRE", StringComparison.OrdinalIgnoreCase))
     .SelectMany(f => f.Value.Split(GenreSeparators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).Select(g => SearchText.Fold(g).Trim()).Where(g => g.Length > 0).Distinct().ToArray();
    public static Profile Describe(Track t)
    {
        var artists = ArtistCatalog.Names(t).Select(SearchText.Fold).ToArray();
        return new() { Path = t.Path, Genres = Genres(t), Year = TrackQuery.Year(t), Artists = artists, AlbumArtist = SearchText.Fold(t.AlbumArtist), AlbumKey = t.AlbumKey, Identity = SearchText.Fold(t.Title.Trim()) + "\u001f" + (artists.FirstOrDefault() ?? "") };
    }
    // How much a candidate resembles an anchor: shared genre, close release year, same artist.
    public static double Similarity(Profile anchor, Profile candidate)
    {
        double score = 0;
        if (anchor.Genres.Length > 0 && candidate.Genres.Length > 0)
        {
            int shared = candidate.Genres.Count(g => anchor.Genres.Contains(g));
            score += shared > 0 ? 3.0 * shared / Math.Min(anchor.Genres.Length, candidate.Genres.Length) : -1.5;
        }
        if (anchor.Year > 0 && candidate.Year > 0)
        {
            int gap = Math.Abs(anchor.Year - candidate.Year);
            score += gap <= 2 ? 2 : gap <= 5 ? 1.4 : gap <= 10 ? .7 : gap <= 20 ? 0 : -.7;
        }
        if (candidate.Artists.Any(a => anchor.Artists.Contains(a)))
            score += 2.2;
        else if (anchor.AlbumArtist.Length > 0 && anchor.AlbumArtist == candidate.AlbumArtist)
            score += 1;
        return score;
    }
    // Listening history: often played, favorite and well rated tracks rise;
    // tracks rated one or two stars sink, and a track heard in the last three
    // hours is held back.
    public static double Affinity(Track t, RadioListening? listening, double artistPlays, DateTimeOffset now)
    {
        double score = 0;
        int plays = listening?.Plays ?? 0;
        score += plays == 0 ? .4 : Math.Min(2, .6 * Math.Log2(1 + plays));
        if (t.IsFavorite)
            score += 1;
        score += t.Rating switch { 1 => -4, 2 => -1, 4 => .6, 5 => 1.2, _ => 0 };
        // Heard in the last three hours: kept out unless nothing else is left.
        if (listening?.LastPlayed is { } last && now - last < TimeSpan.FromHours(3))
            score -= 6;
        score += Math.Min(1.2, .3 * Math.Log2(1 + artistPlays));
        return score;
    }
    // Picks count tracks. The current track carries most weight; the radio's
    // first track keeps it from drifting away. Within the batch and the recent
    // history, an artist does not repeat within three tracks, and an album heard
    // in the last eight tracks is held back.
    public static List<Track> Pick(IReadOnlyList<Track> library, Track current, Track origin, IReadOnlyList<Track> recent, IReadOnlySet<string> exclude, IReadOnlyDictionary<string, RadioListening> history, int count, Random random, DateTimeOffset now, Func<Track, bool>? available = null)
    {
        available ??= t => File.Exists(t.AudioPath);
        var currentProfile = Describe(current);
        var originProfile = ReferenceEquals(current, origin) || current.Path.Equals(origin.Path, StringComparison.OrdinalIgnoreCase) ? null : Describe(origin);
        var recentProfiles = recent.Select(Describe).ToList();
        var heard = recentProfiles.Select(p => p.Identity).Append(currentProfile.Identity).ToHashSet();
        var artistPlays = new Dictionary<string, double>();
        foreach (var t in library)
            if (history.TryGetValue(t.Path, out var h) && h.Plays > 0)
                foreach (string a in ArtistCatalog.Names(t).Select(SearchText.Fold))
                    artistPlays[a] = artistPlays.GetValueOrDefault(a) + h.Plays;
        var scored = new List<(Track Track, Profile Profile, double Score)>();
        foreach (var t in library)
        {
            if (t.Path.Equals(current.Path, StringComparison.OrdinalIgnoreCase) || exclude.Contains(t.Path) || t.Seconds <= 0)
                continue;
            var p = Describe(t);
            if (heard.Contains(p.Identity))
                continue;
            double similarity = originProfile == null ? Similarity(currentProfile, p) : .65 * Similarity(currentProfile, p) + .35 * Similarity(originProfile, p);
            history.TryGetValue(t.Path, out var listening);
            double affinity = Affinity(t, listening, p.Artists.Select(a => artistPlays.GetValueOrDefault(a)).DefaultIfEmpty(0).Max(), now);
            scored.Add((t, p, similarity * 1.5 + affinity));
        }
        scored.Sort((a, b) => b.Score.CompareTo(a.Score));
        var sequence = recentProfiles.Append(currentProfile).ToList();
        var chosen = new List<Track>();
        var used = new HashSet<string>(heard);
        while (chosen.Count < count && scored.Count > 0)
        {
            (Track Track, Profile Profile, double Score)? pick = null;
            // An album heard in the last eight tracks only loses points, so a small
            // genre is not abandoned; the artist rule is relaxed only when nothing else is left.
            var lastAlbums = sequence.TakeLast(8).Select(p => p.AlbumKey).ToHashSet();
            foreach (int artistGap in new[] { 3, 1, 0 })
            {
                var lastArtists = sequence.TakeLast(artistGap).SelectMany(p => p.Artists).ToHashSet();
                var pool = scored.Where(c => !used.Contains(c.Profile.Identity) && !c.Profile.Artists.Any(lastArtists.Contains)).Take(60)
                 .Select(c => (Candidate: c, Score: c.Score - (lastAlbums.Contains(c.Profile.AlbumKey) ? 3 : 0))).OrderByDescending(c => c.Score).Take(30).ToList();
                if (pool.Count == 0)
                    continue;
                double best = pool[0].Score, total = 0;
                var weights = pool.Select(c => { double w = Math.Exp(c.Score - best); total += w; return w; }).ToArray();
                double roll = random.NextDouble() * total;
                int index = 0;
                while (index < weights.Length - 1 && (roll -= weights[index]) > 0)
                    index++;
                pick = pool[index].Candidate;
                break;
            }
            if (pick is not { } found)
                break;
            scored.Remove(found);
            used.Add(found.Profile.Identity);
            if (!available(found.Track))
                continue;
            chosen.Add(found.Track);
            sequence.Add(found.Profile);
        }
        return chosen;
    }
}
