using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace Faemyr;

public static class StartupSmokeTests
{
    static T Field<T>(MainWindow main, string key) => (T)typeof(MainWindow).GetField(key, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(main)!;
    public static async Task Run(string directory)
    {
        Directory.CreateDirectory(directory);
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Themes.Load();
        var preferences = PlayerPreferences.Load(Path.Combine(Paths.Data, "player-settings.json"));
        preferences.AutoPlayOnStartup = false;
        PlayerJson.Write(Path.Combine(Paths.Data, "player-settings.json"), preferences);
        // One album makes the gallery visible, as in a real library.
        using (var store = new LibraryStore())
            if (store.Load().Count == 0)
            {
                string song = Path.Combine(directory, "startup-album.flac");
                File.WriteAllText(song, "Metadata fixture; never decoded or played.");
                store.Save(new Track { Path = song, Title = "Startup", Artist = "Test", AlbumArtist = "Test", Album = "Startup album", Seconds = 30, SampleRate = 44100, Bits = 16, Channels = 2, Codec = "flac" });
            }
        var main = new MainWindow { Opacity = 0, ShowActivated = false, ShowInTaskbar = false };
        bool cloakedBeforeFirstFrame = false, renderedWhileCloaked = false;
        main.SourceInitialized += (_, _) => cloakedBeforeFirstFrame = NativeAppearance.IsCloaked(main);
        main.ContentRendered += (_, _) => renderedWhileCloaked = NativeAppearance.IsCloaked(main);
        try
        {
            main.Show();
            for (int i = 0; i < 200 && (!Field<bool>(main, "libraryReady") || !Field<bool>(main, "sessionReady")); i++)
                await Task.Delay(50);
            for (int i = 0; i < 60 && NativeAppearance.IsCloaked(main); i++)
                await Task.Delay(25);
            var target = ((System.Windows.Interop.HwndSource)PresentationSource.FromVisual(main)).CompositionTarget!.BackgroundColor;
            var canvas = ((SolidColorBrush)Application.Current.FindResource("Canvas")).Color;
            bool startupHidden = cloakedBeforeFirstFrame && renderedWhileCloaked && !NativeAppearance.IsCloaked(main) && target == Color.FromRgb(canvas.R, canvas.G, canvas.B);
            File.WriteAllText(Path.Combine(directory, "startup-window.json"), JsonSerializer.Serialize(new { cloakedBeforeFirstFrame, renderedWhileCloaked, RevealedAfterFirstFrame = !NativeAppearance.IsCloaked(main), ClearColor = target.ToString(), Canvas = canvas.ToString() }, new JsonSerializerOptions { WriteIndented = true }));
            if (!startupHidden)
                throw new Exception("The main window was visible before its first themed frame, or stayed hidden afterwards.");
            // While the library loads the whole window is disabled. Default WPF list
            // templates paint white when disabled, so look for any large white surface.
            var root = Field<FrameworkElement>(main, "WindowRoot");
            root.IsEnabled = false;
            main.UpdateLayout();
            static IEnumerable<DependencyObject> Visuals(DependencyObject node)
            { yield return node; for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++) foreach (var child in Visuals(VisualTreeHelper.GetChild(node, i))) yield return child; }
            static Brush? Surface(DependencyObject node) => node switch { System.Windows.Controls.Border b => b.Background, System.Windows.Controls.Panel p => p.Background, System.Windows.Controls.Control c => c.Background, _ => null };
            var white = Visuals(root).OfType<FrameworkElement>().Where(e => e.IsVisible && e.ActualWidth >= 48 && e.ActualHeight >= 48 && Surface(e) is SolidColorBrush { Color: { A: > 200, R: > 235, G: > 235, B: > 235 } }).Select(e => $"{e.GetType().Name}:{e.Name}:{(e.TemplatedParent as FrameworkElement)?.Name}").ToList();
            root.IsEnabled = true;
            main.UpdateLayout();
            File.WriteAllText(Path.Combine(directory, "startup-loading-surfaces.json"), JsonSerializer.Serialize(new { WhiteSurfacesWhileLoading = white }, new JsonSerializerOptions { WriteIndented = true }));
            if (white.Count > 0)
                throw new Exception("White surfaces appear while the library is loading: " + string.Join(", ", white));
            var lyrics = Field<InnerAccentBorder>(main, "LyricsCard");
            double width = lyrics.ActualWidth;
            await Task.Delay(150);
            main.UpdateLayout();
            bool stable = Math.Abs(width - lyrics.ActualWidth) < .1;
            var result = new { LibraryReady = Field<bool>(main, "libraryReady"), SessionReady = Field<bool>(main, "sessionReady"), AudioDeviceStarted = Field<AudioEngine>(main, "audio").DeviceStarted, TrackCount = Field<List<Track>>(main, "library").Count, LyricsVisible = lyrics.IsVisible, LyricsPlainPresentation = lyrics.PlainPresentation, StableLyricsLayout = stable, main.IsVisible, main.ActualWidth, main.ActualHeight };
            File.WriteAllText(Path.Combine(directory, "startup-smoke.json"), JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
            var view = (FrameworkElement)main.Content;
            view.UpdateLayout();
            var bitmap = new RenderTargetBitmap((int)main.ActualWidth, (int)main.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(view);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bitmap));
            using (var file = File.Create(Path.Combine(directory, "startup-preview.png")))
                png.Save(file);
            if (!result.LibraryReady || !result.SessionReady || result.AudioDeviceStarted || !stable)
                throw new Exception("Startup did not become ready with stable layout and no audio output.");
        }
        finally { main.Close(); }
    }
}
