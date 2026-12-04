# Performance · v0.3.0

Measured on 2026-12-04: Windows 11, RTX 2050, NVIDIA driver 617.42, x64 .NET 9, 16 logical processors. Chinese mint UI, smooth charts enabled, local logging enabled.

| Measurement | v0.2 visible + collector | v0.3 visible | v0.3 tray |
|---|---:|---:|---:|
| Duration after warmup | 15 s | 30.024 s | 30.008 s |
| Mean working set (MiB) | ~260.0 | 159.2 | 148.3 |
| Mean private bytes (MiB) | ~177.8 | 88.0 | 81.5 |
| CPU, normalized over 16 logical CPUs | ~0.578% | 0.670% | 0.146% |
| Default sensor interval | 2 s | 1 s | 1 s |
| NVIDIA collection mean / p95 | — | 2.13 / 3.47 ms | 1.69 / 2.12 ms |
| Managed allocations (MiB/s) | — | 0.165 | 0.062 |
| Persistent collection helper processes | PowerShell | none | none |

Working-set reduction in these runs was about 39% in the foreground and 43% in the tray. Private bytes fell by about 51–54%. The old baseline comprises GPUWatch (144.7 MiB working set, 0.221% CPU) plus its PowerShell collector (115.3 MiB, 0.357% CPU); transient NVIDIA-SMI processes were excluded. Foreground CPU was higher in the final run while collecting twice as often. Earlier v0.3 foreground runs ranged from 0.31–0.52% CPU, showing sensitivity to desktop activity.

Both final v0.3 runs used NVML and PDH native with no sensor/counter error. Each recorded 31 observed samples across the measurement window. No GPU Watch process-engine reading reached the collector's 0.5% reporting floor in either run (31 valid Windows observations per run). This is a per-engine sampled observation, not a zero-GPU-power claim or a total-system GPU measurement; desktop composition can be attributed to DWM.

These are sequential short desktop measurements, not a controlled hardware benchmark. Working set includes shared/native pages. NVML polling can keep a discrete GPU awake; battery power and total system GPU power were not benchmarked. No long-duration memory-leak claim is made from these runs.

## Changes behind the result

- NVML handles and model/driver strings are cached. PDH queries and unmanaged buffers are reused. Event history is queried every ten seconds with bounded results.
- Normal monitoring launches no collection helper. NVIDIA-SMI remains a compatibility fallback, identified in each sample's `sensorSource`.
- NVIDIA and Windows loops run independently. Timeouts retain at most one in-flight native request, preventing a stalled driver from building an unbounded task queue.
- Charts reuse paths, fonts, pens and brushes. Hidden/minimized/inactive charts stop their animation timer; hidden windows skip table/chart rendering while raw samples and warnings continue.
- Process cells update in place. Incident metadata is listed without deserializing every replay, and full samples load only when selected.
- Raw JSONL is flushed per sample. Incident post-windows checkpoint every five seconds and on completion; the initial pre-window is saved immediately.
- No artificial working-set trimming or forced garbage collection is used.

## Reproduce

Build Release, close other GPU Watch instances, then run sequentially:

```powershell
.\release\GPUWatch.exe --data-dir C:\temp\gpu-watch-visible --benchmark C:\temp\gpu-watch-visible-report
.\release\GPUWatch.exe --data-dir C:\temp\gpu-watch-tray --benchmark C:\temp\gpu-watch-tray-report --background
```

Each run warms up for eight seconds, measures for approximately thirty seconds, writes `benchmark.json` and exits. A timer gap over three seconds restarts the measurement so sleep/resume cannot produce a falsely low CPU figure. Use isolated fresh directories and matching settings. The report contains mean/peak working set, private bytes, normalized CPU, allocation rate, NVIDIA collection latency/source, Windows source/errors and sampled self-engine peak/reporting floor.

中文：本次实测新版前台约 159 MB、后台约 148 MB，后台 CPU 约 0.15%；默认采样从 2 秒提高为 1 秒。数值随桌面活动、驱动和窗口状态变化，表中列出完整前后台结果。复测命令使用独立测试目录，不影响日常记录。
