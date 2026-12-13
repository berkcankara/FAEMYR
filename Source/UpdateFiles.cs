using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace Faemyr;

internal static class UpdateFiles
{
    internal const string ManifestName = "faemyr-files.json";
    internal const long MaximumPayloadBytes = 4L * 1024 * 1024 * 1024;
    internal static Func<string, long>? AvailableBytesForTest { get; set; }

    internal static bool ValidHash(string? hash) => hash is { Length: 64 } && hash.All(Uri.IsHexDigit);

    internal static bool ValidName(string name)
    {
        if (string.IsNullOrEmpty(name) || name is "." or ".." || name.EndsWith('.') || name.EndsWith(' ') ||
           name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Contains('\\') || name.Contains('/'))
            return false;
        string device = name.Split('.')[0].TrimEnd().ToUpperInvariant();
        if (device is "CON" or "NUL" or "AUX" or "PRN" or "CONIN$" or "CONOUT$")
            return false;
        return !(device.Length == 4 && (device.StartsWith("COM") || device.StartsWith("LPT")) && "0123456789¹²³".Contains(device[3]));
    }

    internal static string Relative(string name)
    {
        string[] parts = name.Split(['/', '\\']);
        if (!parts.All(ValidName) || parts.Any(p => p.Equals("data", StringComparison.OrdinalIgnoreCase) ||
           p.StartsWith(".faemyr-", StringComparison.OrdinalIgnoreCase)) ||
           parts[0].StartsWith("unins", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Unsafe file path in the Faemyr update.");
        return string.Join(Path.DirectorySeparatorChar, parts);
    }

    internal static bool Within(string path, string root)
    {
        string parent = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        string child = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        return child.Equals(parent, StringComparison.OrdinalIgnoreCase) ||
         child.StartsWith(Path.EndsInDirectorySeparator(parent) ? parent : parent + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    internal static FileAttributes? Attributes(string path)
    {
        try
        { return File.GetAttributes(path); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }

    // Refuse junctions, symlinks and mount points, including ancestors of the root.
    // Repeat the check before each mutation so a leftover link cannot redirect recovery.
    internal static void CheckPath(string path)
    {
        string? current = Path.GetFullPath(path);
        for (; current != null; current = Path.GetDirectoryName(current))
            if (Attributes(current) is { } attributes && (attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("An update path is a reparse point.");
    }

    internal static IEnumerable<string> EnumerateFiles(string root)
    {
        CheckPath(root);
        foreach (string entry in Directory.EnumerateFileSystemEntries(root))
        {
            var attributes = File.GetAttributes(entry);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("An update contains a reparse point.");
            if ((attributes & FileAttributes.Directory) == 0)
                yield return entry;
            else
                foreach (string file in EnumerateFiles(entry))
                    yield return file;
        }
    }

    internal static void RequireSpace(string root, long bytes)
    {
        const long margin = 2L * 1024 * 1024;
        string volume = Path.GetPathRoot(Path.GetFullPath(root))!;
        long available = AvailableBytesForTest?.Invoke(root) ?? new DriveInfo(volume).AvailableFreeSpace;
        if (bytes < 0 || available < checked(bytes + margin))
            throw new IOException("There is not enough free disk space for the update and its backup.");
    }

    internal static string Hash(string file)
    {
        CheckPath(file);
        using var stream = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    internal static bool Matches(string file, string? hash) => hash != null && File.Exists(file) && Hash(file).Equals(hash, StringComparison.OrdinalIgnoreCase);

    internal static void Copy(string source, string destination, Action? afterFirstWrite = null)
    {
        CheckPath(source);
        CheckPath(destination);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        using var read = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var write = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.WriteThrough);
        if (afterFirstWrite != null)
        {
            byte[] first = new byte[4096];
            int count = read.Read(first);
            write.Write(first, 0, count);
            write.Flush(true);
            afterFirstWrite();
        }
        read.CopyTo(write);
        write.Flush(true);
    }

    // Same-volume rename with write-through. Never fall back to copying over the
    // final name. At all times observers see a complete old or complete new file.
    internal static void Move(string from, string to, bool replace = false)
    {
        CheckPath(from);
        CheckPath(to);
        if (!MoveFileEx(from, to, 8u | (replace ? 1u : 0)))
            throw new IOException("An update file could not be renamed.", new Win32Exception(Marshal.GetLastWin32Error()));
    }

    [DllImport("kernel32.dll", EntryPoint = "MoveFileExW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool MoveFileEx(string existingFileName, string newFileName, uint flags);

    internal static void WriteJson<T>(string path, T value)
    {
        string temp = path + ".part";
        CheckPath(temp);
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
        {
            JsonSerializer.Serialize(stream, value);
            stream.Flush(true);
        }
        Move(temp, path, true);
    }

    internal static T ReadJson<T>(string path)
    {
        CheckPath(path);
        using var stream = File.OpenRead(path);
        if (stream.Length > 4L * 1024 * 1024)
            throw new InvalidDataException("The update metadata is too large.");
        return JsonSerializer.Deserialize<T>(stream) ?? throw new InvalidDataException("The update metadata is empty.");
    }

    internal static void TryDeleteTree(string path)
    {
        try
        {
            if (!Directory.Exists(path))
                return;
            // Enumerate first to verify the entire deletion scope is link-free.
            _ = EnumerateFiles(path).ToArray();
            Directory.Delete(path, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { ErrorLog.Write("Update cleanup", ex); }
    }
}

internal sealed record ManagedUpdateFile(string Path, long Length, string Sha256);
internal sealed record UpdateFileManifest(int Schema, string Version, ManagedUpdateFile[] Files)
{
    internal static Dictionary<string, ManagedUpdateFile>? Read(string root, Version? version = null, bool require = false, bool verifyFiles = false)
    {
        string path = Path.Combine(root, UpdateFiles.ManifestName);
        UpdateFiles.CheckPath(path);
        if (!File.Exists(path) && !require)
            return null;
        var manifest = UpdateFiles.ReadJson<UpdateFileManifest>(path);
        if (manifest.Schema != 1 || UpdateChecker.Parse(manifest.Version) is not { } parsed || manifest.Version != parsed.ToString(3) ||
           (version != null && parsed != version) || manifest.Files == null || manifest.Files.Length is < 2 or > 10000)
            throw new InvalidDataException("Invalid Faemyr file manifest.");
        var files = new Dictionary<string, ManagedUpdateFile>(StringComparer.OrdinalIgnoreCase);
        long bytes = 0;
        foreach (var entry in manifest.Files)
        {
            if (entry == null || entry.Path == null || !UpdateFiles.ValidHash(entry.Sha256) || entry.Length < 0 || entry.Length > UpdateFiles.MaximumPayloadBytes)
                throw new InvalidDataException("Invalid Faemyr file manifest entry.");
            string relative = UpdateFiles.Relative(entry.Path);
            if (relative.Equals(UpdateFiles.ManifestName, StringComparison.OrdinalIgnoreCase) || !files.TryAdd(relative, entry with { Path = relative }))
                throw new InvalidDataException("Duplicate file in the Faemyr manifest.");
            bytes = checked(bytes + entry.Length);
            if (bytes > UpdateFiles.MaximumPayloadBytes)
                throw new InvalidDataException("The Faemyr payload is too large.");
            if (verifyFiles)
            {
                string file = Path.Combine(root, relative);
                if (!File.Exists(file) || new FileInfo(file).Length != entry.Length || !UpdateFiles.Matches(file, entry.Sha256))
                    throw new InvalidDataException("A packaged file does not match the Faemyr file manifest.");
            }
        }
        if (!files.ContainsKey(AppBrand.Executable) || !files.ContainsKey("Faemyr.dll"))
            throw new InvalidDataException("Faemyr binaries are missing from the file manifest.");
        files.Add(UpdateFiles.ManifestName, new(UpdateFiles.ManifestName, new FileInfo(path).Length, UpdateFiles.Hash(path)));
        return files;
    }
}
