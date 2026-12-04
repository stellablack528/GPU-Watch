using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using GpuWatch.Core;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace GpuWatch.App;

public sealed class NativeWindows : IDisposable
{
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhOpenQueryW(string? source, UIntPtr data, out IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhAddEnglishCounterW(IntPtr query, string path, UIntPtr data, out IntPtr counter);
    [DllImport("pdh.dll")] private static extern uint PdhCollectQueryData(IntPtr query);
    [DllImport("pdh.dll")] private static extern uint PdhCloseQuery(IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint size, out uint count, IntPtr buffer);
    [StructLayout(LayoutKind.Explicit, Size = 16)] private struct CounterValue
    { [FieldOffset(0)] public uint Status; [FieldOffset(8)] public double Value; }
    [StructLayout(LayoutKind.Sequential)] private struct CounterItem { public IntPtr Name; public CounterValue Value; }
    private IntPtr query, counter, buffer;
    private uint capacity;
    private bool ready;
    private int failures;
    private DateTimeOffset nextEvents;
    private DriverEvent[] latestEvents = [];
    private readonly NativeDriverEvents events = new();
    private static readonly Regex Instance = new(@"^pid_(\d+)_luid_(.+?)_phys_(\d+)_eng_(\d+)_engtype_(.+)$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    public static int AbiSize => Marshal.SizeOf<CounterItem>();
    private void Open()
    {
        if (AbiSize != 24) throw new PlatformNotSupportedException("PDH ABI");
        Check(PdhOpenQueryW(null, UIntPtr.Zero, out query));
        Check(PdhAddEnglishCounterW(query, @"\GPU Engine(*)\Utilization Percentage", UIntPtr.Zero, out counter));
    }
    private static void Check(uint code) { if (code != 0) throw new IOException($"PDH 0x{code:X8}"); }
    public WindowsReading Read()
    {
        var time = DateTimeOffset.Now;
        if (time >= nextEvents)
        {
            latestEvents = events.Read(); nextEvents = time.AddSeconds(10);
        }
        try
        {
            if (query == IntPtr.Zero) Open();
            Check(PdhCollectQueryData(query));
            if (!ready) { ready = true; return new(time, [], latestEvents, "Windows counters warming up", "PDH native"); }
            uint size = capacity;
            var result = PdhGetFormattedCounterArrayW(counter, 0x200, ref size, out var count, buffer);
            if (result == 0x800007D2)
            {
                // Re-query size from zero: a too-small nonzero buffer size is not reliable per PDH.
                size = 0; PdhGetFormattedCounterArrayW(counter, 0x200, ref size, out count, IntPtr.Zero);
                if (size == 0 || size > 16 * 1024 * 1024) throw new IOException("Invalid PDH buffer size");
                if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
                capacity = size + 4096; buffer = Marshal.AllocHGlobal(checked((int)capacity)); size = capacity;
                result = PdhGetFormattedCounterArrayW(counter, 0x200, ref size, out count, buffer);
            }
            Check(result);
            if (count > capacity / 24) throw new IOException("Invalid PDH item count");
            var output = new List<EngineReading>(); var names = new Dictionary<int, string>(); var valid = 0;
            for (var i = 0; i < count; i++)
            {
                var item = Marshal.PtrToStructure<CounterItem>(buffer + i * 24);
                if (item.Value.Status > 1 || !double.IsFinite(item.Value.Value)) continue;
                valid++;
                if (item.Value.Value < 0.5) continue;
                var name = Marshal.PtrToStringUni(item.Name) ?? "";
                var match = Instance.Match(name); if (!match.Success) continue;
                var pid = int.Parse(match.Groups[1].Value);
                if (!names.TryGetValue(pid, out var processName))
                {
                    try { using var p = Process.GetProcessById(pid); processName = p.ProcessName; }
                    catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { processName = $"PID {pid}"; }
                    names[pid] = processName;
                }
                output.Add(new EngineReading(pid, processName, match.Groups[2].Value + ":" + match.Groups[3].Value,
                    match.Groups[5].Value, Math.Round(item.Value.Value, 1)).Canonical());
            }
            if (valid == 0) throw new IOException("Windows counters awaiting valid values");
            failures = 0;
            return new(time, output.ToArray(), latestEvents, null, "PDH native");
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception)
        {
            if (++failures >= 3) { CloseQuery(); failures = 0; }
            return new(time, [], latestEvents, $"Windows counters unavailable ({ex.Message})", "PDH native");
        }
    }
    private void CloseQuery() { if (query != IntPtr.Zero) PdhCloseQuery(query); query = counter = IntPtr.Zero; ready = false; }
    public void Dispose() { CloseQuery(); if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer); buffer = IntPtr.Zero; }
}

public sealed class NativeDriverEvents
{
    [DllImport("wevtapi.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr EvtQuery(IntPtr session, string path, string query, int flags);
    [DllImport("wevtapi.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EvtNext(IntPtr result, int size, [Out] IntPtr[] events, int timeout, int flags, out int returned);
    [DllImport("wevtapi.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EvtRender(IntPtr context, IntPtr fragment, int flags, int size, IntPtr buffer, out int used, out int properties);
    [DllImport("wevtapi.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool EvtClose(IntPtr handle);
    private DateTimeOffset since = DateTimeOffset.UtcNow.AddDays(-7);
    public DriverEvent[] Read()
    {
        var readUntil = DateTimeOffset.UtcNow;
        var stamp = since.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", System.Globalization.CultureInfo.InvariantCulture);
        var expression = $"*[System[(Provider[@Name='nvlddmkm'] or Provider[@Name='Display'] or Provider[@Name='Microsoft-Windows-WER-SystemErrorReporting']) and TimeCreated[@SystemTime >= '{stamp}']]]";
        var result = EvtQuery(IntPtr.Zero, "System", expression, 0x201);
        if (result == IntPtr.Zero) return [];
        var list = new List<DriverEvent>(); var handles = new IntPtr[8];
        try
        {
            while (list.Count < 40 && EvtNext(result, handles.Length, handles, 0, 0, out var count))
                for (var i = 0; i < count; i++)
                    try
                    {
                        EvtRender(IntPtr.Zero, handles[i], 1, 0, IntPtr.Zero, out var size, out _);
                        if (size is <= 0 or > 131072) continue;
                        var buffer = Marshal.AllocHGlobal(size);
                        try
                        {
                            if (EvtRender(IntPtr.Zero, handles[i], 1, size, buffer, out _, out _))
                            {
                                var parsed = Parse(Marshal.PtrToStringUni(buffer) ?? "");
                                if (parsed != null) list.Add(parsed);
                            }
                        }
                        finally { Marshal.FreeHGlobal(buffer); }
                    }
                    finally { EvtClose(handles[i]); }
            since = readUntil.AddSeconds(-1);
        }
        finally { EvtClose(result); }
        return list.ToArray();
    }
    public static DriverEvent? Parse(string xml)
    {
        try
        {
            var root = XDocument.Parse(xml).Root; if (root == null) return null;
            XNamespace ns = "http://schemas.microsoft.com/win/2004/08/events/event";
            var system = root.Element(ns + "System");
            if (system == null || !long.TryParse(system.Element(ns + "EventRecordID")?.Value, out var record)
                || !int.TryParse(system.Element(ns + "EventID")?.Value, out var id)
                || !DateTimeOffset.TryParse(system.Element(ns + "TimeCreated")?.Attribute("SystemTime")?.Value, out var time)) return null;
            var provider = system.Element(ns + "Provider")?.Attribute("Name")?.Value ?? "";
            string summary = "";
            var data = root.Element(ns + "EventData")?.Elements(ns + "Data").Select(x => x.Value).ToArray() ?? [];
            if (id == 1001)
            {
                var code = Regex.Match(string.Join(' ', data), @"0x[0-9a-fA-F]{8}");
                if (code.Success) summary = "Bugcheck " + code.Value;
            }
            else if (id == 4101) summary = "Display driver recovered";
            else if (provider == "nvlddmkm")
            {
                var tdr = Regex.Match(string.Join(' ', data), @"\b(?:BusReset\s+)?TDR\b(?:\s+occurred)?(?:\s+on\s+GPUID:\s*\d+)?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                summary = tdr.Success ? tdr.Value : data.Any(x => x.Contains("reset", StringComparison.OrdinalIgnoreCase)) ? "GPU reset" : "GPU driver event";
            }
            return new(record, time, provider, id, summary.Length > 180 ? summary[..180] : summary);
        }
        catch (System.Xml.XmlException) { return null; }
    }
}
