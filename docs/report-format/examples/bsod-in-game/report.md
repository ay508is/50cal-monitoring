# 50cal incident report: bsod — Blue screen (BSOD)

<!-- 50cal-report incident v2.2 | id 20261213-200159_bsod | generated 2026-12-13T20:04:09+00:00 -->

## Summary
- **What happened:** Blue screen (BSOD) at 2026-12-13 20:01:59 +00:00. Most likely (guess, score 0.85): BSOD VIDEO_TDR_FAILURE was caused by nvlddmkm.sys (NVIDIA graphics driver).
- **When (T0):** 2026-12-13 20:01:59 +00:00. Other times in this report are seconds relative to T0 (T-30s = 30 s before).
- **Trigger:** previous_session_ended_unexpectedly (previous monitoring session did not end cleanly)
- **Windows restarted:** yes, booted at T+60s
- **Game running:** Cyberpunk2077.exe, started T-2640s, average 71.4 FPS
- **Warnings shown before the incident:** 3 (see Alerts)
- **Same type in the last 30 days:** 1 (all incidents: 2)
- **Last stress test:** 3.1 days before, verdict StableWithWarnings

## Suspected causes
Ranked by a local rule engine. Scores are heuristic (0..1), not probabilities.

1. **BSOD VIDEO_TDR_FAILURE was caused by nvlddmkm.sys (NVIDIA graphics driver)** (confidence: high, score 0.85, category gpu). Evidence: E12.
   - Check: Clean-install the graphics driver (NVIDIA graphics driver) with DDU in Safe Mode, then install the latest version, or the previous one if the crashes started after an update.
   - Check: Remove GPU overclock/undervolt (Afterburner, vendor tools) and test at stock.
   - Check: On laptops also install the GPU driver from the laptop maker's site if the generic one keeps crashing.
   - Check: Confirm with WinDbg `!analyze -v` on C:\Windows\Minidump\121326-15187-01.dmp if the advice does not help.
2. **BSOD VIDEO_TDR_FAILURE: GPU or GPU driver** (confidence: high, score 0.75, category gpu). Evidence: E13, E14.
   - Check: GPU did not recover from a timeout. GPU driver, GPU overclock, GPU temperature or power.
3. **GPU stopped responding (driver timeout, TDR)** (confidence: medium, score 0.65, category gpu). Evidence: E6, E11.
   - Check: Remove GPU overclock/undervolt and test at stock.
   - Check: Clean-install the GPU driver (DDU), or try the previous driver version.
   - Check: Check GPU temperatures and power connector; a failing PSU can also cause TDRs.
4. **Overheating may have contributed** (confidence: low, score 0.30, category thermal). Evidence: E11.
   - Check: Improve cooling and check fans; temperatures near the limit make hardware unstable.

## Key metrics at failure
Window T-119s to T+0s, 120 samples. Abnormal sensors first (⚠). 1 sensors omitted (always zero, constant, idle, or per-core duplicates).

| Hardware | Sensor | Type | Unit | Min | Avg | Max | Last | Flag |
|---|---|---|---|---|---|---|---|---|
| RTX 4070 | GPU Core | Temperature | °C | 76 | 82 | 87.9 | 87.9 | ⚠ GPU temperature reached 87.9 °C (limit 87) |
| Ryzen 7 5800X | CPU Total | Load | % | 60 | 60 | 60 | 60 |  |
| Ryzen 7 5800X | Core (Tctl/Tdie) | Temperature | °C | 84 | 86 | 88 | 88 |  |
| RTX 4070 | GPU Core | Load | % | 97 | 97 | 97 | 97 |  |
| RTX 4070 | GPU Package | Power | W | 200 | 200 | 200 | 200 |  |
| Generic Memory | Memory | Load | % | 60 | 60 | 60 | 60 |  |

### Key series (oldest to newest, one point every 3 s, last point = last reading)
- RTX 4070 / GPU Core (°C): 76.1 76.4 76.7 77 77.3 77.6 77.9 78.2 78.5 78.8 79.1 79.4 79.7 80 80.3 80.6 80.9 81.2 81.5 81.8 82.1 82.4 82.7 83 83.3 83.6 83.9 84.2 84.5 84.8 85.1 85.4 85.7 86 86.3 86.6 86.9 87.2 87.5 87.9
- Ryzen 7 5800X / Core (Tctl/Tdie) (°C): 85 86.3 86 85.7 87 85 86.3 86 85.7 87 85 86.3 86 85.7 87 85 86.3 86 85.7 87 85 86.3 86 85.7 87 85 86.3 86 85.7 87 85 86.3 86 85.7 87 85 86.3 86 85.7 88

## Timeline
| T | Source | Event |
|---|---|---|
| T-2640s | game | Cyberpunk2077.exe started |
| T-600s | alert | [warning] Видеокарта греется: GPU 86 °C (порог 85 °C) |
| T-300s | windows | Microsoft-Windows-WHEA-Logger 17 (Warning): ErrorSource=PCI Express |
| T-280s | alert | [warning] Видеокарта греется: GPU 87 °C (порог 85 °C) |
| T-120s | windows | Microsoft-Windows-WHEA-Logger 17 (Warning): ErrorSource=PCI Express |
| T-41s | alert | [critical] Сброс видеодрайвера: Display 4101: nvlddmkm перезапущен |
| T-41s | windows | Display 4101 (Warning): display driver stopped responding and recovered, driver nvlddmkm |
| T+0s | monitor | Last metrics recorded by the black box (T0) |
| T+60s | monitor | Windows started again |
| T+75s | windows | Microsoft-Windows-Kernel-Power 41 (Critical): rebooted without clean shutdown, BugcheckCode 278, PowerButtonTimestamp 0 |
| T+95s | dump | KernelMinidump written: 121326-15187-01.dmp |
| T+110s | windows | Microsoft-Windows-WER-SystemErrorReporting 1001 (Error): bugcheck, 0x00000116 (0xffffb00012345010, 0xfffff804711f2a30, 0xffffffffc000009a, 0x0000000000000004), dump C:\Windows\Minidump\121326-15187-01.dmp |

## Evidence
Facts were recorded by Windows, crash dumps or sensors. Observations were derived from them by the rule engine.

- **E1** (fact, monitor): The previous monitoring session did not end cleanly; last metrics recorded at 2026-12-13 20:01:59 +00:00.
- **E2** (fact, monitor): Windows restarted after the incident (boot time 2026-12-13 20:02:59 +00:00).
- **E3** (fact, windows event log): BSOD recorded (BugCheck 1001) at 2026-12-13 20:03:49 +00:00: 0x00000116 VIDEO_TDR_FAILURE. Dump: C:\Windows\Minidump\121326-15187-01.dmp.
- **E4** (fact, windows event log): Kernel-Power 41 at 2026-12-13 20:03:14 +00:00: system rebooted without clean shutdown; BugcheckCode=0x00000116.
- **E5** (fact, windows event log): 2 corrected WHEA hardware error(s) in the window: Microsoft-Windows-WHEA-Logger 17 at 19:56:59: ErrorSource=PCI Express; Microsoft-Windows-WHEA-Logger 17 at 19:59:59: ErrorSource=PCI Express.
- **E6** (fact, windows event log): 1 GPU driver timeout/error event(s) (Display 4101 / GPU driver): Display 4101 at 20:01:18: display driver stopped responding and recovered, driver nvlddmkm.
- **E7** (fact, crash dump): Crash dump: C:\Windows\Minidump\121326-15187-01.dmp (KernelMinidump, 2026-12-13 20:03:34, 2343 KB).
- **E8** (fact, crash dump): Crash dump 121326-15187-01.dmp (read by the monitor): stop code 0x00000116 VIDEO_TDR_FAILURE, parameters 0xFFFFB00012345010, 0xFFFFF804701F2A30, 0xFFFFFFFFC000009A, 0x4, crash time 2026-12-13 20:02:00 +00:00, Windows build 26100, Small (minidump) dump, 4 drivers loaded.
- **E9** (fact, crash dump): In 121326-15187-01.dmp, bugcheck parameter 2 (pointer into the responsible display driver) 0xFFFFF804701F2A30 lies inside nvlddmkm.sys+0x1F2A30 (NVIDIA graphics driver).
- **E10** (fact, crash dump): Non-Windows drivers on the crashing thread's stack in 121326-15187-01.dmp (raw scan, most frequent first): nvlddmkm.sys (NVIDIA graphics driver).
- **E11** (fact, sensors): Sensor: GPU temperature reached 87.9 °C (limit 87) [RTX 4070 / GPU Core].
- **E12** (observation, rule engine (derived)): 121326-15187-01.dmp: bugcheck parameter 2 (pointer into the responsible display driver) = 0xFFFFF804701F2A30, inside nvlddmkm.sys+0x1F2A30
- **E13** (observation, rule engine (derived)): Stop code 0x00000116 VIDEO_TDR_FAILURE
- **E14** (observation, rule engine (derived)): GPU timeouts were logged before the BSOD

## Relevant events
| First | Last | Count | Source | Level | Details |
|---|---|---|---|---|---|
| T-300s | T-120s | 2 | Microsoft-Windows-WHEA-Logger 17 | Warning | ErrorSource=PCI Express |
| T-41s |  | 1 | Display 4101 | Warning | display driver stopped responding and recovered, driver nvlddmkm |
| T+75s |  | 1 | Microsoft-Windows-Kernel-Power 41 | Critical | rebooted without clean shutdown, BugcheckCode 278, PowerButtonTimestamp 0 |
| T+110s |  | 1 | Microsoft-Windows-WER-SystemErrorReporting 1001 | Error | bugcheck, 0x00000116 (0xffffb00012345010, 0xfffff804711f2a30, 0xffffffffc000009a, 0x0000000000000004), dump C:\Windows\Minidump\121326-15187-01.dmp |

## Crash dumps
- `C:\Windows\Minidump\121326-15187-01.dmp` (KernelMinidump, T+95s, 2343 KB)
  - Stop code: **0x00000116 VIDEO_TDR_FAILURE**; parameters: 0xFFFFB00012345010, 0xFFFFF804701F2A30, 0xFFFFFFFFC000009A, 0x4
  - Dump type: Small (minidump); crash time: T+1s; Windows build 26100; 32 logical CPUs; 4 drivers loaded
  - Faulting address (bugcheck parameter 2 (pointer into the responsible display driver)): 0xFFFFF804701F2A30 = **nvlddmkm.sys+0x1F2A30** (NVIDIA graphics driver)
  - On the crashing thread's stack: nvlddmkm.sys (NVIDIA graphics driver), crashing thread's stack (2 address(es))

## Alerts
Warnings the monitor showed to the user before the incident (thresholds are configurable).

- [warning] Видеокарта греется (×2, T-600s to T-280s): GPU 87 °C (порог 85 °C) Game: Cyberpunk2077.exe.
- [critical] Сброс видеодрайвера (T-41s): Display 4101: nvlddmkm перезапущен Game: Cyberpunk2077.exe.

## Game session
- Game: Cyberpunk2077.exe, started T-2640s, last recorded T-50s, session state: interrupted
- Frames: average 71.4 FPS, 1% low 48.2 FPS, 312 stutters, 3 s with no frames
- Finding [warning] gpu-hot: GPU above 85 °C for 9 minutes.
- Full session report: `C:\ProgramData\FiftyCal\sessions\Cyberpunk2077\20261213-191512_Cyberpunk2077.json`

### Graphics settings at session start
- **NVIDIA driver profile:** Cyberpunk 2077
- **Driver settings changed by 50cal:** 2026-12-12 20:01 UTC (can be rolled back in Bullet Monitor → Games)
- Driver: Max frame rate = 141 FPS (game profile, set by 50cal)
- Driver: DLSS Super Resolution preset override = Latest (game profile, set by 50cal)
- Note: Reading REDengine configs is not supported yet

## Last stress test
- 2026-12-10 18:01 (3.1 days before T0), test quick: **StableWithWarnings** (Stable with warnings), stop reason Completed
- Finding [warning] gpu-throttle: GPU clock dropped 12% at 87 °C: thermal throttling.

## System snapshot
- OS: Microsoft Windows 10.0.26100
- CPU: Ryzen 7 5800X
- GPU: RTX 4070
- RAM: 31.3 GB
- Monitor: 50cal-monitoring 0.2.0

## Recent system changes (last 30 days, newest first)
- 9 days before T0 (noticed 2026-12-04 20:01:59 +00:00): Windows: Windows 11 Home 24H2 build 26100.2454 → Windows 11 Home 24H2 build 26100.2605

## History
- Earlier reports of type bsod in the last 30 days: 1, the latest 2026-12-07 20:01:59 +00:00
- All earlier incident reports in the last 30 days: 2

## Data gaps
None known.

## For the AI
- Facts are what Windows and the sensors recorded. Hypotheses are heuristic guesses ranked by a rule-based score (0..1), not measured probabilities.
- Times in the timeline and tables are seconds relative to T0; facts quote local time with UTC offset. BugCheck/Kernel-Power events are written by Windows after the reboot, so they come after T0.
- Metrics come from the black box journal, flushed to disk every few seconds, so the last 1-2 seconds before a power loss may be missing.

> This report was generated by 50cal-monitoring, a background monitor on the user's PC. Evidence lists what Windows, crash dumps and sensors recorded. Suspected causes come from a simple local rule engine and may be wrong: verify them against the Evidence, Timeline and Key metrics, and say so if you disagree. Missing data (Data gaps) is unknown, not normal: do not rule out causes that depend on it. Answer with: (1) the most likely root cause and why, (2) concrete steps to fix it, ordered from safe and easy to risky, (3) what extra data would confirm it. Reply in Russian.
