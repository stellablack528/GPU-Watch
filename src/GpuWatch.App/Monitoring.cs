using System.Diagnostics;
using System.Text;
using GpuWatch.Core;

namespace GpuWatch.App;

public static class ChildProcess
{
    public static ProcessStartInfo Info(string path, params string[] args)
    {
        var info = new ProcessStartInfo(path) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        return info;
    }
    public static async Task<string> Run(string path, CancellationToken token, params string[] args)
    {
        using var process = Process.Start(Info(path, args)) ?? throw new IOException("Cannot start collector");
        var output = process.StandardOutput.ReadToEndAsync(token);
        var errors = process.StandardError.ReadToEndAsync(token);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        try { await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false); }
        catch { try { process.Kill(true); } catch { } throw; }
        var text = await output.ConfigureAwait(false);
        await errors.ConfigureAwait(false); // Drained, but raw error text can contain private paths and is not persisted.
        if (process.ExitCode != 0) throw new IOException($"Collector exit {process.ExitCode}");
        return text;
    }
}
public sealed class MonitorService : IAsyncDisposable
{
    private readonly CancellationTokenSource stop = new();
    private readonly DataStore store;
    private readonly Func<Settings> settings;
    private readonly SampleWindow window = new();
    private Detector detector = new();
    private WindowsReading? windows;
    private Task? worker;
    private Task? bridge;
    private int manual;
    private bool wasPaused;
    public bool Paused { get; set; }
    public event Action<Sample, Alert[]>? Updated;
    public string? RecordingError { get; private set; }
    public MonitorService(DataStore store, Func<Settings> settings) { this.store = store; this.settings = settings; }
    public void Start() { bridge = Task.Run(WindowsLoop); worker = Task.Run(SampleLoop); }
    public void Capture() => Interlocked.Exchange(ref manual, 1);
    private async Task SampleLoop()
    {
        using var source = new NvidiaSource();
        while (!stop.IsCancellationRequested)
        {
            var timer = Stopwatch.StartNew();
            GpuReading[] gpus = [];
            string? error = null;
            var sensorSource = "NVML";
            try { (gpus, sensorSource) = await source.Read(stop.Token); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { break; }
            catch (Exception ex) { error = ex is OperationCanceledException ? "NVIDIA timeout" : $"NVIDIA unavailable ({ex.GetType().Name})"; }
            var time = DateTimeOffset.Now;
            var latestWindows = Volatile.Read(ref windows);
            var age = latestWindows == null ? (double?)null : Math.Max(0, (time - latestWindows.Time).TotalSeconds);
            var sample = new Sample(time, gpus, latestWindows, error, timer.Elapsed.TotalMilliseconds, age, sensorSource);
            window.Add(sample);
            if (Paused != wasPaused)
            {
                detector = new(); wasPaused = Paused;
                if (Paused) { try { store.FinishPending(); } catch (IOException) { } }
            }
            var alerts = Paused ? [] : detector.Evaluate(sample, settings()).ToArray();
            var capture = Interlocked.Exchange(ref manual, 0) == 1;
            if (capture) alerts = [.. alerts, new(time, "manual", -1, "User snapshot", "info")];
            try
            {
                if (!Paused || capture) store.Write(sample, alerts, window.Before(time));
                if (Paused && capture) store.FinishPending();
                RecordingError = null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { RecordingError = $"Recording failed ({ex.GetType().Name})"; }
            Updated?.Invoke(sample, alerts);
            var wait = Math.Max(200, settings().IntervalSeconds * 1000 - timer.Elapsed.TotalMilliseconds);
            try { await Task.Delay(TimeSpan.FromMilliseconds(wait), stop.Token); }
            catch (OperationCanceledException) { break; }
        }
    }
    private async Task WindowsLoop()
    {
        var collector = new NativeWindows();
        Task<WindowsReading>? pending = null;
        try
        {
            while (!stop.IsCancellationRequested)
            {
                var timer = Stopwatch.StartNew();
                try
                {
                    pending ??= Task.Run(collector.Read);
                    var reading = await pending.WaitAsync(TimeSpan.FromSeconds(4), stop.Token);
                    pending = null; Volatile.Write(ref windows, reading);
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested) { break; }
                catch (Exception ex)
                {
                    if (pending?.IsCompleted == true) pending = null;
                    Volatile.Write(ref windows, new(DateTimeOffset.Now, [], [], $"Windows counters unavailable ({ex.GetType().Name})", "PDH native"));
                }
                try { await Task.Delay(TimeSpan.FromMilliseconds(Math.Max(200, settings().IntervalSeconds * 1000 - timer.Elapsed.TotalMilliseconds)), stop.Token); }
                catch (OperationCanceledException) { break; }
            }
        }
        finally
        {
            if (pending is { IsCompleted: false }) _ = pending.ContinueWith(_ => collector.Dispose(), TaskScheduler.Default);
            else collector.Dispose();
        }
    }
    public async ValueTask DisposeAsync()
    {
        stop.Cancel();
        try { await Task.WhenAll(worker ?? Task.CompletedTask, bridge ?? Task.CompletedTask); } catch (OperationCanceledException) { }
        store.FinishPending();
        stop.Dispose();
    }
}
