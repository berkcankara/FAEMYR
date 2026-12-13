using System.Buffers.Binary;
using System.IO;
using NAudio.Wave;
namespace Faemyr;

public sealed record PlaybackEntry(Track Track, int QueueIndex, GainDecision Gain, PlaybackOrderState Order, TimeSpan Start) { public Guid Id { get; init; } = Guid.NewGuid(); }
public sealed class PlaybackPlan
{
    readonly Track[] tracks; readonly PlaybackOrder order; readonly Func<Track, GainDecision> gain; int index; readonly bool gapless;
    // Seconds of overlap at automatic track changes; 0 joins tracks without one.
    public int CrossfadeSeconds { get; }
    public PlaybackPlan(IEnumerable<Track> tracks, int index, PlaybackOrder order, Func<Track, GainDecision> gain, bool gapless = true, int crossfadeSeconds = 0) { this.tracks = tracks.ToArray(); this.index = index; this.order = order.Clone(); this.gain = gain; this.gapless = gapless; CrossfadeSeconds = Math.Clamp(crossfadeSeconds, 0, PlaybackPreferences.MaxCrossfadeSeconds); }
    public GainDecision GainFor(Track track) => gain(track);
    public PlaybackEntry? Next()
    {
        if (!gapless)
            return null;
        index = order.Next(tracks.Length, index, true);
        if (index < 0)
            return null;
        var track = tracks[index];
        return new(track, index, gain(track), order.Capture(), TimeSpan.Zero);
    }
    public PlaybackPlan Rebase(PlaybackEntry current) => new(tracks, current.QueueIndex, From(current.Order), gain, gapless, CrossfadeSeconds);
    static PlaybackOrder From(PlaybackOrderState state) { var o = new PlaybackOrder(); o.Restore(state); return o; }
}
// Holds back the last `reserve` bytes of a source, so its real end is known
// before those bytes are played. What is held when the source ends is the
// tail a crossfade mixes. Reads come from the read-ahead producer thread.
public sealed class TailReserve : IWaveProvider
{
    readonly IWaveProvider source; readonly int reserve, align; byte[] ring; int head, used; bool ended;
    public WaveFormat WaveFormat => source.WaveFormat;
    public bool Ended => ended;
    public TailReserve(IWaveProvider source, int reserve) { this.source = source; align = source.WaveFormat.BlockAlign; this.reserve = Math.Max(0, reserve - reserve % align); ring = new byte[this.reserve + align * 4096]; }
    // Reads ahead until `target` bytes are held or the source ends.
    public void Fill(int target)
    {
        target = Math.Max(target, 0);
        if (ring.Length < target)
            Grow(target - target % align + align);
        while (!ended && used < target)
        {
            // Free space after the held bytes: to the end of the array, or up to
            // the head once the held bytes wrap around.
            int tail = (head + used) % ring.Length, contiguous = tail >= head ? ring.Length - tail : head - tail;
            int space = Math.Min(target - used, contiguous);
            space -= space % align;
            if (space <= 0)
                break;
            int n = source.Read(ring, tail, space);
            if (n % align != 0)
                throw new InvalidDataException("Crossfade kaynağı eksik örnek döndürdü.");
            if (n == 0)
            { ended = true; break; }
            used += n;
        }
    }
    void Grow(int capacity) { var bigger = new byte[capacity]; Copy(bigger, 0, used); ring = bigger; head = 0; }
    void Copy(byte[] destination, int offset, int count) { int first = Math.Min(count, ring.Length - head); Buffer.BlockCopy(ring, head, destination, offset, first); Buffer.BlockCopy(ring, 0, destination, offset + first, count - first); }
    public int Read(byte[] buffer, int offset, int count)
    {
        count -= count % align;
        if (count <= 0)
            return 0;
        Fill(reserve + count);
        int give = Math.Min(count, Math.Max(0, used - reserve));
        if (give <= 0)
            return 0;
        Copy(buffer, offset, give);
        head = (head + give) % ring.Length;
        used -= give;
        return give;
    }
    // Once the source has ended and Read returns 0, the held bytes are the tail.
    public byte[] TakeTail() { if (!ended) throw new InvalidOperationException("Parça henüz bitmedi."); var tail = new byte[used]; Copy(tail, 0, used); head = used = 0; return tail; }
}
public static class Crossfade
{
    // Equal-gain curve: the two gains always add up to one, so the mix never
    // exceeds the louder input and needs no limiter.
    public static double FadeIn(int frame, int frames) { double s = Math.Sin((frame + .5) / frames * Math.PI / 2); return s * s; }
    // Tracks of one album that follow each other stay gapless; very short
    // tracks are joined rather than faded into.
    public static bool Applies(Track outgoing, Track incoming, int seconds) => seconds > 0 && outgoing.AlbumKey != incoming.AlbumKey && outgoing.Seconds >= 2 * seconds + 1 && incoming.Seconds >= 2 * seconds + 1;
    public static void Mix(byte[] outgoing, byte[] incoming, int incomingLength, WaveFormat format, byte[] destination)
    {
        bool floating = format.Encoding == WaveFormatEncoding.IeeeFloat;
        int bytes = format.BitsPerSample / 8, frames = outgoing.Length / format.BlockAlign;
        for (int frame = 0; frame < frames; frame++)
        {
            double fadeIn = FadeIn(frame, frames), fadeOut = 1 - fadeIn;
            for (int channel = 0; channel < format.Channels; channel++)
            {
                int at = frame * format.BlockAlign + channel * bytes;
                double a = Read(outgoing.AsSpan(at, bytes), floating), b = at + bytes <= incomingLength ? Read(incoming.AsSpan(at, bytes), floating) : 0;
                Write(destination.AsSpan(at, bytes), a * fadeOut + b * fadeIn, floating);
            }
        }
    }
    // Integer samples are kept as integers (not scaled) so unchanged values
    // round-trip exactly.
    static double Read(ReadOnlySpan<byte> b, bool floating) => floating ? b.Length == 4 ? BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(b)) : BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64LittleEndian(b)) : b.Length switch { 1 => b[0] - 128, 2 => BinaryPrimitives.ReadInt16LittleEndian(b), 3 => (b[0] | b[1] << 8 | b[2] << 16) << 8 >> 8, _ => BinaryPrimitives.ReadInt32LittleEndian(b) };
    static void Write(Span<byte> b, double value, bool floating)
    {
        if (floating)
        { if (b.Length == 4) BinaryPrimitives.WriteInt32LittleEndian(b, BitConverter.SingleToInt32Bits((float)value)); else BinaryPrimitives.WriteInt64LittleEndian(b, BitConverter.DoubleToInt64Bits(value)); return; }
        double max = Math.Pow(2, b.Length * 8 - 1);
        long n = (long)Math.Clamp(Math.Round(value, MidpointRounding.ToEven), -max, max - 1);
        if (b.Length == 1)
            b[0] = (byte)(n + 128);
        else
            for (int i = 0; i < b.Length; i++)
                b[i] = (byte)(n >> (i * 8));
    }
}
public sealed class PcmSequenceStream : WaveStream, IAbortableAudio
{
    sealed class Clip(PlaybackEntry entry, int gainBits) : IDisposable
    {
        public readonly PlaybackEntry Entry = entry; public readonly DecoderWaveStream Stream = new(entry.Track, entry.Start);
        public IWaveProvider Source = null!; public TailReserve? Tail;
        public void Initialize(bool warm = false, int reserve = 0)
        {
            Source = Entry.Gain.ChangesSamples ? new GainSource(Stream, Entry.Gain.Multiplier, gainBits) : Stream;
            if (warm)
            { byte[] first = new byte[Source.WaveFormat.BlockAlign * 2048]; int count = ExactWasapiOut.ValidateRead(Source, first, first.Length); if (count == 0) throw new InvalidDataException("Sıradaki ses kaydı boş."); Source = new PrefixSource(Source, first, count); }
            if (reserve > 0)
                Source = Tail = new TailReserve(Source, reserve);
        }
        public void Dispose() => Stream.Dispose();
    }
    public sealed record Boundary(long Frame, PlaybackEntry Entry);
    readonly PlaybackPlan plan; readonly int gainBits, reserve; readonly CancellationTokenSource cancel = new(); readonly object gate = new(); readonly List<Boundary> boundaries = [];
    sealed class PrefixSource(IWaveProvider source, byte[] first, int length) : IWaveProvider { int offset; public WaveFormat WaveFormat => source.WaveFormat; public int Read(byte[] bytes, int at, int count) { if (offset >= length) return source.Read(bytes, at, count); int n = Math.Min(count, length - offset); Array.Copy(first, offset, bytes, at, n); offset += n; return n; } }
    Clip? current; Task<Clip?>? next; long position, clipStart; volatile bool atEnd; readonly WaveFormat format; bool disposed, endAfterPending;
    byte[] pending = []; int pendingOffset;
    public bool AtEnd => atEnd; public IReadOnlyList<Boundary> Boundaries { get { lock (gate) return boundaries.ToArray(); } }
    // Seconds actually overlapped at automatic changes (0 when crossfade is off).
    public int CrossfadeSeconds => reserve > 0 ? plan.CrossfadeSeconds : 0;
    public int Crossfades { get; private set; }
    public override WaveFormat WaveFormat => format; public override long Length => atEnd ? position : long.MaxValue / WaveFormat.BlockAlign * WaveFormat.BlockAlign;
    public override long Position { get => position; set => throw new NotSupportedException("Akış konumu ses motorundan değiştirilir."); }
    public PcmSequenceStream(PlaybackEntry first, PlaybackPlan plan, int gainBits = 32)
    {
        this.plan = plan;
        this.gainBits = gainBits;
        var probe = DecoderWaveStream.Format(first.Track);
        // The overlap is held in memory for the playing and the prepared track;
        // keep it bounded for very high sample rates and channel counts.
        long wanted = (long)plan.CrossfadeSeconds * (first.Gain.ChangesSamples ? probe.SampleRate * probe.Channels * (gainBits / 8) : probe.AverageBytesPerSecond);
        reserve = (int)Math.Min(wanted, 16L * 1024 * 1024);
        current = new(first, gainBits);
        current.Initialize(false, reserve);
        format = current.Source.WaveFormat;
        reserve -= reserve % format.BlockAlign;
        boundaries.Add(new(0, first));
        ScheduleNext();
    }
    void ScheduleNext()
    {
        next = Task.Run(() =>
        {
            cancel.Token.ThrowIfCancellationRequested();
            var entry = plan.Next();
            if (entry == null || entry.Track.IsDsd || !File.Exists(entry.Track.AudioPath))
                return null;
            Clip? clip = null;
            try
            {
                clip = new(entry, gainBits);
                using var registration = cancel.Token.Register(clip.Stream.Abort);
                clip.Initialize(true, reserve);
                cancel.Token.ThrowIfCancellationRequested();
                if (!AudioFormats.SameSignalFormat(format, clip.Source.WaveFormat))
                { clip.Dispose(); return null; }
                // Decode the head a crossfade needs, plus the track's own reserve, here
                // rather than on the read-ahead thread at the change itself.
                clip.Tail?.Fill(2 * reserve);
                cancel.Token.ThrowIfCancellationRequested();
                return clip;
            }
            catch (OperationCanceledException) { clip?.Dispose(); throw; }
            catch { clip?.Dispose(); return null; }
        });
    }
    public (PlaybackEntry Entry, TimeSpan Position) Audible(double seconds)
    {
        long frame = Math.Max(0, (long)(seconds * format.SampleRate));
        lock (gate)
        { var boundary = boundaries.Last(b => b.Frame <= frame); return (boundary.Entry, TimeSpan.FromSeconds(Math.Clamp(boundary.Entry.Start.TotalSeconds + (frame - boundary.Frame) / (double)format.SampleRate, 0, boundary.Entry.Track.Seconds))); }
    }
    public override int Read(byte[] buffer, int offset, int count)
    {
        cancel.Token.ThrowIfCancellationRequested();
        if (atEnd)
            return 0;
        count -= count % format.BlockAlign;
        int used = 0;
        while (used < count)
        {
            cancel.Token.ThrowIfCancellationRequested();
            if (pendingOffset < pending.Length)
            { int take = Math.Min(count - used, pending.Length - pendingOffset); Buffer.BlockCopy(pending, pendingOffset, buffer, offset + used, take); pendingOffset += take; used += take; position += take; continue; }
            if (endAfterPending)
            { atEnd = true; break; }
            int n = current!.Source.Read(buffer, offset + used, count - used);
            if (n % format.BlockAlign != 0)
                throw new InvalidDataException("Gapless kaynağı eksik örnek döndürdü.");
            used += n;
            position += n;
            if (n > 0)
                continue;
            byte[] tail = current.Tail?.TakeTail() ?? [];
            if (position == clipStart && tail.Length == 0)
                throw new InvalidDataException("Ses kaydı örnek içermiyor.");
            var ready = next!.GetAwaiter().GetResult();
            cancel.Token.ThrowIfCancellationRequested();
            pending = tail;
            pendingOffset = 0;
            if (ready == null)
            { endAfterPending = true; continue; }
            long start = position + tail.Length;
            if (tail.Length > 0 && Crossfade.Applies(current.Entry.Track, ready.Entry.Track, plan.CrossfadeSeconds))
            {
                // The incoming track starts where the outgoing tail starts; both play
                // together over the tail's length.
                byte[] incoming = new byte[tail.Length];
                int got = 0;
                while (got < incoming.Length)
                { int m = ready.Source.Read(incoming, got, incoming.Length - got); if (m % format.BlockAlign != 0) throw new InvalidDataException("Crossfade kaynağı eksik örnek döndürdü."); if (m == 0) break; got += m; }
                pending = new byte[tail.Length];
                Crossfade.Mix(tail, incoming, got, format, pending);
                start = position;
                Crossfades++;
            }
            current.Dispose();
            current = ready;
            clipStart = start;
            lock (gate)
                boundaries.Add(new(start / format.BlockAlign, ready.Entry));
            ScheduleNext();
        }
        return used;
    }
    public void Abort() { cancel.Cancel(); current?.Stream.Abort(); var pending = next; if (pending?.IsCompletedSuccessfully == true) pending.Result?.Stream.Abort(); }
    protected override void Dispose(bool disposing)
    {
        if (disposing && !disposed)
        { disposed = true; Abort(); try { next?.Wait(5000); } catch (AggregateException) { } if (next?.IsCompletedSuccessfully == true) next.Result?.Dispose(); current?.Dispose(); cancel.Dispose(); }
        base.Dispose(disposing);
    }
}
