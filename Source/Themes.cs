using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;

namespace Faemyr;

public sealed record ThemeChoice(string Id, string Text) { public string Name => L.T(Text); }
public static class Themes
{
    public static readonly ThemeChoice[] Choices = [new("dark", "Koyu"), new("light", "Açık"), new("warm", "Sıcak"), new("oled", "OLED · Tam siyah")];
    public static string Current { get; private set; } = "dark";
    public static AppearancePreferences Appearance { get; set; } = new();
    public static string AppearancePath => Path.Combine(Paths.Data, "appearance.json");
    public static string DefaultAccent { get; private set; } = "#C8F281";
    // Windows high contrast replaces the palette with the system colors and
    // turns off translucency, blur and artwork backgrounds. Tests can force it.
    internal static bool? HighContrastOverride;
    public static bool HighContrast => HighContrastOverride ?? SystemParameters.HighContrast;
    static readonly Dictionary<string, Color> baseColors = [];
    public static string DefaultColor(string key) { var c = baseColors.GetValueOrDefault(key, Colors.Gray); return $"#{c.R:X2}{c.G:X2}{c.B:X2}"; }
    public static void Load() { Appearance = AppearancePreferences.Load(AppearancePath); try { Apply(JsonSerializer.Deserialize<string>(File.ReadAllText(Path.Combine(Paths.Data, "theme.json"))) ?? "dark"); } catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { Apply("dark"); } }
    public static void Apply(string id)
    {
        if (!Choices.Any(t => t.Id == id))
            id = "dark";
        Current = id;
        string[] names = ["Canvas", "Surface", "PanelSurface", "PlayerSurface", "CaptionSurface", "ControlSurface", "HoverSurface", "SelectedSurface", "Line", "Ink", "Muted", "Accent", "OnAccent", "GlassSurface", "HeaderSurface", "AlternateSurface"];
        string[] values = id switch
        {
            "oled" => ["#000000", "#000000", "#FF000000", "#FF000000", "#000000", "#000000", "#111111", "#181818", "#242424", "#F0F0F0", "#A0A0A0", "#C8F281", "#142015", "#FF000000", "#FF000000", "#12FFFFFF"],
            "light" => ["#F4F3F1", "#FFFFFF", "#E6FFFFFF", "#F2FFFFFF", "#F4F3F1", "#E7E6E3", "#DCDAD7", "#DAD6CF", "#D1CECA", "#191919", "#65615D", "#486129", "#FFFFFF", "#B3F4F3F1", "#D9E9E6E2", "#10101010"],
            "warm" => ["#171310", "#241E19", "#D91D1814", "#ED211B16", "#14110E", "#332B23", "#43382E", "#4A3E31", "#46392F", "#F5EBDE", "#B8AA98", "#E7B776", "#21170C", "#B3171310", "#80312620", "#12FFFFFF"],
            _ => ["#0B0B0B", "#181818", "#D9111111", "#ED181818", "#080808", "#242424", "#303030", "#353535", "#303030", "#F0F0F0", "#A0A0A0", "#C8F281", "#142015", "#B30B0B0B", "#80202020", "#12FFFFFF"]
        };
        // Alternate track rows stay translucent so they read on album artwork and
        // every theme, and remain lighter than the hover and selection surfaces.
        baseColors.Clear();
        for (int i = 0; i < names.Length; i++)
            baseColors[names[i]] = (Color)ColorConverter.ConvertFromString(values[i]);
        baseColors["SidebarSurface"] = baseColors["PanelSurface"];
        baseColors["LyricsSurface"] = baseColors["Surface"];
        baseColors["UpNextSurface"] = baseColors["Surface"];
        baseColors["AlbumTint"] = Color.FromRgb(48, 48, 48);
        DefaultAccent = values[11];
        ApplyAppearance();
    }
    public static void ApplyAppearance()
    {
        Appearance.Validate();
        var accent = (Color)ColorConverter.ConvertFromString(Appearance.Accent ?? DefaultAccent);
        var playing = (Color)ColorConverter.ConvertFromString(Appearance.PlayingColor ?? Appearance.Accent ?? DefaultAccent);
        void Set(string key, Color c)
        { var b = new SolidColorBrush(c); b.Freeze(); Application.Current.Resources[key] = b; }
        Color Custom(string key, Color fallback)
        { if (Current == "oled" && new[] { "Canvas", "SidebarSurface", "PanelSurface", "PlayerSurface", "CaptionSurface", "Surface", "ControlSurface", "GlassSurface", "HeaderSurface", "LyricsSurface", "UpNextSurface", "AlbumTint" }.Contains(key)) return Colors.Black; if (!Appearance.Colors.TryGetValue(key, out string? text)) return fallback; var color = (Color)ColorConverter.ConvertFromString(text); color.A = fallback.A; return color; }
        foreach (var item in baseColors)
            Set(item.Key, Custom(item.Key, item.Value));
        // Resolve the player's translucent theme color once; all three workspace
        // regions then share the same opaque color, without stacking transparency.
        var playerColor = ((SolidColorBrush)Application.Current.Resources["PlayerSurface"]).Color;
        var canvasColor = ((SolidColorBrush)Application.Current.Resources["Canvas"]).Color;
        double playerAlpha = playerColor.A / 255d;
        byte WorkspaceChannel(byte player, byte canvas) => (byte)Math.Round(player * playerAlpha + canvas * (1 - playerAlpha));
        Set("WorkspaceSurface", Color.FromRgb(WorkspaceChannel(playerColor.R, canvasColor.R), WorkspaceChannel(playerColor.G, canvasColor.G), WorkspaceChannel(playerColor.B, canvasColor.B)));
        // Match the visible tone of the thin native caption icons without making
        // the search outline depend on hover, focus, or the user's accent color.
        var captionInk = ((SolidColorBrush)Application.Current.Resources["Ink"]).Color;
        var captionSurface = ((SolidColorBrush)Application.Current.Resources["WorkspaceSurface"]).Color;
        byte CaptionChannel(byte ink, byte surface) => (byte)Math.Round(ink * .75 + surface * .25);
        Set("CaptionInk", Color.FromRgb(CaptionChannel(captionInk.R, captionSurface.R), CaptionChannel(captionInk.G, captionSurface.G), CaptionChannel(captionInk.B, captionSurface.B)));
        // Navigation buttons need a little more separation from their surrounding
        // panels, including when the OLED workspace is almost entirely black.
        var controlColor = ((SolidColorBrush)Application.Current.Resources["ControlSurface"]).Color;
        byte NavigationChannel(byte control, byte ink) => (byte)Math.Round(control * .94 + ink * .06);
        Set("NavigationSurface", Current == "oled" ? Color.FromRgb(38, 38, 38) : Color.FromRgb(NavigationChannel(controlColor.R, captionInk.R), NavigationChannel(controlColor.G, captionInk.G), NavigationChannel(controlColor.B, captionInk.B)));
        Set("Accent", accent);
        Set("PlayingAccent", playing);
        Set("OnAccent", Custom("OnAccent", AppearancePreferences.ForegroundOn(accent)));
        Color PanelFrame(string surfaceKey)
        {
            var surface = ((SolidColorBrush)Application.Current.Resources[surfaceKey]).Color;
            double Brightness(Color color) => (.2126 * color.R + .7152 * color.G + .0722 * color.B) / 255;
            // A white accent on a white card still needs a visible, softly fading rim.
            return Math.Abs(Brightness(accent) - Brightness(surface)) >= .25 ? accent : Brightness(surface) > .5 ? Color.FromRgb(72, 72, 72) : Color.FromRgb(220, 220, 220);
        }
        Set("SidebarFrameAccent", PanelFrame("SidebarSurface"));
        Set("DetailFrameAccent", PanelFrame("PanelSurface"));
        Set("PlayerFrameAccent", PanelFrame("Surface"));
        Set("ListFrameAccent", PanelFrame("GlassSurface"));
        // The background is already blurred at the workspace level. Tint only the
        // module surfaces so their contents and the softly fading rims remain opaque.
        foreach (var (key, source, alpha) in new[] { ("ModuleSidebarSurface", "SidebarSurface", .75), ("ModuleDetailSurface", "PanelSurface", .75), ("ModulePlayerSurface", "Surface", .75), ("ModuleLyricsSurface", "LyricsSurface", .28), ("ModuleUpNextSurface", "UpNextSurface", .28) })
        {
            var original = (SolidColorBrush)Application.Current.Resources[source];
            if (!Appearance.ModuleTransparency)
            { Application.Current.Resources[key] = original; continue; }
            // Nested cards sit on the sidebar tint; the combined opacity is about 82%.
            var color = original.Color;
            color.A = (byte)Math.Round(255 * alpha);
            Set(key, color);
        }
        foreach (string key in new[] { "VisualizerAccent", "LyricsAccent", "RatingAccent" })
            Set(key, Custom(key, accent));
        // Album page buttons: a translucent tint of the text color, so they read as
        // glass on the album background in every theme.
        var heroInk = ((SolidColorBrush)Application.Current.Resources["Ink"]).Color;
        Set("HeroControlSurface", Color.FromArgb(26, heroInk.R, heroInk.G, heroInk.B));
        Set("HeroControlHover", Color.FromArgb(46, heroInk.R, heroInk.G, heroInk.B));
        Set("HeroControlLine", Color.FromArgb(36, heroInk.R, heroInk.G, heroInk.B));
        var canvas = Custom("GlassSurface", ((SolidColorBrush)Application.Current.Resources["Canvas"]).Color);
        canvas.A = (byte)Math.Round(Appearance.ListOpacity * 255 / 100);
        Set("GlassSurface", canvas);
        Application.Current.Resources["ListBlurRadius"] = Appearance.BlurRadius;
        if (HighContrast)
            ApplyHighContrast(Set);
        else
        { Set("ControlOutline", Colors.Transparent); Set("SelectionOutline", Colors.Transparent); Application.Current.Resources["ControlOutlineThickness"] = new Thickness(0); Application.Current.Resources["SelectionOutlineThickness"] = new Thickness(0); }
    }
    // Every surface takes the Windows window color and all text the window text
    // color, so their contrast is the one the user chose. Accents use the system
    // highlight pair. Buttons get a visible outline and selected rows a border,
    // because hover and selection fills would disappear on a single background.
    static void ApplyHighContrast(Action<string, Color> set)
    {
        var window = SystemColors.WindowColor;
        var text = SystemColors.WindowTextColor;
        var highlight = SystemColors.HighlightColor;
        var onHighlight = SystemColors.HighlightTextColor;
        foreach (string key in new[] { "Canvas", "Surface", "PanelSurface", "PlayerSurface", "CaptionSurface", "ControlSurface", "HoverSurface", "SelectedSurface", "GlassSurface", "HeaderSurface", "AlternateSurface", "SidebarSurface", "LyricsSurface", "UpNextSurface", "AlbumTint", "WorkspaceSurface", "NavigationSurface", "ModuleSidebarSurface", "ModuleDetailSurface", "ModulePlayerSurface", "ModuleLyricsSurface", "ModuleUpNextSurface", "HeroControlSurface", "HeroControlHover" })
            set(key, window);
        foreach (string key in new[] { "Ink", "Muted", "CaptionInk", "Line", "ControlOutline", "HeroControlLine" })
            set(key, text);
        foreach (string key in new[] { "Accent", "PlayingAccent", "VisualizerAccent", "LyricsAccent", "RatingAccent", "SidebarFrameAccent", "DetailFrameAccent", "PlayerFrameAccent", "ListFrameAccent", "SelectionOutline" })
            set(key, highlight);
        set("OnAccent", onHighlight);
        Application.Current.Resources["ListBlurRadius"] = 0d;
        Application.Current.Resources["ControlOutlineThickness"] = new Thickness(1);
        Application.Current.Resources["SelectionOutlineThickness"] = new Thickness(2);
    }
    public static void Save() { Directory.CreateDirectory(Paths.Data); string path = Path.Combine(Paths.Data, "theme.json"); File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(Current)); File.Move(path + ".tmp", path, true); }
}
public partial class MainWindow
{
    void InitializeThemes()
    {
        UpdateAccentControls();
        SystemParameters.StaticPropertyChanged += SystemContrastChanged;
        Closed += (_, _) => SystemParameters.StaticPropertyChanged -= SystemContrastChanged;
    }
    // Turning Windows high contrast on or off takes effect at once.
    void SystemContrastChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(SystemParameters.HighContrast))
            return;
        Dispatcher.BeginInvoke(() => { if (closed) return; Themes.ApplyAppearance(); backdropKey = null; UpdatePageBackdrop(); });
    }
    void UpdateAccentControls()
    {
        ShuffleButton.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, order.Shuffle ? "Accent" : "Ink");
        RepeatButton.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, order.Repeat == RepeatMode.Off ? "Ink" : "Accent");
        ShuffleActiveDot.Visibility = order.Shuffle ? Visibility.Visible : Visibility.Hidden;
        RepeatActiveDot.Visibility = order.Repeat != RepeatMode.Off ? Visibility.Visible : Visibility.Hidden;
        System.Windows.Automation.AutomationProperties.SetItemStatus(ShuffleButton, L.T(order.Shuffle ? "açık" : "kapalı"));
        System.Windows.Automation.AutomationProperties.SetItemStatus(RepeatButton, L.T(order.Repeat == RepeatMode.Off ? "kapalı" : order.Repeat == RepeatMode.All ? "tüm kuyruk" : "tek parça"));
    }
}
