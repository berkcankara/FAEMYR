using System.Diagnostics;
using System.IO;
using System.Text.Json;
using NAudio.CoreAudioApi;
using NAudio.Wave;
namespace Faemyr;
// Real-endpoint equalizer checks on both playback paths. Only generated zero
// PCM is sent, so the equalized output is silence too. Endpoints already
// playing audio are skipped.
public static class EqualizerDeviceTests
{
    static async Task<bool> Wait(Func<bool> condition, int milliseconds = 5000) { var watch = Stopwatch.StartNew(); while (watch.ElapsedMilliseconds < milliseconds) { if (condition()) return true; await Task.Delay(10); } return condition(); }
    public static async Task Run(string directory)
    {
        Directory.CreateDirectory(directory);
        var checks = new List<object>();
        var hardware = new List<object>();
        bool allPassed = true;
        void Check(bool passed, string name)
        { checks.Add(new { name, passed }); allPassed &= passed; }
        var profile = new EqualizerProfile(true, 0, [new(EqualizerBandType.LowShelf, 105, 4, .7), new(EqualizerBandType.Peak, 3000, -3, 1.4)]);
        var edited = new EqualizerProfile(true, 0, [new(EqualizerBandType.LowShelf, 105, 6, .7), new(EqualizerBandType.Peak, 3000, -1, 1.4)]);
        string path = Path.Combine(directory, "zero-96000-24.wav");
        var format = new WaveFormat(96000, 24, 2);
        using (var writer = new WaveFileWriter(path, format))
        { var zero = new byte[format.AverageBytesPerSecond]; for (int i = 0; i < 8; i++) writer.Write(zero, 0, zero.Length); }
        var track = await MetadataReader.Read(path, default);
        try
        {
            foreach (var option in AudioEngine.Devices())
            {
                using var endpoints = new MMDeviceEnumerator();
                using var device = endpoints.GetDevice(option.Id);
                if (device.AudioMeterInformation.MasterPeakValue > .001)
                { hardware.Add(new { option.Name, skipped = "Endpoint already audible; not interrupted" }); continue; }
                float systemVolume = device.AudioEndpointVolume.MasterVolumeLevelScalar;
                bool systemMuted = device.AudioEndpointVolume.Mute;
                foreach (bool streaming in new[] { true, false })
                    foreach (bool exclusive in new[] { false, true })
                    {
                        string mode = (streaming ? "streaming " : "cached ") + (exclusive ? "Exclusive" : "Shared");
                        string? failure = null;
                        using var engine = new AudioEngine { Volume = .4 };
                        engine.Failed += message => failure = message;
                        engine.Equalizer.Profile = profile;
                        try
                        {
                            if (streaming)
                            { var order = new PlaybackOrder(); order.Reset(1, 0); engine.PlayStreaming(new(track, 0, GainDecision.Off, order.Capture(), TimeSpan.Zero), new([track], 0, order, _ => GainDecision.Off, false), option.Id, exclusive); }
                            else
                                engine.Play(path, option.Id, exclusive);
                        }
                        catch (InvalidOperationException ex) { hardware.Add(new { option.Name, mode, unavailable = ex.Message }); continue; }
                        await Wait(() => engine.DeviceStarted || failure != null);
                        await Task.Delay(400);
                        var output = engine.OutputFormat;
                        string signal = engine.Signal;
                        int starts = engine.OutputStartCount;
                        bool actuallyExclusive = signal.Contains("WASAPI Exclusive");
                        Check(engine.DeviceStarted && failure == null && engine.EqualizerInPath && signal.Contains("Ekolayzır açık · 2 bant") && signal.Contains("bit-perfect değil") && !signal.Contains("DAC çıkışında bit-perfect ölçümü yapılmadı"), $"Equalized zero PCM starts and the signal path reports it: {option.Name} / {mode}");
                        if (actuallyExclusive)
                            Check(output != null && output.SampleRate == 96000 && output.BitsPerSample is 24 or 32, $"Exclusive equalizer output keeps the source rate at 24/32-bit: {option.Name} / {mode} ({output})");
                        // Live edit: the equalizer sits right before the device, after read-ahead,
                        // so only the 200 ms WASAPI buffer separates an edit from the speaker.
                        double queued = engine.BufferedSeconds;
                        var watch = Stopwatch.StartNew();
                        bool restarted = engine.ApplyEqualizer(edited);
                        bool reached = await Wait(() => ReferenceEquals(engine.EqualizerDesign?.Profile, edited), 3000);
                        double reachMs = watch.Elapsed.TotalMilliseconds;
                        Check(!restarted && reached && reachMs < 300 && engine.OutputStartCount == starts && engine.DeviceStarted, $"Live band edits are heard within the device buffer without reopening the device: {option.Name} / {mode} ({reachMs:0} ms)");
                        double position = engine.Position.TotalSeconds;
                        restarted = engine.ApplyEqualizer(edited with { Enabled = false });
                        await Wait(() => engine.DeviceStarted || failure != null);
                        await Task.Delay(100);
                        Check(restarted && !engine.EqualizerInPath && engine.DeviceStarted && engine.Position.TotalSeconds >= position - .05 && !engine.Signal.Contains("Ekolayzır açık"), $"Turning the equalizer off restarts in place on the untouched path: {option.Name} / {mode}");
                        restarted = engine.ApplyEqualizer(profile);
                        await Wait(() => engine.DeviceStarted || failure != null);
                        await Task.Delay(100);
                        Check(restarted && engine.EqualizerInPath && engine.DeviceStarted && failure == null, $"Turning it back on restarts with the equalizer in the path: {option.Name} / {mode}");
                        hardware.Add(new { option.Name, mode, actuallyExclusive, output = output?.ToString(), reachMilliseconds = Math.Round(reachMs), readAheadBeforeEqualizerSeconds = Math.Round(queued, 3), estimatedAudibleLatencySeconds = Math.Round(reachMs / 1000 + .2, 2) });
                        engine.Stop();
                        Check(!engine.DeviceStarted && engine.Volume == .4 && Math.Abs(device.AudioEndpointVolume.MasterVolumeLevelScalar - systemVolume) < 1e-6 && device.AudioEndpointVolume.Mute == systemMuted, $"Stop releases the device; application and system volume untouched: {option.Name} / {mode}");
                    }
            }
        }
        finally { await File.WriteAllTextAsync(Path.Combine(directory, "equalizer-device-results.json"), JsonSerializer.Serialize(new { version = AppBrand.Version, passed = allPassed, checks, hardware, note = "Only generated zero PCM was sent to hardware." }, new JsonSerializerOptions { WriteIndented = true })); }
        if (!allPassed)
            throw new Exception("Equalizer device tests failed; see equalizer-device-results.json");
    }
}
