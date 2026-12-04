using System.Runtime.InteropServices;
using System.Text;
using GpuWatch.Core;

namespace GpuWatch.App;

// Read-only bindings to the NVIDIA driver already installed on the PC.
// API/ABI reference: https://docs.nvidia.com/deploy/nvml-api/
public sealed class NativeNvidia : IDisposable
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Init();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Count(out uint count);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Handle(uint index, out IntPtr device);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int DeviceString(IntPtr device, StringBuilder text, uint length);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int SystemString(StringBuilder text, uint length);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Number(IntPtr device, out uint value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int TypedNumber(IntPtr device, uint type, out uint value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Usage(IntPtr device, out Utilization value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int MemoryInfo(IntPtr device, out Memory value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Reasons(IntPtr device, out ulong mask);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Fields(IntPtr device, int count, [In, Out] FieldValue[] values);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Processes(IntPtr device, ref uint count, IntPtr items);
    [StructLayout(LayoutKind.Sequential)] private struct Utilization { public uint Gpu, Memory; }
    [StructLayout(LayoutKind.Sequential)] private struct Memory { public ulong Total, Free, Used; }
    [StructLayout(LayoutKind.Sequential)] private struct FieldValue
    {
        public uint Id, Scope; public long Timestamp, Latency; public int Type, Result; public ulong Value;
    }
    [StructLayout(LayoutKind.Sequential)] private struct ProcessInfoV2
    {
        public uint Pid; public ulong UsedMemory; public uint GpuInstance, ComputeInstance;
    }
    private readonly IntPtr library;
    private readonly Init shutdown;
    private readonly TypedNumber? temperature, clock;
    private readonly Number? power, state;
    private readonly Usage? usage;
    private readonly MemoryInfo? memory;
    private readonly Reasons? reasons;
    private readonly Fields? fields;
    private readonly Processes? processes;
    private readonly (IntPtr Handle, string Name)[] devices;
    private readonly string driver;
    private readonly FieldValue[] values = [new() { Id = 74 }, new() { Id = 76 }, new() { Id = 269 }, new() { Id = 270 }, new() { Id = 271 }];
    private readonly string[] counterNames = ["sw_power_cap", "sync_boost", "sw_therm_slowdown", "hw_therm_slowdown", "hw_power_brake"];
    private IntPtr processBuffer;
    private int processCapacity;
    private bool disposed;
    public static (int Field, int Process) AbiSizes => (Marshal.SizeOf<FieldValue>(), Marshal.SizeOf<ProcessInfoV2>());
    public NativeNvidia()
    {
        if (!Environment.Is64BitProcess || AbiSizes != (40, 24)) throw new PlatformNotSupportedException("NVML ABI");
        library = NativeLibrary.Load(Path.Combine(Environment.SystemDirectory, "nvml.dll"));
        T? Optional<T>(params string[] names) where T : Delegate
        {
            foreach (var name in names) if (NativeLibrary.TryGetExport(library, name, out var p)) return Marshal.GetDelegateForFunctionPointer<T>(p);
            return null;
        }
        var initialized = false;
        try
        {
            var init = Optional<Init>("nvmlInit_v2", "nvmlInit") ?? throw new MissingMethodException("NVML initialization");
            shutdown = Optional<Init>("nvmlShutdown") ?? throw new MissingMethodException("NVML shutdown");
            Check(init()); initialized = true;
            var count = Optional<Count>("nvmlDeviceGetCount_v2", "nvmlDeviceGetCount") ?? throw new MissingMethodException("NVML device count");
            var handle = Optional<Handle>("nvmlDeviceGetHandleByIndex_v2", "nvmlDeviceGetHandleByIndex") ?? throw new MissingMethodException("NVML device handles");
            var name = Optional<DeviceString>("nvmlDeviceGetName");
            var version = Optional<SystemString>("nvmlSystemGetDriverVersion");
            var text = new StringBuilder(96); driver = version != null && version(text, 96) == 0 ? text.ToString() : "N/A";
            Check(count(out var total));
            if (total > 64) throw new IOException("Invalid NVIDIA device count");
            devices = new (IntPtr, string)[total];
            for (uint i = 0; i < total; i++)
            {
                Check(handle(i, out var device)); text.Clear();
                devices[i] = (device, name != null && name(device, text, 96) == 0 ? text.ToString() : $"NVIDIA GPU {i}");
            }
            temperature = Optional<TypedNumber>("nvmlDeviceGetTemperature"); clock = Optional<TypedNumber>("nvmlDeviceGetClockInfo");
            power = Optional<Number>("nvmlDeviceGetPowerUsage"); state = Optional<Number>("nvmlDeviceGetPerformanceState");
            usage = Optional<Usage>("nvmlDeviceGetUtilizationRates"); memory = Optional<MemoryInfo>("nvmlDeviceGetMemoryInfo");
            reasons = Optional<Reasons>("nvmlDeviceGetCurrentClocksEventReasons", "nvmlDeviceGetCurrentClocksThrottleReasons");
            fields = Optional<Fields>("nvmlDeviceGetFieldValues");
            processes = Optional<Processes>("nvmlDeviceGetGraphicsRunningProcesses_v2");
        }
        catch
        {
            if (initialized) { try { Optional<Init>("nvmlShutdown")?.Invoke(); } catch { } }
            NativeLibrary.Free(library); throw;
        }
    }
    private static void Check(int result) { if (result != 0) throw new IOException($"NVML status {result}"); }
    private static double? Value(int result, uint value, double divisor = 1) => result == 0 ? value / divisor : null;
    public GpuReading[] Read()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        var output = new GpuReading[devices.Length];
        for (var index = 0; index < devices.Length; index++)
        {
            var device = devices[index].Handle;
            double? temp = null, watts = null, mhz = null, load = null, used = null, total = null;
            if (temperature != null) { var result = temperature(device, 0, out var v); temp = Value(result, v); }
            if (power != null) { var result = power(device, out var v); watts = Value(result, v, 1000); }
            if (clock != null) { var result = clock(device, 0, out var v); mhz = Value(result, v); }
            if (usage != null && usage(device, out var utilization) == 0) load = utilization.Gpu;
            if (memory != null && memory(device, out var mem) == 0) { used = mem.Used / 1048576.0; total = mem.Total / 1048576.0; }
            var performance = state != null && state(device, out var p) == 0 && p <= 15 ? $"P{p}" : "N/A";
            var active = new List<string>();
            if (reasons != null && reasons(device, out var mask) == 0)
            {
                (ulong Bit, string Name)[] names = [(2, "applications_clocks_setting"), (4, "sw_power_cap"), (8, "hw_slowdown"),
                    (16, "sync_boost"), (32, "sw_thermal_slowdown"), (64, "hw_thermal_slowdown"),
                    (128, "hw_power_brake_slowdown"), (256, "display_clock_setting"), (512, "board_limit"), (1024, "reliability")];
                foreach (var entry in names) if ((mask & entry.Bit) != 0) active.Add(entry.Name);
            }
            var counters = new Dictionary<string, double>();
            if (fields != null && fields(device, values.Length, values) == 0)
                for (var i = 0; i < values.Length; i++)
                    if (values[i].Result == 0 && values[i].Type is 1 or 2 or 3)
                        counters[counterNames[i]] = values[i].Value / 1000.0; // NVML ns -> existing schema µs.
            if (temp == null && load == null && used == null && watts == null) throw new IOException("NVML sensor read failed");
            output[index] = new(index, devices[index].Name, driver, load, temp, watts, mhz, used, total,
                performance, active.ToArray(), counters, ReadProcessIds(device));
        }
        return output;
    }
    private int[] ReadProcessIds(IntPtr device)
    {
        if (processes == null) return [];
        uint count = (uint)(processCapacity / 24);
        var result = processes(device, ref count, processBuffer);
        if (result == 7 && count is > 0 and <= 4096)
        {
            if (processBuffer != IntPtr.Zero) Marshal.FreeHGlobal(processBuffer);
            processCapacity = checked((int)(count + 16) * 24); processBuffer = Marshal.AllocHGlobal(processCapacity);
            count = (uint)(processCapacity / 24); result = processes(device, ref count, processBuffer);
        }
        if (result != 0 || count * 24 > processCapacity) return [];
        var pids = new int[count];
        for (var i = 0; i < count; i++) pids[i] = checked((int)Marshal.PtrToStructure<ProcessInfoV2>(processBuffer + i * 24).Pid);
        return pids;
    }
    public void Dispose()
    {
        if (disposed) return; disposed = true;
        try { shutdown(); } finally { if (processBuffer != IntPtr.Zero) Marshal.FreeHGlobal(processBuffer); NativeLibrary.Free(library); }
    }
}
