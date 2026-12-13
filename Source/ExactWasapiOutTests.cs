using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using NAudio.CoreAudioApi;
using NAudio.Wave;
namespace Faemyr;
// Offline render-loop tests. A synthetic endpoint replaces WASAPI, so no real
// audio device is opened and Windows volume is never touched.
public static class ExactWasapiOutTests
{
    sealed class FakeEndpoint(WaveFormat format, int bufferFrames) : IRenderEndpoint
    {
        readonly object gate = new(); readonly MemoryStream written = new(); IntPtr scratch = Marshal.AllocHGlobal(bufferFrames * format.BlockAlign); int padding; ulong position; bool running;
        public int SilentReleases, Starts;
        public WaveFormat MixFormat => format;
        public bool IsFormatSupported(AudioClientShareMode mode, WaveFormat f) => AudioFormats.SameSignalFormat(f, format);
        public void Initialize(AudioClientShareMode mode, WaveFormat f) { }
        public int BufferSize => bufferFrames;
        public int CurrentPadding { get { lock (gate) return padding; } }
        public bool Running { get { lock (gate) return running; } }
        public long WrittenBytes { get { lock (gate) return written.Length; } }
        public byte[] Snapshot() { lock (gate) return written.ToArray(); }
        public void Start() { lock (gate) { running = true; Starts++; } }
        public void Stop() { lock (gate) running = false; }
        public void Reset() { lock (gate) { padding = 0; position = 0; } }
        // Mirrors AUDCLNT_E_BUFFER_TOO_LARGE: requesting more than the free space fails.
        public IntPtr GetBuffer(int frames) { lock (gate) { if (frames <= 0 || padding + frames > bufferFrames) throw new InvalidOperationException($"Endpoint overflow: padding {padding} + {frames} > {bufferFrames}"); return scratch; } }
        public void ReleaseBuffer(int frames, bool silent)
        {
            lock (gate)
            { int n = frames * format.BlockAlign; var block = new byte[n]; if (silent) SilentReleases++; else Marshal.Copy(scratch, block, 0, n); written.Write(block); padding += frames; }
        }
        public (ulong Position, ulong Frequency) Clock() { lock (gate) return (position, (ulong)format.SampleRate); }
        public void Consume(int frames) { lock (gate) { if (!running) return; int n = Math.Min(frames, padding); padding -= n; position += (ulong)n; } }
        public void Dispose() { if (scratch != IntPtr.Zero) { Marshal.FreeHGlobal(scratch); scratch = IntPtr.Zero; } }
    }
    // Deterministic PCM. One read can be made to stall until released.
    sealed class PatternSource(WaveFormat format, int frames, bool zeros = false) : IWaveProvider
    {
        long produced; volatile bool blockNext;
        public readonly ManualResetEventSlim Entered = new(false), Release = new(true);
        public WaveFormat WaveFormat => format;
        public long Total => (long)frames * format.BlockAlign;
        public long Produced => Interlocked.Read(ref produced);
        public static byte At(long index) => (byte)((index * 31 + 7) ^ (index >> 9));
        public void StallNextRead() { Entered.Reset(); Release.Reset(); blockNext = true; }
        public int Read(byte[] buffer, int offset, int count)
        {
            if (blockNext)
            { blockNext = false; Entered.Set(); Release.Wait(10000); }
            int n = (int)Math.Min(count - count % format.BlockAlign, Total - produced);
            for (int i = 0; i < n; i++)
                buffer[offset + i] = zeros ? (byte)0 : At(produced + i);
            Interlocked.Add(ref produced, n);
            return n;
        }
    }
    // Realtime source: data, a decoder underflow (0 bytes, not EOF), then more data.
    sealed class UnderflowSource(WaveFormat format, int framesPerPart, int underflowReads) : IWaveProvider, IRealtimeAudio
    {
        long produced; int gaps;
        public WaveFormat WaveFormat => format;
        public long Total => 2L * framesPerPart * format.BlockAlign;
        public bool EndOfStream => produced >= Total;
        public bool Buffering => !EndOfStream;
        public int Read(byte[] buffer, int offset, int count)
        {
            long half = Total / 2;
            if (produced == half && gaps < underflowReads)
            { gaps++; return 0; }
            long limit = produced < half ? half : Total;
            int n = (int)Math.Min(count - count % format.BlockAlign, limit - produced);
            for (int i = 0; i < n; i++)
                buffer[offset + i] = PatternSource.At(produced + i);
            produced += n;
            return n;
        }
    }
    sealed class Harness : IDisposable
    {
        public readonly FakeEndpoint Endpoint; public readonly ExactWasapiOut Output; public readonly ManualResetEventSlim Stopped = new(false); public Exception? Failure; public int StoppedCount;
        readonly Thread consumer; volatile bool running = true;
        public Harness(WaveFormat format, IWaveProvider source)
        {
            Endpoint = new FakeEndpoint(format, format.SampleRate / 10);
            Output = new ExactWasapiOut(Endpoint, AudioClientShareMode.Exclusive);
            Output.Init(source);
            Output.PlaybackStopped += (_, e) => { Failure = e.Exception; Interlocked.Increment(ref StoppedCount); Stopped.Set(); };
            // Simulated device clock: drains queued frames only while the endpoint runs.
            consumer = new Thread(() => { while (running) { Endpoint.Consume(format.SampleRate / 50); Thread.Sleep(5); } }) { IsBackground = true };
            consumer.Start();
        }
        public void Dispose() { running = false; consumer.Join(); Output.Dispose(); }
    }
    static bool Until(Func<bool> condition, int milliseconds) { var watch = Stopwatch.StartNew(); while (watch.ElapsedMilliseconds < milliseconds) { if (condition()) return true; Thread.Sleep(2); } return condition(); }
    static bool Matches(byte[] data, long total, bool zeros) { if (data.Length != total) return false; for (long i = 0; i < data.Length; i++) if (data[i] != (zeros ? 0 : PatternSource.At(i))) return false; return true; }
    public static async Task Run(string directory)
    {
        Directory.CreateDirectory(directory);
        var results = new List<object>();
        bool allPassed = true;
        void Add(string name, bool passed, object details)
        { results.Add(new { name, passed, details }); allPassed &= passed; }
        var format = new WaveFormat(48000, 24, 2);
        await Task.Run(() =>
        {
            // 1. While the render thread is stuck inside a slow source read, UI-facing
            // calls (clock, started flag, pause) must return immediately.
            {
                var source = new PatternSource(format, format.SampleRate / 2);
                using var h = new Harness(format, source);
                h.Output.Play();
                bool started = Until(() => h.Endpoint.Running, 2000);
                source.StallNextRead();
                bool entered = source.Entered.Wait(3000);
                var watch = Stopwatch.StartNew();
                var calls = Task.Run(() => { h.Output.GetPosition(); _ = h.Output.DeviceStarted; h.Output.Pause(); });
                bool returned = calls.Wait(1000);
                double elapsed = watch.Elapsed.TotalMilliseconds;
                bool endpointStopped = !h.Endpoint.Running && h.Output.PlaybackState == PlaybackState.Paused;
                long beforeRelease = h.Endpoint.WrittenBytes;
                source.Release.Set();
                if (!returned)
                    calls.Wait(5000);
                // The stalled read completes after pause: its frames are queued, not dropped,
                // and the paused endpoint is not restarted.
                bool queued = Until(() => h.Endpoint.WrittenBytes == source.Produced, 2000);
                Thread.Sleep(50);
                bool stayedPaused = !h.Endpoint.Running && h.Output.PlaybackState == PlaybackState.Paused;
                h.Output.Play();
                bool resumed = Until(() => h.Endpoint.Running, 2000);
                bool ended = h.Stopped.Wait(10000);
                var data = h.Endpoint.Snapshot();
                bool intact = Matches(data, source.Total, false);
                Add("UI calls do not wait for a stalled source read", started && entered && returned && elapsed < 50 && endpointStopped, new { started, entered, returned, elapsedMilliseconds = Math.Round(elapsed, 2), endpointStopped });
                Add("Frames read across a pause are queued and the endpoint stays paused", queued && stayedPaused && resumed, new { queued, stayedPaused, resumed, beforeRelease, produced = source.Produced });
                Add("Sample-exact output across pause and resume, then clean end", ended && h.Failure == null && intact && h.StoppedCount == 1, new { ended, failure = h.Failure?.Message, intact, written = data.Length, expected = source.Total, stoppedEvents = h.StoppedCount });
            }
            // 2. Stop during a stalled read: the late read is discarded, nothing is
            // written to a stopped endpoint and the stop completes once the read returns.
            {
                var source = new PatternSource(format, format.SampleRate * 2);
                using var h = new Harness(format, source);
                h.Output.Play();
                bool started = Until(() => h.Endpoint.Running, 2000);
                source.StallNextRead();
                bool entered = source.Entered.Wait(3000);
                long before = h.Endpoint.WrittenBytes;
                var stop = Task.Run(h.Output.Stop);
                Thread.Sleep(100);
                bool endpointHalted = !h.Endpoint.Running;
                source.Release.Set();
                bool completed = stop.Wait(3000);
                bool notified = h.Stopped.Wait(3000);
                Thread.Sleep(50);
                long after = h.Endpoint.WrittenBytes;
                Add("Stop during a stalled read discards the late block and releases the endpoint", started && entered && endpointHalted && completed && notified && after == before && h.Failure == null && h.Endpoint.CurrentPadding == 0, new { started, entered, endpointHalted, completed, notified, writtenBefore = before, writtenAfter = after, failure = h.Failure?.Message, padding = h.Endpoint.CurrentPadding });
            }
            // 3. Digital silence uses the WASAPI SILENT flag and still delivers every frame.
            {
                var source = new PatternSource(format, format.SampleRate / 4, zeros: true);
                using var h = new Harness(format, source);
                h.Output.Play();
                bool ended = h.Stopped.Wait(10000);
                var data = h.Endpoint.Snapshot();
                Add("Zero buffers are flagged silent and remain sample-exact", ended && h.Failure == null && Matches(data, source.Total, true) && h.Endpoint.SilentReleases > 0, new { ended, failure = h.Failure?.Message, written = data.Length, expected = source.Total, silentReleases = h.Endpoint.SilentReleases });
            }
            // 4. A realtime decoder underflow is not end of stream: output resumes
            // with the following data and ends exactly once at true EOF.
            {
                var source = new UnderflowSource(format, format.SampleRate / 5, 40);
                using var h = new Harness(format, source);
                h.Output.Play();
                bool ended = h.Stopped.Wait(10000);
                var data = h.Endpoint.Snapshot();
                bool intact = Matches(data, source.Total, false);
                Add("Realtime underflow does not end playback; output is sample-exact", ended && h.Failure == null && intact && h.StoppedCount == 1 && h.Endpoint.Starts >= 2, new { ended, failure = h.Failure?.Message, intact, written = data.Length, expected = source.Total, endpointStarts = h.Endpoint.Starts, stoppedEvents = h.StoppedCount });
            }
            // 5. The same with volume after the read-ahead, as streaming playback now
            // uses it: at 100 % bytes are untouched and an underflow still waits.
            {
                var source = new UnderflowSource(format, format.SampleRate / 5, 40);
                using var h = new Harness(format, new VolumeSource(source, 1));
                h.Output.Play();
                bool ended = h.Stopped.Wait(10000);
                var data = h.Endpoint.Snapshot();
                bool intact = Matches(data, source.Total, false);
                Add("Volume after the read-ahead keeps underflow handling and is bit-exact at 100 %", ended && h.Failure == null && intact && h.StoppedCount == 1 && h.Endpoint.Starts >= 2, new { ended, failure = h.Failure?.Message, intact, written = data.Length, expected = source.Total, endpointStarts = h.Endpoint.Starts });
            }
            // 6. A volume change is heard within the next device period, not after
            // the two seconds of samples already waiting in the read-ahead.
            {
                var pattern = new PatternSource(format, format.SampleRate * 6);
                using var buffer = new BufferedAudioSource(pattern, () => { });
                bool filled = Until(() => buffer.BufferedBytes >= format.AverageBytesPerSecond, 3000);
                var volume = new VolumeSource(buffer, 1);
                var block = new byte[format.AverageBytesPerSecond / 50];
                int first = volume.Read(block, 0, block.Length);
                volume.Level = 0;
                int second = volume.Read(block, 0, block.Length);
                // A 10 ms ramp, then silence for the rest of this 20 ms read.
                int quiet = block.AsSpan(format.AverageBytesPerSecond / 100, second - format.AverageBytesPerSecond / 100).IndexOfAnyExcept((byte)0);
                Add("A volume change applies within one device period despite the read-ahead", filled && first == block.Length && second == block.Length && quiet < 0, new { filled, bufferedSeconds = Math.Round(buffer.BufferedBytes / (double)format.AverageBytesPerSecond, 2), silentAfterRamp = quiet < 0 });
            }
        });
        await File.WriteAllTextAsync(Path.Combine(directory, "wasapi-render-results.json"), JsonSerializer.Serialize(new { version = AppBrand.Version, passed = allPassed, results }, new JsonSerializerOptions { WriteIndented = true }));
        if (!allPassed)
            throw new Exception("WASAPI render loop tests failed; see wasapi-render-results.json");
    }
}
