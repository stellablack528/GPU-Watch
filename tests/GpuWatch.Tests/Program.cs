using System.IO.Compression;
using System.Text.Json;
using GpuWatch.Core;
using GpuWatch.App;

var failed = 0;
if (Environment.GetEnvironmentVariable("GPUWATCH_DETAILS_PREVIEW") is { Length: > 0 } previewFolder)
{
    Directory.CreateDirectory(previewFolder);
    Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
    using var currentProcess = System.Diagnostics.Process.GetCurrentProcess();
    var snapshotTime = DateTimeOffset.Now;
    var row = new EngineReading(currentProcess.Id, currentProcess.ProcessName, "TEST", "3D", 12.5);
    var sample = new Sample(snapshotTime, [], new(snapshotTime, [row], [], null, "Test"), null, 1, 0);
    foreach (var theme in new[] { "mint", "dark" }) foreach (var english in new[] { false, true })
    {
        Theme.Apply(theme);
        using var form = new ProcessDetailsForm(english, new SemaphoreSlim(1, 1)) { Opacity = 0, ShowInTaskbar = false };
        form.Show(); form.SelectProcess(row, sample);
        var limit = System.Diagnostics.Stopwatch.StartNew();
        while (!form.DetailsLoaded && limit.Elapsed.TotalSeconds < 10) { Application.DoEvents(); Thread.Sleep(20); }
        if (!form.DetailsLoaded) throw new Exception("Process details did not load");
        form.UpdateSample(sample, 48.7); Application.DoEvents();
        using var bitmap = new Bitmap(form.Width, form.Height);
        form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.Size));
        bitmap.Save(Path.Combine(previewFolder, theme + (english ? "-en" : "-zh") + ".png"));
        form.Close(); Application.DoEvents();
    }
    Console.WriteLine("PASS process details render in Chinese/English and mint/dark");
    return 0;
}
var count = 0;
var start = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
GpuReading Gpu(double? load = 2, double? temp = 60, double counter = 0, string driver = "test") =>
    new(0, "Test GPU", driver, load, temp, 7, 210, 1024, 4096, "P8", [], new() { ["sw_therm_slowdown"] = counter }, [123]);
Sample S(int seconds, GpuReading? gpu = null, WindowsReading? windows = null, string? error = null) =>
    new(start.AddSeconds(seconds), gpu == null ? [] : [gpu], windows, error, 20, windows == null ? null : 0);
void Assert(bool condition, string message) { if (!condition) throw new Exception(message); }
void Test(string name, Action action)
{
    count++;
    try { action(); Console.WriteLine("PASS " + name); }
    catch (Exception ex) { failed++; Console.WriteLine("FAIL " + name + ": " + ex.Message); }
}
Test("Process identity rejects PID reuse, name mismatch and keeps dotted names", () =>
{
    Assert(ProcessDetailsReader.MatchesSample("GpuWatch.Tests", @"C:\test\GpuWatch.Tests.exe", start, start.AddSeconds(1)), "Dotted name lost");
    Assert(!ProcessDetailsReader.MatchesSample("old", @"C:\test\new.exe", start, start.AddSeconds(1)), "Different executable accepted");
    Assert(!ProcessDetailsReader.MatchesSample("same", @"C:\test\same.exe", start.AddSeconds(2), start), "Reused PID accepted");
});
Test("Process details read the live executable without entering recordings", () =>
{
    using var current = System.Diagnostics.Process.GetCurrentProcess();
    using var info = ProcessDetailsReader.Read(current.Id, current.ProcessName, DateTimeOffset.Now);
    Assert(info.State == "running" && info.Path != null && info.Started.HasValue && !info.Exited, "Local process metadata missing");
    Assert(!JsonData.Serialize(S(0, Gpu())).Contains(info.Path!), "File path leaked into sample schema");
});
Test("Unknown process descriptions and protected process reads remain usable", () =>
{
    using var unknown = new ProcessIdentity { Pid = 1, Name = "SGRender", State = "restricted" };
    var description = ProcessDetailsReader.Describe(unknown, false);
    Assert(description.Title == "SGRender" && !description.Purpose.Contains("搜狗"), "Unknown executable identity invented");
    using var missing = ProcessDetailsReader.Read(int.MaxValue, "ended", DateTimeOffset.Now);
    Assert(missing.State is "exited" or "restricted", "Ended process not represented");
    Assert(ProcessDetailsReader.ExplainEngine("Copy", false).Contains("搬运"), "Engine explanation missing");
});
Test("Unsupported sensor values remain missing", () =>
{
    var parsed = NvidiaParser.Parse("<nvidia_smi_log><driver_version>1</driver_version><gpu><product_name>Test</product_name><utilization><gpu_util>N/A</gpu_util></utilization><temperature><gpu_temp>87 C</gpu_temp></temperature></gpu></nvidia_smi_log>");
    Assert(parsed[0].Load == null && parsed[0].Temperature == 87 && parsed[0].Power == null, "Missing metrics were converted to zero");
    Assert(NvidiaParser.ParseNumber("NaN") == null, "Nonfinite number accepted");
});
Test("Native ABI layouts match the 64-bit Windows driver structures", () =>
{
    Assert(NativeNvidia.AbiSizes == (40, 24), "Unsafe NVML structure size");
    Assert(NativeWindows.AbiSize == 24, "Unsafe PDH counter array structure size");
});
Test("Native driver-event parser retains the code without private fields", () =>
{
    var xml = "<Event xmlns='http://schemas.microsoft.com/win/2004/08/events/event'><System><Provider Name='Microsoft-Windows-WER-SystemErrorReporting'/><EventID>1001</EventID><EventRecordID>55</EventRecordID><TimeCreated SystemTime='2026-01-01T00:00:00Z'/><Computer>PRIVATE-PC</Computer></System><EventData><Data>0x00000116 (0x1234)</Data><Data>C:\\Users\\PRIVATE\\dump.dmp</Data></EventData></Event>";
    var parsed = NativeDriverEvents.Parse(xml);
    Assert(parsed?.Summary == "Bugcheck 0x00000116", "Bugcheck code missing");
    Assert(!JsonData.Serialize(parsed).Contains("PRIVATE"), "Native event parser retained private paths or machine name");
});
Test("Driver reset summaries do not retain arbitrary event-data paths", () =>
{
    var xml = "<Event xmlns='http://schemas.microsoft.com/win/2004/08/events/event'><System><Provider Name='nvlddmkm'/><EventID>153</EventID><EventRecordID>56</EventRecordID><TimeCreated SystemTime='2026-01-01T00:00:00Z'/></System><EventData><Data>C:\\Users\\PRIVATE\\TDR\\note.txt</Data><Data>BusReset TDR occurred on GPUID:100</Data></EventData></Event>";
    var parsed = NativeDriverEvents.Parse(xml);
    Assert(parsed != null && !JsonData.Serialize(parsed).Contains("PRIVATE"), "Private event-data path retained");
});
Test("Shared UI fonts remain valid when old controls are disposed", () =>
{
    using var font = new System.Drawing.Font("Segoe UI", 10);
    var label = new System.Windows.Forms.Label { Font = font }; label.Dispose();
    Assert(font.GetHeight() > 0, "Control disposal invalidated a shared font");
    SynchronizationContext.SetSynchronizationContext(null);
});
if (Environment.GetEnvironmentVariable("GPUWATCH_LIVE_TESTS") == "1")
{
    Test("Live native NVIDIA and Windows collectors return real readings", () =>
    {
        using var nvml = new NativeNvidia(); using var windows = new NativeWindows();
        var first = nvml.Read(); windows.Read(); Thread.Sleep(1200); var second = windows.Read();
        Assert(first.Length > 0 && first[0].Temperature is > 0 and < 150 && first[0].Load is >= 0 and <= 100, "Native GPU sensor data missing");
        Assert(second.Error == null, second.Error ?? "Native Windows counters failed");
        var xml = ChildProcess.Run(Path.Combine(Environment.SystemDirectory, "nvidia-smi.exe"), CancellationToken.None, "-q", "-x").GetAwaiter().GetResult();
        var reference = NvidiaParser.Parse(xml)[0];
        if (reference.Counters.TryGetValue("sw_therm_slowdown", out var expected))
            Assert(first[0].Counters.TryGetValue("sw_therm_slowdown", out var nativeCount) && Math.Abs(nativeCount - expected) < 10_000_000,
                "Native counter units do not match NVIDIA-SMI microseconds");
        Console.WriteLine("LIVE " + JsonData.Serialize(new { gpu = first[0], engines = second.Engines.Length, events = second.Events.Length }));
    });
}
Test("Language and appearance are independent, invalid settings fall back safely", () =>
{
    var settings = new Settings { Language = "en", Appearance = "dark" }; settings.Validate();
    Assert(settings.Language == "en" && settings.Appearance == "dark", "Language changed the appearance");
    var roundtrip = JsonSerializer.Deserialize<Settings>(JsonData.Serialize(settings), JsonData.Options)!;
    Assert(roundtrip.Appearance == "dark" && roundtrip.Language == "en", "Style was not persisted");
    settings.Language = "invalid"; settings.Appearance = "invalid"; settings.Validate();
    Assert(settings.Language == "zh" && settings.Appearance == "mint", "Unsafe default");
});
Test("Multi-GPU XML and throttle states stay separate", () =>
{
    var xml = "<nvidia_smi_log><gpu><product_name>A</product_name><clocks_event_reasons><clocks_event_reason_gpu_idle>Active</clocks_event_reason_gpu_idle><clocks_event_reason_sw_thermal_slowdown>Active</clocks_event_reason_sw_thermal_slowdown></clocks_event_reasons></gpu><gpu><product_name>B</product_name></gpu></nvidia_smi_log>";
    var parsed = NvidiaParser.Parse(xml);
    Assert(parsed.Length == 2 && parsed[0].ActiveReasons.SequenceEqual(new[] { "sw_thermal_slowdown" }) && parsed[1].ActiveReasons.Length == 0, "GPU data mixed or idle treated as throttling");
});
Test("CIM and PDH keep the same adapter identity despite casing differences", () =>
{
    var cim = new EngineReading(123, "sample", "0x00000000_0x000134E9:0", "Copy", 50).Canonical();
    var pdh = new EngineReading(123, "sample", "0x00000000_0x000134e9:0", "copy", 51).Canonical();
    Assert(cim.Adapter == pdh.Adapter && cim.Engine == pdh.Engine, "One adapter was split into multiple identities");
    Assert(cim.Adapter != (pdh with { Adapter = "OTHER:0" }).Canonical().Adapter, "Different adapters merged");
});
Test("Related warnings produce one notification category", () =>
{
    var alerts = new[] { new Alert(start, "temperature", 0, "hot", "warning"), new Alert(start, "idle_hot", 0, "hot", "warning"),
        new Alert(start, "thermal_active", 0, "active", "warning"), new Alert(start, "thermal_counter", 0, "delta", "warning"), new Alert(start, "busy", 0, "busy", "info") };
    var fresh = NotificationGate.NewWarnings(alerts, []);
    Assert(fresh.Length == 2 && fresh.All(x => x.Kind != "busy"), "Duplicate popups or informational popup");
});
Test("Acknowledged warning categories survive settings reload", () =>
{
    var c = new Settings { SeenNotificationGroups = ["heat", "thermal"] };
    var restored = JsonSerializer.Deserialize<Settings>(JsonData.Serialize(c), JsonData.Options)!;
    var alerts = new[] { new Alert(start.AddHours(2), "idle_hot", 0, "hot again", "warning"), new Alert(start.AddHours(2), "thermal_counter", 0, "again", "warning") };
    Assert(NotificationGate.NewWarnings(alerts, restored.SeenNotificationGroups).Length == 0, "Restart enabled repeat popups");
});
Test("User reset re-enables a warning without losing recordings", () =>
{
    var alert = new Alert(start, "driver_event", -1, "TDR", "warning");
    Assert(NotificationGate.NewWarnings([alert], ["driver"]).Length == 0, "Acknowledged type repeated");
    Assert(NotificationGate.NewWarnings([alert], []).Length == 1, "Reset did not re-enable warning");
});
Test("Smooth curve preserves the exact measured peak and endpoints", () =>
{
    double[] x = [0, 2, 4, 6]; double[] y = [2, 100, 2, 60]; var m = MonotoneCurve.Tangents(x, y);
    Assert(MonotoneCurve.At(y[0], y[1], 2, m[0], m[1], 1) == 100, "Measured 100% peak was flattened");
    Assert(MonotoneCurve.At(y[1], y[2], 2, m[1], m[2], 0) == 100, "Measured endpoint moved");
});
Test("Smooth interpolation cannot invent overshoots between uneven samples", () =>
{
    double[] x = [0, 1, 5, 6, 11, 12]; double[] y = [0, 100, 20, 20, 80, 0]; var m = MonotoneCurve.Tangents(x, y);
    for (var i = 0; i < x.Length - 1; i++) for (var step = 0; step <= 100; step++)
    {
        var v = MonotoneCurve.At(y[i], y[i + 1], x[i + 1] - x[i], m[i], m[i + 1], step / 100.0);
        Assert(v >= Math.Min(y[i], y[i + 1]) - 1e-8 && v <= Math.Max(y[i], y[i + 1]) + 1e-8, "Interpolation invented a peak");
    }
});
Test("Historical thermal count is baselined, reset is not a spike", () =>
{
    var d = new Detector(); var c = new Settings();
    Assert(d.Evaluate(S(0, Gpu(counter: 3_000_000_000)), c).Count == 0, "Startup false positive");
    Assert(d.Evaluate(S(2, Gpu(counter: 0)), c).Count == 0, "Reset false positive");
    Assert(d.Evaluate(S(4, Gpu(counter: 1_000_000)), c).Any(a => a.Kind == "thermal_counter"), "Counter growth not captured");
});
Test("Impossible counter delta requires review, not inferred duration", () =>
{
    var d = new Detector(); var c = new Settings(); d.Evaluate(S(0, Gpu()), c);
    var alerts = d.Evaluate(S(2, Gpu(counter: 30_000_000)), c);
    Assert(alerts.Any(a => a.Kind == "counter_check") && !alerts.Any(a => a.Kind == "thermal_counter"), "An impossible duration was treated as regular thermal time");
});
Test("Driver changes reset counter comparison", () =>
{
    var d = new Detector(); var c = new Settings(); d.Evaluate(S(0, Gpu(counter: 0)), c);
    Assert(d.Evaluate(S(2, Gpu(counter: 10_000_000, driver: "new")), c).Count == 0, "Driver change counted as a new spike");
});
Test("Sustained heat needs observed duration, emits once per episode", () =>
{
    var d = new Detector(); var c = new Settings { HotSeconds = 6, IdleHotSeconds = 600 };
    Assert(d.Evaluate(S(0, Gpu(temp: 90)), c).Count == 0, "Too early");
    Assert(d.Evaluate(S(2, Gpu(temp: 90)), c).Count == 0, "Too early");
    d.Evaluate(S(4, Gpu(temp: 90)), c);
    Assert(d.Evaluate(S(6, Gpu(temp: 90)), c).Any(a => a.Kind == "temperature"), "Missing sustained alert");
    for (var i = 8; i <= 80; i += 2) Assert(!d.Evaluate(S(i, Gpu(temp: 90)), c).Any(a => a.Kind == "temperature"), "Repeated alert without a new episode");
});
Test("A suspend/collection gap cannot satisfy a sustained alert", () =>
{
    var d = new Detector(); var c = new Settings { HotSeconds = 10 }; d.Evaluate(S(0, Gpu(temp: 90)), c);
    Assert(!d.Evaluate(S(120, Gpu(temp: 90)), c).Any(a => a.Kind is "temperature" or "idle_hot"), "Gap counted as observed high temperature");
});
Test("Failed collection breaks a high-load episode", () =>
{
    var d = new Detector(); var c = new Settings { BusySeconds = 4 };
    d.Evaluate(S(0, Gpu(load: 100)), c); d.Evaluate(S(2, error: "timeout"), c);
    Assert(!d.Evaluate(S(4, Gpu(load: 100)), c).Any(a => a.Kind == "busy"), "Missing samples counted as continuous load");
});
Test("Driver history is baselined and new events deduplicated", () =>
{
    var d = new Detector(); var c = new Settings();
    var oldEvent = new DriverEvent(1, start, "nvlddmkm", 153, "TDR");
    var baseline = new WindowsReading(start, [], [oldEvent], null);
    Assert(d.Evaluate(S(0, Gpu(), baseline), c).Count == 0, "History became a new warning");
    var next = new WindowsReading(start.AddSeconds(2), [], [oldEvent, oldEvent with { RecordId = 2, Time = start.AddSeconds(2) }], null);
    Assert(d.Evaluate(S(2, Gpu(), next), c).Count(a => a.Kind == "driver_event") == 1, "New event not recorded exactly once");
    Assert(d.Evaluate(S(4, Gpu(), next), c).All(a => a.Kind != "driver_event"), "Repeated event");
});
Test("Pre-trigger ring preserves 60 seconds and discards older samples", () =>
{
    var window = new SampleWindow(); for (var i = 0; i <= 300; i += 2) window.Add(S(i, Gpu()));
    var before = window.Before(start.AddSeconds(300));
    Assert(before.Length == 31 && before[0].Time == start.AddSeconds(240), "Wrong event window");
    Assert(window.All.Length <= 61, "Unbounded memory ring");
});
Test("Incidents persist immediately, complete after post-window, export excludes local paths", () =>
{
    var temp = Path.Combine(Path.GetTempPath(), "GPUWatch-tests-" + Guid.NewGuid().ToString("N"));
    try
    {
        using var store = new DataStore(Path.Combine(temp, "data"));
        var sample = S(0, Gpu()); var alert = new Alert(start, "manual", 0, "Test", "info");
        store.Write(sample, [alert], [sample]);
        var first = store.ReadIncidents().Single().Value;
        Assert(!first.Complete && first.Samples.Count == 1, "Pre-window not persisted immediately");
        store.Write(S(30, Gpu()), [], []);
        Assert(store.ReadIncidents().Single().Value.Complete, "Post-window not finalized");
        var zipPath = Path.Combine(temp, "export.zip"); store.Export(zipPath);
        using var zip = ZipFile.OpenRead(zipPath);
        Assert(zip.Entries.Any(e => e.Name == "settings.json"), "No thresholds in export");
        foreach (var entry in zip.Entries)
        {
            using var reader = new StreamReader(entry.Open()); var text = reader.ReadToEnd();
            Assert(!text.Contains(temp) && !text.Contains("GPU-UUID-PRIVATE"), "Private path in diagnostic export");
        }
    }
    finally { if (Directory.Exists(temp) && Path.GetFileName(temp).StartsWith("GPUWatch-tests-")) Directory.Delete(temp, true); }
});
Test("Upgrade acknowledges old warning history once and respects a later reset", () =>
{
    var temp = Path.Combine(Path.GetTempPath(), "GPUWatch-tests-" + Guid.NewGuid().ToString("N"));
    try
    {
        using (var old = new DataStore(temp))
        {
            var sample = S(0, Gpu()); old.Write(sample, [new Alert(start, "idle_hot", 0, "old heat warning", "warning")], [sample]);
            var config = new Settings { NotificationPolicyVersion = 0 }; old.SaveSettings(config);
        }
        using (var upgraded = new DataStore(temp))
        {
            Assert(upgraded.Settings.SeenNotificationGroups.Contains("heat"), "Old warnings popped again after upgrade");
            upgraded.Settings.SeenNotificationGroups = []; upgraded.SaveSettings(upgraded.Settings);
        }
        using var reset = new DataStore(temp);
        Assert(reset.Settings.SeenNotificationGroups.Length == 0, "User reset was overwritten by history on restart");
    }
    finally { if (Directory.Exists(temp) && Path.GetFileName(temp).StartsWith("GPUWatch-tests-")) Directory.Delete(temp, true); }
});
Test("Incident list stays lightweight and loads a replay only on request", () =>
{
    var temp = Path.Combine(Path.GetTempPath(), "GPUWatch-tests-" + Guid.NewGuid().ToString("N"));
    try
    {
        using var store = new DataStore(temp); var sample = S(0, Gpu());
        store.Write(sample, [new Alert(start, "manual", 0, "test", "info")], [sample]);
        var summary = store.ReadIncidents(false).Single().Value;
        Assert(summary.Samples.Count == 0 && summary.FilePath != null, "List inflated the full replay window");
        Assert(store.LoadIncident(summary).Samples.Count == 1, "Lazy replay did not load samples");
        Assert(!JsonData.Serialize(summary).Contains(temp), "In-memory source path entered serialized data");
    }
    finally { if (Directory.Exists(temp) && Path.GetFileName(temp).StartsWith("GPUWatch-tests-")) Directory.Delete(temp, true); }
});
Test("Checkpoint throttling reduces incident rewrites while raw samples stay complete", () =>
{
    var temp = Path.Combine(Path.GetTempPath(), "GPUWatch-tests-" + Guid.NewGuid().ToString("N"));
    try
    {
        using var store = new DataStore(temp); var first = S(0, Gpu());
        store.Write(first, [new Alert(start, "manual", 0, "test", "info")], [first]);
        store.Write(S(1, Gpu()), [], []);
        Assert(store.ReadIncidents().Single().Value.Samples.Count == 1, "Incident was rewritten before the checkpoint interval");
        var lines = 0;
        foreach (var file in Directory.GetFiles(Path.Combine(temp, "logs"), "*.jsonl"))
        {
            using var stream = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream); while (reader.ReadLine() != null) lines++;
        }
        Assert(lines == 2, "A raw sample was lost");
        store.Write(S(5, Gpu()), [], []);
        Assert(store.ReadIncidents().Single().Value.Samples.Count == 3, "Checkpoint did not preserve all pending samples");
    }
    finally { if (Directory.Exists(temp) && Path.GetFileName(temp).StartsWith("GPUWatch-tests-")) Directory.Delete(temp, true); }
});
Console.WriteLine($"{count - failed}/{count} passed");
return failed == 0 ? 0 : 1;
