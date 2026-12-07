# GPU Watch

面向 Windows 11 的轻量级本地 GPU 监控与异常“黑匣子”记录工具。  
直接调用底层原生 API，零第三方依赖；在显存打满、满载卡死或驱动重置（TDR）恢复后，完整回放异常前后的硬件状态与系统事件。

[English](README.en.md) · [性能实测](PERFORMANCE.md) · [验证范围](VALIDATION.md) · Windows 11 · C# / WinForms (.NET 10) · MIT

## Windows 下载

当前版本 **v0.3.2**，适用于 **Windows 11 x64**。

- 👉 **[下载安装程序](https://github.com/stellablack528/GPU-Watch/releases/download/v0.3.2/GPUWatch-v0.3.2-Windows-x64-Setup.exe)**（推荐）
- 📦 [下载便携版 ZIP](https://github.com/stellablack528/GPU-Watch/releases/download/v0.3.2/GPUWatch-v0.3.2-Windows-x64.zip)
- 🔐 [下载 SHA-256 校验文件](https://github.com/stellablack528/GPU-Watch/releases/download/v0.3.2/GPUWatch-v0.3.2-SHA256SUMS.txt)
- [全部版本与更新说明](https://github.com/stellablack528/GPU-Watch/releases)

安装版和便携版均自带 **.NET 10 LTS Windows Desktop** 运行环境，无需另外安装 .NET。安装版支持中文/英文安装向导、开始菜单、桌面快捷方式、覆盖升级和 Windows 设置中的卸载入口。便携版须完整解压后运行。

升级前正常退出 GPU Watch（包括托盘中的实例）。设置与监控记录仍位于 `%LOCALAPPDATA%\GPUWatch`，覆盖安装和卸载均保留该目录。

<!-- 建议在此处放一张「薄荷绿实时概览 + 事件回放」的界面截图 -->

---

## 为什么不用任务管理器？

当 GPU 满载卡死、显存溢出或触发 `VIDEO_TDR_FAILURE` 等驱动异常时，任务管理器往往随之无响应，恢复或重启后历史曲线直接清空，无法定位诱因。**GPU Watch** 针对这一场景做了专项设计：

| 对比维度 | Windows 任务管理器 | GPU Watch |
| :--- | :--- | :--- |
| **异常现场保留** | 界面卡死或重启后历史数据丢失 | 自动捕获异常前 **60s** + 后 **30s** 完整快照，后窗口每 **5s** 写入检查点防丢 |
| **硬件监控深度** | 仅提供基础利用率与显存总量 | 持续追踪温度、功耗、核心/显存频率、**硬件温控降频原因**及驱动事件日志 |
| **采集与渲染开销** | 持续刷新全量 UI 控件 | 原生缓冲区复用；窗口隐藏/最小化时自动冻结曲线动画与表格重绘，仅保留后台采集 |
| **部署与依赖** | 系统内置 | 纯原生 API 封装，**零第三方 NuGet 包**，无需脚本或后台服务，解压即用 |

---

## 核心特性与架构设计

* **全原生零依赖采集**  
  直接调用 NVIDIA **NVML** 获取传感器数据，通过 Windows **PDH** 采集进程级 GPU 引擎占用，结合 **Windows Event Log API** 筛选驱动异常事件。常规采集不常驻 PowerShell、不反复拉起子进程；当 NVML 不可用时自动降级至 `nvidia-smi` 兼容模式，并定时重试原生接口。
* **低开销高帧率曲线渲染**  
  复用原生内存缓冲区（每个采集器最多维持一个在途请求），缓存 GDI+ `GraphicsPath`、字体与画笔对象。前台以 **10 FPS** 平滑滚动并保留采样窗口内的真实瞬时峰值；窗口隐藏、最小化或切换标签页时自动停止动画与列表重绘，后台继续执行监测、落盘与预警。
* **事件回放与崩溃兜底**  
  支持手动点击**保存快照**或由异常规则自动触发，记录触发前最多 60 秒与触发后约 30 秒的完整时间线。原始样本逐条写入本地日志，后窗口每 5 秒保存一次检查点（Checkpoint），事件列表采用按需加载以降低内存占用。
* **界面与交互**  
  默认采用清爽的**薄荷绿**主题与中文界面，支持一键独立切换**经典深色**模式与 **English**。

---

## 快速开始

### 1. 运行程序
1. 点击上方安装程序下载，双击并按向导安装；保持“创建桌面快捷方式”勾选。
2. 从桌面或开始菜单打开 **GPU Watch**，默认中文、薄荷绿。
3. 也可下载便携版，完整解压后双击 `GPUWatch.exe`。

### 2. 日常使用
* **实时概览与驱动记录**：主界面展示最近 2 分钟趋势曲线、风险摘要及各 GPU 适配器的进程引擎占用；切换至“驱动记录”可查看关联的 Windows 驱动历史事件。
* **手动/自动快照**：点击**保存快照**，或等待系统触发异常阈值；随后在**事件回放**页面刷新即可复盘异常前后的完整指标与高占用进程。
* **后台托盘驻留**：点击**后台监测**可将窗口最小化至系统托盘静默运行（双击托盘图标恢复窗口，直接关闭窗口则退出程序）。
* **预警与诊断导出**：可在设置中自定义采样间隔、告警阈值、数据保留上限及通知开关，并支持一键导出诊断 ZIP。同类预警默认仅提醒一次（状态跨重启保存，支持手动重置，静默期间事件仍正常记录）。

### 点击查看进程详情

在进程表中点击一行（或选中后按 Enter），即可在 GPU Watch 内查看软件名称与图标、中文用途说明、发布者文件信息、版本、启动时间及文件位置。详情卡显示当前 GPU 引擎、中文引擎解释和该适配器上近一分钟的进程引擎峰值，并提供“复制信息”和“打开所在文件夹”。

信息只在点击后异步读取，静态文件信息采用有界缓存；详情查看不启动任务管理器，不中断监控。窗口关闭后释放进程句柄。进程退出或 PID 已被复用时保留已读信息，停止关联新进程；受限进程显示可用信息，不申请管理员权限。未知进程优先展示实际文件描述，不根据名称猜测软件身份。

### 3. 默认触发规则与采集边界

| 规则 / 维度 | 默认配置与说明 |
| :--- | :--- |
| **持续高温预警** | 温度 ≥ `85°C` 且持续 `10 秒`（可调） |
| **低负载高温预警** | 低负载下温度 ≥ `80°C` 且持续 `30 秒`（可调） |
| **高负载自动快照** | GPU 负载 ≥ `95%` 且持续 `8 秒` 自动保存信息快照 |
| **温控与休眠边界** | 累计温控计数在启动时建立基线并按增量记录；系统休眠或采集断档会中断持续时间累计 |
| **多卡与硬件兼容** | 完整传感器指标目前适配 NVIDIA；Intel / AMD 显卡支持显示 Windows 引擎占用数据。多适配器 A/B 按当前会话分组，进程 PID 需结合时间戳对照查看 |
| **采样粒度说明** | 默认秒级采样（1s）旨在低开销保留趋势与异常前后现场，不覆盖毫秒级瞬时尖峰；驱动不支持的可选字段保留缺失状态 |

---

## 本地数据与隐私安全

所有运行数据均保存在本地 `%LOCALAPPDATA%\GPUWatch`（包含 `settings.json`、`logs` 与 `incidents`），默认保留 **7 天 / 200 MB**，自动清理时仅删除本工具命名的记录文件。

* **纯只读监控**：不修改显卡驱动设置、风扇曲线、功耗墙或核心频率，不写入系统开机自启项。
* **零网络上传**：程序不包含任何遥测或联网上传逻辑，`nvidia-smi` 兼容采集产生的原始 XML 仅在内存中解析，不落盘。
* **隐私脱敏**：仅记录时间戳、GPU 型号/驱动版本、硬件指标、进程名/PID、引擎标识及筛选后的驱动事件摘要；采样日志与诊断 ZIP 不包含完整进程路径、启动命令行、Windows 用户名、计算机名、GPU UUID 或屏幕截图。进程详情按需读取文件位置，仅在本机详情卡显示。（导出诊断 ZIP 包含使用时段与进程名，对外分享前请自行核对。）

---

## 构建与测试

环境要求：**Windows + .NET 10 SDK**（无第三方 NuGet 依赖）。

```powershell
# 编译 Release 版本
dotnet build src/GpuWatch.App/GpuWatch.App.csproj -c Release

# 运行自动化测试
dotnet run --project tests/GpuWatch.Tests/GpuWatch.Tests.csproj -c Release

# 发布标准依赖运行时版本
dotnet publish src/GpuWatch.App/GpuWatch.App.csproj -c Release -p:DebugType=None -p:DebugSymbols=false -o release

# 发布自包含 x64 单环境包
dotnet publish src/GpuWatch.App/GpuWatch.App.csproj -c Release -r win-x64 --self-contained true -o publish/win-x64
```

* **开发数据隔离**：启动时传入 `--data-dir <目录>` 可将配置与日志输出至指定路径，避免污染日常监控数据。
* **离线与实机测试**：内置 28 项不依赖 NVIDIA 硬件的回归测试；设置环境变量 `GPUWATCH_LIVE_TESTS=1` 可额外执行本机 NVML、PDH、事件日志及温控计数单位的实机验证。

---

## 项目结构与参考

```text
├── src/
│   ├── GpuWatch.Core/      # 领域模型、原生数据解析、预警规则引擎与滑动采样窗口
│   └── GpuWatch.App/       # 双语 WinForms 界面、原生采集调度、本地存储与诊断导出
├── tests/
│   └── GpuWatch.Tests/     # 回归测试与实机接口验证套件
├── packaging/windows/     # 安装包构建、双语向导和安装卸载验证
└── .github/workflows/      # Windows 自动化构建与测试流水线
```

* **参考文档**：[NVIDIA NVML API](https://docs.nvidia.com/deploy/nvml-api/) · [Windows PDH Counters](https://learn.microsoft.com/en-us/windows/win32/perfctrs/using-the-pdh-functions-to-consume-counter-data) · [Windows Event Log API](https://learn.microsoft.com/en-us/windows/win32/wes/windows-event-log)
* **开源协议**：本项目基于 [MIT License](LICENSE) 开源。

安装包开发：见 [Windows 打包说明](packaging/windows/README.md)。
