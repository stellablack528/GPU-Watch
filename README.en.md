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

## Windows downloads

Version **0.3.2**, Windows 11 x64:

- **[Windows installer](https://github.com/stellablack528/GPU-Watch/releases/download/v0.3.2/GPUWatch-v0.3.2-Windows-x64-Setup.exe)** (recommended)
- [Portable ZIP](https://github.com/stellablack528/GPU-Watch/releases/download/v0.3.2/GPUWatch-v0.3.2-Windows-x64.zip)
- [SHA-256 checksums](https://github.com/stellablack528/GPU-Watch/releases/download/v0.3.2/GPUWatch-v0.3.2-SHA256SUMS.txt)

Both packages include the .NET 10 LTS Windows Desktop runtime; no separate runtime installation is needed. Setup supports Chinese/English, desktop and Start menu shortcuts, upgrades and uninstall through Windows Settings. Extract the entire portable ZIP before running GPUWatch.exe.

Exit GPU Watch, including tray instances, before upgrading. Settings and recordings remain in `%LOCALAPPDATA%\GPUWatch` and are preserved during upgrade and uninstall. Chinese and mint light remain the defaults. Snapshot, replay, thermal alerts, per-category notification deduplication and local recording remain available.

When NVML is unavailable, collection falls back to `nvidia-smi` and periodically retries the native interface. Unsupported optional fields remain missing. Full sensors currently support NVIDIA; Intel/AMD may expose Windows engine readings.

Defaults: heat at 85°C for 10s, low-load heat at 80°C for 30s, informational capture at ≥95% load for 8s. Thermal counters establish a startup baseline and track subsequent increments. Gaps and sleep interrupt sustained-duration rules. Adapter A/B are session-local groups; consider timestamps when comparing PIDs and keep engine percentages separate. Second-level polling retains trends and incidents but does not resolve every millisecond spike.

## Process details

Click a process row or press Enter to open an in-app, non-modal details card. It shows local application metadata, an icon, purpose, publisher file metadata, version, start time and file location, plus sampled engine activity and a one-minute engine peak for the selected adapter. Copy details or open the file location explicitly with the provided buttons.

Metadata loads asynchronously on demand with a bounded cache. Collection continues while viewing details. Process handles are released when the card closes; exited processes and reused PIDs do not attach to a replacement process. No Task Manager, elevation, online lookup or telemetry upload is involved.

## Local storage

Data stays in `%LOCALAPPDATA%\GPUWatch`: `settings.json`, `logs`, `incidents`. Default retention is 7 days / 200 MB, rotating only this app's named recordings.

Persisted fields include timestamps, GPU model/driver, sensors, process names/PIDs, engine identities and selected driver-event summaries. Full process paths, command lines, usernames, machine name, GPU UUIDs and screenshots are excluded from recordings and exports. File locations are read on demand for the local process details card only. Raw fallback XML is parsed only in memory. Exports reveal application names and usage times; review before sharing.

The application has no upload feature. It does not change drivers, fans, power or clocks, or install autostart entries. Keep recordings and crash dumps out of source control; `.gitignore` excludes common runtime output.

## Build and test

Windows with .NET 10 SDK:

```powershell
dotnet build src/GpuWatch.App/GpuWatch.App.csproj -c Release
dotnet run --project tests/GpuWatch.Tests/GpuWatch.Tests.csproj -c Release
dotnet publish src/GpuWatch.App/GpuWatch.App.csproj -c Release -p:DebugType=None -p:DebugSymbols=false -o release
```

Self-contained x64 build, downloading Microsoft runtime components:

```powershell
dotnet publish src/GpuWatch.App/GpuWatch.App.csproj -c Release -r win-x64 --self-contained true -o publish/win-x64
```

Use `--data-dir <folder>` for isolated development. The 28 regression tests require no NVIDIA hardware. Set `GPUWATCH_LIVE_TESTS=1` to add live NVML/PDH/event-log and thermal-counter-unit validation.

GitHub Actions builds, tests and provides Windows artifacts. Future maintenance should track a supported .NET release and broaden hardware validation.

[NVIDIA NVML](https://docs.nvidia.com/deploy/nvml-api/) · [Windows PDH](https://learn.microsoft.com/en-us/windows/win32/perfctrs/using-the-pdh-functions-to-consume-counter-data) · [Windows Event Log](https://learn.microsoft.com/en-us/windows/win32/wes/windows-event-log)

MIT License: [LICENSE](LICENSE).
