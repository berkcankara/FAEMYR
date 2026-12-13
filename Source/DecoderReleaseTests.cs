using System.Diagnostics;
using System.IO;
using System.Text.Json;
using NAudio.Wave;
namespace Faemyr;
// Offline tests for stopping a streaming decoder chain. No audio device is
// opened; sources are synthetic and never reach an endpoint.
public static class DecoderReleaseTests
{
    // A read that blocks until released. With abortUnblocks=false, aborting has no
    // effect, like file I/O stuck on an unresponsive network share.
    sealed class StallSource(WaveFormat format, bool abortUnblocks) : IWaveProvider
    {
        public readonly ManualResetEventSlim Entered = new(false), Gate = new(false);
        volatile bool inside; int aborts;
        public bool Inside => inside; public int Aborts => Volatile.Read(ref aborts);
        public WaveFormat WaveFormat => format;
        public void Abort() { Interlocked.Increment(ref aborts); if (abortUnblocks) Gate.Set(); }
        public int Read(byte[] buffer, int offset, int count)
        {
            inside = true;
            try
            { Entered.Set(); Gate.Wait(15000); Array.Clear(buffer, offset, count); return 0; }
            finally { inside = false; }
        }
    }
    sealed class Part(string name, StallSource source, List<string> log) : IDisposable
    {
        public bool SourceBusyAtDispose;
        public void Dispose() { SourceBusyAtDispose = source.Inside; lock (log) log.Add(name); }
    }
    public static async Task Run(string directory)
    {
        Directory.CreateDirectory(directory);
        var results = new List<object>();
        bool allPassed = true;
        void Add(string name, bool passed, object details)
        { results.Add(new { name, passed, details }); allPassed &= passed; }
        var format = new WaveFormat(48000, 24, 2);
        // 1. Uninterruptible stall: stopping returns at once, and the chain is not
        // disposed until the producer has left the source.
        {
            var source = new StallSource(format, abortUnblocks: false);
            var pipeline = new BufferedAudioSource(source, source.Abort);
            var log = new List<string>();
            var resampler = new Part("resampler", source, log);
            var stream = new Part("stream", source, log);
            bool entered = source.Entered.Wait(3000);
            var watch = Stopwatch.StartNew();
            var release = AudioEngine.ReleaseDecoder(pipeline, resampler, stream, warnAfterMilliseconds: 100);
            double returnMs = watch.Elapsed.TotalMilliseconds;
            int abortsAtReturn = source.Aborts;
            await Task.Delay(300);
            bool heldWhileStalled;
            lock (log)
                heldWhileStalled = log.Count == 0 && !release.IsCompleted;
            source.Gate.Set();
            bool finished = await Task.WhenAny(release, Task.Delay(3000)) == release;
            string[] order;
            lock (log)
                order = log.ToArray();
            Add("Stop does not wait for an uninterruptible decoder stall", entered && returnMs < 50 && abortsAtReturn == 1, new { entered, returnMilliseconds = Math.Round(returnMs, 2), abortsAtReturn });
            Add("Chain stays alive while the producer is inside the source", heldWhileStalled, new { heldWhileStalled });
            Add("Chain disposed in order after the producer exits, never mid-read", finished && order.SequenceEqual(["resampler", "stream"]) && !resampler.SourceBusyAtDispose && !stream.SourceBusyAtDispose && pipeline.Exited.IsCompleted, new { finished, order, resamplerDuringRead = resampler.SourceBusyAtDispose, streamDuringRead = stream.SourceBusyAtDispose });
        }
        // 2. Normal case: abort unblocks the read (as killing ffmpeg closes its
        // pipe); the chain is released promptly.
        {
            var source = new StallSource(format, abortUnblocks: true);
            var pipeline = new BufferedAudioSource(source, source.Abort);
            var log = new List<string>();
            bool entered = source.Entered.Wait(3000);
            var watch = Stopwatch.StartNew();
            var release = AudioEngine.ReleaseDecoder(pipeline, new Part("resampler", source, log), new Part("stream", source, log));
            bool finished = await Task.WhenAny(release, Task.Delay(2000)) == release;
            double ms = watch.Elapsed.TotalMilliseconds;
            int count;
            lock (log)
                count = log.Count;
            Add("Abortable decoder releases its whole chain promptly", entered && finished && count == 2 && ms < 500, new { entered, finished, disposed = count, elapsedMilliseconds = Math.Round(ms, 2) });
        }
        // 3. Release is idempotent and a later Dispose neither blocks nor throws.
        {
            var source = new StallSource(format, abortUnblocks: false);
            var pipeline = new BufferedAudioSource(source, source.Abort);
            source.Entered.Wait(3000);
            var first = pipeline.Release();
            var second = pipeline.Release();
            var watch = Stopwatch.StartNew();
            bool threw = false;
            try
            { pipeline.Dispose(); }
            catch (IOException) { threw = true; }
            double ms = watch.Elapsed.TotalMilliseconds;
            int aborts = source.Aborts;
            source.Gate.Set();
            bool exited = await Task.WhenAny(first, Task.Delay(3000)) == first;
            Add("Release aborts once; Dispose after Release returns immediately", aborts == 1 && ReferenceEquals(first, second) && !threw && ms < 50 && exited, new { aborts, sameTask = ReferenceEquals(first, second), threw, disposeMilliseconds = Math.Round(ms, 2), exited });
        }
        await File.WriteAllTextAsync(Path.Combine(directory, "decoder-release-results.json"), JsonSerializer.Serialize(new { version = AppBrand.Version, passed = allPassed, results }, new JsonSerializerOptions { WriteIndented = true }));
        if (!allPassed)
            throw new Exception("Decoder release tests failed; see decoder-release-results.json");
    }
}
