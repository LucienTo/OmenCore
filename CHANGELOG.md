# Changelog

## 1.0.0 — 2026-11-10

First standalone release of OmenCore Lite, split from a fork of OmenCore 4.5.1.

- Windows 11 Quick Settings–style tray flyout, opened with the OMEN key or the tray icon.
- Performance modes Eco / Balanced / Performance: HP thermal policy, Windows 11 power mode (Eco = Best Power Efficiency), and on `8BAC`
  the GPU's cTGP + Dynamic Boost (live; measured about 75 W vs 100–110 W GPU power under load).
- Fan profiles Auto / Max / Custom curve. Auto hands the fans to HP's BIOS (Lite's thermal protection is off
  there, on in Max and Custom); exit leaves a temperature-matched level for the BIOS and keeps the saved profile.
- Calmer Custom curve: 5-second averaged temperature, 6 °C dead zone, 20 s before slowing down. On `8BAC` a
  0 RPM point stops the fans with Lite keeping control instead of handing them to the BIOS.
- Live CPU/GPU temperature and load, memory, fan RPM. CPU temperature from the package sensor.
- `8BAC` keyboard: one colour for all zones, colour and brightness sliders (EC registers).
- Opening Lite while it runs shows its flyout. Installed in Program Files, it asks for admin only once (an on-demand
  launch task); the start-with-Windows button only controls the log-on start.
- Setup (`OmenCoreLite-<version>-Setup.exe`, Inno Setup): installs to Program Files with a Start menu shortcut, an
  uninstaller in Settings > Apps and an optional start-with-Windows task; asks you to exit a running Lite first.
- Ships its own hardware worker; no full OmenCore install needed.
- Repository slimmed to Lite, OmenCore.Core, the hardware worker and Core's tests.
