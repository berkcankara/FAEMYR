using System.IO;
using System.Text.Json;
using Microsoft.Data.Sqlite;
namespace Faemyr;
// Offline tests for deferred raw ffprobe data. Uses a fresh database in the
// test directory only; never touches the real library.
public static class LibraryProbeTests
{
    static string Stored(string dir, string path)
    {
        using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(dir, "library.db"), Mode = SqliteOpenMode.ReadOnly }.ToString());
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT json FROM tracks WHERE path=$p";
        cmd.Parameters.AddWithValue("$p", path);
        return cmd.ExecuteScalar() as string ?? "";
    }
    // What an older Faemyr build reads: the full row with default options.
    static Track Legacy(string dir, string path) => JsonSerializer.Deserialize<Track>(Stored(dir, path))!;
    public static async Task Run(string directory)
    {
        Directory.CreateDirectory(directory);
        var results = new List<object>();
        bool allPassed = true;
        void Check(bool passed, string name, object? details = null)
        { results.Add(new { name, passed, details }); allPassed &= passed; }
        string dir = Path.Combine(directory, "db");
        if (Directory.Exists(dir))
            Directory.Delete(dir, true);
        // Escapes, quotes, Unicode, control characters and a large body.
        string probe = "{\"streams\":[{\"codec_type\":\"audio\",\"bit_rate\":\"1411200\",\"tags\":{\"title\":\"Şarkı \\\"alıntı\\\" \\\\ \\n\\t ☃ 🎵\"}}],\"format\":{\"pad\":\"" + new string('x', 20000) + "\"}}";
        string a = Path.Combine(directory, "a.flac"), b = Path.Combine(directory, "b.flac"), legacy = Path.Combine(directory, "legacy.flac"), moved = Path.Combine(directory, "moved.flac"), copy = Path.Combine(directory, "copy.flac");
        using (var store = new LibraryStore(dir))
        {
            store.Save(new Track { Path = a, Title = "A", ProbeJson = probe });
            store.Save(new Track { Path = b, Title = "B", ProbeJson = "" });
            using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(dir, "library.db") }.ToString());
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "INSERT INTO tracks VALUES($p,$j)";
            cmd.Parameters.AddWithValue("$p", legacy);
            cmd.Parameters.AddWithValue("$j", "{\"Path\":" + JsonSerializer.Serialize(legacy) + ",\"Title\":\"Legacy\",\"ProbeJson\":null}");
            cmd.ExecuteNonQuery();
        }
        Check(Stored(dir, a).Contains("bit_rate"), "Fixture stores raw probe text");
        using (var store = new LibraryStore(dir))
        {
            var loaded = store.Load().ToDictionary(t => t.Path);
            var ta = loaded[a];
            Check(loaded.Count == 3 && loaded.Values.All(t => t.ProbeJson.Length == 0 && t.ProbeDeferredFrom == t.Path), "Library load leaves raw probe text in the database", new { count = loaded.Count, inMemory = loaded.Values.Sum(t => t.ProbeJson.Length) });
            var copied = ta.Copy();
            Check(copied.ProbeDeferredFrom == a, "Track copies keep the deferred source");
            ta.Title = "A edited";
            store.Save(ta);
            Check(Legacy(dir, a).ProbeJson == probe && Legacy(dir, a).Title == "A edited", "Save of a deferred track updates fields and preserves raw probe byte-for-byte");
            ta.Rating = 3;
            store.SaveMany([ta, loaded[b], loaded[legacy]]);
            Check(Legacy(dir, a).ProbeJson == probe && Legacy(dir, b).ProbeJson == "" && Legacy(dir, legacy).ProbeJson == "", "SaveMany preserves present probes and keeps empty or legacy rows valid");
            Check(LibraryStore.ReadProbe(a, dir) == probe && LibraryStore.ReadProbe(Path.Combine(directory, "missing.flac"), dir) == "", "On-demand read returns the stored probe, or empty for unknown rows");
            // Same row saved under another path while the source still exists.
            var other = loaded[a].Copy();
            other.Path = copy;
            store.Save(other);
            Check(Legacy(dir, copy).ProbeJson == probe, "A deferred track saved to a new path takes its probe from the source row");
            // Relink: hydrate, change path, delete old row, save.
            var relinked = loaded[a];
            store.EnsureProbe(relinked);
            bool hydrated = relinked.ProbeJson == probe && relinked.ProbeDeferredFrom == null;
            relinked.Path = moved;
            store.Delete(a);
            store.Save(relinked);
            Check(hydrated && Legacy(dir, moved).ProbeJson == probe, "Relink keeps raw probe after the old row is deleted", new { hydrated });
            // An explicit new probe replaces the stored one rather than being preserved over.
            var fresh = loaded[b];
            fresh.ProbeJson = "{\"new\":true}";
            store.Save(fresh);
            Check(Legacy(dir, b).ProbeJson == "{\"new\":true}", "Explicitly assigned probe text is saved, not overwritten by the old value");
        }
        using (var store = new LibraryStore(dir))
        {
            var again = store.Load().ToDictionary(t => t.Path);
            Check(again.ContainsKey(moved) && again.ContainsKey(copy) && !again.ContainsKey(a) && again[moved].Title == "A edited" && again[moved].Rating == 0, "Reload sees saved fields; JSON stays valid after server-side merge", new { paths = again.Keys.Select(Path.GetFileName) });
            var dialog = again[moved];
            LibraryStore.EnsureProbe(dialog, dir);
            Check(dialog.ProbeJson == probe, "Raw-data view loads the probe on demand");
            var snapshot = new Track { Path = again[copy].Path, Seconds = 10, ProbeJson = LibraryStore.ReadProbe(again[copy].ProbeDeferredFrom!, dir) };
            MetadataReader.UpdateBitrate(snapshot);
            Check(snapshot.BitRate == 1411200, "Background bitrate fallback still reads the deferred probe", new { snapshot.BitRate });
        }
        await File.WriteAllTextAsync(Path.Combine(directory, "library-probe-results.json"), JsonSerializer.Serialize(new { version = AppBrand.Version, passed = allPassed, results }, new JsonSerializerOptions { WriteIndented = true }));
        if (!allPassed)
            throw new Exception("Library probe tests failed; see library-probe-results.json");
    }
}
