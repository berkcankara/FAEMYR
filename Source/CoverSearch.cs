using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Faemyr;

public sealed record CoverCandidate(string Id, string Title, string Artist, string Year, string Kind);
// Album cover lookup, run only when the user asks for one album. MusicBrainz
// receives the album and artist name; Cover Art Archive serves the images.
public sealed class CoverArtClient : IDisposable
{
    readonly HttpClient client; readonly bool injected;
    public static bool Offline => Environment.GetEnvironmentVariable("FAEMYR_COVER_ART_OFFLINE") == "1";
    public List<string> Requests { get; } = [];
    public CoverArtClient(HttpMessageHandler? handler = null)
    {
        injected = handler != null;
        client = handler == null ? new HttpClient(new HttpClientHandler { AllowAutoRedirect = true, AutomaticDecompression = DecompressionMethods.All }) : new HttpClient(handler);
        client.Timeout = TimeSpan.FromSeconds(20);
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"Faemyr/{AppBrand.Version} ( https://github.com/berkcankara/FAEMYR )");
    }
    static string Escape(string value)
    {
        var text = new System.Text.StringBuilder();
        foreach (char c in value.Trim())
        { if ("+-&|!(){}[]^\"~*?:\\/".Contains(c)) text.Append('\\'); text.Append(c); }
        return text.ToString();
    }
    async Task<HttpResponseMessage> Get(string url, CancellationToken ct)
    {
        if (Offline && !injected)
            throw new IOException(L.T("Bu çalıştırmada ağ kapalı."));
        Requests.Add(url);
        return await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
    }
    public static string SearchUrl(string album, string artist)
    {
        string query = $"releasegroup:\"{Escape(album)}\"" + (artist.Trim().Length > 0 ? $" AND artist:\"{Escape(artist)}\"" : "");
        return "https://musicbrainz.org/ws/2/release-group/?fmt=json&limit=12&query=" + Uri.EscapeDataString(query);
    }
    public async Task<List<CoverCandidate>> Search(string album, string artist, CancellationToken ct)
    {
        using var response = await Get(SearchUrl(album, artist), ct);
        if (response.StatusCode == HttpStatusCode.ServiceUnavailable || (int)response.StatusCode == 429)
            throw new IOException(L.T("MusicBrainz şu an yoğun; biraz sonra yeniden dene."));
        if (!response.IsSuccessStatusCode)
            throw new IOException(L.F("MusicBrainz yanıt vermedi ({0}).", (int)response.StatusCode));
        using var doc = JsonDocument.Parse(await ReadLimited(response, 4 * 1024 * 1024, L.T("MusicBrainz yanıtı çok büyük."), ct));
        var list = new List<CoverCandidate>();
        if (!doc.RootElement.TryGetProperty("release-groups", out var groups) || groups.ValueKind != JsonValueKind.Array)
            return list;
        foreach (var group in groups.EnumerateArray())
        {
            string id = group.TryGetProperty("id", out var value) ? value.GetString() ?? "" : "";
            if (!Guid.TryParse(id, out _))
                continue;
            string title = group.TryGetProperty("title", out var t) ? t.GetString() ?? "" : "";
            string year = group.TryGetProperty("first-release-date", out var d) && d.GetString() is { Length: >= 4 } date ? date[..4] : "";
            string kind = group.TryGetProperty("primary-type", out var k) ? k.GetString() ?? "" : "";
            string credit = "";
            if (group.TryGetProperty("artist-credit", out var credits) && credits.ValueKind == JsonValueKind.Array)
                foreach (var c in credits.EnumerateArray())
                    credit += (c.TryGetProperty("name", out var n) ? n.GetString() : "") + (c.TryGetProperty("joinphrase", out var j) ? j.GetString() : "");
            list.Add(new(id, title, credit, year, kind));
        }
        return list;
    }
    // The callers show IOException messages, so size and time errors are reported
    // as one. HttpClient.Timeout ends at the headers; the body gets its own limit.
    async Task<byte[]> ReadLimited(HttpResponseMessage response, int maximum, string tooLarge, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(client.Timeout);
        try
        { return await HttpLimits.ReadBytesAsync(response.Content, maximum, tooLarge, deadline.Token); }
        catch (InvalidDataException ex) { throw new IOException(ex.Message, ex); }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested) { throw new IOException(L.T("Sunucu yanıtı zamanında göndermedi."), ex); }
    }
    public static string ImageUrl(string id, int size) => $"https://coverartarchive.org/release-group/{id}/front" + (size > 0 ? "-" + size : "");
    // Returns the image, or null when the release group has no front cover.
    public async Task<byte[]?> Image(string id, int size, CancellationToken ct)
    {
        using var response = await Get(ImageUrl(id, size), ct);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;
        if (!response.IsSuccessStatusCode)
            throw new IOException(L.F("Cover Art Archive yanıt vermedi ({0}).", (int)response.StatusCode));
        var bytes = await ReadLimited(response, 32 * 1024 * 1024, L.T("Kapak görseli çok büyük."), ct);
        bool jpeg = bytes.Length > 3 && bytes[0] == 0xFF && bytes[1] == 0xD8, png = bytes.Length > 8 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47;
        return jpeg || png ? bytes : throw new IOException(L.T("Gelen dosya bir görsel değil."));
    }
    public void Dispose() => client.Dispose();
}

public partial class MainWindow
{
    internal Func<HttpMessageHandler>? coverArtHandler; internal Window? lastCoverSearch;
    static BitmapImage? ImageFromBytes(byte[] bytes, int width)
    {
        try
        { var image = new BitmapImage(); image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad; image.DecodePixelWidth = width; image.StreamSource = new MemoryStream(bytes); image.EndInit(); image.Freeze(); return image; }
        catch (Exception ex) when (ex is IOException or NotSupportedException or ArgumentException or FormatException) { return null; }
    }
    // Uses downloaded image bytes as the album's cover inside Faemyr only.
    internal (string Message, bool Ok) ApplyAlbumCover(string key, byte[] image)
    {
        var tracks = library.Where(t => t.AlbumKey == key).ToList();
        if (tracks.Count == 0)
            return (L.T("Albüm arşivde bulunamadı."), false);
        string temp = Path.Combine(Path.GetTempPath(), "faemyr-cover-" + Guid.NewGuid().ToString("N") + ".img");
        try
        { File.WriteAllBytes(temp, image); var (message, ok) = SaveAppTags(tracks, new TagValues { Cover = temp }); return ok ? (L.T("Kapak bu albüm için Faemyr'de kullanılıyor; müzik dosyaları değişmedi."), true) : (message, false); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return (L.T("Kapak kaydedilemedi: ") + ex.Message, false); }
        finally { try { File.Delete(temp); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }
    }
    void FindAlbumCover(string key)
    {
        var first = library.FirstOrDefault(t => t.AlbumKey == key);
        if (first == null)
            return;
        var window = new Window { Title = L.T("Albüm kapağı ara"), Owner = this, Width = 760, Height = 720, MinWidth = 560, MinHeight = 520, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false };
        window.SetResourceReference(BackgroundProperty, "Canvas");
        window.SetResourceReference(ForegroundProperty, "Ink");
        AutomationProperties.SetAutomationId(window, "CoverSearch");
        lastCoverSearch = window;
        var root = new Grid { Margin = new Thickness(26, 22, 26, 20) };
        foreach (var height in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto })
            root.RowDefinitions.Add(new() { Height = height });
        window.Content = root;
        var head = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
        root.Children.Add(head);
        head.Children.Add(new TextBlock { Text = window.Title, FontSize = 24, FontWeight = FontWeights.Bold });
        var privacy = new Border { CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 12, 14, 12), Margin = new Thickness(0, 10, 0, 0) };
        privacy.SetResourceReference(Border.BackgroundProperty, "ControlSurface");
        privacy.Child = MutedText(L.T("Ara'ya bastığında yalnızca aşağıdaki albüm adı ve sanatçı adı MusicBrainz'e gönderilir; bulunan kapaklar Cover Art Archive'dan indirilir. Dosya adları, klasörler veya arşivinle ilgili başka bir bilgi gönderilmez. Seçtiğin kapak yalnızca Faemyr'de kullanılır; müzik dosyalarına yazılmaz ve Etiket geçmişi'nden geri alınabilir."), 12.5);
        head.Children.Add(privacy);
        var query = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        Grid.SetRow(query, 1);
        root.Children.Add(query);
        foreach (var width in new[] { new GridLength(1, GridUnitType.Star), new GridLength(12), new GridLength(1, GridUnitType.Star), new GridLength(12), GridLength.Auto })
            query.ColumnDefinitions.Add(new() { Width = width });
        var album = new TextBox { Text = first.Album, MaxLength = 300 };
        AutomationProperties.SetName(album, L.T("Albüm"));
        AutomationProperties.SetAutomationId(album, "CoverAlbum");
        query.Children.Add(album);
        var artist = new TextBox { Text = first.AlbumArtist, MaxLength = 300 };
        AutomationProperties.SetName(artist, L.T("Sanatçı"));
        AutomationProperties.SetAutomationId(artist, "CoverArtist");
        Grid.SetColumn(artist, 2);
        query.Children.Add(artist);
        var search = new Button { Content = L.T("Ara"), Height = 38, Padding = new Thickness(18, 0, 18, 0), Margin = new Thickness(0), IsDefault = true };
        search.SetResourceReference(Control.BackgroundProperty, "Accent");
        search.SetResourceReference(Control.ForegroundProperty, "OnAccent");
        Grid.SetColumn(search, 4);
        query.Children.Add(search);
        AutomationProperties.SetAutomationId(search, "CoverSearchButton");
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Grid.SetRow(scroll, 2);
        root.Children.Add(scroll);
        var results = new WrapPanel();
        scroll.Content = results;
        AutomationProperties.SetAutomationId(results, "CoverResults");
        var status = MutedText(L.T("Henüz arama yapılmadı."), 12.5, new Thickness(0, 12, 0, 0));
        Grid.SetRow(status, 3);
        root.Children.Add(status);
        AutomationProperties.SetAutomationId(status, "CoverStatus");
        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        Grid.SetRow(footer, 4);
        root.Children.Add(footer);
        var close = new Button { Content = L.T("Kapat"), IsCancel = true, Height = 40 };
        footer.Children.Add(close);
        var use = new Button { Content = L.T("Bu kapağı kullan"), Height = 40, Margin = new Thickness(0), IsEnabled = false };
        use.SetResourceReference(Control.BackgroundProperty, "Accent");
        use.SetResourceReference(Control.ForegroundProperty, "OnAccent");
        footer.Children.Add(use);
        AutomationProperties.SetAutomationId(use, "CoverUse");
        var cancel = new CancellationTokenSource();
        window.Closed += (_, _) => cancel.Cancel();
        CoverArtClient Client() => new(coverArtHandler?.Invoke());
        string? selected = null;
        Button? selectedButton = null;
        search.Click += async (_, _) =>
        {
            if (album.Text.Trim().Length == 0)
            { status.Text = L.T("Albüm adı boş olamaz."); return; }
            search.IsEnabled = use.IsEnabled = false;
            selected = null;
            selectedButton = null;
            results.Children.Clear();
            status.Text = L.T("MusicBrainz'de aranıyor…");
            try
            {
                using var client = Client();
                var found = await client.Search(album.Text, artist.Text, cancel.Token);
                if (found.Count == 0)
                { status.Text = L.T("Eşleşen albüm bulunamadı. Albüm veya sanatçı adını değiştirip yeniden deneyebilirsin."); return; }
                status.Text = L.F("{0} sonuç bulundu; kapaklar yükleniyor…", found.Count);
                int shown = 0;
                foreach (var candidate in found)
                {
                    byte[]? thumb;
                    try
                    { thumb = await client.Image(candidate.Id, 250, cancel.Token); }
                    catch (IOException) { thumb = null; }
                    if (thumb == null || ImageFromBytes(thumb, 200) is not { } image)
                        continue;
                    shown++;
                    var card = new StackPanel { Width = 168 };
                    card.Children.Add(new Border { Width = 168, Height = 168, CornerRadius = new CornerRadius(8), ClipToBounds = true, Child = new Image { Source = image, Stretch = Stretch.UniformToFill } });
                    card.Children.Add(new TextBlock { Text = candidate.Title, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 8, 0, 2) });
                    card.Children.Add(MutedText(string.Join(" · ", new[] { candidate.Artist, candidate.Year, candidate.Kind }.Where(s => s.Length > 0)), 11.5));
                    var button = new Button { Content = card, Padding = new Thickness(8), Margin = new Thickness(0, 0, 10, 10), Background = Brushes.Transparent, BorderThickness = new Thickness(2), Tag = candidate.Id, ToolTip = candidate.Title };
                    AutomationProperties.SetName(button, candidate.Title);
                    button.Click += (_, _) => { if (selectedButton != null) selectedButton.BorderBrush = Brushes.Transparent; selected = candidate.Id; selectedButton = button; button.SetResourceReference(Control.BorderBrushProperty, "Accent"); use.IsEnabled = true; };
                    button.BorderBrush = Brushes.Transparent;
                    results.Children.Add(button);
                }
                status.Text = shown == 0 ? L.T("Bulunan albümlerin Cover Art Archive'da kapağı yok.") : L.F("{0} kapak bulundu. Birini seçip “Bu kapağı kullan”a bas.", shown);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) when (ex is IOException or HttpRequestException or JsonException) { status.Text = ex.Message; }
            finally { if (!cancel.IsCancellationRequested) { await Task.Delay(1100); search.IsEnabled = true; } }
        };
        use.Click += async (_, _) =>
        {
            if (selected == null || tagWorkBusy)
                return;
            use.IsEnabled = search.IsEnabled = false;
            status.Text = L.T("Kapak indiriliyor…");
            try
            {
                using var client = Client();
                byte[]? image = null;
                foreach (int size in new[] { 1200, 500, 0 })
                { image = await client.Image(selected, size, cancel.Token); if (image != null) break; }
                if (image == null)
                { status.Text = L.T("Bu albümün büyük kapağı indirilemedi."); return; }
                var (message, ok) = ApplyAlbumCover(key, image);
                status.Text = message;
                Status.Text = message;
                if (ok && window.IsVisible)
                    window.DialogResult = true;
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) when (ex is IOException or HttpRequestException) { status.Text = ex.Message; }
            finally { if (!cancel.IsCancellationRequested) { use.IsEnabled = selected != null; search.IsEnabled = true; } }
        };
        if (showTagEditor != null)
            showTagEditor(window);
        else
            window.ShowDialog();
    }
}
