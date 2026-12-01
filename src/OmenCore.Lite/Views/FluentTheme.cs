using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using OmenCore.Lite.Controls;

namespace OmenCore.Lite.Views
{
    /// <summary>
    /// Windows 11 Quick Settings look: the user's light/dark setting, their accent colour, and the
    /// DWM acrylic backdrop. Brushes go into the window's resources under Qs* keys so the XAML
    /// picks them up with DynamicResource and follows theme changes live.
    /// </summary>
    public static class FluentTheme
    {
        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        [DllImport("dwmapi.dll")]
        private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref Margins margins);

        [StructLayout(LayoutKind.Sequential)]
        private struct Margins { public int Left, Right, Top, Bottom; }

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
        private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
        private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);

        private const int GWL_STYLE = -16;
        private const long WS_SYSMENU = 0x00080000; // without it DWM draws no caption (close) button

        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;
        private const int DWMWCP_ROUND = 2;
        private const int DWMSBT_TRANSIENTWINDOW = 3; // acrylic, as used by flyouts like Quick Settings

        public static bool IsDarkMode()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                return key?.GetValue("AppsUseLightTheme") is not int light || light == 0;
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException)
            {
                return true;
            }
        }

        /// <summary>
        /// The accent shade Quick Settings uses for an "on" tile: AccentLight2 in dark mode,
        /// AccentDark1 in light mode, from the AccentPalette Windows keeps in the registry.
        /// </summary>
        public static Color GetTileAccent(bool dark)
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Accent");
                if (key?.GetValue("AccentPalette") is byte[] p && p.Length >= 32)
                {
                    int i = dark ? 1 : 4;
                    return Color.FromRgb(p[i * 4], p[i * 4 + 1], p[i * 4 + 2]);
                }
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException)
            {
                // fall through to the Windows default blue
            }
            return dark ? Color.FromRgb(0x4C, 0xC2, 0xFF) : Color.FromRgb(0x00, 0x5F, 0xB8);
        }

        public static void Apply(ResourceDictionary res)
        {
            bool dark = IsDarkMode();
            var accent = GetTileAccent(dark);

            void Set(string key, Color c)
            {
                var b = new SolidColorBrush(c);
                b.Freeze();
                res[key] = b;
            }

            Set("QsAccent", accent);
            Set("QsOnAccent", dark ? Colors.Black : Colors.White);
            Set("QsText", dark ? Colors.White : Color.FromArgb(0xE4, 0, 0, 0));
            Set("QsTextSecondary", dark ? Color.FromArgb(0xC5, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x9E, 0, 0, 0));
            Set("QsTileFill", dark ? Color.FromArgb(0x0F, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0xB3, 0xFF, 0xFF, 0xFF));
            Set("QsTileFillHover", dark ? Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x80, 0xF9, 0xF9, 0xF9));
            Set("QsTileBorder", dark ? Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x0F, 0, 0, 0));
            Set("QsTrack", dark ? Color.FromArgb(0x8B, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x72, 0, 0, 0));
            Set("QsCard", dark ? Color.FromArgb(0x0B, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x80, 0xFF, 0xFF, 0xFF));
            Set("QsFooter", dark ? Color.FromArgb(0x4C, 0x1C, 0x1C, 0x1C) : Color.FromArgb(0x80, 0xEE, 0xEE, 0xEE));
            Set("QsThumbOuter", dark ? Color.FromRgb(0x45, 0x45, 0x45) : Colors.White);
            Set("QsDivider", dark ? Color.FromArgb(0x15, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x0F, 0, 0, 0));
            // Tint laid over the acrylic: the raw DWM acrylic is lighter than the Quick Settings panel.
            Set("QsTint", dark ? Color.FromArgb(0xB4, 0x1C, 0x1C, 0x1C) : Color.FromArgb(0xB4, 0xF3, 0xF3, 0xF3));
            // Used only when the acrylic backdrop isn't available.
            Set("QsSolidBackground", dark ? Color.FromRgb(0x2C, 0x2C, 0x2C) : Color.FromRgb(0xF3, 0xF3, 0xF3));

            FanCurveEditorControl.ApplyTheme(dark, accent);
        }

        /// <summary>
        /// Turns on the acrylic backdrop, rounded corners and native border/shadow. Returns false
        /// (and the caller keeps a solid background) on Windows builds without system backdrops.
        /// </summary>
        public static bool TryEnableBackdrop(Window window)
        {
            try
            {
                var hwnd = new WindowInteropHelper(window).EnsureHandle();
                var source = HwndSource.FromHwnd(hwnd);
                if (source?.CompositionTarget == null) return false;

                // Quick Settings has no caption buttons; drop the system menu so DWM doesn't draw a close button.
                long style = GetWindowLongPtr(hwnd, GWL_STYLE).ToInt64();
                SetWindowLongPtr(hwnd, GWL_STYLE, new IntPtr(style & ~WS_SYSMENU));

                int dark = IsDarkMode() ? 1 : 0;
                DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
                int round = DWMWCP_ROUND;
                DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));

                int backdrop = DWMSBT_TRANSIENTWINDOW;
                if (DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int)) != 0)
                    return false;

                source.CompositionTarget.BackgroundColor = Colors.Transparent;
                var margins = new Margins { Left = -1, Right = -1, Top = -1, Bottom = -1 };
                DwmExtendFrameIntoClientArea(hwnd, ref margins);
                return true;
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or InvalidOperationException)
            {
                return false;
            }
        }

        /// <summary>Re-applies the dark-mode frame flag after the user switches theme.</summary>
        public static void RefreshFrame(Window window)
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;
            int dark = IsDarkMode() ? 1 : 0;
            DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
        }
    }
}
