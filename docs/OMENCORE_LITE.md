# How OmenCore Lite works

Technical guide to `src/OmenCore.Lite`. For what it does and how to install it, see the [README](../README.md).
For the measurements behind the `8BAC` tuning, see [8BAC-EVIDENCE.md](8BAC-EVIDENCE.md).

---

## Processes and files

| Piece | Role |
|---|---|
| `OmenCoreLite.exe` | The tray app: flyout, OMEN key, all hardware decisions. Single file, self-contained, runs elevated. |
| `OmenCore.HardwareWorker.exe` | LibreHardwareMonitor in a separate process (CPU package temperature, GPU sensors). A native crash in a GPU library kills the worker, not Lite; Lite relaunches it. Found next to `OmenCoreLite.exe`. |
| PawnIO files (`src/OmenCore.Lite/drivers/`) | PawnIO userspace library and modules for embedded-controller (EC) access, bundled inside `OmenCoreLite.exe` and unpacked at start. Needs the PawnIO driver installed. |
| `%APPDATA%\OmenCoreLite\config.json` | Lite's settings: performance mode, fan profile, custom curve, keyboard colour, start-up options. |
| `%APPDATA%\OmenCoreLite\core\config.json` | OmenCore.Core's own settings, isolated from a full OmenCore install (`OMENCORE_CONFIG_DIR`). |
| `%LOCALAPPDATA%\OmenCore\logs\` | Logs. Lite's sessions start with "OmenCore Lite starting". |

## Start-up

1. `App.xaml.cs`: Lite starts as a normal app (manifest `asInvoker`). Without admin rights it runs the
   on-demand task `OmenCoreLite Launch` (admin, no UAC prompt) and exits; if that task is missing or points to
   another exe, it asks for admin once (`runas`). The admin copy: if Lite already runs, it signals the running copy
   to show its flyout (`OmenCoreLite_ShowFlyout` event) and exits. Otherwise it isolates the Core config, refuses
   to start if the full OmenCore app (`OmenCore.exe`) runs, and installs crash handlers that put the fans back to
   BIOS control. In the background it keeps the launch task pointing at itself, but only while it runs from
   Program Files (`ScheduledTasks.cs`); elsewhere it removes that task, because a user-writable exe started as
   admin is a privilege-escalation hole.
2. `LiteHardwareService`: `HardwareBringup` detects the board, HP WMI BIOS and EC access. If the board has a
   `BoardTuning` entry *and* uses thermal policy V1, the tuning is applied before the fan controller is built.
   Other boards get OmenCore's model database or family defaults unchanged.
3. Services: `FanService` (fan modes, curve loop, thermal protection), `HardwareWatchdogService` (fed from
   `FanService.ThermalSamples`), `PerformanceModeService`, `OmenKeyService`.
4. Saved performance mode and fan profile are re-applied after a short delay.

## Board tuning (`8BAC`)

`LiteHardwareService.BoardTunings` holds what was verified on the owner's laptop:

| Setting | Value | Why |
|---|---|---|
| Fan ceiling | level 60 (6000 RPM) | OGH shows 6000 at Max; the firmware default 55 is too low. |
| Thermal-policy modes | on | Without it, mode clicks did nothing on this board. |
| Manual fan levels / curves | on | Family defaults block Custom and the watchdog's failsafe. |
| Package CPU temperature | on | HP's WMI CPU temperature reads 15–20 °C low and freezes. |
| Heartbeat-quiet Auto | on | See *Auto* below. |
| EC fan target register | `0x11` | Fan RPM shown while HP WMI is silent. |
| Keyboard zone registers | 12 EC addresses | Colour per zone, named by the board's own ACPI tables. |
| GPU power temperature byte | `0x57` (87 °C) | See *Performance modes*. |

## Fan profiles

- **Max:** `FanService.ApplyMaxCooling`, then fan level 100/100 so the firmware really spins up.
- **Custom:** OmenCore's curve loop with the user's points and a safety floor (25 % of max at 65 °C, 40 % at
  75 °C, 60 % at 85 °C). Tuned to be calm: the curve input is the 5-second average of the hotter of CPU package and
  GPU (`FanService.CurveTemperatureAverageSeconds`), with a 6 °C dead zone and 20 s before slowing down; speeding up
  stays immediate. Thermal protection reads the raw temperatures. On `8BAC` a point at 0 RPM stops the fans with
  Lite keeping control (fan level 0, `ModelCapabilities.AllowManualZeroFanLevel`); the curve restarts them.
- **Auto:** on `8BAC`, HP's firmware keeps any manually set fan level for as long as the HP WMI "heartbeat"
  command (`0x10`) keeps arriving, and takes the fans back about 95 s after it stops. So Auto re-sends the
  thermal policy, writes one temperature-matched "bridge" level, stops the keep-alive and blocks only the
  heartbeat (`HpWmiBios.SuppressHeartbeat`). Reads continue, so temperatures and RPM stay live. Leaving Auto
  sends one heartbeat first; without it the firmware ignores Max for up to a minute. Lite's thermal protection
  is off in Auto (the BIOS owns the fans and ignores Lite's writes there; evidence §3.7) and on in Max and Custom.
- **Exit:** a temperature-matched level is written as the very last call, then the BIOS takes over. The saved
  profile is not changed, so the next start restores it.

## Performance modes

`ApplyPerformanceMode` does three things:

1. **HP thermal policy** (BIOS command `0x1A`): Eco → Cool, Balanced → Default, Performance → Performance.
   Changes fan behaviour at once. On `8BAC` the BIOS also stores the CPU PL1 for the **next boot** (55 W or
   130 W); there is no live CPU power-limit route (Intel DTT owns PL1 at runtime, and the PawnIO MSR module
   can only read).
2. **Windows 11 power mode** (`WindowsPowerMode.cs`, `PowerSetActiveOverlayScheme`): Performance → Best
   Performance, Balanced → Balanced, Eco → Best Power Efficiency. Re-applied when the power source changes.
3. **GPU power** (tuned boards only, HP command `0x22`): Performance → cTGP and Dynamic Boost on, otherwise
   both off. The firmware applies it live through NVIDIA's platform driver, on AC power only, so it is re-sent
   when the charger is plugged in. Byte 3 of this command becomes the GPU's temperature target, so Lite sends
   the board's default 87 °C rather than OmenCore's 0.

## Keyboard (`8BAC`)

HP's WMI colour table is accepted and ignored on this board. The zone colours live in EC registers
(`Z01R`…`Z04B` in the ACPI tables); Lite writes all twelve under a lock through PawnIO, which only allows
these addresses for this process (`PawnIOEcAccess.AllowBoardSpecificWrites`). Brightness scales the colour,
because the firmware's brightness is only on/off. The EC keeps the colour across sleep and restarts.

## Flyout

`Views/OverlayWindow.xaml` copies Windows 11 Quick Settings: DWM acrylic backdrop, accent colour from the
registry, live light/dark and accent updates (`SystemEvents.UserPreferenceChanged`). Sensor polling runs only
while the flyout is visible, on a background task.

## Source map

| File | What |
|---|---|
| `../../installer/OmenCoreLite.iss` | Setup: installs to Program Files, runs `OmenCoreLite.exe --register-startup` / `--unregister-startup` for the start-with-Windows choice, deletes both tasks on uninstall. |
| `Services/ScheduledTasks.cs` | The log-on and on-demand launch tasks (Task Scheduler API). |
| `App.xaml.cs` | Single instance, tray icon and menu, crash handlers, OMEN key wiring. |
| `Services/LiteHardwareService.cs` | All hardware orchestration and the `BoardTuning` table. |
| `Services/WindowsPowerMode.cs` | Windows 11 power-mode overlay. |
| `Models/LiteConfig.cs` | Settings, fan scale, curve safety floor; atomic save. |
| `Controls/FanCurveEditorControl.cs` | Interactive temperature × RPM curve editor. |
| `Views/OverlayWindow.xaml(.cs)` | The flyout. |
| `Views/FluentTheme.cs`, `Views/Icons.cs`, `Views/GlyphTemplateSelector.cs` | Theme brushes, drawn icons, icon templates. |

## Changes made to OmenCore.Core for Lite

All opt-in; OmenCore's own behaviour is unchanged when they are not used.

- `HardwareBringup(logging, config, tuneModelConfig)`: lets Lite adjust the model capabilities before the fan
  controller is built.
- `WmiBiosMonitor.PreferWorkerCpuTemperature()`.
- `HpWmiBios`: `SuppressHeartbeat`, `SuppressBackgroundReads`, `SendHeartbeatNow()`, and
  `SetGpuPower(level, peakTemperatureC)`.
- `PawnIOEcAccess.AllowBoardSpecificWrites(addresses, reason)`.
- `ModelCapabilities.AllowManualZeroFanLevel`: a 0 % fan request writes level 0 and keeps control, instead of a
  BIOS hand-back (the explicit Auto hand-back is unchanged).
- `FanService.CurveTemperatureAverageSeconds` (+ `RollingTemperatureAverage`): averaged fan-curve input.

## Known limits

- Tuned for one board. Other boards get OmenCore's defaults and no keyboard section.
- `PawnIOMsrAccess` (inherited from OmenCore) calls `ioctl_msr_read`/`ioctl_msr_write`, but the shipped
  `IntelMSR.bin` exports only `ioctl_read_msr`, so PawnIO MSR reads fail. Lite does not depend on them.
- CPU undervolting is not in Lite; on `8BAC` HP's OMEN Command Center does it through Intel's XTU service.
