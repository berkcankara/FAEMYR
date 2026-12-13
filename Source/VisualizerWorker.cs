using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Faemyr;
// Renders the fullscreen visualizer on its own thread, so lyrics, the player
// visualizer and the rest of the window never wait for it. The UI thread only
// hands over the latest samples and copies the finished frame to the screen.
// The resolution adapts to a time budget so the load on the CPU stays bounded.
public sealed class VisualizerWorker : IDisposable
{
    // Width steps (16:9 at 1080p: 640×360 … 1280×720). The worker starts at the
    // highest step the screen allows, at most 960, and moves one step at a time.
    public static readonly int[] Widths = [480, 640, 800, 960, 1120, 1280];
    // Budget for one frame on this one thread. Drawing on a single thread costs
    // the least CPU in total: splitting a frame across cores finishes it sooner
    // but adds time spent waiting, and off the UI thread only throughput
    // matters. A 960×540 frame takes about 8.5 ms here, about 4 % of a 12-core
    // CPU at 55 fps. Above the budget the image gets smaller (a second thread is
    // used only at the smallest size); it grows again only if the larger image
    // is expected to stay well under it.
    public double BudgetMs { get; set; } = 12;
    // 960×540 (about 8.5 ms here) may come back once a load has passed; the
    // next step (about 11.5 ms) does not start, so the default stays put.
    public double GrowBelowMs { get; set; } = 10;
    int threads = 1;
    public int Threads => Math.Max(threads, governor.Threads);
    // Frame rate for this computer (see VisualizerRateGovernor). The UI reports
    // the display's refresh and the highest rate allowed (lower on battery) and
    // follows Stride: draw a frame every Stride refreshes.
    readonly VisualizerRateGovernor governor = new(Environment.ProcessorCount);
    volatile int stride;
    public int Stride => stride;
    // Set before the first frame: the stride this computer held last time.
    public int StartStride { set => governor.Start = value; }
    public int FastestStride => governor.Fastest;
    public double RefreshMs { get => Volatile.Read(ref refreshMs); set => Volatile.Write(ref refreshMs, value); }
    public double MaxFps { get => Volatile.Read(ref maxFps); set => Volatile.Write(ref maxFps, value); }
    double refreshMs, maxFps = VisualizerRateGovernor.MaxRate;
    public double Fps => Volatile.Read(ref fps); double fps;
    // The app's CPU use as a share of all processors, measured about once a second.
    public double CpuShare => Volatile.Read(ref cpuShare); double cpuShare;
    readonly System.Diagnostics.Process process = System.Diagnostics.Process.GetCurrentProcess();
    readonly Stopwatch cpuClock = new(); TimeSpan cpuStart;
    public int Step => step;
    readonly object gate = new(); readonly Thread thread; readonly AutoResetEvent wake = new(false);
    volatile bool stopping;
    FeedbackVisualizer renderer; readonly double aspect; readonly int maxWidth; int step;
    // Input, written by the UI thread under the gate.
    float[] inLeft = new float[16384], inRight = new float[16384]; int inCount, inChannels = 2, inRate = 48000; double inDt; bool requested; int sceneSteps;
    float[] workLeft = new float[16384], workRight = new float[16384];
    // Output, a finished frame waiting for the UI thread.
    byte[] presented = []; int presentedWidth, presentedHeight; bool ready;
    double averageMs, sinceResize;
    volatile int sceneIndex, width, height; long rendered; double time;
    public int SceneIndex => sceneIndex;
    public int Width => width;
    public int Height => height;
    public double Time => Volatile.Read(ref time);
    public long FramesRendered => Interlocked.Read(ref rendered);
    public double AverageMs => Volatile.Read(ref averageMs);
    public bool FixedSize { get; set; }
    // Raised on the worker thread.
    public event Action<VisualizerScene>? SceneChanged;
    public VisualizerWorker(double screenWidth, double screenHeight, int scene = -1, int startWidth = 960)
    {
        aspect = screenWidth > 0 && screenHeight > 0 ? screenHeight / screenWidth : 9 / 16d;
        // Never more pixels than about two thirds of the screen's width.
        maxWidth = Widths.Where(w => w <= Math.Max(Widths[0], screenWidth / 1.45)).DefaultIfEmpty(Widths[0]).Max();
        int start = Widths.Where(w => w <= Math.Min(startWidth, maxWidth)).DefaultIfEmpty(Widths[0]).Max();
        step = Array.IndexOf(Widths, start);
        renderer = Create(start);
        if (scene >= 0)
        { renderer.AutoAdvance = false; renderer.Select(scene); renderer.AutoAdvance = true; }
        renderer.SceneChanged += OnScene;
        Publish();
        // One step above normal when there are cores to spare: otherwise any busy
        // program makes frames miss their turn and leaves the previous image on
        // screen (a quarter of frames late with every core loaded, in tests). It
        // uses one core for about half of each frame period; audio threads run at
        // a higher priority still.
        thread = new Thread(Run) { IsBackground = true, Name = "Faemyr visualizer", Priority = Environment.ProcessorCount >= 4 ? ThreadPriority.AboveNormal : ThreadPriority.Normal };
        thread.Start();
    }
    FeedbackVisualizer Create(int w) => new(w, (int)Math.Clamp(Math.Round(w * aspect), 180, 720)) { Parallelism = Threads };
    void OnScene(VisualizerScene scene) { sceneIndex = renderer.SceneIndex; SceneChanged?.Invoke(scene); }
    void Publish() { sceneIndex = renderer.SceneIndex; width = renderer.Width; height = renderer.Height; }
    public void Next() => Interlocked.Increment(ref sceneSteps);
    public void Previous() => Interlocked.Decrement(ref sceneSteps);
    // Hands over the latest samples. If the previous frame is still being drawn,
    // the time is added to the next one, so the motion keeps its speed.
    public void Submit(ReadOnlySpan<float> left, ReadOnlySpan<float> right, int channels, int rate, double dt)
    {
        lock (gate)
        {
            int count = Math.Min(left.Length, inLeft.Length);
            left[..count].CopyTo(inLeft);
            right[..Math.Min(count, right.Length)].CopyTo(inRight);
            inCount = count;
            inChannels = channels;
            inRate = rate;
            inDt += double.IsFinite(dt) ? Math.Clamp(dt, 0, .1) : 0;
            inDt = Math.Min(inDt, .1);
            requested = true;
            submitted++;
        }
        // Also while a frame is being drawn: the worker then starts the next one
        // at once with these samples, instead of idling until the next turn and
        // falling behind for good after one slow frame.
        wake.Set();
    }
    long submitted, taken;
    // The UI reports each turn: was the frame ready? A share of late frames is
    // the real measure of "too slow here", whatever the average says.
    double missRate;
    public double MissRate => Volatile.Read(ref missRate);
    public void ReportTurn(bool missed) { double rate = Volatile.Read(ref missRate); Volatile.Write(ref missRate, rate + ((missed ? 1 : 0) - rate) * .03); }
    // Copies a finished frame into the bitmap, recreating it when the size changed.
    public bool Present(ref WriteableBitmap? bitmap)
    {
        lock (gate)
        {
            if (!ready)
                return false;
            if (bitmap == null || bitmap.PixelWidth != presentedWidth || bitmap.PixelHeight != presentedHeight)
                bitmap = new WriteableBitmap(presentedWidth, presentedHeight, 96, 96, PixelFormats.Bgr32, null);
            bitmap.WritePixels(new Int32Rect(0, 0, presentedWidth, presentedHeight), presented, presentedWidth * 4, 0);
            ready = false;
            return true;
        }
    }
    // Tests: wait until the submitted frame has been drawn.
    public bool WaitIdle(int milliseconds)
    {
        var watch = Stopwatch.StartNew();
        while (watch.ElapsedMilliseconds < milliseconds)
        { lock (gate) if (!requested && taken == submitted) return true; Thread.Sleep(1); }
        return false;
    }
    void Run()
    {
        var watch = new Stopwatch();
        while (true)
        {
            wake.WaitOne();
            if (stopping)
                return;
            int count, channels, rate;
            double dt;
            lock (gate)
            { if (!requested) continue; count = inCount; channels = inChannels; rate = inRate; dt = inDt; inDt = 0; taken = submitted; (inLeft, workLeft) = (workLeft, inLeft); (inRight, workRight) = (workRight, inRight); }
            try
            {
                int steps = Interlocked.Exchange(ref sceneSteps, 0);
                if (steps != 0)
                { int n = VisualizerScene.All.Length; renderer.Select(((renderer.SceneIndex + steps) % n + n) % n); }
                watch.Restart();
                renderer.Render(workLeft.AsSpan(0, count), workRight.AsSpan(0, count), channels, rate, dt);
                double ms = watch.Elapsed.TotalMilliseconds;
                averageMs = averageMs == 0 ? ms : averageMs + (ms - averageMs) * .05;
                sinceResize += dt;
                MeasureCpu();
                if (governor.Update(RefreshMs, MaxFps, averageMs, MissRate, cpuShare, dt))
                {
                    // A new rate is judged on its own frames.
                    renderer.Parallelism = Threads;
                    stride = governor.Stride;
                    Volatile.Write(ref fps, governor.Fps);
                    averageMs = 0;
                    Volatile.Write(ref missRate, 0);
                    sinceResize = 0;
                }
                else
                    Adapt();
                lock (gate)
                {
                    if (presented.Length != renderer.Pixels.Length)
                        presented = new byte[renderer.Pixels.Length];
                    Buffer.BlockCopy(renderer.Pixels, 0, presented, 0, presented.Length);
                    presentedWidth = renderer.Width;
                    presentedHeight = renderer.Height;
                    ready = true;
                    // Samples that arrived meanwhile keep the request open for the next frame.
                    requested = taken != submitted;
                }
                Volatile.Write(ref time, renderer.Time);
                Interlocked.Increment(ref rendered);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { lock (gate) requested = false; Debug.WriteLine(ex); }
        }
    }
    void MeasureCpu()
    {
        if (!cpuClock.IsRunning)
        { process.Refresh(); cpuStart = process.TotalProcessorTime; cpuClock.Start(); return; }
        if (cpuClock.ElapsedMilliseconds < 1000)
            return;
        process.Refresh();
        var used = process.TotalProcessorTime;
        Volatile.Write(ref cpuShare, (used - cpuStart).TotalMilliseconds / cpuClock.Elapsed.TotalMilliseconds / Environment.ProcessorCount);
        cpuStart = used;
        cpuClock.Restart();
    }
    // One step down when over budget for a while; one step up only when the
    // larger image (by pixel count) is expected to stay under the lower mark.
    // The budget is the frame's own period at faster rates, where the rate
    // governor has already added threads.
    void Adapt()
    {
        if (FixedSize || sinceResize < 3)
            return;
        int target = step;
        double misses = MissRate, budget = governor.Stride > 0 && RefreshMs > 0 ? Math.Min(BudgetMs, RefreshMs * governor.Stride * .8) : BudgetMs, grow = budget * GrowBelowMs / BudgetMs;
        if (averageMs > budget || misses > .1)
        { if (step > 0) target = step - 1; else if (threads < 2) { threads = 2; renderer.Parallelism = Threads; sinceResize = 0; averageMs = 0; Volatile.Write(ref missRate, 0); return; } }
        // A larger image only once the rate is as smooth as it can get.
        else if (misses < .02 && governor.Stride <= governor.Fastest && step + 1 < Widths.Length && Widths[step + 1] <= maxWidth && sinceResize > 6 && averageMs * Math.Pow((double)Widths[step + 1] / Widths[step], 2) < grow)
            target = step + 1;
        if (target == step)
            return;
        step = target;
        var next = renderer.Resized(Widths[step], (int)Math.Clamp(Math.Round(Widths[step] * aspect), 180, 720));
        next.Parallelism = Threads;
        renderer.SceneChanged -= OnScene;
        next.SceneChanged -= OnScene;
        next.SceneChanged += OnScene;
        renderer = next;
        Publish();
        sinceResize = 0;
        averageMs = 0;
        Volatile.Write(ref missRate, 0);
    }
    public void Dispose()
    {
        stopping = true;
        wake.Set();
        // Rendering one frame takes a few milliseconds; do not hold the UI longer.
        thread.Join(300);
    }
}
