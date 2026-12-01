# Third-party notices

## OmenCore

OmenCore Lite is built on **OmenCore** by **TheAntiPopAU (Matthew Hurley)** and its contributors:
<https://github.com/theantipopau/omencore>. `src/OmenCore.Core`, `src/OmenCore.HardwareWorker` and the tests in
`src/OmenCore.Core.Tests` come from OmenCore 4.5.1 (MIT licence, see `LICENSE`), with small opt-in additions for
Lite. All of OmenCore's hardware research (HP WMI BIOS commands, model database, fan hand-back behaviour) is theirs.

## PawnIO

`src/OmenCore.Lite/drivers/` holds the PawnIO userspace library (`PawnIOLib.dll`) and PawnIO modules (`*.bin`),
as shipped with OmenCore. The PawnIO driver itself is installed separately. Project and licences:
<https://pawnio.eu>.

## NuGet packages

Restored at build time, not stored in this repository. Each keeps its own licence:

- **LibreHardwareMonitorLib**: CPU/GPU sensors in the out-of-process hardware worker (MPL-2.0).
- **NvAPIWrapper.Net**: NVIDIA GPU code in `OmenCore.Core` (LGPL-3.0). It stays a separate, replaceable DLL.
- **Hardcodet.NotifyIcon.Wpf**: the tray icon.
- **HidSharp**, **CUE.NET**, **RGB.NET**, **NAudio**, **Microsoft.Toolkit.Uwp.Notifications**: used by parts of
  `OmenCore.Core` (peripheral RGB, audio, notifications) that Lite does not call but still compiles.
