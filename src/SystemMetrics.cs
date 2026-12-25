using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DTNetworkMonitor;

internal sealed class SystemMetrics : IDisposable
{
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GlobalMemoryStatusEx(ref MemoryStatus s);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
    [StructLayout(LayoutKind.Sequential)] struct MemoryStatus { public uint Length, Load; public ulong TotalPhys, AvailPhys, TotalPage, AvailPage, TotalVirtual, AvailVirtual, AvailExtended; }

    private readonly object gate = new();
    private readonly CancellationTokenSource stop = new();
    private readonly DateTime started = DateTime.UtcNow;
    private double? cpu, gpu, gpuTemperature;
    private long cpuSamples, gpuSamples;
    private DateTime cpuTime, gpuTime, diskTime, gpuTemperatureTime;
    private Dictionary<string, double> diskRates = new(StringComparer.OrdinalIgnoreCase);
    private GpuReading[] gpuAdapters = [];
    private string? cpuName;
    private string[] gpuNames = [];
    private volatile bool resetGpu;
    private Process? nameProcess;
    private readonly bool enabled;

    public SystemMetrics(bool disabled)
    {
        enabled = !disabled;
        if (!enabled) return;
        _ = Task.Run(CpuLoop);
        _ = Task.Run(GpuTemperatureLoop);
        _ = Task.Run(() => CounterLoop(@"\GPU Engine(*)\Utilization Percentage", true));
        _ = Task.Run(() => CounterLoop(@"\LogicalDisk(*)\Disk Bytes/sec", false));
        _ = Task.Run(LoadNames);
    }

    private async Task GpuTemperatureLoop()
    {
        try {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
            while (!stop.IsCancellationRequested) {
                try {
                    // NVML is provided by NVIDIA's installed driver, not by the app.
                    if (NvidiaTemperature.TryRead(out double value))
                        lock (gate) { gpuTemperature = value; gpuTemperatureTime = DateTime.UtcNow; }
                } catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException) { }
                if (!await timer.WaitForNextTickAsync(stop.Token)) break;
            }
        } catch (OperationCanceledException) { }
    }

    private async Task CpuLoop()
    {
        bool havePrevious = GetSystemTimes(out long oldIdle, out long oldKernel, out long oldUser);
        try {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            while (await timer.WaitForNextTickAsync(stop.Token)) {
                if (!GetSystemTimes(out long idle, out long kernel, out long user)) { havePrevious = false; continue; }
                long total = (kernel - oldKernel) + (user - oldUser), idleDelta = idle - oldIdle;
                if (havePrevious && total > 0 && idleDelta >= 0 && idleDelta <= total) {
                    double value = Math.Clamp(100d * (total - idleDelta) / total, 0, 100);
                    lock (gate) { cpu = value; cpuTime = DateTime.UtcNow; cpuSamples++; }
                }
                oldIdle = idle; oldKernel = kernel; oldUser = user; havePrevious = true;
            }
        } catch (OperationCanceledException) { }
    }

    private async Task CounterLoop(string path, bool graphics)
    {
        PdhCounter? counter = null;
        GpuAdapter[] adapters = [];
        DateTime adapterRefresh = DateTime.MinValue;
        try {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            while (!stop.IsCancellationRequested) {
                if (graphics && resetGpu) { resetGpu = false; counter?.Dispose(); counter = null; }
                if (graphics && DateTime.UtcNow >= adapterRefresh) {
                    try { adapters = GpuAdapter.Enumerate(); } catch (Exception e) when (e is COMException or DllNotFoundException or EntryPointNotFoundException) { adapters = []; }
                    adapterRefresh = DateTime.UtcNow.AddSeconds(30);
                }
                if (counter is null) {
                    try { counter = new PdhCounter(path); }
                    catch (InvalidOperationException) { }
                }
                if (counter is not null && counter.TryCollect(out var values)) {
                    if (graphics) {
                        var engines = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                        foreach (var (name, value) in values) {
                            string key = Regex.Replace(name, @"^pid_\d+_", "", RegexOptions.IgnoreCase);
                            engines.TryGetValue(key, out double sum); engines[key] = sum + Math.Max(0, value);
                        }
                        var readings = adapters.Select(adapter => {
                            var matching = engines.Where(x => x.Key.StartsWith(adapter.Luid + "_", StringComparison.OrdinalIgnoreCase)).Select(x => x.Value).ToArray();
                            return new GpuReading(adapter.Name, adapter.Vendor, matching.Length == 0 ? null : Math.Clamp(matching.Max(), 0, 100));
                        }).ToArray();
                        var available = readings.Where(x => x.Usage.HasValue).Select(x => x.Usage!.Value).ToArray();
                        lock (gate) { gpuAdapters = readings; gpu = available.Length > 0 ? available.Max() : null; gpuTime = DateTime.UtcNow; if (available.Length > 0) gpuSamples++; }
                    } else {
                        var next = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                        foreach (var (name, value) in values) if (Regex.IsMatch(name, @"^[a-z]:$", RegexOptions.IgnoreCase)) next[name] = Math.Max(0, value) / 1048576d;
                        if (next.Count > 0) lock (gate) { diskRates = next; diskTime = DateTime.UtcNow; }
                    }
                }
                if (counter is { NeedsReset: true }) { counter.Dispose(); counter = null; }
                if (!await timer.WaitForNextTickAsync(stop.Token)) break;
            }
        } catch (OperationCanceledException) { } finally { counter?.Dispose(); }
    }

    private async Task LoadNames()
    {
        try {
            var info = new ProcessStartInfo("powershell.exe") { UseShellExecute=false, CreateNoWindow=true, RedirectStandardOutput=true, RedirectStandardError=true };
            foreach (var arg in new[]{"-NoProfile", "-NonInteractive", "-File", Path.Combine(AppContext.BaseDirectory, "counters.ps1")}) info.ArgumentList.Add(arg);
            using var p = Process.Start(info); if (p is null) return;
            lock (gate) nameProcess = p;
            var output = p.StandardOutput.ReadToEndAsync(stop.Token); var errors = p.StandardError.ReadToEndAsync(stop.Token);
            await p.WaitForExitAsync(stop.Token); string json = await output; await errors;
            using var doc = JsonDocument.Parse(json); var root = doc.RootElement;
            string? processor = root.TryGetProperty("cpuName", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
            var adapters = root.TryGetProperty("gpuNames", out var g) && g.ValueKind == JsonValueKind.Array ? g.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToArray() : [];
            lock (gate) { cpuName = processor; gpuNames = adapters; nameProcess = null; }
        } catch (Exception e) when (e is IOException or InvalidOperationException or System.ComponentModel.Win32Exception or JsonException or OperationCanceledException) { lock (gate) nameProcess = null; }
    }

    public object Read()
    {
        double? currentCpu, currentGpu, currentGpuTemperature; string? currentName; string[] currentGpus; GpuReading[] currentAdapters; Dictionary<string, double> rates; long cpus, gpus;
        lock (gate) {
            var now = DateTime.UtcNow;
            currentCpu = now - cpuTime < TimeSpan.FromSeconds(15) ? cpu : null;
            currentGpu = now - gpuTime < TimeSpan.FromSeconds(15) ? gpu : null;
            currentGpuTemperature = now - gpuTemperatureTime < TimeSpan.FromSeconds(15) ? gpuTemperature : null;
            rates = now - diskTime < TimeSpan.FromSeconds(15) ? new(diskRates, StringComparer.OrdinalIgnoreCase) : new(StringComparer.OrdinalIgnoreCase);
            currentName = cpuName; currentGpus = gpuNames;
            currentAdapters = now - gpuTime < TimeSpan.FromSeconds(15) ? gpuAdapters : [];
            cpus=cpuSamples; gpus=gpuSamples;
        }
        var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() }; bool ok = GlobalMemoryStatusEx(ref memory);
        var drives = new List<object>(); double sum = 0; bool present = false;
        foreach (var d in DriveInfo.GetDrives()) try {
            if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
            string name = d.Name[..2]; double? rate = rates.TryGetValue(name, out var value) ? value : null;
            if (rate.HasValue) { sum += rate.Value; present = true; }
            drives.Add(new { name, total = d.TotalSize, used = d.TotalSize - d.TotalFreeSpace, rate });
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        bool loading = enabled && currentCpu is null && currentGpu is null && DateTime.UtcNow - started < TimeSpan.FromSeconds(30);
        return new { cpu = currentCpu, gpu = currentGpu, gpuAdapters = currentAdapters, gpuTemperature = currentGpuTemperature, cpuSamples=cpus, gpuSamples=gpus, cpuName = currentName, gpuNames = currentGpus, loading, ram = ok ? (double?)memory.Load : null, ramTotal = ok ? (double?)memory.TotalPhys : null, ramUsed = ok ? (double?)(memory.TotalPhys - memory.AvailPhys) : null, drives, disk = present ? (double?)sum : null };
    }

    public void Dispose() { stop.Cancel(); lock(gate) { try { if (nameProcess is { HasExited:false }) nameProcess.Kill(true); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { } } }
    internal void StopForTest() => resetGpu = true;
    internal long GpuSamplesForTest { get { lock (gate) return gpuSamples; } }
}

internal sealed record GpuReading(string Name, uint Vendor, double? Usage);

internal sealed record GpuAdapter(string Name, uint Vendor, string Luid)
{
    [DllImport("dxgi.dll")] private static extern int CreateDXGIFactory1(ref Guid id, out IntPtr factory);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int EnumAdapter(IntPtr self, uint index, out IntPtr adapter);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetDescription(IntPtr self, IntPtr description);
    private static T Method<T>(IntPtr obj, int slot) where T : Delegate => Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(obj), slot * IntPtr.Size));
    internal static GpuAdapter[] Enumerate()
    {
        var result = new List<GpuAdapter>(); var id = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
        Marshal.ThrowExceptionForHR(CreateDXGIFactory1(ref id, out var factory));
        try {
            var enumerate = Method<EnumAdapter>(factory, 7);
            for (uint i = 0; enumerate(factory, i, out var adapter) == 0; i++) try {
                IntPtr description = Marshal.AllocHGlobal(320);
                try {
                    Marshal.ThrowExceptionForHR(Method<GetDescription>(adapter, 8)(adapter, description));
                    uint vendor = unchecked((uint)Marshal.ReadInt32(description, 256));
                    if (vendor == 0x1414) continue;
                    uint low = unchecked((uint)Marshal.ReadInt32(description, 296)), high = unchecked((uint)Marshal.ReadInt32(description, 300));
                    result.Add(new GpuAdapter(Marshal.PtrToStringUni(description) ?? "GPU", vendor, $"luid_0x{high:x8}_0x{low:x8}"));
                } finally { Marshal.FreeHGlobal(description); }
            } finally { Marshal.Release(adapter); }
        } finally { Marshal.Release(factory); }
        return result.ToArray();
    }
}

internal static class NvidiaTemperature
{
    [DllImport("nvml.dll", EntryPoint="nvmlInit_v2")] private static extern int Init();
    [DllImport("nvml.dll", EntryPoint="nvmlShutdown")] private static extern int Shutdown();
    [DllImport("nvml.dll", EntryPoint="nvmlDeviceGetHandleByIndex_v2")] private static extern int GetDevice(uint index, out IntPtr device);
    [DllImport("nvml.dll", EntryPoint="nvmlDeviceGetTemperature")] private static extern int GetTemperature(IntPtr device, uint sensor, out uint temperature);
    internal static bool TryRead(out double value)
    {
        value = 0;
        if (Init() != 0) return false;
        try {
            if (GetDevice(0, out var device) != 0 || GetTemperature(device, 0, out uint temperature) != 0) return false;
            value = temperature;
            return true;
        } finally { Shutdown(); }
    }
}

internal sealed class PdhCounter : IDisposable
{
    [DllImport("pdh.dll", EntryPoint="PdhOpenQueryW")] private static extern uint Open(IntPtr source, IntPtr data, out IntPtr query);
    [DllImport("pdh.dll", EntryPoint="PdhAddEnglishCounterW", CharSet=CharSet.Unicode)] private static extern uint Add(IntPtr query, string path, IntPtr user, out IntPtr counter);
    [DllImport("pdh.dll", EntryPoint="PdhCollectQueryData")] private static extern uint Collect(IntPtr query);
    [DllImport("pdh.dll", EntryPoint="PdhGetFormattedCounterArrayW")] private static extern uint Array(IntPtr counter, uint format, ref uint bytes, ref uint count, IntPtr buffer);
    [DllImport("pdh.dll", EntryPoint="PdhCloseQuery")] private static extern uint Close(IntPtr query);
    [StructLayout(LayoutKind.Explicit, Size=16)] private struct CounterValue { [FieldOffset(0)] public uint Status; [FieldOffset(8)] public double Value; }
    [StructLayout(LayoutKind.Sequential)] private struct CounterItem { public IntPtr Name; public CounterValue Value; }
    private IntPtr query, counter;
    private int failures;
    public PdhCounter(string path) {
        if (Open(IntPtr.Zero, IntPtr.Zero, out query) != 0) throw new InvalidOperationException("Could not open performance counter query.");
        if (Add(query, path, IntPtr.Zero, out counter) != 0) { Dispose(); throw new InvalidOperationException("Could not add performance counter."); }
    }
    public bool TryCollect(out List<(string Name, double Value)> result) {
        result = [];
        if (Collect(query) != 0) { failures++; return false; }
        uint size=0,count=0; Array(counter, 0x200, ref size, ref count, IntPtr.Zero);
        if (size == 0 || size > 16*1024*1024) { failures++; return false; }
        IntPtr buffer = Marshal.AllocHGlobal((int)size);
        try {
            if (Array(counter, 0x200, ref size, ref count, buffer) != 0) { failures++; return false; }
            int stride = Marshal.SizeOf<CounterItem>();
            for (int i=0; i<count; i++) {
                var item = Marshal.PtrToStructure<CounterItem>(IntPtr.Add(buffer, i*stride));
                string? name = Marshal.PtrToStringUni(item.Name);
                if (name is not null && item.Value.Status is 0 or 1 && double.IsFinite(item.Value.Value)) result.Add((name, item.Value.Value));
            }
            failures=0; return true;
        } finally { Marshal.FreeHGlobal(buffer); }
    }
    public bool NeedsReset => failures >= 3;
    public void Dispose() { if (query != IntPtr.Zero) { Close(query); query=IntPtr.Zero; } }
}
