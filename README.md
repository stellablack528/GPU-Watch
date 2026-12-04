# GPU Watch

[English](README.en.md) · Windows 11 · C# / WinForms · MIT

轻量的本地 GPU 监控与事件记录工具。持续观察温度、负载、显存、功耗、频率、温控状态和进程 GPU 引擎，在卡顿恢复后查看异常前后的记录。

默认中文、薄荷绿，可独立切换 English 与经典深色。应用名始终为 **GPU Watch**。

## v0.3：更轻、更快

- 直接调用 NVIDIA **NVML**；进程引擎使用 Windows **PDH**，驱动事件使用 **Windows Event Log API**。正常采集不常驻 PowerShell，不反复启动外部进程。
- 默认每秒采样，NVIDIA 与 Windows 独立采集；复用原生缓冲区，每个采集器最多一个进行中的请求。
- 曲线缓存路径、字体和画笔，前台 10 FPS 平滑滚动，保留实际峰值。
- 隐藏、最小化或切换页面时停止曲线动画；隐藏窗口时停止更新表格，继续监测、记录和预警。
- 事件列表按需加载回放；后窗口每五秒保存检查点，原始日志仍逐样本写入。

实测与复测方法见 [PERFORMANCE.md](PERFORMANCE.md)，验证范围见 [VALIDATION.md](VALIDATION.md)。

## 使用

1. 下载 GitHub Actions 的 Windows 构建产物并解压，或使用本机 `release` 文件夹。双击 `GPUWatch.exe`，保留同目录 DLL 和 JSON。
2. 需要 **x64 .NET 9 Windows Desktop Runtime**。无需 Python、采集脚本、后台服务或第三方 NuGet 包。
3. 实时概览显示最近两分钟趋势、风险摘要及各 GPU 适配器的进程引擎占用；“驱动记录”显示相关历史事件。
4. **保存快照**立即保存此前最多 60 秒，再追加约 30 秒后窗口；在“事件回放”刷新查看。
5. **后台监测**收进托盘，双击托盘图标打开。关闭窗口退出。
6. 设置可调整阈值、采样间隔、保留容量和通知，并导出诊断 ZIP。同类预警只提醒一次，跨重启保存；可手动重置，后续事件仍会记录。

NVML 不可用时使用 `nvidia-smi` 兼容采集，并定时重试原生接口。驱动不支持的可选字段保留缺失状态。完整传感器目前适配 NVIDIA；Intel/AMD 可显示 Windows 引擎数据。

默认高温阈值 85°C / 10 秒，低负载高温 80°C / 30 秒，均可调整。≥95% 负载持续 8 秒保存信息快照。累计温控计数启动时建立基线，按增量记录；休眠或采集断档会中断持续时间判断。引擎占用分别观察，适配器 A/B 为本次会话分组，PID 结合时间查看。秒级采样用于保留趋势与事件，不能覆盖每个毫秒级尖峰。

## 本地数据

默认位置 `%LOCALAPPDATA%\GPUWatch`：`settings.json`、`logs`、`incidents`。默认保留 7 天 / 200 MB，只清理本工具命名的记录文件。

保存时间、GPU 型号/驱动、指标、程序名/PID、引擎标识及筛选过的驱动事件摘要；不保存完整进程路径、命令行、用户名、计算机名、GPU UUID 或截图。兼容采集原始 XML 只在内存解析。导出包含使用时间与程序名，分享前请检查。

程序没有网络上传功能，不更改驱动、风扇、功率或频率，不添加开机启动。运行数据与转储文件不应提交到源码仓库，`.gitignore` 已排除常见运行产物。

## 构建与测试

Windows + .NET 9 SDK，没有第三方 NuGet 依赖：

```powershell
dotnet build src/GpuWatch.App/GpuWatch.App.csproj -c Release
dotnet run --project tests/GpuWatch.Tests/GpuWatch.Tests.csproj -c Release
dotnet publish src/GpuWatch.App/GpuWatch.App.csproj -c Release -p:DebugType=None -p:DebugSymbols=false -o release
```

自包含 x64 发布（需下载微软运行时组件）：

```powershell
dotnet publish src/GpuWatch.App/GpuWatch.App.csproj -c Release -r win-x64 --self-contained true -o publish/win-x64
```

使用 `--data-dir <目录>` 隔离开发数据。25 项回归测试不依赖 NVIDIA 硬件；设置 `GPUWATCH_LIVE_TESTS=1` 可额外验证本机 NVML、PDH、事件日志及温控计数单位。

GitHub Actions 自动构建、测试并提供 Windows 程序文件。后续维护应升级到受支持的 .NET 版本并扩充硬件验证。

## 结构与参考

- `src/GpuWatch.Core`：模型、解析、预警规则与采样窗口。
- `src/GpuWatch.App`：双语界面、原生采集、本地记录和导出。
- `tests/GpuWatch.Tests`：回归测试。
- `.github/workflows`：Windows 构建与测试。

[NVIDIA NVML](https://docs.nvidia.com/deploy/nvml-api/) · [Windows PDH](https://learn.microsoft.com/en-us/windows/win32/perfctrs/using-the-pdh-functions-to-consume-counter-data) · [Windows Event Log](https://learn.microsoft.com/en-us/windows/win32/wes/windows-event-log)

MIT License，见 [LICENSE](LICENSE)。
