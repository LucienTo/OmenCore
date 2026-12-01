# OmenCore Lite

A tiny tray app for my HP OMEN laptop. Press the OMEN key, a little Windows 11-style panel pops up, and you can
switch performance modes, pick a fan profile and change the keyboard colour. That's it.

<p align="center">
  <img src="docs/images/flyout.png" alt="The OmenCore Lite flyout: performance modes, fan profile, CPU/GPU/RAM meters, keyboard colour and brightness, and fan RPM" width="400" />
</p>

## ⚠️ Please read this first

**This is built for one laptop: mine.** That's an OMEN 16-wf0xxx with board ID **`8BAC`** (BIOS F.30,
i7-13700HX, RTX 4080). Almost everything that makes Lite work well (fan limits, how the BIOS hands fans back,
the keyboard colour registers, the GPU power switch) was measured on this exact machine.

On any other OMEN it falls back to generic defaults and the tuned stuff is switched off. It might work, it might
do nothing, it might do something weird with your fans. **If you don't have an `8BAC` board, don't use this.**
Use **[OmenCore](https://github.com/theantipopau/omencore)** instead: it's the full app this is built on, and it
supports a lot of OMEN and Victus models.

Not sure which board you have? Run this in PowerShell:

```powershell
(Get-CimInstance Win32_BaseBoard).Product
```

If it doesn't say `8BAC`, this isn't for you.

## Why I made this

I didn't want HP's bloatware. To change a fan setting or a keyboard colour, HP wants you to run OMEN Gaming Hub:
a big app with game libraries, rewards, overlays and a store, plus a pile of HP background services and
analytics running all the time. It's slow to open and kept getting in the way, and I only ever touch four things:
performance mode, fans, keyboard colour, and a quick look at temperatures.

OmenCore is a great open-source replacement, but it's still a whole app with a dashboard, and more than I need.

So I wanted something that feels like part of Windows: a tray icon, a small flyout like Quick Settings, follows
my accent colour and dark mode, opens with the OMEN key, and stays out of the way the rest of the time. Along the
way I found out a lot about how this laptop's BIOS behaves, and Lite is tuned around that.

## What it does

- **Performance modes:** Eco, Balanced, Performance. Each sets HP's BIOS mode and the Windows power mode. On
  Performance it also turns on the GPU's extra power budget (cTGP + Dynamic Boost).
- **Fan profiles:**
  - **Auto** gives the fans back to the BIOS.
  - **Max** runs them flat out.
  - **Custom** follows your own temperature → RPM curve. It's smoothed so short CPU spikes don't make the fans
    yo-yo, and there's a safety floor so it can't go too low when hot.
- **Keyboard:** one colour for the whole keyboard, with a colour slider and a brightness slider.
- **Temps at a glance:** CPU and GPU temperature and load, memory, fan RPM.
- **Small stuff:** start with Windows, a pin to keep the panel open, the panel shows up over borderless games,
  and opening Lite again just shows the panel.

A couple of honest notes:

- The CPU power limit that comes with a mode only applies **after a restart**. The BIOS works that way, and HP's
  own app has the same limitation. GPU power, fans and the Windows power mode change straight away.
- In Auto, the BIOS is fully in charge, including how hot it lets things get. If you game, Custom or Max keeps
  things cooler.

## How it works (the short version)

Lite talks to the laptop the same way HP's software does: through HP's BIOS interface (WMI). For a few things
that interface can't do, like keyboard colours on this model, it writes to the laptop's embedded controller
through the [PawnIO](https://pawnio.eu) driver. Temperatures come from LibreHardwareMonitor, running in a
separate helper process so a crashing GPU driver can't take Lite down with it.

All the hardware logic is OmenCore's. Lite adds a small UI and a profile for my board on top. The long version,
with every measurement and how it was taken, is in [docs/8BAC-EVIDENCE.md](docs/8BAC-EVIDENCE.md), and how the app
is put together is in [docs/OMENCORE_LITE.md](docs/OMENCORE_LITE.md).

## Install

You'll need the [PawnIO](https://pawnio.eu) driver for keyboard colours and the fan RPM read-out. Close OMEN Gaming
Hub and OmenCore first: they'll fight Lite over the fans.

1. Download **`OmenCoreLite-<version>-Setup.exe`** from the Releases page (or build it, see below).
2. Run it and say yes to the admin prompt. Windows SmartScreen may warn about an unknown publisher, because the
   setup isn't code-signed: click **More info → Run anyway**.

It installs to `C:\Program Files\OmenCoreLite`, adds a Start menu shortcut and an uninstaller in Settings > Apps,
can set Lite to start with Windows, and starts it. If Lite is running, the setup asks you to exit it from the tray
first, so the fans get handed back to the BIOS properly. After that, opening it doesn't ask for admin anymore. Lite needs admin rights to talk to the
BIOS, so it sets up a scheduled task for that, which is also why it lives in Program Files.

To update, run the newer setup. To remove it: Settings > Apps > OmenCore Lite > Uninstall.

## Build

Needs the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0), and
[Inno Setup 6](https://jrsoftware.org/isinfo.php) for the setup (`winget install JRSoftware.InnoSetup`).

```powershell
powershell -ExecutionPolicy Bypass -File .\build-lite.ps1
```

The exes end up in `publish\lite-win-x64\`; the setup, a portable zip and their SHA256 files in `artifacts\`.
The version comes from `VERSION.txt`.

## Disclaimer

This messes with your laptop's BIOS, fans and embedded controller. It works on my machine; I can't promise it
works on yours, and I'm not offering support. Use it at your own risk. Not affiliated with HP; "OMEN" is HP's
trademark.

## Credits

- **[OmenCore](https://github.com/theantipopau/omencore)** by TheAntiPopAU and contributors. Lite is built on
  their work: the hardware library, the sensor helper, the tests and years of hardware research.
- **[PawnIO](https://pawnio.eu)** for the driver, **LibreHardwareMonitor** for sensors.

MIT licence, see [LICENSE](LICENSE). Third-party bits: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
