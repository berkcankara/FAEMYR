using System.IO;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Faemyr;
// Development aid (--settings-capture <dir>): renders every settings category
// to a PNG, in several languages, themes and window widths, and lists the
// visible texts, so the settings layout can be reviewed without opening the
// window by hand. Uses isolated data; never plays audio.
public static class SettingsCapture
{
    static T Field<T>(MainWindow window, string name) => (T)typeof(MainWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
    static object? Call(MainWindow window, string name, params object[] args) => typeof(MainWindow).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, args);
    static IEnumerable<DependencyObject> Visual(DependencyObject root) { yield return root; for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++) foreach (var c in Visual(VisualTreeHelper.GetChild(root, i))) yield return c; }
    static void Shot(string path, FrameworkElement element, double height)
    {
        height = Math.Ceiling(Math.Max(1, height));
        double width = Math.Ceiling(element.ActualWidth);
        var bitmap = new RenderTargetBitmap((int)width, (int)height, 96, 96, PixelFormats.Pbgra32);
        var bounds = new DrawingVisual();
        using (var dc = bounds.RenderOpen())
        { dc.DrawRectangle((Brush)Application.Current.Resources["Canvas"], null, new Rect(0, 0, width, height)); dc.DrawRectangle(new VisualBrush(element) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0, 0, width, height) }, null, new Rect(0, 0, width, height)); }
        bitmap.Render(bounds);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        encoder.Save(file);
    }
    public static async Task Run(string directory)
    {
        Directory.CreateDirectory(directory);
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Themes.Load();
        MainWindow? window = null;
        try
        {
            var tracks = Enumerable.Range(1, 6).Select(i => { string path = Path.Combine(directory, $"t{i}.flac"); File.WriteAllText(path, "Metadata fixture, never decoded or played."); return new Track { Path = path, Title = "Track " + i, Artist = i < 4 ? "Alpha" : "Beta", AlbumArtist = i < 4 ? "Alpha" : "Beta", Album = i < 4 ? "One" : "Two", Number = (uint)i, Seconds = 60, SampleRate = 44100, Bits = 16, Channels = 2, Codec = "flac" }; }).ToList();
            using (var db = new LibraryStore())
                db.SaveMany(tracks);
            var texts = new StringBuilder();
            foreach (var (language, theme, width, full) in new[] { ("tr", "dark", 1060.0, true), ("en", "light", 1060.0, true), ("tr", "oled", 820.0, false), ("tr", "light", 820.0, false) })
            {
                L.Apply(language);
                Themes.Apply(theme);
                window = new MainWindow { Opacity = 0, ShowInTaskbar = false, Width = 1500, Height = 900 };
                window.Show();
                for (int i = 0; i < 400 && !Field<bool>(window, "sessionReady"); i++)
                    await Task.Delay(10);
                Call(window, "OpenSettings", "general");
                var dialog = Field<Window?>(window, "settingsWindow")!;
                string prefix = $"{language}-{theme}-{width:0}";
                dialog.MaxHeight = double.PositiveInfinity;
                dialog.Width = width;
                dialog.Height = 860;
                dialog.UpdateLayout();
                await Task.Delay(50);
                dialog.UpdateLayout();
                Shot(Path.Combine(directory, prefix + "-00-window.png"), (FrameworkElement)dialog.Content, ((FrameworkElement)dialog.Content).ActualHeight);
                var navigation = Visual(dialog).OfType<Button>().Where(b => AutomationProperties.GetAutomationId(b).StartsWith("SettingsNav_")).ToList();
                int index = 1;
                foreach (var button in navigation)
                {
                    string id = AutomationProperties.GetAutomationId(button)[12..];
                    button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    dialog.UpdateLayout();
                    var page = Visual(dialog).OfType<SettingsPage>().First(p => p.Visibility == Visibility.Visible);
                    if (full && page.Advanced != null)
                        page.Advanced.Expanded = true;
                    // Open every "Details" link on the full captures so their texts can be reviewed.
                    if (full)
                        foreach (var link in Visual(page).OfType<Button>().Where(b => b.Content is string s && s == L.T("Ayrıntılar")).ToList())
                            link.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    dialog.UpdateLayout();
                    await Task.Delay(30);
                    dialog.UpdateLayout();
                    Shot(Path.Combine(directory, $"{prefix}-{index:00}-{id}.png"), page, page.ActualHeight);
                    if (full)
                    {
                        texts.AppendLine($"===== {prefix} {id} ({AutomationProperties.GetName(button)}) height={page.ActualHeight:0}");
                        foreach (var node in Visual(page).OfType<FrameworkElement>().Where(e => e.IsVisible))
                        {
                            string? line = node switch { TextBlock t when t.Text.Length > 0 => "T " + t.Text, ToggleButton t => (t is CheckBox ? "[x] " : "(o) ") + (t.Content as string ?? AutomationProperties.GetName(t)), Button b when b.Content is string s => "<" + s + ">", TextBox b => "[text] " + AutomationProperties.GetName(b), ComboBox c => "[combo] " + AutomationProperties.GetName(c) + " = " + (c.SelectedItem?.ToString() ?? ""), Slider s => "[slider] " + AutomationProperties.GetName(s) + " = " + s.Value.ToString("0.##"), _ => null };
                            if (line != null)
                                texts.AppendLine(line.Replace("\n", " / "));
                        }
                    }
                    index++;
                }
                dialog.Close();
                window.Close();
                window = null;
            }
            File.WriteAllText(Path.Combine(directory, "settings-texts.txt"), texts.ToString());
        }
        finally { L.Apply("tr"); foreach (var w in Application.Current.Windows.OfType<Window>().ToList()) w.Close(); }
    }
}
