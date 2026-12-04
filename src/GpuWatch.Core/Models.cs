using System.Globalization;
using System.Text.Json;
using System.Xml.Linq;

namespace GpuWatch.Core;

public sealed record GpuReading(int Index, string Name, string Driver, double? Load, double? Temperature,
    double? Power, double? Clock, double? MemoryUsed, double? MemoryTotal, string State,
    string[] ActiveReasons, Dictionary<string, double> Counters, int[] ProcessIds);
public sealed record EngineReading(int Pid, string Name, string Adapter, string Engine, double Usage)
{
    // CIM and PDH vary letter casing for the same adapter/engine. Keep one identity.
    public EngineReading Canonical() => this with { Adapter = Adapter.ToUpperInvariant(), Engine = Engine.ToUpperInvariant() };
}
public sealed record DriverEvent(long RecordId, DateTimeOffset Time, string Provider, int Id, string Summary);
public sealed record WindowsReading(DateTimeOffset Time, EngineReading[] Engines, DriverEvent[] Events, string? Error, string Source = "CIM");
public sealed record Sample(DateTimeOffset Time, GpuReading[] Gpus, WindowsReading? Windows, string? Error,
    double CollectionMs, double? WindowsAgeSeconds, string SensorSource = "NVIDIA-SMI");
public sealed record Alert(DateTimeOffset Time, string Kind, int Gpu, string Detail, string Severity);
public sealed class Settings
{
    public string Language { get; set; } = "zh";
    public string Appearance { get; set; } = "mint";
    public int IntervalSeconds { get; set; } = 1;
    public double HotTemperature { get; set; } = 85;
    public int HotSeconds { get; set; } = 10;
    public double IdleHotTemperature { get; set; } = 80;
    public int IdleHotSeconds { get; set; } = 30;
    public double BusyPercent { get; set; } = 95;
    public int BusySeconds { get; set; } = 8;
    public bool Notifications { get; set; } = true;
    public string[] SeenNotificationGroups { get; set; } = [];
    public int NotificationPolicyVersion { get; set; }
    public bool SmoothCharts { get; set; } = true;
    public int StorageLimitMb { get; set; } = 200;
    public int RetentionDays { get; set; } = 7;
    public void Validate()
    {
        IntervalSeconds = Math.Clamp(IntervalSeconds, 1, 10);
        HotTemperature = Math.Clamp(HotTemperature, 50, 110);
        IdleHotTemperature = Math.Clamp(IdleHotTemperature, 45, 105);
        HotSeconds = Math.Clamp(HotSeconds, 2, 600);
        IdleHotSeconds = Math.Clamp(IdleHotSeconds, 5, 600);
        BusyPercent = Math.Clamp(BusyPercent, 50, 100);
        BusySeconds = Math.Clamp(BusySeconds, 2, 600);
        StorageLimitMb = Math.Clamp(StorageLimitMb, 20, 2000);
        RetentionDays = Math.Clamp(RetentionDays, 1, 90);
        Language = Language == "en" ? "en" : "zh";
        Appearance = Appearance == "dark" ? "dark" : "mint";
        SeenNotificationGroups = (SeenNotificationGroups ?? []).Distinct().Take(20).ToArray();
    }
}
public static class NvidiaParser
{
    public static GpuReading[] Parse(string xml)
    {
        var root = XDocument.Parse(xml).Root ?? throw new FormatException("Empty NVIDIA XML");
        var driver = root.Element("driver_version")?.Value ?? "N/A";
        return root.Elements("gpu").Select((g, index) =>
        {
            string Get(string path) => path.Split('/').Aggregate((XElement?)g, (n, key) => n?.Element(key))?.Value ?? "N/A";
            double? Number(string path) => ParseNumber(Get(path));
            var reasons = g.Element("clocks_event_reasons") ?? g.Element("clocks_throttle_reasons");
            var active = reasons?.Elements().Where(x => x.Value.Trim() == "Active")
                .Select(x => x.Name.LocalName.Replace("clocks_event_reason_", "").Replace("clocks_throttle_reason_", ""))
                .Where(x => x != "gpu_idle").ToArray() ?? [];
            var counters = g.Element("clocks_event_reasons_counters")?.Elements()
                .Where(x => ParseNumber(x.Value).HasValue)
                .ToDictionary(x => x.Name.LocalName.Replace("clocks_event_reasons_counters_", ""), x => ParseNumber(x.Value)!.Value)
                ?? new Dictionary<string, double>();
            var pids = g.Element("processes")?.Elements("process_info")
                .Select(x => int.TryParse(x.Element("pid")?.Value, out var pid) ? pid : 0).Where(x => x > 0).Distinct().ToArray() ?? [];
            return new GpuReading(index, Get("product_name"), driver, Number("utilization/gpu_util"),
                Number("temperature/gpu_temp"), Number("gpu_power_readings/instant_power_draw") ?? Number("power_readings/power_draw"),
                Number("clocks/graphics_clock"), Number("fb_memory_usage/used"), Number("fb_memory_usage/total"),
                Get("performance_state"), active, counters, pids);
        }).ToArray();
    }
    public static double? ParseNumber(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var token = text.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];
        return double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) ? n : null;
    }
}
public static class JsonData
{
    public static readonly JsonSerializerOptions Options = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true };
    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);
}
