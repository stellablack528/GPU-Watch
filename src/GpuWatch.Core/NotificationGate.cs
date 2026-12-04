namespace GpuWatch.Core;

public static class NotificationGate
{
    public static string Group(string kind) => kind switch
    {
        "temperature" or "idle_hot" => "heat",
        "thermal_active" or "thermal_counter" => "thermal",
        "driver_event" => "driver",
        "counter_check" => "telemetry",
        _ => kind
    };
    // Persisted until the user resets notifications. Recording continues independently.
    public static Alert[] NewWarnings(IEnumerable<Alert> alerts, IEnumerable<string> seen)
    {
        var known = seen.ToHashSet(StringComparer.Ordinal);
        return alerts.Where(a => a.Severity == "warning" && known.Add(Group(a.Kind))).ToArray();
    }
}
