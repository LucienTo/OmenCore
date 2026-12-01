# Board `8BAC` — evidence log (OmenCore Lite bring-up)

What was measured and read on board `8BAC` while bringing up **OmenCore Lite** (`src/OmenCore.Lite`), the
owner's personal tray app. Every claim is labelled:

- **Confirmed** — measured on this laptop (log line, probe output or the owner's direct observation).
- **Hypothesis** — fits the evidence but not proven; says what would prove it.

**Scope.** One physical machine: OMEN by HP Gaming Laptop 16-wf0xxx, board `8BAC`, BIOS **F.30**,
Intel Core i7-13700HX, RTX 4080 Laptop, HP WMI thermal policy **V1**, 2 fans, keyboard topology
`FourZoneWithoutNumpad (0x02)`. `8BAC` is **not** in `ModelCapabilityDatabase`, so OmenCore treats it as
"Unknown OMEN16 Model" (family defaults). Nothing here should be assumed to hold for another board.

Dates are 2026-11-10 (Europe/Amsterdam). Logs: `%LOCALAPPDATA%\OmenCore\logs\OmenCore_20261110_*.log`.

---

## 1. Summary

| Area | Status | Finding |
|---|---|---|
| Fan ceiling | Confirmed | Level 60 = ~6000 RPM; firmware Max ~6150 RPM (OGH shows 6000). Firmware default 55 is too low. |
| CPU temperature | Confirmed | WMI BIOS CPU temp reads 15–20 °C below the package sensor and freezes; ACPI zone `TZ00` sticks at 27.9 °C. Use the LHM/worker package temp. |
| Manual fan levels | Confirmed | `SetFanLevel` (`0x2E`) works (levels 20…60 verified by ear and by EC `FRPM`). Family defaults block them (`SupportsFanCurves=false`). |
| Performance modes | Confirmed | CPU PL1 comes from the mode at the **next boot** (Eco/Balanced 55 W, Performance 130 W); no live CPU route. GPU: Lite switches cTGP + Dynamic Boost live — ~75 W Eco vs 100–110 W Performance under load. §3.4, §3.6. |
| Auto / hand-back to BIOS | Confirmed | The `0x10` heartbeat holds manual control; with it silenced the BIOS takes the fans back ~95 s later. Leaving Auto sends one heartbeat so Max responds at once. §3. |
| Keyboard colour | Confirmed | WMI ColorTable writes are accepted and ignored. Zone colours live in EC registers named by the BIOS (§4); writing them works, no commit needed. Lite's colour + brightness sliders work. |
| Keyboard brightness | Confirmed | Effectively on/off; Fn+F4 toggles it. OGH "intensity" changes colour, not brightness. |

---

## 2. Fans and temperatures

### 2.1 Fan ceiling — confirmed
- Firmware reports V1 "classic krpm range", max level **55** (OmenCore default for unknown V1 boards).
- Owner: OGH shows **6000 RPM** at Max. Lite on Max: **~6150 RPM**. EC `FRPM` (§2.4) read **59** (×100) on Max.
- Same ceiling as the measured `8D87` (level 60 = 6000 RPM, linear; upstream OmenCore `docs/8D87-EVIDENCE.md`).
- Lite uses `MaxFanLevelOverride = 60` for `8BAC` only.

### 2.2 CPU temperature source — confirmed
- WMI BIOS CPU temp vs LHM package temp, same moment: 52 vs 66, 64 vs 81, 56 vs 74 °C. HWiNFO agreed with LHM.
  Lite showed ~50 °C while HWiNFO showed 85 °C.
- WMI temp repeatedly "frozen" (`🥶 CPU temperature appears frozen`); ACPI `TZ00_0` constant 27.9 °C.
- Same pattern as the #129 models in `WmiBiosMonitor.ShouldPreferWorkerCpuTemp` (16-n0, 16-xd0, 17-ck…).
- Lite calls the new opt-in `WmiBiosMonitor.PreferWorkerCpuTemperature()` on `8BAC`.

### 2.3 Manual levels and curves — confirmed
- Family defaults: `SupportsFanCurves=false` → "Custom fan curve skipped; this model is limited to OEM fan
  profiles" and "ForceSetFanSpeed skipped; manual fan levels are disabled" (watchdog failsafe also skipped).
- Direct level writes succeed and the fans follow (thermal protection's 56/56, curve levels 22…37).
- Lite enables `SupportsFanCurves` for `8BAC` through `HardwareBringup`'s `tuneModelConfig` hook.

### 2.4 Fan speed readback — confirmed
- WMI RPM readback returns null on this board ("Fan RPM readback returned null").
- EC `0x11` (`FRPM`, named by the DSDT) is the fan speed the EC is **targeting**, in hundreds of RPM — **not** a
  tachometer: it equals a just-written level in the same millisecond (17:38 run: bridge 33 → "FRPM 3300", 30 → 3000)
  and reads 100 after `SetFanLevel(100,100)`. It does follow the BIOS's own target once the BIOS owns the fans
  (59 on Max, 11 → 0 at the idle stop, 16:54:57–58). No tachometer exists in EC `0x00`–`0xFF` (§3.5).
- **HP WMI `GetFanLevel` (`0x2D`) is very likely a measured speed** (100 RPM steps): it reports *different* values per
  fan although Lite always commands both equally — 61/62 on Max (the "6150 RPM" footer = their average), 20/23, 23/26,
  24/26 while Max was being ignored — and the core's Max watchdog relies on it to see whether fans respond. Strong
  inference, not a confirmed tachometer.
- Lite footer: `GetFanLevel` outside Auto ("RPM"); in WMI-quiet Auto (no WMI calls allowed) the EC target `FRPM`,
  labelled "RPM target".
- Until then Lite's footer RPM was an **estimate**: `WmiBiosMonitor` falls back to `GetFanLevel` (`0x2D`) × 100
  when `GetFanRpmDirect` (`0x38`) returns nothing, so it showed the commanded level, never the BIOS idle stop.
  Lite now shows `FRPM` (the EC target, capped at the ceiling) via PawnIO, no WMI.

### 2.5 BIOS idle fan-stop — confirmed
- Under BIOS control the fans stop completely at idle (0 RPM) and restart when warm. 0 RPM after a hand-back
  is not a fault by itself; the test is whether they start again under load.

---

## 3. Auto: handing the fans back to the BIOS

### 3.1 What was tried (all confirmed by log)

| Run | Hand-back sequence | Lite running? | Result |
|---|---|---|---|
| 14:40 | Max off, `Default`, level-20 hint, no `(0,0)` clear, Cool keepalive | yes | Pinned ~2000 RPM until 96–100 °C emergency (upstream OmenCore roadmap **K.17** symptom) |
| 15:14 | Same, hint skipped (`SkipV1FanLevelHint`) | yes | Custom's last level stayed latched |
| 15:39 | Floor clear `SetFanLevel(0,0)` on, Cool keepalive | yes | **0 RPM for 2 min → 96 °C THERMAL EMERGENCY**. Floor clear is unsafe here. |
| 16:17 | Keepalive stopped, one "bridge" level 29 written, nothing else | yes | Level held ≥130 s, no change |
| 16:33 | Max off, `Default`, **no level written**, keepalive stopped | yes, 5½ min | Fans stayed at full speed, no change |
| 15:31, 16:39, 16:53 | Lite **exit** sequence (`FanService.Dispose` + `ResetEcToDefaults`) | no | BIOS took over **68 s** (16:39) and **89 s** (16:53, EC `FRPM`) later |

### 3.2 What it means
- **Confirmed:** while Lite runs, the last manual fan level is held indefinitely, with or without the countdown
  keepalive. After Lite exits, the BIOS reclaims the fans after ~70–90 s.
- **Not a 120 s countdown in EC `0x62`–`0x64`:** a read-only probe saw `0x62`=22, `0x63`=32, `0x64`=51 constant
  for 200 s across a hand-back. The DSDT names `0x63` `SMCM` (SMBus command), not a fan countdown (OmenMon's XFCD).
- **Not the `WMIS` flag:** HP's WMI handler sets `WMIS` (EC `0xA3` bit 4) on every call (§5) and nothing in
  ACPI clears it, but it read **1 throughout**, including after the BIOS had taken the fans back.
- **Hypothesis (leading):** something Lite keeps doing while running holds manual control — most likely its
  constant HP WMI traffic (the monitor reads temps/fan levels about once a second; an `HpWmiBios` heartbeat runs
  every 60 s). The ~70–90 s release after exit would then be the EC's own timeout from the last WMI call.
  **Test:** stop all HP WMI calls while in Auto and see whether the BIOS takes over ~70–90 s later.
- Supporting note in OmenCore's own source (`HpWmiBios` class summary): "2023+ OMEN models (13th gen Intel and
  newer) require periodic 'heartbeat' WMI queries to keep fan control unlocked" — this board is a 2023 13th-gen.
- **CONFIRMED (17:06 run):** `HpWmiBios.SuppressBackgroundReads` (opt-in, process-wide) drops the background read
  commands `0x10` (heartbeat), `0x23`, `0x26`, `0x28`, `0x2D`, `0x2F`, `0x38`; writes still pass. Max → Auto at
  17:06:37 (last firmware call), then ~700 reads suppressed (~6/s), "other WMI commands sent: none". EC `FRPM`
  6100 RPM at 17:08:07, **0 RPM** at 17:08:37; owner's stopwatch 1:37 → ~17:08:14. **With Lite still running,
  the BIOS reclaimed the fans ~95 s after the last HP WMI call** — same as after an exit (68–89 s).
- **Conclusion:** on `8BAC` any HP WMI call (reads included) keeps manual fan control; ~1.5 min of WMI silence
  returns the fans to the BIOS. Explains upstream roadmap K.17 and every stuck-Auto run above.

### 3.3 Current Lite behaviour on `8BAC`
- Auto ("WMI-quiet Auto"): hand-back writes (Max off, `Default`), then the chosen Quiet/Performance policy, then one
  temperature-matched "bridge" level (default curve + safety floor) — then **no HP WMI calls at all**: the policy
  keepalive is stopped and background reads are gated. The BIOS takes over ~95 s later. A mode change in Auto sends
  that one policy write and goes quiet again. Any other fan mode lifts the gate.
- **Confirmed (owner, 17:17 run):** Max → Auto hands back after ~1:30 in both Balanced and Quiet (log: bridge level 23
  at 17:20:41, "other WMI commands sent: none", EC `FRPM` 2300 → 0 between 17:21:56 and 17:22:26).
- **Confirmed (17:22 run):** once the BIOS owns the fans, `SetFanMax(true)` is accepted but ignored ("External fan reset
  suspected - Max mode re-applied" ×2); only the core's level-ceiling fallback (`SetFanLevel(100,100)`, 17:23:09) moved
  them, ~35–55 s after the click.
- **Confirmed (17:32 run):** writing the ceiling level *before* `SetFanMax(true)` did not help — Max 1 s after a hand-back
  stayed at levels 23/26 until the core fallback (`SetFanMax(true)` then `SetFanLevel(100,100)`, 17:33:12) again moved
  the fans. Order matters after a hand-back; at a fresh start level-then-Max worked at once. Lite now sends the
  fallback's own pair (Max, then level 100) immediately (pending retest).
- **Confirmed (17:40 run):** the order is not the issue, timing is. Max 7 s after Auto (BIOS not yet in control) worked
  at once; Max at 17:42:46, after ~1:48 in Auto (BIOS in control), was ignored (levels 20/23) with the same
  `SetFanMax` → `SetFanLevel(100,100)` pair, while temp/level reads had already resumed. Writes earlier started working
  35–55 s after such a click — within the 60 s heartbeat (`0x10`) period.
- **CONFIRMED (owner, build `FF2A76B2…`):** sending one heartbeat (`HpWmiBios.SendHeartbeatNow`, fan-count query
  `0x10`) the moment Lite leaves Auto makes Max respond immediately after a full hand-back. So on `8BAC` the `0x10`
  heartbeat re-unlocks manual fan control once the BIOS owns the fans; other reads (`0x23`, `0x2D`) do not.
- **Confirmed (owner):** exit with the temperature-matched fan level works; Lite restarts in the saved fan mode.
- Exit: after the core shutdown sequence, Lite's last firmware call is one temperature-matched fan level, so the
  ~70–90 s until the BIOS takes over runs at a sensible speed. The saved fan mode is not changed (pending retest).
- Open: does Quiet/Performance still hold once the keepalive is off and the BIOS owns the fans? (needs a power test)
- The level-0 floor clear is off (§3.1, 15:39). OmenCore's thermal protection (90 °C ramp, 95 °C full) and the
  watchdog stay active and have fired correctly several times.
- Bug fixed on the way: Lite never fed `HardwareWatchdogService.UpdateTemperature`, so the watchdog declared a
  freeze after 90 s and pinned the fans at 90 %. Lite now feeds it from `FanService.ThermalSamples`.

### 3.4 Performance modes
- Firmware accepts the WMI thermal policy (`SetFanMode`): Quiet → Cool `0x50`, Balanced → Default `0x30`,
  Performance → Performance `0x31` (log: "Performance mode set: Quiet → Cool").
- Power effect not measured yet (planned: Cinebench + HWiNFO CPU Package Power, Quiet vs Performance).
- With Max or Custom active the keepalive maintains the fan state, not the policy; they do not fight.
- **Confirmed (owner, HWiNFO):** switching Eco / Balanced / Performance does **not** change the Intel limits HWiNFO
  reads — PL1 55 W, PL2 130 W (Static and Dynamic) in every mode.
- **18:44 Cinebench run (Auto):** every switch reached the firmware with readback (Cool, Default, Performance), but the
  CPU hit 96–97 °C (two THERMAL EMERGENCY events), so it was temperature-limited; the early drop the owner saw is most
  likely normal PL2 → PL1 turbo decay (Lite was already in Eco from start-up). Inconclusive for power.
- **Confirmed (19:04 read-only EC snapshots, fan profile Max):** EC `0x59` `OGHM` holds the active mode — Eco `0x50`,
  Balanced `0x30`, Performance `0x31`, back to `0x50` on Eco. `SUPL`/`SPPT`/`FPPT` (`0x8D`–`0x8F`) stay 0 (unused on this
  Intel board). With Lite writing level 100 each time, the EC fan target read 64 in Eco/Balanced and 100 in Performance.
- **What the BIOS does with the mode (SSDT11 `WMID.GC1A`, handler for command `0x1A`):** `OGHM = mode`, `Notify(NPCF)`;
  then on AC: if `mode & 1` (Performance) → `OPL1 = 0x82` (PL1 130 W), `OPL2 = 0x82`, `OPL4 = 0xC8` (200 W); else (Balanced
  and Eco alike) → `OPL1 = 0x37` (**PL1 55 W**), `OPL2 = 0x82`, `OPL4 = 0xC8`; then `SSMP = 0xDB`. `OPL*` live in CMOS
  (`CMSI`/`CMSD` index/data); `SSMP` is I/O port `0xB2` (software SMI), so SMM is asked to apply them.
  SSDT19 `NPCF`: Performance bit enables NVIDIA Dynamic Boost (`ACBT` ≠ 0) and a larger GPU budget (`ATPP`); Balanced/Eco
  set `ACBT = 0`. **So Balanced and Eco have identical power limits; only Performance raises CPU PL1 and GPU boost.**
- Also present: command `0x29` (`GC29`) sets `OPL2`, `OPL1`, `OPL4` directly plus the GPU TPP (`NPCF.OTPP`), and `0x2A`
  (`GC2A`) reads them back.
- **Observed (owner, 19:1x):** after a restart HWiNFO shows **PL1 90 W** (PL2 130 W) while Lite started in Eco (log 19:16:55
  "Quiet → Cool"); switching modes live — in Lite **or in OGH** — does not change PL1/PL2. 90 W is neither `GC1A` value
  (55/130). **Hypothesis:** the CMOS limits are only applied at boot, and the 90 W was stored by OGH (possibly via `0x29`)
  during the owner's OGH test before the restart. **Test:** restart again with Lite in Eco → expect PL1 55 W.
- **CONFIRMED (owner, next restart):** PL1 **55 W** with Lite in Eco. The CPU power limits from the mode are applied at
  **boot** (from CMOS), not live: Eco/Balanced → 55 W, Performance → 130 W from the next start; OGH can store its own (90 W).
- **Observed (owner):** OGH shows live fan RPM in every mode and fan profile, including Auto — so HP WMI reads alone do not
  keep manual control (consistent with the 17:42 run). Lite experiment: Auto phase 2 (after 120 s) resumes reads but keeps
  the `0x10` heartbeat blocked (`HpWmiBios.SuppressHeartbeat`, opt-in); the log records the EC target every 30 s.
- **CONFIRMED (19:23 run):** with reads ON and only the heartbeat blocked, the BIOS took the fans back: last write
  19:25:59 (thermal-protection release), EC target 5100 → **2300 by 19:26:42** with no Lite write; owner saw live RPM
  5500 → 2450. So plain reads do **not** hold manual control; the `0x10` heartbeat is the one that matters. Same run:
  two startup THERMAL EMERGENCY events (96 °C) while the fans sat at the startup bridge level (2700) during the silent
  wait. Next: heartbeat-only gate from the start of Auto.
- **Lite now (pending retest):** Auto = hand-back writes + policy + bridge level, then **only the `0x10` heartbeat is
  blocked** (reads stay on: live RPM and temps throughout). Leaving Auto lifts it and sends one heartbeat. The flyout
  notes that the mode's CPU power limit applies after a restart.

### 3.6 Live power: GPU boost and the Windows power mode
- **No live CPU PL1 route for Lite.** OGH does not change PL1/PL2 live either (above). Intel DTT (`dptftcs`, `ipfsvc`
  running) moves PL1 at runtime through its kernel driver (MMIO, MCHBAR + `0x59A0`; the DSDT's own `SPL1` uses the same
  register). The shipped PawnIO modules cannot write it: `IntelMSR.bin` exports only `ioctl_read_msr` (no write), and
  `LpcACPIEC.bin` only port I/O. **Repo bug:** OmenCore calls `ioctl_msr_read` / `ioctl_msr_write`
  (`PawnIOMsrAccess.cs`, `LibreHardwareMonitorImpl.cs`, `OmenCore.HardwareWorker/Program.cs`), so every PawnIO MSR read
  fails with HRESULT `0x80070002`; `GetPowerLimitStatus` reports that as "locked".
- **Observed:** PL1 read 70 W in HWiNFO after a boot that started at 90 W, with no Lite PL write — consistent with DTT
  adjusting it. Not attributed yet.
- **Windows power mode:** OGH does not change it (owner). OmenCore's `PowerPlanService` only switches classic plans and
  this laptop has only "Balanced". Lite now sets the Windows 11 power-mode overlay (`PowerSetActiveOverlayScheme`):
  Eco/Balanced → Balanced, Performance → Best Performance. Effect on PL1 via DTT: not measured.
- **GPU (SSDT19 `NPCF`, units 1/8 W):** in Performance `ACBT` (cTGP) = `0x168` = **45 W**, Dynamic Boost max `AMAT` =
  `0xA0` = **20 W** (for this `GPTP`); Eco/Balanced `ACBT = 0`. `nvidia-smi`: default 80 W, max **145 W** = 80 + 45 + 20.
  But the cTGP offset only reaches the GPU when `NPCF.CTGP = 1`, and Dynamic Boost needs `DTGP = 1` — both set by HP
  command `0x22` (`GC22`, AC only), read by `0x21`.
- **Confirmed (20:13, read-only `0x21`):** cTGP **OFF**, PPAB 0 — so Performance gave the GPU nothing extra.
- `GC22` copies byte 3 into `PEGP.GPSV` (NVIDIA GPS temperature target, ACPI default `0x57` = 87 °C). Core's
  `BuildGpuPowerPayload` sends 0 there; Lite uses a new opt-in `SetGpuPower(level, peakTemperatureC)` with 87.
- **Lite now:** Performance → `0x22` cTGP + PPAB on; Eco/Balanced → both off; re-applied when AC returns.
- **CONFIRMED (owner, GPU load, HWiNFO):** GPU power **~75 W in Eco**, **100–110 W in Performance**. The cTGP switch
  takes effect live. Full 145 W not reached in that test (likely load- or CPU-share-limited; not investigated).

### 3.7 BIOS Auto under load, and Lite's own Auto curves
- **Confirmed (2026-11-11 log + owner's HWiNFO log, Cinebench GPU 3 min, mode Performance, fans Auto):** the BIOS fan
  target (EC `FRPM`) stayed at **3700–4100 RPM** while the CPU package reached **94 °C** (at only ~32 W, heat from the
  GPU through the shared heatpipes) and the PCH **96 °C**. Earlier the same morning two THERMAL EMERGENCY events
  (96 and 97 °C, 11:41 and 11:53) during gaming, same picture. The BIOS can go to 6000 by itself (seen 11:33).
- **Confirmed:** Lite's thermal protection fired every time (SetFanMax, levels 51–58) but the EC target did not move:
  in heartbeat-quiet Auto the firmware owns the fans and ignores writes (§3.4). The safety net did not work in Auto.
- **Hypothesis:** the BIOS curve follows the EC's own CPU reading, which reads 15–20 °C below the package (§2.2).
- **GPU in the same run:** not throttling — thermal limit never, power limit 12 % of samples, "reliability voltage"
  89 % (max boost bin); 107 W average, 137 W peak, 2410 MHz, PCIe Gen 4, 0 receiver errors.
- **Tried and reverted (owner's choice, 2026-11-11):** Auto as a Lite curve per mode (plateaus 0/1200/2000/3000/4000
  RPM, level 0 at idle with Lite keeping control). The owner preferred HP's BIOS Auto. **Lite now:** Auto hands the
  fans to the BIOS every time (heartbeat-quiet hand-back, §3.3), and FanService's thermal protection is switched
  **off** while in Auto (`FanService.ThermalProtectionEnabled = false`): its writes were ignored there anyway. It stays
  on in Max and Custom. In Auto the CPU and GPU protect themselves by throttling (CPU ~100 °C, GPU 87 °C target).
- **Custom, 0 RPM (owner's choice):** a 0 RPM curve point writes fan level 0 with Lite keeping control (opt-in
  `ModelCapabilities.AllowManualZeroFanLevel`), instead of Core's 0 % → BIOS hand-back. §3.2's 96 °C event was a level 0
  that nothing re-evaluated; here the curve re-checks every 5 s and thermal protection is on. **Pending:** owner's
  check that the fans stop at 0 and restart when the curve rises.

---

### 3.5 Full-EC recording (17:58 run, read-only, all 256 registers at 4 Hz for 180 s)
- **No tachometer in EC `0x00`–`0xFF`:** nothing ramps gradually after Max. `0x11` `FRPM` and `0x14` `FWPM` move
  together and instantly (100 → 64 → 25) — both targets. A real fan-speed reading, if exposed, is likely in the extended
  EC space behind `EIDR`/`EIDW` (needs an index write to read — not attempted).
- **`0xF1` (0–100) / `0xF2` (0–20):** a fixed ~5.2 s internal EC cycle, independent of fan state and WMI calls.
- **No visible hand-back countdown register.**
- **Heavy EC polling appears to delay the hand-back:** last WMI call 17:58:58, `FRPM` still 25 at 18:01:19 (2 min 20 s),
  BIOS target 20 by 18:01:49 — the probe (1,024 EC reads/s) had stopped at 18:01:12. Light probes (≤13 regs at 1 Hz)
  did not interfere (16:53 run: 89 s). One observation, 30 s log resolution — plausible, not proven. The release timer
  is inside the EC firmware; an instant hand-back is not possible with what is known.

## 4. Keyboard

### 4.1 WMI colour table — confirmed ignored
- RGB payload probe (full app, Diagnostics → Keyboard): all 7 layouts accepted (`sent=ok`), readback stayed
  `#0F36FA` (`readback@1 = #000000`). Static-mode retest after setting a static colour in OGH: still ignored.

### 4.2 How OGH sets colour — confirmed
- Works only while the **HP Omen HSA service** (`HPOmenCap`, `OmenCap.exe`) runs; OGH's lighting page says the
  service "may have stopped running" otherwise.
- WMI-Activity trace during red/green/blue/zone changes: **no** HP WMI BIOS calls. USB trace (logman,
  `Microsoft-Windows-USB-UCX/USBHUB3/USBXHCI`): **no** transfers to HP HID `03F0:099C`.
- The service runs HP's kernel driver **`HPOmenCustomCapDriver`** (`hpomencustomcapdriver.sys`).

### 4.3 Where the colours live — confirmed (read side)
EC registers named by the DSDT (`PECM` field, memory-mapped EC at `0xFE0B0800`, same space as port EC):

| Zone | R | G | B |
|---|---|---|---|
| 1 | `0x08` `Z01R` | `0x09` `Z01G` | `0x0A` `Z01B` |
| 2 | `0x0B` `Z02R` | `0x0C` `Z02G` | `0x0D` `Z02B` |
| 3 | `0x26` `Z03R` | `0x28` `Z03G` | `0x29` `Z03B` |
| 4 | `0x1D` `Z04R` | `0x1E` `Z04G` | `0x57` `Z04B` |

Read-only probe while OGH changed colours: all four zones `0F36FA` → `FF0000` (red, 16:56:12) → `0FFA36`
(green, 16:56:26) → `0F36FA` (blue, 16:56:36). `0F36FA` is also what OmenCore's colour-table readback reported.

- OmenCore's `EcDirectBackend` assumes zone RGB at `0xB1`–`0xBC`. **Wrong on `8BAC`:** `0xB0` `CTMP` /
  `0xB1` `CTML` are CPU temperatures, `0xB3`/`0xB4` skin temperatures (DSDT names; an earlier read-only probe saw
  them drift like temperatures). Never enable EC keyboard writes against that map on this board.
- **CONFIRMED (18:15 test, HSA service stopped):** writing `Z01R/G/B` = `FF0000` (`0x08`/`0x09`/`0x0A`) turned one
  keyboard zone red immediately — no commit/apply register needed. Read-back `Z1 FF0000`, others unchanged; original
  `0F36FA` restored and read back. **`Z01` is the rightmost zone** (owner). Order of `Z02`–`Z04` not yet confirmed
  (likely continuing right → left).
- Earlier "next" note kept for history: the write could have needed a commit register; it did not.
- **Confirmed (owner):** the EC keeps the colours across sleep and restarts.
- Lite now has a Keyboard section (colour = hue slider, brightness = RGB scaling) writing all 12 zone registers via
  `AllowBoardSpecificWrites`, debounced to ≤ ~8 writes/s while dragging. **Confirmed (owner):** colour and brightness
  sliders both work on the keyboard. Test tool restores the original value; `PawnIOEcAccess` gained an opt-in
  `AllowBoardSpecificWrites` (exact addresses, per process; the full app never calls it) because the global allowlist
  rightly excludes keyboard registers.
- **Hazard spotted:** `PawnIOEcAccess.AllowedWriteAddresses` lists `0xB0`/`0xB1` as "Fan speed target CPU/GPU". On
  `8BAC` those are `CTMP`/`CTML` (CPU temperature, DSDT). Not reachable today (EC fan writes are off for unknown boards),
  but any EC fan backend enabled for this board must not use them.

### 4.4 Brightness
- Firmware brightness writes are accepted (`0xCA`, `0xB0`, `0xBB`) but the owner sees only off/full.
  `0xB9` `BRTS` (EC) and SSDT19's `AWMI.WMAA` (writes `BRTS` from `LEDB`) handle it. Fn+F4 toggles it.

---

## 5. ACPI tables (read-only)

- Tools: Intel ACPICA `iasl-win-20260408.zip` from `downloadmirror.intel.com/917620/`, SHA256
  `121F5E4F30B1DF63D09052294E4A605D4DEE2DFB9599FA24AF4AC6015DF02B70` (matches Intel's published hash; the exes are
  unsigned). `acpidump -b` (read-only), `iasl -d` per table. `msdm.dat` (embedded product key) deleted unread.
- DSDT: `HPQOEM 8BAC 00000002`, 662,152 bytes. 24 SSDTs.
- HP WMI handler: **SSDT11** `\_SB.WMID.WMAA` → `WHCM(Arg1, Arg2)`. Signature `SECU` (`0x55434553`); it sets
  `\_SB.PC00.LPCB.EC0.WMIS = One` before dispatching on `COMD` (`0x20008` = OmenCore `BiosCmd.Default`, …).
- Second handler: **SSDT19** `AWMI.WMAA` — keyboard backlight brightness (`EC0.BRTS = LEDB`).
- EC field maps: `ECMM` and `PECM` (both `SystemMemory 0xFE0B0800`), small `ERAM` (`EmbeddedControl`,
  `0x5F`–`0x61`). `FANG`/`FANW` use `EIDR`/`EIDW` (indexed access to extended EC space) — likely where fan
  control state lives; not yet followed.
- Selected fields: `0x04` `WMIM`, `0x0F` `FANE` (bit 0) / `FNSW` (bit 3), `0x11` `FRPM`, `0x12` `FNMX`,
  `0x13` `FNMN`, `0x14` `FWPM`, `0x19` `FNTV`, `0x1F` bits 6–7 `KBBT`, `0x59` `OGHM`, `0x63` `SMCM`,
  `0xA3` bit 4 `WMIS`, `0xB0` `CTMP`, `0xB9` `BRTS`.
- Probe values (idle → Max → BIOS): `OGHM` 0x30, `WMIM` 0x00, `0x0F` 0x01, `FNMX` 37, `FNMN` 30, `FNTV` 255
  constant; `FWPM` 59 on Max, 0 then 20 later (meaning unclear).

---

## 6. Tools used (all read-only unless stated)

| Tool | What it does | Where |
|---|---|---|
| RGB payload probe | Sends 7 ColorTable layouts (WMI **write**), restores the original | Full app, Diagnostics → Keyboard |
| `omen-rgb-trace.ps1` | WMI-Activity + USB ETW trace while OGH changes colours | session scratchpad |
| `EcProbe` | Reads EC `0xB0`–`0xBF` | session scratchpad |
| `EcCountdownProbe` | Reads `WMIS`, fan and zone-colour EC registers once a second | session scratchpad |
| ACPICA `acpidump` / `iasl` | Dump and decompile ACPI tables | session scratchpad `acpica\` |

Delete the ACPICA folder (tools, tables, decompiled code) with:
`Remove-Item -Recurse -Force "<scratchpad>\acpica"` — the exact path is in the Lite session notes.

---

## 7. Open questions
1. ~~Auto hand-back~~ — solved (§3.2–3.3): WMI silence hands back after ~95 s; the `0x10` heartbeat takes control back.
2. **Performance modes:** GPU part solved (§3.6). Open: CPU package power, Eco vs Performance, after a restart in each;
   whether DTT follows the Windows power mode (PL1 live); whether the policy holds in WMI-quiet Auto without its keepalive.
3. ~~Keyboard colour write~~ — works (§4.3). Open: `Z02`–`Z04` physical order; whether colours survive sleep/reboot
   or get repainted by the HSA service when it runs.
4. **Extended EC space** behind `EIDR`/`EIDW`: where the fan control/timeout state is.
