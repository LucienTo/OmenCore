using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace OmenCore.Lite.Models
{
    public sealed class RpmCurvePoint
    {
        public int TemperatureC { get; set; }
        public int TargetRpm { get; set; }

        public RpmCurvePoint() { }

        public RpmCurvePoint(int temperatureC, int targetRpm)
        {
            TemperatureC = Math.Clamp(temperatureC, 30, 100);
            TargetRpm = Math.Clamp(targetRpm, 0, LiteConfig.MaxSystemFanRpm);
        }
    }

    public sealed class LiteConfig
    {
        /// <summary>
        /// Top of the RPM scale, derived at startup from the board's real fan ceiling
        /// (classic V1 boards: fan level x 100 RPM). Not persisted.
        /// </summary>
        public static int MaxSystemFanRpm { get; private set; } = 5500;

        /// <summary>True when the board uses a percentage fan scale, so RPM values are nominal.</summary>
        public static bool RpmScaleIsNominal { get; private set; }

        public static void SetHardwareFanScale(int maxRpm, bool nominal)
        {
            MaxSystemFanRpm = Math.Clamp(maxRpm, 3000, 8000);
            RpmScaleIsNominal = nominal;
        }

        /// <summary>
        /// Minimum fan speed a custom curve may ask for at a given temperature. Stops a
        /// dragged-down node from leaving the fans slow or off while the laptop is hot.
        /// FanService's own thermal protection (90°C) still sits on top of this.
        /// </summary>
        public static int MinSafeRpm(int temperatureC)
        {
            double fraction = temperatureC >= 85 ? 0.60
                : temperatureC >= 75 ? 0.40
                : temperatureC >= 65 ? 0.25
                : 0.0;
            return (int)Math.Round(MaxSystemFanRpm * fraction / 100.0) * 100;
        }

        public string PerformanceMode { get; set; } = "Balanced";
        public string FanMode { get; set; } = "Auto"; // Auto, Max, Custom
        public bool RestoreOnStartup { get; set; } = true;
        /// <summary>Keyboard hue 0-360 last set in Lite; null = never set (the EC keeps its own colour).</summary>
        public double? KeyboardHue { get; set; }
        public int KeyboardBrightness { get; set; } = 100;
        public List<RpmCurvePoint> CustomFanCurve { get; set; } = CreateDefaultCurve();

        public static List<RpmCurvePoint> CreateDefaultCurve() => new()
        {
            new RpmCurvePoint(40, 1800),
            new RpmCurvePoint(55, 2600),
            new RpmCurvePoint(70, 3800),
            new RpmCurvePoint(80, 4800),
            new RpmCurvePoint(90, MaxSystemFanRpm)
        };

        public static string ConfigDirectory =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OmenCoreLite");

        private static string ConfigPath => Path.Combine(ConfigDirectory, "config.json");

        public static LiteConfig Load()
        {
            try
            {
                var path = ConfigPath;
                if (File.Exists(path))
                {
                    var json = File.ReadAllText(path);
                    var loaded = JsonSerializer.Deserialize<LiteConfig>(json);
                    if (loaded != null)
                    {
                        if (loaded.CustomFanCurve == null || loaded.CustomFanCurve.Count < 2)
                        {
                            loaded.CustomFanCurve = CreateDefaultCurve();
                        }
                        return loaded;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                AppHost.Logging.Warn($"Lite config unreadable, using defaults: {ex.Message}");
            }

            return new LiteConfig();
        }

        private static readonly object SaveLock = new();

        public void Save()
        {
            try
            {
                lock (SaveLock)
                {
                    Directory.CreateDirectory(ConfigDirectory);
                    var json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });

                    // Write to a temp file and swap it in so a crash mid-write can't leave a half-written config.
                    var tmp = ConfigPath + ".tmp";
                    File.WriteAllText(tmp, json);
                    File.Move(tmp, ConfigPath, overwrite: true);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppHost.Logging.Warn($"Failed to save Lite config: {ex.Message}");
            }
        }
    }
}
