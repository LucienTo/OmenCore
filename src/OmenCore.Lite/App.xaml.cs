using System;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Hardcodet.Wpf.TaskbarNotification;
using OmenCore.Lite.Models;
using OmenCore.Lite.Services;
using OmenCore.Lite.Views;

namespace OmenCore.Lite
{
    public partial class App : Application
    {
        private Mutex? _singleInstanceMutex;
        private bool _ownsMutex;
        // A second launch of OmenCoreLite.exe signals this event so the running copy shows its flyout.
        private const string ShowFlyoutEventName = "OmenCoreLite_ShowFlyout";
        private EventWaitHandle? _showFlyoutEvent;
        private RegisteredWaitHandle? _showFlyoutWait;
        private TaskbarIcon? _trayIcon;
        private LiteHardwareService? _hardwareService;
        private OverlayWindow? _overlayWindow;

        protected override void OnStartup(StartupEventArgs e)
        {
            // Lite starts as a normal app (manifest: asInvoker). Without admin rights it can't control the hardware,
            // so it hands over and exits: first through the on-demand launch task (admin without a UAC prompt; only
            // registered while Lite lives in Program Files), else by asking for admin once (UAC).
            if (!IsElevated())
            {
                RelaunchElevated(e.Args);
                Shutdown();
                return;
            }

            // Used by the setup: register or remove the start-with-Windows task for this exe, then exit.
            if (HasArg(e.Args, "--register-startup") || HasArg(e.Args, "--unregister-startup"))
            {
                var exe = Environment.ProcessPath;
                if (!string.IsNullOrEmpty(exe))
                {
                    if (HasArg(e.Args, "--register-startup"))
                        ScheduledTasks.Register(ScheduledTasks.StartupTaskName, exe, atLogon: true);
                    else if (ScheduledTasks.Exists(ScheduledTasks.StartupTaskName))
                        ScheduledTasks.Delete(ScheduledTasks.StartupTaskName);
                }
                Shutdown();
                return;
            }

            // Must happen before anything touches OmenCore.AppHost.
            LiteHardwareService.IsolateCoreConfig();

            CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
            CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.InvariantCulture;

            _singleInstanceMutex = new Mutex(true, "OmenCoreLite_SingleInstance_Mutex", out _ownsMutex);
            if (!_ownsMutex)
            {
                // Already running: ask that copy to show its flyout, then leave it alone.
                try
                {
                    using var showFlyout = EventWaitHandle.OpenExisting(ShowFlyoutEventName);
                    showFlyout.Set();
                }
                catch (Exception ex) when (ex is WaitHandleCannotBeOpenedException or UnauthorizedAccessException)
                {
                    // The running copy is still starting up (or can't be reached): nothing to show yet.
                }
                Shutdown();
                return;
            }

            // Two fan controllers fighting each other is worse than either alone.
            if (IsFullOmenCoreRunning())
            {
                MessageBox.Show(
                    "The full OmenCore app is running. Close it before starting OmenCore Lite, so the two don't fight over fan and lighting control.",
                    "OmenCore Lite", MessageBoxButton.OK, MessageBoxImage.Warning);
                Shutdown();
                return;
            }

            RegisterCrashHandlers();
            base.OnStartup(e);

            try
            {
                _hardwareService = new LiteHardwareService();
            }
            catch (Exception ex)
            {
                OmenCore.AppHost.Logging.Error("OmenCore Lite hardware startup failed", ex);
                MessageBox.Show($"OmenCore Lite could not start hardware control:\n{ex.Message}",
                    "OmenCore Lite", MessageBoxButton.OK, MessageBoxImage.Error);
                Shutdown();
                return;
            }

            _overlayWindow = new OverlayWindow(_hardwareService);

            _hardwareService.OmenKeyOverlayToggleRequested += (_, _) =>
            {
                Dispatcher.BeginInvoke(new Action(() => _overlayWindow?.ToggleOverlay()));
            };

            InitializeSystemTray();

            Task.Run(() => _hardwareService?.EnsureLaunchTask());

            _showFlyoutEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowFlyoutEventName);
            _showFlyoutWait = ThreadPool.RegisterWaitForSingleObject(_showFlyoutEvent,
                (_, _) => Dispatcher.BeginInvoke(new Action(() => _overlayWindow?.ShowOverlay())),
                null, Timeout.Infinite, executeOnlyOnce: false);

            bool startMinimized = Array.Exists(e.Args, a => string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase));
            if (!startMinimized)
            {
                _overlayWindow.ShowOverlay();
            }
        }

        private static bool IsFullOmenCoreRunning()
        {
            var processes = Process.GetProcessesByName("OmenCore");
            try
            {
                return processes.Length > 0;
            }
            finally
            {
                foreach (var p in processes) p.Dispose();
            }
        }

        private void RegisterCrashHandlers()
        {
            // A crash skips OnExit, so hand the fans back to the BIOS here instead of leaving
            // them on whatever level a custom curve last wrote.
            DispatcherUnhandledException += (_, args) =>
            {
                OmenCore.AppHost.Logging.Error("Unhandled UI exception", args.Exception);
                // Full chain + stack: XAML errors hide the real cause in InnerException.
                OmenCore.AppHost.Logging.Warn($"Unhandled UI exception detail: {args.Exception}");
                _hardwareService?.EmergencyRestoreFans();
                args.Handled = true;
                MessageBox.Show($"OmenCore Lite hit an unexpected error and will close. Fans have been returned to BIOS control.\n\n{args.Exception.GetBaseException().Message}",
                    "OmenCore Lite", MessageBoxButton.OK, MessageBoxImage.Error);
                Shutdown();
            };

            AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            {
                if (args.ExceptionObject is Exception ex)
                {
                    OmenCore.AppHost.Logging.Error("Unhandled background exception", ex);
                }
                _hardwareService?.EmergencyRestoreFans();
            };

            TaskScheduler.UnobservedTaskException += (_, args) =>
            {
                OmenCore.AppHost.Logging.Warn($"Unobserved task exception: {args.Exception.GetBaseException().Message}");
                args.SetObserved();
            };
        }

        private void InitializeSystemTray()
        {
            _trayIcon = new TaskbarIcon
            {
                ToolTipText = "OMEN Control Lite (Press OMEN Key or Click to Toggle)"
            };

            try
            {
                _trayIcon.IconSource = new BitmapImage(new Uri("pack://application:,,,/Assets/OmenCoreLite.ico"));
            }
            catch (Exception ex) when (ex is UriFormatException or System.IO.IOException or NotSupportedException)
            {
                OmenCore.AppHost.Logging.Warn($"Tray icon resource failed to load: {ex.Message}");
            }

            _trayIcon.TrayLeftMouseUp += (_, _) => _overlayWindow?.ToggleOverlay();

            var menu = new ContextMenu();

            var openItem = new MenuItem { Header = "Toggle OMEN Overlay (OMEN Key)", FontWeight = FontWeights.SemiBold };
            openItem.Click += (_, _) => _overlayWindow?.ToggleOverlay();
            menu.Items.Add(openItem);

            menu.Items.Add(new Separator());

            var perfHeader = new MenuItem { Header = "Performance modes" };
            // Shown as Eco; internally still "Quiet" (firmware Cool policy), so saved settings keep working.
            foreach (var (mode, label) in new[] { ("Quiet", "Eco"), ("Balanced", "Balanced"), ("Performance", "Performance") })
            {
                var item = new MenuItem { Header = label };
                item.Click += (_, _) => _overlayWindow?.SelectPerformanceMode(mode);
                perfHeader.Items.Add(item);
            }
            menu.Items.Add(perfHeader);

            var fanHeader = new MenuItem { Header = "Fan profile" };
            var fanAutoItem = new MenuItem { Header = "Auto (BIOS)" };
            fanAutoItem.Click += (_, _) => _overlayWindow?.SelectFanMode("Auto");
            var fanMaxItem = new MenuItem { Header = $"Max ({LiteConfig.MaxSystemFanRpm} RPM)" };
            fanMaxItem.Click += (_, _) => _overlayWindow?.SelectFanMode("Max");
            var fanCustomItem = new MenuItem { Header = "Custom curve" };
            fanCustomItem.Click += (_, _) => _overlayWindow?.SelectFanMode("Custom");
            fanHeader.Items.Add(fanAutoItem);
            fanHeader.Items.Add(fanMaxItem);
            fanHeader.Items.Add(fanCustomItem);
            menu.Items.Add(fanHeader);

            menu.Items.Add(new Separator());

            var exitItem = new MenuItem { Header = "Exit OMEN Control Lite" };
            exitItem.Click += (_, _) => Shutdown();
            menu.Items.Add(exitItem);

            _trayIcon.ContextMenu = menu;
        }

        private static bool HasArg(string[] args, string name) =>
            Array.Exists(args, a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));

        private static bool IsElevated()
        {
            using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
            return new System.Security.Principal.WindowsPrincipal(identity)
                .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        }

        private static void RelaunchElevated(string[] args)
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) return;

            if (ScheduledTasks.TryRun(ScheduledTasks.LaunchTaskName, exe))
            {
                return; // the task starts the admin copy (which shows the running copy's flyout if there is one)
            }

            try
            {
                Process.Start(new ProcessStartInfo(exe)
                {
                    UseShellExecute = true,
                    Verb = "runas",
                    Arguments = string.Join(" ", Array.ConvertAll(args, a => "\"" + a.Replace("\"", string.Empty) + "\"")),
                });
            }
            catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                // The user said no to the admin prompt.
            }
        }

        protected override void OnExit(ExitEventArgs e)
        {
            try { _trayIcon?.Dispose(); }
            catch (Exception ex) { OmenCore.AppHost.Logging.Debug($"Tray dispose failed: {ex.Message}"); }

            _showFlyoutWait?.Unregister(null);
            _showFlyoutEvent?.Dispose();

            _hardwareService?.Dispose(); // logs its own failures; restores BIOS fan control

            if (_singleInstanceMutex != null)
            {
                if (_ownsMutex)
                {
                    try { _singleInstanceMutex.ReleaseMutex(); }
                    catch (ApplicationException) { /* not owned by this thread */ }
                }
                _singleInstanceMutex.Dispose();
            }

            base.OnExit(e);
        }
    }
}
