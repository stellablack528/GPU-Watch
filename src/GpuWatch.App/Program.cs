namespace GpuWatch.App;

internal static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        var smokeIndex = Array.IndexOf(args, "--ui-smoke");
        string? smokeFolder = smokeIndex >= 0 && args.Length > smokeIndex + 1 ? args[smokeIndex + 1] : null;
        ApplicationConfiguration.Initialize();
        if (smokeFolder != null) Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        using var mutex = new Mutex(true, "Local\\GPUWatch-0.1", out var first);
        if (!first) { MessageBox.Show("GPU Watch is already running. / GPU Watch 已在运行，请查看任务栏或托盘。", "GPU Watch"); return; }
        var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GPUWatch");
        var overrideIndex = Array.IndexOf(args, "--data-dir");
        if (overrideIndex >= 0 && args.Length > overrideIndex + 1) data = args[overrideIndex + 1];
        try
        {
            using var store = new DataStore(data);
            using var form = new MainForm(store);
            if (smokeFolder != null) form.ConfigureUiSmoke(smokeFolder);
            var previewIndex = Array.IndexOf(args, "--capture-preview");
            if (previewIndex >= 0 && args.Length > previewIndex + 1) form.ConfigurePreview(args[previewIndex + 1]);
            var benchmarkIndex = Array.IndexOf(args, "--benchmark");
            if (benchmarkIndex >= 0 && args.Length > benchmarkIndex + 1) form.ConfigureBenchmark(args[benchmarkIndex + 1], args.Contains("--background"));
            Application.Run(form);
        }
        catch (Exception ex)
        {
            if (smokeFolder != null)
            {
                Directory.CreateDirectory(smokeFolder);
                File.WriteAllText(Path.Combine(smokeFolder, "ui-smoke-error.txt"), ex.ToString());
                Environment.ExitCode = 1;
            }
            else MessageBox.Show($"GPU Watch could not start / 无法启动\n{ex.GetType().Name}: {ex.Message}", "GPU Watch", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}
