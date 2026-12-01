using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using OmenCore.Lite.Controls;
using OmenCore.Lite.Models;
using OmenCore.Lite.Services;

namespace OmenCore.Lite.Views
{
    public partial class OverlayWindow : Window
    {
        private readonly LiteHardwareService _hardware;
        private readonly DispatcherTimer _telemetryTimer;
        private CancellationTokenSource? _pollCts;
        private bool _isPinned;
        private bool _isInitializing = true;
        private int _pollInFlight;
        private readonly DispatcherTimer _keyboardApplyTimer;

        public OverlayWindow(LiteHardwareService hardware)
        {
            InitializeComponent();
            _hardware = hardware;

            FluentTheme.Apply(Resources);
            SourceInitialized += (_, _) =>
            {
                // Acrylic shows through only when the WPF background is transparent; otherwise keep the solid fallback.
                if (FluentTheme.TryEnableBackdrop(this))
                {
                    SetResourceReference(BackgroundProperty, "QsTint");
                }
            };
            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
            Closed += (_, _) => SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
            Closed += (_, _) => RemoveOutsideClickHook();

            var cfg = _hardware.Config;
            int maxRpm = LiteConfig.MaxSystemFanRpm;
            string nominal = LiteConfig.RpmScaleIsNominal ? " nominal" : string.Empty;
            FanMaxBtn.ToolTip = $"Full speed (about {maxRpm} RPM)";
            FanAutoBtn.ToolTip = "BIOS automatic fan control";
            FanCustomBtn.ToolTip = "Your temperature × fan speed curve";
            CurveHeaderText.Text = $"Temperature × fan speed (0–{maxRpm}{nominal} RPM)";

            FanCurveEditor.SetPoints(cfg.CustomFanCurve);

            UpdatePerformanceModeButtons(cfg.PerformanceMode);
            UpdateFanModeUI(cfg.FanMode);
            UpdateStartupButtonState();

            // Keyboard: only on boards whose EC colour registers are known (8BAC). Sliders start at the colour
            // last set in Lite, or else the colour the EC currently holds.
            _keyboardApplyTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(120) };
            _keyboardApplyTimer.Tick += KeyboardApplyTimer_Tick;
            if (_hardware.KeyboardColourSupported)
            {
                KeyboardSection.Visibility = Visibility.Visible;
                double hue = 0;
                int brightness = cfg.KeyboardBrightness;
                if (cfg.KeyboardHue is double savedHue)
                {
                    hue = savedHue;
                }
                else if (_hardware.ReadKeyboardColour() is var (r, g, b))
                {
                    (hue, brightness) = LiteHardwareService.RgbToHueBrightness(r, g, b);
                }
                KeyboardHueSlider.Value = hue;
                KeyboardBrightnessSlider.Value = brightness;
                UpdateKeyboardPreview();
            }

            _telemetryTimer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(1000)
            };
            _telemetryTimer.Tick += TelemetryTimer_Tick;

            Loaded += (_, _) => PositionNearSystemTray();
            IsVisibleChanged += OverlayWindow_IsVisibleChanged;

            _isInitializing = false;
        }

        private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
        {
            // Theme (light/dark) and accent changes arrive as General / Color.
            if (e.Category is not (UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle))
                return;

            Dispatcher.BeginInvoke(new Action(() =>
            {
                FluentTheme.Apply(Resources);
                FluentTheme.RefreshFrame(this);
                FanCurveEditor.InvalidateVisual();
            }));
        }

        public void ToggleOverlay()
        {
            if (IsVisible)
            {
                HideOverlay();
                return;
            }

            // Clicking the tray icon while the flyout is open first takes focus away (Deactivated hides it), and the
            // click then arrives here with the flyout already hidden. That click meant "close", so don't reopen it.
            if ((DateTime.UtcNow - _lastAutoHideUtc).TotalMilliseconds < ReopenGuardMs)
            {
                return;
            }

            ShowOverlay();
        }

        private const int ReopenGuardMs = 400;
        private DateTime _lastAutoHideUtc = DateTime.MinValue;

        public void ShowOverlay()
        {
            Show();
            UpdateLayout();
            PositionNearSystemTray();
            Activate();
            Topmost = false;
            Topmost = true;
            ForceForeground();
            Focus();
        }

        /// <summary>
        /// Opened from the tray icon, Windows' foreground lock often leaves the flyout visible but not active, so
        /// clicking elsewhere never deactivates it and it doesn't auto-hide. Bring it to the foreground explicitly;
        /// if Windows refuses, briefly attach to the foreground window's input queue (the standard workaround).
        /// </summary>
        private void ForceForeground()
        {
            var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero || GetForegroundWindow() == hwnd) return;

            if (SetForegroundWindow(hwnd)) return;

            var foreground = GetForegroundWindow();
            uint foregroundThread = GetWindowThreadProcessId(foreground, IntPtr.Zero);
            uint ourThread = GetCurrentThreadId();
            if (foregroundThread == 0 || foregroundThread == ourThread)
            {
                SetForegroundWindow(hwnd);
                return;
            }

            AttachThreadInput(ourThread, foregroundThread, true);
            try
            {
                SetForegroundWindow(hwnd);
                SetFocusNative(hwnd);
            }
            finally
            {
                AttachThreadInput(ourThread, foregroundThread, false);
            }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
        private static extern bool SetForegroundWindow(IntPtr hWnd);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, IntPtr processId);
        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
        private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)] bool fAttach);
        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SetFocus")]
        private static extern IntPtr SetFocusNative(IntPtr hWnd);

        public void HideOverlay() => Hide();

        /// <summary>Bottom-right, 12px from the taskbar and screen edge, where Quick Settings opens.</summary>
        public void PositionNearSystemTray()
        {
            var workArea = SystemParameters.WorkArea;
            double w = ActualWidth > 50 ? ActualWidth : Width;
            double h = ActualHeight > 50 ? ActualHeight : 420;
            Left = workArea.Right - w - 12;
            Top = Math.Max(workArea.Top + 12, workArea.Bottom - h - 12);
        }

        private void OverlayWindow_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (IsVisible)
            {
                _hardware.SetBackgroundTrayMode(isFlyoutHidden: false);
                _pollCts?.Cancel();
                _pollCts = new CancellationTokenSource();
                _telemetryTimer.Start();
                _ = PollTelemetryOnceAsync(_pollCts.Token);
                InstallOutsideClickHook();
            }
            else
            {
                RemoveOutsideClickHook();
                _telemetryTimer.Stop();
                _pollCts?.Cancel();
                _hardware.SetBackgroundTrayMode(isFlyoutHidden: true);
            }
        }

        private async void TelemetryTimer_Tick(object? sender, EventArgs e)
        {
            if (!IsVisible || _pollCts == null) return;
            ReassertTopmost();
            await PollTelemetryOnceAsync(_pollCts.Token);
        }

        // Borderless / windowed-fullscreen games periodically take "always on top" back for their own window,
        // which drops a Topmost window behind them. Re-assert it once a second while the flyout is open, without
        // moving, resizing or activating it (same fix as OmenCore 3.9.0's OSD, commit 04613be). True exclusive
        // fullscreen bypasses the desktop compositor; no ordinary window can draw over it.
        private static readonly IntPtr HWND_TOPMOST = new(-1);
        private const uint SWP_NOSIZE = 0x0001, SWP_NOMOVE = 0x0002, SWP_NOACTIVATE = 0x0010;

        [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

        private void ReassertTopmost()
        {
            var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
                SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }

        private async Task PollTelemetryOnceAsync(CancellationToken token)
        {
            if (Interlocked.Exchange(ref _pollInFlight, 1) == 1)
                return;

            try
            {
                // The sample read and the fallback fan-speed read are WMI calls; keep them off the UI thread.
                var (sample, unifiedFanRpm, isTarget) = await Task.Run(async () =>
                {
                    var s = await _hardware.ReadTelemetrySampleAsync(token).ConfigureAwait(false);
                    // Outside Auto: HP's GetFanLevel readback (per fan, 100 RPM steps; the two fans differ, so it is
                    // measured - 61/62 on Max = 6150). In WMI-quiet Auto that call must not be sent, so show the
                    // EC's fan-speed target (FRPM) instead - including the BIOS's own target once it owns the fans.
                    if (_hardware.IsWmiQuiet && _hardware.ReadEcFanRpm() is int target)
                    {
                        return (s, target, true);
                    }
                    return (s, LiteHardwareService.ComputeUnifiedSystemFanRpm(s, _hardware.FanController), false);
                }, token);
                if (token.IsCancellationRequested) return;

                // Back on the UI thread.
                CpuTempRun.Text = sample.CpuTemperatureC > 0 ? $"{sample.CpuTemperatureC:F0}°C" : "--°C";
                CpuLoadRun.Text = $"  {sample.CpuLoadPercent:F0}%";
                CpuLoadBar.Value = Math.Clamp(sample.CpuLoadPercent, 0, 100);

                if (sample.IsGpuInactive && sample.GpuTemperatureC <= 0)
                {
                    GpuTempRun.Text = "Idle";
                    GpuLoadRun.Text = string.Empty;
                    GpuLoadBar.Value = 0;
                }
                else
                {
                    GpuTempRun.Text = sample.GpuTemperatureC > 0 ? $"{sample.GpuTemperatureC:F0}°C" : "--°C";
                    GpuLoadRun.Text = $"  {sample.GpuLoadPercent:F0}%";
                    GpuLoadBar.Value = Math.Clamp(sample.GpuLoadPercent, 0, 100);
                }

                double ramTotal = sample.RamTotalGb > 0 ? sample.RamTotalGb : 16.0;
                double ramUsed = Math.Clamp(sample.RamUsageGb, 0, ramTotal);
                RamUsageRun.Text = $"{ramUsed:F1} / {ramTotal:F0} GB";
                RamUsageBar.Value = Math.Clamp(ramUsed / ramTotal * 100.0, 0, 100);

                SystemFanRpmText.Text = unifiedFanRpm > 0 ? $"{unifiedFanRpm}" : "0";
                RpmUnitText.Text = isTarget ? " RPM target" : " RPM";

                // Live crosshair on the curve uses the hotter of CPU and GPU.
                double maxTemp = Math.Max(sample.CpuTemperatureC, sample.GpuTemperatureC);
                FanCurveEditor.CurrentTemperature = maxTemp;
                FanCurveEditor.CurrentRpm = unifiedFanRpm;

                if (string.Equals(_hardware.Config.FanMode, "Custom", StringComparison.OrdinalIgnoreCase))
                {
                    int targetRpm = FanCurveEditorControl.EvaluateTargetRpm(FanCurveEditor.GetPoints(), maxTemp);
                    FanStatusHintText.Text = $"target {targetRpm} @ {maxTemp:F0}°C";
                }
            }
            catch (OperationCanceledException)
            {
                // Flyout hidden mid-read
            }
            catch (Exception ex)
            {
                _hardware.Logging.Debug($"Telemetry poll failed: {ex.Message}");
            }
            finally
            {
                Interlocked.Exchange(ref _pollInFlight, 0);
            }
        }

        private void Window_Deactivated(object sender, EventArgs e) => AutoHide();

        /// <summary>Hides the flyout when it isn't pinned (click outside, focus lost).</summary>
        private void AutoHide()
        {
            if (!_isPinned && IsVisible)
            {
                _lastAutoHideUtc = DateTime.UtcNow;
                HideOverlay();
            }
        }

        // ---- Close on a click outside the flyout ----
        // Deactivated alone was not reliable: after clicking one of the flyout's buttons, a click outside sometimes
        // didn't deactivate it (owner, 2026-12-01). Windows' own flyouts close on any click outside, so while the flyout
        // is visible a low-level mouse hook watches for a button press outside its window rectangle. Both use physical
        // pixels (the app is per-monitor DPI aware). The hook only exists while the flyout is shown.
        private const int WH_MOUSE_LL = 14;
        private const int WM_LBUTTONDOWN = 0x0201, WM_RBUTTONDOWN = 0x0204, WM_MBUTTONDOWN = 0x0207;

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct POINT { public int X, Y; }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct MSLLHOOKSTRUCT { public POINT pt; public uint mouseData, flags, time; public IntPtr dwExtraInfo; }

        private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

        [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);
        [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
        [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern IntPtr GetModuleHandle(string? lpModuleName);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        private LowLevelMouseProc? _mouseProc; // kept referenced so the GC can't collect the callback
        private IntPtr _mouseHook = IntPtr.Zero;

        private void InstallOutsideClickHook()
        {
            if (_mouseHook != IntPtr.Zero) return;
            _mouseProc ??= OutsideClickHookProc;
            _mouseHook = SetWindowsHookEx(WH_MOUSE_LL, _mouseProc, GetModuleHandle(null), 0);
        }

        private void RemoveOutsideClickHook()
        {
            if (_mouseHook == IntPtr.Zero) return;
            UnhookWindowsHookEx(_mouseHook);
            _mouseHook = IntPtr.Zero;
        }

        private IntPtr OutsideClickHookProc(int nCode, IntPtr wParam, IntPtr lParam)
        {
            // Keep this fast: Windows drops a low-level hook that takes too long. Hiding happens on the dispatcher.
            if (nCode >= 0 && !_isPinned)
            {
                int msg = wParam.ToInt32();
                if (msg == WM_LBUTTONDOWN || msg == WM_RBUTTONDOWN || msg == WM_MBUTTONDOWN)
                {
                    var info = System.Runtime.InteropServices.Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                    var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
                    if (hwnd != IntPtr.Zero && GetWindowRect(hwnd, out var r) &&
                        (info.pt.X < r.Left || info.pt.X >= r.Right || info.pt.Y < r.Top || info.pt.Y >= r.Bottom))
                    {
                        Dispatcher.BeginInvoke(new Action(AutoHide));
                    }
                }
            }
            return CallNextHookEx(_mouseHook, nCode, wParam, lParam);
        }

        private void StartupToggleBtn_Click(object sender, RoutedEventArgs e)
        {
            bool currentlyEnabled = _hardware.IsRunAtStartupEnabled();
            _hardware.SetRunAtStartup(!currentlyEnabled);
            UpdateStartupButtonState();
        }

        private void UpdateStartupButtonState()
        {
            bool enabled = _hardware.IsRunAtStartupEnabled();
            StartupToggleBtn.IsChecked = enabled;
            StartupToggleBtn.ToolTip = enabled ? "Runs at Windows startup (click to turn off)" : "Run at Windows startup";
        }

        private void PinToggleBtn_Click(object sender, RoutedEventArgs e)
        {
            _isPinned = !_isPinned;
            PinToggleBtn.IsChecked = _isPinned;
            PinToggleBtn.ToolTip = _isPinned ? "Kept open (click to auto-hide again)" : "Keep open";
        }

        // Performance mode tiles
        private void PerfQuietBtn_Click(object sender, RoutedEventArgs e) => SelectPerformanceMode("Quiet");
        private void PerfBalancedBtn_Click(object sender, RoutedEventArgs e) => SelectPerformanceMode("Balanced");
        private void PerfPerformanceBtn_Click(object sender, RoutedEventArgs e) => SelectPerformanceMode("Performance");

        public void SelectPerformanceMode(string modeName)
        {
            UpdatePerformanceModeButtons(modeName);
            _ = Task.Run(() => _hardware.ApplyPerformanceMode(modeName));
        }

        private void UpdatePerformanceModeButtons(string modeName)
        {
            // Tiles behave like radio buttons: re-set all three so clicking the active one keeps it on.
            PerfQuietBtn.IsChecked = string.Equals(modeName, "Quiet", StringComparison.OrdinalIgnoreCase);
            PerfBalancedBtn.IsChecked = string.Equals(modeName, "Balanced", StringComparison.OrdinalIgnoreCase);
            PerfPerformanceBtn.IsChecked = string.Equals(modeName, "Performance", StringComparison.OrdinalIgnoreCase);
        }

        // Fan mode tiles
        private void FanAutoBtn_Click(object sender, RoutedEventArgs e) => SelectFanMode("Auto");
        private void FanMaxBtn_Click(object sender, RoutedEventArgs e) => SelectFanMode("Max");
        private void FanCustomBtn_Click(object sender, RoutedEventArgs e) => SelectFanMode("Custom");

        public void SelectFanMode(string fanMode)
        {
            UpdateFanModeUI(fanMode);
            var points = FanCurveEditor.GetPoints();
            _ = Task.Run(() => _hardware.ApplyFanMode(fanMode, points));
        }

        private void UpdateFanModeUI(string fanMode)
        {
            bool isMax = string.Equals(fanMode, "Max", StringComparison.OrdinalIgnoreCase);
            bool isCustom = string.Equals(fanMode, "Custom", StringComparison.OrdinalIgnoreCase);
            bool isAuto = !isMax && !isCustom;

            FanAutoBtn.IsChecked = isAuto;
            FanMaxBtn.IsChecked = isMax;
            FanCustomBtn.IsChecked = isCustom;

            CustomCurveContainer.Visibility = isCustom ? Visibility.Visible : Visibility.Collapsed;
            FanStatusHintText.Text = isMax ? "max" : isCustom ? "custom" : "auto";

            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (IsLoaded)
                {
                    UpdateLayout();
                    PositionNearSystemTray();
                }
            }), DispatcherPriority.Loaded);
        }

        private void FanCurveEditor_CurveChanged(object? sender, IReadOnlyList<RpmCurvePoint> points)
        {
            if (_isInitializing) return;
            _ = Task.Run(() => _hardware.ApplyFanMode("Custom", points));
        }

        private void ResetCurveBtn_Click(object sender, RoutedEventArgs e)
        {
            var defaultCurve = LiteConfig.CreateDefaultCurve();
            FanCurveEditor.SetPoints(defaultCurve);
            _ = Task.Run(() => _hardware.ApplyFanMode("Custom", defaultCurve));
        }

        // Keyboard colour / brightness. The preview updates live; the EC write is debounced (120 ms) so a drag
        // sends at most ~8 colour updates a second.
        private void KeyboardSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            // Fires during InitializeComponent too, before the other controls and the timer exist.
            if (KeyboardSwatch == null || KeyboardBrightnessText == null || _keyboardApplyTimer == null) return;
            UpdateKeyboardPreview();
            if (_isInitializing) return;
            _keyboardApplyTimer.Stop();
            _keyboardApplyTimer.Start();
        }

        private void UpdateKeyboardPreview()
        {
            int brightness = (int)Math.Round(KeyboardBrightnessSlider.Value);
            var (r, g, b) = LiteHardwareService.HsvToRgb(KeyboardHueSlider.Value, 1.0, 1.0);
            var full = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(r, g, b));
            full.Freeze();
            KeyboardHueSlider.Foreground = full;

            var (dr, dg, db) = LiteHardwareService.HsvToRgb(KeyboardHueSlider.Value, 1.0, brightness / 100.0);
            var dimmed = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(dr, dg, db));
            dimmed.Freeze();
            KeyboardSwatch.Background = dimmed;
            KeyboardSwatch.ToolTip = $"#{dr:X2}{dg:X2}{db:X2}";
            KeyboardBrightnessText.Text = $"{brightness}%";
        }

        private void KeyboardApplyTimer_Tick(object? sender, EventArgs e)
        {
            _keyboardApplyTimer.Stop();
            double hue = KeyboardHueSlider.Value;
            int brightness = (int)Math.Round(KeyboardBrightnessSlider.Value);
            _ = Task.Run(() => _hardware.ApplyKeyboardColour(hue, brightness));
        }
    }
}
