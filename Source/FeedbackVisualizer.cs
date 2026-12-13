using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
namespace Faemyr;
// A feedback visualizer in the style of classic music-player visualizers:
// every frame the previous image is warped (zoomed, rotated, rippled), faded
// and slightly recoloured, and the music's waveform and beats are drawn on
// top. The motion and the scenes are Faemyr's own. It only reads copied
// samples; the audio signal is never touched.
public enum VisualizerWave { Line, Circle, Stereo, Dots }
public enum VisualizerMirror { None, Horizontal, Quad }
public readonly record struct VisualizerInput(double Time, double Bass, double Mid, double Treble, double Energy, double Pulse);
public struct VisualizerMotion
{
    public double Zoom, ZoomRadial, Rotation, Swirl, Warp, WarpSpeed, WarpScale, Ripple, CenterX, CenterY, DriftX, DriftY, Decay, HueShift, WaveScale, WaveGlow, BeatRing;
    public static VisualizerMotion Lerp(in VisualizerMotion a, in VisualizerMotion b, double t)
    {
        static double L(double x, double y, double t) => x + (y - x) * t;
        return new()
        {
            Zoom = L(a.Zoom, b.Zoom, t),
            ZoomRadial = L(a.ZoomRadial, b.ZoomRadial, t),
            Rotation = L(a.Rotation, b.Rotation, t),
            Swirl = L(a.Swirl, b.Swirl, t),
            Warp = L(a.Warp, b.Warp, t),
            WarpSpeed = L(a.WarpSpeed, b.WarpSpeed, t),
            WarpScale = L(a.WarpScale, b.WarpScale, t),
            Ripple = L(a.Ripple, b.Ripple, t),
            CenterX = L(a.CenterX, b.CenterX, t),
            CenterY = L(a.CenterY, b.CenterY, t),
            DriftX = L(a.DriftX, b.DriftX, t),
            DriftY = L(a.DriftY, b.DriftY, t),
            Decay = L(a.Decay, b.Decay, t),
            HueShift = L(a.HueShift, b.HueShift, t),
            WaveScale = L(a.WaveScale, b.WaveScale, t),
            WaveGlow = L(a.WaveGlow, b.WaveGlow, t),
            BeatRing = L(a.BeatRing, b.BeatRing, t)
        };
    }
}
public sealed record VisualizerScene(string Name, VisualizerWave Wave, VisualizerMirror Mirror, bool Wrap, double HueSpeed, Func<VisualizerInput, VisualizerMotion> Motion)
{
    // Turkish names; the interface translates them.
    public static readonly VisualizerScene[] All =
    [
     new("Tünel",VisualizerWave.Circle,VisualizerMirror.None,false,.035,i=>new(){Zoom=1.032+.03*i.Bass+.03*i.Pulse,Rotation=.004*Math.Sin(i.Time*.21),Warp=.35,WarpSpeed=1,WarpScale=1,Decay=.972,HueShift=.004,WaveScale=1+.6*i.Energy,WaveGlow=1,BeatRing=.8}),
  new("Girdap",VisualizerWave.Stereo,VisualizerMirror.None,true,.05,i=>new(){Zoom=1.008+.01*i.Bass,Swirl=.045+.035*i.Mid,Rotation=.006,Warp=.2,WarpSpeed=.7,WarpScale=1.4,Decay=.968,HueShift=.006,WaveScale=1.1,WaveGlow=1,BeatRing=.4}),
  new("Dalgalanma",VisualizerWave.Line,VisualizerMirror.Horizontal,false,.03,i=>new(){Zoom=1.004+.02*i.Bass,Ripple=1+.8*i.Treble,Warp=.25,WarpSpeed=.8,WarpScale=1,Decay=.962,HueShift=.003,WaveScale=1.2,WaveGlow=1.1,BeatRing=.3}),
  new("Bulutsu",VisualizerWave.Dots,VisualizerMirror.None,true,.07,i=>new(){Zoom=.988-.01*i.Bass,Warp=1.3+.6*i.Mid,WarpSpeed=.55,WarpScale=1.6,DriftX=.25*Math.Sin(i.Time*.17),DriftY=.2*Math.Cos(i.Time*.13),Decay=.984,HueShift=.009,WaveScale=1,WaveGlow=1.5,BeatRing=.35}),
  new("Kaleydoskop",VisualizerWave.Stereo,VisualizerMirror.Quad,false,.06,i=>new(){Zoom=1.02+.025*i.Bass,Rotation=.012*Math.Sin(i.Time*.15)+.004,Warp=.5,WarpSpeed=1.2,WarpScale=1.2,Decay=.95,HueShift=.008,WaveScale=1.2,WaveGlow=.6,BeatRing=.4}),
  new("Yörünge",VisualizerWave.Circle,VisualizerMirror.None,false,.04,i=>new(){Zoom=1.024+.02*i.Bass,Rotation=.018+.01*i.Mid,CenterX=.12*Math.Sin(i.Time*.4),CenterY=.08*Math.Cos(i.Time*.33),Warp=.3,WarpSpeed=1,WarpScale=1,Decay=.97,HueShift=.005,WaveScale=.9+.5*i.Energy,WaveGlow=1,BeatRing=.7}),
  new("Akıntı",VisualizerWave.Line,VisualizerMirror.None,true,.045,i=>new(){Zoom=1.0,DriftY=-1.1-.8*i.Bass,DriftX=.3*Math.Sin(i.Time*.3),Warp=.9,WarpSpeed=.9,WarpScale=1.3,Decay=.976,HueShift=.006,WaveScale=1.1,WaveGlow=1,BeatRing=.3}),
  new("Nabız",VisualizerWave.Circle,VisualizerMirror.Quad,false,.08,i=>new(){Zoom=1.05+.06*i.Pulse,ZoomRadial=.7,Rotation=.002,Warp=.15,WarpSpeed=1,WarpScale=1,Decay=.93,HueShift=.012,WaveScale=1.4+.6*i.Energy,WaveGlow=1.3,BeatRing=1.2}),
 ];
}
// Bass onsets well above the recent average, at most about four per second.
public sealed class VisualizerBeat
{
    double average, since = 1, pulse, energy, last;
    public double Pulse => pulse;
    public double Energy => energy;
    public bool Step(double bass, double level, double dt)
    {
        bass = double.IsFinite(bass) ? Math.Clamp(bass, 0, 1) : 0;
        level = double.IsFinite(level) ? Math.Clamp(level, 0, 1) : 0;
        dt = double.IsFinite(dt) ? Math.Clamp(dt, 0, .1) : 0;
        since += dt;
        energy += (level - energy) * (1 - Math.Exp(-dt / .25));
        // Only a rise counts, so the decaying tail of one kick is not a second beat.
        bool beat = since > .24 && bass > .18 && bass > average * 1.3 + .04 && bass - last > .025;
        last = bass;
        average += (bass - average) * (1 - Math.Exp(-dt / .9));
        pulse *= Math.Exp(-dt / .18);
        if (beat)
        { since = 0; pulse = 1; }
        return beat;
    }
}
public sealed class FeedbackVisualizer
{
    const int GridX = 40, GridY = 24;
    public int Width { get; }
    public int Height { get; }
    public byte[] Pixels { get; }  // Bgr32, refreshed by Compose
    float[] current, previous;
    readonly float[] nodeU = new float[(GridX + 1) * (GridY + 1)], nodeV = new float[(GridX + 1) * (GridY + 1)];
    readonly int[] cellX, cellY; readonly float[] weightX, weightY; readonly float[] vignette;
    readonly float[] wavePoints = new float[512 * 2];
    static readonly byte[] Tone = BuildTone();
    VisualizerBeat beat = new(); Random random;
    // Lines keep their share of the screen at any resolution: about 1 pixel at 640 wide.
    readonly float stroke;
    double time, sceneTime, blend = 1, bass, mid, treble, hueOffset; int scene, previousScene; float waveScale = 1;
    public double Time => time;
    public int SceneIndex => scene;
    public VisualizerScene Scene => VisualizerScene.All[scene];
    public bool Blending => blend < 1;
    public double Pulse => beat.Pulse;
    // Scenes change on their own after this long, at the next beat or at most 9 s later.
    public double SceneSeconds { get; set; } = 24;
    public bool AutoAdvance { get; set; } = true;
    public event Action<VisualizerScene>? SceneChanged;
    public FeedbackVisualizer(int width, int height, int seed = 0)
    {
        Width = Math.Clamp(width, 32, 1280);
        Height = Math.Clamp(height, 18, 720);
        random = seed == 0 ? new Random() : new Random(seed);
        current = new float[Width * Height * 3];
        previous = new float[Width * Height * 3];
        Pixels = new byte[Width * Height * 4];
        cellX = new int[Width];
        weightX = new float[Width];
        cellY = new int[Height];
        weightY = new float[Height];
        for (int x = 0; x < Width; x++)
        { double g = (x + .5) / Width * GridX; int c = Math.Min(GridX - 1, (int)g); cellX[x] = c; weightX[x] = (float)(g - c); }
        for (int y = 0; y < Height; y++)
        { double g = (y + .5) / Height * GridY; int c = Math.Min(GridY - 1, (int)g); cellY[y] = c; weightY[y] = (float)(g - c); }
        // A soft vignette keeps the edges, and the controls at the bottom, calm.
        vignette = new float[Width * Height];
        for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++)
            { double dx = (x + .5) / Width - .5, dy = (y + .5) / Height - .5; double r = Math.Sqrt(dx * dx * 1.2 + dy * dy); double bottom = Math.Clamp(((y + .5) / Height - .72) / .28, 0, 1); vignette[y * Width + x] = (float)(Math.Clamp(1.12 - r * .9, 0, 1) * (1 - .45 * bottom * bottom)); }
        scene = previousScene = random.Next(VisualizerScene.All.Length);
        hueOffset = random.NextDouble();
        stroke = Math.Max(1f, Width / 640f);
    }
    // The same visualizer at another resolution: scene, motion and beat state
    // carry over and the current image is resampled, so nothing jumps.
    public FeedbackVisualizer Resized(int width, int height)
    {
        var next = new FeedbackVisualizer(width, height, 1) { Parallelism = Parallelism, random = random, beat = beat, time = time, sceneTime = sceneTime, blend = blend, bass = bass, mid = mid, treble = treble, hueOffset = hueOffset, scene = scene, previousScene = previousScene, SceneSeconds = SceneSeconds, AutoAdvance = AutoAdvance };
        next.SceneChanged = SceneChanged;
        for (int y = 0; y < next.Height; y++)
            for (int x = 0; x < next.Width; x++)
            {
                float u = (x + .5f) * Width / next.Width - .5f, v = (y + .5f) * Height / next.Height - .5f;
                int x0 = Math.Clamp((int)MathF.Floor(u), 0, Width - 1), y0 = Math.Clamp((int)MathF.Floor(v), 0, Height - 1), x1 = Math.Min(x0 + 1, Width - 1), y1 = Math.Min(y0 + 1, Height - 1);
                float ax = Math.Clamp(u - x0, 0, 1), ay = Math.Clamp(v - y0, 0, 1);
                int o = (y * next.Width + x) * 3;
                for (int c = 0; c < 3; c++)
                    next.current[o + c] = (current[(y0 * Width + x0) * 3 + c] * (1 - ax) + current[(y0 * Width + x1) * 3 + c] * ax) * (1 - ay) + (current[(y1 * Width + x0) * 3 + c] * (1 - ax) + current[(y1 * Width + x1) * 3 + c] * ax) * ay;
            }
        return next;
    }
    static byte[] BuildTone()
    {
        // Soft highlight roll-off: values above 1 approach white instead of clipping.
        var lut = new byte[4096];
        for (int i = 0; i < lut.Length; i++)
        { double c = i / 1023.0; double v = (1 - Math.Exp(-1.9 * c)) / (1 - Math.Exp(-1.9 * 1.6)); lut[i] = (byte)Math.Round(Math.Clamp(v, 0, 1) * 255); }
        return lut;
    }
    public void Next() { Select((scene + 1) % VisualizerScene.All.Length); }
    public void Previous() { Select((scene + VisualizerScene.All.Length - 1) % VisualizerScene.All.Length); }
    public void Select(int index)
    {
        index = ((index % VisualizerScene.All.Length) + VisualizerScene.All.Length) % VisualizerScene.All.Length;
        if (index == scene)
            return;
        previousScene = scene;
        scene = index;
        blend = 0;
        sceneTime = 0;
        SceneChanged?.Invoke(Scene);
    }
    // One frame. left/right hold the latest samples (right may equal left for mono).
    public void Render(ReadOnlySpan<float> left, ReadOnlySpan<float> right, int channels, int sampleRate, double dt)
    {
        dt = double.IsFinite(dt) ? Math.Clamp(dt, 0, .1) : 0;
        time += dt;
        sceneTime += dt;
        // Trails add up every frame's lines; above 60 fps each frame draws them
        // weaker in proportion, so the image looks the same at any frame rate.
        waveScale = (float)Math.Clamp(dt * 60, .2, 1);
        var bands = left.Length > 0 && sampleRate >= 8000 ? FullscreenAura.Bands(left, right, channels, sampleRate) : default;
        double Follow(double current, double target, double attack, double release) => current + (target - current) * (1 - Math.Exp(-dt / (target > current ? attack : release)));
        bass = Follow(bass, bands.Bass, .04, .25);
        mid = Follow(mid, bands.Mid, .05, .3);
        treble = Follow(treble, bands.Treble, .03, .2);
        bool onset = beat.Step(bands.Bass, (bands.Bass + bands.Mid + bands.Treble) / 3, dt);
        if (AutoAdvance && blend >= 1 && (sceneTime > SceneSeconds && onset || sceneTime > SceneSeconds + 9))
        { int next = random.Next(VisualizerScene.All.Length - 1); Select(next >= scene ? next + 1 : next); }
        if (blend < 1)
            blend = Math.Min(1, blend + dt / 2.6);
        double w = blend * blend * (3 - 2 * blend);
        var input = new VisualizerInput(time, bass, mid, treble, beat.Energy, beat.Pulse);
        var a = VisualizerScene.All[previousScene];
        var b = Scene;
        var motion = w >= 1 ? b.Motion(input) : VisualizerMotion.Lerp(a.Motion(input), b.Motion(input), w);
        (previous, current) = (current, previous);
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        BuildMesh(motion, dt);
        Warp(motion, w > .5 ? b.Wrap : a.Wrap, dt);
        long t1 = System.Diagnostics.Stopwatch.GetTimestamp();
        double hueBase = hueOffset + time * (a.HueSpeed + (b.HueSpeed - a.HueSpeed) * w) + bass * .08;
        if (w < 1)
            DrawWave(a.Wave, left, right, channels, motion, hueBase, 1 - w);
        DrawWave(b.Wave, left, right, channels, motion, hueBase, w);
        if (onset && motion.BeatRing > 0)
            Ring(Width / 2 + motion.CenterX * Width, Height / 2 + motion.CenterY * Height, Height * (.08 + .12 * random.NextDouble()), hueBase + .5, (float)(.55 * motion.BeatRing));
        long t2 = System.Diagnostics.Stopwatch.GetTimestamp();
        Compose(a.Mirror, b.Mirror, w);
        long t3 = System.Diagnostics.Stopwatch.GetTimestamp();
        double tick = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        WarpMs = (t1 - t0) * tick;
        DrawMs = (t2 - t1) * tick;
        ComposeMs = (t3 - t2) * tick;
    }
    // Wall time of the last frame's stages, for diagnostics and tests.
    public double WarpMs { get; private set; }
    public double DrawMs { get; private set; }
    public double ComposeMs { get; private set; }
    void BuildMesh(in VisualizerMotion m, double dt)
    {
        double frames = dt * 60, aspect = (double)Width / Height;
        double zoom = Math.Pow(Math.Max(.5, m.Zoom), frames), rotation = m.Rotation * frames, swirl = m.Swirl * frames;
        for (int j = 0; j <= GridY; j++)
            for (int i = 0; i <= GridX; i++)
            {
                double px = ((double)i / GridX - .5 - m.CenterX) * aspect, py = (double)j / GridY - .5 - m.CenterY;
                double r = Math.Sqrt(px * px + py * py);
                double z = zoom;
                if (m.ZoomRadial != 0)
                    z = Math.Pow(zoom, 1 + m.ZoomRadial * (r * 1.6 - .5));
                if (m.Ripple != 0)
                    z *= 1 + m.Ripple * .012 * Math.Sin(r * 22 - time * 3.6) * frames;
                double angle = -(rotation + swirl * Math.Max(0, 1 - r * 1.4));
                double c = Math.Cos(angle), s = Math.Sin(angle);
                double sx = (px * c - py * s) / z, sy = (px * s + py * c) / z;
                sx += m.Warp * .006 * frames * Math.Sin(time * m.WarpSpeed * 1.13 + py * m.WarpScale * 6.1 + 1.3);
                sy += m.Warp * .006 * frames * Math.Cos(time * m.WarpSpeed * .91 + px * m.WarpScale * 5.3);
                sx += m.DriftX * .004 * frames;
                sy += m.DriftY * .004 * frames;
                int k = j * (GridX + 1) + i;
                nodeU[k] = (float)((sx / aspect + .5 + m.CenterX) * Width - .5);
                nodeV[k] = (float)((sy + .5 + m.CenterY) * Height - .5);
            }
    }
    // Per-frame values for the row workers; the delegates are created once so
    // frames do not allocate closures.
    readonly float[] colorMatrix = new float[9]; bool warpWrap; float haze = .0015f;
    VisualizerMirror composeFrom, composeTo; float composeWeight;
    Action<int>? warpRow, composeRow;
    // Threads for one frame. A few large bands of rows keep the cores busy with
    // little hand-over and spinning. By default about a third of the
    // processors, at most four: more only adds waiting, not speed.
    public int Parallelism { get; set; } = Math.Clamp(Environment.ProcessorCount / 3, 1, 4);
    Action<int>? bandBody; Action<int>? bandRow; int bandCount, bandRows;
    void Rows(Action<int> row, int rows = -1)
    {
        bandRows = rows < 0 ? Height : rows;
        int threads = Parallelism > 0 ? Parallelism : Environment.ProcessorCount;
        bandCount = Math.Clamp(threads, 1, bandRows);
        if (bandCount == 1)
        { for (int y = 0; y < bandRows; y++) row(y); return; }
        bandRow = row;
        Parallel.For(0, bandCount, bandBody ??= Band);
    }
    void Band(int band) { int start = band * bandRows / bandCount, end = (band + 1) * bandRows / bandCount; var row = bandRow!; for (int y = start; y < end; y++) row(y); }
    void Warp(in VisualizerMotion m, bool wrap, double dt)
    {
        double frames = dt * 60;
        float decay = (float)Math.Pow(Math.Clamp(m.Decay, .5, .999), frames);
        // Rotate colours around the grey axis, a little each frame.
        double angle = m.HueShift * frames * Math.PI * 2, c = Math.Cos(angle), s = Math.Sin(angle), k = (1 - c) / 3, q = Math.Sqrt(1 / 3.0) * s;
        colorMatrix[0] = (float)((c + k) * decay);
        colorMatrix[1] = (float)((k - q) * decay);
        colorMatrix[2] = (float)((k + q) * decay);
        colorMatrix[3] = (float)((k + q) * decay);
        colorMatrix[4] = (float)((c + k) * decay);
        colorMatrix[5] = (float)((k - q) * decay);
        colorMatrix[6] = (float)((k - q) * decay);
        colorMatrix[7] = (float)((k + q) * decay);
        colorMatrix[8] = (float)((c + k) * decay);
        // The haze removed per frame scales with the frame's length, like the decay.
        haze = (float)(.0015 * Math.Clamp(frames, 0, 6));
        warpWrap = wrap;
        Rows(warpRow ??= WarpRow);
    }
    void WarpRow(int y)
    {
        int width = Width, height = Height;
        var src = previous;
        var dst = current;
        var nu = nodeU;
        var nv = nodeV;
        var cm = colorMatrix;
        bool wrap = warpWrap;
        float h = haze;
        float m00 = cm[0], m01 = cm[1], m02 = cm[2], m10 = cm[3], m11 = cm[4], m12 = cm[5], m20 = cm[6], m21 = cm[7], m22 = cm[8];
        int row = cellY[y];
        float fy = weightY[y];
        int top = row * (GridX + 1), bottom = top + GridX + 1;
        // Interpolate the mesh vertically once per row; per pixel only along x.
        Span<float> rowU = stackalloc float[GridX + 1], rowV = stackalloc float[GridX + 1];
        for (int i = 0; i <= GridX; i++)
        { rowU[i] = nu[top + i] + (nu[bottom + i] - nu[top + i]) * fy; rowV[i] = nv[top + i] + (nv[bottom + i] - nv[top + i]) * fy; }
        // Every index below is in range (wrapped or clamped), so the hot loop reads
        // through references without per-access bounds checks.
        ref float s = ref MemoryMarshal.GetArrayDataReference(src);
        ref float d = ref MemoryMarshal.GetArrayDataReference(dst);
        ref int cells = ref MemoryMarshal.GetArrayDataReference(cellX);
        ref float weights = ref MemoryMarshal.GetArrayDataReference(weightX);
        int o = y * width * 3;
        for (int x = 0; x < width; x++, o += 3)
        {
            int col = Unsafe.Add(ref cells, x);
            float fx = Unsafe.Add(ref weights, x);
            float u = rowU[col] + (rowU[col + 1] - rowU[col]) * fx, v = rowV[col] + (rowV[col + 1] - rowV[col]) * fx;
            int x0 = (int)MathF.Floor(u), y0 = (int)MathF.Floor(v);
            float ax = u - x0, ay = v - y0;
            int x1, y1;
            if (wrap)
            { x0 = Wrap(x0, width); y0 = Wrap(y0, height); x1 = x0 + 1 == width ? 0 : x0 + 1; y1 = y0 + 1 == height ? 0 : y0 + 1; }
            else
            { x1 = Math.Clamp(x0 + 1, 0, width - 1); y1 = Math.Clamp(y0 + 1, 0, height - 1); x0 = Math.Clamp(x0, 0, width - 1); y0 = Math.Clamp(y0, 0, height - 1); }
            int i00 = (y0 * width + x0) * 3, i10 = (y0 * width + x1) * 3, i01 = (y1 * width + x0) * 3, i11 = (y1 * width + x1) * 3;
            float w00 = (1 - ax) * (1 - ay), w10 = ax * (1 - ay), w01 = (1 - ax) * ay, w11 = ax * ay;
            float r = Unsafe.Add(ref s, i00) * w00 + Unsafe.Add(ref s, i10) * w10 + Unsafe.Add(ref s, i01) * w01 + Unsafe.Add(ref s, i11) * w11;
            float g = Unsafe.Add(ref s, i00 + 1) * w00 + Unsafe.Add(ref s, i10 + 1) * w10 + Unsafe.Add(ref s, i01 + 1) * w01 + Unsafe.Add(ref s, i11 + 1) * w11;
            float b = Unsafe.Add(ref s, i00 + 2) * w00 + Unsafe.Add(ref s, i10 + 2) * w10 + Unsafe.Add(ref s, i01 + 2) * w01 + Unsafe.Add(ref s, i11 + 2) * w11;
            // Subtract a little so trails reach true black instead of a faint haze.
            Unsafe.Add(ref d, o) = MathF.Max(0, r * m00 + g * m01 + b * m02 - h);
            Unsafe.Add(ref d, o + 1) = MathF.Max(0, r * m10 + g * m11 + b * m12 - h);
            Unsafe.Add(ref d, o + 2) = MathF.Max(0, r * m20 + g * m21 + b * m22 - h);
        }
    }
    // Wrap without a division in the common in-range case.
    static int Wrap(int value, int size) { if ((uint)value < (uint)size) return value; value %= size; return value < 0 ? value + size : value; }
    static (float R, float G, float B) Hue(double h, double saturation = .85)
    {
        h = (h % 1 + 1) % 1 * 6;
        int sector = (int)h;
        double f = h - sector, p = 1 - saturation, qv = 1 - saturation * f, t = 1 - saturation * (1 - f);
        return sector switch { 0 => (1, (float)t, (float)p), 1 => ((float)qv, 1, (float)p), 2 => ((float)p, 1, (float)t), 3 => ((float)p, (float)qv, 1), 4 => ((float)t, (float)p, 1), _ => (1, (float)p, (float)qv) };
    }
    void Splat(float x, float y, float r, float g, float b)
    {
        int x0 = (int)MathF.Floor(x), y0 = (int)MathF.Floor(y);
        if (x0 < 0 || y0 < 0 || x0 >= Width - 1 || y0 >= Height - 1)
            return;
        float ax = x - x0, ay = y - y0;
        void Add(int px, int py, float weight)
        { int o = (py * Width + px) * 3; current[o] += r * weight; current[o + 1] += g * weight; current[o + 2] += b * weight; }
        Add(x0, y0, (1 - ax) * (1 - ay));
        Add(x0 + 1, y0, ax * (1 - ay));
        Add(x0, y0 + 1, (1 - ax) * ay);
        Add(x0 + 1, y0 + 1, ax * ay);
    }
    void Line(float x0, float y0, float x1, float y1, float r, float g, float b)
    {
        // Splats 0.35 px apart, each weaker in proportion, so the line is even
        // instead of beading where the spacing beats against the pixel grid.
        float dx = x1 - x0, dy = y1 - y0, length = MathF.Sqrt(dx * dx + dy * dy);
        int steps = Math.Clamp((int)(length / .35f), 1, 3200);
        r *= .5f;
        g *= .5f;
        b *= .5f;
        // Wider lines at higher resolutions: parallel passes about 0.9 px apart.
        int passes = Math.Max(1, (int)MathF.Round(stroke));
        float nx = length > 0 ? -dy / length : 0, ny = length > 0 ? dx / length : 0;
        for (int p = 0; p < passes; p++)
        {
            float offset = (p - (passes - 1) / 2f) * .9f, ox = nx * offset, oy = ny * offset;
            for (int i = 0; i <= steps; i++)
            { float t = (float)i / steps; Splat(x0 + dx * t + ox, y0 + dy * t + oy, r, g, b); }
        }
    }
    void DrawWave(VisualizerWave wave, ReadOnlySpan<float> left, ReadOnlySpan<float> right, int channels, in VisualizerMotion m, double hue, double weight)
    {
        if (weight <= .01)
            return;
        int n = Math.Min(256, Math.Max(2, left.Length));
        float scale = (float)m.WaveScale;
        var (cr, cg, cb) = Hue(hue);
        float intensity = (float)(.5 * m.WaveGlow * weight) * waveScale;
        cr *= intensity;
        cg *= intensity;
        cb *= intensity;
        float Sample(ReadOnlySpan<float> s, int i)
        { if (s.Length == 0) return 0; float v = s[(int)((long)i * (s.Length - 1) / Math.Max(1, n - 1))]; return float.IsFinite(v) ? Math.Clamp(v, -1, 1) : 0; }
        var rightSpan = channels > 1 && right.Length > 0 ? right : left;
        float centerX = Width / 2f + (float)m.CenterX * Width, centerY = Height / 2f + (float)m.CenterY * Height;
        int count = 0;
        for (int i = 0; i < n; i++)
        {
            float l = Sample(left, i), r = Sample(rightSpan, i), x, y;
            switch (wave)
            {
                case VisualizerWave.Line:
                    x = (float)i / (n - 1) * Width;
                    y = centerY + (l + r) * .5f * Height * .3f * scale;
                    break;
                case VisualizerWave.Stereo:
                    x = centerX + l * Height * .42f * scale;
                    y = centerY - r * Height * .42f * scale;
                    break;
                default:
                    double angle = (double)i / n * Math.PI * 2;
                    float radius = Height * (.2f + .08f * (float)bass) + (l + r) * .5f * Height * .12f * scale;
                    x = centerX + (float)Math.Cos(angle) * radius;
                    y = centerY + (float)Math.Sin(angle) * radius;
                    break;
            }
            wavePoints[count * 2] = x;
            wavePoints[count * 2 + 1] = y;
            count++;
        }
        if (wave == VisualizerWave.Dots)
        {
            float s = stroke * .7f;
            for (int i = 0; i < count; i++)
            { float x = wavePoints[i * 2], y = wavePoints[i * 2 + 1]; Splat(x, y, cr * 3, cg * 3, cb * 3); Splat(x + s, y, cr * 1.5f, cg * 1.5f, cb * 1.5f); Splat(x, y + s, cr * 1.5f, cg * 1.5f, cb * 1.5f); Splat(x - s, y, cr * 1.5f, cg * 1.5f, cb * 1.5f); Splat(x, y - s, cr * 1.5f, cg * 1.5f, cb * 1.5f); }
            return;
        }
        for (int i = 1; i < count; i++)
            Line(wavePoints[i * 2 - 2], wavePoints[i * 2 - 1], wavePoints[i * 2], wavePoints[i * 2 + 1], cr, cg, cb);
        if (wave == VisualizerWave.Circle)
            Line(wavePoints[count * 2 - 2], wavePoints[count * 2 - 1], wavePoints[0], wavePoints[1], cr, cg, cb);
    }
    void Ring(double cx, double cy, double radius, double hue, float intensity)
    {
        var (r, g, b) = Hue(hue, .7);
        r *= intensity;
        g *= intensity;
        b *= intensity;
        int steps = Math.Clamp((int)(radius * 2 * Math.PI / .8), 24, 6000);
        int passes = Math.Max(1, (int)MathF.Round(stroke));
        for (int p = 0; p < passes; p++)
        { double rr = radius + (p - (passes - 1) / 2.0) * .9; for (int i = 0; i < steps; i++) { double a = i * Math.PI * 2 / steps; Splat((float)(cx + Math.Cos(a) * rr), (float)(cy + Math.Sin(a) * rr), r, g, b); } }
    }
    // Tone-maps the float image into Pixels. Mirrors keep the brightest of the
    // symmetric pixels, so everything drawn shows in every quarter; mirror
    // changes crossfade while scenes blend.
    void Compose(VisualizerMirror from, VisualizerMirror to, double weight)
    {
        composeFrom = from;
        composeTo = to;
        composeWeight = (float)weight;
        // A settled mirrored scene computes each group of symmetric pixels once.
        if (to != VisualizerMirror.None && (from == to || weight >= 1))
        { Rows(mirrorRow ??= MirrorRow, to == VisualizerMirror.Quad ? (Height + 1) / 2 : Height); return; }
        Rows(composeRow ??= ComposeRow);
    }
    Action<int>? mirrorRow;
    void MirrorRow(int y)
    {
        int width = Width, half = (width + 1) / 2;
        bool quad = composeTo == VisualizerMirror.Quad;
        int my = Height - 1 - y;
        ref byte output = ref MemoryMarshal.GetArrayDataReference(Pixels);
        ref byte tone = ref MemoryMarshal.GetArrayDataReference(Tone);
        ref float vig = ref MemoryMarshal.GetArrayDataReference(vignette);
        for (int x = 0; x < half; x++)
        {
            int mx = width - 1 - x;
            var (r, g, b) = Mirrored(composeTo, x, y);
            Put(ref output, ref tone, ref vig, y * width + x, r, g, b);
            if (mx != x)
                Put(ref output, ref tone, ref vig, y * width + mx, r, g, b);
            if (quad && my != y)
            { Put(ref output, ref tone, ref vig, my * width + x, r, g, b); if (mx != x) Put(ref output, ref tone, ref vig, my * width + mx, r, g, b); }
        }
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static void Put(ref byte output, ref byte tone, ref float vig, int p, float r, float g, float b)
    {
        float v = Unsafe.Add(ref vig, p) * 1023;
        Unsafe.As<byte, uint>(ref Unsafe.Add(ref output, p * 4)) = Unsafe.Add(ref tone, ToneIndex(b * v)) | (uint)Unsafe.Add(ref tone, ToneIndex(g * v)) << 8 | (uint)Unsafe.Add(ref tone, ToneIndex(r * v)) << 16 | 0xFF000000u;
    }
    void ComposeRow(int y)
    {
        int width = Width;
        float wt = composeWeight;
        bool single = composeFrom == composeTo || wt >= 1;
        ref byte output = ref MemoryMarshal.GetArrayDataReference(Pixels);
        ref byte tone = ref MemoryMarshal.GetArrayDataReference(Tone);
        ref float vig = ref MemoryMarshal.GetArrayDataReference(vignette);
        int p = y * width, o = p * 4;
        if (single && composeTo == VisualizerMirror.None)
        {
            // Most scenes: no mirror, no blend. One pass, one 32-bit write per pixel.
            ref float img = ref MemoryMarshal.GetArrayDataReference(current);
            for (int x = 0, i = p * 3; x < width; x++, p++, o += 4, i += 3)
            {
                float v = Unsafe.Add(ref vig, p) * 1023;
                uint pixel = Unsafe.Add(ref tone, ToneIndex(Unsafe.Add(ref img, i + 2) * v)) | (uint)Unsafe.Add(ref tone, ToneIndex(Unsafe.Add(ref img, i + 1) * v)) << 8 | (uint)Unsafe.Add(ref tone, ToneIndex(Unsafe.Add(ref img, i) * v)) << 16 | 0xFF000000u;
                Unsafe.As<byte, uint>(ref Unsafe.Add(ref output, o)) = pixel;
            }
            return;
        }
        for (int x = 0; x < width; x++, p++, o += 4)
        {
            var (r, g, b) = Mirrored(composeTo, x, y);
            if (!single)
            { var (ar, ag, ab) = Mirrored(composeFrom, x, y); r = ar + (r - ar) * wt; g = ag + (g - ag) * wt; b = ab + (b - ab) * wt; }
            float v = Unsafe.Add(ref vig, p) * 1023;
            Unsafe.As<byte, uint>(ref Unsafe.Add(ref output, o)) = Unsafe.Add(ref tone, ToneIndex(b * v)) | (uint)Unsafe.Add(ref tone, ToneIndex(g * v)) << 8 | (uint)Unsafe.Add(ref tone, ToneIndex(r * v)) << 16 | 0xFF000000u;
        }
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static int ToneIndex(float value) => value > 0 ? value < 4095 ? (int)value : 4095 : 0;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    (float R, float G, float B) Mirrored(VisualizerMirror mirror, int x, int y)
    {
        ref float img = ref MemoryMarshal.GetArrayDataReference(current);
        int width = Width, i = (y * width + x) * 3;
        float r = Unsafe.Add(ref img, i), g = Unsafe.Add(ref img, i + 1), b = Unsafe.Add(ref img, i + 2);
        if (mirror == VisualizerMirror.None)
            return (r, g, b);
        int mx = width - 1 - x, j = (y * width + mx) * 3;
        r = MathF.Max(r, Unsafe.Add(ref img, j));
        g = MathF.Max(g, Unsafe.Add(ref img, j + 1));
        b = MathF.Max(b, Unsafe.Add(ref img, j + 2));
        if (mirror == VisualizerMirror.Quad)
        {
            int my = Height - 1 - y, k = (my * width + x) * 3, l = (my * width + mx) * 3;
            r = MathF.Max(r, MathF.Max(Unsafe.Add(ref img, k), Unsafe.Add(ref img, l)));
            g = MathF.Max(g, MathF.Max(Unsafe.Add(ref img, k + 1), Unsafe.Add(ref img, l + 1)));
            b = MathF.Max(b, MathF.Max(Unsafe.Add(ref img, k + 2), Unsafe.Add(ref img, l + 2)));
        }
        return (r, g, b);
    } // Average output brightness 0..1, for tests and diagnostics.
    public double MeanBrightness() { long sum = 0; for (int i = 0; i < Pixels.Length; i += 4) sum += Pixels[i] + Pixels[i + 1] + Pixels[i + 2]; return sum / (Pixels.Length / 4 * 3 * 255.0); }
}
