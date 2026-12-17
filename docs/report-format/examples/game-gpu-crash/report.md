# 50cal incident report: gpu_tdr — GPU driver timeout (TDR)

<!-- 50cal-report incident v2.2 | id 20261213-200159_gpu_tdr | generated 2026-12-13T20:02:39+00:00 -->

## Summary
- **What happened:** GPU driver timeout at 2026-12-13 20:01:59 +00:00. Most likely (guess, score 0.65): Skyforge (SkyforgeClient-Win64-Shipping.exe): the GPU stopped executing the game's work (GPU crash / device removed), reported by the game engine.
- **When (T0):** 2026-12-13 20:01:59 +00:00. Other times in this report are seconds relative to T0 (T-30s = 30 s before).
- **Trigger:** live_event (Game crash report: Skyforge (SkyforgeClient-Win64-Shipping.exe) GPUCrash (Aftermath crash dump))
- **Program:** SkyforgeClient-Win64-Shipping.exe
- **Game running:** SkyforgeClient-Win64-Shipping.exe, started T-500s, average 87.2 FPS
- **Same type in the last 30 days:** 0 (all incidents: 0)

## Suspected causes
Ranked by a local rule engine. Scores are heuristic (0..1), not probabilities.

1. **Skyforge (SkyforgeClient-Win64-Shipping.exe): the GPU stopped executing the game's work (GPU crash / device removed), reported by the game engine** (confidence: medium, score 0.65, category gpu). Evidence: E9, E10, E11.
   - Check: Clean-install the GPU driver (NVIDIA installer: Custom > Perform a clean installation, or DDU in Safe Mode); if the crashes began after a driver update, roll back one version. Driver at the crash: 621.47 (11-28-2026).
   - Check: Remove any GPU overclock or undervolt (MSI Afterburner curves, NVIDIA App automatic tuning) and test at stock.
   - Check: In the game, lower the GPU load: turn off frame generation and ray tracing, cap FPS (e.g. 60), try DX11 or Vulkan if offered.
   - Check: Close overlays and other programs that render on the GPU (Discord/Steam/NVIDIA overlays, RTSS, Wallpaper Engine) and test again.
   - Check: Check Skyforge's known issues for this driver and engine version, and send the crash report with the .nv-gpudmp file to its developer: only they can decode it.
   - Check: On a laptop, set the GPU mode to discrete only (dGPU / MUX switch) in the vendor's control app, so the display does not switch between GPUs during the game.
2. **Recent GPU driver change** (confidence: low, score 0.35, category driver). Evidence: E12.
   - Check: Did the crashes start after this driver update? If yes, install the previous version with a clean install (or DDU) and compare.
   - Check: Check the driver's release notes / known issues for this game.
3. **Overheating may have contributed** (confidence: low, score 0.30, category thermal). Evidence: E8.
   - Check: Improve cooling and check fans; temperatures near the limit make hardware unstable.

## Key metrics at failure
Window T-119s to T+0s, 120 samples. Abnormal sensors first (⚠). 1 sensors omitted (always zero, constant, idle, or per-core duplicates).

| Hardware | Sensor | Type | Unit | Min | Avg | Max | Last | Flag |
|---|---|---|---|---|---|---|---|---|
| Ryzen 7 5800X | Core (Tctl/Tdie) | Temperature | °C | 88 | 91.9 | 96 | 90 | ⚠ CPU temperature reached 96 °C (limit 95) |
| L22B4PC0 | Charge/Discharge Rate | Power | W | 0 | 0 | 0 | 0 |  |
| Ryzen 7 5800X | CPU Total | Load | % | 60 | 60 | 60 | 60 |  |
| RTX 4070 | GPU Core | Load | % | 88 | 88 | 88 | 88 |  |
| RTX 4070 | GPU Package | Power | W | 200 | 200 | 200 | 200 |  |
| RTX 4070 | GPU Core | Temperature | °C | 66 | 66 | 66 | 66 |  |
| Generic Memory | Memory | Load | % | 60 | 60 | 60 | 60 |  |

### Key series (oldest to newest, one point every 3 s, last point = last reading)
- Ryzen 7 5800X / Core (Tctl/Tdie) (°C): 89 92 95 89 92 95 89 92 95 89 92 95 89 92 95 89 92 95 89 92 95 89 92 95 89 92 95 89 92 95 89 92 95 89 92 95 89 92 95 90

## Timeline
| T | Source | Event |
|---|---|---|
| T-500s | game | SkyforgeClient-Win64-Shipping.exe started |
| T-1s | game | SkyforgeClient-Win64-Shipping.exe session ended (game-closed) |
| T+0s | game | Skyforge crash report (Unreal Engine): GPUCrash, Aftermath crash dump |
| T+0s | monitor | Incident: Game crash report: Skyforge (SkyforgeClient-Win64-Shipping.exe) GPUCrash (Aftermath crash dump) (T0) |

## Evidence
Facts were recorded by Windows, crash dumps or sensors. Observations were derived from them by the rule engine.

- **E1** (fact, monitor): Report triggered by a live event at 2026-12-13 20:01:59 +00:00: Game crash report: Skyforge (SkyforgeClient-Win64-Shipping.exe) GPUCrash (Aftermath crash dump).
- **E2** (fact, game crash report): Unreal Engine crash report of Skyforge (SkyforgeClient-Win64-Shipping.exe) at 2026-12-13 20:01:59 +00:00: crash type GPUCrash, error "Aftermath crash dump", 496 s after the game started, engine 5.7.4-548173+++Skyforge+Live.
- **E3** (fact, game crash report): Skyforge (SkyforgeClient-Win64-Shipping.exe) at the crash: graphics API D3D12, GPU NVIDIA GeForce RTX 4060 Laptop GPU, driver 621.47 dated 11-28-2026, NVIDIA Aftermath GPU crash tracking on.
- **E4** (fact, windows event log): Skyforge (SkyforgeClient-Win64-Shipping.exe): the engine flagged IsRunningOnBattery=true, but the monitor recorded the charger as connected (Battery sensor: not discharging around the crash (Charge/Discharge Rate max 0 W)). The engine flag is a false positive: Unreal reads the battery charge flag, which also says 'battery' when a full battery is not charging on AC (e.g. Lenovo Conservation mode).
- **E5** (fact, game crash report): Skyforge (SkyforgeClient-Win64-Shipping.exe): the engine reported a stuck thread (Misc.IsStuck=true), typical when the CPU waits for a GPU that stopped responding.
- **E6** (fact, game crash report): NVIDIA Aftermath GPU crash dump written: C:\Users\<user>\AppData\Local\Skyforge\Saved\Crashes\UECC-Windows-5E7EC14A_0000\D3D12.0.2026.12.13-20.01.59.nv-gpudmp. The GPU state in it is encrypted; NVIDIA Nsight Graphics decodes it only together with the game's own shader debug data, so it is for the game's developer.
- **E7** (fact, game crash report): Skyforge (SkyforgeClient-Win64-Shipping.exe) log, last error lines before the crash: [2026.12.13-20.01.58:900] LogD3D12RHI: Error: GPU crash detected: DXGI_ERROR_DEVICE_HUNG | [2026.12.13-20.01.58:901] LogNvidiaAftermath: Aftermath crash dump written | [2026.12.13-20.01.59:000] LogWindows: Error: Fatal error!
- **E8** (fact, sensors): Sensor: CPU temperature reached 96 °C (limit 95) [Ryzen 7 5800X / Core (Tctl/Tdie)].
- **E9** (observation, rule engine (derived)): Unreal Engine crash report: crash type GPUCrash, "Aftermath crash dump"
- **E10** (observation, rule engine (derived)): NVIDIA Aftermath GPU crash dump written by the game
- **E11** (observation, rule engine (derived)): Engine reported a stuck thread (waiting for the GPU)
- **E12** (observation, rule engine (derived)): GPU driver changed 2.1 day(s) before the incident: GPU driver (NVIDIA GeForce RTX 4060 Laptop GPU): 566.14 (2024-12-10) -> 572.16 (2025-01-30).

## Relevant events
No relevant Windows events in the window.

## Crash dumps
None found in the window (minidumps may be disabled, or reading them needs administrator rights).

## Game crash reports
Written by the game engine's own crash reporter (Windows often logs nothing for these).

- T+0s: Skyforge (SkyforgeClient-Win64-Shipping), Unreal Engine 5.7.4-548173+++Skyforge+Live: **GPUCrash** (GPU crash), "Aftermath crash dump", 496 s after start
  - GPU: D3D12, NVIDIA GeForce RTX 4060 Laptop GPU, driver 621.47 (11-28-2026), Aftermath on
  - State: engine flag: on battery (unreliable, see Evidence), thread stuck
  - GPU crash dump: `C:\Users\<user>\AppData\Local\Skyforge\Saved\Crashes\UECC-Windows-5E7EC14A_0000\D3D12.0.2026.12.13-20.01.59.nv-gpudmp`
  - Game log, error lines before the crash:
    ```
    [2026.12.13-20.01.58:900] LogD3D12RHI: Error: GPU crash detected: DXGI_ERROR_DEVICE_HUNG
    [2026.12.13-20.01.58:901] LogNvidiaAftermath: Aftermath crash dump written
    [2026.12.13-20.01.59:000] LogWindows: Error: Fatal error!
    ```
  - Folder: `C:\Users\<user>\AppData\Local\Skyforge\Saved\Crashes\UECC-Windows-5E7EC14A_0000`

## Game session
- Game: SkyforgeClient-Win64-Shipping.exe, started T-500s, last recorded T-1s, session state: game-closed
- Frames: average 87.2 FPS, 1% low 41.5 FPS, 140 stutters
- Full session report: `C:\ProgramData\FiftyCal\sessions\SkyforgeClient-Win64-Shipping\20261213-195300_SkyforgeClient-Win64-Shipping.json`

## System snapshot
- OS: Microsoft Windows 10.0.26300
- CPU: Ryzen 7 5800X
- GPU: RTX 4070
- RAM: 31.3 GB
- Monitor: 50cal-monitoring 0.2.0

## Recent system changes (last 30 days, newest first)
- 2.1 days before T0 (noticed 2026-12-11 17:01:59 +00:00): GPU driver (NVIDIA GeForce RTX 4060 Laptop GPU): 566.14 (2024-12-10) → 572.16 (2025-01-30)

## History
- Earlier reports of type gpu_tdr in the last 30 days: 0
- All earlier incident reports in the last 30 days: 0

## Data gaps
None known.

## For the AI
- Facts are what Windows and the sensors recorded. Hypotheses are heuristic guesses ranked by a rule-based score (0..1), not measured probabilities.
- Times in the timeline and tables are seconds relative to T0; facts quote local time with UTC offset. BugCheck/Kernel-Power events are written by Windows after the reboot, so they come after T0.
- Metrics come from the black box journal, flushed to disk every few seconds, so the last 1-2 seconds before a power loss may be missing.

> This report was generated by 50cal-monitoring, a background monitor on the user's PC. Evidence lists what Windows, crash dumps and sensors recorded. Suspected causes come from a simple local rule engine and may be wrong: verify them against the Evidence, Timeline and Key metrics, and say so if you disagree. Missing data (Data gaps) is unknown, not normal: do not rule out causes that depend on it. Answer with: (1) the most likely root cause and why, (2) concrete steps to fix it, ordered from safe and easy to risky, (3) what extra data would confirm it. Reply in Russian.
