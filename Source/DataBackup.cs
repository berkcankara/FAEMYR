using System.IO;
using System.IO.Compression;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Faemyr;

public sealed record BackupInfo(string Path, DateTimeOffset Created, string Version, string Reason, long Bytes);
// Daily compressed copies of what cannot be rebuilt from the music files:
// the library database (with ratings, play counts and relinks), favorites,
// playlists, listening history, the queue and all settings. Artwork, lyrics
// and waveform caches are left out; they can be fetched or computed again.
public static class DataBackup
{
    public const int Keep = 7;
    public static string Folder => Path.Combine(Paths.Data, "backups");
    static string Marker => Path.Combine(Paths.Data, "restore-pending.json");
    static readonly object gate = new();
    // Everything in the data folder's top level except logs and temporary files.
    static IEnumerable<string> PersonalFiles(string data) => Directory.Exists(data) ? Directory.EnumerateFiles(data).Where(f => Path.GetExtension(f).ToLowerInvariant() is ".json" or ".jsonl" or ".db" && !Path.GetFileName(f).Equals("restore-pending.json", StringComparison.OrdinalIgnoreCase)) : [];
    public static IReadOnlyList<BackupInfo> List()
    {
        if (!Directory.Exists(Folder))
            return [];
        var result = new List<BackupInfo>();
        foreach (var file in Directory.EnumerateFiles(Folder, "faemyr-backup-*.zip"))
        {
            try
            {
                using var zip = ZipFile.OpenRead(file);
                var entry = zip.GetEntry("manifest.json");
                if (entry == null)
                    continue;
                using var stream = entry.Open();
                var manifest = JsonSerializer.Deserialize<Manifest>(stream);
                if (manifest == null)
                    continue;
                result.Add(new(file, manifest.Created, manifest.Version ?? "", manifest.Reason ?? "", new FileInfo(file).Length));
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or UnauthorizedAccessException) { }
        }
        return result.OrderByDescending(b => b.Created).ToList();
    }
    sealed class Manifest { public DateTimeOffset Created { get; set; } public string? Version { get; set; } public string? Reason { get; set; } public List<string> Files { get; set; } = []; }
    // A backup is due once a day, and when the app version changed since the last one.
    public static bool Due(DateTimeOffset now)
    {
        var newest = List().FirstOrDefault();
        return newest == null || now - newest.Created > TimeSpan.FromHours(20) || newest.Version != AppBrand.Version;
    }
    // Never blocks the caller; runs below normal priority so playback and the
    // interface keep their time. Returns the new file, or null if nothing to save.
    public static Task<string?> CreateAsync(string reason, CancellationToken ct = default) => Task.Factory.StartNew(() =>
    {
        var thread = Thread.CurrentThread;
        var priority = thread.Priority;
        try
        { thread.Priority = ThreadPriority.BelowNormal; return Create(reason, ct); }
        finally { thread.Priority = priority; }
    }, ct, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    public static string? Create(string reason, CancellationToken ct = default)
    {
        lock (gate)
        {
            string data = Paths.Data;
            var files = PersonalFiles(data).ToList();
            if (files.Count == 0)
                return null;
            Directory.CreateDirectory(Folder);
            var now = DateTimeOffset.Now;
            string target = Path.Combine(Folder, $"faemyr-backup-{now:yyyyMMdd-HHmmss}-v{AppBrand.Version}.zip"), temp = target + ".tmp";
            string? dbCopy = null;
            try
            {
                using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
                {
                    var manifest = new Manifest { Created = now, Version = AppBrand.Version, Reason = reason };
                    foreach (var file in files)
                    {
                        ct.ThrowIfCancellationRequested();
                        string name = Path.GetFileName(file), source = file;
                        // The database may be in use: take a consistent snapshot through SQLite.
                        if (name.Equals("library.db", StringComparison.OrdinalIgnoreCase))
                        { dbCopy = Path.Combine(Folder, $"snapshot-{Guid.NewGuid():N}.db"); Snapshot(file, dbCopy); source = dbCopy; }
                        try
                        { zip.CreateEntryFromFile(source, name, CompressionLevel.Optimal); manifest.Files.Add(name); }
                        catch (IOException) when (source == file) { }// A settings file being rewritten this instant is simply skipped.
                    }
                    using var writer = zip.CreateEntry("manifest.json").Open();
                    JsonSerializer.Serialize(writer, manifest);
                }
                File.Move(temp, target, true);
                Prune();
                return target;
            }
            finally { TryDelete(temp); if (dbCopy != null) TryDelete(dbCopy); }
        }
    }
    static void Snapshot(string database, string copy)
    {
        using var source = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        using var destination = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = copy, Pooling = false }.ToString());
        source.Open();
        destination.Open();
        source.BackupDatabase(destination);
    }
    static void Prune() { foreach (var old in List().Skip(Keep)) TryDelete(old.Path); }
    static void TryDelete(string path) { try { if (File.Exists(path)) File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }
    // Restoring replaces files the running app holds open, so it is done at the
    // next start, before anything is loaded.
    public static void ScheduleRestore(string backup)
    {
        if (!File.Exists(backup))
            throw new FileNotFoundException(backup);
        PlayerJson.Write(Marker, new RestoreRequest { Backup = Path.GetFullPath(backup) });
    }
    sealed class RestoreRequest { public string Backup { get; set; } = ""; }
    public static bool RestorePending => File.Exists(Marker);
    public static void CancelRestore() => TryDelete(Marker);
    // At startup: back up the current state first, then put the chosen backup's
    // files in place. Files the backup does not contain are left as they are.
    public static string? ApplyPendingRestore()
    {
        if (!File.Exists(Marker))
            return null;
        string? backup = null;
        try
        {
            backup = PlayerJson.Read<RestoreRequest>(Marker)?.Backup;
            TryDelete(Marker);
            if (backup == null || !File.Exists(backup))
                return null;
            // Pooled connections would keep the database file open.
            SqliteConnection.ClearAllPools();
            // Opened first, so pruning for the safety copy cannot remove it.
            using var zip = ZipFile.OpenRead(backup);
            string data = Paths.Data;
            Create("before-restore");
            foreach (var entry in zip.Entries)
            {
                // Only plain top-level data files; never a path outside the data folder.
                if (entry.FullName.Contains('/') || entry.FullName.Contains('\\') || entry.Name == "manifest.json" || Path.GetExtension(entry.Name).ToLowerInvariant() is not (".json" or ".jsonl" or ".db"))
                    continue;
                string destination = Path.Combine(data, entry.Name), temp = destination + ".restore";
                entry.ExtractToFile(temp, true);
                File.Move(temp, destination, true);
                foreach (var side in new[] { "-wal", "-shm" })
                    TryDelete(destination + side);
            }
            ErrorLog.Note("Restore", "Restored " + Path.GetFileName(backup));
            return backup;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException) { ErrorLog.Write("Restore", ex, backup); return null; }
    }
}
