using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using OmenCore.Hardware;
using OmenCore.Lite.Controls;
using OmenCore.Lite.Models;
using OmenCore.Models;
using OmenCore.Services;
using OmenCore.Services.Diagnostics;

namespace OmenCore.Lite.Services
{
    /// <summary>
    /// Standalone hardware orchestration service for OmenCore.Lite.
    /// Wraps OmenCore.Core's WMI BIOS, Fan, PerformanceMode and OmenKey
    /// services with no dependency on the full OmenCoreApp or OMEN Gaming Hub.
    /// All fan writes go through FanService so its serialisation, Max release, keepalive
    /// and 90°C thermal protection apply exactly as in the full app.
    /// </summary>
    public sealed class LiteHardwareService : IDisposable
    {
        private const string LegacyRunKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";

        /// <summary>Per-board settings Lite applies on top of OmenCore.Core's (unknown-board) family defaults.</summary>
        private sealed record BoardTuning(
            int FanLevelCeiling,
            bool ThermalPolicyModes,
            bool AllowManualFanLevels,
            bool AllowV1AutoModeFloorClear,
            bool SkipV1FanLevelHint,
            bool PreferPackageCpuTemp,
            bool HandBackBridgeLevel,
            bool WmiQuietAuto,
            ushort? EcFanRpmRegister,
            ushort[]? KeyboardZoneRegisters,
            byte? GpuPowerTemperatureTarget);

        /// <summary>
        /// 8BAC = the owner's OMEN 16-wf0xxx (V1 thermal policy, 2 fans). Not in OmenCore's model
        /// database, so it gets OMEN 16 family defaults that block most of the below. Evidence, 2026-11-10 logs:
        /// - FanLevelCeiling 60: OGH shows 6000 RPM at Max; firmware Max measured ~6150 RPM. Same ceiling
        ///   as the measured 8D87 (level 60 = 6000 RPM, linear; upstream OmenCore docs/8D87-EVIDENCE.md).
        /// - ThermalPolicyModes: modes logged "nothing was applied"; with the WMI policy enabled the firmware
        ///   accepts Cool/Default/Performance. Power effect not yet measured here (confirmed on 8E35, #195).
        /// - AllowManualFanLevels: family defaults set SupportsFanCurves=false, so Custom and the watchdog
        ///   failsafe were skipped; direct level writes (56/56, 20/20) succeed on this board.
        /// - Auto hand-back (see ApplyFanModeCore): the last manual level stays latched while the WMI countdown
        ///   keepalive runs, and Quiet/Performance start that keepalive. Seen as ~2000 RPM after the level-20 hint
        ///   (roadmap K.17) and, with the floor clear (0,0) on (15:39 run), 0 RPM until a 96 °C emergency. Without
        ///   the keepalive the BIOS reclaims fans after its 120 s countdown (seen after a Lite exit, 15:31).
        /// - AllowV1AutoModeFloorClear false: level 0 latched under the keepalive stopped the fans while hot.
        ///   The conservative default keeps the level-20 hint (~2000 RPM floor) until the BIOS takes over.
        /// - SkipV1FanLevelHint false: skipping it (15:14 run) just left Custom's last level latched instead.
        /// - PreferPackageCpuTemp: WMI CPU temp read 15-20 °C below the LHM/HWiNFO package temp and froze,
        ///   same pattern as the #129 models in WmiBiosMonitor.ShouldPreferWorkerCpuTemp.
        /// </summary>
        private static readonly Dictionary<string, BoardTuning> BoardTunings = new(StringComparer.OrdinalIgnoreCase)
        {
            ["8BAC"] = new BoardTuning(
                FanLevelCeiling: 60,
                ThermalPolicyModes: true,
                AllowManualFanLevels: true,
                AllowV1AutoModeFloorClear: false,
                // No level-20 hint: the bridge level below replaces it with one sized for the temperature.
                SkipV1FanLevelHint: true,
                PreferPackageCpuTemp: true,
                // One temperature-matched level for the ~95 s until the BIOS takes over (instead of Max's speed or 2000).
                HandBackBridgeLevel: true,
                // CONFIRMED 17:06 run: with no HP WMI calls the BIOS reclaims the fans ~95 s after the last one,
                // Lite still running. Auto suppresses background WMI reads. docs/8BAC-EVIDENCE.md §3.
                WmiQuietAuto: true,
                // DSDT field FRPM (PECM 0x11): live fan speed /100. Confirmed by probe (59 on Max, 0 at idle stop).
                EcFanRpmRegister: 0x11,
                // DSDT PECM fields Z01R/G/B, Z02R/G/B, Z03R/G/B, Z04R/G/B (R,G,B per zone). CONFIRMED 18:15 test:
                // writing Z01 changed the rightmost zone at once, no commit register; EC keeps colours across
                // sleep and restarts (owner). docs/8BAC-EVIDENCE.md §4.3.
                KeyboardZoneRegisters: new ushort[] { 0x08, 0x09, 0x0A, 0x0B, 0x0C, 0x0D, 0x26, 0x28, 0x29, 0x1D, 0x1E, 0x57 },
                // HP 0x22 GPU power (BIOS GC22): byte 3 becomes PEGP.GPSV, the NVIDIA GPS temperature target, whose
                // ACPI default is 0x57 = 87 °C. Send that, not Core's default 0. Read 20:13: cTGP OFF, PPAB 0, so the
                // Performance mode's +45 W cTGP never reached the GPU. Lite: Performance = cTGP+PPAB on, else off.
                GpuPowerTemperatureTarget: 0x57)
        };

        public LoggingService Logging { get; }
        public LiteConfig Config { get; }
        public HardwareBringup Bringup { get; }
        public WmiBiosMonitor Monitor => Bringup.WmiBiosMonitor;
        public IFanController FanController => Bringup.FanController;
        public FanService FanService { get; }
        public PerformanceModeService PerformanceModeService { get; }
        public OmenKeyService OmenKeyService { get; }

        public event EventHandler? OmenKeyOverlayToggleRequested;

        private readonly HpWmiBios _wmiBios;
        private readonly HardwareWatchdogService _watchdog;
        private readonly object _applyLock = new();
        private bool _isV1;
        private bool _handBackBridge;
        private bool _wmiQuietAuto;
        private ushort? _ecFanRpmRegister;
        private Timer? _quietAutoReporter;

        /// <summary>
        /// Fan speed the EC is currently targeting, from the register the board's DSDT names FRPM (8BAC: 0x11,
        /// hundreds of RPM). It changes in the same millisecond as a level write (17:38 run), so it is the EC's
        /// target, not a tachometer; it does show the BIOS's own target once the BIOS owns the fans (0 at idle).
        /// Capped at the board's ceiling because a raw SetFanLevel(100) reads back as 100. Plain EC read via
        /// PawnIO, no HP WMI call. Null when not tuned or EC access is unavailable.
        /// </summary>
        /// <summary>True while WMI-quiet Auto is holding off all background HP WMI reads.</summary>
        public bool IsWmiQuiet => HpWmiBios.SuppressBackgroundReads;


        private ushort[]? _kbdZoneRegs;
        private readonly object _kbdLock = new();

        /// <summary>Keyboard colour via the board's EC zone registers (tuned boards only, needs PawnIO).</summary>
        public bool KeyboardColourSupported => _kbdZoneRegs != null && Bringup.EcAccess is { IsAvailable: true };

        /// <summary>Current colour of zone 1 (the zones are written together), or null.</summary>
        public (byte R, byte G, byte B)? ReadKeyboardColour()
        {
            if (!KeyboardColourSupported) return null;
            try
            {
                lock (_kbdLock)
                {
                    var ec = Bringup.EcAccess!;
                    return (ec.ReadByte(_kbdZoneRegs![0]), ec.ReadByte(_kbdZoneRegs[1]), ec.ReadByte(_kbdZoneRegs[2]));
                }
            }
            catch (Exception ex) when (ex is TimeoutException or InvalidOperationException or System.IO.IOException)
            {
                Logging.Debug($"Keyboard colour read failed: {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// One colour on all zones: hue 0-360 at full saturation, brightness 0-100 % applied by scaling the RGB
        /// values (the firmware's own brightness is only on/off on 8BAC). EC writes, not HP WMI, so this does not
        /// disturb WMI-quiet Auto.
        /// </summary>
        public bool ApplyKeyboardColour(double hue, int brightness, bool save = true)
        {
            if (!KeyboardColourSupported) return false;
            var (r, g, b) = HsvToRgb(hue, 1.0, Math.Clamp(brightness, 0, 100) / 100.0);
            try
            {
                lock (_kbdLock)
                {
                    var ec = Bringup.EcAccess!;
                    for (int zone = 0; zone + 2 < _kbdZoneRegs!.Length; zone += 3)
                    {
                        ec.WriteByte(_kbdZoneRegs[zone], r);
                        ec.WriteByte(_kbdZoneRegs[zone + 1], g);
                        ec.WriteByte(_kbdZoneRegs[zone + 2], b);
                    }
                }
            }
            catch (Exception ex) when (ex is TimeoutException or InvalidOperationException or System.IO.IOException or UnauthorizedAccessException)
            {
                Logging.Warn($"Keyboard colour write failed: {ex.Message}");
                return false;
            }

            if (save)
            {
                Config.KeyboardHue = hue;
                Config.KeyboardBrightness = Math.Clamp(brightness, 0, 100);
                Config.Save();
            }
            return true;
        }

        public static (byte R, byte G, byte B) HsvToRgb(double hue, double saturation, double value)
        {
            double h = ((hue % 360) + 360) % 360 / 60.0;
            double c = value * saturation;
            double x = c * (1 - Math.Abs(h % 2 - 1));
            double m = value - c;
            (double r, double g, double b) = (int)h switch
            {
                0 => (c, x, 0d),
                1 => (x, c, 0d),
                2 => (0d, c, x),
                3 => (0d, x, c),
                4 => (x, 0d, c),
                _ => (c, 0d, x),
            };
            static byte B(double v) => (byte)Math.Clamp(Math.Round(v * 255), 0, 255);
            return (B(r + m), B(g + m), B(b + m));
        }

        /// <summary>Hue (0-360) and brightness (0-100) of an RGB colour, for setting the sliders from the EC.</summary>
        public static (double Hue, int Brightness) RgbToHueBrightness(byte r, byte g, byte b)
        {
            double rf = r / 255.0, gf = g / 255.0, bf = b / 255.0;
            double max = Math.Max(rf, Math.Max(gf, bf)), min = Math.Min(rf, Math.Min(gf, bf)), d = max - min;
            double hue = d == 0 ? 0
                : max == rf ? 60 * (((gf - bf) / d) % 6)
                : max == gf ? 60 * (((bf - rf) / d) + 2)
                : 60 * (((rf - gf) / d) + 4);
            return ((hue + 360) % 360, (int)Math.Round(max * 100));
        }

        public int? ReadEcFanRpm()
        {
            if (_ecFanRpmRegister is not ushort reg || Bringup.EcAccess is not { IsAvailable: true } ec) return null;
            try
            {
                return Math.Min(ec.ReadByte(reg), _wmiBios.MaxFanLevel) * 100;
            }
            catch (Exception ex) when (ex is TimeoutException or InvalidOperationException or System.IO.IOException)
            {
                return null;
            }
        }
        private double _lastControlTempC; // hotter of CPU/GPU from FanService's loop; Volatile access
        private bool _disposed;
        private byte? _gpuPowerTempTarget;


        /// <summary>
        /// Point OmenCore.Core's shared ConfigurationService at Lite's own folder, so Lite never
        /// reads or writes the full app's %APPDATA%\OmenCore\config.json. Must run before anything
        /// touches AppHost.
        /// </summary>
        public static void IsolateCoreConfig()
        {
            var dir = Path.Combine(LiteConfig.ConfigDirectory, "core");
            Directory.CreateDirectory(dir);
            Environment.SetEnvironmentVariable("OMENCORE_CONFIG_DIR", dir);
        }

        public LiteHardwareService()
        {
            Logging = AppHost.Logging;
            Logging.Initialize();
            Logging.Info("OmenCore Lite starting");

            var coreConfig = AppHost.Configuration.Load();
            coreConfig.LinkFanToPerformanceMode = false;

            // Work out the real fan ceiling before the fan controller is built.
            _wmiBios = new HpWmiBios(Logging);
            var boardId = ReadBoardId();
            bool isV1 = _wmiBios.ThermalPolicy < HpWmiBios.ThermalPolicyVersion.V2;
            // Tunings are V1-only: never carry them to a board (or firmware generation) they weren't verified on.
            var tuning = isV1 && boardId != null && BoardTunings.TryGetValue(boardId, out var t) ? t : null;
            // The hand-back bridge level is only used on a tuned (verified V1) board.
            _isV1 = tuning != null;
            _handBackBridge = tuning?.HandBackBridgeLevel ?? false;
            _wmiQuietAuto = tuning?.WmiQuietAuto ?? false;
            _ecFanRpmRegister = tuning?.EcFanRpmRegister;
            _kbdZoneRegs = tuning?.KeyboardZoneRegisters;
            _gpuPowerTempTarget = tuning?.GpuPowerTemperatureTarget;
            if (_kbdZoneRegs != null)
            {
                // Exactly these 12 addresses, this process only; the global EC allowlist stays as it is.
                PawnIOEcAccess.AllowBoardSpecificWrites(_kbdZoneRegs, $"board {boardId} DSDT keyboard zone fields Z01R..Z04B");
            }

            coreConfig.MaxFanLevelOverride = tuning?.FanLevelCeiling ?? 0;
            coreConfig.Features ??= new FeaturePreferences();
            coreConfig.Features.SkipV1FanLevelHint = tuning?.SkipV1FanLevelHint ?? false;
            if (tuning != null)
            {
                Logging.Info($"Board {boardId}: Lite tuning - fan ceiling {tuning.FanLevelCeiling}, thermal-policy modes {tuning.ThermalPolicyModes}, " +
                             $"manual fan levels {tuning.AllowManualFanLevels}, V1 floor clear {tuning.AllowV1AutoModeFloorClear}, " +
                             $"skip V1 level-20 hint {tuning.SkipV1FanLevelHint}, package CPU temp {tuning.PreferPackageCpuTemp}");
            }

            // Adjust the resolved (family-default copy) model profile before the fan controller is built:
            // the floor-clear flag is read at controller creation. Lite's own process only.
            Bringup = new HardwareBringup(Logging, coreConfig, model =>
            {
                if (tuning == null) return;
                if (tuning.AllowManualFanLevels) model.SupportsFanCurves = true;
                if (tuning.AllowV1AutoModeFloorClear) model.AllowV1AutoModeFloorClear = true;
                // Owner's choice (2026-11-11): a 0 RPM point in the Custom curve stops the fans with Lite keeping
                // control (fan level 0; the curve and thermal protection keep re-evaluating), instead of Core's default
                // of handing a 0 % request to the BIOS. Auto still hands back through RestoreAutoControl.
                if (tuning.AllowManualFanLevels) model.AllowManualZeroFanLevel = true;
            });

            if (tuning?.PreferPackageCpuTemp == true)
            {
                Bringup.WmiBiosMonitor.PreferWorkerCpuTemperature();
            }

            _wmiBios.DetectMaxFanLevel(coreConfig.MaxFanLevelOverride, Bringup.Capabilities.ModelConfig?.MaxFanLevel);
            if (isV1)
            {
                LiteConfig.SetHardwareFanScale(_wmiBios.MaxFanLevel * 100, nominal: false);
            }
            else
            {
                // Percentage-scale boards have no fixed level-to-RPM mapping; show a nominal scale.
                LiteConfig.SetHardwareFanScale(6000, nominal: true);
            }
            Logging.Info($"Lite fan scale: 0-{LiteConfig.MaxSystemFanRpm} RPM (board {boardId ?? "unknown"}, level ceiling {_wmiBios.MaxFanLevel}, {(isV1 ? "V1" : "V2+")})");

            Config = LiteConfig.Load();

            var notificationService = new NotificationService(Logging) { IsEnabled = false };
            var ecCoordinator = new RuntimeEcOperationCoordinator(Logging);
            var resumeDiagnostics = new ResumeRecoveryDiagnosticsService();

            FanService = new FanService(
                Bringup.FanController,
                new ThermalSensorProvider(Bringup.WmiBiosMonitor),
                Logging,
                notificationService,
                coreConfig.MonitoringIntervalMs,
                resumeDiagnostics,
                ecCoordinator,
                Bringup.Capabilities);
            // Calmer Custom curve (owner's request, 2026-11-11): the CPU package on this i7-13700HX jumps 10-20 °C for a
            // second when an app opens, and OmenCore's defaults (4 °C dead zone, 5 s slow-down, latest reading) made the
            // fans go up and down with it. Lite: 5 s average as the curve input, 6 °C dead zone, 20 s before slowing
            // down. Speeding up stays immediate; thermal protection still reads the raw temperatures.
            var h = coreConfig.FanHysteresis ?? new FanHysteresisSettings();
            FanService.SetHysteresis(new FanHysteresisSettings
            {
                Enabled = true,
                DeadZone = 6.0,
                RampUpDelay = h.RampUpDelay,
                RampDownDelay = 20.0,
                ThermalProtectionEnabled = h.ThermalProtectionEnabled,
                ThermalProtectionThreshold = h.ThermalProtectionThreshold,
                ThermalEmergencyThreshold = h.ThermalEmergencyThreshold,
            });
            FanService.CurveTemperatureAverageSeconds = 5;
            FanService.SetSmoothingSettings(coreConfig.FanTransition);
            FanService.Start();

            // Frozen-sensor watchdog: reverts to safe fan speeds if temperature readings stop updating.
            _watchdog = new HardwareWatchdogService(Logging, FanService, resumeDiagnostics);
            // The watchdog only knows monitoring is alive if it is fed readings (the full app does this
            // from MainViewModel's sample loop). Without a feed it declares a freeze after 90 s and pins
            // the fans at 90% forever. Feed it the same readings FanService's loop uses for the fans; that
            // loop runs while the flyout is hidden too, and a real stall of it still trips the watchdog.
            ((System.Collections.Specialized.INotifyCollectionChanged)FanService.ThermalSamples).CollectionChanged += (_, e) =>
            {
                if (e.NewItems == null) return;
                foreach (var item in e.NewItems)
                {
                    if (item is ThermalSample s)
                    {
                        Volatile.Write(ref _lastControlTempC, Math.Max(s.CpuCelsius, s.GpuCelsius));
                        // Lite has no UiThreadMarshaller dispatcher, so this runs on FanService's loop thread;
                        // hand off so a failsafe release (which calls back into FanService) can't re-enter the loop.
                        _ = Task.Run(() => _watchdog.UpdateTemperature(s.CpuCelsius, s.GpuCelsius));
                    }
                }
            };
            _watchdog.Start();

            // Every 30 s while WMI-quiet Auto is on: what was suppressed, what still reached the firmware,
            // and the real fan speed from the EC - the moment FRPM changes on its own is the BIOS taking over.
            _quietAutoReporter = new Timer(_ =>
            {
                if (HpWmiBios.SuppressBackgroundReads)
                {
                    var passed = HpWmiBios.CommandsPassedWhileSuppressed;
                    var passedText = passed.Count == 0 ? "none" : string.Join(", ", passed.Select(c => $"0x{c:X}"));
                    Logging.Info($"WMI-quiet Auto: {HpWmiBios.SuppressedReadCount} reads suppressed; other WMI commands sent: {passedText}; EC FRPM {ReadEcFanRpm()?.ToString() ?? "n/a"} RPM");
                }
                else if (HpWmiBios.SuppressHeartbeat)
                {
                    // Phase 2: reads back on. The EC target should keep following the BIOS (incl. 0 at idle).
                    Logging.Info($"Auto (heartbeat blocked, reads on): EC FRPM target {ReadEcFanRpm()?.ToString() ?? "n/a"} RPM");
                }
            }, null, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30));

            var powerPlanService = new PowerPlanService(Logging);
            PowerLimitController? powerLimitController = null;
            if (Bringup.EcAccess is { IsAvailable: true } ec)
            {
                try
                {
                    powerLimitController = new PowerLimitController(ec, useSimplifiedMode: true);
                }
                catch (Exception ex)
                {
                    Logging.Warn($"Power limit controller unavailable: {ex.Message}");
                }
            }

            PerformanceModeService = new PerformanceModeService(
                Bringup.FanController,
                powerPlanService,
                powerLimitController,
                Logging,
                modelCapabilities: Bringup.Capabilities.ModelConfig,
                ecOperationCoordinator: ecCoordinator)
            {
                LinkFanToPerformanceMode = false
            };
            if (tuning?.ThermalPolicyModes == true)
            {
                PerformanceModeService.AllowDecoupledWmiThermalPolicyFallback = true;
            }

            // No keyboard lighting: on 8BAC the WMI ColorTable route is ignored by the firmware and
            // Fn+F4 already toggles the backlight (see docs/OMENCORE_LITE.md).

            // OMEN key interception (keyboard hook + HP WMI BIOS event watcher).
            // These settings live in Lite's isolated core config, not the full app's.
            // OmenKeyService.ParseAction doesn't recognise "ToggleOmenCore" and falls back to
            // ShowQuickPopup, and it reads Features.OmenKeyAction first, so set "ShowWindow"
            // (which raises ToggleOmenCoreRequested) in both places.
            coreConfig.OmenKeyEnabled = true;
            coreConfig.OmenKeyIntercept = true;
            coreConfig.OmenKeyAction = "ShowWindow";
            if (coreConfig.Features != null)
            {
                coreConfig.Features.OmenKeyInterceptionEnabled = true;
                coreConfig.Features.OmenKeyAction = "ShowWindow";
            }
            OmenKeyService = new OmenKeyService(Logging, AppHost.Configuration);
            OmenKeyService.ToggleOmenCoreRequested += (_, _) => OmenKeyOverlayToggleRequested?.Invoke(this, EventArgs.Empty);
            // Lite has no separate quick popup: the flyout is the popup.
            OmenKeyService.ShowQuickPopupRequested += (_, _) => OmenKeyOverlayToggleRequested?.Invoke(this, EventArgs.Empty);
            OmenKeyService.StartInterception();

            if (Config.RestoreOnStartup)
            {
                _ = Task.Run(RestoreSavedStateAsync);
            }
        }

        private static string? ReadBoardId()
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS", writable: false);
                var value = (key?.GetValue("BaseBoardProduct") as string)?.Trim();
                return string.IsNullOrWhiteSpace(value) ? null : value;
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
            {
                return null;
            }
        }

        private async Task RestoreSavedStateAsync()
        {
            try
            {
                await Task.Delay(800).ConfigureAwait(false);
                ApplyPerformanceMode(Config.PerformanceMode, save: false);
                ApplyFanMode(Config.FanMode, Config.CustomFanCurve, save: false);
                // Windows keeps a separate power mode for plugged in / on battery; set it for the new source too.
                SystemEvents.PowerModeChanged += OnPowerSourceChanged;
            }
            catch (Exception ex)
            {
                Logging.Warn($"Startup state restore encountered an error: {ex.Message}");
            }
        }

        public Task<MonitoringSample> ReadTelemetrySampleAsync(CancellationToken token) =>
            Monitor.ReadSampleAsync(token);

        public static int ComputeUnifiedSystemFanRpm(MonitoringSample sample, IFanController fanController)
        {
            int rpm1 = sample.Fan1Rpm;
            int rpm2 = sample.Fan2Rpm;

            if (rpm1 <= 0 && rpm2 <= 0 && sample.FanRpm > 0)
            {
                return (int)Math.Round(sample.FanRpm);
            }

            if (rpm1 <= 0 && rpm2 <= 0 && fanController.IsAvailable)
            {
                try
                {
                    var speeds = fanController.ReadFanSpeeds().ToList();
                    if (speeds.Count > 0)
                    {
                        rpm1 = speeds[0].SpeedRpm;
                        rpm2 = speeds.Count > 1 ? speeds[1].SpeedRpm : rpm1;
                    }
                }
                catch (Exception ex)
                {
                    AppHost.Logging.Debug($"Fan speed fallback read failed: {ex.Message}");
                }
            }

            if (rpm1 > 0 && rpm2 > 0)
            {
                return (int)Math.Round((rpm1 + rpm2) / 2.0);
            }

            return Math.Max(rpm1, rpm2);
        }

        public bool ApplyPerformanceMode(string modeName, bool save = true)
        {
            lock (_applyLock)
            {
                try
                {
                    bool fansOnAuto = string.Equals(Config.FanMode, "Auto", StringComparison.OrdinalIgnoreCase);

                    PerformanceModeService.Apply(new PerformanceMode
                    {
                        Name = modeName,
                        Description = $"{modeName} mode"
                    });

                    ApplyWindowsPowerMode(modeName);
                    ApplyGpuPower(modeName);

                    if (fansOnAuto && _wmiQuietAuto)
                    {
                        // One policy write, then silence again: the policy keepalive would keep manual
                        // fan control alive. The BIOS takes the fans back ~1.5 min after this write.
                        FanController.StopCountdownExtension();
                        Logging.Info($"WMI-quiet Auto: '{modeName}' sent; firmware calls stopped again");
                    }
                    else if (!fansOnAuto)
                    {
                        // Re-assert the fan mode so the BIOS performance policy doesn't reset Custom/Max.
                        ApplyFanModeCore(Config.FanMode, Config.CustomFanCurve);
                    }

                    if (save)
                    {
                        Config.PerformanceMode = modeName;
                        Config.Save();
                    }

                    return true;
                }
                catch (Exception ex)
                {
                    Logging.Warn($"Failed to apply performance mode '{modeName}': {ex.Message}");
                    return false;
                }
            }
        }

        /// <summary>
        /// Windows 11 power mode for the current power source: Eco/Balanced → Balanced, Performance → Best performance.
        /// Changes CPU boost behaviour immediately (the BIOS's own CPU power limit only changes at the next boot).
        /// </summary>
        private void ApplyWindowsPowerMode(string modeName)
        {
            var target = WindowsPowerMode.ForPerformanceMode(modeName);
            var error = WindowsPowerMode.TrySet(target);
            if (error != null)
            {
                Logging.Warn($"Windows power mode '{WindowsPowerMode.Describe(target)}' not set: {error}");
                return;
            }
            var now = WindowsPowerMode.TryGetCurrent();
            Logging.Info($"Windows power mode set to '{WindowsPowerMode.Describe(target)}' for '{modeName}'" +
                (now.HasValue ? $" (now: {WindowsPowerMode.Describe(now.Value)})" : ""));
        }

        /// <summary>
        /// Tuned boards only: Performance = cTGP + Dynamic Boost on, Eco/Balanced = both off (HP 0x22, live via NPCF).
        /// </summary>
        private void ApplyGpuPower(string modeName)
        {
            if (_gpuPowerTempTarget is not { } tempTarget) return;
            var level = string.Equals(modeName, "Performance", StringComparison.OrdinalIgnoreCase)
                ? HpWmiBios.GpuPowerLevel.Maximum
                : HpWmiBios.GpuPowerLevel.Minimum;
            var ok = _wmiBios.SetGpuPower(level, tempTarget);
            var now = _wmiBios.GetGpuPowerDetailed();
            Logging.Info($"GPU power for '{modeName}': requested {level} ({(ok ? "verified" : "NOT verified")})" +
                (now is { } g ? $", now cTGP {(g.customTgp ? "ON" : "OFF")}, PPAB {g.ppabLevel}" : ""));
        }

        private void OnPowerSourceChanged(object? sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode != PowerModes.StatusChange || _disposed) return;
            try
            {
                ApplyWindowsPowerMode(Config.PerformanceMode);
                // The BIOS only accepts 0x22 on AC (GC22 checks ADPT), so re-apply after plugging in.
                if (System.Windows.SystemParameters.PowerLineStatus == System.Windows.PowerLineStatus.Online)
                {
                    lock (_applyLock) { ApplyGpuPower(Config.PerformanceMode); }
                }
            }
            catch (Exception ex)
            {
                Logging.Warn($"Re-applying the Windows power mode after a power source change failed: {ex.Message}");
            }
        }

        public bool ApplyFanMode(string fanMode, IReadOnlyList<RpmCurvePoint>? customCurve = null, bool save = true)
        {
            lock (_applyLock)
            {
                try
                {
                    var appliedMode = ApplyFanModeCore(fanMode, customCurve ?? Config.CustomFanCurve);

                    if (save)
                    {
                        Config.FanMode = appliedMode;
                        if (customCurve != null)
                        {
                            Config.CustomFanCurve = customCurve.Select(p => new RpmCurvePoint(p.TemperatureC, p.TargetRpm)).ToList();
                        }
                        Config.Save();
                    }

                    return true;
                }
                catch (Exception ex)
                {
                    Logging.Warn($"Failed to apply fan mode '{fanMode}': {ex.Message}");
                    return false;
                }
            }
        }

        /// <summary>Caller holds _applyLock. Returns the mode actually applied.</summary>
        private string ApplyFanModeCore(string fanMode, IReadOnlyList<RpmCurvePoint> curve)
        {
            // Lite's thermal protection (fans forced up at 90/95 °C) only runs while Lite drives the fans (Max, Custom).
            // In Auto the BIOS owns the fans (owner's choice, 2026-11-11): its writes were ignored there anyway
            // (docs/8BAC-EVIDENCE.md §3.7), and the CPU and GPU still throttle themselves when hot.
            FanService.ThermalProtectionEnabled = !string.Equals(fanMode, "Auto", StringComparison.OrdinalIgnoreCase);

            // Leaving (or re-entering) Auto: normal WMI traffic resumes; Auto turns the gate back on after its writes.
            if (HpWmiBios.SuppressBackgroundReads || HpWmiBios.SuppressHeartbeat)
            {
                HpWmiBios.SuppressBackgroundReads = false;
                HpWmiBios.SuppressHeartbeat = false;
                // 8BAC, 17:42 run: after the BIOS has reclaimed the fans, fan writes are ignored until manual
                // control is "unlocked" again; temp/level reads resumed at once and did not help, and writes only
                // started working 35-55 s later - within the 60 s heartbeat (0x10) period. Send it now.
                bool answered = _wmiBios.SendHeartbeatNow();
                Logging.Info($"Auto ended; heartbeat sent now so fan writes are honoured again, answered={answered}");
            }

            if (string.Equals(fanMode, "Max", StringComparison.OrdinalIgnoreCase))
            {
                // FanService owns Max: serialised write, keepalive, and a proper release later.
                FanService.ApplyMaxCooling(forceApply: true);

                // 8BAC: after a hand-back, SetFanMax(true) is accepted but ignored, and a level written BEFORE it
                // was ignored too (17:32:39 run). What moved the fans, both times (17:23:09, 17:33:12), was the
                // core's own fallback: SetFanMax(true) followed by SetFanLevel(100, 100) - ~35-55 s late. Send that
                // same pair straight away. (The firmware clamps 100 to the board's real ceiling.)
                if (_isV1 && _wmiBios.SetFanLevel(100, 100))
                {
                    Logging.Info("Max: SetFanLevel(100, 100) sent after SetFanMax so the fans respond immediately");
                }
                return "Max";
            }

            if (string.Equals(fanMode, "Custom", StringComparison.OrdinalIgnoreCase))
            {
                // Leaving Max: hand back through the controller's full release sequence first.
                // A bare SetFanMax(false) has left V1 boards pinned at full speed.
                if (string.Equals(FanService.GetCurrentFanMode(), "Max", StringComparison.OrdinalIgnoreCase))
                {
                    FanService.RestoreAutoControl();
                    ReassertThermalPolicy();
                }

                FanService.ApplyCustomCurve(ToCoreCurve(curve), immediate: true);
                return "Custom";
            }

            FanService.RestoreAutoControl();
            HandBackToBios();
            return "Auto";
        }

        /// <summary>
        /// HP firmware keeps honouring the last manual fan level while its fan countdown is being
        /// refreshed, and the Quiet/Performance policy keepalive refreshes it. So: stop the keepalive,
        /// let the BIOS's 120 s countdown run out (it then reclaims the fans - seen on 8BAC after a
        /// Lite exit), and only then re-apply Quiet/Performance. Until then the firmware runs Default
        /// (Balanced). Caller holds _applyLock.
        /// </summary>
        /// <summary>
        /// Auto on a tuned board (8BAC): send the firmware writes first - the hand-back (done by the caller), the
        /// chosen Eco/Performance policy, one temperature-matched bridge level - then block only the 0x10 heartbeat.
        /// Evidence (docs/8BAC-EVIDENCE.md §3): with all HP WMI traffic stopped the BIOS reclaimed the fans ~95 s
        /// after the last call (17:06 run); with reads ON and only the heartbeat blocked it also reclaimed them
        /// (19:23 run, target 5100 -> 2300 within 43 s of the last write), and the heartbeat is what re-unlocks
        /// manual control. Reads stay on, so live RPM and temperatures keep working. The policy keepalive is
        /// stopped because its periodic writes would keep manual control alive. Caller holds _applyLock.
        /// </summary>
        private void HandBackToBios()
        {
            ReassertThermalPolicy();                 // write; also starts the policy keepalive...
            FanController.StopCountdownExtension();  // ...which must not run, it keeps manual control alive
            SetHandBackBridgeLevel();

            if (_wmiQuietAuto)
            {
                HpWmiBios.SuppressHeartbeat = true;
                Logging.Info($"Auto: heartbeat blocked, reads on; the BIOS should take the fans back shortly " +
                             $"(mode {Config.PerformanceMode}, EC FRPM target now {ReadEcFanRpm()?.ToString() ?? "n/a"} RPM)");
            }
        }

        /// <summary>
        /// The core hand-back leaves a fixed level-20 hint (~2000 RPM) latched until the BIOS countdown
        /// expires (up to 120 s). Hot, that was too little: 2000 RPM at 90 °C for 93 s (16:00 run) until
        /// thermal protection stepped in. Replace it with one level write sized for the current temperature
        /// (default curve + safety floor), straight to the firmware so no keepalive starts and the BIOS
        /// still reclaims the fans when the countdown runs out. V1 boards only (level = RPM / 100).
        /// </summary>
        private void SetHandBackBridgeLevel()
        {
            if (!_isV1 || !_handBackBridge) return;
            double temp = Volatile.Read(ref _lastControlTempC);
            if (temp <= 0) return;

            int tempC = (int)Math.Round(temp);
            int rpm = Math.Max(
                FanCurveEditorControl.EvaluateTargetRpm(LiteConfig.CreateDefaultCurve(), temp),
                LiteConfig.MinSafeRpm(tempC));
            int level = Math.Clamp((int)Math.Ceiling(rpm / 100.0), 0, _wmiBios.MaxFanLevel);

            if (_wmiBios.SetFanLevel((byte)level, (byte)level))
            {
                Logging.Info($"Hand-back bridge: fan level {level} (~{level * 100} RPM) for {tempC}°C until the BIOS countdown expires");
            }
            else
            {
                Logging.Warn($"Hand-back bridge level {level} was not accepted; the core's level-20 hint stays until the BIOS takes over");
            }
        }

        /// <summary>
        /// The fan hand-back (RestoreAutoControl) sends the firmware "Default" policy, which would
        /// silently drop a chosen Quiet/Performance mode. Put the chosen policy back. Caller holds _applyLock.
        /// </summary>
        private void ReassertThermalPolicy()
        {
            if (!PerformanceModeService.AllowDecoupledWmiThermalPolicyFallback) return;
            if (string.Equals(Config.PerformanceMode, "Balanced", StringComparison.OrdinalIgnoreCase)) return;

            PerformanceModeService.Apply(new PerformanceMode
            {
                Name = Config.PerformanceMode,
                Description = $"{Config.PerformanceMode} mode"
            });
        }

        /// <summary>
        /// Converts the RPM curve to FanService's percent curve, raising any point below the
        /// temperature-based safety floor.
        /// </summary>
        public static List<FanCurvePoint> ToCoreCurve(IEnumerable<RpmCurvePoint> curve) =>
            curve
                .Select(p =>
                {
                    int temp = Math.Clamp(p.TemperatureC, FanCurveEditorControl.MinTempC, FanCurveEditorControl.MaxTempC);
                    int rpm = Math.Max(p.TargetRpm, LiteConfig.MinSafeRpm(temp));
                    return new FanCurvePoint { TemperatureC = temp, FanPercent = RpmToPercent(rpm) };
                })
                .OrderBy(p => p.TemperatureC)
                .ToList();

        public static int RpmToPercent(int targetRpm)
        {
            int clamped = Math.Clamp(targetRpm, 0, LiteConfig.MaxSystemFanRpm);
            return (int)Math.Round(clamped * 100.0 / LiteConfig.MaxSystemFanRpm);
        }

        // ---- Run at startup (elevated scheduled task; a Run-key entry can't start an admin app) ----

        public bool IsRunAtStartupEnabled() => ScheduledTasks.Exists(ScheduledTasks.StartupTaskName);

        /// <summary>The flyout's "Run at Windows startup" button: only the log-on task. The launch task stays.</summary>
        public void SetRunAtStartup(bool enabled)
        {
            RemoveLegacyRunEntry();

            if (!enabled)
            {
                if (ScheduledTasks.Exists(ScheduledTasks.StartupTaskName) &&
                    ScheduledTasks.Delete(ScheduledTasks.StartupTaskName) is { } delErr)
                {
                    Logging.Warn($"Failed to remove startup task: {delErr}");
                }
                return;
            }

            var exePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exePath)) return;

            if (ScheduledTasks.Register(ScheduledTasks.StartupTaskName, exePath, atLogon: true) is { } err)
            {
                Logging.Warn($"Failed to create startup task: {err}");
            }
            else if (!ScheduledTasks.IsInProtectedFolder(exePath))
            {
                Logging.Warn($"Startup task points to '{exePath}', a folder you can change without admin rights; " +
                             "it runs as admin. Move Lite to Program Files to keep that safe.");
            }
        }

        /// <summary>
        /// Keeps the on-demand launch task (no UAC prompt when you open Lite) pointing at this exe - but only while the
        /// exe is under Program Files. Elsewhere the task is removed: from a user-writable folder, any program running
        /// as you could replace the exe and get admin rights through the task. Runs in the background at start.
        /// </summary>
        public void EnsureLaunchTask()
        {
            var exePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exePath)) return;
            try
            {
                var current = ScheduledTasks.GetCommand(ScheduledTasks.LaunchTaskName);
                if (!ScheduledTasks.IsInProtectedFolder(exePath))
                {
                    if (current != null && ScheduledTasks.Delete(ScheduledTasks.LaunchTaskName) is null)
                    {
                        Logging.Info("Launch task removed: Lite is not under Program Files, so opening it asks for admin");
                    }
                    else if (current == null)
                    {
                        Logging.Info("No-prompt launch is off: Lite only sets it up when it runs from Program Files");
                    }
                    return;
                }

                if (string.Equals(current, exePath, StringComparison.OrdinalIgnoreCase)) return;

                if (ScheduledTasks.Register(ScheduledTasks.LaunchTaskName, exePath, atLogon: false) is { } err)
                {
                    Logging.Warn($"Failed to create the launch task: {err}");
                }
                else
                {
                    Logging.Info($"Launch task set to '{exePath}': opening Lite no longer asks for admin");
                }
            }
            catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException or InvalidCastException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
            {
                Logging.Warn($"Launch task check failed: {ex.Message}");
            }
        }

        private void RemoveLegacyRunEntry()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(LegacyRunKey, writable: true);
                key?.DeleteValue(ScheduledTasks.StartupTaskName, throwOnMissingValue: false);
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
            {
                Logging.Debug($"Could not remove legacy Run entry: {ex.Message}");
            }
        }

        public void SetBackgroundTrayMode(bool isFlyoutHidden)
        {
            // Only enter static tray sampling when hidden AND no custom fan curve is actively running
            bool staticMode = isFlyoutHidden && !string.Equals(Config.FanMode, "Custom", StringComparison.OrdinalIgnoreCase);
            Monitor.SetStaticTraySamplingMode(staticMode);
        }

        /// <summary>
        /// Last-resort hand-back to BIOS fan control, for crash handlers. Never throws.
        /// </summary>
        public void EmergencyRestoreFans()
        {
            try
            {
                FanService.RestoreAutoControl();
                Logging.Warn("Emergency fan restore: BIOS auto control requested");
            }
            catch (Exception ex)
            {
                try { Logging.Error("Emergency fan restore failed", ex); } catch (Exception) { /* logging is best effort here */ }
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            Logging.Info("OmenCore Lite shutting down (restoring fans to auto control)...");
            SystemEvents.PowerModeChanged -= OnPowerSourceChanged;
            SafeDispose("quiet-Auto reporter", () => _quietAutoReporter?.Dispose());
            // Exit hand-back must reach the firmware normally.

            HpWmiBios.SuppressBackgroundReads = false;
            HpWmiBios.SuppressHeartbeat = false;
            SafeDispose("watchdog", _watchdog.Dispose);
            SafeDispose("OMEN key", OmenKeyService.Dispose);
            SafeDispose("fan service", FanService.Dispose); // restores BIOS auto control

            // Last firmware call: one fan level sized for the current temperature. The BIOS only takes the fans
            // back ~70-90 s after the last HP WMI call (8BAC), and until then they would keep whatever speed they
            // had (full speed after Max). Config is not touched, so the saved fan mode is restored on next start.
            if (_isV1 && _handBackBridge)
            {
                SafeDispose("exit fan level", SetHandBackBridgeLevel);
            }

            SafeDispose("monitor", Monitor.Dispose);
            SafeDispose("WMI BIOS", _wmiBios.Dispose);
        }

        private void SafeDispose(string name, Action dispose)
        {
            try { dispose(); }
            catch (Exception ex) { Logging.Warn($"Dispose of {name} failed: {ex.Message}"); }
        }
    }
}
