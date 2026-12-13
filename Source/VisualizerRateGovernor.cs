namespace Faemyr;
// Chooses the fullscreen visualizer's frame rate for this computer. It starts
// at the rate closest to 60 fps (every 3rd refresh on a 165 Hz display) and
// steps up to every 2nd and then every refresh while frames stay on time and
// the CPU cost stays modest, using more threads for the faster rates. A load
// (late frames, a busy CPU) steps it back down; a rate that failed is retried
// only after a while. Every step is measured here, so no setting is needed:
// a fast desktop ends up at the display's full rate, a laptop stays near 60.
public sealed class VisualizerRateGovernor
{
    // Settle time after a change before judging it, time before stepping up,
    // and the wait before retrying a rate that turned out too fast.
    public const double ProbeSeconds = 3, RaiseAfterSeconds = 5, RetrySeconds = 30;
    // Above this many frames a second only adds cost (240 Hz displays get 120).
    public const double MaxRate = 170;
    // Share of all logical processors (for the whole app) a faster rate may use.
    public double CpuLimit { get; set; } = .22;
    readonly int maxThreads;
    public VisualizerRateGovernor(int processors) => maxThreads = Math.Clamp(processors / 2, 1, 6);
    // Display refreshes per visualizer frame; 0 until the refresh rate is known.
    public int Stride { get; private set; }
    // Threads drawing one frame: one near 60 fps (the least CPU in total), more
    // for faster rates, where a frame has to finish in a few milliseconds.
    public int Threads { get; private set; } = 1;
    // The stride to begin with, such as the one this computer held last time;
    // a too fast start steps down after the first few seconds.
    public int Start { get; set; }
    public int Floor { get; private set; }
    public int Fastest { get; private set; }
    public double Fps => Stride > 0 && refreshMs > 0 ? 1000 / (refreshMs * Stride) : 0;
    double refreshMs, since, clock, failedAt = double.MinValue, candidate, stableFor; int failedStride;
    public void Reset() { Stride = 0; Threads = 1; since = 0; failedStride = 0; failedAt = double.MinValue; candidate = stableFor = 0; }
    // How much faster a frame gets with more threads (measured: 2 → 1.4×, 3 → 2.1×, 6 → 3.4×).
    static double Speed(int threads) => 1 + .5 * (Math.Max(1, threads) - 1);
    int ThreadsFor(int stride)
    {
        double fps = 1000 / (refreshMs * stride);
        return fps <= 66 ? 1 : fps <= 100 ? Math.Min(2, maxThreads) : maxThreads;
    }
    // Called after every frame. frameMs: average drawing time; missRate: share
    // of turns where the frame was not ready; cpuShare: the app's recent CPU use
    // as a share of all processors. Returns true when Stride or Threads changed.
    public bool Update(double refresh, double maxFps, double frameMs, double missRate, double cpuShare, double dt)
    {
        dt = double.IsFinite(dt) ? Math.Clamp(dt, 0, .25) : 0;
        clock += dt;
        since += dt;
        if (!double.IsFinite(refresh) || refresh <= 1)
            return false;
        // The refresh estimate is unreliable while the window is still changing
        // size: decide only once it has held for a moment, and start over from the
        // floor if the display's rate really changes (another monitor, a new mode).
        if (Math.Abs(refresh - candidate) > candidate * .1)
        { candidate = refresh; stableFor = 0; }
        else
            stableFor += dt;
        bool anchor = Stride == 0 ? stableFor >= .75 : stableFor >= 1 && Math.Abs(candidate - refreshMs) > refreshMs * .1;
        if (Stride == 0 && !anchor)
            return false;
        if (anchor)
            refreshMs = candidate;
        maxFps = double.IsFinite(maxFps) ? Math.Clamp(maxFps, 30, MaxRate) : 60;
        Floor = VisualizerFramePacer.StrideFor(refreshMs, 1000 / 60d);
        Fastest = Math.Clamp((int)Math.Ceiling(1000 / (maxFps * refreshMs) - .02), 1, Floor);
        if (anchor)
        { Stride = Math.Clamp(Stride == 0 && Start > 0 ? Start : Floor, Fastest, Floor); failedStride = 0; return Changed(); }
        if (Stride > Floor || Stride < Fastest)
        { Stride = Math.Clamp(Stride, Fastest, Floor); return Changed(); }
        if (since < ProbeSeconds)
            return false;
        double interval = refreshMs * Stride;
        bool over = frameMs > interval * .7 || missRate > .06 || cpuShare > CpuLimit * 1.35;
        if (over)
        {
            // At the floor the worker lowers its resolution instead.
            if (Stride >= Floor)
                return false;
            failedStride = Stride;
            failedAt = clock;
            Stride++;
            return Changed();
        }
        if (Stride <= Fastest || since < RaiseAfterSeconds || missRate > .02)
            return false;
        int next = Stride - 1;
        if (next == failedStride && clock - failedAt < RetrySeconds)
            return false;
        if (cpuShare * Stride / next > CpuLimit)
            return false;
        double predicted = frameMs * Speed(Threads) / Speed(ThreadsFor(next));
        if (predicted > refreshMs * next * .5)
            return false;
        Stride = next;
        return Changed();
    }
    bool Changed() { Threads = ThreadsFor(Stride); since = 0; return true; }
}
