namespace GpuWatch.Core;

// Evidence-based signals, not diagnoses. A sustained high load can be entirely normal.
public sealed class Detector
{
    private readonly Dictionary<string, DateTimeOffset> since = [];
    private readonly Dictionary<string, DateTimeOffset> emitted = [];
    private readonly Dictionary<int, (DateTimeOffset Time, GpuReading Gpu)> previous = [];
    private readonly HashSet<string> eventIds = [];
    private readonly HashSet<string> sustainedEmitted = [];
    private bool eventBaseline;
    private DateTimeOffset? lastSample;
    public IReadOnlyList<Alert> Evaluate(Sample sample, Settings settings)
    {
        var result = new List<Alert>();
        // Gaps, collector failure, suspend and resume must not count as sustained load.
        if (lastSample is { } last && (sample.Time - last).TotalSeconds > Math.Max(8, settings.IntervalSeconds * 3))
        { since.Clear(); sustainedEmitted.Clear(); previous.Clear(); }
        lastSample = sample.Time;
        if (sample.Error != null || sample.Gpus.Length == 0) { since.Clear(); sustainedEmitted.Clear(); previous.Clear(); }
        foreach (var g in sample.Gpus)
        {
            void Sustained(string kind, bool condition, int seconds, string detail, string severity)
            {
                var key = $"{g.Index}:{kind}";
                if (!condition) { since.Remove(key); sustainedEmitted.Remove(key); return; }
                if (!since.TryGetValue(key, out var start)) since[key] = start = sample.Time;
                if ((sample.Time - start).TotalSeconds >= seconds && !sustainedEmitted.Contains(key))
                { Emit(kind, detail, severity); sustainedEmitted.Add(key); }
            }
            void Emit(string kind, string detail, string severity)
            {
                var key = $"{g.Index}:{kind}";
                if (emitted.TryGetValue(key, out var time) && (sample.Time - time).TotalSeconds < 60) return;
                emitted[key] = sample.Time;
                result.Add(new(sample.Time, kind, g.Index, detail, severity));
            }
            Sustained("temperature", g.Temperature >= settings.HotTemperature, settings.HotSeconds,
                $"{g.Temperature:F0} °C / ≥{settings.HotTemperature:F0} °C · {settings.HotSeconds}s", "warning");
            Sustained("idle_hot", g.Temperature >= settings.IdleHotTemperature && g.Load is >= 0 and < 15,
                settings.IdleHotSeconds, $"{g.Temperature:F0} °C · GPU {g.Load:F0}% · {settings.IdleHotSeconds}s", "warning");
            Sustained("busy", g.Load >= settings.BusyPercent, settings.BusySeconds,
                $"GPU {g.Load:F0}% · {settings.BusySeconds}s", "info");
            if (g.ActiveReasons.Any(x => x.Contains("thermal"))) Emit("thermal_active", string.Join(", ", g.ActiveReasons), "warning");
            if (previous.TryGetValue(g.Index, out var prev) && prev.Gpu.Name == g.Name && prev.Gpu.Driver == g.Driver)
            {
                var elapsed = (sample.Time - prev.Time).TotalSeconds;
                foreach (var counter in g.Counters.Where(x => x.Key.Contains("therm")))
                {
                    if (!prev.Gpu.Counters.TryGetValue(counter.Key, out var old) || counter.Value <= old) continue;
                    var delta = (counter.Value - old) / 1_000_000;
                    // Counter resets never produce negative durations or inferred continuous throttling.
                    var kind = delta > Math.Max(1, elapsed) * 1.5 ? "counter_check" : "thermal_counter";
                    Emit(kind, $"{counter.Key}: +{delta:F2}s / {elapsed:F2}s; instant={string.Join(',', g.ActiveReasons)}", "warning");
                }
            }
            previous[g.Index] = (sample.Time, g);
        }
        foreach (var missing in previous.Keys.Where(id => !sample.Gpus.Any(g => g.Index == id)).ToArray())
        {
            previous.Remove(missing);
            foreach (var key in since.Keys.Where(k => k.StartsWith($"{missing}:")).ToArray()) since.Remove(key);
        }
        // Baseline driver events are history only; notify only newly occurring events near collection time.
        foreach (var e in sample.Windows?.Events ?? [])
            if (eventIds.Add($"{e.Provider}:{e.RecordId}") && eventBaseline && e.Time >= sample.Time.AddSeconds(-30) && e.Time <= sample.Time)
                result.Add(new(e.Time, "driver_event", -1, $"{e.Provider} / {e.Id} · {e.Summary}", "warning"));
        if (sample.Windows != null) eventBaseline = true;
        if (eventIds.Count > 2000) { eventIds.Clear(); }
        return result;
    }
}
public sealed class SampleWindow
{
    private readonly Queue<Sample> samples = new();
    public void Add(Sample sample)
    {
        samples.Enqueue(sample);
        while (samples.TryPeek(out var first) && first.Time < sample.Time.AddSeconds(-120)) samples.Dequeue();
    }
    public Sample[] Before(DateTimeOffset time) => samples.Where(x => x.Time >= time.AddSeconds(-60) && x.Time <= time).ToArray();
    public Sample[] All => samples.ToArray();
}
