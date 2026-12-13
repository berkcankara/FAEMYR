using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;
using NAudio.Wave;

namespace Faemyr;
// The surface AudioEngine drives, shared by the WASAPI and ASIO outputs.
// GetPosition counts bytes of OutputWaveFormat that have been handed to the device.
public interface IAudioOutput : IDisposable
{
    PlaybackState PlaybackState { get; }
    WaveFormat OutputWaveFormat { get; }
    bool DeviceStarted { get; }
    int StartCount { get; }
    event EventHandler<StoppedEventArgs>? PlaybackStopped;
    void Play();
    void StartPaused();
    void Pause();
    void Stop();
    long GetPosition();
}
public sealed class AsioResetException(string message) : Exception(message);
public sealed record AsioFidelity(bool Allowed, bool Exact, string Note);
// Sample formats an ASIO driver asks for, and how a source maps onto them.
// Integer samples are only ever widened (shifted left), never reduced, unless
// the payload was already processed (gain, equalizer, resampling).
public static class AsioSamples
{
    public static bool IsDsd(AsioSampleKind kind) => kind is AsioSampleKind.DsdInt8LSB1 or AsioSampleKind.DsdInt8MSB1 or AsioSampleKind.DsdInt8NER8;
    public static bool IsFloat(AsioSampleKind kind) => kind is AsioSampleKind.Float32LSB or AsioSampleKind.Float64LSB or AsioSampleKind.Float32MSB or AsioSampleKind.Float64MSB;
    public static bool BigEndian(AsioSampleKind kind) => (int)kind < 16;
    public static bool Known(AsioSampleKind kind) => Enum.IsDefined(kind);
    public static int Bytes(AsioSampleKind kind) => kind switch
    {
        AsioSampleKind.Int16LSB or AsioSampleKind.Int16MSB => 2,
        AsioSampleKind.Int24LSB or AsioSampleKind.Int24MSB => 3,
        AsioSampleKind.Float64LSB or AsioSampleKind.Float64MSB => 8,
        AsioSampleKind.DsdInt8LSB1 or AsioSampleKind.DsdInt8MSB1 or AsioSampleKind.DsdInt8NER8 => 1,
        _ => 4
    };
    // Bits that carry the value, right-aligned in the container.
    public static int ValidBits(AsioSampleKind kind) => kind switch
    {
        AsioSampleKind.Int16LSB or AsioSampleKind.Int16MSB or AsioSampleKind.Int32LSB16 or AsioSampleKind.Int32MSB16 => 16,
        AsioSampleKind.Int32LSB18 or AsioSampleKind.Int32MSB18 => 18,
        AsioSampleKind.Int32LSB20 or AsioSampleKind.Int32MSB20 => 20,
        AsioSampleKind.Int24LSB or AsioSampleKind.Int24MSB or AsioSampleKind.Int32LSB24 or AsioSampleKind.Int32MSB24 => 24,
        AsioSampleKind.Int32LSB or AsioSampleKind.Int32MSB => 32,
        AsioSampleKind.Float32LSB or AsioSampleKind.Float32MSB => 24,
        AsioSampleKind.Float64LSB or AsioSampleKind.Float64MSB => 53,
        _ => 0
    };
    public static string Name(AsioSampleKind kind) => kind switch
    {
        AsioSampleKind.DsdInt8MSB1 => "DSD 1 bit, MSB önce",
        AsioSampleKind.DsdInt8LSB1 => "DSD 1 bit, LSB önce",
        AsioSampleKind.DsdInt8NER8 => "DSD 8 bit/örnek",
        AsioSampleKind.Float32LSB or AsioSampleKind.Float32MSB => "32 bit kayan nokta",
        AsioSampleKind.Float64LSB or AsioSampleKind.Float64MSB => "64 bit kayan nokta",
        AsioSampleKind.Int32LSB16 or AsioSampleKind.Int32LSB18 or AsioSampleKind.Int32LSB20 or AsioSampleKind.Int32LSB24 or AsioSampleKind.Int32MSB16 or AsioSampleKind.Int32MSB18 or AsioSampleKind.Int32MSB20 or AsioSampleKind.Int32MSB24 => $"{ValidBits(kind)} bit / 32 bit kap",
        _ => $"{ValidBits(kind)} bit tamsayı"
    } + (BigEndian(kind) && !IsDsd(kind) ? " · MSB" : "");
    // Bits the equalizer and ReplayGain should produce for this driver.
    public static int ProcessingBits(AsioSampleKind kind) => ValidBits(kind) >= 32 || IsFloat(kind) ? 32 : 24;
    static (bool Float, int Bits) Source(WaveFormat format)
    {
        var f = format.AsStandardWaveFormat();
        if (f.Encoding == WaveFormatEncoding.IeeeFloat)
            return (true, f.BitsPerSample);
        if (f.Encoding != WaveFormatEncoding.Pcm || f.BitsPerSample is not (8 or 16 or 24 or 32))
            throw new NotSupportedException("ASIO çıkışı bu PCM biçimini desteklemiyor: " + format);
        return (false, f.BitsPerSample);
    }
    public static AsioFidelity Fidelity(WaveFormat source, AsioSampleKind kind, bool processed)
    {
        if (IsDsd(kind) || !Known(kind))
            return new(false, false, "Sürücü PCM yerine " + (Known(kind) ? Name(kind) : $"bilinmeyen biçim ({(int)kind})") + " istiyor");
        var (isFloat, bits) = Source(source);
        int valid = ValidBits(kind);
        if (IsFloat(kind))
        {
            if (isFloat)
                return bits <= Bytes(kind) * 8 ? new(true, true, "kayan nokta örnekleri değiştirilmeden aktarılır") : new(true, false, "64 bit kayan nokta 32 bite yuvarlanır · bit-perfect değil");
            bool exact = bits <= valid;
            return new(true, exact, exact ? $"{bits} bit tamsayı kayan noktaya kayıpsız taşınır" : $"{bits} bit tamsayı 32 bit kayan noktaya yuvarlanır · bit-perfect değil");
        }
        if (isFloat)
            return new(true, false, "kayan nokta örnekleri tamsayıya dönüştürülür · bit-perfect değil");
        if (bits == valid)
            return new(true, true, "örnekler değiştirilmeden aktarılır");
        if (bits < valid)
            return new(true, true, $"{bits} → {valid} bit kayıpsız genişletme");
        return processed ? new(true, false, $"{bits} → {valid} bit yuvarlama · bit-perfect değil") : new(false, false, $"Sürücü yalnızca {valid} bit kabul ediyor; {bits} bit kaynak kısaltılmadan gönderilemez");
    }
    // Writes one channel of interleaved source frames into a driver-format span.
    public static void Convert(ReadOnlySpan<byte> interleaved, WaveFormat source, int channel, int frames, AsioSampleKind kind, Span<byte> destination)
    {
        var (isFloat, bits) = Source(source);
        int stride = source.BlockAlign, width = bits / 8, size = Bytes(kind), valid = ValidBits(kind);
        bool swap = BigEndian(kind), floatOut = IsFloat(kind);
        for (int i = 0; i < frames; i++)
        {
            var s = interleaved.Slice(i * stride + channel * width, width);
            var d = destination.Slice(i * size, size);
            if (!isFloat)
            {
                long value = bits switch { 8 => s[0] - 128, 16 => BinaryPrimitives.ReadInt16LittleEndian(s), 24 => (s[0] | s[1] << 8 | (sbyte)s[2] << 16), _ => BinaryPrimitives.ReadInt32LittleEndian(s) };
                if (floatOut)
                { WriteFloat(d, value / Math.Pow(2, bits - 1), size, swap); continue; }
                if (valid >= bits)
                    value <<= valid - bits;
                else
                { int drop = bits - valid; value = Math.Clamp((value + (1L << (drop - 1))) >> drop, -(1L << (valid - 1)), (1L << (valid - 1)) - 1); }
                WriteInt(d, value, size, swap);
            }
            else
            {
                double x = bits == 32 ? BinaryPrimitives.ReadSingleLittleEndian(s) : BinaryPrimitives.ReadDoubleLittleEndian(s);
                if (floatOut)
                { WriteFloat(d, x, size, swap); continue; }
                double scale = Math.Pow(2, valid - 1);
                WriteInt(d, (long)Math.Clamp(Math.Round(x * scale, MidpointRounding.ToEven), -scale, scale - 1), size, swap);
            }
        }
    }
    static void WriteInt(Span<byte> d, long value, int size, bool swap)
    {
        for (int b = 0; b < size; b++)
            d[swap ? size - 1 - b : b] = (byte)(value >> (8 * b));
    }
    static void WriteFloat(Span<byte> d, double value, int size, bool swap)
    {
        if (size == 8)
        { if (swap) BinaryPrimitives.WriteDoubleBigEndian(d, value); else BinaryPrimitives.WriteDoubleLittleEndian(d, value); }
        else
        { if (swap) BinaryPrimitives.WriteSingleBigEndian(d, (float)value); else BinaryPrimitives.WriteSingleLittleEndian(d, (float)value); }
    }
    // Rates tried when the driver cannot run at the source rate: whole multiples
    // first (no change of family), then the nearest higher, then the highest lower.
    static readonly int[] Standard = [44100, 48000, 88200, 96000, 176400, 192000, 352800, 384000, 705600, 768000];
    public static int ChooseRate(int sourceRate, Func<double, bool> supported)
    {
        if (supported(sourceRate))
            return sourceRate;
        foreach (int factor in new[] { 2, 4, 8 })
            if (supported(sourceRate * factor))
                return sourceRate * factor;
        foreach (int rate in Standard.Where(r => r > sourceRate))
            if (supported(rate))
                return rate;
        foreach (int rate in Standard.Where(r => r < sourceRate).Reverse())
            if (supported(rate))
                return rate;
        return 0;
    }
}
// ASIO output. A producer thread reads the source, converts it to the
// driver's sample format and fills one ring per source channel. The driver's
// buffer switch only copies from those rings, so a slow decoder can never
// stall the driver thread; a shortfall plays as silence and is counted.
public sealed class AsioOutput : IAudioOutput, IAsioHost
{
    readonly IAsioDriver driver; readonly SynchronizationContext? context = SynchronizationContext.Current; readonly object gate = new(); readonly AutoResetEvent wake = new(false);
    IWaveProvider? source; AsioSampleKind kind; int units, size, capacity, channels; int[] map = []; byte[][] rings = []; byte[] staging = []; byte silence;
    long written, read, consumed; int underflows, tail, posted, resetPosted; volatile bool ended, finished; volatile PlaybackState state; bool initialized, disposed, started; Thread? producer; double rate;
    public event EventHandler<StoppedEventArgs>? PlaybackStopped;
    public string DriverName => driver.Name;
    public PlaybackState PlaybackState => state;
    public WaveFormat OutputWaveFormat { get; private set; } = null!;
    public bool DeviceStarted { get { lock (gate) return started; } }
    public int StartCount { get; private set; }
    public int Underflows => Volatile.Read(ref underflows);
    public AsioSampleKind SampleKind => kind;
    public int BufferSamples { get; private set; }
    public int OutputChannels => map.Length;
    internal AsioOutput(IAsioDriver driver) { this.driver = driver; }
    public static AsioOutput Open(AsioDriverInfo info) => new(AsioDrivers.Load(info, AsioDrivers.Window));
    public (int Inputs, int Outputs) Channels() => driver.Channels();
    public AsioChannel OutputChannel(int index) => driver.OutputChannel(index);
    public bool CanSampleRate(int value) => driver.CanSampleRate(value);
    public double DriverRate => driver.SampleRate;
    // DSD mode must be chosen before the rate, buffer size and channel types are read.
    public bool EnterDsd(int dsdRate)
    {
        try
        {
            if (!driver.CanDsd() || !driver.SetDsd(true))
                return false;
            if (!driver.CanSampleRate(dsdRate))
            { driver.SetDsd(false); return false; }
            SetRate(dsdRate);
            if (!AsioSamples.IsDsd(driver.OutputChannel(0).Kind))
            { driver.SetDsd(false); rate = 0; return false; }
            return true;
        }
        catch (AsioException) { try { driver.SetDsd(false); } catch (AsioException) { } return false; }
    }
    public void EnterPcm() { try { if (driver.CanDsd()) driver.SetDsd(false); } catch (AsioException) { } }
    public void SetRate(int value) { if (Math.Abs(driver.SampleRate - value) > .5) driver.SetSampleRate(value); rate = value; }
    // Source channel c plays on output channels[c]; a mono source also plays on output 1.
    public void Init(IWaveProvider input, AsioSampleKind sampleKind, int[] outputChannels, int[] sourceChannel)
    {
        if (initialized)
            throw new InvalidOperationException("ASIO çıkışı zaten hazırlandı.");
        if (outputChannels.Length == 0 || outputChannels.Length != sourceChannel.Length)
            throw new ArgumentException("ASIO kanal eşlemesi geçersiz.");
        var f = input.WaveFormat;
        if (f.BlockAlign != f.Channels * f.BitsPerSample / 8)
            throw new InvalidDataException("PCM çerçeve boyutu ile başlık uyuşmuyor.");
        bool dsd = AsioSamples.IsDsd(sampleKind);
        if (sampleKind == AsioSampleKind.DsdInt8NER8 || !AsioSamples.Known(sampleKind))
            throw new NotSupportedException("Bu ASIO örnek biçimi desteklenmiyor: " + (int)sampleKind);
        if (dsd && f.BitsPerSample != 8)
            throw new InvalidDataException("Native DSD kaynağı kanal başına bayt vermeli.");
        var sizes = driver.BufferSizes();
        int samples = sizes.Preferred > 0 ? sizes.Preferred : Math.Max(sizes.Minimum, 256);
        if (dsd && samples % 8 != 0)
            throw new AsioException($"ASIO DSD tampon boyutu ({samples}) 8'in katı değil.");
        kind = sampleKind;
        BufferSamples = samples;
        units = dsd ? samples / 8 : samples;
        size = dsd ? 1 : AsioSamples.Bytes(sampleKind);
        channels = f.Channels;
        map = sourceChannel.ToArray();
        silence = sampleKind == AsioSampleKind.DsdInt8MSB1 ? (byte)0x69 : sampleKind == AsioSampleKind.DsdInt8LSB1 ? (byte)0x96 : (byte)0;
        capacity = Math.Max(units * 8, f.SampleRate / 4);
        rings = Enumerable.Range(0, channels).Select(_ => new byte[capacity * size]).ToArray();
        staging = new byte[units * 2 * f.BlockAlign];
        source = input;
        OutputWaveFormat = f;
        driver.CreateBuffers(outputChannels, samples, this);
        for (int o = 0; o < map.Length; o++)
            for (int half = 0; half < 2; half++)
                Fill(driver.Buffer(o, half), units * size, silence);
        initialized = true;
    }
    static unsafe void Fill(IntPtr target, int count, byte value) => new Span<byte>((void*)target, count).Fill(value);
    public void Play()
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (!initialized)
                throw new InvalidOperationException("ASIO çıkışı hazırlanmadı.");
            if (state == PlaybackState.Playing)
                return;
            // The producer runs while the state is not Stopped; the driver only takes
            // samples once the state is Playing.
            if (producer == null)
            { state = PlaybackState.Paused; StartProducer(); }
            // A short head start, so the first buffers carry music rather than silence.
            var wait = System.Diagnostics.Stopwatch.StartNew();
            while (!ended && Volatile.Read(ref written) < units * 2 && wait.ElapsedMilliseconds < 250)
                Thread.Sleep(2);
            state = PlaybackState.Playing;
            driver.Start();
            started = true;
            StartCount++;
        }
    }
    public void StartPaused() { lock (gate) { ObjectDisposedException.ThrowIf(disposed, this); if (!initialized) throw new InvalidOperationException("ASIO çıkışı hazırlanmadı."); state = PlaybackState.Paused; if (producer == null) StartProducer(); } }
    void StartProducer() { producer = new Thread(Produce) { IsBackground = true, Name = "Faemyr ASIO" }; producer.Start(); }
    public void Pause() { lock (gate) { if (state != PlaybackState.Playing) return; state = PlaybackState.Paused; if (started) { driver.Stop(); started = false; } } }
    public void Stop()
    {
        Thread? join;
        Exception? error = null;
        lock (gate)
        { state = PlaybackState.Stopped; if (started) { try { driver.Stop(); } catch (Exception ex) { error = ex; } started = false; } join = producer; producer = null; wake.Set(); }
        if (join != null && join != Thread.CurrentThread)
            join.Join();
        if (error != null)
            throw new IOException("ASIO sürücüsü durdurulurken hata oluştu; çıkış serbest bırakılıyor.", error);
    }
    public long GetPosition() => Interlocked.Read(ref consumed) * (OutputWaveFormat?.BlockAlign ?? 0);
    void Produce()
    {
        var f = source!.WaveFormat;
        int align = f.BlockAlign;
        bool dsd = AsioSamples.IsDsd(kind), reverse = kind == AsioSampleKind.DsdInt8LSB1;
        try
        {
            while (state != PlaybackState.Stopped)
            {
                if (finished)
                { Post(null); break; }
                long free = capacity - (Volatile.Read(ref written) - Volatile.Read(ref read));
                if (!ended && free >= units)
                {
                    int want = (int)Math.Min(free, staging.Length / align);
                    int got = ExactWasapiOut.ValidateRead(source, staging, want * align) / align;
                    if (got == 0)
                    { if (source is not IRealtimeAudio live || live.EndOfStream) ended = true; else wake.WaitOne(5); continue; }
                    long w = written;
                    int start = (int)(w % capacity), first = Math.Min(got, capacity - start);
                    for (int c = 0; c < channels; c++)
                    {
                        Write(c, staging, 0, first, start * size, dsd, reverse, f);
                        if (got > first)
                            Write(c, staging, first, got - first, 0, dsd, reverse, f);
                    }
                    Volatile.Write(ref written, w + got);
                    continue;
                }
                wake.WaitOne(ended ? 10 : 5);
            }
        }
        catch (Exception ex) { ended = true; Post(ex); }
    }
    void Write(int channel, byte[] frames, int from, int count, int offset, bool dsd, bool reverse, WaveFormat f)
    {
        var ring = rings[channel];
        if (dsd)
        { for (int i = 0; i < count; i++) { byte b = frames[(from + i) * channels + channel]; ring[offset + i] = reverse ? DsdBits.Reversed[b] : b; } return; }
        AsioSamples.Convert(frames.AsSpan(from * f.BlockAlign, count * f.BlockAlign), f, channel, count, kind, ring.AsSpan(offset, count * size));
    }
    // Driver thread. No locks, no allocation, no waiting.
    public unsafe void BufferSwitch(int half)
    {
        if (!initialized)
            return;
        long w = Volatile.Read(ref written), r = read;
        int available = state == PlaybackState.Playing ? (int)Math.Min(w - r, units) : 0;
        int start = (int)(r % capacity), first = Math.Min(available, capacity - start);
        for (int o = 0; o < map.Length; o++)
        {
            var target = new Span<byte>((void*)driver.Buffer(o, half), units * size);
            var ring = rings[map[o]];
            ring.AsSpan(start * size, first * size).CopyTo(target);
            if (available > first)
                ring.AsSpan(0, (available - first) * size).CopyTo(target[(first * size)..]);
            target[(available * size)..].Fill(silence);
        }
        if (state == PlaybackState.Playing && available < units)
        {
            if (ended && w == r + available)
            { if (++tail >= 2) finished = true; }
            else
                Interlocked.Increment(ref underflows);
        }
        Volatile.Write(ref read, r + available);
        Interlocked.Add(ref consumed, available);
        driver.OutputReady();
        wake.Set();
    }
    public void SampleRateChanged(double value) { if (rate > 0 && Math.Abs(value - rate) > .5) RequestReset("ASIO sürücüsünün örnekleme oranı dışarıdan değişti."); }
    public void ResetRequested() => RequestReset("ASIO sürücüsü yeniden başlatma istedi (ör. tampon boyutu değişti).");
    void RequestReset(string message) { if (Interlocked.Exchange(ref resetPosted, 1) == 0) Raise(new AsioResetException(message)); }
    void Post(Exception? error) { if (Interlocked.Exchange(ref posted, 1) == 0) Raise(error); }
    void Raise(Exception? error) { var args = new StoppedEventArgs(error); if (context != null) context.Post(_ => PlaybackStopped?.Invoke(this, args), null); else PlaybackStopped?.Invoke(this, args); }
    public void Dispose()
    {
        if (disposed)
            return;
        try
        { Stop(); }
        finally { disposed = true; try { driver.DisposeBuffers(); } catch (AsioException) { } finally { driver.Dispose(); wake.Dispose(); } }
    }
}
