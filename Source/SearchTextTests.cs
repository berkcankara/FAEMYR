using System.Globalization;
using System.IO;
using System.Text.Json;
namespace Faemyr;
// Offline search tests under a Turkish UI culture, where culture-aware
// ignore-case comparison treats I/ı and İ/i as different letters.
public static class SearchTextTests
{
    public static async Task Run(string directory)
    {
        Directory.CreateDirectory(directory);
        var results = new List<object>();
        bool allPassed = true;
        void Check(bool passed, string name)
        { results.Add(new { name, passed }); allPassed &= passed; }
        var priorCulture = CultureInfo.CurrentCulture;
        var priorUi = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = new CultureInfo("tr-TR");
            Check(!"EGOIST".Contains("egoist", StringComparison.CurrentCultureIgnoreCase), "Cause reproduced: Turkish culture ignore-case does not match EGOIST with egoist");
            var egoist = new Track { Path = @"C:\Music\EGOIST\Extra Terrestrial Biological Entities\01.flac", Title = "Extra Terrestrial Biological Entities", Artist = "EGOIST", AlbumArtist = "EGOIST", Album = "Extra Terrestrial Biological Entities" };
            var istanbul = new Track { Path = @"C:\Music\x.flac", Title = "İSTANBUL", Artist = "Kırmızı Işık", AlbumArtist = "Kırmızı Işık", Album = "ılık" };
            var other = new Track { Path = @"C:\Music\y.flac", Title = "Other", Artist = "Someone", AlbumArtist = "Someone", Album = "Else" };
            Track[] library = [egoist, istanbul, other];
            string[] Find(string query)
            { var match = TrackQuery.Compile(query, null, out string error); if (error.Length > 0) throw new Exception(error); return library.Where(match).Select(t => t.Title).ToArray(); }
            Check(Find("egoist").SequenceEqual([egoist.Title]), "Lowercase egoist finds EGOIST");
            Check(Find("EGOIST").SequenceEqual([egoist.Title]) && Find("Egoist").SequenceEqual([egoist.Title]), "Uppercase and mixed-case queries find EGOIST");
            Check(Find("artist:egoist").SequenceEqual([egoist.Title]) && Find("album:\"extra terrestrial\"").SequenceEqual([egoist.Title]), "Field filters match regardless of case");
            Check(Find("-artist:egoist").Length == 2, "Exclusion uses the same matching");
            Check(Find("istanbul").SequenceEqual([istanbul.Title]) && Find("İstanbul").SequenceEqual([istanbul.Title]) && Find("ISTANBUL").SequenceEqual([istanbul.Title]), "Dotted İ titles are found with i, İ or I");
            Check(Find("kirmizi işik").SequenceEqual([istanbul.Title]) && Find("KIRMIZI").SequenceEqual([istanbul.Title]) && Find("album:ILIK").SequenceEqual([istanbul.Title]), "Dotless ı matches i and I, including typing without a Turkish keyboard");
            Check(Find("egoistx").Length == 0 && Find("format:flac").Length == 3, "Non-matching text still excludes; other filters unchanged");
            var cards = ArtistCatalog.Cards(library, "egoist");
            Check(cards.Count == 1 && cards[0].Name == "EGOIST", "Artist card search finds EGOIST");
            Check(SearchText.Fold("ÇĞÖŞÜ Straße") == "çğöşü straße" && SearchText.Contains("Şarkı", "ŞARKI") && !SearchText.Contains("Şarkı", "sarki"), "Other letters use plain case folding; accents are not stripped");
        }
        finally { CultureInfo.CurrentCulture = priorCulture; CultureInfo.CurrentUICulture = priorUi; }
        await File.WriteAllTextAsync(Path.Combine(directory, "search-text-results.json"), JsonSerializer.Serialize(new { version = AppBrand.Version, passed = allPassed, results }, new JsonSerializerOptions { WriteIndented = true }));
        if (!allPassed)
            throw new Exception("Search tests failed; see search-text-results.json");
    }
}
