# GPU Watch

[简体中文](README.md) · Windows 11 · C# / WinForms · MIT

A lightweight local GPU monitor and incident recorder. Track temperature, utilization, VRAM, power, clocks, thermal counters and process GPU engines, then review what happened before and after an intermittent freeze.

Chinese and mint light are the defaults. Switch English and classic dark independently. The app name is always **GPU Watch**.

## v0.3: native collection

- NVIDIA NVML, Windows PDH and Windows Event Log APIs replace the persistent PowerShell collector and repeated process launches during normal monitoring.
- One-second sampling by default, independent NVIDIA/Windows loops, reusable native buffers and at most one outstanding read per collector.
- Cached chart paths, fonts and pens support 10 FPS scrolling with peak-preserving curves.
- Animation stops for hidden/minimized windows and inactive pages. Hidden windows skip table updates while collection, recording and notifications continue.
- Incident lists load replay samples on demand. Post-trigger snapshots checkpoint every five seconds; raw samples are written individually.

See [PERFORMANCE.md](PERFORMANCE.md) for measurements and reproduction, and [VALIDATION.md](VALIDATION.md) for verification coverage.

## Run

Extract the Windows artifact from GitHub Actions, or build into `release`. Open `GPUWatch.exe` with its companion DLL/JSON files. Requires the **x64 .NET 9 Windows Desktop Runtime**. No Python, collection scripts, background service or third-party NuGet packages are required.

- Live overview: a two-minute chart, risk summary, sensors and process engines across GPU adapters.
- **Snapshot** saves up to 60 seconds before a trigger immediately, then adds approximately 30 seconds afterward. Refresh incident replay after completion.
- **To tray** keeps monitoring; double-click the tray icon to restore. Closing the window exits.
- Settings control thresholds, sampling, retention and notifications. Each warning category notifies once across restarts; reset is optional. Later incidents still get recorded.
- Driver history shows selected display-driver events. ZIP export creates a local archive.

When NVML is unavailable, collection falls back to `nvidia-smi` and periodically retries the native interface. Unsupported optional fields remain missing. Full sensors currently support NVIDIA; Intel/AMD may expose Windows engine readings.

Defaults: heat at 85°C for 10s, low-load heat at 80°C for 30s, informational capture at ≥95% load for 8s. Thermal counters establish a startup baseline and track subsequent increments. Gaps and sleep interrupt sustained-duration rules. Adapter A/B are session-local groups; consider timestamps when comparing PIDs and keep engine percentages separate. Second-level polling retains trends and incidents but does not resolve every millisecond spike.

## Local storage

Data stays in `%LOCALAPPDATA%\GPUWatch`: `settings.json`, `logs`, `incidents`. Default retention is 7 days / 200 MB, rotating only this app's named recordings.

Persisted fields include timestamps, GPU model/driver, sensors, process names/PIDs, engine identities and selected driver-event summaries. Full process paths, command lines, usernames, machine name, GPU UUIDs and screenshots are excluded. Raw fallback XML is parsed only in memory. Exports reveal application names and usage times; review before sharing.

The application has no upload feature. It does not change drivers, fans, power or clocks, or install autostart entries. Keep recordings and crash dumps out of source control; `.gitignore` excludes common runtime output.

## Build and test

Windows with .NET 9 SDK:

```powershell
dotnet build src/GpuWatch.App/GpuWatch.App.csproj -c Release
dotnet run --project tests/GpuWatch.Tests/GpuWatch.Tests.csproj -c Release
dotnet publish src/GpuWatch.App/GpuWatch.App.csproj -c Release -p:DebugType=None -p:DebugSymbols=false -o release
```

Self-contained x64 build, downloading Microsoft runtime components:

```powershell
dotnet publish src/GpuWatch.App/GpuWatch.App.csproj -c Release -r win-x64 --self-contained true -o publish/win-x64
```

Use `--data-dir <folder>` for isolated development. The 25 regression tests require no NVIDIA hardware. Set `GPUWATCH_LIVE_TESTS=1` to add live NVML/PDH/event-log and thermal-counter-unit validation.

GitHub Actions builds, tests and provides Windows artifacts. Future maintenance should track a supported .NET release and broaden hardware validation.

[NVIDIA NVML](https://docs.nvidia.com/deploy/nvml-api/) · [Windows PDH](https://learn.microsoft.com/en-us/windows/win32/perfctrs/using-the-pdh-functions-to-consume-counter-data) · [Windows Event Log](https://learn.microsoft.com/en-us/windows/win32/wes/windows-event-log)

MIT License: [LICENSE](LICENSE).
