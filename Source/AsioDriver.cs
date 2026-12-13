using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Faemyr;
// ASIO sample types (asio.h). MSB types are big-endian. The Int32LSBnn types
// carry an nn-bit value right-aligned and sign-extended in a 32-bit container.
public enum AsioSampleKind
{
    Int16MSB = 0, Int24MSB = 1, Int32MSB = 2, Float32MSB = 3, Float64MSB = 4, Int32MSB16 = 8, Int32MSB18 = 9, Int32MSB20 = 10, Int32MSB24 = 11,
    Int16LSB = 16, Int24LSB = 17, Int32LSB = 18, Float32LSB = 19, Float64LSB = 20, Int32LSB16 = 24, Int32LSB18 = 25, Int32LSB20 = 26, Int32LSB24 = 27,
    DsdInt8LSB1 = 32, DsdInt8MSB1 = 33, DsdInt8NER8 = 40
}
public sealed record AsioDriverInfo(string Name, Guid Clsid)
{
    public string Id => AsioDrivers.Prefix + Clsid.ToString("D");
    public string DisplayName => "ASIO · " + Name;
}
public sealed record AsioChannel(int Index, string Name, AsioSampleKind Kind);
public sealed record AsioBufferSizes(int Minimum, int Maximum, int Preferred, int Granularity);
// What the output needs from a driver. ComAsioDriver talks to a real driver;
// offline tests substitute a synthetic one, so the render path is verified
// without loading a driver or opening a device.
public interface IAsioDriver : IDisposable
{
    string Name { get; }
    (int Inputs, int Outputs) Channels();
    AsioChannel OutputChannel(int index);
    AsioBufferSizes BufferSizes();
    bool CanSampleRate(double rate);
    double SampleRate { get; }
    void SetSampleRate(double rate);
    // DSD I/O format (ASIO 2.2 kAsioSetIoFormat). False when the driver does
    // not offer it; the driver then stays in PCM mode.
    bool CanDsd();
    bool SetDsd(bool dsd);
    void CreateBuffers(int[] outputChannels, int frames, IAsioHost host);
    IntPtr Buffer(int channel, int half);
    void Start();
    void Stop();
    void DisposeBuffers();
    void OutputReady();
}
// The callbacks a driver delivers. Buffer switches arrive on the driver's own
// thread and must return quickly; other messages may arrive on any thread.
public interface IAsioHost
{
    void BufferSwitch(int half);
    void SampleRateChanged(double rate);
    void ResetRequested();
}
public static class AsioDrivers
{
    public const string Prefix = "asio:";
    public static bool IsAsio(string? deviceId) => deviceId?.StartsWith(Prefix, StringComparison.Ordinal) == true;
    // Tests replace these to list and load synthetic drivers.
    internal static Func<IReadOnlyList<AsioDriverInfo>> List = Registered;
    internal static Func<AsioDriverInfo, IntPtr, IAsioDriver> Load = (info, window) => ComAsioDriver.Create(info, window);
    public static IntPtr Window { get; set; }
    public static IReadOnlyList<AsioDriverInfo> Installed() { try { return List(); } catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return []; } }
    public static AsioDriverInfo? Find(string? deviceId)
    {
        if (!IsAsio(deviceId) || !Guid.TryParse(deviceId![Prefix.Length..], out var clsid))
            return null;
        return Installed().FirstOrDefault(d => d.Clsid == clsid);
    }
    // HKLM\SOFTWARE\ASIO\<name> with a CLSID value, the registry layout every
    // ASIO driver installer writes (64-bit view for this 64-bit application).
    static IReadOnlyList<AsioDriverInfo> Registered()
    {
        var result = new List<AsioDriverInfo>();
        using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64).OpenSubKey(@"SOFTWARE\ASIO");
        if (root == null)
            return result;
        foreach (string key in root.GetSubKeyNames())
        {
            using var driver = root.OpenSubKey(key);
            if (driver?.GetValue("CLSID") is not string text || !Guid.TryParse(text, out var clsid))
                continue;
            string name = driver.GetValue("Description") as string is { Length: > 0 } description ? description : key;
            if (result.All(d => d.Clsid != clsid))
                result.Add(new(name, clsid));
        }
        return result;
    }
}
public sealed class AsioException(string message, int code = 0) : Exception(message) { public int Code => code; }
// Direct calls through the IASIO vtable. The callback table lives in unmanaged
// memory for the process lifetime: drivers may keep the pointer they are given
// in createBuffers, so it must never move or be freed while a driver is loaded.
internal sealed unsafe class ComAsioDriver : IAsioDriver
{
    const int ASE_OK = 0, ASE_SUCCESS = 0x3f4847a0;
    const int kAsioSelectorSupported = 1, kAsioEngineVersion = 2, kAsioResetRequest = 3, kAsioBufferSizeChange = 4, kAsioResyncRequest = 5, kAsioLatenciesChanged = 6, kAsioSupportsTimeInfo = 7, kAsioSupportsTimeCode = 8;
    const int kAsioCanDoIoFormat = 0x23112004, kAsioSetIoFormat = 0x23111961;
    const int kASIOPCMFormat = 0, kASIODSDFormat = 1;
    [StructLayout(LayoutKind.Sequential, Pack = 4)] struct BufferInfo { public int IsInput; public int Channel; public IntPtr Buffer0; public IntPtr Buffer1; }
    [StructLayout(LayoutKind.Sequential, Pack = 4)] struct ChannelInfo { public int Channel; public int IsInput; public int IsActive; public int Group; public int Type; public fixed byte Name[32]; }
    [DllImport("ole32.dll")] static extern int CoCreateInstance(in Guid clsid, IntPtr outer, uint context, in Guid iid, out IntPtr instance);
    static readonly IntPtr callbacks = CreateCallbacks();
    static volatile IAsioHost? host;
    IntPtr instance; BufferInfo[] buffers = []; bool buffersCreated;
    public string Name { get; }
    ComAsioDriver(IntPtr instance, string name) { this.instance = instance; Name = name; }
    void** Table => *(void***)instance;
    public static ComAsioDriver Create(AsioDriverInfo info, IntPtr window)
    {
        // ASIO drivers are in-process COM objects whose interface id is their CLSID.
        int hr = CoCreateInstance(info.Clsid, IntPtr.Zero, 1, info.Clsid, out var pointer);
        if (hr != 0 || pointer == IntPtr.Zero)
            throw new AsioException($"ASIO sürücüsü yüklenemedi: {info.Name} (0x{hr:X8}).", hr);
        var driver = new ComAsioDriver(pointer, info.Name);
        try
        {
            if (((delegate* unmanaged<IntPtr, IntPtr, int>)driver.Table[3])(pointer, window) == 0)
                throw new AsioException($"ASIO sürücüsü başlatılamadı: {info.Name}. {driver.ErrorMessage()}".Trim());
        }
        catch { driver.Dispose(); throw; }
        return driver;
    }
    string ErrorMessage() { byte* text = stackalloc byte[128]; new Span<byte>(text, 128).Clear(); ((delegate* unmanaged<IntPtr, byte*, void>)Table[6])(instance, text); return Text(text, 124); }
    static string Text(byte* text, int max) { int n = 0; while (n < max && text[n] != 0) n++; return System.Text.Encoding.Latin1.GetString(text, n); }
    void Check(int error, string action) { if (error != ASE_OK && error != ASE_SUCCESS) throw new AsioException($"ASIO {action} başarısız ({error}). {ErrorMessage()}".Trim(), error); }
    public (int Inputs, int Outputs) Channels() { int inputs, outputs; Check(((delegate* unmanaged<IntPtr, int*, int*, int>)Table[9])(instance, &inputs, &outputs), "getChannels"); return (inputs, outputs); }
    public AsioBufferSizes BufferSizes() { int min, max, preferred, granularity; Check(((delegate* unmanaged<IntPtr, int*, int*, int*, int*, int>)Table[11])(instance, &min, &max, &preferred, &granularity), "getBufferSize"); return new(min, max, preferred, granularity); }
    public bool CanSampleRate(double rate) => ((delegate* unmanaged<IntPtr, double, int>)Table[12])(instance, rate) == ASE_OK;
    public double SampleRate { get { double rate; Check(((delegate* unmanaged<IntPtr, double*, int>)Table[13])(instance, &rate), "getSampleRate"); return rate; } }
    public void SetSampleRate(double rate) => Check(((delegate* unmanaged<IntPtr, double, int>)Table[14])(instance, rate), "setSampleRate");
    public AsioChannel OutputChannel(int index)
    {
        ChannelInfo info = default;
        info.Channel = index;
        info.IsInput = 0;
        Check(((delegate* unmanaged<IntPtr, ChannelInfo*, int>)Table[18])(instance, &info), "getChannelInfo");
        return new(index, Text(info.Name, 32), (AsioSampleKind)info.Type);
    }
    int Future(int selector, void* argument) => ((delegate* unmanaged<IntPtr, int, void*, int>)Table[22])(instance, selector, argument);
    public bool CanDsd()
    {
        byte* format = stackalloc byte[512];
        new Span<byte>(format, 512).Clear();
        *(int*)format = kASIODSDFormat;
        return Future(kAsioCanDoIoFormat, format) == ASE_SUCCESS;
    }
    public bool SetDsd(bool dsd)
    {
        byte* format = stackalloc byte[512];
        new Span<byte>(format, 512).Clear();
        *(int*)format = dsd ? kASIODSDFormat : kASIOPCMFormat;
        int result = Future(kAsioSetIoFormat, format);
        // A PCM-only driver answers "not present" to the PCM request too; it is
        // already in PCM mode, which is what was asked for.
        return result == ASE_SUCCESS || !dsd;
    }
    public void CreateBuffers(int[] outputChannels, int frames, IAsioHost target)
    {
        if (buffersCreated)
            throw new InvalidOperationException("ASIO tamponları zaten oluşturuldu.");
        buffers = outputChannels.Select(c => new BufferInfo { IsInput = 0, Channel = c }).ToArray();
        host = target;
        fixed (BufferInfo* infos = buffers)
            Check(((delegate* unmanaged<IntPtr, BufferInfo*, int, int, IntPtr, int>)Table[19])(instance, infos, buffers.Length, frames, callbacks), "createBuffers");
        buffersCreated = true;
    }
    public IntPtr Buffer(int channel, int half) => half == 0 ? buffers[channel].Buffer0 : buffers[channel].Buffer1;
    public void Start() => Check(((delegate* unmanaged<IntPtr, int>)Table[7])(instance), "start");
    public void Stop() => Check(((delegate* unmanaged<IntPtr, int>)Table[8])(instance), "stop");
    public void DisposeBuffers() { if (!buffersCreated) return; buffersCreated = false; try { Check(((delegate* unmanaged<IntPtr, int>)Table[20])(instance), "disposeBuffers"); } finally { host = null; } }
    public void OutputReady() => ((delegate* unmanaged<IntPtr, int>)Table[23])(instance);
    public void Dispose()
    {
        if (instance == IntPtr.Zero)
            return;
        try
        { DisposeBuffers(); }
        catch (AsioException) { }
        ((delegate* unmanaged<IntPtr, uint>)Table[2])(instance);
        instance = IntPtr.Zero;
        host = null;
    }
    static IntPtr CreateCallbacks()
    {
        var table = (IntPtr*)NativeMemory.AllocZeroed(4, (nuint)sizeof(IntPtr));
        table[0] = (IntPtr)(delegate* unmanaged<int, int, void>)&OnBufferSwitch;
        table[1] = (IntPtr)(delegate* unmanaged<double, void>)&OnSampleRateChanged;
        table[2] = (IntPtr)(delegate* unmanaged<int, int, IntPtr, IntPtr, int>)&OnMessage;
        table[3] = (IntPtr)(delegate* unmanaged<IntPtr, int, int, IntPtr>)&OnBufferSwitchTimeInfo;
        return (IntPtr)table;
    }
    [UnmanagedCallersOnly] static void OnBufferSwitch(int half, int direct) { try { host?.BufferSwitch(half); } catch (Exception ex) { ErrorLog.Write("ASIO bufferSwitch", ex); } }
    [UnmanagedCallersOnly] static IntPtr OnBufferSwitchTimeInfo(IntPtr time, int half, int direct) { try { host?.BufferSwitch(half); } catch (Exception ex) { ErrorLog.Write("ASIO bufferSwitch", ex); } return time; }
    [UnmanagedCallersOnly] static void OnSampleRateChanged(double rate) { try { host?.SampleRateChanged(rate); } catch (Exception ex) { ErrorLog.Write("ASIO sampleRateDidChange", ex); } }
    [UnmanagedCallersOnly]
    static int OnMessage(int selector, int value, IntPtr message, IntPtr option)
    {
        try
        {
            switch (selector)
            {
                case kAsioSelectorSupported:
                    return value is kAsioResetRequest or kAsioEngineVersion or kAsioResyncRequest or kAsioLatenciesChanged or kAsioSupportsTimeInfo ? 1 : 0;
                case kAsioEngineVersion:
                    return 2;
                case kAsioResetRequest:
                    host?.ResetRequested();
                    return 1;
                case kAsioResyncRequest:
                case kAsioLatenciesChanged:
                    return 1;
                // Time info is not used: the plain bufferSwitch callback is enough.
                case kAsioSupportsTimeInfo:
                case kAsioSupportsTimeCode:
                case kAsioBufferSizeChange:
                    return 0;
            }
        }
        catch (Exception ex) { ErrorLog.Write("ASIO message", ex); }
        return 0;
    }
}
