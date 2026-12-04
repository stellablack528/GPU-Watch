using GpuWatch.Core;

namespace GpuWatch.App;

// At most one native read is in flight. A stalled driver cannot create an unbounded
// queue of native calls; Windows engine/event collection remains independent.
public sealed class NvidiaSource : IDisposable
{
    private NativeNvidia? native;
    private Task<GpuReading[]>? pending;
    private DateTimeOffset retry;
    private readonly string smi = File.Exists(Path.Combine(Environment.SystemDirectory, "nvidia-smi.exe"))
        ? Path.Combine(Environment.SystemDirectory, "nvidia-smi.exe") : "nvidia-smi.exe";
    public async Task<(GpuReading[] Gpus, string Source)> Read(CancellationToken token)
    {
        if (pending != null || DateTimeOffset.Now >= retry)
        {
            pending ??= Task.Run(() => { native ??= new NativeNvidia(); return native.Read(); });
            try
            {
                var reading = await pending.WaitAsync(TimeSpan.FromSeconds(3), token);
                pending = null; return (reading, "NVML");
            }
            catch (TimeoutException) { throw new IOException("NVIDIA native read timed out"); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (ex is IOException or DllNotFoundException or EntryPointNotFoundException or MissingMethodException or BadImageFormatException or PlatformNotSupportedException)
            {
                pending = null; var old = native; native = null;
                if (old != null) _ = Task.Run(old.Dispose);
                retry = DateTimeOffset.Now.AddMinutes(1);
            }
        }
        return (NvidiaParser.Parse(await ChildProcess.Run(smi, token, "-q", "-x")), "NVIDIA-SMI fallback");
    }
    public void Dispose()
    {
        if (pending is { IsCompleted: false }) _ = pending.ContinueWith(_ => native?.Dispose(), TaskScheduler.Default);
        else { var old = native; if (old != null) _ = Task.Run(old.Dispose); }
    }
}
