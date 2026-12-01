# CLAUDE.md — OmenCore Lite

Guidance for AI agents working in this repo. Read `README.md`, `docs/OMENCORE_LITE.md` and
`docs/8BAC-EVIDENCE.md` first.

## What this is

OmenCore Lite: the owner's personal Windows 11 tray app for their HP OMEN 16-wf0xxx (board `8BAC`, BIOS F.30,
i7-13700HX, RTX 4080 Laptop). Open source in case others find it useful; no PRs to upstream are planned.
Built on OmenCore (github.com/theantipopau/omencore, MIT) — `src/OmenCore.Core`, `src/OmenCore.HardwareWorker`
and `src/OmenCore.Core.Tests` come from OmenCore 4.5.1.

## Layout

| Path | What |
|---|---|
| `src/OmenCore.Lite/` | The WPF tray app. `Services/LiteHardwareService.cs` = all orchestration + `BoardTuning`. |
| `src/OmenCore.Core/` | Hardware/service library (HP WMI BIOS, fans, EC via PawnIO, sensors). |
| `src/OmenCore.HardwareWorker/` | Out-of-process LibreHardwareMonitor worker; published next to the Lite exe. |
| `src/OmenCore.Core.Tests/` | xUnit tests for Core (~1500). |
| `installer/OmenCoreLite.iss` | Inno Setup script; `build-lite.ps1` compiles it to `artifacts\OmenCoreLite-<ver>-Setup.exe` (Inno Setup 6 in `%LOCALAPPDATA%\Programs`). |
| `build-lite.ps1` | Publishes Lite + worker to `publish\lite-win-x64\` and a zip to `artifacts\`. |

## Build & test

```powershell
dotnet build OmenCoreLite.sln
$env:DOTNET_SYSTEM_GLOBALIZATION_INVARIANT = "1"   # the owner's machine is nl-NL; tests assume invariant formatting
dotnet test src\OmenCore.Core.Tests\OmenCore.Core.Tests.csproj
powershell -ExecutionPolicy Bypass -File .\build-lite.ps1
```

Publishing fails while Lite is running (the exe is locked): ask the owner to exit it first.

## Working rules

1. **Evidence first.** Label everything *confirmed* (measured on the laptop) or *hypothesis*. Record results in
   `docs/8BAC-EVIDENCE.md`.
2. **Hardware writes need the owner's OK.** Never write EC registers, MSRs or new BIOS commands without asking
   and saying exactly what will be written. Probes are read-only unless agreed.
3. **Board tuning stays board-specific.** New behaviour goes into `BoardTuning`, only for V1 boards it was
   verified on. Core changes must be opt-in so OmenCore's defaults stay intact.
4. Don't commit, push or publish without the owner's go-ahead.

## Hard-won facts (8BAC)

- HP WMI heartbeat `0x10` keeps manual fan control; the BIOS reclaims ~95 s after it stops. Reads don't hold
  it. After the BIOS reclaims, fan writes are ignored until a heartbeat.
- Auto on 8BAC = BIOS hand-back (owner's choice). BIOS Auto can hold ~4100 RPM at 94–97 °C; Lite's thermal
  protection is off in Auto (writes ignored there) and on in Max/Custom. In Custom, a 0 RPM point = fan level 0 under
  Lite control (opt-in `AllowManualZeroFanLevel`, 8BAC only); Core's default maps 0 % to a BIOS hand-back.
- Level-0 floor clear while manual control is held stopped the fans → 96 °C emergency. Never re-enable.
- Fan ceiling level 60. WMI CPU temperature is 15–20 °C low: use the worker's package temperature.
- CPU PL1 from the mode is stored in CMOS and applied at boot only. No live CPU PL route (Intel DTT, read-only
  PawnIO MSR module).
- GPU: HP `0x22` byte 3 = NVIDIA GPS temperature target (ACPI default 87 °C); never send 0 on this board.
- Keyboard colours: EC `0x08–0x0D`, `0x26/0x28/0x29`, `0x1D/0x1E/0x57`; HP WMI colour table is ignored.
- Firmware Max must always be released: `FirmwareMaxPairingGateTests` enforces it in Core and Lite.
