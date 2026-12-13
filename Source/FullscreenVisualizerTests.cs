using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace Faemyr;
// Fullscreen visualizer. Synthetic samples and metadata-only fixtures; no audio device is opened.
public static class FullscreenVisualizerTests
{
    static T Field<T>(MainWindow window, string name) => (T)typeof(MainWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
    static object? Call(MainWindow window, string name, params object[] args) => typeof(MainWindow).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, args);
    static void Set(MainWindow window, string name, object? value) => typeof(MainWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, value);
    static double Clock() => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
    // The value an opacity animation is heading to, independent of its progress.
    static double Target(UIElement element) => (double)element.GetAnimationBaseValue(UIElement.OpacityProperty);
    // Kick drum every half second, a chord and a little noise for the treble.
    sealed class Music
    {
        readonly Random random = new(7); long frame; public const int Rate = 48000;
        public void Fill(float[] left, float[] right, int count, double gain = 1)
        {
            for (int i = 0; i < count; i++, frame++)
            {
                double t = (double)frame / Rate, beat = t % .5;
                double kick = Math.Sin(2 * Math.PI * (55 + 90 * Math.Exp(-beat * 30)) * beat) * Math.Exp(-beat * 9) * .8;
                double chord = (Math.Sin(2 * Math.PI * 220 * t) + Math.Sin(2 * Math.PI * 277 * t) + Math.Sin(2 * Math.PI * 330 * t)) * .08 * (1 + .5 * Math.Sin(t * .7));
                double hat = (random.NextDouble() * 2 - 1) * .05 * Math.Exp(-(t % .25) * 40);
                left[i] = (float)((kick + chord + hat) * gain);
                right[i] = (float)((kick + chord * .8 - hat) * gain);
            }
        }
    }
    static void Save(FeedbackVisualizer v, string path)
    {
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(BitmapSource.Create(v.Width, v.Height, 96, 96, PixelFormats.Bgr32, null, v.Pixels, v.Width * 4)));
        using var file = File.Create(path);
        png.Save(file);
    }
    static void Snapshot(FrameworkElement element, string path)
    {
        var bitmap = new RenderTargetBitmap((int)element.ActualWidth, (int)element.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(element);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        png.Save(file);
    }
    // Frame pacing and CPU over a short period, with our own Rendering
    // subscription forcing frames so the gaps between them show UI-thread work.
    static async Task<(double Fps, double P95Ms, double MaxMs, double Cpu, int Gen2)> Measure(double seconds)
    {
        var gaps = new List<double>();
        TimeSpan last = TimeSpan.Zero;
        void Frame(object? s, EventArgs e)
        { if (e is System.Windows.Media.RenderingEventArgs r) { if (last != TimeSpan.Zero && r.RenderingTime != last) gaps.Add((r.RenderingTime - last).TotalMilliseconds); last = r.RenderingTime; } }
        var process = Process.GetCurrentProcess();
        process.Refresh();
        var cpu = process.TotalProcessorTime;
        int gen2 = GC.CollectionCount(2);
        var watch = Stopwatch.StartNew();
        CompositionTarget.Rendering += Frame;
        await Task.Delay(TimeSpan.FromSeconds(seconds));
        CompositionTarget.Rendering -= Frame;
        process.Refresh();
        double used = (process.TotalProcessorTime - cpu).TotalMilliseconds / watch.Elapsed.TotalMilliseconds / Environment.ProcessorCount * 100;
        gaps.Sort();
        return (gaps.Count / watch.Elapsed.TotalSeconds, gaps.Count > 0 ? gaps[(int)(gaps.Count * .95)] : 0, gaps.Count > 0 ? gaps[^1] : 0, used, GC.CollectionCount(2) - gen2);
    }
    // Diagnostics: who is subscribed to CompositionTarget.Rendering (WPF internals, test only).
    static string[] RenderingSubscribers()
    {
        try
        {
            var type = typeof(System.Windows.Media.Visual).Assembly.GetType("System.Windows.Media.MediaContext")!;
            var context = type.GetMethod("From", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!.Invoke(null, [Application.Current.Dispatcher]);
            var field = type.GetFields(BindingFlags.Instance | BindingFlags.NonPublic).FirstOrDefault(f => typeof(Delegate).IsAssignableFrom(f.FieldType) && f.Name.Contains("ender", StringComparison.OrdinalIgnoreCase));
            var value = field?.GetValue(context) as Delegate;
            return value == null ? [field == null ? "(no field) " + string.Join(",", type.GetFields(BindingFlags.Instance | BindingFlags.NonPublic).Select(f => f.Name + ":" + f.FieldType.Name)) : "(none)"] : value.GetInvocationList().Select(d => d.Method.DeclaringType?.Name + "." + d.Method.Name).ToArray();
        }
        catch (Exception ex) { return [ex.GetType().Name + ": " + ex.Message]; }
    }
    public static async Task Run(string directory)
    {
        Directory.CreateDirectory(directory);
        var results = new List<object>();
        bool allPassed = true;
        void Check(bool passed, string name, object? details = null)
        { results.Add(new { name, passed, details }); allPassed &= passed; }
        const double dt = 1d / 60;
        int chunk = Music.Rate / 60;
        var left = new float[chunk];
        var right = new float[chunk];
        // 1. Renderer.
        var music = new Music();
        var v = new FeedbackVisualizer(640, 360, seed: 3) { AutoAdvance = false };
        int beats = 0;
        double lastPulse = 0;
        var times = new List<double>();
        long allocated = 0;
        for (int f = 0; f < 600; f++)
        {
            music.Fill(left, right, chunk);
            long before = GC.GetAllocatedBytesForCurrentThread();
            var watch = Stopwatch.StartNew();
            v.Render(left, right, 2, Music.Rate, dt);
            times.Add(watch.Elapsed.TotalMilliseconds);
            if (f >= 60)
                allocated += GC.GetAllocatedBytesForCurrentThread() - before;
            if (v.Pulse > lastPulse + .5)
                beats++;
            lastPulse = v.Pulse;
        }
        double loud = v.MeanBrightness();
        times.Sort();
        double median = times[times.Count / 2], slow = times[(int)(times.Count * .95)];
        Check(loud > .03 && loud < .6, "Music produces a visible, unsaturated image", new { loud });
        Check(beats >= 12 && beats <= 24, "Kicks every half second are detected as beats (20 in 10 s)", new { beats });
        Check(median < 12, "A 640×360 frame renders quickly", new { medianMs = median, p95Ms = slow });
        Check(allocated / 540 < 8192, "Frames allocate only the parallel loop bookkeeping (a few KB)", new { bytesPerFrame = allocated / 540 });
        Save(v, Path.Combine(directory, "renderer-music.png"));
        var silent = new float[chunk];
        for (int f = 0; f < 300; f++)
            v.Render(silent, silent, 2, Music.Rate, dt);
        double quiet = v.MeanBrightness();
        Check(quiet < loud && quiet > .002, "Silence calms the image but keeps a resting waveform", new { quiet, loud });
        var broken = Enumerable.Repeat(float.NaN, chunk).ToArray();
        broken[3] = float.PositiveInfinity;
        broken[5] = float.NegativeInfinity;
        for (int f = 0; f < 30; f++)
            v.Render(broken, broken, 2, Music.Rate, dt);
        v.Render([], [], 2, Music.Rate, double.NaN);
        v.Render(left, right, 1, Music.Rate, 5);
        double afterBroken = v.MeanBrightness();
        Check(double.IsFinite(afterBroken) && afterBroken >= 0 && afterBroken <= 1, "Invalid samples, empty input and odd timing stay safe", new { afterBroken });
        // Each scene on its own, with music.
        var sceneBrightness = new List<object>();
        bool allVisible = true;
        for (int s = 0; s < VisualizerScene.All.Length; s++)
        {
            var scene = new FeedbackVisualizer(640, 360, seed: 11) { AutoAdvance = false };
            scene.Select(s);
            for (int f = 0; f < 240; f++)
            { music.Fill(left, right, chunk); scene.Render(left, right, 2, Music.Rate, dt); }
            double b = scene.MeanBrightness();
            allVisible &= b > .02 && b < .7;
            sceneBrightness.Add(new { scene = scene.Scene.Name, b });
            Save(scene, Path.Combine(directory, $"scene-{s}.png"));
        }
        Check(allVisible, "All eight scenes draw a visible image with music", sceneBrightness);
        // Scene changes.
        var picker = new FeedbackVisualizer(160, 90, seed: 5) { AutoAdvance = false };
        var changed = new List<string>();
        picker.SceneChanged += s => changed.Add(s.Name);
        int start = picker.SceneIndex;
        picker.Next();
        bool blending = picker.Blending;
        picker.Previous();
        picker.Previous();
        Check(changed.Count == 3 && blending && picker.SceneIndex == (start + VisualizerScene.All.Length - 1) % VisualizerScene.All.Length, "Next and previous change scenes with a blend, wrapping around");
        for (int f = 0; f < 180; f++)
        { music.Fill(left, right, chunk); picker.Render(left, right, 2, Music.Rate, dt); }
        Check(!picker.Blending, "A scene blend finishes within three seconds");
        var auto = new FeedbackVisualizer(160, 90, seed: 9) { SceneSeconds = 2 };
        int first = auto.SceneIndex;
        bool advanced = false;
        for (int f = 0; f < 60 * 12 && !advanced; f++)
        { music.Fill(left, right, chunk); auto.Render(left, right, 2, Music.Rate, dt); advanced = auto.SceneIndex != first; }
        Check(advanced, "Scenes change on their own on a beat after their time");
        var still = new FeedbackVisualizer(160, 90, seed: 9) { SceneSeconds = 2 };
        first = still.SceneIndex;
        for (int f = 0; f < 60 * 13; f++)
            still.Render(silent, silent, 2, Music.Rate, dt);
        Check(still.SceneIndex != first, "Without beats a scene still changes after a while");
        // The same music at 55 and at 165 fps: trails keep their brightness.
        double Brightness(int fpsRate)
        {
            // As in the app: each frame gets the latest 40 ms of output, whatever the rate.
            var tone = new Music();
            var r = new FeedbackVisualizer(640, 360, seed: 21) { AutoAdvance = false };
            r.Select(1);
            int n = Music.Rate / fpsRate, window40 = Music.Rate / 25;
            var l = new float[n];
            var rr = new float[n];
            var l40 = new float[window40];
            var r40 = new float[window40];
            for (int f = 0; f < fpsRate * 8; f++)
            {
                tone.Fill(l, rr, n);
                Array.Copy(l40, n, l40, 0, window40 - n);
                Array.Copy(r40, n, r40, 0, window40 - n);
                l.CopyTo(l40, window40 - n);
                rr.CopyTo(r40, window40 - n);
                r.Render(l40, r40, 2, Music.Rate, 1d / fpsRate);
            }
            return r.MeanBrightness();
        }
        double at55 = Brightness(55), at165 = Brightness(165);
        Check(at165 / at55 > .75 && at165 / at55 < 1.33, "The image looks the same at 55 and 165 fps (lines are drawn weaker per frame at faster rates)", new { at55, at165 });
        // Frame rate governor on simulated computers. Frame times follow the
        // measured thread speed-up here (2 → 1.38×, 3 → 2.1×, 6 → 3.4×).
        (int Stride, int Threads, double Fps, string Path, int Worst) Govern(double refreshMs, int processors, double singleMs, double cpuMs, double seconds, double maxFps = 170, (double From, double To)? load = null, double until = -1, Func<double, double>? refreshAt = null)
        {
            double[] speed = [1, 1, 1.38, 2.1, 2.5, 3, 3.4];
            var g = new VisualizerRateGovernor(processors);
            var path = new List<int>();
            double t = 0, miss = 0, cpu = 0;
            int worst = 0;
            while (t < seconds)
            {
                if (refreshAt != null)
                    refreshMs = refreshAt(t);
                int s = g.Stride > 0 ? g.Stride : VisualizerFramePacer.StrideFor(refreshMs, 1000 / 60d);
                double interval = refreshMs * s;
                double frame = singleMs / speed[Math.Clamp(g.Threads, 1, 6)];
                bool loaded = load is { } l && t >= l.From && t < l.To;
                if (loaded)
                    worst = Math.Max(worst, s);
                bool missed = loaded || frame > interval * .9;
                miss += ((missed ? 1 : 0) - miss) * .03;
                cpu = cpuMs * (1 + .05 * (g.Threads - 1)) * (1000 / interval) / 1000 / processors + .01;
                if (g.Update(refreshMs, maxFps, frame, miss, cpu, interval / 1000))
                { path.Add(g.Stride); miss = 0; }
                t += interval / 1000;
                if (until > 0 && t >= until)
                    break;
            }
            return (g.Stride, g.Threads, Math.Round(g.Fps, 1), string.Join("→", path), worst);
        }
        var desktop = Govern(1000 / 165d, 12, 8.8, 9, 40);
        Check(desktop.Stride == 1 && desktop.Threads == 6 && desktop.Path == "3→2→1", "A 6-core desktop on a 165 Hz display climbs from 55 to 82 to 165 fps", desktop);
        var laptop = Govern(1000 / 144d, 4, 18, 18, 40);
        Check(laptop.Stride == 2 && laptop.Path == "2", "A 4-core laptop at 144 Hz stays at 72 fps", laptop);
        var battery = Govern(1000 / 165d, 12, 8.8, 9, 40, maxFps: 60);
        Check(battery.Stride == 3, "On battery the rate stays near 60 fps", battery);
        var sixty = Govern(1000 / 60d, 12, 8.8, 9, 30);
        var fast240 = Govern(1000 / 240d, 12, 8.8, 9, 40);
        Check(sixty.Stride == 1 && sixty.Threads == 1 && fast240.Stride == 2 && Math.Abs(fast240.Fps - 120) < 1, "A 60 Hz display draws every refresh on one thread; 240 Hz is capped at 120 fps", new { sixty, fast240 });
        var during = Govern(1000 / 165d, 12, 8.8, 9, 40, load: (20, 30), until: 30);
        var after = Govern(1000 / 165d, 12, 8.8, 9, 95, load: (20, 30));
        Check(during.Worst >= 2 && during.Stride >= 2 && after.Stride == 1, "A load steps the rate down and it climbs back up once the load has passed", new { during, after });
        // While the window maximizes, frames come irregularly and the refresh reads as 60 Hz for a moment.
        var opening = Govern(1000 / 165d, 12, 8.8, 9, 4, refreshAt: t => t < .4 ? 16.7 : 1000 / 165d, until: 4);
        Check(opening.Path == "3", "A refresh misread while the window opens does not decide the rate", opening);
        var moved = Govern(1000 / 165d, 12, 8.8, 9, 40, refreshAt: t => t < 20 ? 1000 / 165d : 1000 / 60d);
        Check(moved.Stride == 1 && moved.Threads == 1 && moved.Path.EndsWith("→1") && Math.Abs(moved.Fps - 60) < 1, "Moving to a 60 Hz display starts over at its own rate", moved);
        // The refresh estimate ignores frames the UI skipped.
        var refreshPacer = new VisualizerFramePacer();
        var stamp = TimeSpan.Zero;
        for (int i = 0; i < 60; i++)
        { stamp += TimeSpan.FromMilliseconds(i % 3 == 0 ? 12.12 : 6.06); refreshPacer.Accept(stamp); }
        Check(Math.Abs(refreshPacer.RefreshMs - 6.06) < .1, "A busy UI thread that skips refreshes does not change the measured refresh", new { refreshPacer.RefreshMs });
        // Higher resolution and resizing.
        var large = new FeedbackVisualizer(960, 540, seed: 3) { AutoAdvance = false };
        var largeTimes = new List<double>();
        for (int f = 0; f < 300; f++)
        { music.Fill(left, right, chunk); var w = Stopwatch.StartNew(); large.Render(left, right, 2, Music.Rate, dt); largeTimes.Add(w.Elapsed.TotalMilliseconds); }
        largeTimes.Sort();
        double largeMedian = largeTimes[largeTimes.Count / 2], largeBrightness = large.MeanBrightness();
        Save(large, Path.Combine(directory, "renderer-960.png"));
        Check(largeMedian < 4.5 && largeBrightness > .03 && Math.Abs(largeBrightness - loud) < .08, "960×540 renders within the 4.5 ms budget and looks like 640×360 (thicker lines keep their weight)", new { largeMedianMs = largeMedian, largeBrightness, loud });
        int sceneBefore = large.SceneIndex;
        var resized = large.Resized(640, 360);
        resized.Render(left, right, 2, Music.Rate, dt);
        Check(resized.SceneIndex == sceneBefore && resized.Width == 640 && Math.Abs(resized.Time - large.Time - dt) < 1e-9 && Math.Abs(resized.MeanBrightness() - largeBrightness) < .05, "Changing resolution keeps the scene, time and image", new { before = largeBrightness, after = resized.MeanBrightness() });
        // CPU time per frame (all threads) at 960×540 for different thread counts.
        var cpuByThreads = new List<object>();
        var proc = Process.GetCurrentProcess();
        foreach (var (threads, sceneIndex) in new[] { (1, 0), (1, 2), (1, 4), (2, 0), (3, 0), (3, 4), (4, 0), (6, 0), (0, 0) })
        {
            var bench = new FeedbackVisualizer(960, 540, seed: 3) { AutoAdvance = false, Parallelism = threads };
            bench.Select(sceneIndex);
            for (int f = 0; f < 200; f++)
            { music.Fill(left, right, chunk); bench.Render(left, right, 2, Music.Rate, dt); }
            proc.Refresh();
            var cpu0 = proc.TotalProcessorTime;
            var wall = Stopwatch.StartNew();
            for (int f = 0; f < 200; f++)
            { music.Fill(left, right, chunk); bench.Render(left, right, 2, Music.Rate, dt); }
            proc.Refresh();
            cpuByThreads.Add(new { threads, scene = bench.Scene.Name, wallMs = Math.Round(wall.Elapsed.TotalMilliseconds / 200, 2), cpuMs = Math.Round((proc.TotalProcessorTime - cpu0).TotalMilliseconds / 200, 2), warp = Math.Round(bench.WarpMs, 2), draw = Math.Round(bench.DrawMs, 2), compose = Math.Round(bench.ComposeMs, 2) });
        }
        results.Add(new { name = "960×540 cost per frame by thread count (wall and total CPU ms)", passed = true, details = cpuByThreads });
        // Whole-process CPU while the worker runs at 55 fps (a 165 Hz display), at
        // the old 640 and the new 960 width, with the default thread count.
        // Process CPU per frame through the worker (frames back to back, the test
        // thread asleep between them), expressed as a share of all cores at 55 fps.
        (double Percent, double CpuMs, double WallMs) WorkerCpu(int width)
        {
            using var w = new VisualizerWorker(1920, 1080, 0, width) { FixedSize = true };
            var p = Process.GetCurrentProcess();
            void Run(int frames)
            { for (int f = 0; f < frames; f++) { music.Fill(left, right, chunk); w.Submit(left, right, 2, Music.Rate, 1 / 55d); w.WaitIdle(500); } }
            Run(80);
            p.Refresh();
            var cpu = p.TotalProcessorTime;
            var wall = Stopwatch.StartNew();
            Run(400);
            p.Refresh();
            double cpuMs = (p.TotalProcessorTime - cpu).TotalMilliseconds / 400;
            return (cpuMs * 55 / 1000 / Environment.ProcessorCount * 100, cpuMs, wall.Elapsed.TotalMilliseconds / 400);
        }
        var at640 = WorkerCpu(640);
        var at960 = WorkerCpu(960);
        Check(at960.CpuMs < 14 && at960.Percent < 6, "At 960 wide the visualizer costs a bounded share of the CPU (at 55 fps)", new { cpu640Percent = Math.Round(at640.Percent, 2), cpu960Percent = Math.Round(at960.Percent, 2), cpuMsPerFrame640 = Math.Round(at640.CpuMs, 2), cpuMsPerFrame960 = Math.Round(at960.CpuMs, 2), wallMs640 = Math.Round(at640.WallMs, 2), wallMs960 = Math.Round(at960.WallMs, 2), cores = Environment.ProcessorCount });
        // Worker thread.
        using (var worker = new VisualizerWorker(1920, 1080))
        {
            Check(worker.Width == 960 && worker.Height == 540, "On a 1080p screen the visualizer starts at 960×540", new { worker.Width, worker.Height });
            WriteableBitmap? frame = null;
            bool presented = false;
            int firstScene = worker.SceneIndex;
            for (int f = 0; f < 120; f++)
            { music.Fill(left, right, chunk); worker.Submit(left, right, 2, Music.Rate, dt); worker.WaitIdle(500); presented |= worker.Present(ref frame); }
            Check(worker.FramesRendered >= 100 && presented && frame != null && frame.PixelWidth == 960 && Math.Abs(worker.Time - 2) < .2, "The worker draws the submitted frames and hands them over", new { worker.FramesRendered, worker.Time, worker.AverageMs });
            worker.Next();
            music.Fill(left, right, chunk);
            worker.Submit(left, right, 2, Music.Rate, dt);
            worker.WaitIdle(500);
            Check(worker.SceneIndex != firstScene, "Scene changes reach the worker");
            worker.BudgetMs = .0001;
            for (int f = 0; f < 60 * 4; f++)
            { music.Fill(left, right, chunk); worker.Submit(left, right, 2, Music.Rate, dt); worker.WaitIdle(500); }
            Check(worker.Width < 960, "Over its time budget the worker lowers the resolution", new { worker.Width });
        }
        var small = new VisualizerWorker(1280, 720);
        Check(small.Width <= 880, "Small screens get a smaller image", new { small.Width });
        small.Dispose();
        var stopWatch = Stopwatch.StartNew();
        var stopped = new VisualizerWorker(1920, 1080);
        stopped.Dispose();
        Check(stopWatch.ElapsedMilliseconds < 1000, "The worker stops promptly");
        // 2. Fullscreen window.
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Themes.Load();
        Themes.Apply("dark");
        MainWindow? window = null;
        try
        {
            string audioFile = Path.Combine(directory, "fixture.flac");
            File.WriteAllText(audioFile, "Metadata fixture, never decoded or played.");
            var track = new Track { Path = audioFile, Title = "Night Drive", Artist = "Test Artist", AlbumArtist = "Test Artist", Album = "Lights", Seconds = 60, SampleRate = 44100, Bits = 16, Channels = 2, Codec = "flac" };
            track.Fields.Add(new("Vorbis / SYNCED_LYRICS", string.Join('\n', Enumerable.Range(0, 40).Select(i => $"[00:{i:00}] Neon line number {i} drifting past the city lights"))));
            using (var db = new LibraryStore())
                db.SaveMany([track]);
            InterfaceSettings.Current = new InterfacePreferences { FullscreenStyle = "glass", FullscreenVisualizer = true, ShowWaveforms = false };
            InterfaceSettings.Current.Save(InterfaceSettings.Path);
            window = new MainWindow { Opacity = 0, ShowInTaskbar = false, Width = 1300, Height = 820 };
            window.Show();
            for (int i = 0; i < 400 && !Field<bool>(window, "libraryReady"); i++)
                await Task.Delay(10);
            var image = Field<Image>(window, "fullscreenVisualizerImage");
            var body = Field<Grid>(window, "FullscreenBody");
            var toggle = Field<Button>(window, "FullscreenVisualizerToggle");
            var root = Field<Grid>(window, "FullscreenRoot");
            var title = Field<StackPanel>(window, "fullscreenVisualizerTitle");
            Check(image.Visibility == Visibility.Collapsed && Field<VisualizerWorker?>(window, "fullscreenVisualizerWorker") == null, "Nothing is allocated or drawn outside fullscreen");
            Set(window, "now", track);
            Call(window, "ShowTrackDetails", track);
            for (int i = 0; i < 300 && Field<List<TextBlock>>(window, "lyricBlocks").Count == 0; i++)
                await Task.Delay(10);
            await Task.Delay(500);
            var baseline = await Measure(3);
            // The same fullscreen without the visualizer, for comparison.
            InterfaceSettings.Current.FullscreenVisualizer = false;
            Call(window, "EnterFullscreenPlayer");
            for (int i = 0; i < 300 && window.WindowState != WindowState.Maximized; i++)
                await Task.Delay(10);
            await Task.Delay(900);
            var plainFullscreen = await Measure(3);
            Call(window, "ExitFullscreenPlayerNow");
            await Task.Delay(800);
            var afterPlainExit = await Measure(3);
            InterfaceSettings.Current.FullscreenVisualizer = true;
            Call(window, "EnterFullscreenPlayer");
            // Diagnostics: the rate governor's decisions over the first seconds.
            var timeline = new List<object>();
            bool sampling = true;
            var since = Stopwatch.StartNew();
            async Task Sample()
            {
                while (sampling)
                {
                    var w = Field<VisualizerWorker?>(window, "fullscreenVisualizerWorker");
                    var p = Field<VisualizerFramePacer>(window, "fullscreenVisualizerPacer");
                    timeline.Add(new { t = Math.Round(since.Elapsed.TotalSeconds, 2), stride = w?.Stride, threads = w?.Threads, pacer = p.Stride, refresh = Math.Round(p.RefreshMs, 2), ms = Math.Round(w?.AverageMs ?? 0, 2), miss = Math.Round(w?.MissRate ?? 0, 3), cpu = Math.Round((w?.CpuShare ?? 0) * 100, 1), turns = Field<long>(window, "fullscreenVisualizerTurns"), late = Field<long>(window, "fullscreenVisualizerMisses") });
                    await Task.Delay(250);
                }
            }
            var sampler = Sample();
            for (int i = 0; i < 300 && window.WindowState != WindowState.Maximized; i++)
                await Task.Delay(10);
            await Task.Delay(900);
            window.UpdateLayout();

            var renderer = Field<VisualizerWorker?>(window, "fullscreenVisualizerWorker");
            var titleOpacity = title.Opacity;
            long turns0 = Field<long>(window, "fullscreenVisualizerTurns"), misses0 = Field<long>(window, "fullscreenVisualizerMisses");
            var running = await Measure(3);
            long turns = Field<long>(window, "fullscreenVisualizerTurns") - turns0, misses = Field<long>(window, "fullscreenVisualizerMisses") - misses0;
            Check(turns > 100 && misses <= turns * .05, "The worker's frame is ready at almost every turn", new { turns, misses });
            // The rate governor on this computer: wait for it to settle, then measure.
            var pacer = Field<VisualizerFramePacer>(window, "fullscreenVisualizerPacer");
            var climb = Stopwatch.StartNew();
            var strides = new List<int>();
            while (climb.Elapsed.TotalSeconds < 25 && !(renderer!.Stride > 0 && renderer.Stride == renderer.FastestStride))
            { if (strides.Count == 0 || strides[^1] != renderer.Stride) strides.Add(renderer.Stride); await Task.Delay(100); }
            strides.Add(renderer!.Stride);
            await Task.Delay(1500);
            long fastTurns0 = Field<long>(window, "fullscreenVisualizerTurns"), fastMisses0 = Field<long>(window, "fullscreenVisualizerMisses");
            var atRate = await Measure(3);
            long fastTurns = Field<long>(window, "fullscreenVisualizerTurns") - fastTurns0, fastMisses = Field<long>(window, "fullscreenVisualizerMisses") - fastMisses0;
            double refreshHz = pacer.RefreshMs > 0 ? 1000 / pacer.RefreshMs : 0;
            bool capable = refreshHz >= 120 && Environment.ProcessorCount >= 8 && SystemParameters.PowerLineStatus != PowerLineStatus.Offline;
            var rateDetails = new { refreshHz = Math.Round(refreshHz, 1), strides = string.Join("→", strides), fps = Math.Round(renderer.Fps, 1), renderer.Threads, renderer.Width, frameMs = Math.Round(renderer.AverageMs, 2), cpuPercent = Math.Round(renderer.CpuShare * 100, 1), fastTurns, fastMisses, seconds = Math.Round(climb.Elapsed.TotalSeconds, 1), capable };
            Check(!capable || renderer.Fps >= 80, "On a fast computer with a high refresh display the visualizer climbs to a smoother rate by itself", rateDetails);
            Check(fastTurns >= renderer.Fps * 3 * .85 && fastMisses <= fastTurns * .05, "At the chosen rate frames are on time", rateDetails);
            sampling = false;
            await sampler;
            results.Add(new { name = "Rate governor timeline (every 250 ms after entering fullscreen)", passed = true, details = timeline });
            // The same while every core is busy with another normal-priority program.
            using (var busy = new CancellationTokenSource())
            {
                var hogs = Enumerable.Range(0, Environment.ProcessorCount).Select(_ => new Thread(() => { double x = 1; while (!busy.IsCancellationRequested) x = Math.Sqrt(x + 1); }) { IsBackground = true }).ToList();
                hogs.ForEach(t => t.Start());
                long t0 = Field<long>(window, "fullscreenVisualizerTurns"), m0 = Field<long>(window, "fullscreenVisualizerMisses");
                await Task.Delay(3000);
                long firstTurns = Field<long>(window, "fullscreenVisualizerTurns") - t0, firstMisses = Field<long>(window, "fullscreenVisualizerMisses") - m0;
                // Sustained load: the worker should lower its resolution and catch up.
                await Task.Delay(5000);
                long t1 = Field<long>(window, "fullscreenVisualizerTurns"), m1 = Field<long>(window, "fullscreenVisualizerMisses");
                await Task.Delay(4000);
                long laterTurns = Field<long>(window, "fullscreenVisualizerTurns") - t1, laterMisses = Field<long>(window, "fullscreenVisualizerMisses") - m1;
                var loadedWorker = Field<VisualizerWorker?>(window, "fullscreenVisualizerWorker");
                busy.Cancel();
                hogs.ForEach(t => t.Join());
                Check(laterTurns > 80 && laterMisses <= laterTurns * .1, "Under sustained full CPU load the visualizer adapts and frames are on time again", new { firstTurns, firstMisses, laterTurns, laterMisses, width = loadedWorker?.Width, averageMs = loadedWorker?.AverageMs });
            }
            Check(Field<bool>(window, "fullscreenVisualizerActive") && Field<bool>(window, "fullscreenVisualizerSubscribed") && image.IsVisible && renderer != null && renderer.Time > .3, "The remembered visualizer mode opens with fullscreen and animates", new { time = renderer?.Time });
            Check(body.Visibility == Visibility.Hidden && Field<Button>(window, "FullscreenLyricsToggle").IsVisible && toggle.IsVisible, "Cover and lyrics give way; the top buttons, lyrics included, stay");
            Check(titleOpacity > 0 && Field<TextBlock>(window, "fullscreenVisualizerTrack").Text == "Night Drive", "The playing track's title appears over the visualizer", new { titleOpacity });
            Check(renderer!.Width >= 480 && renderer.Width <= 1280 && Math.Abs((double)renderer.Width / renderer.Height - root.ActualWidth / root.ActualHeight) < .05, "The internal image follows the screen's shape at a bounded size", new { renderer.Width, renderer.Height });
            // Feed music frames so the snapshot shows a real image.
            var windowMusic = new Music();
            for (int f = 0; f < 240; f++)
            { windowMusic.Fill(left, right, chunk); Call(window, "RenderFullscreenVisualizerFrame", left, right, chunk, 2, Music.Rate, dt); renderer.WaitIdle(500); }
            await Task.Delay(2600);
            window.UpdateLayout();
            Snapshot(root, Path.Combine(directory, "fullscreen-visualizer.png"));
            // The top buttons leave with the cursor when the mouse rests, over the visualizer only.
            var topButtons = Field<StackPanel>(window, "FullscreenTopButtons");
            var idle = Field<FullscreenControlsIdleState>(window, "fullscreenControlsIdle");
            var lyricsToggle = Field<Button>(window, "FullscreenLyricsToggle");
            lyricsToggle.Focus();
            bool buttonFocused = topButtons.IsKeyboardFocusWithin;
            idle.Reset(Clock() - 6, new Point(5, 5));
            Call(window, "FullscreenControlsIdleTick");
            Check(idle.CursorHidden && Target(topButtons) == 0 && !topButtons.IsHitTestVisible && !topButtons.IsKeyboardFocusWithin, "After the mouse rests over the visualizer, the top buttons fade away with the cursor", new { buttonFocused });
            Call(window, "FullscreenControlsPointerMoved", new Point(400, 300));
            Check(!idle.CursorHidden && Target(topButtons) == 1 && topButtons.IsHitTestVisible, "Moving the mouse anywhere brings them back");
            idle.Reset(Clock() - 6, new Point(5, 5));
            Call(window, "FullscreenControlsIdleTick");
            bool hiddenAgain = Target(topButtons) == 0;
            Call(window, "WakeFullscreenControls");
            Check(hiddenAgain && Target(topButtons) == 1 && topButtons.IsHitTestVisible && idle.Hidden, "Keyboard focus brings the buttons back without moving the player");
            // Lyrics beside the visualizer, on a frosted panel at the right edge.
            var card = Field<FrameworkElement>(window, "LyricsCard");
            var panel = Field<Grid>(window, "fullscreenVisualizerLyricsPanel");
            var sideHost = Field<ContentControl>(window, "fullscreenVisualizerLyricsHost");
            var bodyHost = Field<ContentControl>(window, "FullscreenLyricsHost");
            Check(lyricsToggle.IsVisible && !panel.IsVisible && !card.IsVisible && Equals(lyricsToggle.ToolTip, "Şarkı sözlerini görselleştiricinin yanında göster"), "Over the visualizer the lyrics button offers the lyrics beside it", new { tooltip = lyricsToggle.ToolTip?.ToString() });
            long sideTurns0 = Field<long>(window, "fullscreenVisualizerTurns"), sideMisses0 = Field<long>(window, "fullscreenVisualizerMisses");
            Call(window, "FullscreenLyrics_Click", lyricsToggle, new RoutedEventArgs());
            await Task.Delay(600);
            window.UpdateLayout();
            var panelBounds = panel.TransformToAncestor(root).TransformBounds(new Rect(panel.RenderSize));
            var frost = (System.Windows.Shapes.Rectangle)panel.Children[0];
            var brush = (ImageBrush)frost.Fill;
            Check(panel.IsVisible && panel.Opacity > .99 && ReferenceEquals(card.Parent, sideHost) && card.IsVisible && Field<List<TextBlock>>(window, "lyricBlocks").Count == 40 && Math.Abs(root.ActualWidth - 36 - panelBounds.Right) < 1 && panelBounds.Width >= 380 && panelBounds.Width <= Math.Max(380, root.ActualWidth * .4) && image.IsVisible && Field<bool>(window, "fullscreenVisualizerSubscribed"), "The lyrics open at the right edge while the visualizer keeps playing", new { panelBounds = panelBounds.ToString(), root = root.RenderSize.ToString() });
            Check(frost.Effect is System.Windows.Media.Effects.BlurEffect { Radius: >= 20 } && brush.ImageSource != null && ReferenceEquals(brush.ImageSource, image.Source) && Math.Abs(brush.Viewbox.Right - 1) < .01 && brush.Viewbox.Left > .4 && panel.Clip is RectangleGeometry { RadiusX: > 0 }, "Behind the lyrics the visualizer's own frame is blurred, inside rounded corners", new { viewbox = brush.Viewbox.ToString() });
            Check(card.ActualHeight > 100 && panelBounds.Height > card.ActualHeight * .9 && lyricsToggle.Foreground == Application.Current.Resources["Accent"] && Equals(lyricsToggle.ToolTip, "Yandaki şarkı sözlerini gizle") && File.ReadAllText(InterfaceSettings.Path).Contains("\"FullscreenVisualizerLyrics\":true"), "The lines fit the panel, the button shows it is on, and the choice is remembered", new { card = card.ActualHeight, panel = panelBounds.Height });
            for (int f = 0; f < 120; f++)
            { windowMusic.Fill(left, right, chunk); Call(window, "RenderFullscreenVisualizerFrame", left, right, chunk, 2, Music.Rate, dt); renderer.WaitIdle(500); }
            window.UpdateLayout();
            Snapshot(root, Path.Combine(directory, "fullscreen-visualizer-lyrics.png"));
            // WPF's own refresh rate depends on which animations run (the title fade
            // forces the display's full rate), so compare the visualizer's turns instead.
            sideTurns0 = Field<long>(window, "fullscreenVisualizerTurns");
            sideMisses0 = Field<long>(window, "fullscreenVisualizerMisses");
            double sideFps0 = renderer.Fps;
            var withLyrics = await Measure(3);
            long sideTurns = Field<long>(window, "fullscreenVisualizerTurns") - sideTurns0, sideMisses = Field<long>(window, "fullscreenVisualizerMisses") - sideMisses0;
            double sideFps = Math.Min(sideFps0, renderer.Fps);
            Check(sideTurns >= sideFps * 3 * .85 && sideMisses <= sideTurns * .05, "With the lyrics open the visualizer keeps its pace", new { sideTurns, sideMisses, visualizerFps = Math.Round(sideFps, 1), stride = renderer.Stride, fps = Math.Round(withLyrics.Fps, 1) });
            idle.Reset(Clock() - 6, new Point(5, 5));
            Call(window, "FullscreenControlsIdleTick");
            Check(Target(topButtons) == 0 && panel.IsVisible && card.IsVisible, "When the mouse rests, the lyrics stay while the buttons leave");
            Call(window, "FullscreenControlsPointerMoved", new Point(400, 300));
            var renderingFrames = Field<long>(window, "fullscreenVisualizerTurns");
            Call(window, "FullscreenLyrics_Click", lyricsToggle, new RoutedEventArgs());
            await Task.Delay(600);
            window.UpdateLayout();
            Check(!panel.IsVisible && ReferenceEquals(card.Parent, bodyHost) && !card.IsVisible && image.IsVisible && Field<long>(window, "fullscreenVisualizerTurns") > renderingFrames && File.ReadAllText(InterfaceSettings.Path).Contains("\"FullscreenVisualizerLyrics\":false"), "Closing the lyrics leaves the visualizer alone on screen");
            Call(window, "FullscreenLyrics_Click", lyricsToggle, new RoutedEventArgs());
            await Task.Delay(400);
            // Toggle off and on.
            Call(window, "FullscreenVisualizer_Click", toggle, new RoutedEventArgs());
            await Task.Delay(700);
            window.UpdateLayout();
            var afterOff = await Measure(3);
            Check(!Field<bool>(window, "fullscreenVisualizerActive") && !Field<bool>(window, "fullscreenVisualizerSubscribed") && image.Visibility == Visibility.Collapsed && Field<VisualizerWorker?>(window, "fullscreenVisualizerWorker") == null && body.IsVisible && body.Opacity == 1 && File.ReadAllText(InterfaceSettings.Path).Contains("\"FullscreenVisualizer\":false"), "The toggle returns to cover and lyrics, stops drawing, frees the image and saves the choice");
            Check(!panel.IsVisible && ReferenceEquals(card.Parent, bodyHost) && card.IsVisible && !Equals(lyricsToggle.ToolTip, "Yandaki şarkı sözlerini gizle"), "Open lyrics return to their column beside the cover");
            idle.Reset(Clock() - 6, new Point(5, 5));
            Call(window, "FullscreenControlsIdleTick");
            Check(idle.CursorHidden && Target(topButtons) == 1 && topButtons.IsHitTestVisible, "Without the visualizer the top buttons stay as before");
            Call(window, "FullscreenControlsPointerMoved", new Point(400, 300));
            Call(window, "FullscreenVisualizer_Click", toggle, new RoutedEventArgs());
            await Task.Delay(600);
            window.UpdateLayout();
            Check(Field<bool>(window, "fullscreenVisualizerActive") && image.IsVisible && File.ReadAllText(InterfaceSettings.Path).Contains("\"FullscreenVisualizer\":true"), "and back to the visualizer");
            Check(panel.IsVisible && ReferenceEquals(card.Parent, sideHost), "with the lyrics beside it again, as they were left");
            Call(window, "ExitFullscreenPlayerNow");
            window.UpdateLayout();
            await Task.Delay(800);
            Check(!panel.IsVisible && card.Parent is Panel && !ReferenceEquals(card.Parent, sideHost) && topButtons.Opacity == 1, "Leaving fullscreen puts the lyrics back in the window");
            var afterExit = await Measure(3);
            results.Add(new { name = "Rendering subscribers after exit", passed = true, details = RenderingSubscribers() });
            await Task.Delay(6000);
            var afterExitLater = await Measure(3);
            results.Add(new { name = "Rendering subscribers 10 s after exit", passed = true, details = RenderingSubscribers() });
            results.Add(new { name = "Frame pacing and CPU (fps, p95 gap ms, max gap ms, CPU % of all cores, gen2 GCs)", passed = true, details = new[] { ("baseline", baseline), ("plainFullscreen", plainFullscreen), ("afterPlainExit", afterPlainExit), ("running", running), ("atChosenRate", atRate), ("withLyrics", withLyrics), ("afterOff", afterOff), ("afterExit", afterExit), ("afterExitLater", afterExitLater) }.Select(p => new { phase = p.Item1, fps = Math.Round(p.Item2.Fps, 1), p95 = Math.Round(p.Item2.P95Ms, 1), max = Math.Round(p.Item2.MaxMs, 1), cpu = Math.Round(p.Item2.Cpu, 1), gen2 = p.Item2.Gen2 }) });
            Check(!Field<bool>(window, "fullscreenVisualizerSubscribed") && Field<VisualizerWorker?>(window, "fullscreenVisualizerWorker") == null && image.Visibility == Visibility.Collapsed && body.Visibility == Visibility.Visible && body.Opacity == 1, "Leaving fullscreen stops the visualizer and restores the page");
            Check(!Field<AudioEngine>(window, "audio").DeviceStarted, "Visualizer tests never open audio output");
        }
        finally { window?.Close(); }
        await File.WriteAllTextAsync(Path.Combine(directory, "fullscreen-visualizer-results.json"), JsonSerializer.Serialize(new { version = AppBrand.Version, passed = allPassed, results }, new JsonSerializerOptions { WriteIndented = true }));
        if (!allPassed)
            throw new Exception("Fullscreen visualizer tests failed; see fullscreen-visualizer-results.json");
    }
}
