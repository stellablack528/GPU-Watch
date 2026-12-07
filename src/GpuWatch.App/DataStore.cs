using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using GpuWatch.Core;

namespace GpuWatch.App;

public sealed class Incident
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];
    public DateTimeOffset TriggerTime { get; set; }
    public bool Complete { get; set; }
    public string? Note { get; set; }
    public Alert[] Alerts { get; set; } = [];
    public List<Sample> Samples { get; set; } = [];
    [JsonIgnore] public string? FilePath { get; set; }
    [JsonIgnore] public DateTimeOffset LastSaved { get; set; }
}
public sealed class DataStore : IDisposable
{
    public string Root { get; }
    private readonly string logs, incidents;
    private readonly object gate = new();
    private StreamWriter? writer;
    private string? currentPath;
    private readonly List<Incident> pending = [];
    private int writes;
    private long writtenBytes;
    public Settings Settings { get; private set; }
    public DataStore(string root)
    {
        Root = Path.GetFullPath(root);
        logs = Path.Combine(Root, "logs"); incidents = Path.Combine(Root, "incidents");
        Directory.CreateDirectory(logs); Directory.CreateDirectory(incidents);
        foreach (var directory in new[] { Root, logs, incidents })
            if (File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint)) throw new IOException("Recording directories must not be links.");
        Settings = LoadSettings();
        if (Settings.NotificationPolicyVersion < 1)
        {
            // Upgrade existing installations without re-notifying warnings already recorded there.
            Settings.SeenNotificationGroups = Settings.SeenNotificationGroups.Concat(ReadIncidents(false)
                .SelectMany(x => x.Value.Alerts).Where(a => a.Severity == "warning")
                .Select(a => NotificationGate.Group(a.Kind))).Distinct().ToArray();
            Settings.NotificationPolicyVersion = 1;
            SaveSettings(Settings);
        }
    }
    private Settings LoadSettings()
    {
        try { var settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(Path.Combine(Root, "settings.json")), JsonData.Options) ?? new(); settings.Validate(); return settings; }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new(); }
    }
    public void SaveSettings(Settings value)
    {
        value.Validate();
        AtomicWrite(Path.Combine(Root, "settings.json"), JsonData.Serialize(value));
        Settings = value;
    }
    private static void AtomicWrite(string path, string text)
    {
        var temp = path + ".tmp";
        File.WriteAllText(temp, text, new UTF8Encoding(false));
        File.Move(temp, path, true);
    }
    public void Write(Sample sample, Alert[] alerts, Sample[] before)
    {
        lock (gate)
        {
            if (writer == null || writtenBytes >= 5 * 1024 * 1024)
            {
                writer?.Dispose();
                currentPath = Path.Combine(logs, $"sample-{sample.Time:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}.jsonl");
                writer = new StreamWriter(new FileStream(currentPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read), new UTF8Encoding(false)) { AutoFlush = true };
                writtenBytes = 0;
            }
            var line = JsonData.Serialize(sample);
            writer.WriteLine(line); writtenBytes += Encoding.UTF8.GetByteCount(line) + Environment.NewLine.Length;
            // Save pre-trigger evidence immediately; a crash during the post-window still leaves it on disk.
            foreach (var incident in pending.ToArray())
            {
                if (sample.Time > incident.TriggerTime) incident.Samples.Add(sample);
                incident.Complete = sample.Time >= incident.TriggerTime.AddSeconds(30);
                if (incident.Complete || sample.Time - incident.LastSaved >= TimeSpan.FromSeconds(5))
                { SaveIncident(incident); incident.LastSaved = sample.Time; }
                if (incident.Complete) pending.Remove(incident);
            }
            if (alerts.Length > 0)
            {
                var incident = new Incident { TriggerTime = sample.Time, Alerts = alerts, Samples = before.ToList(), LastSaved = sample.Time };
                pending.Add(incident); SaveIncident(incident);
            }
            if (++writes % 50 == 1) Trim();
        }
    }
    private void SaveIncident(Incident incident) => AtomicWrite(Path.Combine(incidents, $"incident-{incident.TriggerTime:yyyyMMdd-HHmmss}-{incident.Id}.json"), JsonData.Serialize(incident));
    public void FinishPending()
    {
        lock (gate)
        {
            foreach (var item in pending) { item.Note = "Monitoring ended before the full post-trigger window."; SaveIncident(item); }
            pending.Clear();
        }
    }
    public (string Path, Incident Value)[] ReadIncidents(bool includeSamples = true)
    {
        lock (gate)
        {
            var result = new List<(string, Incident)>();
            foreach (var file in Directory.EnumerateFiles(incidents, "incident-*.json").OrderDescending().Take(100))
                try
                {
                    Incident? item;
                    if (includeSamples) item = JsonSerializer.Deserialize<Incident>(File.ReadAllText(file), JsonData.Options);
                    else
                    {
                        // The list/migration needs only metadata; don't inflate 100 full replay windows.
                        using var stream = File.OpenRead(file); using var doc = JsonDocument.Parse(stream); var root = doc.RootElement;
                        item = new Incident { Id = root.GetProperty("id").GetString() ?? "", TriggerTime = root.GetProperty("triggerTime").GetDateTimeOffset(),
                            Complete = root.GetProperty("complete").GetBoolean(), Alerts = root.GetProperty("alerts").Deserialize<Alert[]>(JsonData.Options) ?? [] };
                    }
                    if (item != null) { item.FilePath = file; result.Add((file, item)); }
                }
                catch (Exception e) when (e is IOException or JsonException or KeyNotFoundException or FormatException or InvalidOperationException) { }
            return result.ToArray();
        }
    }
    public Incident LoadIncident(Incident item)
    {
        var path = item.FilePath;
        if (path == null || Path.GetDirectoryName(Path.GetFullPath(path)) != incidents || !Path.GetFileName(path).StartsWith("incident-")) return item;
        lock (gate)
        {
            try { return JsonSerializer.Deserialize<Incident>(File.ReadAllText(path), JsonData.Options) ?? item; }
            catch (Exception ex) when (ex is IOException or JsonException) { return item; }
        }
    }
    private IEnumerable<string> OwnedFiles() => Directory.EnumerateFiles(logs, "sample-*.jsonl").Concat(Directory.EnumerateFiles(incidents, "incident-*.json"));
    private void Trim()
    {
        var files = OwnedFiles().Select(p => new FileInfo(p)).OrderBy(f => f.LastWriteTimeUtc).ToArray();
        long total = files.Sum(f => f.Length);
        var activeIncidents = pending.Select(x => x.Id).ToHashSet();
        foreach (var file in files)
        {
            if (file.FullName == currentPath || activeIncidents.Any(id => file.Name.Contains(id))) continue;
            if (file.LastWriteTimeUtc >= DateTime.UtcNow.AddDays(-Settings.RetentionDays) && total <= Settings.StorageLimitMb * 1024L * 1024) continue;
            // Only app-owned flat files; never follow directory links or remove user-selected files.
            if (file.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
            total -= file.Length; file.Delete();
        }
    }
    public void Export(string destination)
    {
        if (Path.GetFullPath(destination).StartsWith(Root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Choose an export location outside the data folder.");
        string[] paths;
        lock (gate) { writer?.Flush(); paths = OwnedFiles().ToArray(); }
        using var zip = ZipFile.Open(destination, ZipArchiveMode.Create);
        using (var config = new StreamWriter(zip.CreateEntry("settings.json").Open(), Encoding.UTF8)) config.Write(JsonData.Serialize(Settings));
        foreach (var file in paths)
        {
            lock (gate)
            {
                if (!File.Exists(file)) continue;
                var name = Path.GetFileName(Path.GetDirectoryName(file)) + "/" + Path.GetFileName(file);
                var entry = zip.CreateEntry(name, CompressionLevel.Fastest);
                using var output = entry.Open();
                using var input = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                input.CopyTo(output);
            }
        }
        using var summary = new StreamWriter(zip.CreateEntry("README.txt").Open(), Encoding.UTF8);
        summary.WriteLine("GPU Watch 0.3.2 | Local diagnostic export\nContains timestamps, process names/PIDs, GPU model and driver versions, sampled GPU engines and incident windows.\nNo full process paths, command lines, usernames, screenshots, machine name or GPU UUIDs are included in samples or exports. Process names may still reveal which applications you use.\nWindows engine counters cover all adapters. Thermal counters use microseconds; sensorSource identifies NVML or the NVIDIA-SMI fallback.\nIncomplete incidents have complete=false. Raw samples remain in logs; incident post-windows checkpoint every five seconds.\nReview before sharing publicly.");
    }
    public void Dispose() { lock (gate) { writer?.Dispose(); writer = null; } }
}
