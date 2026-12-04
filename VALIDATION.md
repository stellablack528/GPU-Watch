# Validation · 2026-12-04

Version: 0.3.0. Windows 11, NVIDIA GeForce RTX 2050, driver 617.42, x64 .NET 9.

- Release build succeeds without third-party NuGet dependencies.
- 25 deterministic regression tests pass. Coverage includes missing sensors, multi-GPU parsing, independent language/theme settings, counter baselines/resets, driver changes, sustained-duration rules, collection gaps, notification persistence/reset/migration, peak-preserving interpolation, pre/post windows, checkpointing, lazy replay loading and ZIP contents.
- With `GPUWATCH_LIVE_TESTS=1`, 26/26 tests pass. The additional test reads real NVML, Windows PDH and driver events, and compares native thermal counters with NVIDIA-SMI after converting nanoseconds to the existing microsecond schema.
- Native ABI sizes: NVML field values 40 bytes, NVML process records 24 bytes, PDH counter items 24 bytes.
- Windows counters return live process-engine data without PowerShell. NVML returns temperature, utilization, power, clock, VRAM, performance state, active throttle reasons, thermal counters and graphics process IDs on this PC.
- Event parsing tests exclude arbitrary event-data paths. Recordings exclude full process paths, command lines, usernames, screenshots, machine name and GPU UUIDs. Real telemetry and crash dumps are excluded from the source distribution.
- Chinese mint/dark and English layouts were checked at 144 DPI. v0.3 retains these layouts, uses shared fonts/cached drawing resources, and pauses hidden/minimized animation. Final Chinese mint UI and foreground/background measurements use real telemetry.
- Incident tests verify immediate pre-window persistence, completed 30-second post-window, five-second snapshot checkpoints, one raw JSONL row per sample and lazy replay export compatibility.

See [PERFORMANCE.md](PERFORMANCE.md) for measured overhead. No GPU stress test or synthetic hardware fault was used. The portable build requires x64 .NET 9 Windows Desktop Runtime. Native-library support and counter availability vary by driver/system.
