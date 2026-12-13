using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using NAudio.Wave;

namespace Faemyr;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum EqualizerBandType { Peak, LowShelf, HighShelf, LowPass, HighPass }

public sealed record EqualizerBand(EqualizerBandType Type, double Frequency, double GainDb, double Q, bool Enabled = true)
{
    public const double MinFrequency = 10, MaxFrequency = 40000, MaxGain = 24, MinQ = .1, MaxQ = 20;
    [JsonIgnore] public bool Valid => Enum.IsDefined(Type) && double.IsFinite(Frequency) && double.IsFinite(GainDb) && double.IsFinite(Q) && Frequency is >= MinFrequency and <= MaxFrequency && Math.Abs(GainDb) <= MaxGain && Q is >= MinQ and <= MaxQ;
    // Pass filters always shape the signal; peak and shelf bands only with gain.
    [JsonIgnore] public bool Shapes => Enabled && (Type is EqualizerBandType.LowPass or EqualizerBandType.HighPass || Math.Abs(GainDb) > 1e-9);
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CrossfeedLevel { Off, Light, ChuMoy, JanMeier }

// Immutable settings snapshot shared with the audio thread. Crossfeed is
// independent of the equalizer switch and runs in the same stage after it.
public sealed record EqualizerProfile(bool Enabled, double PreampDb, IReadOnlyList<EqualizerBand> Bands, CrossfeedLevel Crossfeed = CrossfeedLevel.Off)
{
    public static readonly EqualizerProfile Off = new(false, 0, []);
    public bool EqualizerChanges => Enabled && (PreampDb < -1e-9 || Bands.Any(b => b.Shapes));
    public bool ChangesSamples => EqualizerChanges || Crossfeed != CrossfeedLevel.Off;
    // Crossfeed mixes a left and a right channel, so only stereo is processed.
    public bool ChangesSamplesFor(int channels) => EqualizerChanges || Crossfeed != CrossfeedLevel.Off && channels == 2;
}

// Bauer stereophonic-to-binaural crossfeed (the bs2b design): each ear gets
// its own channel through a high-frequency boost plus the other channel
// through a first-order low-pass, the mix scaled so a mono signal keeps its
// level. Independent implementation of the published filter structure.
public sealed record CrossfeedDesign(CrossfeedLevel Level, double CutHz, double FeedDb, double LowA0, double LowB1, double HighA0, double HighA1, double HighB1, double Gain)
{
    public static (double CutHz, double FeedDb) Settings(CrossfeedLevel level) => level switch { CrossfeedLevel.Light => (700, 4.5), CrossfeedLevel.ChuMoy => (700, 6), CrossfeedLevel.JanMeier => (650, 9.5), _ => (0, 0) };
    public static CrossfeedDesign? Create(CrossfeedLevel level, int sampleRate)
    {
        if (level == CrossfeedLevel.Off || !Enum.IsDefined(level) || sampleRate <= 0)
            return null;
        var (cut, feed) = Settings(level);
        double lowDb = feed * -5 / 6 - 3, highDb = feed / 6 - 3, lowGain = Math.Pow(10, lowDb / 20), highGain = 1 - Math.Pow(10, highDb / 20);
        double highCut = Math.Min(cut * Math.Pow(2, (lowDb - 20 * Math.Log10(highGain)) / 12), sampleRate * .45);
        double xl = Math.Exp(-2 * Math.PI * cut / sampleRate), xh = Math.Exp(-2 * Math.PI * highCut / sampleRate);
        double lowA0 = lowGain * (1 - xl), highA0 = 1 - highGain * (1 - xh), highA1 = -xh;
        double gain = 1 / (1 - highGain + lowGain);
        // The DC normalisation can leave a small boost where both paths add up in
        // phase; lower the gain so no frequency is raised above its input level.
        double peak = 0;
        for (int i = 0; i < 512; i++)
        {
            double f = 10 * Math.Pow(sampleRate * .4995 / 10, i / 511.0);
            var z = Complex.FromPolarCoordinates(1, -2 * Math.PI * f / sampleRate);
            peak = Math.Max(peak, ((highA0 + highA1 * z) / (1 - xh * z)).Magnitude + (lowA0 / (1 - xl * z)).Magnitude);
        }
        if (peak * gain > 1)
            gain = 1 / peak;
        return new(level, cut, feed, lowA0, xl, highA0, highA1, xh, gain);
    }
    // Left and right in, left and right out; state holds low[2], high[2], last input[2].
    public void Process(ref double left, ref double right, double[] state)
    {
        double l = left, r = right;
        state[0] = LowA0 * l + LowB1 * state[0];
        state[1] = LowA0 * r + LowB1 * state[1];
        state[2] = HighA0 * l + HighA1 * state[4] + HighB1 * state[2];
        state[3] = HighA0 * r + HighA1 * state[5] + HighB1 * state[3];
        state[4] = l;
        state[5] = r;
        left = (state[2] + state[1]) * Gain;
        right = (state[3] + state[0]) * Gain;
    }
}

// Settings and playback swap profiles without locks; the audio thread picks
// up a new reference on its next buffer.
public sealed class EqualizerControl
{
    EqualizerProfile profile = EqualizerProfile.Off;
    public EqualizerProfile Profile { get => Volatile.Read(ref profile); set => Volatile.Write(ref profile, value ?? EqualizerProfile.Off); }
}

// RBJ Audio EQ Cookbook biquad, normalized so a0 = 1.
public readonly record struct Biquad(double B0, double B1, double B2, double A1, double A2)
{
    public static Biquad? Design(EqualizerBand band, int sampleRate)
    {
        if (!band.Shapes || !band.Valid || sampleRate <= 0)
            return null;
        // Bands at or above Nyquist cannot be realized at this sample rate.
        if (band.Frequency >= sampleRate * .49)
            return null;
        double w = 2 * Math.PI * band.Frequency / sampleRate, cos = Math.Cos(w), sin = Math.Sin(w), alpha = sin / (2 * band.Q), a = Math.Pow(10, band.GainDb / 40), root = 2 * Math.Sqrt(a) * alpha;
        (double b0, double b1, double b2, double a0, double a1, double a2) = band.Type switch
        {
            EqualizerBandType.Peak => (1 + alpha * a, -2 * cos, 1 - alpha * a, 1 + alpha / a, -2 * cos, 1 - alpha / a),
            EqualizerBandType.LowShelf => (a * ((a + 1) - (a - 1) * cos + root), 2 * a * ((a - 1) - (a + 1) * cos), a * ((a + 1) - (a - 1) * cos - root), (a + 1) + (a - 1) * cos + root, -2 * ((a - 1) + (a + 1) * cos), (a + 1) + (a - 1) * cos - root),
            EqualizerBandType.HighShelf => (a * ((a + 1) + (a - 1) * cos + root), -2 * a * ((a - 1) + (a + 1) * cos), a * ((a + 1) + (a - 1) * cos - root), (a + 1) - (a - 1) * cos + root, 2 * ((a - 1) - (a + 1) * cos), (a + 1) - (a - 1) * cos - root),
            EqualizerBandType.LowPass => ((1 - cos) / 2, 1 - cos, (1 - cos) / 2, 1 + alpha, -2 * cos, 1 - alpha),
            _ => ((1 + cos) / 2, -(1 + cos), (1 + cos) / 2, 1 + alpha, -2 * cos, 1 - alpha)
        };
        return new(b0 / a0, b1 / a0, b2 / a0, a1 / a0, a2 / a0);
    }
    public Complex Response(double frequency, int sampleRate)
    {
        var z1 = Complex.FromPolarCoordinates(1, -2 * Math.PI * frequency / sampleRate);
        var z2 = z1 * z1;
        return (B0 + B1 * z1 + B2 * z2) / (1 + A1 * z1 + A2 * z2);
    }
}

// Filters and headroom for one profile at one sample rate. The preamp is
// lowered automatically so the curve never boosts above full scale; there is
// no compressor or limiter.
public sealed class EqualizerDesign
{
    public EqualizerProfile Profile { get; }
    public int SampleRate { get; }
    public Biquad[] Filters { get; }
    public double PeakBoostDb { get; }
    public double EffectivePreampDb { get; }
    public double Gain { get; }
    public CrossfeedDesign? Crossfeed { get; }
    EqualizerDesign(EqualizerProfile profile, int sampleRate, Biquad[] filters, double peak, double preamp, CrossfeedDesign? crossfeed) { Profile = profile; SampleRate = sampleRate; Filters = filters; PeakBoostDb = peak; EffectivePreampDb = preamp; Gain = Math.Pow(10, preamp / 20); Crossfeed = crossfeed; }
    public static EqualizerDesign Create(EqualizerProfile profile, int sampleRate, int channels = 2)
    {
        var crossfeed = channels == 2 ? CrossfeedDesign.Create(profile.Crossfeed, sampleRate) : null;
        if (!profile.Enabled)
            return new(profile, sampleRate, [], 0, 0, crossfeed);
        var filters = profile.Bands.Select(b => Biquad.Design(b, sampleRate)).OfType<Biquad>().ToArray();
        double peak = 0;
        if (filters.Length > 0)
        {
            double top = sampleRate * .4995, low = 10;
            foreach (double f in Enumerable.Range(0, 1024).Select(i => low * Math.Pow(top / low, i / 1023.0)).Concat(profile.Bands.Where(b => b.Shapes).Select(b => b.Frequency).Where(f => f < top)))
                peak = Math.Max(peak, FiltersDb(filters, f, sampleRate));
        }
        double preamp = Math.Min(double.IsFinite(profile.PreampDb) ? Math.Clamp(profile.PreampDb, EqualizerPreferences.MinPreamp, 0) : 0, -peak);
        return new(profile, sampleRate, filters, peak, preamp, crossfeed);
    }
    static double FiltersDb(Biquad[] filters, double frequency, int sampleRate)
    {
        Complex h = Complex.One;
        foreach (var f in filters)
            h *= f.Response(frequency, sampleRate);
        return 20 * Math.Log10(Math.Max(h.Magnitude, 1e-12));
    }
    public double ResponseDb(double frequency) => FiltersDb(Filters, frequency, SampleRate) + EffectivePreampDb;
}

// Transposed direct form II, double precision, independent state per channel.
sealed class EqualizerChain
{
    readonly Biquad[] filters; readonly double gain; readonly int channels; readonly CrossfeedDesign? crossfeed;
    public double[] State { get; }
    public double[] CrossfeedState { get; } = new double[6];
    public EqualizerChain(EqualizerDesign design, int channels, EqualizerChain? from)
    {
        filters = design.Filters;
        gain = design.Gain;
        this.channels = channels;
        crossfeed = channels == 2 ? design.Crossfeed : null;
        State = new double[Math.Max(1, filters.Length * channels * 2)];
        // Same filter count: continue from the previous state so edits do not restart the filters.
        if (from != null && from.State.Length == State.Length)
            Array.Copy(from.State, State, State.Length);
        if (from != null)
            Array.Copy(from.CrossfeedState, CrossfeedState, CrossfeedState.Length);
    }
    // One sample frame in place: the equalizer per channel, then crossfeed.
    public void ProcessFrame(double[] frame)
    {
        for (int channel = 0; channel < channels; channel++)
            frame[channel] = Process(frame[channel], channel);
        if (crossfeed != null)
            crossfeed.Process(ref frame[0], ref frame[1], CrossfeedState);
    }
    public double Process(double x, int channel)
    {
        x *= gain;
        int s = channel * filters.Length * 2;
        for (int i = 0; i < filters.Length; i++, s += 2)
        {
            ref readonly var c = ref filters[i];
            double y = c.B0 * x + State[s];
            State[s] = c.B1 * x - c.A1 * y + State[s + 1];
            State[s + 1] = c.B2 * x - c.A2 * y;
            x = y;
        }
        return x;
    }
    // Keep decaying tails out of the denormal range.
    public void Flush() { for (int i = 0; i < State.Length; i++) if (Math.Abs(State[i]) < 1e-30) State[i] = 0; for (int i = 0; i < CrossfeedState.Length; i++) if (Math.Abs(CrossfeedState[i]) < 1e-30) CrossfeedState[i] = 0; }
}

// Applies the current equalizer profile in double precision. Playback uses
// the format-preserving form right before the device, after read-ahead, so
// edits are heard within the device buffer. Profile changes are crossfaded
// over 20 ms, so live edits do not click or reopen the device.
public sealed class EqualizerSource : IWaveProvider, IRealtimeAudio
{
    readonly IWaveProvider source; readonly WaveFormat input; readonly EqualizerControl control; readonly int inputBytes, outputBytes; readonly bool outputFloat; readonly double scale; byte[] scratch = [];
    readonly double[] frameNew, frameOld;
    EqualizerProfile? profile; EqualizerChain chain = null!; EqualizerChain? fading; int fadeLeft, fadeTotal;
    public WaveFormat WaveFormat { get; }
    public EqualizerDesign Design { get; private set; } = null!;
    public long ClippedSamples { get; private set; }
    // A decoder underflow is passed through, not mistaken for the end of the stream.
    public bool EndOfStream => source is not IRealtimeAudio live || live.EndOfStream;
    public bool Buffering => source is IRealtimeAudio live && live.Buffering;
    // Output in exactly the input format and header (device format at the end of the path).
    public static EqualizerSource Preserving(IWaveProvider source, EqualizerControl control) => new(source, control, 0);
    public EqualizerSource(IWaveProvider source, EqualizerControl control, int outputBits = 32)
    {
        this.source = source;
        this.control = control;
        input = source.WaveFormat.AsStandardWaveFormat();
        if (outputBits is not 0 and not 24 and not 32)
            throw new ArgumentException("Ekolayzır çıkışı 24 veya 32 bit olmalı.");
        if (!(input.Encoding == WaveFormatEncoding.Pcm && input.BitsPerSample is 8 or 16 or 24 or 32 || input.Encoding == WaveFormatEncoding.IeeeFloat && input.BitsPerSample is 32 or 64))
            throw new NotSupportedException("Bu PCM türüne ekolayzır uygulanamıyor.");
        inputBytes = input.BitsPerSample / 8;
        if (outputBits == 0)
        { WaveFormat = source.WaveFormat; outputFloat = input.Encoding == WaveFormatEncoding.IeeeFloat; outputBytes = inputBytes; }
        else
        { WaveFormat = new(input.SampleRate, outputBits, input.Channels); outputBytes = outputBits / 8; }
        scale = Math.Pow(2, outputBytes * 8 - 1);
        frameNew = new double[input.Channels];
        frameOld = new double[input.Channels];
        Apply(control.Profile, false);
    }
    void Apply(EqualizerProfile next, bool crossfade)
    {
        var design = EqualizerDesign.Create(next, input.SampleRate, input.Channels);
        var replacement = new EqualizerChain(design, input.Channels, chain);
        if (crossfade && chain != null)
        { fading = chain; fadeTotal = fadeLeft = Math.Max(1, input.SampleRate / 50); }
        chain = replacement;
        profile = next;
        Design = design;
    }
    double Sample(ReadOnlySpan<byte> b) => input.Encoding == WaveFormatEncoding.IeeeFloat ? inputBytes == 4 ? BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(b)) : BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64LittleEndian(b)) : inputBytes switch { 1 => (b[0] - 128) / 128d, 2 => BinaryPrimitives.ReadInt16LittleEndian(b) / 32768d, 3 => ((b[0] | b[1] << 8 | b[2] << 16) << 8 >> 8) / 8388608d, _ => BinaryPrimitives.ReadInt32LittleEndian(b) / 2147483648d };
    public int Read(byte[] buffer, int offset, int count)
    {
        var next = control.Profile;
        if (!ReferenceEquals(next, profile))
            Apply(next, true);
        int frames = count / WaveFormat.BlockAlign, required = frames * input.BlockAlign;
        if (required == 0)
            return 0;
        if (scratch.Length < required)
            scratch = new byte[required];
        int read = source.Read(scratch, 0, required);
        if (read % input.BlockAlign != 0)
            throw new InvalidDataException("Eksik PCM örnek çerçevesi.");
        int readFrames = read / input.BlockAlign, channels = input.Channels, pos = offset;
        for (int frame = 0; frame < readFrames; frame++)
        {
            double mix = 0;
            if (fading != null)
            { mix = 1 - fadeLeft / (double)fadeTotal; }
            for (int channel = 0; channel < channels; channel++)
            { double x = Sample(scratch.AsSpan((frame * channels + channel) * inputBytes, inputBytes)); frameNew[channel] = frameOld[channel] = double.IsFinite(x) ? x : 0; }
            chain.ProcessFrame(frameNew);
            if (fading != null)
                fading.ProcessFrame(frameOld);
            for (int channel = 0; channel < channels; channel++)
            {
                double y = frameNew[channel];
                if (fading != null)
                { double old = frameOld[channel]; y = old + (y - old) * mix; }
                if (outputFloat)
                {
                    if (y > 1)
                    { y = 1; ClippedSamples++; }
                    else if (y < -1)
                    { y = -1; ClippedSamples++; }
                    if (outputBytes == 4)
                        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(pos), BitConverter.SingleToInt32Bits((float)y));
                    else
                        BinaryPrimitives.WriteInt64LittleEndian(buffer.AsSpan(pos), BitConverter.DoubleToInt64Bits(y));
                }
                else
                {
                    double scaled = Math.Round(y * scale, MidpointRounding.ToEven);
                    if (scaled > scale - 1)
                    { scaled = scale - 1; ClippedSamples++; }
                    else if (scaled < -scale)
                    { scaled = -scale; ClippedSamples++; }
                    long n = (long)scaled;
                    if (outputBytes == 1)
                        buffer[pos] = (byte)(n + 128);
                    else
                        for (int b = 0; b < outputBytes; b++)
                            buffer[pos + b] = (byte)(n >> (b * 8));
                }
                pos += outputBytes;
            }
            if (fading != null && --fadeLeft <= 0)
                fading = null;
        }
        chain.Flush();
        fading?.Flush();
        return readFrames * WaveFormat.BlockAlign;
    }
}

public sealed class EqualizerPreset
{
    public string Name { get; set; } = "";
    public double PreampDb { get; set; }
    public List<EqualizerBand> Bands { get; set; } = [];
}

public sealed class EqualizerPreferences
{
    public const int MaxBands = 10; public const double MinPreamp = -30;
    public bool Enabled { get; set; }
    public double PreampDb { get; set; }
    public List<EqualizerBand> Bands { get; set; } = [];
    public string PresetName { get; set; } = "";
    public List<EqualizerPreset> Presets { get; set; } = [];
    public CrossfeedLevel Crossfeed { get; set; }
    public EqualizerProfile Profile() => new(Enabled, PreampDb, Bands.ToArray(), Crossfeed);
    public EqualizerPreferences Copy() => JsonSerializer.Deserialize<EqualizerPreferences>(JsonSerializer.Serialize(this))!;
    static double Preamp(double value) => double.IsFinite(value) ? Math.Clamp(value, MinPreamp, 0) : 0;
    static List<EqualizerBand> Clean(List<EqualizerBand>? bands) => (bands ?? []).Where(b => b != null && b.Valid).Take(MaxBands).ToList();
    public void Normalize()
    {
        PreampDb = Preamp(PreampDb);
        Bands = Clean(Bands);
        PresetName ??= "";
        if (!Enum.IsDefined(Crossfeed))
            Crossfeed = CrossfeedLevel.Off;
        Presets = (Presets ?? []).Where(p => p != null && !string.IsNullOrWhiteSpace(p.Name)).GroupBy(p => p.Name.Trim(), StringComparer.OrdinalIgnoreCase).Select(g => g.Last()).Select(p => new EqualizerPreset { Name = p.Name.Trim(), PreampDb = Preamp(p.PreampDb), Bands = Clean(p.Bands) }).ToList();
    }
    public static EqualizerPreferences Load(string path) { var value = PlayerJson.Read<EqualizerPreferences>(path) ?? new(); value.Normalize(); return value; }
    public void Save(string path) { Normalize(); PlayerJson.Write(path, this); }
}

// Reads AutoEQ "ParametricEQ.txt" and Equalizer APO filter lines.
public static class ParametricEqualizerFile
{
    public sealed record Result(EqualizerPreset Preset, List<string> Warnings);
    static readonly Regex Filter = new(@"^\s*Filter\s*\d*\s*:\s*(?<state>ON|OFF)\s+(?<type>[A-Z]+)(?:\s+-?[\d.]+\s*dB)?\s+Fc\s+(?<fc>[\d.]+)\s*Hz(?:\s+Gain\s+(?<gain>[-+]?[\d.]+)\s*dB)?(?:\s+Q\s+(?<q>[\d.]+))?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex PreampLine = new(@"^\s*Preamp\s*:\s*(?<value>[-+]?[\d.]+)\s*dB", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static double Number(string text) => double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
    public static Result Parse(string text, string name)
    {
        var preset = new EqualizerPreset { Name = name };
        var warnings = new List<string>();
        int ignored = 0;
        foreach (var raw in text.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
                continue;
            if (PreampLine.Match(line) is { Success: true } pre)
            { preset.PreampDb = Math.Clamp(Number(pre.Groups["value"].Value), EqualizerPreferences.MinPreamp, 0); continue; }
            var m = Filter.Match(line);
            if (!m.Success)
            { ignored++; continue; }
            if (m.Groups["state"].Value.Equals("OFF", StringComparison.OrdinalIgnoreCase))
                continue;
            EqualizerBandType? type = m.Groups["type"].Value.ToUpperInvariant() switch { "PK" or "PEQ" => EqualizerBandType.Peak, "LS" or "LSC" => EqualizerBandType.LowShelf, "HS" or "HSC" => EqualizerBandType.HighShelf, "LP" or "LPQ" => EqualizerBandType.LowPass, "HP" or "HPQ" => EqualizerBandType.HighPass, _ => null };
            if (type == null)
            { warnings.Add(L.T("Desteklenmeyen filtre atlandı: ") + line); continue; }
            double gain = m.Groups["gain"].Success ? Number(m.Groups["gain"].Value) : 0, q = m.Groups["q"].Success ? Number(m.Groups["q"].Value) : .707;
            var band = new EqualizerBand(type.Value, Number(m.Groups["fc"].Value), gain, q);
            if (!band.Valid)
            { warnings.Add(L.T("Aralık dışındaki filtre atlandı: ") + line); continue; }
            if (preset.Bands.Count >= EqualizerPreferences.MaxBands)
            { warnings.Add(L.T($"En fazla {EqualizerPreferences.MaxBands} bant içe aktarılır; fazlası atlandı.")); break; }
            preset.Bands.Add(band);
        }
        if (ignored > 0)
            warnings.Add(L.T($"{ignored} satır filtre olarak tanınmadı ve atlandı."));
        return new(preset, warnings.Distinct().ToList());
    }
}
