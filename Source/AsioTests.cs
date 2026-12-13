using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using NAudio.Wave;
namespace Faemyr;
// Offline ASIO and native DSD tests. A synthetic driver stands in for real
// hardware: no ASIO driver is loaded and no audio device is opened.
public static class AsioTests
{
    internal sealed unsafe class FakeDriver(string name, AsioSampleKind pcm, bool dsd = false) : IAsioDriver
    {
        public string Name => name;
        public int Outputs = 2, BufferSize = 512, PumpMilliseconds = -1; public AsioSampleKind Pcm = pcm, Dsd = AsioSampleKind.DsdInt8MSB1; public bool SupportsDsd = dsd;
        public HashSet<int> PcmRates = [44100, 48000, 88200, 96000, 176400, 192000], DsdRates = [2822400, 5644800, 11289600];
        public bool DsdMode, Started, Released, BuffersDisposed; public readonly List<string> Calls = []; public MemoryStream[] Captured = [];
        double rate = 44100; IAsioHost? host; IntPtr[,] buffers = new IntPtr[0, 2]; int bytes, half; Thread? pump; volatile bool running;
        public IAsioHost? Host => host;
        public (int Inputs, int Outputs) Channels() => (0, Outputs);
        public AsioChannel OutputChannel(int index) => new(index, "Out " + (index + 1), DsdMode ? Dsd : Pcm);
        public AsioBufferSizes BufferSizes() => new(BufferSize, BufferSize, BufferSize, 0);
        public bool CanSampleRate(double value) => (DsdMode ? DsdRates : PcmRates).Contains((int)value);
        public double SampleRate => rate;
        public void SetSampleRate(double value) { Calls.Add("rate:" + (int)value); if (!CanSampleRate(value)) throw new AsioException("rate", -998); rate = value; }
        public bool CanDsd() => SupportsDsd;
        public bool SetDsd(bool value) { Calls.Add("dsd:" + value); if (value && !SupportsDsd) return false; DsdMode = value; return true; }
        public void CreateBuffers(int[] outputChannels, int frames, IAsioHost target)
        {
            Calls.Add("create:" + frames);
            host = target;
            bytes = DsdMode ? frames / 8 : frames * AsioSamples.Bytes(Pcm);
            buffers = new IntPtr[outputChannels.Length, 2];
            for (int c = 0; c < outputChannels.Length; c++)
                for (int h = 0; h < 2; h++)
                { buffers[c, h] = (IntPtr)NativeMemory.Alloc((nuint)bytes); new Span<byte>((void*)buffers[c, h], bytes).Fill(0xEE); }
            Captured = outputChannels.Select(_ => new MemoryStream()).ToArray();
        }
        public IntPtr Buffer(int channel, int h) => buffers[channel, h];
        // One driver period: the host fills the half that is due, the "hardware" plays it.
        public void Pump() { host!.BufferSwitch(half); for (int c = 0; c < Captured.Length; c++) Captured[c].Write(new ReadOnlySpan<byte>((void*)buffers[c, half], bytes)); half ^= 1; }
        public void Start() { Calls.Add("start"); Started = true; if (PumpMilliseconds >= 0) { running = true; pump = new Thread(() => { while (running) { Pump(); Thread.Sleep(PumpMilliseconds); } }) { IsBackground = true }; pump.Start(); } }
        public void Stop() { Calls.Add("stop"); Started = false; running = false; if (pump != null && pump != Thread.CurrentThread) pump.Join(); pump = null; }
        public void DisposeBuffers() { Calls.Add("disposeBuffers"); if (BuffersDisposed) return; BuffersDisposed = true; foreach (var p in buffers) NativeMemory.Free((void*)p); }
        public void OutputReady() { }
        public void Dispose() { Calls.Add("release"); Released = true; }
        public byte[] Channel(int c) => Captured[c].ToArray();
    }
    sealed class Bytes(WaveFormat format, byte[] data, int burst = 0) : IWaveProvider, IRealtimeAudio
    {
        int position, calls; public WaveFormat WaveFormat => format; public bool EndOfStream => position >= data.Length; public bool Buffering => false;
        // With a burst size, every other read returns nothing, like a decoder that falls behind.
        public int Read(byte[] buffer, int offset, int count) { if (burst > 0 && ++calls % 2 == 0) return 0; int n = Math.Min(count - count % format.BlockAlign, data.Length - position); if (burst > 0) n = Math.Min(n, burst * format.BlockAlign); Array.Copy(data, position, buffer, offset, n); position += n; return n; }
    }
    static byte[] Frames(int frames, int channels, int bits, Func<int, int, long> sample)
    {
        int width = bits / 8;
        var data = new byte[frames * channels * width];
        for (int i = 0; i < frames; i++)
            for (int c = 0; c < channels; c++)
            { long v = sample(i, c); for (int b = 0; b < width; b++) data[(i * channels + c) * width + b] = (byte)(v >> (8 * b)); }
        return data;
    }
    static byte[] Convert(byte[] data, WaveFormat format, int channel, AsioSampleKind kind) { int frames = data.Length / format.BlockAlign; var output = new byte[frames * AsioSamples.Bytes(kind)]; AsioSamples.Convert(data, format, channel, frames, kind, output); return output; }
    static bool Silent(ReadOnlySpan<byte> bytes, byte value) => bytes.IndexOfAnyExcept(value) < 0;
    // Pumps the synthetic driver on the calling thread until the output reports the end.
    static bool RunToEnd(FakeDriver driver, AsioOutput output, ManualResetEventSlim stopped, int limit = 4000)
    {
        for (int i = 0; i < limit && !stopped.IsSet; i++)
        { driver.Pump(); Thread.Sleep(1); }
        return stopped.Wait(2000);
    }
    public static async Task Run(string directory)
    {
        Directory.CreateDirectory(directory);
        var results = new List<object>();
        bool allPassed = true;
        void Check(bool passed, string name, object? details = null)
        { results.Add(new { name, passed, details }); allPassed &= passed; }
        bool Throws(Action action, string? contains = null)
        { try { action(); return false; } catch (Exception ex) { return contains == null || ex.Message.Contains(contains, StringComparison.OrdinalIgnoreCase); } }
        var savedList = AsioDrivers.List;
        var savedLoad = AsioDrivers.Load;
        try
        {
            // Sample format conversion ----------------------------------------------
            {
                var f16 = new WaveFormat(44100, 16, 1);
                long[] v16 = [-32768, -12345, -1, 0, 1, 12345, 32767];
                var d16 = Frames(v16.Length, 1, 16, (i, _) => v16[i]);
                Check(Convert(d16, f16, 0, AsioSampleKind.Int16LSB).SequenceEqual(d16), "16 bit → Int16 LSB is byte for byte the source");
                var i32 = Convert(d16, f16, 0, AsioSampleKind.Int32LSB);
                Check(Enumerable.Range(0, v16.Length).All(i => BinaryPrimitives.ReadInt32LittleEndian(i32.AsSpan(i * 4)) == v16[i] << 16), "16 bit → Int32 LSB shifts left by 16, nothing else");
                var i24 = Convert(d16, f16, 0, AsioSampleKind.Int24LSB);
                Check(Enumerable.Range(0, v16.Length).All(i => (i24[i * 3] | i24[i * 3 + 1] << 8 | (sbyte)i24[i * 3 + 2] << 16) == v16[i] << 8), "16 bit → Int24 LSB shifts left by 8");
                var l24 = Convert(d16, f16, 0, AsioSampleKind.Int32LSB24);
                Check(Enumerable.Range(0, v16.Length).All(i => BinaryPrimitives.ReadInt32LittleEndian(l24.AsSpan(i * 4)) == v16[i] << 8), "16 bit → Int32 LSB24 is right-aligned and sign-extended");
                var m16 = Convert(d16, f16, 0, AsioSampleKind.Int16MSB);
                Check(Enumerable.Range(0, v16.Length).All(i => BinaryPrimitives.ReadInt16BigEndian(m16.AsSpan(i * 2)) == v16[i]), "MSB types are written big-endian");
                var fl = Convert(d16, f16, 0, AsioSampleKind.Float32LSB);
                Check(Enumerable.Range(0, v16.Length).All(i => BinaryPrimitives.ReadSingleLittleEndian(fl.AsSpan(i * 4)) * 32768.0 == v16[i]), "16 bit → Float32 is exact");
                var f24 = new WaveFormat(96000, 24, 2);
                long[] v24 = [-8388608, -4194303, -1, 0, 1, 8388607];
                var d24 = Frames(v24.Length, 2, 24, (i, c) => c == 0 ? v24[i] : -v24[i] - 1);
                var r32 = Convert(d24, f24, 1, AsioSampleKind.Int32LSB);
                Check(Enumerable.Range(0, v24.Length).All(i => BinaryPrimitives.ReadInt32LittleEndian(r32.AsSpan(i * 4)) == (-v24[i] - 1) << 8), "24 bit → Int32 LSB, right channel picked from interleaved frames");
                Check(Convert(d24, f24, 0, AsioSampleKind.Int24LSB).SequenceEqual(Enumerable.Range(0, v24.Length).SelectMany(i => d24.Skip(i * 6).Take(3))), "24 bit → Int24 LSB is byte for byte the source");
                var f24f = Convert(d24, f24, 0, AsioSampleKind.Float32LSB);
                Check(Enumerable.Range(0, v24.Length).All(i => (long)(BinaryPrimitives.ReadSingleLittleEndian(f24f.AsSpan(i * 4)) * 8388608.0) == v24[i]), "24 bit → Float32 is exact");
                var f32 = new WaveFormat(48000, 32, 1);
                long[] v32 = [int.MinValue, -123456789, 0, 128, int.MaxValue];
                var d32 = Frames(v32.Length, 1, 32, (i, _) => v32[i]);
                Check(Convert(d32, f32, 0, AsioSampleKind.Int32LSB).SequenceEqual(d32), "32 bit → Int32 LSB is byte for byte the source");
                var d64 = Convert(d32, f32, 0, AsioSampleKind.Float64LSB);
                Check(Enumerable.Range(0, v32.Length).All(i => BinaryPrimitives.ReadDoubleLittleEndian(d64.AsSpan(i * 8)) * 2147483648.0 == v32[i]), "32 bit → Float64 is exact");
                var cut = Convert(d32, f32, 0, AsioSampleKind.Int24LSB);
                int At(int i) => cut[i * 3] | cut[i * 3 + 1] << 8 | (sbyte)cut[i * 3 + 2] << 16;
                Check(At(0) == -8388608 && At(3) == 1 && At(4) == 8388607, "Processed 32 → 24 bit rounds and clamps, no wrap-around");
                var ff = WaveFormat.CreateIeeeFloatWaveFormat(44100, 1);
                var fd = new[] { -1f, -.25f, 0f, .5f, .999f }.SelectMany(BitConverter.GetBytes).ToArray();
                Check(Convert(fd, ff, 0, AsioSampleKind.Float32LSB).SequenceEqual(fd), "Float32 → Float32 LSB is byte for byte the source");
                Check(AsioSamples.Fidelity(f16, AsioSampleKind.Int16LSB, false).Exact && AsioSamples.Fidelity(f16, AsioSampleKind.Int32LSB, false).Exact && AsioSamples.Fidelity(f24, AsioSampleKind.Float32LSB, false).Exact && AsioSamples.Fidelity(f32, AsioSampleKind.Float64LSB, false).Exact, "Lossless mappings are reported as exact");
                Check(!AsioSamples.Fidelity(f24, AsioSampleKind.Int16LSB, false).Allowed && !AsioSamples.Fidelity(f32, AsioSampleKind.Int24LSB, false).Allowed, "Original samples are never shortened to fit a narrower driver format");
                Check(AsioSamples.Fidelity(f32, AsioSampleKind.Int24LSB, true) is { Allowed: true, Exact: false } && !AsioSamples.Fidelity(f32, AsioSampleKind.Float32LSB, false).Exact && !AsioSamples.Fidelity(ff, AsioSampleKind.Int32LSB, false).Exact, "Lossy mappings are allowed only where reported as not bit-perfect");
                Check(!AsioSamples.Fidelity(f16, AsioSampleKind.DsdInt8MSB1, false).Allowed && !AsioSamples.Fidelity(f16, (AsioSampleKind)99, false).Allowed, "PCM is never sent to a DSD or unknown channel type");
                Check(AsioSamples.ChooseRate(44100, r => r is 44100 or 48000) == 44100 && AsioSamples.ChooseRate(44100, r => r is 88200 or 96000) == 88200 && AsioSamples.ChooseRate(44100, r => r is 48000 or 96000) == 48000 && AsioSamples.ChooseRate(192000, r => r is 44100 or 96000) == 96000 && AsioSamples.ChooseRate(44100, _ => false) == 0, "Rate choice: source rate, then whole multiples, then nearest higher, then highest lower");
            }
            // Output: buffer switches, end, pause, underflow ---------------------------
            {
                var format = new WaveFormat(44100, 16, 2);
                int frames = 5000;
                var data = Frames(frames, 2, 16, (i, c) => c == 0 ? i % 30000 + 1 : -(i % 30000) - 1);
                var driver = new FakeDriver("Fake", AsioSampleKind.Int32LSB);
                var output = await Task.Run(() => new AsioOutput(driver));
                var stopped = new ManualResetEventSlim();
                int stops = 0;
                Exception? error = null;
                output.PlaybackStopped += (_, e) => { Interlocked.Increment(ref stops); error = e.Exception; stopped.Set(); };
                output.Init(new Bytes(format, data), AsioSampleKind.Int32LSB, [0, 1], [0, 1]);
                output.Play();
                Check(driver.Started && driver.Calls.IndexOf("create:512") < driver.Calls.IndexOf("start"), "Buffers are created before the driver starts");
                bool ended = RunToEnd(driver, output, stopped);
                var left = driver.Channel(0);
                var right = driver.Channel(1);
                bool exact = left.Length >= frames * 4 && Enumerable.Range(0, frames).All(i => BinaryPrimitives.ReadInt32LittleEndian(left.AsSpan(i * 4)) == (i % 30000 + 1) << 16 && BinaryPrimitives.ReadInt32LittleEndian(right.AsSpan(i * 4)) == (-(i % 30000) - 1) << 16);
                Check(ended && error == null && stops == 1, "The end is reported once, without an error", new { ended, stops });
                Check(exact && Silent(left.AsSpan(frames * 4), 0) && Silent(right.AsSpan(frames * 4), 0), "Every source frame reaches the driver in order, then digital silence", new { bytes = left.Length });
                Check(output.Underflows == 0 && output.GetPosition() == frames * format.BlockAlign, "No shortfall; the position counts exactly the frames played", new { output.Underflows, position = output.GetPosition() });
                output.Dispose();
                Check(driver.BuffersDisposed && driver.Released && driver.Calls.IndexOf("stop") < driver.Calls.IndexOf("disposeBuffers") && driver.Calls.IndexOf("disposeBuffers") < driver.Calls.IndexOf("release"), "Dispose stops, frees the buffers and releases the driver, in that order");
            }
            {
                var format = new WaveFormat(48000, 24, 1);
                int frames = 3000;
                var data = Frames(frames, 1, 24, (i, _) => i * 1000 - 1500000);
                var driver = new FakeDriver("Fake", AsioSampleKind.Int24LSB);
                var output = await Task.Run(() => new AsioOutput(driver));
                var stopped = new ManualResetEventSlim();
                output.PlaybackStopped += (_, _) => stopped.Set();
                output.Init(new Bytes(format, data), AsioSampleKind.Int24LSB, [0, 1], [0, 0]);
                output.Play();
                RunToEnd(driver, output, stopped);
                var a = driver.Channel(0);
                var b = driver.Channel(1);
                Check(a.AsSpan(0, frames * 3).SequenceEqual(data) && b.AsSpan(0, frames * 3).SequenceEqual(data), "A mono source plays sample for sample on the first two outputs");
                output.Dispose();
            }
            {
                var format = WaveFormat.CreateIeeeFloatWaveFormat(44100, 2);
                int frames = 4000;
                var data = Enumerable.Range(0, frames * 2).SelectMany(i => BitConverter.GetBytes((float)Math.Sin(i * .01) * .9f)).ToArray();
                var driver = new FakeDriver("Fake", AsioSampleKind.Float32LSB);
                var output = await Task.Run(() => new AsioOutput(driver));
                var stopped = new ManualResetEventSlim();
                output.PlaybackStopped += (_, _) => stopped.Set();
                output.Init(new Bytes(format, data), AsioSampleKind.Float32LSB, [0, 1], [0, 1]);
                output.Play();
                for (int i = 0; i < 3; i++)
                { driver.Pump(); Thread.Sleep(2); }
                long held = output.GetPosition();
                output.Pause();
                Check(!driver.Started && output.PlaybackState == PlaybackState.Paused, "Pause stops the driver");
                Thread.Sleep(20);
                Check(output.GetPosition() == held, "The position holds while paused");
                output.Play();
                Check(driver.Started && output.StartCount == 2, "Resume starts the driver again");
                RunToEnd(driver, output, stopped);
                var left = driver.Channel(0);
                Check(Enumerable.Range(0, frames).All(i => left.AsSpan(i * 4, 4).SequenceEqual(data.AsSpan(i * 8, 4))), "Nothing is lost or repeated across a pause; float samples pass unchanged");
                output.Dispose();
            }
            {
                var format = new WaveFormat(44100, 16, 2);
                int frames = 6000;
                var data = Frames(frames, 2, 16, (i, c) => i % 20000 + 1);
                var driver = new FakeDriver("Fake", AsioSampleKind.Int16LSB);
                var output = await Task.Run(() => new AsioOutput(driver));
                var stopped = new ManualResetEventSlim();
                int stops = 0;
                output.PlaybackStopped += (_, _) => { stops++; stopped.Set(); };
                output.Init(new Bytes(format, data, burst: 100), AsioSampleKind.Int16LSB, [0, 1], [0, 1]);
                output.Play();
                for (int i = 0; i < 4000 && !stopped.IsSet; i++)
                    driver.Pump();
                for (int i = 0; i < 4000 && !stopped.IsSet; i++)
                { driver.Pump(); Thread.Sleep(1); }
                stopped.Wait(2000);
                var left = driver.Channel(0);
                var heard = Enumerable.Range(0, left.Length / 2).Select(i => BinaryPrimitives.ReadInt16LittleEndian(left.AsSpan(i * 2))).Where(v => v != 0).ToArray();
                Check(output.Underflows > 0, "A decoder that falls behind is counted as a shortfall", new { output.Underflows });
                Check(heard.SequenceEqual(Enumerable.Range(0, frames).Select(i => (short)(i % 20000 + 1))) && stops == 1, "A shortfall plays silence, never stale or repeated samples, and does not end the stream early");
                output.Dispose();
            }
            {
                var driver = new FakeDriver("Fake", AsioSampleKind.Int32LSB);
                var output = await Task.Run(() => new AsioOutput(driver));
                Exception? reset = null;
                int count = 0;
                output.PlaybackStopped += (_, e) => { count++; reset = e.Exception; };
                output.Init(new Bytes(new WaveFormat(44100, 16, 2), new byte[40000]), AsioSampleKind.Int32LSB, [0, 1], [0, 1]);
                output.Play();
                driver.Host!.ResetRequested();
                driver.Host!.ResetRequested();
                driver.Host!.SampleRateChanged(96000);
                Thread.Sleep(20);
                Check(reset is AsioResetException && count == 1, "A driver reset request is reported once, so playback can reopen the driver");
                output.Dispose();
                var ner = new FakeDriver("Fake", AsioSampleKind.DsdInt8NER8);
                var bad = await Task.Run(() => new AsioOutput(ner));
                Check(Throws(() => bad.Init(new Bytes(new WaveFormat(352800, 8, 2), new byte[64]), AsioSampleKind.DsdInt8NER8, [0, 1], [0, 1])), "An unsupported driver format is refused before any buffer is created");
                bad.Dispose();
            }
            // Native DSD --------------------------------------------------------------
            byte[][] canonical = [Enumerable.Range(0, 8201).Select(i => (byte)(i * 37 + 1)).ToArray(), Enumerable.Range(0, 8201).Select(i => (byte)(i * 17 + 4)).ToArray()];
            string dsf = Path.Combine(directory, "native.dsf"), dff = Path.Combine(directory, "native.dff");
            AudioFeatureTests.Dsf(dsf, canonical.Select(c => c.Select(AudioFeatureTests.Reverse).ToArray()).ToArray(), 2822400, true);
            AudioFeatureTests.Dff(dff, canonical, 2822400);
            {
                foreach (string path in new[] { dsf, dff })
                {
                    using var stream = new DsdNativeStream(path);
                    var all = new byte[stream.Length];
                    int n = stream.Read(all, 0, all.Length);
                    Check(stream.WaveFormat.SampleRate == 2822400 / 8 && stream.WaveFormat.Channels == 2 && stream.TotalTime.TotalSeconds > 0 && Math.Abs(stream.TotalTime.TotalSeconds - 8201 * 8 / 2822400.0) < 1e-6, "Native DSD timing follows the DSD rate: " + Path.GetExtension(path));
                    Check(n == all.Length && Enumerable.Range(0, 8201).All(i => all[i * 2] == canonical[0][i] && all[i * 2 + 1] == canonical[1][i]), "Native DSD bytes are the file's samples, chronological, MSB first: " + Path.GetExtension(path));
                    stream.Position = 2 * 4000;
                    var next = new byte[2];
                    stream.Read(next, 0, 2);
                    Check(next[0] == canonical[0][4000] && next[1] == canonical[1][4000], "Native DSD seeks to the exact byte: " + Path.GetExtension(path));
                }
                string partial = Path.Combine(directory, "partial.dsf");
                AudioFeatureTests.Dsf(partial, [[0xff]], samples: 3, lsb: false);
                using (var p = new DsdNativeStream(partial))
                { var b = new byte[1]; p.Read(b, 0, 1); Check(b[0] == 0xE9, "A partial last byte is padded with DSD silence, not zeros"); }
                using (var dop = new DopWaveStream(dsf))
                { var all = new byte[dop.Length]; dop.Read(all, 0, all.Length); Check(all.SequenceEqual(AudioFeatureTests.Oracle(canonical)), "DoP output is unchanged by the shared DSD reader"); }
            }
            foreach (var kind in new[] { AsioSampleKind.DsdInt8MSB1, AsioSampleKind.DsdInt8LSB1 })
            {
                var driver = new FakeDriver("Fake DSD", AsioSampleKind.Int32LSB, true) { Dsd = kind, BufferSize = 4096 };
                var output = await Task.Run(() => new AsioOutput(driver));
                var stopped = new ManualResetEventSlim();
                output.PlaybackStopped += (_, _) => stopped.Set();
                bool entered = output.EnterDsd(2822400);
                Check(entered && driver.Calls.IndexOf("dsd:True") < driver.Calls.IndexOf("rate:2822400"), "DSD mode is chosen before the DSD rate is set: " + kind);
                using var stream = new DsdNativeStream(dsf);
                output.Init(stream, kind, [0, 1], [0, 1]);
                output.Play();
                RunToEnd(driver, output, stopped);
                byte idle = kind == AsioSampleKind.DsdInt8MSB1 ? (byte)0x69 : (byte)0x96;
                var left = driver.Channel(0);
                var right = driver.Channel(1);
                Check(driver.Calls.Contains("create:4096") && left.Length % 512 == 0, "DSD buffers hold buffer-size / 8 bytes per channel: " + kind);
                Check(Enumerable.Range(0, 8201).All(i => left[i] == (kind == AsioSampleKind.DsdInt8MSB1 ? canonical[0][i] : DsdBits.Reversed[canonical[0][i]]) && right[i] == (kind == AsioSampleKind.DsdInt8MSB1 ? canonical[1][i] : DsdBits.Reversed[canonical[1][i]])), "Every DSD bit reaches the driver unchanged, in the driver's bit order: " + kind);
                Check(Silent(left.AsSpan(8201), idle) && Silent(right.AsSpan(8201), idle), "After the last byte the driver gets DSD silence, not zeros: " + kind);
                output.Dispose();
            }
            {
                var driver = new FakeDriver("PCM only", AsioSampleKind.Int32LSB);
                var output = await Task.Run(() => new AsioOutput(driver));
                Check(!output.EnterDsd(2822400) && !driver.DsdMode, "A driver without the ASIO DSD format stays in PCM mode");
                output.Dispose();
                var odd = new FakeDriver("Odd", AsioSampleKind.Int32LSB, true) { BufferSize = 1001 };
                var oddOutput = await Task.Run(() => new AsioOutput(odd));
                oddOutput.EnterDsd(2822400);
                using var stream = new DsdNativeStream(dsf);
                Check(Throws(() => oddOutput.Init(stream, AsioSampleKind.DsdInt8MSB1, [0, 1], [0, 1])), "A DSD buffer size that is not a whole number of bytes is refused");
                oddOutput.Dispose();
            }
            // Preferences and device list ---------------------------------------------
            {
                var guid = Guid.NewGuid();
                string id = AsioDrivers.Prefix + guid.ToString("D");
                var p = new AudioPreferences();
                Check(!p.NativeDsd(id) && p.NativeDsdDevices.Count == 0, "Native DSD is off for every driver by default");
                p.NativeDsdDevices.Add(id);
                p.NativeDsdDevices.Add("{0.0.0.00000000}.{wasapi}");
                string file = Path.Combine(directory, "audio-settings.json");
                p.Save(file);
                var loaded = AudioPreferences.Load(file);
                Check(loaded.NativeDsd(id) && loaded.NativeDsdDevices.Count == 1 && loaded.Copy().NativeDsd(id), "The Native DSD choice persists per ASIO driver; WASAPI ids are dropped");
                Check(Throws(() => new AudioPreferences().RequireDop(id), "ASIO") && Throws(() => new AudioPreferences().RequireNativeDsd(id)), "DSD on an ASIO driver needs an explicit choice");
                AsioDrivers.List = () => [new("Fake ASIO", guid)];
                Check(AudioEngine.OutputDevices().Any(d => d.Id == id && d.Name == "ASIO · Fake ASIO") && AudioEngine.Devices().All(d => !AsioDrivers.IsAsio(d.Id)), "ASIO drivers are listed as outputs; the WASAPI list is unchanged");
                AsioDrivers.List = savedList;
            }
            // Through AudioEngine -------------------------------------------------------
            {
                var drivers = new Dictionary<Guid, Func<FakeDriver>>();
                FakeDriver? last = null;
                var infos = new List<AsioDriverInfo>();
                string Register(string name, Func<FakeDriver> make)
                { var g = Guid.NewGuid(); infos.Add(new(name, g)); drivers[g] = make; return AsioDrivers.Prefix + g.ToString("D"); }
                AsioDrivers.List = () => infos;
                AsioDrivers.Load = (info, _) => last = drivers[info.Clsid]();
                async Task<(bool Ended, string? Failure, string Signal, int Underflows)> Play(Action<AudioEngine> start)
                {
                    using var engine = new AudioEngine();
                    var done = new TaskCompletionSource<string?>();
                    engine.Ended += () => done.TrySetResult(null);
                    engine.Failed += m => done.TrySetResult(m);
                    start(engine);
                    string signal = engine.Signal;
                    bool dsd = engine.IsDop;
                    var finished = await Task.WhenAny(done.Task, Task.Delay(30000));
                    int underflows = engine.AsioUnderflows;
                    return (finished == done.Task && done.Task.Result == null, finished == done.Task ? done.Task.Result : "timeout", signal + (dsd ? "\n[dsd]" : ""), underflows);
                }
                string ffmpeg = Paths.Tool("ffmpeg");
                string flac = Path.Combine(directory, "tone.flac");
                {
                    var start = new ProcessStartInfo(ffmpeg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
                    foreach (var arg in new[] { "-v", "error", "-nostdin", "-y", "-f", "lavfi", "-i", "sine=frequency=441:sample_rate=44100:duration=3", "-ac", "2", "-c:a", "flac", "-sample_fmt", "s16", flac })
                        start.ArgumentList.Add(arg);
                    using var process = Process.Start(start)!;
                    string err = await process.StandardError.ReadToEndAsync();
                    await process.WaitForExitAsync();
                    if (process.ExitCode != 0)
                        throw new IOException("FFmpeg: " + err);
                }
                var track = new Track { Path = flac, Title = "Tone", Album = "ASIO", AlbumArtist = "Test", Artist = "Test", Codec = "flac", SampleFormat = "s16", Bits = 16, SampleRate = 44100, Channels = 2, Seconds = 3 };
                byte[] decoded;
                using (var stream = new DecoderWaveStream(track))
                { using var memory = new MemoryStream(); stream.CopyTo(memory); decoded = memory.ToArray(); }
                var prefs = new AudioPreferences { AutomaticOutput = false };
                string pcmId = Register("Fake PCM", () => new FakeDriver("Fake PCM", AsioSampleKind.Int32LSB) { PumpMilliseconds = 2 });
                var plan = new PlaybackPlan([track], 0, new PlaybackOrder(), _ => GainDecision.Off);
                var streamed = await Play(e => e.PlayStreaming(new PlaybackEntry(track, 0, GainDecision.Off, new PlaybackOrder().Capture(), TimeSpan.Zero), plan, pcmId, false, false, prefs));
                var left = last!.Channel(0);
                int frames = decoded.Length / 4;
                bool same = left.Length >= frames * 4 && Enumerable.Range(0, frames).All(i => BinaryPrimitives.ReadInt32LittleEndian(left.AsSpan(i * 4)) == BinaryPrimitives.ReadInt16LittleEndian(decoded.AsSpan(i * 4)) << 16);
                Check(streamed.Ended && streamed.Underflows == 0, "A FLAC track plays to the end through the ASIO driver", new { streamed.Failure, streamed.Underflows });
                Check(same && Silent(left.AsSpan(frames * 4), 0), "Through the engine every decoded sample reaches the driver unchanged (16 → 32 bit, exact)");
                Check(streamed.Signal.Contains("ASIO · 44") && streamed.Signal.Contains("kayıpsız genişletme") && streamed.Signal.Contains("ASIO · Fake PCM"), "The signal path names the driver, rate and exact widening", new { streamed.Signal });
                Check(last.Released && last.BuffersDisposed, "The driver is released when the track ends");
                string wav24 = Path.Combine(directory, "pcm24.wav");
                using (var writer = new WaveFileWriter(wav24, new WaveFormat(44100, 24, 2)))
                { var frames24 = Frames(22050, 2, 24, (i, c) => i * 300 - 3000000); writer.Write(frames24, 0, frames24.Length); }
                string narrowId = Register("Fake 16", () => new FakeDriver("Fake 16", AsioSampleKind.Int16LSB) { PumpMilliseconds = 2 });
                string? refused = null;
                using (var engine = new AudioEngine())
                { try { engine.Play(wav24, narrowId, false); } catch (InvalidOperationException ex) { refused = ex.Message; } }
                Check(refused?.Contains("16 bit") == true && last!.Released, "A 24-bit file is refused on a 16-bit-only driver and the driver is released", new { refused });
                string rateId = Register("Fake 48k", () => { var d = new FakeDriver("Fake 48k", AsioSampleKind.Int32LSB) { PumpMilliseconds = 2 }; d.PcmRates = [48000]; return d; });
                var resampled = await Play(e => e.Play(wav24, rateId, false));
                Check(resampled.Ended && resampled.Signal.Contains("48 kHz") && resampled.Signal.Contains("yeniden örnekleme açık · bit-perfect değil"), "An unsupported rate is resampled and reported as not bit-perfect", new { resampled.Failure, resampled.Signal });
                string dsdId = Register("Fake DSD", () => new FakeDriver("Fake DSD", AsioSampleKind.Int32LSB, true) { BufferSize = 4096, PumpMilliseconds = 1 });
                var nativePrefs = new AudioPreferences();
                nativePrefs.NativeDsdDevices.Add(dsdId);
                var native = await Play(e => e.PlayNativeDsd(dsf, dsdId, nativePrefs));
                var dl = last!.Channel(0);
                Check(native.Ended && native.Signal.Contains("ASIO Native DSD") && native.Signal.Contains("[dsd]"), "Native DSD plays to the end and is reported as native DSD", new { native.Failure, native.Signal });
                Check(dl.AsSpan(0, 8201).SequenceEqual(canonical[0]) && Silent(dl.AsSpan(8201), 0x69), "Through the engine every DSD bit reaches the driver unchanged");
                string pcmOnlyId = Register("Fake no DSD", () => new FakeDriver("Fake no DSD", AsioSampleKind.Int32LSB) { PumpMilliseconds = 1 });
                var fallbackPrefs = new AudioPreferences { DopEnabled = true };
                fallbackPrefs.NativeDsdDevices.Add(pcmOnlyId);
                fallbackPrefs.DopDevices.Add(pcmOnlyId);
                var dop = await Play(e => e.PlayNativeDsd(dsf, pcmOnlyId, fallbackPrefs));
                var carrier = last!.Channel(0);
                var oracle = AudioFeatureTests.Oracle(canonical);
                bool words = Enumerable.Range(0, oracle.Length / 6).All(i => carrier[i * 4] == 0 && carrier.AsSpan(i * 4 + 1, 3).SequenceEqual(oracle.AsSpan(i * 6, 3)));
                Check(dop.Ended && dop.Signal.Contains("DoP kullanılıyor") && words, "Without native DSD support the driver gets DoP, when DoP is enabled for it", new { dop.Failure });
                var strictPrefs = new AudioPreferences();
                strictPrefs.NativeDsdDevices.Add(pcmOnlyId);
                string? strict = null;
                using (var engine = new AudioEngine())
                { try { engine.PlayNativeDsd(dsf, pcmOnlyId, strictPrefs); } catch (InvalidOperationException ex) { strict = ex.Message; } }
                Check(strict?.Contains("native") == true && last!.Released, "Without native DSD and without DoP permission nothing is sent", new { strict });
                string? volumeRefused = null;
                using (var engine = new AudioEngine())
                { engine.Volume = .5; try { engine.PlayNativeDsd(dsf, dsdId, nativePrefs); } catch (InvalidOperationException ex) { volumeRefused = ex.Message; } }
                Check(volumeRefused != null, "Native DSD refuses to start below 100 % volume, as DoP does");
            }
        }
        catch (Exception ex) { Check(false, "Unexpected error", ex.ToString()); }
        finally { AsioDrivers.List = savedList; AsioDrivers.Load = savedLoad; }
        await File.WriteAllTextAsync(Path.Combine(directory, "asio-results.json"), JsonSerializer.Serialize(new { version = AppBrand.Version, passed = allPassed, results }, new JsonSerializerOptions { WriteIndented = true }));
        if (!allPassed)
            throw new Exception("ASIO tests failed; see asio-results.json");
    }
}
