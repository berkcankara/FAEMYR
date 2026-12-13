using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using NAudio.Wave;
namespace Faemyr;
// Offline, sample-level equalizer tests. Synthetic signals only; no audio
// device is opened.
public static class EqualizerTests
{
    sealed class Signal(WaveFormat format, byte[] data) : IWaveProvider
    {
        int position; public WaveFormat WaveFormat => format;
        public int Read(byte[] buffer, int offset, int count) { int n = Math.Min(count - count % format.BlockAlign, data.Length - position); Array.Copy(data, position, buffer, offset, n); position += n; return n; }
    }
    sealed class Stalling(WaveFormat format, ManualResetEventSlim release) : IWaveProvider { public WaveFormat WaveFormat => format; public int Read(byte[] buffer, int offset, int count) { release.Wait(); return 0; } }
    static byte[] Sine(int rate, int channels, double frequency, double amplitude, double seconds)
    {
        int frames = (int)(rate * seconds);
        var data = new byte[frames * channels * 4];
        for (int i = 0; i < frames; i++)
        { float v = (float)(amplitude * Math.Sin(2 * Math.PI * frequency * i / rate)); for (int c = 0; c < channels; c++) BitConverter.TryWriteBytes(data.AsSpan((i * channels + c) * 4), c == 0 ? v : -v); }
        return data;
    }
    static byte[] ReadAll(IWaveProvider source, Func<int>? chunk = null)
    {
        using var memory = new MemoryStream();
        var block = new byte[source.WaveFormat.BlockAlign * 8192];
        int n;
        while ((n = source.Read(block, 0, Math.Min(block.Length, source.WaveFormat.BlockAlign * (chunk?.Invoke() ?? 8192)))) > 0)
            memory.Write(block, 0, n);
        return memory.ToArray();
    }
    static double[] Channel(byte[] pcm32, int channels, int channel) { int frames = pcm32.Length / 4 / channels; var result = new double[frames]; for (int i = 0; i < frames; i++) result[i] = BitConverter.ToInt32(pcm32, (i * channels + channel) * 4) / 2147483648d; return result; }
    static double Rms(double[] values, int from) { double sum = 0; for (int i = from; i < values.Length; i++) sum += values[i] * values[i]; return Math.Sqrt(sum / (values.Length - from)); }
    static EqualizerControl Control(EqualizerProfile profile) => new() { Profile = profile };
    static T Field<T>(object target, string name) => (T)target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target)!;
    static IEnumerable<DependencyObject> Nodes(DependencyObject node) { yield return node; foreach (var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>()) foreach (var item in Nodes(child)) yield return item; }
    public static async Task Run(string directory)
    {
        Directory.CreateDirectory(directory);
        var results = new List<object>();
        bool allPassed = true;
        void Check(bool passed, string name, object? details = null)
        { results.Add(new { name, passed, details }); allPassed &= passed; }
        // 1. Off, disabled or flat never processes samples.
        var flat = new EqualizerProfile(true, 0, [new(EqualizerBandType.Peak, 1000, 0, 1)]);
        Check(!EqualizerProfile.Off.ChangesSamples && !new EqualizerProfile(false, -6, [new(EqualizerBandType.Peak, 1000, 6, 1)]).ChangesSamples && !flat.ChangesSamples && new EqualizerProfile(true, -1, []).ChangesSamples && new EqualizerProfile(true, 0, [new(EqualizerBandType.HighPass, 30, 0, .7)]).ChangesSamples, "Off, disabled and flat profiles are not inserted; any shaping or attenuation is");
        // 2. Unity path is exact for every supported input format.
        bool exact = true;
        var formats = new[] { new WaveFormat(48000, 8, 2), new WaveFormat(48000, 16, 2), new WaveFormat(48000, 24, 2), new WaveFormat(48000, 32, 2), WaveFormat.CreateIeeeFloatWaveFormat(48000, 2), WaveFormat.CreateCustomFormat(WaveFormatEncoding.IeeeFloat, 48000, 2, 48000 * 16, 16, 64) };
        foreach (var format in formats)
        {
            var data = new byte[format.BlockAlign * 1000];
            var random = new Random(format.BitsPerSample);
            if (format.Encoding == WaveFormatEncoding.IeeeFloat)
            { for (int i = 0; i < data.Length; i += format.BitsPerSample / 8) { double v = random.NextDouble() * 1.8 - .9; if (format.BitsPerSample == 32) BitConverter.TryWriteBytes(data.AsSpan(i), (float)v); else BitConverter.TryWriteBytes(data.AsSpan(i), v); } }
            else
                random.NextBytes(data);
            var output = ReadAll(new EqualizerSource(new Signal(format, data), Control(flat)));
            var reference = ReadAll(new GainSource(new Signal(format, data), 1));
            exact &= output.SequenceEqual(reference);
        }
        Check(exact, "Flat equalizer output equals the exact unity conversion for 8/16/24/32-bit integer and 32/64-bit float input");
        // 2b. The format-preserving form used right before the device keeps the
        // exact header and, when flat, every sample.
        {
            bool preserved = true;
            var mixFloat = AudioFormats.Extensible(WaveFormat.CreateIeeeFloatWaveFormat(48000, 2));
            foreach (var format in new[] { mixFloat, new WaveFormat(96000, 16, 2), new WaveFormat(96000, 24, 2), AudioFormats.Extensible(new WaveFormat(96000, 32, 2)) })
            {
                var data = new byte[format.BlockAlign * 2000];
                var random = new Random(format.BitsPerSample + 1);
                if (format.AsStandardWaveFormat().Encoding == WaveFormatEncoding.IeeeFloat)
                    for (int i = 0; i < data.Length; i += 4)
                        BitConverter.TryWriteBytes(data.AsSpan(i), (float)(random.NextDouble() * 1.8 - .9));
                else
                    random.NextBytes(data);
                var eq = EqualizerSource.Preserving(new Signal(format, data), Control(flat));
                preserved &= ReferenceEquals(eq.WaveFormat, format) && ReadAll(eq).SequenceEqual(data);
            }
            Check(preserved, "Device-side equalizer keeps the exact output header and, when flat, every float and 16/24/32-bit sample");
            var shaped = EqualizerSource.Preserving(new Signal(mixFloat, Sine(48000, 2, 1000, .25, .5)), Control(new(true, 0, [new(EqualizerBandType.Peak, 1000, -6, 1)])));
            var bytes = ReadAll(shaped);
            var left = new double[bytes.Length / 8];
            for (int i = 0; i < left.Length; i++)
                left[i] = BitConverter.ToSingle(bytes, i * 8);
            double db = 20 * Math.Log10(Rms(left, left.Length / 2) / (.25 / Math.Sqrt(2)));
            Check(Math.Abs(db - shaped.Design.ResponseDb(1000)) < .02, "Shared-mode float equalization matches the designed curve", new { db, expected = shaped.Design.ResponseDb(1000) });
            var stall = new ManualResetEventSlim(false);
            var stalled = new BufferedAudioSource(new Stalling(mixFloat, stall), () => stall.Set());
            var tap = EqualizerSource.Preserving(stalled, Control(new(true, 0, [new(EqualizerBandType.Peak, 1000, -6, 1)])));
            await Task.Delay(50);
            int underflow = tap.Read(new byte[mixFloat.BlockAlign * 256], 0, mixFloat.BlockAlign * 256);
            bool notEnd = !tap.EndOfStream;
            stall.Set();
            stalled.Dispose();
            Check(underflow == 0 && notEnd, "A read-ahead underflow passes through the equalizer and is not mistaken for the end of the stream");
        }
        // 3. Designs match the cookbook at their defining frequencies.
        var peak = Biquad.Design(new(EqualizerBandType.Peak, 1000, 6, 1.41), 48000)!.Value;
        var low = Biquad.Design(new(EqualizerBandType.LowShelf, 120, 5, .7), 48000)!.Value;
        var high = Biquad.Design(new(EqualizerBandType.HighShelf, 8000, -4, .7), 48000)!.Value;
        var lp = Biquad.Design(new(EqualizerBandType.LowPass, 5000, 0, Math.Sqrt(.5)), 48000)!.Value;
        double Db(Biquad b, double f) => 20 * Math.Log10(b.Response(f, 48000).Magnitude);
        Check(Math.Abs(Db(peak, 1000) - 6) < 1e-9 && Math.Abs(Db(low, 1) - 5) < .001 && Math.Abs(Db(high, 23999) + 4) < .01 && Math.Abs(Db(lp, 5000) + 3.0103) < .001, "Peak, shelf and pass filters match their analytic gains", new { peak = Db(peak, 1000), lowShelf = Db(low, 1), highShelf = Db(high, 23999), lowPass = Db(lp, 5000) });
        Check(Biquad.Design(new(EqualizerBandType.Peak, 30000, 6, 1), 44100) == null && Biquad.Design(new(EqualizerBandType.Peak, 30000, 6, 1), 96000) != null, "Bands at or above Nyquist are skipped only at sample rates that cannot realize them");
        // 4. Measured sine response matches the design at many rates.
        var bands = new EqualizerProfile(true, 0, [new(EqualizerBandType.LowShelf, 105, 4, .7), new(EqualizerBandType.Peak, 1000, -5, 2), new(EqualizerBandType.Peak, 3500, 3, 1.5), new(EqualizerBandType.HighShelf, 9000, -3, .7)]);
        double worst = 0;
        var measured = new List<object>();
        foreach (int rate in new[] { 44100, 96000, 384000, 768000 })
            foreach (double f in new[] { 60.0, 1000, 3500, 12000 })
            {
                var design = EqualizerDesign.Create(bands, rate);
                var output = ReadAll(new EqualizerSource(new Signal(WaveFormat.CreateIeeeFloatWaveFormat(rate, 2), Sine(rate, 2, f, .25, .5)), Control(bands)));
                var left = Channel(output, 2, 0);
                double db = 20 * Math.Log10(Rms(left, left.Length / 2) / (.25 / Math.Sqrt(2)));
                double expected = design.ResponseDb(f);
                worst = Math.Max(worst, Math.Abs(db - expected));
                measured.Add(new { rate, f, db = Math.Round(db, 4), expected = Math.Round(expected, 4) });
            }
        Check(worst < .02, "Measured sine response matches the designed curve within 0.02 dB at 44.1–768 kHz", new { worstErrorDb = worst, measured });
        // 5. Extreme settings stay finite and bounded.
        var extreme = new EqualizerProfile(true, 0, [new(EqualizerBandType.Peak, 10, 24, 20), new(EqualizerBandType.HighPass, 10, 0, 20), new(EqualizerBandType.LowPass, 20000, 0, 20)]);
        bool finite = true;
        double maxAbs = 0;
        foreach (int rate in new[] { 44100, 768000 })
        { var outValues = Channel(ReadAll(new EqualizerSource(new Signal(WaveFormat.CreateIeeeFloatWaveFormat(rate, 2), Sine(rate, 2, 1000, .5, .3)), Control(extreme))), 2, 0); finite &= outValues.All(double.IsFinite); maxAbs = Math.Max(maxAbs, outValues.Max(Math.Abs)); }
        Check(finite && maxAbs <= 1, "High-Q, low-frequency and pass filters stay stable at 44.1 and 768 kHz", new { maxAbs });
        // 6. Automatic headroom prevents clipping of a full-scale boosted tone.
        var boost = new EqualizerProfile(true, 0, [new(EqualizerBandType.Peak, 1000, 12, 1)]);
        var boostDesign = EqualizerDesign.Create(boost, 48000);
        var boosted = new EqualizerSource(new Signal(WaveFormat.CreateIeeeFloatWaveFormat(48000, 2), Sine(48000, 2, 1000, .999, .5)), Control(boost));
        var boostedOut = Channel(ReadAll(boosted), 2, 0);
        Check(Math.Abs(boostDesign.EffectivePreampDb + 12) < .01 && boosted.ClippedSamples == 0 && boostedOut.Max(Math.Abs) <= 1, "Automatic preamp offsets the maximum boost; a full-scale tone does not clip", new { preamp = boostDesign.EffectivePreampDb, clipped = boosted.ClippedSamples, peak = boostedOut.Max(Math.Abs) });
        var user = EqualizerDesign.Create(new(true, -15, [new(EqualizerBandType.Peak, 1000, 12, 1)]), 48000);
        Check(Math.Abs(user.EffectivePreampDb + 15) < 1e-9, "A lower user preamp is kept; it is never raised");
        // 7. Live profile changes are crossfaded without a click.
        // A click is broadband: it shows as a spike in the second difference,
        // which stays small for a smooth 1 kHz tone. Both a same-shape edit (state
        // carried over) and a band-count change (new state) are checked.
        foreach (var (label, after) in new (string, EqualizerProfile)[] { ("same band count", new(true, 0, [new(EqualizerBandType.Peak, 1000, -12, 1)])), ("band count change", new(true, 0, [new(EqualizerBandType.Peak, 1000, -12, 1), new(EqualizerBandType.HighShelf, 6000, -6, .7)])) })
        {
            var control = Control(new(true, 0, [new(EqualizerBandType.Peak, 1000, 12, 1)]));
            var source = new EqualizerSource(new Signal(WaveFormat.CreateIeeeFloatWaveFormat(48000, 2), Sine(48000, 2, 1000, .4, 1)), control);
            using var memory = new MemoryStream();
            var block = new byte[source.WaveFormat.BlockAlign * 500];
            int reads = 0, n;
            while ((n = source.Read(block, 0, block.Length)) > 0)
            { memory.Write(block, 0, n); if (++reads == 40) control.Profile = after; }
            var values = Channel(memory.ToArray(), 2, 0);
            double steady = 0, transition = 0;
            int change = 40 * 500;
            for (int i = 2; i < values.Length; i++)
            { double curve = Math.Abs(values[i] - 2 * values[i - 1] + values[i - 2]); if (i > 2000 && i < change - 10) steady = Math.Max(steady, curve); if (i >= change - 2 && i < change + 3000) transition = Math.Max(transition, curve); }
            Check(transition <= steady * 1.25, "Changing bands during playback crossfades without a click: " + label, new { steadyMaxCurvature = steady, transitionMaxCurvature = transition });
        }
        // 8. Output does not depend on how the stream is chunked.
        {
            var profile = bands;
            var data = Sine(96000, 2, 440, .3, .4);
            var once = ReadAll(new EqualizerSource(new Signal(WaveFormat.CreateIeeeFloatWaveFormat(96000, 2), data), Control(profile)));
            var random = new Random(7);
            var chunked = ReadAll(new EqualizerSource(new Signal(WaveFormat.CreateIeeeFloatWaveFormat(96000, 2), data), Control(profile)), () => random.Next(1, 3000));
            Check(once.SequenceEqual(chunked), "Filter state carries across reads: chunked output is identical to one-pass output");
        }
        // 9. AutoEQ / Equalizer APO parsing.
        {
            string text = "Preamp: -6.4 dB\nFilter 1: ON LSC Fc 105 Hz Gain 5.5 dB Q 0.70\nFilter 2: ON PK Fc 180 Hz Gain -3.2 dB Q 0.81\nFilter 3: OFF PK Fc 300 Hz Gain 2 dB Q 1\nFilter 4: ON HSC Fc 10000 Hz Gain -2.1 dB Q 0.70\nFilter 5: ON BP Fc 500 Hz Q 1\nFilter 6: ON PK Fc 90000 Hz Gain 1 dB Q 1\nFilter: ON HP Fc 20 Hz\n# comment\nDevice: speakers\n"
             + string.Join("\n", Enumerable.Range(0, 12).Select(i => $"Filter {10 + i}: ON PK Fc {1000 + i * 100} Hz Gain 1 dB Q 1"));
            var parsed = ParametricEqualizerFile.Parse(text, "Test");
            var b = parsed.Preset.Bands;
            Check(Math.Abs(parsed.Preset.PreampDb + 6.4) < 1e-9 && b.Count == 10 && b[0] == new EqualizerBand(EqualizerBandType.LowShelf, 105, 5.5, .7) && b[1].Type == EqualizerBandType.Peak && b[2].Type == EqualizerBandType.HighShelf && b[3] == new EqualizerBand(EqualizerBandType.HighPass, 20, 0, .707) && parsed.Warnings.Count == 4, "AutoEQ/APO import reads preamp and PK/LSC/HSC/HP filters, skips OFF, unsupported, out-of-range and excess filters with warnings", new { parsed.Preset.PreampDb, bands = b.Count, parsed.Warnings });
        }
        // 10. Preferences round trip and normalization.
        {
            string path = Path.Combine(directory, "equalizer.json");
            var prefs = new EqualizerPreferences { Enabled = true, PreampDb = -3, Bands = [new(EqualizerBandType.Peak, 1000, 4, 1), new(EqualizerBandType.Peak, 5, 4, 1)], Presets = [new() { Name = "  Kulaklık ", PreampDb = 5, Bands = [new(EqualizerBandType.HighShelf, 8000, -2, .7)] }, new() { Name = "", Bands = [] }] };
            prefs.Save(path);
            var loaded = EqualizerPreferences.Load(path);
            string json = File.ReadAllText(path);
            Check(loaded.Enabled && loaded.PreampDb == -3 && loaded.Bands.Count == 1 && loaded.Presets.Count == 1 && loaded.Presets[0].Name == "Kulaklık" && loaded.Presets[0].PreampDb == 0 && json.Contains("\"HighShelf\""), "Settings persist; invalid bands, unnamed presets and positive preamps are normalized; band types are stored by name");
            File.WriteAllText(path, "{broken");
            Check(!EqualizerPreferences.Load(path).Enabled, "A damaged settings file loads as a disabled equalizer");
        }
        // 11. Engine wiring without an output device.
        using (var engine = new AudioEngine())
        {
            L.Apply("en");
            string english = L.Signal("Kaynak: 24 bit / 96 kHz / 2 kanal → DAC\nEkolayzır açık · 4 bant · ön kazanç -4.0 dB · bit-perfect değil\nEkolayzır DSD/DoP yolunda uygulanmaz");
            L.Apply("tr");
            Check(english.Contains("Equalizer on · 4 bands · preamp -4.0 dB · not bit-perfect") && english.Contains("Equalizer is not applied to DSD/DoP") && english.Contains("→ DAC"), "Signal path equalizer lines are translated and device names preserved", new { english });
            bool restarted = engine.ApplyEqualizer(bands);
            Check(!restarted && ReferenceEquals(engine.Equalizer.Profile, bands) && !engine.EqualizerInPath && !engine.DeviceStarted, "Applying a profile while stopped stores it without opening a device");
        }
        // 12. Settings section: live preview, save and cancel.
        {
            Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Themes.Load();
            var window = new MainWindow { Opacity = 0, ShowInTaskbar = false };
            try
            {
                window.Show();
                for (int i = 0; i < 400 && !Field<bool>(window, "libraryReady"); i++)
                    await Task.Delay(10);
                var audio = Field<AudioEngine>(window, "audio");
                var owner = new Window();
                SettingsSection Build() => (SettingsSection)typeof(MainWindow).GetMethod("BuildEqualizerSettings", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [owner])!;
                var section = Build();
                var nodes = Nodes(section.View).ToList();
                var enable = nodes.OfType<CheckBox>().First();
                var buttons = nodes.OfType<Button>().ToList();
                var add = buttons.First(b => Equals(b.Content, "Bant ekle"));
                enable.IsChecked = true;
                add.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                var gain = Nodes(section.View).OfType<TextBox>().First(t => System.Windows.Automation.AutomationProperties.GetName(t) == "Kazanç (dB)");
                gain.Text = "4";
                await Task.Delay(400);
                var live = audio.Equalizer.Profile;
                Check(live.Enabled && live.Bands.Count == 1 && live.Bands[0].GainDb == 4 && live.ChangesSamples, "Edits apply live to the engine while the settings window is open");
                gain.Text = "abc";
                Check(!section.IsValid(), "Invalid numbers block saving with a message");
                gain.Text = "4";
                section.Cancel();
                Check(!audio.Equalizer.Profile.Enabled, "Cancel restores the saved, disabled equalizer");
                section = Build();
                nodes = Nodes(section.View).ToList();
                nodes.OfType<CheckBox>().First().IsChecked = true;
                nodes.OfType<Button>().First(b => Equals(b.Content, "Bant ekle")).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Nodes(section.View).OfType<TextBox>().First(t => System.Windows.Automation.AutomationProperties.GetName(t) == "Kazanç (dB)").Text = "-3,5";
                Check(section.IsValid(), "Turkish decimal comma is accepted");
                section.Save();
                var stored = EqualizerPreferences.Load(Path.Combine(Paths.Data, "equalizer.json"));
                Check(stored.Enabled && stored.Bands.Single().GainDb == -3.5 && audio.Equalizer.Profile.Bands.Single().GainDb == -3.5, "Save persists the equalizer and applies it");
                Check(!audio.DeviceStarted, "Equalizer tests never open audio output");
                // Snapshot of the settings section with a typical headphone profile.
                var sample = ParametricEqualizerFile.Parse("Preamp: -5.8 dB\nFilter 1: ON LSC Fc 105 Hz Gain 5.5 dB Q 0.70\nFilter 2: ON PK Fc 180 Hz Gain -3.2 dB Q 0.81\nFilter 3: ON PK Fc 1450 Hz Gain 2.1 dB Q 1.60\nFilter 4: ON PK Fc 3100 Hz Gain -4.4 dB Q 2.40\nFilter 5: ON HSC Fc 10000 Hz Gain -2.0 dB Q 0.70", "Örnek kulaklık").Preset;
                typeof(MainWindow).GetField("equalizerPreferences", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, new EqualizerPreferences { Enabled = true, PreampDb = sample.PreampDb, Bands = sample.Bands, PresetName = sample.Name, Presets = [sample] });
                var host = new Window { Width = 780, Height = 1180, Content = Build().View, ShowInTaskbar = false, Opacity = 0, WindowStyle = WindowStyle.None };
                host.SetResourceReference(Window.BackgroundProperty, "Canvas");
                host.Show();
                await Task.Delay(300);
                host.UpdateLayout();
                var view = (FrameworkElement)host.Content;
                var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)view.ActualWidth, (int)view.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                var back = new System.Windows.Media.DrawingVisual();
                using (var dc = back.RenderOpen())
                { dc.DrawRectangle((System.Windows.Media.Brush)Application.Current.Resources["Canvas"], null, new Rect(0, 0, view.ActualWidth, view.ActualHeight)); }
                bitmap.Render(back);
                bitmap.Render(view);
                var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
                png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
                using (var file = File.Create(Path.Combine(directory, "equalizer-settings.png")))
                    png.Save(file);
                host.Close();
                owner.Close();
            }
            finally { window.Close(); }
        }
        await File.WriteAllTextAsync(Path.Combine(directory, "equalizer-results.json"), JsonSerializer.Serialize(new { version = AppBrand.Version, passed = allPassed, results }, new JsonSerializerOptions { WriteIndented = true }));
        if (!allPassed)
            throw new Exception("Equalizer tests failed; see equalizer-results.json");
    }
}
