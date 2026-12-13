using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Faemyr;

public sealed record UpdateInfo(Version Version, string Tag, string PageUrl, string? SetupUrl, string? SetupName, long SetupBytes, string? SumsUrl)
{
    // The portable ZIP of the same release, used to update a portable copy in place.
    public string? PortableUrl { get; init; }
    public string? PortableName { get; init; }
    public long PortableBytes { get; init; }
    // SHA256SUMS.txt.sig: without it nothing is installed in place.
    public string? SignatureUrl { get; init; }
}
public sealed class UpdatePreferences
{
    public bool AutoCheck { get; set; } = true;
    public DateTimeOffset LastCheck { get; set; }
    public string? Latest { get; set; }
    public string? Skipped { get; set; }
    public static string Path => System.IO.Path.Combine(Paths.Data, "update-settings.json");
    public static UpdatePreferences Load() => PlayerJson.Read<UpdatePreferences>(Path) ?? new();
    public void Save() => PlayerJson.Write(Path, this);
}
// Asks GitHub for the newest Windows release, at most once a day and only when the
// user allows it. Only the release list is requested; nothing about the user,
// the library or the computer is sent. A setup is downloaded only on request
// and run only after the release's SHA256SUMS.txt carries a valid signature
// (UpdateSignature) and the setup's SHA-256 matches that list.
public static class UpdateChecker
{
    public const string Repository = "berkcankara/FAEMYR";
    // The repository also carries macOS releases, so "latest" may have no
    // Windows setup; the recent releases are listed and filtered instead.
    public static string ReleasesApi => $"https://api.github.com/repos/{Repository}/releases?per_page=30";
    public const string SetupSuffix = "-Windows-x64-Setup.exe";
    public static string ReleasesPage => $"https://github.com/{Repository}/releases/latest";
    // Tests replace the network.
    public static Func<HttpMessageHandler>? HandlerFactory { get; set; }
    static HttpClient Client(TimeSpan timeout)
    {
        var client = HandlerFactory is { } factory ? new HttpClient(factory(), false) : new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
        client.Timeout = timeout;
        // A generic client name, as GitHub requires one; no personal details.
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Faemyr-update-check");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }
    public static bool InstalledWithSetup => IsSetupInstall(AppContext.BaseDirectory);
    public static bool IsSetupInstall(string folder) => File.Exists(System.IO.Path.Combine(folder, "unins000.exe"));
    public static Version Current => Parse(AppBrand.Version) ?? new Version(0, 0, 0);
    public static Version? Parse(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag))
            return null;
        string text = tag.Trim().TrimStart('v', 'V');
        int cut = text.IndexOfAny(['-', '+', ' ']);
        if (cut > 0)
            text = text[..cut];
        return Version.TryParse(text, out var version) ? new Version(version.Major, version.Minor, Math.Max(0, version.Build)) : null;
    }
    public static bool IsNewer(Version candidate, Version current) => candidate > current;
    // Null when there is nothing newer for Windows; throws on network or format problems.
    public static async Task<UpdateInfo?> CheckAsync(CancellationToken ct = default)
    {
        // Both limits cover the body as it arrives. HttpClient.Timeout stops at the
        // headers and GetAsync would otherwise buffer the whole body first.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(CheckTimeout);
        using var client = Client(System.Threading.Timeout.InfiniteTimeSpan);
        try
        {
            using var response = await client.GetAsync(ReleasesApi, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await HttpLimits.ReadBytesAsync(response.Content, MaxReleaseListBytes, "The release list is too large.", deadline.Token));
            if (json.RootElement.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("The release list is not a list.");
            UpdateInfo? best = null;
            var current = Current;
            foreach (var release in json.RootElement.EnumerateArray())
                if (Windows(release) is { } info && IsNewer(info.Version, current) && (best == null || info.Version > best.Version))
                    best = info;
            return best;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new HttpRequestException("GitHub did not send the release list in time.");
        }
    }
    internal const int MaxReleaseListBytes = 8 * 1024 * 1024;
    // Tests shorten it.
    internal static TimeSpan CheckTimeout { get; set; } = TimeSpan.FromSeconds(15);
    // A published, final release with a Windows setup from the project's own
    // downloads; anything else (drafts, pre-releases, macOS-only releases,
    // unrecognised tags, foreign hosts) is not a Windows update.
    static UpdateInfo? Windows(JsonElement release)
    {
        if (release.ValueKind != JsonValueKind.Object)
            return null;
        if (release.TryGetProperty("draft", out var draft) && draft.ValueKind != JsonValueKind.False || release.TryGetProperty("prerelease", out var pre) && pre.ValueKind != JsonValueKind.False)
            return null;
        string tag = release.TryGetProperty("tag_name", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() ?? "" : "";
        if (Parse(tag) is not { } version || tag != "v" + version.ToString(3))
            return null;
        string page = $"https://github.com/{Repository}/releases/tag/{tag}";
        string? setupUrl = null, setupName = null, sumsUrl = null, signatureUrl = null, zipUrl = null, zipName = null;
        long setupBytes = 0, zipBytes = 0;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (release.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            foreach (var asset in assets.EnumerateArray())
            {
                if (asset.ValueKind != JsonValueKind.Object || !asset.TryGetProperty("name", out var n) || n.ValueKind != JsonValueKind.String ||
                   !asset.TryGetProperty("browser_download_url", out var l) || l.ValueKind != JsonValueKind.String)
                    continue;
                string name = n.GetString() ?? "", link = l.GetString() ?? "";
                string setup = AssetName(version, SetupSuffix), zip = AssetName(version, PortableSuffix);
                if (name != setup && name != zip && name != SumsName && name != UpdateSignature.FileName)
                    continue;
                if (!seen.Add(name) || !IsAssetUrl(link, tag, name))
                    return null;
                long size = asset.TryGetProperty("size", out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var length) ? length : 0;
                if (size < 0 || size > MaxAssetBytes)
                    return null;
                if (name == setup)
                { setupUrl = link; setupName = name; setupBytes = size; }
                else if (name == zip)
                { zipUrl = link; zipName = name; zipBytes = size; }
                else if (name == SumsName)
                    sumsUrl = link;
                else
                    signatureUrl = link;
            }
        return setupUrl == null ? null : new(version, tag, page, setupUrl, setupName, setupBytes, sumsUrl) { PortableUrl = zipUrl, PortableName = zipName, PortableBytes = zipBytes, SignatureUrl = signatureUrl };
    }
    public const string PortableSuffix = "-Windows-x64-Portable.zip";
    const string SumsName = "SHA256SUMS.txt";
    const long MaxAssetBytes = 2L * 1024 * 1024 * 1024;
    const int MaxManifestBytes = 64 * 1024;
    const int MaxSignatureBytes = 1024;
    internal static TimeSpan DownloadTimeout { get; set; } = TimeSpan.FromMinutes(10);
    internal static TimeSpan IdleTimeout { get; set; } = TimeSpan.FromSeconds(30);
    static string AssetName(Version version, string suffix) => $"Faemyr-{version.ToString(3)}{suffix}";
    static bool IsAssetUrl(string url, string tag, string name) =>
     string.Equals(url, $"https://github.com/{Repository}/releases/download/{tag}/{name}", StringComparison.Ordinal);
    // Downloads the setup to a private temporary folder and checks it against
    // SHA256SUMS.txt from the same release. Throws if anything does not match.
    public static Task<string> DownloadAsync(UpdateInfo update, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        if (update.SetupUrl == null || update.SetupName == null || update.SumsUrl == null)
            throw new InvalidOperationException("This release has no Windows setup with a checksum.");
        return DownloadVerifiedAsync(update, update.SetupUrl, update.SetupName, update.SetupBytes, SetupSuffix, progress, ct);
    }
    // The same for the portable ZIP.
    public static Task<string> DownloadPortableAsync(UpdateInfo update, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        if (update.PortableUrl == null || update.PortableName == null || update.SumsUrl == null)
            throw new InvalidOperationException("This release has no portable Windows ZIP with a checksum.");
        return DownloadVerifiedAsync(update, update.PortableUrl, update.PortableName, update.PortableBytes, PortableSuffix, progress, ct);
    }
    // Tests point downloads and unpacking at their own folder.
    public static string? DownloadFolderOverride { get; set; }
    public static string DownloadFolder => DownloadFolderOverride ?? System.IO.Path.Combine(System.IO.Path.GetTempPath(), "Faemyr-update");
    internal static string CreateWorkspace()
    {
        string root = Path.GetFullPath(DownloadFolder);
        UpdateFiles.CheckPath(root);
        string folder = Path.Combine(root, "update-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        return folder;
    }
    internal static bool IsWorkspace(string folder)
    {
        string path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        string name = Path.GetFileName(path);
        return name.StartsWith("update-", StringComparison.Ordinal) && Guid.TryParseExact(name[7..], "N", out _) &&
         string.Equals(Path.GetDirectoryName(path), Path.TrimEndingDirectorySeparator(Path.GetFullPath(DownloadFolder)), StringComparison.OrdinalIgnoreCase);
    }
    internal static void DiscardWorkspace(string? folder)
    {
        if (folder != null && IsWorkspace(folder))
            UpdateFiles.TryDeleteTree(folder);
    }
    internal static string ReadChecksum(string manifest, string name)
    {
        var entries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string line in manifest.TrimStart('\uFEFF').Split('\n'))
        {
            if (string.IsNullOrWhiteSpace(line))
                continue;
            var parts = line.TrimEnd('\r').Split([' ', '\t'], 2, StringSplitOptions.RemoveEmptyEntries);
            string file = parts.Length == 2 ? parts[1].TrimStart(' ', '\t') : "";
            if (file.StartsWith('*'))
                file = file[1..];
            if (parts.Length != 2 || !UpdateFiles.ValidHash(parts[0]) || !UpdateFiles.ValidName(file) || !entries.TryAdd(file, parts[0]))
                throw new InvalidDataException("SHA256SUMS.txt contains a malformed or duplicate entry.");
        }
        return entries.TryGetValue(name, out string? expected) ? expected : throw new InvalidDataException($"{name} is not listed in SHA256SUMS.txt.");
    }
    static bool TrustedRedirect(Uri uri) => uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0 && uri.Fragment.Length == 0 &&
     uri.Host is "release-assets.githubusercontent.com" or "objects.githubusercontent.com" or "github-releases.githubusercontent.com";
    static async Task<HttpResponseMessage> GetAsset(HttpClient client, string url, CancellationToken ct)
    {
        var uri = new Uri(url);
        for (int i = 0; i < 5; i++)
        {
            using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
            idle.CancelAfter(IdleTimeout);
            var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, idle.Token).ConfigureAwait(false);
            if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308))
                return response;
            using (response)
            {
                var next = response.Headers.Location;
                if (next == null || !next.IsAbsoluteUri || !TrustedRedirect(next))
                    throw new InvalidDataException("The update download redirected outside GitHub's release service.");
                uri = next;
            }
        }
        throw new InvalidDataException("Too many redirects while downloading the update.");
    }
    static async Task<long> ReadAsset(HttpResponseMessage response, Stream output, long limit, long expected, IProgress<double>? progress, CancellationToken ct)
    {
        response.EnsureSuccessStatusCode();
        long? header = response.Content.Headers.ContentLength;
        if (header > limit || (expected > 0 && header.HasValue && header != expected))
            throw new InvalidDataException("The update download size is invalid.");
        await using var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        byte[] buffer = new byte[81920];
        long done = 0, total = header ?? expected;
        while (true)
        {
            using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
            idle.CancelAfter(IdleTimeout);
            int read = await input.ReadAsync(buffer, idle.Token).ConfigureAwait(false);
            if (read == 0)
                break;
            done += read;
            if (done > limit || (total > 0 && done > total))
                throw new InvalidDataException("The update download exceeded its expected size.");
            await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            if (total > 0)
                progress?.Report((double)done / total);
        }
        if (total > 0 && done != total)
            throw new InvalidDataException("The update download ended early.");
        return done;
    }
    static async Task<string> DownloadVerifiedAsync(UpdateInfo update, string url, string name, long bytes, string suffix, IProgress<double>? progress, CancellationToken ct)
    {
        if (update.Tag != "v" + update.Version.ToString(3) || name != AssetName(update.Version, suffix) || !IsAssetUrl(url, update.Tag, name) ||
           !IsAssetUrl(update.SumsUrl!, update.Tag, SumsName) || bytes < 0 || bytes > MaxAssetBytes)
            throw new InvalidDataException("The update asset is not part of the expected Faemyr release.");
        if (update.SignatureUrl == null || !IsAssetUrl(update.SignatureUrl, update.Tag, UpdateSignature.FileName))
            throw new InvalidDataException("This release has no update signature.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(DownloadTimeout);
        CancellationToken token = timeout.Token;
        using var client = Client(Timeout.InfiniteTimeSpan);
        string? folder = null;
        try
        {
            using var sums = await GetAsset(client, update.SumsUrl!, token).ConfigureAwait(false);
            using var manifest = new MemoryStream();
            await ReadAsset(sums, manifest, MaxManifestBytes, 0, null, token).ConfigureAwait(false);
            // The checksum list is trusted only once its signature checks out.
            using (var signed = await GetAsset(client, update.SignatureUrl, token).ConfigureAwait(false))
            {
                using var signature = new MemoryStream();
                await ReadAsset(signed, signature, MaxSignatureBytes, 0, null, token).ConfigureAwait(false);
                UpdateSignature.Verify(update.Tag, manifest.ToArray(), signature.ToArray());
            }
            string expected = ReadChecksum(new UTF8Encoding(false, true).GetString(manifest.ToArray()), name);
            folder = CreateWorkspace();
            string target = Path.Combine(folder, name), temp = target + ".part";
            using (var response = await GetAsset(client, url, token).ConfigureAwait(false))
            {
                UpdateFiles.RequireSpace(folder, response.Content.Headers.ContentLength ?? bytes);
                await using var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous);
                await ReadAsset(response, output, MaxAssetBytes, bytes, progress, token).ConfigureAwait(false);
                output.Flush(true);
            }
            string actual;
            await using (var file = File.OpenRead(temp))
                actual = Convert.ToHexString(await SHA256.HashDataAsync(file, token).ConfigureAwait(false));
            if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"The downloaded {name} does not match its published checksum.");
            token.ThrowIfCancellationRequested();
            UpdateFiles.Move(temp, target);
            return target;
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested) { throw new IOException("The update download timed out.", ex); }
        finally
        {
            if (folder != null && !File.Exists(Path.Combine(folder, name)))
                UpdateFiles.TryDeleteTree(folder);
        }
    }
}
