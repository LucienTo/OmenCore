using System;
using System.Runtime.InteropServices;

namespace OmenCore.Lite.Services
{
    /// <summary>
    /// The Windows 11 "Power mode" (Settings > System > Power &amp; battery). This is a power-scheme
    /// overlay, separate from the classic power plan, and it changes CPU boost behaviour immediately.
    /// OmenCore's PowerPlanService only switches classic plans, and this laptop has only "Balanced".
    /// PowerSetActiveOverlayScheme sets the mode for the current power source (plugged in / on battery).
    /// </summary>
    internal static class WindowsPowerMode
    {
        public static readonly Guid BestPowerEfficiency = new("961cc777-2547-4f9d-8174-7d86181b8a7a");
        public static readonly Guid Balanced = Guid.Empty;
        public static readonly Guid BestPerformance = new("ded574b5-45a0-4f42-8737-46345c09c238");

        [DllImport("powrprof.dll", EntryPoint = "PowerSetActiveOverlayScheme")]
        private static extern uint PowerSetActiveOverlayScheme(Guid overlaySchemeGuid);

        [DllImport("powrprof.dll", EntryPoint = "PowerGetEffectiveOverlayScheme")]
        private static extern uint PowerGetEffectiveOverlayScheme(out Guid effectiveOverlayGuid);

        /// <summary>
        /// Lite's mapping (owner's choice): Eco (internal name "Quiet") → Best power efficiency,
        /// Balanced → Balanced, Performance → Best performance.
        /// </summary>
        public static Guid ForPerformanceMode(string modeName) =>
            string.Equals(modeName, "Performance", StringComparison.OrdinalIgnoreCase) ? BestPerformance :
            string.Equals(modeName, "Quiet", StringComparison.OrdinalIgnoreCase) ? BestPowerEfficiency :
            Balanced;

        public static string Describe(Guid g) =>
            g == BestPerformance ? "Best performance" :
            g == BestPowerEfficiency ? "Best power efficiency" :
            g == Balanced ? "Balanced" : g.ToString();

        /// <summary>Sets the overlay. Returns null on success, or an error description.</summary>
        public static string? TrySet(Guid overlay)
        {
            try
            {
                uint rc = PowerSetActiveOverlayScheme(overlay);
                return rc == 0 ? null : $"PowerSetActiveOverlayScheme returned {rc}";
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                return ex.Message;
            }
        }

        public static Guid? TryGetCurrent()
        {
            try
            {
                return PowerGetEffectiveOverlayScheme(out var g) == 0 ? g : null;
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                return null;
            }
        }
    }
}
