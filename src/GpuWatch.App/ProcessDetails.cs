using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using GpuWatch.Core;

namespace GpuWatch.App;

public sealed class ProcessIdentity : IDisposable
{
    public required int Pid { get; init; }
    public required string Name { get; init; }
    public string? Path { get; init; }
    public DateTimeOffset? Started { get; init; }
    public string? Product { get; init; }
    public string? Description { get; init; }
    public string? Company { get; init; }
    public string? Version { get; init; }
    public string State { get; init; } = "running";
    public SafeProcessHandle? Handle { get; init; }
    public Icon? Icon { get; init; }
    public bool Exited => Handle is { IsInvalid: false, IsClosed: false } && ProcessDetailsReader.GetExitCodeProcess(Handle, out var code) && code != 259;
    public void Dispose() { Handle?.Dispose(); Icon?.Dispose(); }
}

public static class ProcessDetailsReader
{
    [DllImport("kernel32.dll", SetLastError = true)] private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageNameW(SafeProcessHandle process, uint flags, StringBuilder path, ref uint size);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetProcessTimes(SafeProcessHandle process, out long created, out long exited, out long kernel, out long user);
    [DllImport("kernel32.dll")] internal static extern bool GetExitCodeProcess(SafeProcessHandle process, out uint code);
    private sealed record FileDetails(string? Product, string? Description, string? Company, string? Version);
    private static readonly Dictionary<string, (DateTime Stamp, FileDetails Details)> cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object gate = new();
    public static bool MatchesSample(string expected, string actualPath, DateTimeOffset created, DateTimeOffset sampled) =>
        string.Equals(System.IO.Path.GetFileNameWithoutExtension(actualPath), expected.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? expected[..^4] : expected, StringComparison.OrdinalIgnoreCase) && created <= sampled;
    public static ProcessIdentity Read(int pid, string name, DateTimeOffset sampled)
    {
        var handle = OpenProcess(0x1000, false, pid); // Query-only; no elevation or VM read access.
        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastWin32Error(); handle.Dispose();
            return new() { Pid = pid, Name = name, State = error == 87 ? "exited" : "restricted" };
        }
        try
        {
            var path = new StringBuilder(32768); uint size = 32768;
            if (!QueryFullProcessImageNameW(handle, 0, path, ref size) || !GetProcessTimes(handle, out var created, out _, out _, out _))
            { handle.Dispose(); return new() { Pid = pid, Name = name, State = "restricted" }; }
            var file = path.ToString(); var started = new DateTimeOffset(DateTime.FromFileTimeUtc(created));
            if (!MatchesSample(name, file, started, sampled))
            { handle.Dispose(); return new() { Pid = pid, Name = name, State = "reused" }; }
            FileDetails? details = null; Icon? icon = null;
            // A network image can block file metadata/icon lookup. Keep those reads local.
            if (!file.StartsWith(@"\\", StringComparison.Ordinal))
            {
                try
                {
                    var stamp = File.GetLastWriteTimeUtc(file);
                    lock (gate)
                    {
                        if (cache.TryGetValue(file, out var entry) && entry.Stamp == stamp) details = entry.Details;
                        else
                        {
                            var info = FileVersionInfo.GetVersionInfo(file);
                            details = new(info.ProductName, info.FileDescription, info.CompanyName, info.FileVersion);
                            if (cache.Count >= 32) cache.Remove(cache.Keys.First());
                            cache[file] = (stamp, details);
                        }
                    }
                    icon = System.Drawing.Icon.ExtractAssociatedIcon(file);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.ComponentModel.Win32Exception) { }
            }
            return new() { Pid = pid, Name = name, Path = file, Started = started, Product = details?.Product,
                Description = details?.Description, Company = details?.Company, Version = details?.Version, Handle = handle, Icon = icon };
        }
        catch { handle.Dispose(); throw; }
    }
    public static (string Title, string Purpose) Describe(ProcessIdentity info, bool en)
    {
        if (info.Path != null && string.Equals(System.IO.Path.GetDirectoryName(info.Path), Environment.SystemDirectory, StringComparison.OrdinalIgnoreCase))
        {
            var known = info.Name.ToLowerInvariant() switch
            {
                "dwm" => ("桌面窗口管理器", "合成桌面、窗口和动画，绘制窗口时会使用 GPU。", "Desktop Window Manager", "Composes the desktop, windows and animations using the GPU."),
                "csrss" => ("Windows 客户端/服务器运行进程", "Windows 会话的系统组件，参与控制台与部分图形相关工作。", "Client Server Runtime Process", "A Windows session component involved in console and some graphics operations."),
                _ => default
            };
            if (known.Item1 != null) return en ? (known.Item3, known.Item4) : (known.Item1, known.Item2);
        }
        var title = string.IsNullOrWhiteSpace(info.Product) ? info.Name : info.Product;
        return (title!, !string.IsNullOrWhiteSpace(info.Description) ? info.Description! : en ? "Application details are shown below." : "可在下方查看此程序的文件信息与当前 GPU 活动。");
    }
    public static string ExplainEngine(string engine, bool en) => engine.ToUpperInvariant() switch
    {
        "3D" => en ? "3D: graphics rendering and window effects" : "3D：图形渲染与窗口效果",
        "COPY" => en ? "Copy: transfers data between memory resources" : "Copy：在内存资源之间搬运数据",
        "VIDEODECODE" or "VIDEO DECODE" => en ? "Video Decode: decodes video for playback" : "Video Decode：视频播放解码",
        "VIDEOENCODE" or "VIDEO ENCODE" => en ? "Video Encode: video recording or encoding" : "Video Encode：视频录制或编码",
        _ => en ? engine + ": GPU processing engine" : engine + "：GPU 处理引擎"
    };
}

public sealed class ProcessDetailsForm : Form
{
    public int? SelectedPid => selected?.Pid;
    public string? SelectedName => selected?.Name;
    public string? SelectedAdapter => selected?.Adapter;
    public DateTimeOffset? SelectedStarted => identity?.Started;
    public bool DetailsLoaded => identity != null;
    public event Action<int, string, string>? IdentityResolved;
    private readonly bool en;
    private readonly SemaphoreSlim readerGate;
    private CancellationTokenSource? request;
    private ProcessIdentity? identity;
    private Sample? latest;
    private EngineReading? selected;
    private readonly Label title = new(), purpose = new(), activity = new(), state = new();
    private readonly TextBox details = new();
    private readonly PictureBox picture = new();
    private readonly Button copy = new(), folder = new();
    private readonly Font headingFont = new("Segoe UI Semibold", 16);
    public ProcessDetailsForm(bool english, SemaphoreSlim readerGate)
    {
        en = english; this.readerGate = readerGate;
        Text = en ? "Process details · GPU Watch" : "进程详情 · GPU Watch";
        AutoScaleDimensions = new(96, 96); AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new(600, 660); MinimumSize = new(450, 460); StartPosition = FormStartPosition.CenterParent;
        BackColor = Theme.Background; ForeColor = Theme.Text; Font = new("Segoe UI", 10);
        MinimizeBox = false; MaximizeBox = false;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new(20), ColumnCount = 1, RowCount = 6 };
        foreach (var height in new[] { 72, 62, 30, 102 }) layout.RowStyles.Add(new(SizeType.Absolute, height));
        layout.RowStyles.Add(new(SizeType.Percent, 100)); layout.RowStyles.Add(new(SizeType.Absolute, 60));
        Controls.Add(layout);
        var header = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2 }; header.ColumnStyles.Add(new(SizeType.Absolute, 58)); header.ColumnStyles.Add(new(SizeType.Percent, 100));
        picture.Dock = DockStyle.Fill; picture.SizeMode = PictureBoxSizeMode.CenterImage; header.Controls.Add(picture, 0, 0);
        title.Dock = DockStyle.Fill; title.Font = headingFont; title.ForeColor = Theme.Blue; title.AutoEllipsis = true; title.TextAlign = ContentAlignment.MiddleLeft; header.Controls.Add(title, 1, 0); layout.Controls.Add(header, 0, 0);
        foreach (var label in new[] { purpose, state, activity }) { label.Dock = DockStyle.Fill; label.AutoEllipsis = true; label.ForeColor = Theme.Text; }
        state.ForeColor = Theme.Muted; activity.BackColor = Theme.Mint; activity.Padding = new(10);
        layout.Controls.Add(purpose, 0, 1); layout.Controls.Add(state, 0, 2); layout.Controls.Add(activity, 0, 3);
        details.Dock = DockStyle.Fill; details.Multiline = true; details.ReadOnly = true; details.ScrollBars = ScrollBars.Vertical;
        details.BackColor = Theme.Panel; details.ForeColor = Theme.Text; details.BorderStyle = BorderStyle.FixedSingle; layout.Controls.Add(details, 0, 4);
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, Padding = new(0, 8, 0, 0), Margin = Padding.Empty };
        copy.Text = en ? "Copy details" : "复制信息"; folder.Text = en ? "Open folder" : "打开所在文件夹";
        foreach (var button in new[] { copy, folder }) { button.AutoSize = true; button.BackColor = Theme.Panel; button.ForeColor = Theme.Text; button.FlatStyle = FlatStyle.Flat; buttons.Controls.Add(button); }
        copy.Click += (_, _) => { try { Clipboard.SetText(title.Text + "\r\n" + purpose.Text + "\r\n" + state.Text + "\r\n" + activity.Text + "\r\n" + details.Text); } catch (System.Runtime.InteropServices.ExternalException) { state.Text = en ? "Clipboard is busy; try again." : "剪贴板正在使用，请再试一次。"; } };
        folder.Click += (_, _) => { if (identity?.Path == null) return; try { Process.Start(new ProcessStartInfo("explorer.exe") { UseShellExecute = true, ArgumentList = { "/select,", identity.Path } }); } catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception) { state.Text = en ? "Folder is unavailable." : "文件位置暂不可用。"; } };
        layout.Controls.Add(buttons, 0, 5);
        Shown += (_, _) => { var area = Screen.FromControl(this).WorkingArea; Size = new(Math.Min(Width, area.Width - 24), Math.Min(Height, area.Height - 24)); };
        FormClosed += (_, _) => { request?.Cancel(); identity?.Dispose(); picture.Image?.Dispose(); headingFont.Dispose(); Font.Dispose(); };
    }
    public async void SelectProcess(EngineReading row, Sample sample)
    {
        request?.Cancel(); var cancellation = new CancellationTokenSource(); request = cancellation;
        selected = row; latest = sample; identity?.Dispose(); identity = null;
        picture.Image?.Dispose(); picture.Image = null;
        title.Text = row.Name; purpose.Text = en ? "Reading local application details…" : "正在读取本机程序信息…";
        state.Text = "PID " + row.Pid; details.Clear(); copy.Enabled = folder.Enabled = false; UpdateSample(sample);
        var entered = false;
        try
        {
            await readerGate.WaitAsync(cancellation.Token); entered = true;
            var result = await Task.Run(() => ProcessDetailsReader.Read(row.Pid, row.Name, sample.Windows?.Time ?? sample.Time));
            if (cancellation.IsCancellationRequested || IsDisposed) { result.Dispose(); return; }
            identity = result; var description = ProcessDetailsReader.Describe(result, en);
            if (result.State == "running" && !result.Exited) IdentityResolved?.Invoke(row.Pid, row.Name, description.Title);
            title.Text = description.Title; purpose.Text = description.Purpose;
            if (result.Icon != null) picture.Image = result.Icon.ToBitmap();
            string Value(string? value) => string.IsNullOrWhiteSpace(value) ? "—" : value;
            details.Text = $"{(en ? "Process" : "进程")}：{row.Name}.exe\r\nPID：{row.Pid}\r\n\r\n{(en ? "Publisher (file metadata)" : "发布者（文件信息）")}：{Value(result.Company)}\r\n{(en ? "Version" : "版本")}：{Value(result.Version)}\r\n{(en ? "Started" : "启动时间")}：{result.Started?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") ?? "—"}\r\n\r\n{(en ? "File location" : "文件位置")}：\r\n{Value(result.Path)}";
            copy.Enabled = true; folder.Enabled = result.Path != null; UpdateSample(latest ?? sample);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or ArgumentException or System.ComponentModel.Win32Exception)
        { if (!IsDisposed && !cancellation.IsCancellationRequested) { purpose.Text = en ? "Application details are unavailable." : "暂时无法读取程序详情。"; } }
        finally { if (entered) readerGate.Release(); cancellation.Dispose(); if (ReferenceEquals(request, cancellation)) request = null; }
    }
    public void UpdateSample(Sample sample, double? peak = null)
    {
        latest = sample; if (selected == null || IsDisposed) return;
        var exited = identity?.Exited == true || identity?.State is "exited" or "reused";
        state.Text = identity?.State == "restricted" ? (en ? "Limited access · PID " : "访问受限 · PID ") + selected.Pid :
            exited ? (en ? "Process ended · PID " : "进程已退出 · PID ") + selected.Pid : (en ? "Monitoring · PID " : "观察中 · PID ") + selected.Pid;
        var readings = sample.Windows is { Error: null } && sample.WindowsAgeSeconds <= 10 && !exited
            ? sample.Windows.Engines.Where(e => e.Pid == selected.Pid && e.Adapter == selected.Adapter && string.Equals(e.Name, selected.Name, StringComparison.OrdinalIgnoreCase)).ToArray() : [];
        var unavailable = sample.Windows is not { Error: null } || sample.WindowsAgeSeconds is null or > 10;
        var text = unavailable ? (en ? "GPU engine data unavailable" : "GPU 引擎数据暂不可用") : readings.Length == 0 ? (en ? "No GPU engine activity in this sample" : "本次未见 GPU 引擎活动") :
            string.Join("\r\n", readings.OrderByDescending(e => e.Usage).Take(3).Select(e => $"{e.Engine}   {e.Usage:F1}%   {ProcessDetailsReader.ExplainEngine(e.Engine, en)}"));
        activity.Text = text + "\r\n" + (en ? "1-minute peak " : "近一分钟引擎峰值 ") + (peak?.ToString("F1") ?? "—") + "%  ·  " + sample.Time.ToString("HH:mm:ss");
    }
}
