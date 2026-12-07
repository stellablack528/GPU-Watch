using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Text;
using System.Text.Json;
using GpuWatch.Core;

namespace GpuWatch.App;

public static class Theme
{
    public static Color Background = Color.FromArgb(242, 248, 243), Panel = Color.White,
        Text = Color.FromArgb(31, 65, 52), Muted = Color.FromArgb(94, 118, 105),
        Blue = Color.FromArgb(34, 139, 103), Amber = Color.FromArgb(172, 111, 35), Green = Color.FromArgb(45, 139, 98),
        Line = Color.FromArgb(218, 233, 222), Mint = Color.FromArgb(226, 243, 232);
    public static void Apply(string style)
    {
        if (style == "dark")
        {
            Background = Color.FromArgb(15, 23, 34); Panel = Color.FromArgb(25, 36, 51);
            Text = Color.FromArgb(233, 241, 246); Muted = Color.FromArgb(158, 178, 194);
            Blue = Color.FromArgb(111, 222, 173); Green = Color.FromArgb(111, 222, 173);
            Amber = Color.FromArgb(255, 192, 102); Line = Color.FromArgb(51, 69, 86); Mint = Color.FromArgb(37, 67, 61);
        }
        else
        {
            Background = Color.FromArgb(242, 248, 243); Panel = Color.White; Text = Color.FromArgb(31, 65, 52);
            Muted = Color.FromArgb(82, 108, 94); Blue = Color.FromArgb(28, 125, 89); Green = Color.FromArgb(35, 128, 85);
            Amber = Color.FromArgb(165, 101, 24); Line = Color.FromArgb(218, 233, 222); Mint = Color.FromArgb(226, 243, 232);
        }
    }
}
public sealed class MainForm : Form
{
    private readonly DataStore store;
    private readonly MonitorService monitor;
    private readonly NotifyIcon tray;
    private Settings settings;
    private Sample? latest;
    private readonly List<Sample> history = [];
    private readonly Dictionary<string, string> adapters = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, (string Identity, double Counter, double Total)> thermalTotals = [];
    private readonly Dictionary<int, double> thermalIncrements = [];
    private readonly Dictionary<string, DriverEvent> driverHistory = [];
    private Label status = null!, footer = null!, processCaption = null!, gpuName = null!;
    private Label riskTitle = null!, riskDetail = null!;
    private ComboBox gpuPicker = null!;
    private Label[] values = [], cardNotes = [];
    private DataGridView processGrid = null!, incidentGrid = null!, driverGrid = null!;
    private TimelineChart liveChart = null!, replayChart = null!;
    private TextBox incidentDetail = null!;
    private TabControl tabs = null!;
    private Button pause = null!;
    private bool rebuilding, closing, incidentsDirty = true;
    private ProcessDetailsForm? processDetails;
    private readonly SemaphoreSlim processReaderGate = new(1, 1);
    private readonly Dictionary<(int Pid, string Name), string> processLabels = [];
    private int selectedGpu;
    private DateTimeOffset started = DateTimeOffset.Now;
    private readonly ToolTip tips = new() { AutoPopDelay = 15000 };
    private readonly Dictionary<(float Size, bool Bold), Font> fonts = [];
    private Font UiFont(float size, bool bold = false)
    {
        var key = (size, bold);
        if (!fonts.TryGetValue(key, out var font)) fonts[key] = font = new Font(bold ? "Segoe UI Semibold" : "Segoe UI", size);
        return font;
    }
    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing) { foreach (var font in fonts.Values) font.Dispose(); fonts.Clear(); }
    }
    public MainForm(DataStore store)
    {
        this.store = store; settings = store.Settings;
        Theme.Apply(settings.Appearance);
        Text = "GPU Watch"; AutoScaleMode = AutoScaleMode.None;
        StartPosition = FormStartPosition.CenterScreen; BackColor = Theme.Background; ForeColor = Theme.Text;
        Font = UiFont(10); Icon = MakeIcon();
        tray = new NotifyIcon { Icon = Icon, Text = "GPU Watch", Visible = true };
        tray.DoubleClick += (_, _) => Restore();
        var menu = new ContextMenuStrip();
        menu.Items.Add("Open / 打开", null, (_, _) => Restore());
        menu.Items.Add("Snapshot / 保存快照", null, (_, _) => monitor?.Capture());
        menu.Items.Add("Exit / 退出", null, (_, _) => Close());
        tray.ContextMenuStrip = menu;
        monitor = new(store, () => settings);
        monitor.Updated += (sample, alerts) =>
        {
            if (IsDisposed || closing || !IsHandleCreated) return;
            try { BeginInvoke(() => Received(sample, alerts)); } catch (InvalidOperationException) { }
        };
        Load += (_, _) =>
        {
            var area = Screen.FromControl(this).WorkingArea;
            Size = new(Math.Min(D(1180), area.Width - D(24)), Math.Min(D(890), area.Height - D(28)));
            MinimumSize = new(Math.Min(D(980), area.Width - D(24)), Math.Min(D(700), area.Height - D(28)));
            CenterToScreen(); Build();
        };
        DpiChanged += (_, _) => Build();
        Shown += (_, _) => monitor.Start();
        FormClosing += async (_, e) =>
        {
            if (closing) return;
            e.Cancel = true; closing = true; Enabled = false;
            tray.Visible = false;
            try { await monitor.DisposeAsync(); } catch (Exception) { }
            BeginInvoke(Close);
        };
        FormClosed += (_, _) => { tray.Dispose(); tips.Dispose(); };
        Resize += (_, _) => { liveChart?.RefreshAnimation(); replayChart?.RefreshAnimation(); RefreshVisible(); };
        VisibleChanged += (_, _) => RefreshVisible();
    }
    private string L(string zh, string en) => settings.Language == "en" ? en : zh;
    private int D(int value) => (int)Math.Round(value * DeviceDpi / 96.0);
    private static Icon MakeIcon()
    {
        using var bitmap = new Bitmap(32, 32);
        using var g = Graphics.FromImage(bitmap);
        g.Clear(Theme.Panel); using var pen = new Pen(Theme.Blue, 3);
        g.DrawRectangle(pen, 7, 7, 18, 18); g.DrawLines(pen, [new(10, 20), new(14, 13), new(18, 19), new(23, 11)]);
        var handle = bitmap.GetHicon();
        try { return (Icon)Icon.FromHandle(handle).Clone(); }
        finally { DestroyIcon(handle); }
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);
    private Label LabelFor(string text, float size = 10, Color? color = null) => new()
    { Text = text, ForeColor = color ?? Theme.Text, AutoSize = false, AutoEllipsis = true, Font = UiFont(size), TextAlign = ContentAlignment.MiddleLeft, Dock = DockStyle.Fill, Margin = Padding.Empty };
    private Button ButtonFor(string text, Action action, bool primary = false)
    {
        var button = new Button { Text = text, AutoSize = true, MinimumSize = new(0, D(35)), Padding = new(D(13), D(5), D(13), D(5)),
            Font = UiFont(9), Margin = new(D(4), 0, 0, 0),
            FlatStyle = FlatStyle.Flat, BackColor = primary ? Theme.Blue : Theme.Panel,
            ForeColor = primary ? (settings.Appearance == "dark" ? Theme.Background : Color.White) : Theme.Text, Cursor = Cursors.Hand };
        button.FlatAppearance.BorderColor = Theme.Line;
        button.Click += (_, _) => action(); return button;
    }
    private static DataGridView Grid()
    {
        var grid = new DataGridView { Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false,
            AllowUserToDeleteRows = false, AllowUserToResizeRows = false, RowHeadersVisible = false,
            BackgroundColor = Theme.Panel, BorderStyle = BorderStyle.None, GridColor = Theme.Line,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            MultiSelect = false, EnableHeadersVisualStyles = false, ColumnHeadersHeight = 34,
            CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
            ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None,
            DefaultCellStyle = new() { BackColor = Theme.Panel, ForeColor = Theme.Text, SelectionBackColor = Theme.Mint, SelectionForeColor = Theme.Text, Padding = new(9, 0, 0, 0) },
            ColumnHeadersDefaultCellStyle = new() { BackColor = Theme.Mint, ForeColor = Theme.Muted }, RowTemplate = { Height = 34 } };
        return grid;
    }
    private void Build()
    {
        processDetails?.Close(); processDetails = null;
        rebuilding = true;
        Theme.Apply(settings.Appearance); BackColor = Theme.Background; ForeColor = Theme.Text;
        var tabIndex = tabs?.SelectedIndex ?? 0;
        SuspendLayout();
        foreach (Control old in Controls.Cast<Control>().ToArray()) { Controls.Remove(old); old.Dispose(); }
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new(D(22), D(14), D(22), D(10)), ColumnCount = 1, RowCount = 4 };
        layout.RowStyles.Add(new(SizeType.Absolute, D(62))); layout.RowStyles.Add(new(SizeType.Absolute, D(36)));
        layout.RowStyles.Add(new(SizeType.Percent, 100)); layout.RowStyles.Add(new(SizeType.Absolute, D(30)));
        Controls.Add(layout);
        var header = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        header.ColumnStyles.Add(new(SizeType.Percent, 100)); header.ColumnStyles.Add(new(SizeType.AutoSize));
        var branding = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 1, ColumnCount = 1, Margin = Padding.Empty };
        branding.RowStyles.Add(new(SizeType.Percent, 100));
        var name = LabelFor("GPU WATCH", 19, Theme.Blue); name.Font = UiFont(19, true);
        branding.Controls.Add(name, 0, 0);
        header.Controls.Add(branding, 0, 0);
        var actions = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Anchor = AnchorStyles.Right,
            FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Margin = new(0, D(10), 0, D(10)) };
        var lang = new ComboBox { Width = D(110), DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat,
            Font = UiFont(9), BackColor = Theme.Panel, ForeColor = Theme.Text, Margin = new(D(7), D(5), 0, 0) };
        lang.Items.AddRange(["简体中文", "English"]); lang.SelectedIndex = settings.Language == "en" ? 1 : 0;
        lang.SelectedIndexChanged += (_, _) => { if (rebuilding) return; var next = CloneSettings(); next.Language = lang.SelectedIndex == 1 ? "en" : "zh"; ApplySettings(next); Build(); };
        actions.Controls.Add(lang);
        var appearance = new ComboBox { Width = D(132), DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat,
            Font = UiFont(9), BackColor = Theme.Panel, ForeColor = Theme.Text, Margin = new(D(7), D(5), 0, 0) };
        appearance.Items.AddRange([L("薄荷绿", "Mint light"), L("经典深色", "Classic dark")]);
        appearance.SelectedIndex = settings.Appearance == "dark" ? 1 : 0;
        appearance.SelectedIndexChanged += (_, _) => { if (rebuilding) return; var next = CloneSettings(); next.Appearance = appearance.SelectedIndex == 1 ? "dark" : "mint"; ApplySettings(next); Build(); };
        actions.Controls.Add(appearance);
        actions.Controls.Add(ButtonFor(L("后台监测", "To tray"), () => { Hide(); tray.ShowBalloonTip(2000, "GPU Watch", L("仍在本地记录；双击托盘图标打开。", "Still recording locally. Double-click the tray icon to open."), ToolTipIcon.Info); }));
        actions.Controls.Add(ButtonFor(L("保存快照", "Snapshot"), () => monitor.Capture(), true));
        pause = ButtonFor(monitor.Paused ? L("恢复记录", "Resume log") : L("暂停记录", "Pause log"), () =>
        { monitor.Paused = !monitor.Paused; pause.Text = monitor.Paused ? L("恢复记录", "Resume log") : L("暂停记录", "Pause log"); });
        actions.Controls.Add(pause); header.Controls.Add(actions, 1, 0); layout.Controls.Add(header, 0, 0);
        status = LabelFor(L("正在连接本地监测源…", "Connecting local collectors…"), 10, Theme.Green); layout.Controls.Add(status, 0, 1);
        tabs = new TabControl { Dock = DockStyle.Fill, Padding = new(D(18), D(8)), Font = UiFont(10), DrawMode = TabDrawMode.OwnerDrawFixed };
        tabs.DrawItem += (_, e) =>
        {
            using var background = new SolidBrush(Theme.Panel); e.Graphics.FillRectangle(background, e.Bounds);
            TextRenderer.DrawText(e.Graphics, tabs.TabPages[e.Index].Text, tabs.Font, e.Bounds,
                tabs.SelectedIndex == e.Index ? Theme.Blue : Theme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        };
        var overview = Page(L("实时概览", "Live overview"));
        var replay = Page(L("事件回放", "Incident replay"));
        var config = Page(L("设置与导出", "Settings & export"));
        var drivers = Page(L("驱动记录", "Driver history"));
        tabs.TabPages.AddRange([overview, replay, config, drivers]);
        BuildOverview(overview); BuildReplay(replay); BuildSettings(config);
        BuildDriverHistory(drivers);
        tabs.SelectedIndex = Math.Min(tabIndex, 3); layout.Controls.Add(tabs, 0, 2);
        footer = LabelFor(L("本地记录 · 不上传 · 不改显卡设置 · 关闭窗口即退出", "Local only · No uploads · No GPU settings changed · Close window to exit"), 9, Theme.Muted);
        layout.Controls.Add(footer, 0, 3);
        rebuilding = false; ResumeLayout();
        tabs.SelectedIndexChanged += (_, _) => RefreshVisible();
        if (latest != null) Render(latest);
        RefreshIncidents();
    }
    private void RefreshVisible()
    {
        if (rebuilding || closing || !Visible || WindowState == FormWindowState.Minimized || latest == null || tabs == null) return;
        Render(latest);
        if (tabs.SelectedIndex == 1 && incidentsDirty) RefreshIncidents();
        if (tabs.SelectedIndex == 3) RenderDriverHistory();
    }
    private TabPage Page(string title) => new(title) { BackColor = Theme.Background, ForeColor = Theme.Text, Padding = new(D(10)) };
    private void BuildOverview(TabPage page)
    {
        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        page.Controls.Add(scroll);
        var layout = new TableLayoutPanel { Dock = DockStyle.Top, RowCount = 6, ColumnCount = 1, Height = D(660), MinimumSize = new(0, D(650)) };
        void FitOverview() { layout.Height = Math.Max(D(650), scroll.ClientSize.Height); }
        scroll.ClientSizeChanged += (_, _) => FitOverview();
        foreach (var height in new[] { 42, 142, 60, 215, 40 }) layout.RowStyles.Add(new(SizeType.Absolute, D(height)));
        layout.RowStyles.Add(new(SizeType.Percent, 100)); scroll.Controls.Add(layout);
        var bar = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        bar.ColumnStyles.Add(new(SizeType.Absolute, D(105))); bar.ColumnStyles.Add(new(SizeType.Percent, 100));
        gpuPicker = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = D(90), FlatStyle = FlatStyle.Flat, BackColor = Theme.Panel, ForeColor = Theme.Text, Location = new(0, D(6)) };
        gpuPicker.SelectedIndexChanged += (_, _) => { if (gpuPicker.SelectedIndex >= 0) selectedGpu = gpuPicker.SelectedIndex; if (latest != null) RenderValues(latest); };
        gpuName = LabelFor(L("正在读取显卡数据…", "Reading GPU data…"), 10, Theme.Muted);
        gpuName.Dock = DockStyle.Fill;
        bar.Controls.Add(gpuPicker, 0, 0); bar.Controls.Add(gpuName, 1, 0); layout.Controls.Add(bar, 0, 0);
        var cards = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1 };
        values = new Label[4]; cardNotes = new Label[4];
        var titles = new[] { L("GPU 利用率", "GPU UTILIZATION"), L("核心温度", "CORE TEMPERATURE"), L("专用显存", "DEDICATED VRAM"), L("功耗与频率", "POWER & CLOCK") };
        for (var i = 0; i < 4; i++)
        {
            cards.ColumnStyles.Add(new(SizeType.Percent, 25));
            var surface = new SoftPanel { Dock = DockStyle.Fill, BackColor = Theme.Background, Margin = new(0, D(3), i == 3 ? 0 : D(12), D(12)), Padding = new(D(15), D(10), D(12), D(10)) };
            var card = new TableLayoutPanel { Dock = DockStyle.Fill, BackColor = Theme.Panel, Margin = Padding.Empty, ColumnCount = 1, RowCount = 3 };
            card.ColumnStyles.Add(new(SizeType.Percent, 100));
            card.RowStyles.Add(new(SizeType.Absolute, D(24))); card.RowStyles.Add(new(SizeType.Percent, 100)); card.RowStyles.Add(new(SizeType.Absolute, D(25)));
            card.Controls.Add(LabelFor(titles[i], 9, Theme.Muted), 0, 0);
            values[i] = LabelFor("—", i == 2 ? 24 : 30, i == 1 ? Theme.Amber : Theme.Blue);
            values[i].Font = UiFont(i == 2 ? 24 : 30, true);
            card.Controls.Add(values[i], 0, 1);
            cardNotes[i] = LabelFor(L("尚无读数", "No reading yet"), 8.5f, Theme.Muted); card.Controls.Add(cardNotes[i], 0, 2);
            surface.Controls.Add(card); cards.Controls.Add(surface, i, 0);
        }
        cardNotes[3].Font = UiFont(10, true);
        layout.Controls.Add(cards, 0, 1);
        var risk = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1, Padding = new(D(12), 0, D(8), D(5)), BackColor = Theme.Mint, Margin = new(0, 0, 0, D(9)) };
        risk.RowStyles.Add(new(SizeType.Percent, 50)); risk.RowStyles.Add(new(SizeType.Percent, 50));
        riskTitle = LabelFor(L("风险观察", "Risk watch"), 10, Theme.Blue); riskTitle.Font = UiFont(10, true);
        riskDetail = LabelFor(L("正在建立本次监测基线…", "Establishing this session's baseline…"), 9, Theme.Muted);
        risk.Controls.Add(riskTitle, 0, 0); risk.Controls.Add(riskDetail, 0, 1); layout.Controls.Add(risk, 0, 2);
        liveChart = new() { Dock = DockStyle.Fill, BackColor = Theme.Panel, ForeColor = Theme.Muted }; layout.Controls.Add(liveChart, 0, 3);
        processCaption = LabelFor(L("进程明细 · 各 GPU 引擎实时占用", "Process detail · Live GPU engine usage"), 9, Theme.Muted);
        layout.Controls.Add(processCaption, 0, 4);
        tips.SetToolTip(processCaption, L("按本次采样的引擎占用降序排列。适配器字母对应本次会话中的分组。", "Sorted by sampled engine usage. Adapter letters identify groups in this session."));
        processGrid = Grid();
        foreach (var title in new[] { L("进程", "Process"), "PID", L("适配器", "Adapter"), L("GPU 引擎", "GPU engine"), L("引擎占用", "Engine use") }) processGrid.Columns.Add(title, title);
        processGrid.Columns[0].FillWeight = 140; processGrid.Columns[1].FillWeight = 55;
        processGrid.RowTemplate.Height = D(44);
        processGrid.Columns[0].DefaultCellStyle.WrapMode = DataGridViewTriState.True;
        processGrid.CellClick += (_, e) => { if (e.RowIndex >= 0 && processGrid.Rows[e.RowIndex].Tag is EngineReading row) OpenProcessDetails(row); };
        processGrid.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter && processGrid.CurrentRow?.Tag is EngineReading row) { e.Handled = e.SuppressKeyPress = true; OpenProcessDetails(row); } };
        tips.SetToolTip(processGrid, L("点击进程查看软件信息与 GPU 活动", "Click a process for application details and GPU activity"));
        layout.Controls.Add(processGrid, 0, 5);
    }
    private void OpenProcessDetails(EngineReading row)
    {
        if (latest == null) return;
        if (processDetails == null || processDetails.IsDisposed)
        {
            processDetails = new(settings.Language == "en", processReaderGate) { Icon = Icon };
            processDetails.IdentityResolved += (pid, name, label) =>
            {
                if (processLabels.Count >= 32) processLabels.Clear();
                processLabels[(pid, name)] = label;
            };
            processDetails.Show(this);
        }
        processDetails.SelectProcess(row, latest); processDetails.Activate();
    }
    private void BuildReplay(TabPage page)
    {
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = D(45) };
        bar.Controls.Add(ButtonFor(L("刷新事件", "Refresh incidents"), RefreshIncidents));
        bar.Controls.Add(ButtonFor(L("导出诊断 ZIP", "Export diagnostics"), Export));
        var split = new SplitContainer { Dock = DockStyle.Fill, BackColor = Theme.Line, SplitterWidth = 6, FixedPanel = FixedPanel.Panel1 };
        split.Size = new(D(1000), D(500)); split.SplitterDistance = D(390);
        incidentGrid = Grid();
        foreach (var title in new[] { L("时间", "Time"), L("事件", "Signal"), L("窗口", "Window") }) incidentGrid.Columns.Add(title, title);
        incidentGrid.Columns[0].FillWeight = 75; incidentGrid.Columns[1].FillWeight = 120; incidentGrid.Columns[2].FillWeight = 65;
        incidentGrid.SelectionChanged += (_, _) => ShowIncident(); split.Panel1.Controls.Add(incidentGrid);
        replayChart = new() { Dock = DockStyle.Top, Height = D(240), BackColor = Theme.Panel };
        incidentDetail = new TextBox { Multiline = true, ReadOnly = true, Dock = DockStyle.Fill, BorderStyle = BorderStyle.None,
            ScrollBars = ScrollBars.Vertical, BackColor = Theme.Panel, ForeColor = Theme.Text, Font = UiFont(10) };
        split.Panel2.Controls.Add(incidentDetail); split.Panel2.Controls.Add(replayChart);
        page.Controls.Add(split); page.Controls.Add(bar);
    }
    private void BuildSettings(TabPage page)
    {
        var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new(D(12)) };
        page.Controls.Add(flow);
        var explanation = LabelFor(L("调整风险阈值、通知方式和记录容量。异常会保留前后变化、驱动事件与进程明细。", "Configure risk thresholds, notifications and recording storage. Incidents retain trends, driver events and process details."), 10, Theme.Muted);
        explanation.Dock = DockStyle.None; explanation.Size = new(D(950), D(48)); flow.Controls.Add(explanation);
        NumericUpDown Input(string title, double value, int min, int max, string suffix)
        {
            var row = new Panel { Width = D(950), Height = D(42) };
            var label = LabelFor(title); label.Dock = DockStyle.None; label.Size = new(D(320), D(35));
            var input = new NumericUpDown { Minimum = min, Maximum = max, Value = (decimal)value, Location = new(D(330), D(5)), Width = D(85), BackColor = Theme.Panel, ForeColor = Theme.Text };
            var unit = LabelFor(suffix, 9, Theme.Muted); unit.Dock = DockStyle.None; unit.Location = new(D(430), 0); unit.Size = new(D(500), D(35));
            row.Controls.AddRange([label, input, unit]); flow.Controls.Add(row); return input;
        }
        var interval = Input(L("NVIDIA 采样间隔", "NVIDIA sample interval"), settings.IntervalSeconds, 1, 10, L("秒 · Windows 计数约 2–5 秒独立更新", "seconds · Windows counters refresh independently (~2–5s)"));
        var hot = Input(L("高温提醒阈值", "High-temperature threshold"), settings.HotTemperature, 50, 110, "°C");
        var hotSeconds = Input(L("高温持续时间", "High-temperature duration"), settings.HotSeconds, 2, 600, L("秒", "seconds"));
        var idle = Input(L("低负载高温阈值", "Low-load hot threshold"), settings.IdleHotTemperature, 45, 105, L("°C · GPU < 15% 时", "°C · when GPU load < 15%"));
        var idleSeconds = Input(L("低负载高温持续时间", "Low-load hot duration"), settings.IdleHotSeconds, 5, 600, L("秒", "seconds"));
        var busy = Input(L("高负载快照阈值", "High-load snapshot threshold"), settings.BusyPercent, 50, 100, L("% · 只记事件，不弹高负载警告", "% · informational capture; no high-load popup"));
        var days = Input(L("记录保留天数", "Log retention"), settings.RetentionDays, 1, 90, L("天", "days"));
        var limit = Input(L("记录容量上限", "Recording budget"), settings.StorageLimitMb, 20, 2000, L("MB · 超限滚动删除本工具最旧记录", "MB · rotates only this app's oldest recordings"));
        var notify = new CheckBox { Text = L("启用异常托盘提醒", "Enable warning notifications"), Checked = settings.Notifications, AutoSize = true, Margin = new(0, 10, 0, 10) }; flow.Controls.Add(notify);
        var smooth = new CheckBox { Text = L("平滑曲线与连续滚动", "Smooth curves and continuous scrolling"), Checked = settings.SmoothCharts, AutoSize = true, Margin = new(0, 4, 0, 10) }; flow.Controls.Add(smooth);
        var notificationHint = LabelFor(L("同类异常只提醒一次，后续静默记录；需要时可重置提醒。", "Each warning type notifies once. Later occurrences are recorded silently; reset notifications when needed."), 9, Theme.Muted);
        notificationHint.Dock = DockStyle.None; notificationHint.Size = new(D(950), D(34)); flow.Controls.Add(notificationHint);
        flow.Controls.Add(ButtonFor(L("保存设置", "Save settings"), () =>
        {
            var next = CloneSettings(); next.IntervalSeconds = (int)interval.Value; next.HotTemperature = (double)hot.Value;
            next.HotSeconds = (int)hotSeconds.Value; next.IdleHotTemperature = (double)idle.Value; next.IdleHotSeconds = (int)idleSeconds.Value;
            next.BusyPercent = (double)busy.Value; next.RetentionDays = (int)days.Value; next.StorageLimitMb = (int)limit.Value; next.Notifications = notify.Checked; next.SmoothCharts = smooth.Checked;
            ApplySettings(next); MessageBox.Show(this, L("已保存。", "Saved."), "GPU Watch");
        }, true));
        var buttons = new FlowLayoutPanel { Width = D(950), Height = D(48), Margin = new(0, D(12), 0, 0) };
        buttons.Controls.Add(ButtonFor(L("打开本地记录目录", "Open recording folder"), () => Process.Start(new ProcessStartInfo(store.Root) { UseShellExecute = true })));
        buttons.Controls.Add(ButtonFor(L("导出诊断 ZIP", "Export diagnostics"), Export)); flow.Controls.Add(buttons);
        flow.Controls.Add(ButtonFor(L("重置已提醒的异常类型", "Reset acknowledged warning types"), () =>
        {
            var next = CloneSettings(); next.SeenNotificationGroups = []; ApplySettings(next);
            MessageBox.Show(this, L("已重置。同类异常再次发生时可重新提醒。", "Reset. A new warning of each type can notify again."), "GPU Watch");
        }));
        var privacy = LabelFor(L("记录保存在本机。可打开记录目录，或导出含趋势、程序名和事件信息的诊断 ZIP。", "Recordings stay on this PC. Open the recording folder or export a diagnostic ZIP with trends, application names and events."), 9, Theme.Muted);
        privacy.Dock = DockStyle.None; privacy.Size = new(D(950), D(95)); flow.Controls.Add(privacy);
    }
    private Settings CloneSettings() => JsonSerializer.Deserialize<Settings>(JsonData.Serialize(settings), JsonData.Options)!;
    private void BuildDriverHistory(TabPage page)
    {
        var caption = LabelFor(L("显示驱动恢复、GPU 重置与蓝屏错误码 · 启动时读取近 7 天记录", "Display recovery, GPU resets and bugcheck codes · Loads the past 7 days on startup"), 10, Theme.Muted);
        caption.Dock = DockStyle.Top; caption.Height = D(40);
        driverGrid = Grid();
        foreach (var column in new[] { L("时间", "Time"), L("来源", "Source"), L("事件编号", "Event ID"), L("内容", "Details") }) driverGrid.Columns.Add(column, column);
        driverGrid.Columns[0].FillWeight = 100; driverGrid.Columns[1].FillWeight = 110; driverGrid.Columns[2].FillWeight = 50; driverGrid.Columns[3].FillWeight = 220;
        page.Controls.Add(driverGrid); page.Controls.Add(caption); RenderDriverHistory();
    }
    private void RenderDriverHistory()
    {
        if (driverGrid == null) return;
        driverGrid.Rows.Clear();
        foreach (var item in driverHistory.Values.OrderByDescending(x => x.Time).Take(100))
            driverGrid.Rows.Add(item.Time.ToLocalTime().ToString("MM-dd HH:mm:ss"), item.Provider, item.Id, item.Summary);
    }
    private void ApplySettings(Settings next)
    {
        try { store.SaveSettings(next); settings = next; }
        catch (Exception e) { MessageBox.Show(this, L("设置未能保存：", "Could not save settings: ") + e.GetType().Name); }
    }
    private void Received(Sample sample, Alert[] alerts)
    {
        latest = sample; history.Add(sample); history.RemoveAll(x => x.Time < sample.Time.AddSeconds(-120));
        if (processDetails is { IsDisposed: false, Visible: true } card)
        {
            var peak = history.Where(s => s.Time >= sample.Time.AddSeconds(-60) && (!card.SelectedStarted.HasValue || s.Time >= card.SelectedStarted.Value) && s.Windows?.Error == null && s.WindowsAgeSeconds <= 10)
                .SelectMany(s => s.Windows?.Engines ?? []).Where(e => e.Pid == card.SelectedPid && e.Adapter == card.SelectedAdapter && string.Equals(e.Name, card.SelectedName, StringComparison.OrdinalIgnoreCase)).Select(e => (double?)e.Usage).DefaultIfEmpty(null).Max();
            card.UpdateSample(sample, peak);
        }
        foreach (var gpu in sample.Gpus)
        {
            var counters = gpu.Counters.Where(x => x.Key.Contains("therm")).ToArray();
            thermalIncrements[gpu.Index] = 0;
            if (counters.Length == 0) continue;
            var counter = counters.Max(x => x.Value) / 1_000_000;
            var identity = gpu.Name + "|" + gpu.Driver;
            double total = 0, increment = 0;
            if (thermalTotals.TryGetValue(gpu.Index, out var previous) && previous.Identity == identity)
            {
                increment = counter >= previous.Counter ? counter - previous.Counter : 0;
                total = previous.Total + increment;
            }
            thermalTotals[gpu.Index] = (identity, counter, total); thermalIncrements[gpu.Index] = increment;
        }
        var driverCount = driverHistory.Count;
        foreach (var entry in sample.Windows?.Events ?? []) driverHistory[$"{entry.Provider}:{entry.RecordId}"] = entry;
        if (driverHistory.Count > 200)
            foreach (var key in driverHistory.OrderByDescending(x => x.Value.Time).Skip(150).Select(x => x.Key).ToArray()) driverHistory.Remove(key);
        var visible = Visible && WindowState != FormWindowState.Minimized;
        if (visible && tabs.SelectedIndex == 3 && driverCount != driverHistory.Count) RenderDriverHistory();
        if (visible) Render(sample);
        if (alerts.Length > 0)
        {
            incidentsDirty = true;
            if (visible && tabs.SelectedIndex == 1) RefreshIncidents();
            var warnings = NotificationGate.NewWarnings(alerts, settings.SeenNotificationGroups);
            if (settings.Notifications && warnings.Length > 0)
            {
                var next = CloneSettings();
                next.SeenNotificationGroups = [.. settings.SeenNotificationGroups, .. warnings.Select(a => NotificationGate.Group(a.Kind))];
                // Update in memory first so even a storage failure cannot cause a popup loop.
                settings = next;
                try { store.SaveSettings(next); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                tray.ShowBalloonTip(5000, "GPU Watch", string.Join(" · ", warnings.Select(x => Kind(x.Kind)).Distinct()).Substring(0, Math.Min(180, string.Join(" · ", warnings.Select(x => Kind(x.Kind)).Distinct()).Length)), ToolTipIcon.Warning);
            }
        }
    }
    private void Render(Sample sample)
    {
        var errors = new List<string>();
        if (sample.Error != null) errors.Add(sample.Error);
        if (sample.Windows == null || sample.WindowsAgeSeconds > 10) errors.Add(L("Windows 计数等待/过期", "Windows counters waiting/stale"));
        else if (sample.Windows.Error != null) errors.Add(sample.Windows.Error);
        if (monitor.RecordingError != null) errors.Add(monitor.RecordingError);
        status.ForeColor = errors.Count > 0 ? Theme.Amber : Theme.Green;
        status.Text = errors.Count > 0 ? string.Join("  |  ", errors) : (monitor.Paused ? L("● 实时查看中，记录已暂停", "● Live view · recording paused") : L("● 正在本地记录", "● Recording locally")) + "  ·  " + sample.Time.ToString("HH:mm:ss");
        footer.Text = $"{L("本地 · 无上传", "Local · no uploads")}  |  {L("采样耗时", "Collection")} {sample.CollectionMs:F0} ms  |  Windows {sample.WindowsAgeSeconds?.ToString("F1") ?? "—"}s  |  {L("前 60 秒 / 后 30 秒事件窗口", "60s before / 30s after incident windows")}";
        if (tabs.SelectedIndex != 0) return;
        if (gpuPicker.Items.Count != sample.Gpus.Length)
        {
            gpuPicker.Items.Clear(); gpuPicker.Items.AddRange(sample.Gpus.Select(x => (object)$"GPU {x.Index}").ToArray());
            if (sample.Gpus.Length > 0) gpuPicker.SelectedIndex = Math.Min(selectedGpu, sample.Gpus.Length - 1);
        }
        RenderValues(sample);
        var rows = new List<object?[]>();
        var rowIdentities = new List<EngineReading>();
        var fresh = sample.Windows is { Error: null } && sample.WindowsAgeSeconds <= 10;
        processCaption.Text = L("进程明细 · 各 GPU 引擎实时占用", "Process detail · Live GPU engine usage")
            + (fresh ? (sample.Windows?.Source == "PDH" ? L(" · 已启用备用计数", " · fallback counters active") : "") : L(" · 数据不可用/过期", " · unavailable/stale"));
        if (fresh)
        {
            foreach (var e in sample.Windows!.Engines.OrderByDescending(x => x.Usage).Take(35))
            {
                if (!adapters.TryGetValue(e.Adapter, out var adapter)) adapters[e.Adapter] = adapter = ((char)('A' + adapters.Count)).ToString();
                var label = processLabels.GetValueOrDefault((e.Pid, e.Name));
                rows.Add([string.IsNullOrWhiteSpace(label) || label == e.Name ? e.Name : label + "\n" + e.Name, e.Pid, adapter, e.Engine, $"{e.Usage:F0}%"]);
                rowIdentities.Add(e);
            }
            if (rows.Count == 0) rows.Add([L("本次没有非零引擎读数", "No nonzero engine readings in this sample"), "", "", "", "—"]);
        }
        else rows.Add([L("正在连接进程计数…", "Connecting process counters…"), "", "", "", "—"]);
        processGrid.SuspendLayout();
        if (processGrid.RowCount != rows.Count) processGrid.RowCount = rows.Count;
        for (var r = 0; r < rows.Count; r++) processGrid.Rows[r].Tag = r < rowIdentities.Count ? rowIdentities[r] : null;
        for (var r = 0; r < rows.Count; r++) for (var c = 0; c < rows[r].Length; c++)
            if (!Equals(processGrid.Rows[r].Cells[c].Value, rows[r][c])) processGrid.Rows[r].Cells[c].Value = rows[r][c];
        processGrid.ResumeLayout();
        liveChart.Set(history.ToArray(), selectedGpu, L("实时变化 · 最近两分钟", "Live trends · Last two minutes"), settings.HotTemperature, settings.Language, smooth: settings.SmoothCharts);
        UpdateRisk(sample);
    }
    private void RenderValues(Sample sample)
    {
        var gpu = sample.Gpus.FirstOrDefault(x => x.Index == selectedGpu);
        string Number(double? n, string format, string unit) => n.HasValue ? n.Value.ToString(format) + unit : "—";
        gpuName.Text = gpu == null ? L("等待显卡数据", "Waiting for GPU data") : $"{gpu.Name}  ·  Driver {gpu.Driver}";
        values[0].Text = Number(gpu?.Load, "F0", "%"); values[1].Text = Number(gpu?.Temperature, "F0", "°C");
        values[1].ForeColor = gpu?.Temperature >= settings.HotTemperature ? Theme.Amber : Theme.Green;
        values[2].Text = gpu?.MemoryUsed is { } memory ? $"{memory / 1024:F1} / {gpu.MemoryTotal / 1024:F1} GB" : "—";
        values[3].Text = Number(gpu?.Power, "F1", " W");
        var recent = history.Where(s => s.Time >= sample.Time.AddSeconds(-60)).SelectMany(s => s.Gpus.Where(g => g.Index == selectedGpu)).ToArray();
        cardNotes[0].Text = L("近一分钟峰值 ", "1-minute peak ") + Number(recent.Select(g => g.Load).Where(v => v.HasValue).DefaultIfEmpty(null).Max(), "F0", "%");
        cardNotes[1].Text = $"{L("提醒阈值", "Alert at")} {settings.HotTemperature:F0}°C / {settings.HotSeconds}s";
        cardNotes[2].Text = L("剩余 ", "Available ") + Number(gpu?.MemoryTotal - gpu?.MemoryUsed, "F0", " MB");
        cardNotes[3].Text = Number(gpu?.Clock, "F0", " MHz") + "  ·  " + (gpu?.State ?? "—");
    }
    private void UpdateRisk(Sample sample)
    {
        var gpu = sample.Gpus.FirstOrDefault(g => g.Index == selectedGpu);
        if (gpu == null) { riskTitle.Text = L("传感器连接中", "Connecting sensors"); riskDetail.Text = sample.Error ?? ""; return; }
        var thermalCounters = gpu.Counters.Where(x => x.Key.Contains("therm")).ToArray();
        var delta = thermalTotals.TryGetValue(selectedGpu, out var total) ? total.Total : 0;
        var increment = thermalIncrements.GetValueOrDefault(selectedGpu);
        var driver = driverHistory.Values.OrderByDescending(e => e.Time).FirstOrDefault();
        var signals = new List<string>();
        if (gpu.Temperature >= settings.HotTemperature) signals.Add(L("高温区", "High temperature"));
        if (gpu.ActiveReasons.Any(x => x.Contains("thermal"))) signals.Add(L("正在温控降频", "Thermal throttling active"));
        if (increment > 0) signals.Add(L("温控计时增加", "Thermal counter increased"));
        if (gpu.Load >= settings.BusyPercent) signals.Add(L("高负载", "High load"));
        if (driver != null && driver.Time > sample.Time.AddMinutes(-15)) signals.Add(L("近期驱动异常", "Recent driver event"));
        riskTitle.ForeColor = signals.Count > 0 ? Theme.Amber : Theme.Blue;
        riskTitle.Text = signals.Count > 0 ? string.Join(" · ", signals) : L("持续观察中", "Watching for changes");
        var metrics = thermalCounters.Length == 0 ? L("温控计数暂不可用", "Thermal counter unavailable") : L("本次温控计时增加 ", "Session thermal counter +") + delta.ToString("F1") + "s";
        if (driver != null) metrics += $"  ·  {L("最近驱动事件", "Last driver event")} {driver.Id} / {driver.Time.ToLocalTime():HH:mm:ss}";
        if (signals.Any(x => x == L("高温区", "High temperature") || x == L("正在温控降频", "Thermal throttling active")))
            metrics += L("  ·  建议降低图形负载，检查进出风与风扇", "  ·  Reduce graphics load; check vents and fans");
        riskDetail.Text = metrics;
    }
    private string Kind(string kind) => kind switch
    {
        "temperature" => L("持续高温", "Sustained heat"), "idle_hot" => L("低负载高温", "Hot at low load"),
        "busy" => L("高负载快照", "High-load snapshot"), "thermal_active" => L("温控降频状态", "Thermal throttle active"),
        "thermal_counter" => L("温控累计计数增长", "Thermal counter increased"), "counter_check" => L("计数增量需核查", "Counter delta needs review"),
        "driver_event" => L("显示驱动事件", "Display driver event"), "manual" => L("手动快照", "Manual snapshot"), _ => kind
    };
    private void RefreshIncidents()
    {
        if (incidentGrid == null) return;
        incidentsDirty = false;
        var selectedId = (incidentGrid.CurrentRow?.Tag as Incident)?.Id;
        incidentGrid.Rows.Clear();
        try
        {
            foreach (var item in store.ReadIncidents(false))
            {
                var i = item.Value; var row = incidentGrid.Rows.Add(i.TriggerTime.ToLocalTime().ToString("MM-dd HH:mm:ss"),
                    string.Join(" / ", i.Alerts.Select(x => Kind(x.Kind)).Distinct()), i.Complete ? L("已完成", "Complete") : L("部分/采集中", "Partial/pending"));
                incidentGrid.Rows[row].Tag = i;
                if (i.Id == selectedId) incidentGrid.CurrentCell = incidentGrid.Rows[row].Cells[0];
            }
            if (incidentGrid.Rows.Count == 0) incidentDetail.Text = L("还没有事件。点击“保存快照”可查看当前记录。", "No incidents yet. Use Snapshot to review current recordings.");
            else ShowIncident();
        }
        catch (Exception ex) { incidentDetail.Text = L("记录读取失败：", "Could not read recordings: ") + ex.GetType().Name; }
    }
    private void ShowIncident()
    {
        if (incidentGrid.CurrentRow?.Tag is not Incident incident) return;
        if (incident.FilePath != null) incident = store.LoadIncident(incident);
        var index = incident.Alerts.FirstOrDefault(x => x.Gpu >= 0)?.Gpu ?? 0;
        replayChart.Set(incident.Samples.ToArray(), index, L("事件前后回放", "Incident replay"), settings.HotTemperature, settings.Language, incident.TriggerTime, settings.SmoothCharts);
        var text = new StringBuilder();
        text.AppendLine($"{incident.TriggerTime.ToLocalTime():yyyy-MM-dd HH:mm:ss}  ·  {incident.Id}");
        foreach (var alert in incident.Alerts) { text.AppendLine(Kind(alert.Kind)); text.AppendLine("  " + alert.Detail); }
        var readings = incident.Samples.SelectMany(s => s.Gpus.Where(g => g.Index == index)).ToArray();
        string Peak(Func<GpuReading, double?> select, string unit)
        {
            var value = readings.Select(select).Where(x => x.HasValue).DefaultIfEmpty(null).Max();
            return value.HasValue ? value.Value.ToString("F1") + unit : "—";
        }
        text.AppendLine(L("最高负载 ", "Peak load ") + Peak(g => g.Load, "%") + "  ·  " + L("最高温度 ", "Peak temperature ") + Peak(g => g.Temperature, "°C"));
        text.AppendLine(L("最大功耗 ", "Peak power ") + Peak(g => g.Power, " W") + "  ·  " + L("时钟峰值 ", "Peak clock ") + Peak(g => g.Clock, " MHz"));
        text.AppendLine(); text.AppendLine(incident.Complete ? L("后续窗口已完成。", "Post-trigger window complete.") : L("后续窗口尚未完成或监测提前结束；刷新可更新。", "Post-trigger window pending or monitoring ended early; refresh to update."));
        text.AppendLine(L("异常窗口内的进程峰值：", "Process peaks during the incident:"));
        var engines = incident.Samples.Where(s => s.WindowsAgeSeconds <= 10 && s.Windows?.Error == null)
            .SelectMany(s => s.Windows?.Engines ?? []).GroupBy(e => (e.Name, e.Pid, e.Adapter, e.Engine))
            .Select(g => (g.Key, Max: g.Max(x => x.Usage))).OrderByDescending(x => x.Max).Take(10);
        foreach (var engine in engines) text.AppendLine($"  {engine.Key.Name} · PID {engine.Key.Pid} · {engine.Key.Engine} · {engine.Max:F0}%");
        incidentDetail.Text = text.ToString();
    }
    private async void Export()
    {
        using var dialog = new SaveFileDialog { Filter = "ZIP archive|*.zip", Title = L("导出诊断 · 包含程序名与时间", "Export diagnostics · includes app names and timestamps"), FileName = $"gpu-watch-{DateTime.Now:yyyyMMdd-HHmmss}.zip", OverwritePrompt = false };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        if (File.Exists(dialog.FileName)) { MessageBox.Show(this, L("请使用新文件名，以保留已有文件。", "Choose a new name to preserve the existing file.")); return; }
        try { await Task.Run(() => store.Export(dialog.FileName)); MessageBox.Show(this, L("导出完成。文件尚未上传到任何地方。", "Export complete. Nothing has been uploaded."), "GPU Watch"); }
        catch (Exception ex) { MessageBox.Show(this, L("导出未完成：", "Export incomplete: ") + ex.GetType().Name, "GPU Watch"); }
    }
    private void Restore() { Show(); WindowState = FormWindowState.Normal; Activate(); }
    public void ConfigureBenchmark(string folder, bool background)
    {
        Directory.CreateDirectory(folder);
        var timer = new System.Windows.Forms.Timer { Interval = 1000 };
        var tick = 0; var watch = new Stopwatch(); double cpuStart = 0; long allocationStart = 0;
        var working = new List<double>(); var memory = new List<double>(); var latency = new List<double>();
        var tickWatch = Stopwatch.StartNew(); double selfGpuPeak = 0; var engineSamples = 0;
        var sources = new HashSet<string>(); var lastTime = DateTimeOffset.MinValue;
        Shown += (_, _) => { if (background) Hide(); timer.Start(); };
        timer.Tick += (_, _) =>
        {
            using var p = Process.GetCurrentProcess(); p.Refresh();
            if (tickWatch.Elapsed.TotalSeconds > 3)
            {
                // Exclude sleep/resume and long stalls instead of reporting artificially low CPU usage.
                tick = 0; watch.Reset(); working.Clear(); memory.Clear(); latency.Clear(); sources.Clear();
                selfGpuPeak = 0; engineSamples = 0; lastTime = DateTimeOffset.MinValue;
            }
            tickWatch.Restart();
            if (++tick < 9) return; // Startup/JIT and first PDH rate sample are outside the measurement.
            if (!watch.IsRunning) { watch.Start(); cpuStart = p.TotalProcessorTime.TotalSeconds; allocationStart = GC.GetTotalAllocatedBytes(); }
            working.Add(p.WorkingSet64 / 1048576.0); memory.Add(p.PrivateMemorySize64 / 1048576.0);
            if (latest != null && latest.Time != lastTime)
            {
                lastTime = latest.Time; latency.Add(latest.CollectionMs); sources.Add(latest.SensorSource);
                if (latest.Windows is { Error: null } reading && latest.WindowsAgeSeconds is <= 3)
                {
                    engineSamples++;
                    selfGpuPeak = Math.Max(selfGpuPeak, reading.Engines.Where(x => x.Pid == Environment.ProcessId).Select(x => x.Usage).DefaultIfEmpty().Max());
                }
            }
            if (watch.Elapsed.TotalSeconds < 30) return;
            latency.Sort();
            var report = new { version = "0.3.2", mode = background ? "tray" : "visible", seconds = watch.Elapsed.TotalSeconds,
                cpuPercent = (p.TotalProcessorTime.TotalSeconds - cpuStart) / watch.Elapsed.TotalSeconds / Environment.ProcessorCount * 100,
                workingSetMeanMb = working.Average(), workingSetPeakMb = working.Max(), privateBytesMeanMb = memory.Average(),
                allocatedMbPerSecond = (GC.GetTotalAllocatedBytes() - allocationStart) / 1048576.0 / watch.Elapsed.TotalSeconds,
                collectorMeanMs = latency.Count == 0 ? 0 : latency.Average(), collectorP95Ms = latency.Count == 0 ? 0 : latency[(int)((latency.Count - 1) * 0.95)],
                samples = latency.Count, sources = sources.ToArray(), windowsSource = latest?.Windows?.Source,
                selfGpuEnginePeakPercent = selfGpuPeak, selfGpuEngineReportingFloorPercent = 0.5, engineSamples,
                windowsError = latest?.Windows?.Error, sensorError = latest?.Error, intervalSeconds = settings.IntervalSeconds };
            File.WriteAllText(Path.Combine(folder, "benchmark.json"), JsonData.Serialize(report));
            timer.Stop(); timer.Dispose(); Close();
        };
        FormClosed += (_, _) => timer.Dispose();
    }
    public void ConfigurePreview(string folder)
    {
        Directory.CreateDirectory(folder);
        var timer = new System.Windows.Forms.Timer { Interval = 16000 };
        Shown += (_, _) => timer.Start();
        timer.Tick += (_, _) =>
        {
            if (WindowState == FormWindowState.Minimized || !Visible) return;
            using var bitmap = new Bitmap(Width, Height);
            DrawToBitmap(bitmap, new Rectangle(Point.Empty, Size));
            bitmap.Save(Path.Combine(folder, "overview.png"));
            File.WriteAllText(Path.Combine(folder, "status.json"), JsonData.Serialize(new { version = "0.3.2", language = settings.Language,
                appearance = settings.Appearance, nvidia = latest?.Gpus.Length ?? 0, windowsError = latest?.Windows?.Error,
                sampleError = latest?.Error, notified = settings.SeenNotificationGroups.Length, dpi = DeviceDpi }));
            timer.Stop(); timer.Dispose();
        };
        FormClosed += (_, _) => timer.Dispose();
    }
    public void ConfigureUiSmoke(string folder)
    {
        Directory.CreateDirectory(folder);
        var timer = new System.Windows.Forms.Timer { Interval = 6000 };
        var stage = 0;
        Shown += (_, _) => timer.Start();
        timer.Tick += (_, _) =>
        {
            void Shot(string name)
            {
                using var bitmap = new Bitmap(Width, Height);
                DrawToBitmap(bitmap, new Rectangle(Point.Empty, Size));
                bitmap.Save(Path.Combine(folder, name + ".png"));
            }
            if (stage == 0)
            {
                Shot("overview-zh");
                var dark = CloneSettings(); dark.Appearance = "dark"; ApplySettings(dark); Build();
            }
            else if (stage == 1)
            {
                Shot("overview-dark-zh");
                var next = CloneSettings(); next.Language = "en"; ApplySettings(next); Build();
            }
            else if (stage == 2) { Shot("overview-en"); monitor.Capture(); tabs.SelectedIndex = 2; }
            else if (stage == 3) { Shot("settings-en"); tabs.SelectedIndex = 1; RefreshIncidents(); }
            else if (stage == 9)
            {
                RefreshIncidents(); Shot("incident-en");
                var detail = new { dpi = DeviceDpi, size = Size.ToString(), nvidia = latest?.Gpus.Length ?? 0,
                    windows = latest?.Windows?.Error, age = latest?.WindowsAgeSeconds, records = store.ReadIncidents().Length,
                    complete = store.ReadIncidents().Any(x => x.Value.Complete), collectorError = latest?.Error };
                File.WriteAllText(Path.Combine(folder, "ui-smoke.json"), JsonData.Serialize(detail));
                var next = CloneSettings(); next.Language = "zh"; next.Appearance = "mint"; ApplySettings(next);
                Build(); tabs.SelectedIndex = 0; PerformLayout(); Shot("overview-zh-ready");
                timer.Stop(); timer.Dispose(); Close();
            }
            stage++;
        };
    }
}

public sealed class SoftPanel : Panel
{
    public SoftPanel() { DoubleBuffered = true; ResizeRedraw = true; }
    protected override void OnPaintBackground(PaintEventArgs e)
    {
        e.Graphics.Clear(BackColor); e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var radius = Math.Max(12, DeviceDpi / 6); var rect = new Rectangle(0, 0, Width - 1, Height - 1);
        using var path = new GraphicsPath();
        path.AddArc(rect.Left, rect.Top, radius, radius, 180, 90);
        path.AddArc(rect.Right - radius, rect.Top, radius, radius, 270, 90);
        path.AddArc(rect.Right - radius, rect.Bottom - radius, radius, radius, 0, 90);
        path.AddArc(rect.Left, rect.Bottom - radius, radius, radius, 90, 90); path.CloseFigure();
        using var fill = new SolidBrush(Theme.Panel); using var border = new Pen(Theme.Line);
        e.Graphics.FillPath(fill, path); e.Graphics.DrawPath(border, path);
    }
}

public sealed class TimelineChart : Control
{
    private Sample[] data = [];
    private int gpu;
    private double threshold;
    private string title = "", language = "zh";
    private DateTimeOffset? trigger;
    private bool smooth = true;
    private readonly System.Windows.Forms.Timer frameTimer = new() { Interval = 100 };
    private readonly ToolTip tooltip = new();
    private string lastTooltip = "";
    private readonly Font chartFont = new("Segoe UI", 9);
    private readonly SolidBrush mutedBrush = new(Theme.Muted), loadBrush = new(Theme.Blue), tempBrush = new(Theme.Amber);
    private readonly Pen gridPen = new(Theme.Line), loadPen = new(Theme.Blue, 2.2f), tempPen = new(Theme.Amber, 2.2f),
        limitPen = new(Color.FromArgb(90, Theme.Amber)) { DashStyle = DashStyle.Dash }, markerPen = new(Theme.Green) { DashStyle = DashStyle.Dash };
    private GraphicsPath? loadPath, temperaturePath;
    private RectangleF pathArea;
    private DateTimeOffset pathStart, pathEnd;
    private bool pathsDirty = true;
    public TimelineChart()
    {
        DoubleBuffered = true; ResizeRedraw = true;
        frameTimer.Tick += (_, _) => { RefreshAnimation(); if (frameTimer.Enabled) Invalidate(); };
        MouseMove += (_, e) =>
        {
            if (data.Length == 0 || Width < 100) return;
            var scale = DeviceDpi / 96.0;
            var fraction = Math.Clamp((e.X - 46 * scale) / Math.Max(1, Width - 126 * scale), 0, 1);
            var end = trigger == null ? (smooth ? DateTimeOffset.Now : data[^1].Time) : data[^1].Time;
            var start = trigger == null ? end.AddSeconds(-120) : data[0].Time;
            var target = start + (end - start) * fraction;
            var nearest = data.MinBy(s => Math.Abs((s.Time - target).TotalSeconds))!;
            var g = nearest.Gpus.FirstOrDefault(x => x.Index == gpu);
            var text = $"{nearest.Time.ToLocalTime():HH:mm:ss}  GPU {g?.Load?.ToString("F0") ?? "—"}%  {g?.Temperature?.ToString("F0") ?? "—"}°C";
            if (text != lastTooltip) { lastTooltip = text; tooltip.SetToolTip(this, text); }
        };
    }
    public void RefreshAnimation()
    {
        if (IsDisposed || Disposing) return;
        frameTimer.Enabled = data.Length > 1 && trigger == null && smooth && Visible && FindForm()?.WindowState != FormWindowState.Minimized;
    }
    protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); RefreshAnimation(); }
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            frameTimer.Dispose(); tooltip.Dispose(); chartFont.Dispose(); mutedBrush.Dispose(); loadBrush.Dispose(); tempBrush.Dispose();
            gridPen.Dispose(); loadPen.Dispose(); tempPen.Dispose(); limitPen.Dispose(); markerPen.Dispose(); loadPath?.Dispose(); temperaturePath?.Dispose();
        }
        base.Dispose(disposing);
    }
    public void Set(Sample[] samples, int gpuIndex, string chartTitle, double hot, string lang, DateTimeOffset? marker = null, bool smooth = true)
    {
        data = samples; gpu = gpuIndex; title = chartTitle; threshold = hot; language = lang; trigger = marker; this.smooth = smooth;
        pathsDirty = true; RefreshAnimation(); Invalidate();
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e); var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
        float D(float n) => n * DeviceDpi / 96f;
        var area = new RectangleF(D(46), D(43), Math.Max(10, Width - D(126)), Math.Max(10, Height - D(78)));
        var font = chartFont; var muted = mutedBrush; var blue = loadBrush; var amber = tempBrush;
        g.DrawString(title, font, muted, D(13), D(10));
        var loadTitle = language == "en" ? "● Load %" : "● 利用率 %";
        var tempTitle = language == "en" ? "● Temp °C" : "● 温度 °C";
        var tempWidth = g.MeasureString(tempTitle, font).Width;
        var loadWidth = g.MeasureString(loadTitle, font).Width;
        var legendY = Width < D(650) ? Height - D(18) : D(10);
        g.DrawString(tempTitle, font, amber, Width - tempWidth - D(13), legendY);
        g.DrawString(loadTitle, font, blue, Width - tempWidth - loadWidth - D(29), legendY);
        var grid = gridPen;
        for (var tick = 0; tick <= 4; tick++)
        {
            var y = area.Bottom - area.Height * tick / 4;
            g.DrawLine(grid, area.Left, y, area.Right, y); g.DrawString((tick * 25).ToString(), font, muted, D(8), y - D(7));
        }
        g.DrawString("110°C", font, muted, area.Right + D(8), area.Top - D(7));
        g.DrawString("0°C", font, muted, area.Right + D(8), area.Bottom - D(7));
        var limit = limitPen;
        var limitY = area.Bottom - area.Height * (float)(threshold / 110);
        g.DrawLine(limit, area.Left, limitY, area.Right, limitY);
        if (data.Length < 2) { g.DrawString(language == "en" ? "Waiting for samples…" : "等待采样…", font, muted, area.Left + 15, area.Top + 30); return; }
        var end = trigger == null ? (smooth ? DateTimeOffset.Now : data[^1].Time) : data[^1].Time;
        var start = trigger == null ? end.AddSeconds(-120) : data[0].Time;
        var duration = Math.Max(1, (end - start).TotalSeconds);
        float X(DateTimeOffset time) => area.Left + (float)((time - start).TotalSeconds / duration) * area.Width;
        if (pathsDirty || pathArea != area)
        {
            pathStart = start; pathEnd = end; pathArea = area;
            loadPath?.Dispose(); temperaturePath?.Dispose();
            loadPath = BuildPath(area, start, duration, x => x.Load, 100);
            temperaturePath = BuildPath(area, start, duration, x => x.Temperature, 110);
            pathsDirty = false;
        }
        var clip = g.Save(); g.SetClip(area);
        // Smooth scrolling only translates cached vectors. No point arrays/fonts are rebuilt at 10 FPS.
        var offset = (float)((end - pathEnd).TotalSeconds / Math.Max(1, (pathEnd - pathStart).TotalSeconds)) * area.Width;
        g.TranslateTransform(-offset, 0);
        if (loadPath != null && loadPath.PointCount > 0) g.DrawPath(loadPen, loadPath);
        if (temperaturePath != null && temperaturePath.PointCount > 0) g.DrawPath(tempPen, temperaturePath);
        g.Restore(clip);
        if (trigger.HasValue) g.DrawLine(markerPen, X(trigger.Value), area.Top, X(trigger.Value), area.Bottom);
        g.DrawString(start.ToLocalTime().ToString("HH:mm:ss"), font, muted, area.Left, area.Bottom + D(8));
        g.DrawString(end.ToLocalTime().ToString("HH:mm:ss"), font, muted, area.Right - D(60), area.Bottom + D(8));
    }
    private GraphicsPath BuildPath(RectangleF area, DateTimeOffset start, double duration, Func<GpuReading, double?> selector, double maximum)
    {
        var path = new GraphicsPath(); var points = new List<PointF>(data.Length); DateTimeOffset? previous = null;
        void Segment()
        {
            if (points.Count >= 2)
            {
                path.StartFigure();
                if (!smooth) path.AddLines(points.ToArray());
                else
                {
                    var tangents = MonotoneCurve.Tangents(points.Select(p => (double)p.X).ToArray(), points.Select(p => (double)p.Y).ToArray());
                    for (var i = 0; i < points.Count - 1; i++)
                    {
                        var dx = (points[i + 1].X - points[i].X) / 3;
                        path.AddBezier(points[i], new(points[i].X + dx, points[i].Y + (float)tangents[i] * dx),
                            new(points[i + 1].X - dx, points[i + 1].Y - (float)tangents[i + 1] * dx), points[i + 1]);
                    }
                }
            }
            points.Clear();
        }
        foreach (var sample in data)
        {
            var reading = sample.Gpus.FirstOrDefault(x => x.Index == gpu);
            var value = reading == null ? null : selector(reading);
            if (!value.HasValue) { Segment(); previous = null; continue; }
            var point = new PointF(area.Left + (float)((sample.Time - start).TotalSeconds / duration) * area.Width,
                area.Bottom - area.Height * (float)Math.Clamp(value.Value / maximum, 0, 1));
            if (previous.HasValue && ((sample.Time - previous.Value).TotalSeconds > 12 || sample.Time <= previous.Value)) Segment();
            if (points.Count > 0 && point.X <= points[^1].X) Segment();
            points.Add(point); previous = sample.Time;
        }
        Segment(); return path;
    }
}
