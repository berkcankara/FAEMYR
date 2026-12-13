using System.IO;
using NAudio.Wave;

namespace Faemyr;
// ASIO output path. The driver owns the device while it is loaded, like
// WASAPI Exclusive; there is no Windows mixer and no shared fallback. PCM is
// sent in the driver's own sample format: widened exactly where possible,
// never silently shortened. DSD goes out natively when the driver accepts the
// ASIO DSD format, or as DoP inside 24/32-bit PCM when that is enabled.
public sealed partial class AudioEngine
{
    public AsioSampleKind? AsioOutputKind => (output as AsioOutput)?.SampleKind;
    public int AsioUnderflows => (output as AsioOutput)?.Underflows ?? 0;
    public bool IsNativeDsd => nativeActive && output != null;
    bool nativeActive;
    void StartAsio(string path, string deviceId, GainDecision gain, bool dop, bool native, AudioPreferences? preferences, TimeSpan? startPosition, Func<WaveStream>? factory, PlaybackPlan? plan, bool startPaused)
    {
        Stop();
        seekBase = TimeSpan.Zero;
        seekClock = 0;
        string stage = "ASIO sürücüsünü bulma", name = deviceId;
        AsioOutput? asio = null;
        bool requestedDop = dop;
        try
        {
            var info = AsioDrivers.Find(deviceId) ?? throw new InvalidOperationException("Seçili ASIO sürücüsü bu bilgisayarda kayıtlı değil. Ayarlar → Ses bölümünden başka bir çıkış seç.");
            name = info.DisplayName;
            if (native)
                preferences!.RequireNativeDsd(deviceId);
            else if (dop)
                preferences!.RequireDop(deviceId);
            if ((dop || native) && (muted || volume < 1))
                throw new InvalidOperationException("DSD verisine dijital ses seviyesi uygulanamaz. DSD oynatmadan önce Faemyr sesini %100 ve sesli duruma getir; dinleme seviyesini DAC üzerinden ayarla.");
            stage = "ASIO sürücüsünü açma";
            asio = AsioOutput.Open(info);
            bool dsdNative = false;
            string fallback = "";
            if (native)
            {
                var dsd = DsdContainer.Read(path);
                if (asio.EnterDsd(dsd.Rate))
                    dsdNative = true;
                else if (preferences!.DopAllowed(deviceId))
                { dop = true; fallback = "\nSürücü bu DSD oranını native kabul etmedi; DoP kullanılıyor"; }
                else
                    throw new InvalidOperationException($"{info.Name} sürücüsü DSD{dsd.Rate / 44100} ({dsd.Rate / 1000000.0:0.####} MHz) verisini native olarak kabul etmedi. DAC'ın DoP destekliyorsa bu sürücü için DoP'yi de açabilirsin.");
            }
            if (!dsdNative)
                asio.EnterPcm();
            stage = "Ses dosyasını açma";
            reader = factory?.Invoke() ?? (dsdNative ? new DsdNativeStream(path) : dop ? new DopWaveStream(path) : new WaveFileReader(path));
            sequence = reader as PcmSequenceStream;
            request = new(path, deviceId, true, gain, requestedDop, preferences?.Copy(), plan, native);
            dopActive = dop || dsdNative;
            nativeActive = dsdNative;
            activeDeviceName = name;
            ActiveDeviceId = deviceId;
            stage = "ASIO kanallarını okuma";
            int channels = reader.WaveFormat.Channels, outputs = asio.Channels().Outputs;
            if (outputs < channels)
                throw new InvalidOperationException($"ASIO sürücüsünde {outputs} çıkış kanalı var; kaynak {channels} kanal.");
            // A mono source plays on the first two outputs, sample for sample.
            int used = channels == 1 && outputs >= 2 ? 2 : channels;
            int[] outs = Enumerable.Range(0, used).ToArray(), from = outs.Select(o => channels == 1 ? 0 : o).ToArray();
            var kinds = outs.Select(o => asio.OutputChannel(o).Kind).Distinct().ToArray();
            if (kinds.Length != 1)
                throw new InvalidOperationException("ASIO çıkış kanalları farklı örnek biçimleri bildiriyor; bu düzen desteklenmiyor.");
            var kind = kinds[0];
            var original = OriginalSource(reader);
            IWaveProvider payload = original;
            bool resampled = false, equalize = false;
            AsioFidelity fidelity;
            int outputRate;
            if (dsdNative)
            {
                if (!AsioSamples.IsDsd(kind) || kind == AsioSampleKind.DsdInt8NER8)
                    throw new InvalidOperationException("ASIO sürücüsü DSD kipinde desteklenmeyen bir örnek biçimi bildirdi: " + AsioSamples.Name(kind));
                fidelity = new(true, true, "DSD bitleri değiştirilmeden aktarılır");
                outputRate = ((DsdNativeStream)reader).Info.Rate;
            }
            else
            {
                stage = "ASIO örnekleme oranını seçme";
                int sourceRate = original.WaveFormat.SampleRate;
                if (dop)
                {
                    if (AsioSamples.IsFloat(kind) || AsioSamples.ValidBits(kind) < 24)
                        throw new InvalidOperationException($"DoP için ASIO sürücüsünün 24 veya 32 bit tamsayı örnek kabul etmesi gerekir; sürücü {AsioSamples.Name(kind)} istiyor.");
                    if (!asio.CanSampleRate(sourceRate))
                        throw new InvalidOperationException($"ASIO sürücüsü DoP taşıyıcı oranını ({sourceRate / 1000d:0.###} kHz) kabul etmedi.");
                    outputRate = sourceRate;
                }
                else
                {
                    outputRate = AsioSamples.ChooseRate(sourceRate, r => asio.CanSampleRate((int)r));
                    if (outputRate == 0)
                        throw new InvalidOperationException("ASIO sürücüsü hiçbir standart örnekleme oranını kabul etmedi.");
                    resampled = outputRate != sourceRate;
                    int bits = AsioSamples.ProcessingBits(kind);
                    if (gain.ChangesSamples)
                        payload = new GainSource(original, gain.Multiplier, bits);
                    equalize = Equalizer.Profile.ChangesSamplesFor(payload.WaveFormat.Channels);
                    if (equalize)
                    { var current = payload.WaveFormat.AsStandardWaveFormat(); if (!(current.Encoding == WaveFormatEncoding.Pcm && current.BitsPerSample == bits)) payload = new GainSource(payload, 1, bits); }
                    if (resampled)
                    { sharedResampler = CompatibilitySource(payload, WaveFormat.CreateIeeeFloatWaveFormat(outputRate, payload.WaveFormat.Channels)); payload = sharedResampler; }
                }
                fidelity = AsioSamples.Fidelity(payload.WaveFormat, kind, gain.ChangesSamples || equalize || resampled);
                if (!fidelity.Allowed)
                    throw new InvalidOperationException(fidelity.Note + ". WASAPI çıkışını seçebilirsin.");
                asio.SetRate(outputRate);
            }
            if (!dopActive && sequence == null)
            { volumeSource = new VolumeSource(payload, muted ? 0 : volume); payload = volumeSource; }
            if (startPosition is { } position)
            { reader.CurrentTime = TimeSpan.FromSeconds(Math.Clamp(position.TotalSeconds, 0, Math.Max(0, reader.TotalTime.TotalSeconds - .05))); seekBase = reader.CurrentTime; }
            IWaveProvider source = payload;
            if (sequence == null)
            {
                source = scopeSource = new ScopeSource(payload, reader, !dopActive);
                if (equalize)
                    source = equalizerSource = EqualizerSource.Preserving(source, Equalizer);
            }
            else
            {
                var buffer = new BufferedAudioSource(source, sequence.Abort);
                buffered = buffer;
                IWaveProvider tail = buffer;
                if (equalize)
                    tail = equalizerSource = EqualizerSource.Preserving(buffer, Equalizer);
                volumeSource = new VolumeSource(tail, muted ? 0 : volume);
                tail = volumeSource;
                source = scopeSource = new ScopeSource(tail);
            }
            string mono = channels == 1 && used == 2 ? " · mono kaynak iki kanala aynen kopyalanır" : "";
            streamingTransport = $"ASIO · {outputRate / 1000d:0.###} kHz · {AsioSamples.Name(kind)} · " + (resampled ? "yeniden örnekleme açık · bit-perfect değil" : fidelity.Note) + mono;
            var f = reader.WaveFormat;
            Signal = dsdNative && reader is DsdNativeStream n ? $"DSD: {n.Info.Rate / 1000000.0:0.####} MHz / {n.Info.Channels} kanal → {name}\nASIO Native DSD · {AsioSamples.Name(kind)} · DSD bitleri değiştirilmeden aktarılır{mono}\nPCM dönüşümü / ReplayGain / ses seviyesi yok · görselleştirme kapalı\nSürücünün DSD çıkışı ayrıca doğrulanmalıdır."
             : dop && reader is DopWaveStream d ? $"DSD: {d.Info.Rate / 1000000.0:0.####} MHz / {d.Info.Channels} kanal → {name}\nDoP 1.1 · {f.SampleRate / 1000.0:0.###} kHz / 24 bit taşıyıcı · ASIO · {AsioSamples.Name(kind)}{mono}\nDSD bitleri korunur · PCM dönüşümü / ReplayGain yok · görselleştirme kapalı\nDAC üzerindeki DoP çözümü ayrıca doğrulanmalıdır.{fallback}"
             : $"Kaynak: {f.BitsPerSample} bit / {f.SampleRate / 1000.0:0.###} kHz / {f.Channels} kanal → {name}\n{streamingTransport}\n{gain.Description}" + (fidelity.Exact && !resampled && !gain.ChangesSamples && !equalize ? "\nDAC çıkışında bit-perfect ölçümü yapılmadı." : "");
            if (startPaused)
            { asio.Dispose(); asio = null; ReleasePausedOutput(); return; }
            stage = "ASIO çıkışını hazırlama";
            asio.Init(source, kind, outs, from);
            output = asio;
            asio.PlaybackStopped += OnStopped;
            ownsExclusive = true;
            stage = "Oynatmayı başlatma";
            asio.Play();
        }
        catch (Exception ex)
        {
            string format = reader?.WaveFormat.ToString() ?? "bilinmiyor";
            LogFailure(stage, ex, format, name);
            if (!ReferenceEquals(output, asio))
                try
                { asio?.Dispose(); }
                catch (Exception release) { LogFailure("ASIO sürücüsünü bırakma", release, "", name); }
            Stop();
            if (ex is AsioException or System.Runtime.InteropServices.COMException)
                throw new InvalidOperationException($"ASIO çıkışı açılamadı ({stage}).\nSürücü: {name}\n{ex.Message}\nTeknik ayrıntı data/playback-errors.log dosyasına kaydedildi.", ex);
            throw;
        }
    }
}
