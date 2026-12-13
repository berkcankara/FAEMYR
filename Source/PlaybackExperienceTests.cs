using System.Diagnostics;
using System.IO;
using System.Numerics;
using System.Text.Json;
using NAudio.Wave;
namespace Faemyr;
// Offline tests for the sleep timer, headphone crossfeed and crossfade.
// Synthetic signals and FFmpeg-encoded synthetic files only; no audio
// device is opened.
public static class PlaybackExperienceTests
{
    sealed class Signal(WaveFormat format, byte[] data) : IWaveProvider
    {
        int position; public WaveFormat WaveFormat => format;
        public int Read(byte[] buffer, int offset, int count) { int n = Math.Min(count - count % format.BlockAlign, data.Length - position); Array.Copy(data, position, buffer, offset, n); position += n; return n; }
    }
    static byte[] Stereo(int rate, double seconds, Func<int, (double L, double R)> sample)
    {
        int frames = (int)(rate * seconds);
        var data = new byte[frames * 8];
        for (int i = 0; i < frames; i++)
        { var (l, r) = sample(i); BitConverter.TryWriteBytes(data.AsSpan(i * 8), (float)l); BitConverter.TryWriteBytes(data.AsSpan(i * 8 + 4), (float)r); }
        return data;
    }
    static byte[] ReadAll(IWaveProvider source, Func<int>? frames = null)
    {
        using var memory = new MemoryStream();
        var block = new byte[source.WaveFormat.BlockAlign * 16384];
        int n;
        while ((n = source.Read(block, 0, Math.Min(block.Length, source.WaveFormat.BlockAlign * (frames?.Invoke() ?? 8192)))) > 0)
            memory.Write(block, 0, n);
        return memory.ToArray();
    }
    static double Rms(byte[] float32, int channel, int fromFrame) { double sum = 0; int frames = float32.Length / 8, count = 0; for (int i = fromFrame; i < frames; i++) { double v = BitConverter.ToSingle(float32, i * 8 + channel * 4); sum += v * v; count++; } return Math.Sqrt(sum / Math.Max(1, count)); }
    static Track Synthetic(string path, string album, double seconds) => new() { Path = path, Title = Path.GetFileNameWithoutExtension(path), Album = album, AlbumArtist = "Test", Artist = "Test", Codec = "flac", SampleFormat = "s16", Bits = 16, SampleRate = 44100, Channels = 2, Seconds = seconds };
    static byte[] Decode(Track track) { using var stream = new DecoderWaveStream(track); return ReadAll(stream); }
    public static async Task Run(string directory)
    {
        Directory.CreateDirectory(directory);
        var results = new List<object>();
        bool allPassed = true;
        void Check(bool passed, string name, object? details = null)
        { results.Add(new { name, passed, details }); allPassed &= passed; }
        try
        {
            // Sleep timer -----------------------------------------------------------
            {
                var t0 = new DateTime(2026, 12, 5, 22, 0, 0, DateTimeKind.Utc);
                var timer = new SleepTimer();
                Check(!timer.Active && timer.Remaining(t0, 100, true, true) == null, "Sleep timer is off by default");
                timer.Set(SleepTimerMode.Minutes, 30, t0);
                Check(timer.Remaining(t0.AddMinutes(29), 5, false, false) == 60 && timer.Remaining(t0.AddMinutes(31), 5, false, false) == 0, "Minute timer counts down to zero and does not go negative");
                Check(SleepTimer.Gain(null) == 1 && SleepTimer.Gain(60) == 1 && SleepTimer.Gain(SleepTimer.FadeSeconds) == 1 && Math.Abs(SleepTimer.Gain(SleepTimer.FadeSeconds / 2) - .25) < 1e-12 && SleepTimer.Gain(0) == 0, "Fade is unity until the last eight seconds, then a squared ramp to silence");
                double previous = 1;
                bool monotonic = true;
                for (double r = SleepTimer.FadeSeconds; r >= 0; r -= .1)
                { double g = SleepTimer.Gain(r); monotonic &= g <= previous + 1e-12; previous = g; }
                Check(monotonic, "Fade never gets louder on the way down");
                timer.Set(SleepTimerMode.EndOfTrack, 0, t0);
                Check(timer.Remaining(t0, 42, false, false) == 42, "End of track stops at the track's end");
                timer.Set(SleepTimerMode.EndOfAlbum, 0, t0);
                Check(timer.Remaining(t0, 42, false, false) == null && timer.Remaining(t0, 42, true, false) == 42 && timer.Remaining(t0, 42, false, true) == 42, "End of album waits for the album's last track (or the queue's end)");
                timer.Set(SleepTimerMode.EndOfQueue, 0, t0);
                Check(timer.Remaining(t0, 42, true, false) == null && timer.Remaining(t0, 42, true, true) == 42, "End of queue ignores album changes");
                timer.Cancel();
                Check(!timer.Active, "Cancel turns the timer off");
            }
            // Headphone crossfeed ---------------------------------------------------
            {
                var off = new EqualizerProfile(false, 0, []);
                var cross = off with { Crossfeed = CrossfeedLevel.Light };
                Check(!off.ChangesSamples && cross.ChangesSamples && cross.ChangesSamplesFor(2) && !cross.ChangesSamplesFor(1) && !cross.ChangesSamplesFor(6) && !cross.EqualizerChanges, "Crossfeed alone changes only stereo sources and leaves the equalizer off");
                var design = EqualizerDesign.Create(cross, 44100);
                var mono = EqualizerDesign.Create(cross, 44100, 1);
                Check(design.Crossfeed != null && mono.Crossfeed == null && design.Filters.Length == 0 && design.EffectivePreampDb == 0, "Crossfeed is designed for stereo only and adds no equalizer filters");
                foreach (var level in new[] { CrossfeedLevel.Light, CrossfeedLevel.ChuMoy, CrossfeedLevel.JanMeier })
                    foreach (int rate in new[] { 44100, 96000, 192000 })
                    {
                        var c = CrossfeedDesign.Create(level, rate)!;
                        double worst = 0, monoMin = double.MaxValue, monoMax = 0;
                        for (int i = 0; i < 400; i++)
                        {
                            double f = 20 * Math.Pow(20000 / 20.0, i / 399.0);
                            var z = Complex.FromPolarCoordinates(1, -2 * Math.PI * f / rate);
                            var hi = (c.HighA0 + c.HighA1 * z) / (1 - c.HighB1 * z);
                            var lo = c.LowA0 / (1 - c.LowB1 * z);
                            worst = Math.Max(worst, (hi.Magnitude + lo.Magnitude) * c.Gain);
                            double m = ((hi + lo) * c.Gain).Magnitude;
                            monoMin = Math.Min(monoMin, m);
                            monoMax = Math.Max(monoMax, m);
                        }
                        double opposite = c.LowA0 / (1 - c.LowB1) / ((c.HighA0 + c.HighA1) / (1 - c.HighB1));
                        Check(worst <= 1 + 1e-9 && 20 * Math.Log10(monoMax) <= .01 && 20 * Math.Log10(monoMin) > -3.5 && Math.Abs(-20 * Math.Log10(opposite) - c.FeedDb) < .05, $"Crossfeed {level} at {rate} Hz: nothing boosted, feed level as stated, mono kept near unity", new { rate, feedDb = Math.Round(-20 * Math.Log10(opposite), 3), worstGain = Math.Round(worst, 6), monoMinDb = Math.Round(20 * Math.Log10(monoMin), 3), monoMaxDb = Math.Round(20 * Math.Log10(monoMax), 3) });
                    }
                // Sample level: a hard-left 100 Hz tone reaches the right ear about 4.5 dB down.
                int rate44 = 44100;
                var format = WaveFormat.CreateIeeeFloatWaveFormat(rate44, 2);
                var control = new EqualizerControl { Profile = cross };
                var left = ReadAll(new EqualizerSource(new Signal(format, Stereo(rate44, 1, i => (.5 * Math.Sin(2 * Math.PI * 100 * i / rate44), 0))), control, 0));
                double feed = 20 * Math.Log10(Rms(left, 0, rate44 / 4) / Rms(left, 1, rate44 / 4));
                Check(feed is > 4 and < 5.5, "Hard-left 100 Hz tone is fed to the right channel at about 4.5 dB below the left", new { feedDb = Math.Round(feed, 2) });
                // Full-scale tones, in phase and in opposite phase, never clip.
                long clipped = 0;
                foreach (double f in new[] { 60.0, 700, 1000, 3000, 12000 })
                    foreach (int sign in new[] { 1, -1 })
                    { var source = new EqualizerSource(new Signal(format, Stereo(rate44, .5, i => { double v = .999 * Math.Sin(2 * Math.PI * f * i / rate44); return (v, sign * v); })), control, 0); ReadAll(source); clipped += source.ClippedSamples; }
                Check(clipped == 0, "Full-scale tones through crossfeed never clip", new { clipped });
                var settings = Path.Combine(directory, "equalizer.json");
                new EqualizerPreferences { Crossfeed = CrossfeedLevel.JanMeier }.Save(settings);
                var loaded = EqualizerPreferences.Load(settings);
                File.WriteAllText(settings, "{\"Crossfeed\":\"Nonsense\"}");
                var invalid = EqualizerPreferences.Load(settings);
                File.WriteAllText(settings, "{\"Enabled\":true}");
                var old = EqualizerPreferences.Load(settings);
                Check(loaded.Crossfeed == CrossfeedLevel.JanMeier && loaded.Profile().Crossfeed == CrossfeedLevel.JanMeier && invalid.Crossfeed == CrossfeedLevel.Off && old.Crossfeed == CrossfeedLevel.Off, "Crossfeed setting persists; older and invalid files load as off");
            }
            // Crossfade building blocks ---------------------------------------------
            {
                bool sums = true;
                for (int n = 1; n < 50; n++)
                    for (int i = 0; i < n; i++)
                    { double a = Crossfade.FadeIn(i, n); sums &= a > 0 && a < 1 && Math.Abs(a + (1 - a) - 1) < 1e-12; }
                Check(sums && Crossfade.FadeIn(0, 1000) < 1e-5 && Crossfade.FadeIn(999, 1000) > 1 - 1e-5, "Fade curve runs from silence to full and the two gains add up to one");
                // Mixing never exceeds the louder input, for every integer width.
                var random = new Random(7);
                bool bounded = true, exact = true;
                foreach (int bits in new[] { 8, 16, 24, 32 })
                {
                    var f = new WaveFormat(48000, bits, 2);
                    int frames = 4000, bytes = bits / 8;
                    var a = new byte[frames * f.BlockAlign];
                    var b = new byte[a.Length];
                    random.NextBytes(a);
                    random.NextBytes(b);
                    var mixed = new byte[a.Length];
                    Crossfade.Mix(a, b, b.Length, f, mixed);
                    long Value(byte[] d, int at) => bytes switch { 1 => d[at] - 128, 2 => BitConverter.ToInt16(d, at), 3 => (d[at] | d[at + 1] << 8 | d[at + 2] << 16) << 8 >> 8, _ => BitConverter.ToInt32(d, at) };
                    for (int i = 0; i < a.Length; i += bytes)
                    { long x = Value(a, i), y = Value(b, i), m = Value(mixed, i); bounded &= m >= Math.Min(x, y) - 1 && m <= Math.Max(x, y) + 1; }
                    var same = new byte[a.Length];
                    Crossfade.Mix(a, a, a.Length, f, same);
                    exact &= same.AsSpan().SequenceEqual(a);
                }
                Check(bounded, "Crossfade mix stays between the two inputs: no clipping, no limiter");
                Check(exact, "Mixing a signal with itself returns it bit for bit");
                // The tail reserve returns the source unchanged and keeps exactly the last bytes.
                bool intact = true;
                foreach (int length in new[] { 0, 4, 1000, 4096 * 4, 123456 * 4 })
                    foreach (int reserve in new[] { 0, 4, 4000, 64000 })
                    {
                        var data = new byte[length];
                        random.NextBytes(data);
                        var f = new WaveFormat(44100, 16, 2);
                        var tail = new TailReserve(new Signal(f, data), reserve);
                        var body = ReadAll(tail, () => random.Next(1, 3000));
                        var held = tail.TakeTail();
                        int expected = Math.Min(length, reserve);
                        intact &= held.Length == expected && body.Length == length - expected && body.Concat(held).SequenceEqual(data);
                    }
                Check(intact, "Tail reserve passes every byte through in order and holds exactly the requested tail");
                var first = new Track { Album = "One", AlbumArtist = "A", Seconds = 200 };
                var sameAlbum = new Track { Album = "One", AlbumArtist = "A", Seconds = 200 };
                var other = new Track { Album = "Two", AlbumArtist = "A", Seconds = 200 };
                var shortTrack = new Track { Album = "Three", AlbumArtist = "A", Seconds = 8 };
                Check(Crossfade.Applies(first, other, 6) && !Crossfade.Applies(first, sameAlbum, 6) && !Crossfade.Applies(first, shortTrack, 6) && !Crossfade.Applies(first, other, 0), "Crossfade applies between albums only, never inside an album, to very short tracks or when off");
                var preferences = JsonSerializer.Deserialize<PlaybackPreferences>("{\"Gapless\":false}")!;
                Check(preferences.CrossfadeSeconds == 0 && !preferences.Continuous && new PlaybackPreferences { Gapless = false, CrossfadeSeconds = 4 }.Continuous, "Crossfade is off by default and keeps tracks in one stream when on");
            }
            // Crossfade through the real decoder ------------------------------------
            {
                string ffmpeg = Paths.Tool("ffmpeg");
                async Task Make(string path, int frequency)
                { var start = new ProcessStartInfo(ffmpeg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true }; foreach (var arg in new[] { "-v", "error", "-nostdin", "-y", "-f", "lavfi", "-i", $"sine=frequency={frequency}:sample_rate=44100:duration=7", "-ac", "2", "-c:a", "flac", "-sample_fmt", "s16", path }) start.ArgumentList.Add(arg); using var process = Process.Start(start)!; string error = await process.StandardError.ReadToEndAsync(); await process.WaitForExitAsync(); if (process.ExitCode != 0) throw new IOException("FFmpeg: " + error); }
                string a = Path.Combine(directory, "a.flac"), b = Path.Combine(directory, "b.flac"), c = Path.Combine(directory, "c.flac");
                await Make(a, 440);
                await Make(b, 660);
                await Make(c, 880);
                var ta = Synthetic(a, "First", 7);
                var tb = Synthetic(b, "Second", 7);
                var tc = Synthetic(c, "Second", 7);
                byte[] pa = Decode(ta), pb = Decode(tb), pc = Decode(tc);
                int align = 4;
                PcmSequenceStream Sequence(int seconds)
                { var plan = new PlaybackPlan([ta, tb, tc], 0, new PlaybackOrder(), _ => GainDecision.Off, true, seconds); var first = new PlaybackEntry(ta, 0, GainDecision.Off, new PlaybackOrder().Capture(), TimeSpan.Zero); return new PcmSequenceStream(first, plan); }
                byte[] Drain(PcmSequenceStream stream)
                { var memory = new MemoryStream(); var block = new byte[align * 3000]; int n; var watch = Stopwatch.StartNew(); while (!stream.AtEnd && watch.Elapsed.TotalSeconds < 60) { n = stream.Read(block, 0, block.Length); memory.Write(block, 0, n); } return memory.ToArray(); }
                using (var gapless = Sequence(0))
                {
                    var output = Drain(gapless);
                    var expected = pa.Concat(pb).Concat(pc).ToArray();
                    Check(output.AsSpan().SequenceEqual(expected) && gapless.CrossfadeSeconds == 0 && gapless.Crossfades == 0, "Crossfade off: three tracks join bit for bit, as before", new { bytes = output.Length, expected = expected.Length });
                }
                using (var faded = Sequence(2))
                {
                    var output = Drain(faded);
                    int fade = 2 * 44100 * align;
                    var boundaries = faded.Boundaries;
                    int mixStart = pa.Length - fade, afterMix = pa.Length;
                    bool head = output.AsSpan(0, mixStart).SequenceEqual(pa.AsSpan(0, mixStart));
                    bool rest = output.AsSpan(afterMix).SequenceEqual(pb.AsSpan(fade).ToArray().Concat(pc).ToArray());
                    var expectedMix = new byte[fade];
                    Crossfade.Mix(pa[mixStart..], pb, fade, new WaveFormat(44100, 16, 2), expectedMix);
                    bool mix = output.AsSpan(mixStart, fade).SequenceEqual(expectedMix);
                    Check(output.Length == pa.Length + pb.Length + pc.Length - fade, "Crossfade shortens the program by exactly one overlap", new { bytes = output.Length });
                    Check(head && rest, "Outside the overlap every sample is the decoder's original, and the same-album change stays gapless");
                    Check(mix && faded.Crossfades == 1, "The overlap is the outgoing tail and incoming head mixed with the fade curve");
                    Check(boundaries.Count == 3 && boundaries[1].Frame == mixStart / align && boundaries[1].Entry.Track.Path == b && boundaries[2].Frame == (mixStart + pb.Length) / align, "Track positions follow the overlap: the next track starts where it fades in", new { frames = boundaries.Select(x => x.Frame).ToArray() });
                    Check(faded.CrossfadeSeconds == 2, "Signal path can report the crossfade length");
                }
            }
        }
        catch (Exception ex) { Check(false, "Unexpected error", ex.ToString()); }
        await File.WriteAllTextAsync(Path.Combine(directory, "playback-experience-results.json"), JsonSerializer.Serialize(new { version = AppBrand.Version, passed = allPassed, results }, new JsonSerializerOptions { WriteIndented = true }));
        if (!allPassed)
            throw new Exception("Playback experience tests failed; see playback-experience-results.json");
    }
}
