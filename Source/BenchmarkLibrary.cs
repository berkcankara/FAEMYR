using System.IO;
using System.Text.Json;
namespace Faemyr;
// Creates a synthetic library in the isolated data folder for --startup-benchmark:
// placeholder files (never decoded) and database rows shaped like a real
// collection, including stored FFprobe output and repeated tags.
public static class BenchmarkLibrary
{
    public static async Task Seed(string directory, int count)
    {
        Directory.CreateDirectory(directory);
        string music = Path.Combine(directory, "music");
        var tracks = new List<Track>(count);
        var random = new Random(42);
        string[] codecs = ["flac", "flac", "flac", "alac", "wavpack", "pcm_s24le", "mp3", "aac"];
        int[] rates = [44100, 44100, 48000, 88200, 96000, 192000];
        string probe = JsonSerializer.Serialize(new { format = new { format_name = "flac", duration = "241.5", bit_rate = "1012345", tags = new { encoder = "reference libFLAC 1.4.3" } }, streams = new[] { new { codec_name = "flac", sample_rate = "96000", channels = 2, bits_per_raw_sample = "24", channel_layout = "stereo", padding = new string('x', 900) } } });
        for (int i = 0; i < count; i++)
        {
            int album = i / 10, artist = album / 2;
            string folder = Path.Combine(music, $"Artist {artist:D5}", $"Album {album:D5}");
            if (i % 10 == 0)
                Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, $"{i % 10 + 1:D2} Track {i:D6}.flac");
            File.WriteAllText(path, "");
            int rate = rates[random.Next(rates.Length)];
            tracks.Add(new Track
            {
                Path = path,
                Title = $"Track {i:D6}",
                Artist = $"Artist {artist:D5}" + (i % 23 == 0 ? $" feat. Guest {i % 97}" : ""),
                AlbumArtist = $"Artist {artist:D5}",
                Album = $"Album {album:D5}",
                Number = (uint)(i % 10 + 1),
                Disc = 1,
                Seconds = 180 + random.Next(240),
                SampleRate = rate,
                Bits = rate > 48000 ? 24 : 16,
                Channels = 2,
                Codec = codecs[random.Next(codecs.Length)],
                Modified = File.GetLastWriteTimeUtc(path).Ticks,
                ProbeJson = probe,
                Fields = [new("Vorbis / DATE", (1960 + album % 60).ToString()), new("Vorbis / GENRE", new[] { "Rock", "Jazz", "Classical", "Electronic", "Pop" }[album % 5]), new("Vorbis / REPLAYGAIN_TRACK_GAIN", $"-{random.Next(1, 12)}.{random.Next(10)} dB"), new("Vorbis / COMMENT", "Synthetic benchmark track")]
            });
        }
        using (var db = new LibraryStore())
        { db.AddRoot(music); db.SaveMany(tracks); }
        PlayerJson.Write(Path.Combine(Paths.Data, "player-settings.json"), new PlayerPreferences { AutoPlayOnStartup = false });
        await File.WriteAllTextAsync(Path.Combine(directory, "seed.json"), JsonSerializer.Serialize(new { count, albums = (count + 9) / 10, artists = (count + 19) / 20, database = new FileInfo(Path.Combine(Paths.Data, "library.db")).Length }));
    }
}
