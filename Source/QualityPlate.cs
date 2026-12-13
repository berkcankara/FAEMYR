using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Faemyr;
// Album resolution tiers shown on the album page as a brushed-metal rim around
// the format pill: bronze up to 16-bit / 48 kHz, gold from 24-bit / 192 kHz (and
// DSD), silver in between. Lossy files and missing format data get the plain
// glass rim of the buttons below.
public enum QualityTier { None, Bronze, Silver, Gold }
public static class QualityTiers
{
    static readonly string[] Lossy = ["mp3", "mp2", "aac", "vorbis", "opus", "wma", "ac3", "eac3"];
    public static QualityTier Of(Track track)
    {
        if (track.IsDsd)
            return QualityTier.Gold;
        if (Lossy.Any(c => track.Codec.StartsWith(c, StringComparison.OrdinalIgnoreCase)) || track.WavPackMode.Contains("lossy", StringComparison.OrdinalIgnoreCase))
            return QualityTier.None;
        if (track.Bits <= 0 || track.SampleRate <= 0)
            return QualityTier.None;
        if (track.Bits >= 24 && track.SampleRate >= 192000)
            return QualityTier.Gold;
        if (track.Bits <= 16 && track.SampleRate <= 48000)
            return QualityTier.Bronze;
        return QualityTier.Silver;
    }
    // The plate shows what every track of the album reaches.
    public static QualityTier Of(IEnumerable<Track> tracks) => tracks.Select(Of).DefaultIfEmpty(QualityTier.None).Min();
    public static string Name(QualityTier tier) => tier switch { QualityTier.Bronze => L.T("Bronz"), QualityTier.Silver => L.T("Gümüş"), QualityTier.Gold => L.T("Altın"), _ => "" };
    public static string Description(QualityTier tier) => tier switch { QualityTier.Bronze => L.T("Bronz · 16 bit / 48 kHz'e kadar"), QualityTier.Silver => L.T("Gümüş · 16 bit / 48 kHz üzeri, 24 bit / 192 kHz altı"), QualityTier.Gold => L.T("Altın · 24 bit / 192 kHz ve üzeri veya DSD"), _ => "" };
}
public static class QualityPlate
{
    public const double RimThickness = 2;
    static Color C(string hex) => (Color)ColorConverter.ConvertFromString(hex);
    // The rim: a metal gradient whose highlights fall in soft bands along the
    // pill. A smooth gradient keeps the thin curve clean at 100 % scaling, where
    // a brushed texture turned into pixel noise. Built once per tier, frozen.
    static Brush Rim(string[] metal)
    {
        double[] offsets = [0, .18, .34, .5, .68, .85, 1];
        var stops = new GradientStopCollection();
        for (int i = 0; i < metal.Length; i++)
            stops.Add(new GradientStop(C(metal[i]), offsets[i]));
        var brush = new LinearGradientBrush(stops, new Point(0, 0), new Point(1, .6));
        brush.Freeze();
        return brush;
    }
    static readonly Brush bronze = Rim(["#7A4425", "#C08457", "#E8B98C", "#A8693F", "#D39A6B", "#8F5530", "#6A3A1E"]);
    static readonly Brush silver = Rim(["#8D939B", "#D7DCE2", "#F7F9FB", "#BFC5CC", "#E6EAEE", "#A3AAB2", "#7E858D"]);
    static readonly Brush gold = Rim(["#A07A1F", "#E9C866", "#FFF0B0", "#D4AF45", "#F3DA88", "#B8902F", "#8C6A1A"]);
    public static Brush? For(QualityTier tier) => tier switch { QualityTier.Bronze => bronze, QualityTier.Silver => silver, QualityTier.Gold => gold, _ => null };
}
public partial class MainWindow
{
    QualityTier albumQualityTier;
    // The pill always matches the glass buttons below it; only its rim changes.
    // The metal rim is a stroked shape rather than the border, so its width stays
    // even around the curves; its radius comes from UiAlbumRimRadius (the pill's
    // radius less half the stroke), so it never depends on when layout runs.
    void ApplyQualityPlate(QualityTier tier)
    {
        albumQualityTier = tier;
        var rim = Themes.HighContrast ? null : QualityPlate.For(tier);
        AutomationProperties.SetItemStatus(AlbumQualityBadge, QualityTiers.Name(tier));
        if (rim == null)
        { AlbumQualityBadge.SetResourceReference(Border.BorderBrushProperty, "HeroControlLine"); AlbumQualityBadge.BorderThickness = new Thickness(1); AlbumQualityRim.Stroke = null; AlbumQualityRim.Visibility = Visibility.Collapsed; return; }
        AlbumQualityBadge.BorderThickness = new Thickness(0);
        AlbumQualityRim.Stroke = rim;
        AlbumQualityRim.StrokeThickness = QualityPlate.RimThickness;
        AlbumQualityRim.Visibility = Visibility.Visible;
    }
}
