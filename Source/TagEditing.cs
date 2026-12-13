using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Faemyr;

// A set of tag values. A null property means "leave unchanged"; an empty
// string clears the value (genre, year and composer only).
public sealed class TagValues
{
    public string? Title { get; set; }
    public string? Artist { get; set; }
    public string? AlbumArtist { get; set; }
    public string? Album { get; set; }
    public string? Genre { get; set; }
    public string? Year { get; set; }
    public string? Composer { get; set; }
    public uint? Number { get; set; }
    public uint? Disc { get; set; }
    // App-only edits: a managed image in data/tag-covers. File edits: the image to embed.
    public string? Cover { get; set; }
    [JsonIgnore] public bool IsEmpty => Names.Count == 0;
    public TagValues Copy() => (TagValues)MemberwiseClone();
    public TagValues Merge(TagValues change)
    {
        if (change.Title != null)
            Title = change.Title;
        if (change.Artist != null)
            Artist = change.Artist;
        if (change.AlbumArtist != null)
            AlbumArtist = change.AlbumArtist;
        if (change.Album != null)
            Album = change.Album;
        if (change.Genre != null)
            Genre = change.Genre;
        if (change.Year != null)
            Year = change.Year;
        if (change.Composer != null)
            Composer = change.Composer;
        if (change.Number != null)
            Number = change.Number;
        if (change.Disc != null)
            Disc = change.Disc;
        if (change.Cover != null)
            Cover = change.Cover;
        return this;
    }
    // Removes the fields that a file write has made redundant.
    public TagValues Without(TagValues written)
    {
        var next = Copy();
        if (written.Title != null)
            next.Title = null;
        if (written.Artist != null)
            next.Artist = null;
        if (written.AlbumArtist != null)
            next.AlbumArtist = null;
        if (written.Album != null)
            next.Album = null;
        if (written.Genre != null)
            next.Genre = null;
        if (written.Year != null)
            next.Year = null;
        if (written.Composer != null)
            next.Composer = null;
        if (written.Number != null)
            next.Number = null;
        if (written.Disc != null)
            next.Disc = null;
        if (written.Cover != null)
            next.Cover = null;
        return next;
    }
    [JsonIgnore]
    public List<string> Names
    {
        get
        {
            var names = new List<string>();
            void Add(object? value, string name)
            { if (value != null) names.Add(name); }
            Add(Title, "TITLE");
            Add(Artist, "ARTIST");
            Add(AlbumArtist, "ALBUMARTIST");
            Add(Album, "ALBUM");
            Add(Genre, "GENRE");
            Add(Year, "DATE");
            Add(Composer, "COMPOSER");
            Add(Number, "TRACKNUMBER");
            Add(Disc, "DISCNUMBER");
            Add(Cover, "COVER");
            return names;
        }
    }
    public static bool ValidYear(string value) => value.Length == 0 || Regex.IsMatch(value, "^[0-9]{4}$") && int.Parse(value) is >= 1000 and <= 9999;
}

public static class TagFields
{
    public const string Marker = "Faemyr / Uygulama içi etiketler";
    static readonly char[] GenreSeparators = [';', '/', ',', '|', '\0', '\\'];
    static readonly string[] ListSeparators = [";", "|", "\0", " / "];
    public static string Name(string key) => key[(key.LastIndexOf('/') + 1)..].Trim().ToUpperInvariant();
    static IEnumerable<string> Distinct(IEnumerable<string> values)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var value in values)
        { string trimmed = value.Trim(); if (trimmed.Length > 0 && seen.Add(SearchText.Fold(trimmed))) yield return trimmed; }
    }
    public static string[] Genres(Track t) => Distinct(t.Fields.Where(f => Name(f.Key) == "GENRE").SelectMany(f => f.Value.Split(GenreSeparators, StringSplitOptions.RemoveEmptyEntries))).ToArray();
    public static string[] Composers(Track t) => Distinct(t.Fields.Where(f => Name(f.Key) == "COMPOSER").SelectMany(f => f.Value.Split(ListSeparators, StringSplitOptions.RemoveEmptyEntries))).ToArray();
    // The editable text of a list field: the first stored value as written.
    public static string Text(Track t, params string[] names) => t.Fields.FirstOrDefault(f => names.Contains(Name(f.Key)))?.Value.Trim() ?? "";
    public static string YearText(Track t) { int year = AlbumSorting.Year([t]); return year > 0 ? year.ToString(System.Globalization.CultureInfo.InvariantCulture) : ""; }
    public static TagValues Current(Track t) => new() { Title = t.Title, Artist = t.Artist, AlbumArtist = t.AlbumArtist, Album = t.Album, Genre = string.Join("; ", Genres(t)), Year = YearText(t), Composer = string.Join("; ", Composers(t)), Number = t.Number, Disc = t.Disc };
    // Applies app-only values to a track that was just read from its file. The
    // file is untouched; the replaced fields are kept under a Faemyr key so the
    // details panel shows where the value comes from.
    public static void Apply(Track t, TagValues o)
    {
        if (o.Title is { Length: > 0 } title)
            t.Title = title;
        if (o.Artist is { Length: > 0 } artist)
            t.Artist = artist;
        if (o.AlbumArtist is { Length: > 0 } albumArtist)
            t.AlbumArtist = albumArtist;
        if (o.Album is { Length: > 0 } album)
            t.Album = album;
        if (o.Number is { } number)
            t.Number = number;
        if (o.Disc is { } disc)
            t.Disc = disc;
        if (o.Cover is { Length: > 0 } cover && File.Exists(cover))
            t.Cover = cover;
        var fields = t.Fields.Where(f => f.Key != Marker).ToList();
        void Replace(string? value, string key, params string[] names)
        { if (value == null) return; fields.RemoveAll(f => names.Contains(Name(f.Key))); if (value.Trim().Length > 0) fields.Add(new("Faemyr / " + key, value.Trim())); }
        Replace(o.Genre, "GENRE", "GENRE");
        Replace(o.Year, "DATE", "DATE", "YEAR");
        Replace(o.Composer, "COMPOSER", "COMPOSER");
        if (!o.IsEmpty)
            fields.Add(new(Marker, string.Join(", ", o.Names)));
        t.Fields = fields;
    }
    public static string[] Split(string value, bool slash = true) => value.Split(slash ? ListSeparators : [";", "|", "\0"], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}

public sealed class TagEditingPreferences
{
    // On by default: the editor keeps every change inside Faemyr and cannot
    // write to music files until this is turned off in Settings.
    public bool AppOnly { get; set; } = true;
    public static string PathIn(string directory) => Path.Combine(directory, "tag-editing.json");
    public static TagEditingPreferences Load(string directory) { try { return JsonSerializer.Deserialize<TagEditingPreferences>(File.ReadAllText(PathIn(directory))) ?? new(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return new(); } }
    public void Save(string directory) { string path = PathIn(directory); Directory.CreateDirectory(directory); string temp = path + ".tmp"; try { File.WriteAllText(temp, JsonSerializer.Serialize(this)); File.Move(temp, path, true); } finally { if (File.Exists(temp)) File.Delete(temp); } }
}

// App-only tag values per track path, in data/tag-overrides.json.
public sealed class TagOverrideStore
{
    readonly string path; Dictionary<string, TagValues> items = new(StringComparer.OrdinalIgnoreCase);
    public string LoadError { get; } = "";
    public string Directory { get; }
    public TagOverrideStore(string directory)
    {
        Directory = directory;
        path = Path.Combine(directory, "tag-overrides.json");
        if (!File.Exists(path))
            return;
        try
        { var loaded = JsonSerializer.Deserialize<Dictionary<string, TagValues>>(File.ReadAllText(path)) ?? []; foreach (var pair in loaded) if (!string.IsNullOrWhiteSpace(pair.Key) && pair.Value is { IsEmpty: false }) items[pair.Key] = pair.Value; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { LoadError = ex.Message; }
    }
    public int Count => items.Count;
    public IReadOnlyCollection<string> Paths => items.Keys;
    public bool Has(string track) => items.ContainsKey(track);
    public TagValues? Get(string track) => items.TryGetValue(track, out var value) ? value.Copy() : null;
    public void Apply(Track t) { if (items.TryGetValue(t.Path, out var value)) TagFields.Apply(t, value); }
    // Replaces the values of the given tracks in one write; null removes the entry.
    public void Set(IReadOnlyDictionary<string, TagValues?> changes)
    {
        if (LoadError.Length > 0)
            throw new InvalidDataException(L.T("Uygulama içi etiket dosyası okunamadığı için üzerine yazılmadı: ") + LoadError);
        var next = new Dictionary<string, TagValues>(items, StringComparer.OrdinalIgnoreCase);
        foreach (var pair in changes)
        { if (pair.Value is { IsEmpty: false } value) next[pair.Key] = value.Copy(); else next.Remove(pair.Key); }
        Commit(next);
    }
    public void Relocate(IReadOnlyDictionary<string, string> mapping)
    {
        if (!mapping.Keys.Any(items.ContainsKey))
            return;
        var next = new Dictionary<string, TagValues>(items, StringComparer.OrdinalIgnoreCase);
        foreach (var pair in mapping)
            if (next.Remove(pair.Key, out var value))
                next[pair.Value] = value;
        Commit(next);
    }
    void Commit(Dictionary<string, TagValues> next)
    {
        System.IO.Directory.CreateDirectory(Directory);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        { File.WriteAllText(temp, JsonSerializer.Serialize(next, new JsonSerializerOptions { WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull })); File.Move(temp, path, true); items = next; }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
    // Copies a chosen image into managed storage so the override survives the
    // source image being moved or deleted.
    public string ImportCover(string image)
    {
        var bytes = File.ReadAllBytes(image);
        if (bytes.Length == 0 || bytes.Length > 32 * 1024 * 1024)
            throw new InvalidDataException(L.T("Kapak görseli boş veya çok büyük."));
        string folder = Path.Combine(Directory, "tag-covers");
        System.IO.Directory.CreateDirectory(folder);
        string target = Path.Combine(folder, Convert.ToHexString(SHA256.HashData(bytes))[..32] + ".img");
        if (!File.Exists(target))
        { string temp = target + ".tmp"; File.WriteAllBytes(temp, bytes); File.Move(temp, target, true); }
        return target;
    }
}

public sealed class TagHistoryItem
{
    public string Path { get; set; } = "";
    // App-only values before the change (null: none).
    public TagValues? Before { get; set; }
    // File edits: the file hashes before and after, and the saved tag regions.
    public string OriginalHash { get; set; } = ""; public string EditedHash { get; set; } = "";
    public string Backup { get; set; } = ""; public long AudioStart { get; set; }
    public long AudioEnd { get; set; }
    public bool FullCopy { get; set; }
}
public sealed class TagHistoryEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N"); public DateTimeOffset Time { get; set; } = DateTimeOffset.Now;
    public bool Files { get; set; }
    public string Summary { get; set; } = ""; public bool Undone { get; set; }
    public bool BackupRemoved { get; set; }
    public List<TagHistoryItem> Items { get; set; } = [];
}
// The edit history, newest last, in data/tag-history.json. File backups live
// in data/tag-backups/<entry id>; the oldest are pruned past the size limit.
public sealed class TagHistory
{
    public const int MaxEntries = 200; public static long MaxBackupBytes = 2L * 1024 * 1024 * 1024;
    readonly string path; public string Directory { get; }
    public List<TagHistoryEntry> Entries { get; private set; } = [];
    public string LoadError { get; } = "";
    public TagHistory(string directory)
    {
        Directory = directory;
        path = Path.Combine(directory, "tag-history.json");
        if (!File.Exists(path))
            return;
        try
        { Entries = JsonSerializer.Deserialize<List<TagHistoryEntry>>(File.ReadAllText(path)) ?? []; Entries.RemoveAll(e => e == null); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { LoadError = ex.Message; }
    }
    public string BackupFolder(TagHistoryEntry entry) => Path.Combine(Directory, "tag-backups", entry.Id);
    public void Add(TagHistoryEntry entry) { Entries.Add(entry); Prune(); Save(); }
    public void Save()
    {
        if (LoadError.Length > 0)
            throw new InvalidDataException(L.T("Etiket geçmişi okunamadığı için üzerine yazılmadı: ") + LoadError);
        System.IO.Directory.CreateDirectory(Directory);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        { File.WriteAllText(temp, JsonSerializer.Serialize(Entries, new JsonSerializerOptions { WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull })); File.Move(temp, path, true); }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
    void Prune()
    {
        while (Entries.Count > MaxEntries)
        { RemoveBackup(Entries[0]); Entries.RemoveAt(0); }
        long total = 0;
        for (int i = Entries.Count - 1; i >= 0; i--)
        {
            var entry = Entries[i];
            if (!entry.Files || entry.BackupRemoved)
                continue;
            string folder = BackupFolder(entry);
            long size = System.IO.Directory.Exists(folder) ? new DirectoryInfo(folder).EnumerateFiles().Sum(f => f.Length) : 0;
            total += size;
            if (total > MaxBackupBytes && i < Entries.Count - 1)
                RemoveBackup(entry);
        }
    }
    public void RemoveBackup(TagHistoryEntry entry)
    {
        if (!entry.Files)
            return;
        entry.BackupRemoved = true;
        try
        { string folder = BackupFolder(entry); if (System.IO.Directory.Exists(folder)) System.IO.Directory.Delete(folder, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
    // An entry can be undone only while no newer active entry touches its tracks.
    public string? UndoBlocker(TagHistoryEntry entry)
    {
        if (entry.Undone)
            return L.T("Bu değişiklik zaten geri alındı.");
        if (entry.Files && entry.BackupRemoved)
            return L.T("Bu değişikliğin yedeği yer açmak için silindi; geri alınamaz.");
        var paths = entry.Items.Select(i => i.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (Entries.SkipWhile(e => e != entry).Skip(1).Any(e => !e.Undone && e.Items.Any(i => paths.Contains(i.Path))))
            return L.T("Bu parçalarda daha yeni değişiklikler var; önce onları geri al.");
        return null;
    }
}

public sealed record TagWriteOutcome(string Path, bool Written, string Message, TagHistoryItem? Item);

// Writes tags into FLAC, MP3, M4A and WavPack files without touching audio:
// the edit is made on a copy beside the file, read back, and compared with
// the original audio before the copy replaces the file. The original tag
// regions (or, for M4A, the whole file) are saved first so the edit can be
// undone byte for byte.
public static class TagFileWriter
{
    public static readonly string[] Extensions = [".flac", ".mp3", ".m4a", ".wv"];
    public static bool Supports(Track t) => !t.IsCue && Extensions.Contains(Path.GetExtension(t.Path).ToLowerInvariant());
    public static string FileHash(string path) { using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20); return Convert.ToHexString(SHA256.HashData(stream)); }
    // Finds the bytes that hold audio frames: after ID3v2 and FLAC metadata
    // blocks, before APEv2 and ID3v1 tags. M4A is not split.
    public static (long Start, long End)? AudioRegion(string path)
    {
        string ext = Kind(path);
        if (ext is not (".flac" or ".mp3" or ".wv"))
            return null;
        using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        long length = f.Length, start = 0;
        var buffer = new byte[32];
        bool Read(long position, int count)
        { if (position < 0 || position + count > length) return false; f.Position = position; int read = 0; while (read < count) { int n = f.Read(buffer, read, count - read); if (n <= 0) return false; read += n; } return true; }
        while (Read(start, 10) && buffer[0] == 'I' && buffer[1] == 'D' && buffer[2] == '3')
        { long size = (buffer[6] & 0x7f) << 21 | (buffer[7] & 0x7f) << 14 | (buffer[8] & 0x7f) << 7 | (buffer[9] & 0x7f); start += 10 + size + ((buffer[5] & 0x10) != 0 ? 10 : 0); }
        if (ext == ".flac")
        {
            if (!Read(start, 4) || buffer[0] != 'f' || buffer[1] != 'L' || buffer[2] != 'a' || buffer[3] != 'C')
                return null;
            start += 4;
            bool last = false;
            while (!last)
            { if (!Read(start, 4)) return null; last = (buffer[0] & 0x80) != 0; start += 4 + ((long)buffer[1] << 16 | (long)buffer[2] << 8 | buffer[3]); if (start > length) return null; }
        }
        else if (ext == ".wv" && (!Read(start, 4) || buffer[0] != 'w' || buffer[1] != 'v' || buffer[2] != 'p' || buffer[3] != 'k'))
            return null;
        long end = length;
        for (int guard = 0; guard < 8; guard++)
        {
            if (end - start >= 128 && Read(end - 128, 3) && buffer[0] == 'T' && buffer[1] == 'A' && buffer[2] == 'G')
            { end -= 128; continue; }
            if (end - start >= 32 && Read(end - 32, 32) && System.Text.Encoding.ASCII.GetString(buffer, 0, 8) == "APETAGEX")
            {
                long size = BitConverter.ToUInt32(buffer, 12);
                uint flags = BitConverter.ToUInt32(buffer, 20);
                long total = size + ((flags & 0x80000000) != 0 ? 32 : 0);
                if (size < 32 || total > end - start)
                    return null;
                end -= total;
                continue;
            }
            break;
        }
        return end > start ? (start, end) : null;
    }
    static bool SameBytes(string a, (long Start, long End) ra, string b, (long Start, long End) rb)
    {
        if (ra.End - ra.Start != rb.End - rb.Start)
            return false;
        using var fa = new FileStream(a, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20);
        using var fb = new FileStream(b, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20);
        fa.Position = ra.Start;
        fb.Position = rb.Start;
        var x = new byte[1 << 20];
        var y = new byte[1 << 20];
        long left = ra.End - ra.Start;
        while (left > 0)
        { int want = (int)Math.Min(x.Length, left); fa.ReadExactly(x, 0, want); fb.ReadExactly(y, 0, want); if (!x.AsSpan(0, want).SequenceEqual(y.AsSpan(0, want))) return false; left -= want; }
        return true;
    }
    // Hash of the compressed audio packets, independent of tags and container
    // layout. Used for M4A, where the audio region is not a single span.
    public static async Task<string> PacketHash(string path, CancellationToken ct)
    {
        // The bundled FFmpeg build has no md5 muxer, so ffprobe hashes every audio
        // packet and the ordered list is hashed again.
        string tool = Paths.Tool("ffprobe");
        if (!File.Exists(tool))
            throw new IOException(L.T("FFmpeg bulunamadı; ses verisi denetlenemediği için dosyaya yazılmadı."));
        string output = await ProcessTool.Run(tool, ["-v", "error", "-select_streams", "a:0", "-show_entries", "packet=data_hash", "-show_data_hash", "MD5", "-of", "csv=p=0", path], ct);
        var hashes = Regex.Matches(output, "MD5:([0-9a-fA-F]{32})").Select(m => m.Groups[1].Value.ToUpperInvariant()).ToList();
        if (hashes.Count == 0)
            throw new IOException(L.T("Ses verisinin özeti alınamadı."));
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(string.Join("\n", hashes))));
    }
    static void SetTags(string file, TagValues change)
    {
        using var tagFile = Open(file);
        var primary = Kind(file) switch { ".flac" => TagLib.TagTypes.Xiph, ".mp3" => TagLib.TagTypes.Id3v2, ".m4a" => TagLib.TagTypes.Apple, _ => TagLib.TagTypes.Ape };
        tagFile.GetTag(primary, true);
        var tag = tagFile.Tag;
        if (change.Title != null)
            tag.Title = change.Title;
        if (change.Artist != null)
            tag.Performers = TagFields.Split(change.Artist);
        if (change.AlbumArtist != null)
            tag.AlbumArtists = TagFields.Split(change.AlbumArtist);
        if (change.Album != null)
            tag.Album = change.Album;
        if (change.Genre != null)
            tag.Genres = TagFields.Split(change.Genre, false);
        if (change.Composer != null)
            tag.Composers = TagFields.Split(change.Composer);
        if (change.Year != null)
            tag.Year = change.Year.Length == 0 ? 0 : uint.Parse(change.Year, System.Globalization.CultureInfo.InvariantCulture);
        if (change.Number != null)
            tag.Track = change.Number.Value;
        if (change.Disc != null)
            tag.Disc = change.Disc.Value;
        if (change.Cover is { Length: > 0 } cover)
        { var picture = new TagLib.Picture(cover) { Type = TagLib.PictureType.FrontCover }; tag.Pictures = [picture, .. tag.Pictures.Where(p => p.Type != TagLib.PictureType.FrontCover)]; }
        tagFile.Save();
    }
    static string? Verify(string file, TagValues change)
    {
        using var tagFile = Open(file);
        var tag = tagFile.Tag;
        if (change.Title != null && tag.Title != change.Title)
            return "TITLE";
        if (change.Album != null && tag.Album != change.Album)
            return "ALBUM";
        if (change.Artist != null && !tag.Performers.SequenceEqual(TagFields.Split(change.Artist)))
            return "ARTIST";
        if (change.AlbumArtist != null && !tag.AlbumArtists.SequenceEqual(TagFields.Split(change.AlbumArtist)))
            return "ALBUMARTIST";
        if (change.Number != null && tag.Track != change.Number)
            return "TRACKNUMBER";
        if (change.Disc != null && tag.Disc != change.Disc)
            return "DISCNUMBER";
        if (change.Year is { Length: > 0 } year && tag.Year.ToString(System.Globalization.CultureInfo.InvariantCulture) != year)
            return "DATE";
        if (change.Cover is { Length: > 0 } && !tag.Pictures.Any(p => p.Type == TagLib.PictureType.FrontCover))
            return "COVER";
        return null;
    }
    // Work copies end in .tmp so folder watching and scans never pick them up;
    // the real format comes from the extension before it.
    static string Kind(string file) { string name = file.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) ? file[..^4] : file; return Path.GetExtension(name).ToLowerInvariant(); }
    static TagLib.File Open(string file) => TagLib.File.Create(file, "taglib/" + Kind(file).TrimStart('.'), TagLib.ReadStyle.Average);
    static string TempBeside(string path) => Path.Combine(Path.GetDirectoryName(path)!, "." + Path.GetFileNameWithoutExtension(path) + ".faemyr-" + Guid.NewGuid().ToString("N")[..8] + Path.GetExtension(path) + ".tmp");
    public static async Task<TagWriteOutcome> Write(string path, TagValues change, string backupFolder, int index, CancellationToken ct)
    {
        string temp = "";
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
                return new(path, false, L.T("Dosya bulunamadı."), null);
            if (info.IsReadOnly)
                return new(path, false, L.T("Dosya salt okunur."), null);
            long length = info.Length;
            var modified = info.LastWriteTimeUtc;
            string originalHash = await Task.Run(() => FileHash(path), ct);
            temp = TempBeside(path);
            await Task.Run(() => File.Copy(path, temp), ct);
            File.SetAttributes(temp, File.GetAttributes(temp) & ~FileAttributes.ReadOnly);
            await Task.Run(() => SetTags(temp, change), ct);
            if (await Task.Run(() => Verify(temp, change), ct) is { } field)
                return new(path, false, L.T("Yazılan etiket geri okunamadı: ") + field, null);
            var originalRegion = AudioRegion(path);
            var editedRegion = originalRegion == null ? null : AudioRegion(temp);
            if (originalRegion is { } o && editedRegion is { } e)
            { if (!await Task.Run(() => SameBytes(path, o, temp, e), ct)) return new(path, false, L.T("Ses verisi değişeceği için dosyaya yazılmadı."), null); }
            else if (await PacketHash(path, ct) != await PacketHash(temp, ct))
                return new(path, false, L.T("Ses verisi değişeceği için dosyaya yazılmadı."), null);
            Directory.CreateDirectory(backupFolder);
            var item = new TagHistoryItem { Path = path, OriginalHash = originalHash, Backup = index.ToString(System.Globalization.CultureInfo.InvariantCulture) };
            string head = Path.Combine(backupFolder, item.Backup + ".head"), tail = Path.Combine(backupFolder, item.Backup + ".tail"), full = Path.Combine(backupFolder, item.Backup + ".full");
            if (originalRegion is { } region && editedRegion is { } edited)
            {
                using (var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                { await CopyRange(source, 0, region.Start, head, ct); await CopyRange(source, region.End, source.Length - region.End, tail, ct); }
                item.AudioStart = edited.Start;
                item.AudioEnd = edited.End;
            }
            else
            { await Task.Run(() => File.Copy(path, full, true), ct); item.FullCopy = true; }
            item.EditedHash = await Task.Run(() => FileHash(temp), ct);
            info.Refresh();
            if (!info.Exists || info.Length != length || info.LastWriteTimeUtc != modified)
                return new(path, false, L.T("Dosya bu sırada başka bir uygulamada değişti; yazılmadı."), null);
            File.Replace(temp, path, null, true);
            temp = "";
            return new(path, true, "", item);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TagLib.CorruptFileException or TagLib.UnsupportedFormatException or ArgumentException or FormatException or NotSupportedException or OverflowException) { return new(path, false, ex.Message, null); }
        finally { if (temp.Length > 0 && File.Exists(temp)) try { File.Delete(temp); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }
    }
    static async Task CopyRange(Stream source, long start, long count, string target, CancellationToken ct)
    {
        source.Position = start;
        await using var output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None);
        var buffer = new byte[1 << 16];
        while (count > 0)
        { int n = await source.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, count)), ct); if (n <= 0) throw new EndOfStreamException(); await output.WriteAsync(buffer.AsMemory(0, n), ct); count -= n; }
        await output.FlushAsync(ct);
        output.Flush(true);
    }
    // Puts the original file back. The file must still be exactly what Faemyr
    // wrote; the rebuilt file must hash to the original before it replaces it.
    public static async Task<string?> Restore(TagHistoryItem item, string backupFolder, CancellationToken ct)
    {
        string path = item.Path, temp = "";
        try
        {
            if (!File.Exists(path))
                return L.T("Dosya bulunamadı.");
            if (await Task.Run(() => FileHash(path), ct) != item.EditedHash)
                return L.T("Dosya Faemyr'in düzenlemesinden sonra değişmiş; geri alınmadı.");
            temp = TempBeside(path);
            if (item.FullCopy)
            { string full = Path.Combine(backupFolder, item.Backup + ".full"); if (!File.Exists(full)) return L.T("Yedek bulunamadı."); File.Copy(full, temp); }
            else
            {
                string head = Path.Combine(backupFolder, item.Backup + ".head"), tail = Path.Combine(backupFolder, item.Backup + ".tail");
                if (!File.Exists(head) || !File.Exists(tail))
                    return L.T("Yedek bulunamadı.");
                await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    await using (var h = File.OpenRead(head))
                        await h.CopyToAsync(output, ct);
                    await using (var current = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                    { current.Position = item.AudioStart; long left = item.AudioEnd - item.AudioStart; var buffer = new byte[1 << 20]; while (left > 0) { int n = await current.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, left)), ct); if (n <= 0) throw new EndOfStreamException(); await output.WriteAsync(buffer.AsMemory(0, n), ct); left -= n; } }
                    await using (var t = File.OpenRead(tail))
                        await t.CopyToAsync(output, ct);
                    await output.FlushAsync(ct);
                    output.Flush(true);
                }
            }
            if (await Task.Run(() => FileHash(temp), ct) != item.OriginalHash)
                return L.T("Yedekten kurulan dosya özgün dosyayla eşleşmedi; geri alınmadı.");
            File.Replace(temp, path, null, true);
            temp = "";
            return null;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ex.Message; }
        finally { if (temp.Length > 0 && File.Exists(temp)) try { File.Delete(temp); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }
    }
}
