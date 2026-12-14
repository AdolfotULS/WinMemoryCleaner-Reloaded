using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security;
using System.Security.Principal;
using System.ServiceProcess;
using System.Threading;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Input;
using System.Windows.Threading;

namespace WinMemoryCleaner
{
    /// <summary>
    /// Windows Memory Cleaner
    /// </summary>
    public partial class App : IDisposable
    {
        #region Fields

        /// <summary>
        /// 1 once the user has been notified of an unhandled UI exception; later ones are only logged.
        /// </summary>
        private int _isUnhandledExceptionNotified;

        private static bool _isRunning;
        private static Mutex _mutex;
        private static NotifyIcon _notifyIcon;
        private static readonly List<string> _notifications = new List<string>();
        private static readonly object _showHidelock = new object();
        private const int ShutdownWatchdogTimeout = 10000; // ms before forcing Environment.Exit
        private const int ShutdownWatchdogKillTimeout = 5000; // ms before terminating the process if Environment.Exit hangs
        private static int _shutdownWatchdogArmed;
        private static int _processExitHandled;
        private static EventWaitHandle _showEvent;
        private static RegisteredWaitHandle _showEventRegistration;
        private const string ShowEventName = @"Local\WinMemoryCleaner.Show"; // Signaled by a second instance to show the main window

        #endregion

        #region Constructors

        /// <summary>
        /// Initializes a new instance of the <see cref="App" /> class.
        /// </summary>
        public App()
        {
            // Log
            Logger.Level = IsInDebugMode ? Enums.Log.Levels.Debug : Enums.Log.Levels.Information;

            // Events
            AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
            AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
            Dispatcher.UnhandledException += OnDispatcherUnhandledException;
        }

        #endregion

        #region Properties

        /// <summary>
        /// Gets a value indicating whether this instance is in debug mode.
        /// </summary>
        /// <value>
        /// <c>true</c> if this instance is in debug mode; otherwise, <c>false</c>.
        /// </value>
        public static bool IsInDebugMode
        {
            get
            {
#if DEBUG
                return true;
#else
                return false;
#endif
            }
        }

        /// <summary>
        /// Gets a value indicating whether this instance is in design mode.
        /// </summary>
        /// <value>
        ///   <c>true</c> if this instance is in design mode; otherwise, <c>false</c>.
        /// </value>
        public static bool IsInDesignMode
        {
            get
            {
                return DesignerProperties.GetIsInDesignMode(new DependencyObject());
            }
        }

        /// <summary>
        /// App path
        /// </summary>
        public static string Path { get; private set; }

        /// <summary>
        /// App version
        /// </summary>
        public static Version Version { get; private set; }

        #endregion

        #region IDisposable

        /// <summary>
        /// Performs application-defined tasks associated with freeing, releasing, or resetting unmanaged resources.
        /// </summary>
        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        /// <summary>
        /// Releases unmanaged and - optionally - managed resources.
        /// </summary>
        /// <param name="disposing"><c>true</c> to release both managed and unmanaged resources; <c>false</c> to release only unmanaged resources.</param>
        protected virtual void Dispose(bool disposing)
        {
            if (disposing)
            {
                Logger.Dispose();

                try
                {
                    SystemEvents.PowerModeChanged -= OnPowerModeChanged;
                }
                catch
                {
                    // ignored
                }

                try
                {
                    ThemeManager.Cleanup();
                }
                catch
                {
                    // ignored
                }

                if (_mutex != null)
                {
                    try
                    {
                        _mutex.ReleaseMutex();
                    }
                    catch
                    {
                        // ignored
                    }

                    try
                    {
                        _mutex.Dispose();
                    }
                    catch
                    {
                        // ignored
                    }

                    _mutex = null;
                }

                try
                {
                    if (_notifyIcon != null)
                        _notifyIcon.Dispose();
                }
                catch
                {
                    // ignored
                }

                try
                {
                    if (_showEventRegistration != null)
                        _showEventRegistration.Unregister(null);

                    _showEventRegistration = null;
                }
                catch
                {
                    // ignored
                }

                try
                {
                    if (_showEvent != null)
                        _showEvent.Dispose();

                    _showEvent = null;
                }
                catch
                {
                    // ignored
                }
            }
        }

        #endregion

        #region Methods

        private void Initialize()
        {
            // DI/IOC
            DependencyInjection.Container.Register<IComputerService, ComputerService>();
            DependencyInjection.Container.Register<IHotkeyService, HotkeyService>();
            DependencyInjection.Container.Register<INotificationService, NotificationService>(true);

            // App properties
            Path = Helper.GetExecutablePath();
            Version = Helper.GetVersion();

            // Check if app is already running
            bool createdNew;

            _mutex = new Mutex(true, Constants.App.Id, out createdNew);
            _isRunning = !createdNew;

            // App Migration
            if (!_isRunning)
                Migrator.Run();

            // App priority
            SetPriority(Settings.RunOnPriority);
        }

        /// <summary>
        /// Lets the "TaskbarCreated" message through the UIPI filter. The app runs elevated, so without it
        /// the broadcast sent by a restarted explorer is blocked and the notification area icon is not re-created.
        /// </summary>
        private static void AllowTaskbarCreatedMessage()
        {
            try
            {
                // ChangeWindowMessageFilter requires Windows Vista+
                if (Environment.OSVersion.Version.Major < 6)
                    return;

                var message = NativeMethods.RegisterWindowMessage(Constants.Windows.Shell.TaskbarCreatedMessage);

                if (message != 0)
                    NativeMethods.ChangeWindowMessageFilter(message, Constants.Windows.Shell.MessageFilterAdd);
            }
            catch (Exception e)
            {
                Logger.Debug("Failed to allow the TaskbarCreated message: " + e.GetMessage());
            }
        }

        /// <summary>
        /// Runs a single headless optimization (/Optimize, /Silent or memory area arguments).
        /// </summary>
        /// <param name="memoryAreas">The memory areas. When none, the configured memory areas are used.</param>
        /// <param name="consoleOutput">if set to <c>true</c> the results are written to the calling console (/Optimize without /Silent). Otherwise only the regular log (Event Log) is used.</param>
        /// <param name="hasInvalidMemoryArea">if set to <c>true</c> an invalid memory area was passed.</param>
        /// <returns>The process exit code: 0 on success; otherwise, 1.</returns>
        private static int OptimizeHeadless(Enums.Memory.Areas memoryAreas, bool consoleOutput, bool hasInvalidMemoryArea)
        {
            const int success = 0;
            const int failure = 1;

            if (consoleOutput)
                Logger.EnableConsoleOutput();

            if (hasInvalidMemoryArea)
            {
                Logger.Error(string.Format(CultureInfo.InvariantCulture, "Invalid memory area. Valid values: {0}", string.Join(", ", Enum.GetNames(typeof(Enums.Memory.Areas)).Where(name => !string.Equals(name, "None", StringComparison.Ordinal)).ToArray())));
                return failure;
            }

            if (memoryAreas == Enums.Memory.Areas.None)
                memoryAreas = Settings.MemoryAreas;

            if (memoryAreas == Enums.Memory.Areas.None)
            {
                Logger.Error("No memory areas to optimize.");
                return failure;
            }

            // Run at full speed even if the app is configured with low priority
            Helper.SetEfficiencyMode(false);

            // The optimization logs failed memory areas instead of throwing, so errors are detected through the trace
            using (var listener = new ErrorTraceListener())
            {
                Trace.Listeners.Add(listener);

                try
                {
                    DependencyInjection.Container.Resolve<IComputerService>().Optimize(Enums.Memory.Optimization.Reason.Manual, memoryAreas);
                }
                catch (Exception e)
                {
                    Logger.Error(e);
                    return failure;
                }
                finally
                {
                    Trace.Listeners.Remove(listener);
                }

                return listener.HasErrors ? failure : success;
            }
        }

        /// <summary>
        /// Registers the event a second instance signals to show the main window (e.g. when it is hidden in the notification area).
        /// </summary>
        private void RegisterShowEvent()
        {
            try
            {
                _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
                _showEventRegistration = ThreadPool.RegisterWaitForSingleObject(_showEvent, (state, timedOut) =>
                {
                    try
                    {
                        Dispatcher.BeginInvoke((Action)ShowMainWindow);
                    }
                    catch
                    {
                        // ignored
                    }
                }, null, Timeout.Infinite, false);
            }
            catch (Exception e)
            {
                Logger.Debug("Failed to register the show event: " + e.GetMessage());
            }
        }

        /// <summary>
        /// Shows, restores and activates the main window.
        /// </summary>
        private void ShowMainWindow()
        {
            lock (_showHidelock)
            {
                if (MainWindow == null)
                    return;

                MainWindow.Show();

                if (MainWindow.WindowState == WindowState.Minimized)
                    MainWindow.WindowState = WindowState.Normal;

                MainWindow.ShowInTaskbar = true;
                MainWindow.Activate();
                MainWindow.Focus();

                MainWindow.Topmost = true;
                MainWindow.Topmost = Settings.AlwaysOnTop;
            }
        }

        /// <summary>
        /// Asks the running instance to show its main window.
        /// </summary>
        /// <returns><c>true</c> if the running instance was signaled; otherwise, <c>false</c>.</returns>
        private static bool SignalRunningInstance()
        {
            try
            {
                using (var showEvent = EventWaitHandle.OpenExisting(ShowEventName))
                {
                    // This process owns the foreground (just launched), so it can hand it to the running instance
                    NativeMethods.AllowSetForegroundWindow(Constants.Windows.ShowWindow.AllowSetForegroundWindowAny);

                    return showEvent.Set();
                }
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Parses memory area names. Numeric values (e.g. /255), which Enum.TryParse also accepts, are rejected.
        /// </summary>
        /// <param name="value">The value.</param>
        /// <param name="areas">The memory areas.</param>
        /// <returns><c>true</c> if the value contains only valid memory area names; otherwise, <c>false</c>.</returns>
        internal static bool TryParseMemoryAreas(string value, out Enums.Memory.Areas areas)
        {
            areas = Enums.Memory.Areas.None;

            if (string.IsNullOrEmpty(value))
                return false;

            value = value.Trim();

            if (value.Length == 0 || value.Any(c => char.IsDigit(c) || c == '-' || c == '+'))
                return false;

            return Enum.TryParse(value, true, out areas) && areas != Enums.Memory.Areas.None && areas.IsValid();
        }

        /// <summary>
        /// Navigates the specified URI.
        /// </summary>
        /// <param name="uri">The URI.</param>
        public static void Navigate(Uri uri)
        {
            if (uri == null)
                return;

            using (Process.Start(new ProcessStartInfo
            {
                FileName = uri.AbsoluteUri,
                UseShellExecute = true
            })) { }
        }

        /// <summary>
        /// Called when [dispatcher unhandled exception].
        /// </summary>
        /// <param name="sender">The sender.</param>
        /// <param name="e">The <see cref="DispatcherUnhandledExceptionEventArgs" /> instance containing the event data.</param>
        private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            e.Handled = true;

            Logger.Error(e.Exception);

            if (Interlocked.Exchange(ref _isUnhandledExceptionNotified, 1) != 0)
                return;

            try
            {
                DependencyInjection.Container.Resolve<INotificationService>().Notify(e.Exception.GetMessage(), Constants.App.Title, 5, Enums.Icon.Notification.Error);
            }
            catch (Exception exception)
            {
                Logger.Error(exception);
            }
        }

        /// <summary>
        /// Handles power mode changes (suspend/resume from hibernation).
        /// </summary>
        /// <param name="sender">The sender.</param>
        /// <param name="e">The <see cref="PowerModeChangedEventArgs" /> instance containing the event data.</param>
        private static void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            try
            {
                switch (e.Mode)
                {
                    case PowerModes.Resume:
                        ThreadPool.QueueUserWorkItem(_ =>
                        {
                            try
                            {
                                // XP/2003 need more stabilization time before reinitialization
                                Thread.Sleep(Environment.OSVersion.Version.Major < 6 ? 10000 : 5000);

                                // Retry logic for handling transient failures during system resume
                                const int maxRetries = 3;
                                var retryCount = 0;
                                Exception lastException = null;

                                while (retryCount < maxRetries)
                                {
                                    try
                                    {
                                        var mainViewModel = DependencyInjection.Container.Resolve<MainViewModel>();

                                        if (mainViewModel == null)
                                            throw new InvalidOperationException("MainViewModel could not be resolved from the DI container");

                                        mainViewModel.ReinitializeAfterHibernation();
                                        return;
                                    }
                                    catch (Exception ex)
                                    {
                                        lastException = ex;
                                        retryCount++;

                                        if (retryCount >= maxRetries)
                                        {
                                            var failureException = new InvalidOperationException(string.Format(CultureInfo.InvariantCulture, "Failed to reinitialize after hibernation after {0} attempts", maxRetries), lastException);
                                            Logger.Error(failureException.Message + ": " + failureException.GetMessage());
                                            throw;
                                        }

                                        // Wait before retrying
                                        Thread.Sleep(5000);
                                    }
                                }
                            }
                            catch (Exception threadEx)
                            {
                                Logger.Error("Critical error in power mode resume handling: " + threadEx.GetMessage());
                            }
                        });
                        break;
                }
            }
            catch (Exception ex)
            {
                Logger.Error("Error handling power mode change: " + ex.GetMessage());
            }
        }

        /// <summary>
        /// Called when [process exit].
        /// </summary>
        /// <param name="sender">The sender.</param>
        /// <param name="e">The <see cref="EventArgs" /> instance containing the event data.</param>
        private void OnProcessExit(object sender, EventArgs e)
        {
            // Run once: the shutdown watchdog may call Environment.Exit while a normal exit is already in progress,
            // and the update process must never be started twice
            if (Interlocked.Exchange(ref _processExitHandled, 1) != 0)
                return;

            Dispose();

            try
            {
                var updateProcess = Updater.Process;
                Updater.Process = null;

                if (updateProcess != null)
                {
                    using (Process.Start(updateProcess))
                    {
                        // Only the handle is released; the update process keeps running
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Error("Error starting update process." + ex);
            }
        }

        /// <summary>
        /// Called when [notify icon click].
        /// </summary>
        /// <param name="sender">The sender.</param>
        /// <param name="e">The <see cref="EventArgs" /> instance containing the event data.</param>
        private void OnNotifyIconClick(object sender, System.Windows.Forms.MouseEventArgs e)
        {
            lock (_showHidelock)
            {
                switch (e.Button)
                {
                    // Show/Hide
                    case MouseButtons.Left:
                        if (MainWindow == null)
                            return;

                        if (MainWindow.OwnedWindows.Cast<View>().Any(window => window != null && window.IsDialog))
                        {
                            MainWindow.Activate();
                            MainWindow.Topmost = true;
                            MainWindow.Topmost = Settings.AlwaysOnTop;

                            return;
                        }

                        // A minimized window is still Visible, so restore it instead of hiding it
                        if (MainWindow.Visibility != Visibility.Visible || MainWindow.WindowState == WindowState.Minimized)
                        {
                            MainWindow.Show();

                            MainWindow.WindowState = WindowState.Normal;

                            MainWindow.Activate();
                            MainWindow.Focus();

                            MainWindow.Topmost = true;
                            MainWindow.Topmost = Settings.AlwaysOnTop;
                            MainWindow.ShowInTaskbar = true;

                            // Focus the Optimize button when restoring from notification area
                            MainWindow.Dispatcher.BeginInvoke((Action)(() =>
                            {
                                var mainWindow = MainWindow as MainWindow;

                                if (mainWindow != null)
                                {
                                    var optimizeButton = mainWindow.FindName("Optimize") as UIElement;

                                    if (optimizeButton != null)
                                    {
                                        Keyboard.Focus(optimizeButton);
                                        FocusManager.SetFocusedElement(mainWindow, optimizeButton);
                                    }
                                }
                            }), DispatcherPriority.ApplicationIdle);
                        }
                        else
                        {
                            MainWindow.Hide();

                            MainWindow.ShowInTaskbar = false;
                        }

                        ReleaseMemory();
                        return;

                    // Optimize
                    case MouseButtons.Middle:
                        if (!Settings.TrayIconOptimizeOnMiddleMouseClick)
                            return;

                        var mainViewModel = DependencyInjection.Container.Resolve<MainViewModel>();

                        if (mainViewModel.OptimizeCommand.CanExecute(null))
                            mainViewModel.OptimizeCommand.Execute(null);
                        break;
                }
            }
        }

        /// <summary>
        /// Raises the <see cref="E:Startup" /> event.
        /// </summary>
        /// <param name="startupEvent">The <see cref="StartupEventArgs" /> instance containing the event data.</param>
        protected override void OnStartup(StartupEventArgs startupEvent)
        {
            var startupType = Enums.StartupType.App;

            try
            {
                Initialize();

                var commandLineArguments = startupEvent != null ? startupEvent.Args.Select(arg => arg.Replace("-", "/").Trim()).ToArray() : null;
                var memoryAreas = Enums.Memory.Areas.None;
                var hasInvalidMemoryArea = false;
                var isOptimize = false;
                var isSilent = false;

                if (commandLineArguments != null)
                {
                    // Process command‑line arguments
                    foreach (var argument in commandLineArguments.Select(arg => arg.Replace("/", string.Empty)))
                    {
                        // Memory areas to optimize
                        Enums.Memory.Areas area;

                        if (TryParseMemoryAreas(argument, out area))
                            memoryAreas |= area;

                        // Optimize (/Optimize or /Optimize:StandbyList,WorkingSet)
                        if (argument.Equals(Constants.App.CommandLineArgument.Optimize, StringComparison.OrdinalIgnoreCase))
                            isOptimize = true;

                        if (argument.StartsWith(Constants.App.CommandLineArgument.Optimize + Constants.App.CommandLineArgument.OptimizeValueSeparator, StringComparison.OrdinalIgnoreCase))
                        {
                            isOptimize = true;

                            foreach (var name in argument.Substring(Constants.App.CommandLineArgument.Optimize.Length + 1).Split(Constants.App.CommandLineArgument.OptimizeAreasSeparator))
                            {
                                if (TryParseMemoryAreas(name, out area))
                                    memoryAreas |= area;
                                else
                                    hasInvalidMemoryArea = true;
                            }
                        }

                        // Silent (no UI, notification or console output)
                        if (argument.Equals(Constants.App.CommandLineArgument.Silent, StringComparison.OrdinalIgnoreCase))
                            isSilent = true;

                        // Startup Type
                        if (memoryAreas != Enums.Memory.Areas.None || isOptimize || isSilent)
                            startupType = Enums.StartupType.Silent;

                        if (argument.Equals(Constants.App.CommandLineArgument.Install, StringComparison.OrdinalIgnoreCase))
                            startupType = Enums.StartupType.Installation;

                        if (argument.Equals(Constants.App.CommandLineArgument.Reset, StringComparison.OrdinalIgnoreCase))
                            startupType = Enums.StartupType.Reset;

                        if (argument.Equals(Constants.App.CommandLineArgument.Service, StringComparison.OrdinalIgnoreCase))
                            startupType = Enums.StartupType.Service;

                        if (argument.Equals(Constants.App.CommandLineArgument.Uninstall, StringComparison.OrdinalIgnoreCase))
                            startupType = Enums.StartupType.Uninstallation;

                        // Notify version update
                        if (argument.Equals(Version.ToString()))
                            _notifications.Add(string.Format(Localizer.Culture, Localizer.String.UpdatedToVersion, string.Format(Localizer.Culture, Constants.App.VersionFormat, Version.Major, Version.Minor, Version.Build)));
                    }
                }

                // Update to the latest version (UI mode only: never in service, install, uninstall, reset or headless runs)
                if (startupType == Enums.StartupType.App && !_isRunning)
                    Updater.Update(commandLineArguments);

                switch (startupType)
                {
                    case Enums.StartupType.App:
                        if (_isRunning)
                        {
                            try
                            {
                                // Ask the running instance to show its window, even if it is hidden in the notification area
                                if (SignalRunningInstance())
                                    return;

                                var appHandle = NativeMethods.FindWindow(null, Constants.App.Title);

                                if (appHandle != IntPtr.Zero && NativeMethods.IsWindowVisible(appHandle))
                                {
                                    int appId;

                                    if (NativeMethods.GetWindowThreadProcessId(appHandle, out appId) != Constants.Windows.SystemErrorCode.ErrorSuccess)
                                        NativeMethods.AllowSetForegroundWindow(appId);

                                    NativeMethods.ShowWindowAsync(appHandle, Constants.Windows.ShowWindow.Restore);
                                    NativeMethods.SetForegroundWindow(appHandle);
                                }
                            }
                            finally
                            {
                                Shutdown(true);
                            }
                        }

                        using (var currentProcess = Process.GetCurrentProcess())
                            NativeMethods.AllowSetForegroundWindow(currentProcess.Id);

                        // App startup shortcut
                        Helper.StartMenuShortcut(Settings.CreateStartMenuShortcut);

                        // Theme
                        ThemeManager.Apply(Settings.ThemeMode);

                        // Notification Areas (re-created by NotifyIcon on "TaskbarCreated" once UIPI lets it through)
                        AllowTaskbarCreatedMessage();

                        _notifyIcon = new NotifyIcon();
                        _notifyIcon.MouseUp += OnNotifyIconClick;

                        // DI/IOC
                        DependencyInjection.Container.Register(_notifyIcon);

                        var mainWindow = new MainWindow();

                        if (!Settings.StartMinimized)
                        {
                            mainWindow.Show();
                            mainWindow.Activate();
                            mainWindow.Focus();
                            mainWindow.Topmost = true;
                            mainWindow.Topmost = Settings.AlwaysOnTop;
                        }

                        // Single instance: a second launch signals this instance to show the main window
                        RegisterShowEvent();

                        // Subscribe to power events
                        SystemEvents.PowerModeChanged += OnPowerModeChanged;

                        // Process notifications
                        foreach (var notification in _notifications)
                        {
                            Logger.Information(notification);
                            DependencyInjection.Container.Resolve<INotificationService>().Notify(notification);
                        }

                        RunOnStartup(Settings.RunOnStartup);
                        ReleaseMemory();
                        break;

                    case Enums.StartupType.Installation:
                        Logger.EnableConsoleOutput();
                        WinServiceInstaller.Install();

                        Shutdown();
                        break;

                    case Enums.StartupType.Reset:
                        try
                        {
                            Logger.EnableConsoleOutput();

                            // Kill all other running instances of the application to prevent conflicts and infinite loops
                            using (var currentProcess = Process.GetCurrentProcess())
                            {
                                var processes = Process.GetProcessesByName(currentProcess.ProcessName);

                                try
                                {
                                    foreach (var process in processes.Where(p => p.Id != currentProcess.Id))
                                    {
                                        try
                                        {
                                            process.Kill();
                                            process.WaitForExit(5000); // Wait up to 5 seconds for process to exit
                                        }
                                        catch
                                        {
                                            // ignorded
                                        }
                                    }
                                }
                                finally
                                {
                                    Helper.DisposeProcesses(processes);
                                }
                            }

                            Settings.Reset(keepLanguage: true); // Reset settings to defaults while preserving language preference
                            Settings.AutoUpdate = false;        // Disable auto-update to prevent potential update-related issues
                            
                            Settings.Save();

                            Logger.Information(Localizer.String.ResetCommand);
                        }
                        catch (Exception ex)
                        {
                            Logger.Error(string.Format(Localizer.Culture, Localizer.String.ErrorResetCommand, ex.GetMessage()));
                        }
                        finally
                        {
                            Shutdown(true);
                        }

                        break;

                    case Enums.StartupType.Service:
                        using (var service = new WinService())
                        {
                            if (IsInDebugMode)
                                service.OnDebug(null);
                            else
                                ServiceBase.Run(service);
                        }
                        break;

                    case Enums.StartupType.Silent:
                        // Headless: no main window, notification area icon or notification. Exit code 0 (success) or 1 (failure)
                        Environment.Exit(OptimizeHeadless(memoryAreas, isOptimize && !isSilent, hasInvalidMemoryArea));
                        break;

                    case Enums.StartupType.Uninstallation:
                        WinServiceInstaller.Uninstall();

                        Shutdown();
                        break;
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);

                if (startupType == Enums.StartupType.App)
                    ShowDialog(e);

                Shutdown(true);
            }
        }

        /// <summary>
        /// Called when [unhandled exception].
        /// </summary>
        /// <param name="sender">The sender.</param>
        /// <param name="e">The <see cref="UnhandledExceptionEventArgs" /> instance containing the event data.</param>
        private void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            var exception = e.ExceptionObject as Exception;

            if (exception != null)
                Logger.Error(exception);
            else
                Logger.Error(Convert.ToString(e.ExceptionObject, CultureInfo.InvariantCulture));
        }

        /// <summary>
        /// Releases the app memory
        /// </summary>
        public static void ReleaseMemory()
        {
            // Garbage Collector
            try
            {
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced);
                GC.WaitForPendingFinalizers();
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced);
            }
            catch
            {
                // ignored
            }

            // Optimize App Working Set
            try
            {
                using (var process = Process.GetCurrentProcess())
                    NativeMethods.EmptyWorkingSet(process.Handle);
            }
            catch (Exception)
            {
                // ignored
            }
        }

        /// <summary>
        /// Runs the app on startup
        /// </summary>
        /// <param name="enable">if set to <c>true</c> [enable].</param>
        public static void RunOnStartup(bool enable)
        {
            try
            {
                if (enable)
                {
                    var isTaskCreated = false;

                    // Current user: SID for the principal, DOMAIN\user for the logon trigger and the fallback
                    string userId;
                    string userName;

                    using (var identity = WindowsIdentity.GetCurrent())
                    {
                        userId = identity.User.Value;
                        userName = identity.Name;
                    }

                    string tempXmlFile = null;

                    try
                    {
                        var taskXml = string.Format
                            (
                                CultureInfo.InvariantCulture,
                                @"<?xml version=""1.0"" encoding=""UTF-16""?>
                                <Task version=""1.2""
	                                xmlns=""http://schemas.microsoft.com/windows/2004/02/mit/task"">
	                                <RegistrationInfo>
		                                <Author>{3}</Author>
		                                <Description>Runs {0} at logon.</Description>
		                                <Date>{4}</Date>
	                                </RegistrationInfo>
	                                <Triggers>
		                                <LogonTrigger>
			                                <Enabled>true</Enabled>
			                                <UserId>{5}</UserId>
		                                </LogonTrigger>
	                                </Triggers>
	                                <Principals>
		                                <Principal id=""Author"">
			                                <UserId>{2}</UserId>
			                                <LogonType>InteractiveToken</LogonType>
			                                <RunLevel>HighestAvailable</RunLevel>
		                                </Principal>
	                                </Principals>
	                                <Settings>
		                                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
		                                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
		                                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
		                                <AllowHardTerminate>true</AllowHardTerminate>
		                                <StartWhenAvailable>true</StartWhenAvailable>
		                                <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
		                                <IdleSettings>
			                                <WaitTimeout>PT10M</WaitTimeout>
			                                <StopOnIdleEnd>false</StopOnIdleEnd>
			                                <RestartOnIdle>false</RestartOnIdle>
		                                </IdleSettings>
		                                <AllowStartOnDemand>true</AllowStartOnDemand>
		                                <Enabled>true</Enabled>
		                                <Hidden>false</Hidden>
		                                <RunOnlyIfIdle>false</RunOnlyIfIdle>
		                                <WakeToRun>false</WakeToRun>
		                                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
		                                <Priority>7</Priority>
	                                </Settings>
	                                <Actions Context=""Author"">
		                                <Exec>
			                                <Command>""{1}""</Command>
		                                </Exec>
	                                </Actions>
                                </Task>",
                                // Every value is XML-escaped (paths and user names may contain &, <, ' ...)
                                SecurityElement.Escape(Constants.App.Title),
                                SecurityElement.Escape(Path),
                                SecurityElement.Escape(userId),
                                SecurityElement.Escape(string.Format(CultureInfo.InvariantCulture, "WMC {0} ({1})", string.Format(Localizer.Culture, Constants.App.VersionFormat, Version.Major, Version.Minor, Version.Build), Environment.UserName)),
                                SecurityElement.Escape(DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture)),
                                SecurityElement.Escape(userName)
                            );

                        tempXmlFile = System.IO.Path.GetTempFileName();

                        // The XML declares UTF-16, so it must be written as UTF-16 (Encoding.Unicode), not UTF-8
                        File.WriteAllText(tempXmlFile, taskXml, System.Text.Encoding.Unicode);

                        var createStartInfo = new ProcessStartInfo(Helper.GetSystemExecutablePath("schtasks.exe"))
                        {
                            Arguments = string.Format(CultureInfo.InvariantCulture, @"/CREATE /F /TN ""{0}"" /XML ""{1}""", Constants.App.Title, tempXmlFile),
                            CreateNoWindow = true,
                            UseShellExecute = false,
                            WindowStyle = ProcessWindowStyle.Hidden,
                            RedirectStandardError = true
                        };

                        using (var createProcess = Process.Start(createStartInfo))
                        {
                            var errorMessage = createProcess.StandardError.ReadToEnd();
                            createProcess.WaitForExit();

                            if (createProcess.ExitCode == Constants.Windows.SystemErrorCode.ErrorSuccess)
                                isTaskCreated = true;
                            else
                                Logger.Error(string.Format(Localizer.Culture, "XML task creation failed (will attempt fallback). Error: {0}", errorMessage));
                        }
                    }
                    catch (Exception ex)
                    {
                        Logger.Error(string.Format(Localizer.Culture, "An exception occurred during XML task creation (will attempt fallback): {0}", ex.GetMessage()));
                    }
                    finally
                    {
                        if (tempXmlFile != null)
                            Helper.DeleteFile(tempXmlFile);
                    }

                    if (!isTaskCreated)
                    {
                        Logger.Information("Attempting basic fallback method to create startup task.");

                        var createStartInfo = new ProcessStartInfo(Helper.GetSystemExecutablePath("schtasks.exe"))
                        {
                            Arguments = string.Format(CultureInfo.InvariantCulture, @"/CREATE /F /SC ONLOGON /RL HIGHEST /IT /TN ""{0}"" /TR ""\""{1}\"""" /RU ""{2}""", Constants.App.Title, Path, userName),
                            CreateNoWindow = true,
                            UseShellExecute = false,
                            WindowStyle = ProcessWindowStyle.Hidden,
                            RedirectStandardError = true
                        };

                        using (var createProcess = Process.Start(createStartInfo))
                        {
                            var errorMessage = createProcess.StandardError.ReadToEnd();
                            createProcess.WaitForExit();

                            if (createProcess.ExitCode != Constants.Windows.SystemErrorCode.ErrorSuccess)
                                Logger.Error(string.Format(Localizer.Culture, "Fallback task creation also failed for '{0}'. Error: {1}", Constants.App.Title, errorMessage));
                        }
                    }
                }
                else
                {
                    var deleteStartInfo = new ProcessStartInfo(Helper.GetSystemExecutablePath("schtasks.exe"))
                    {
                        Arguments = string.Format(CultureInfo.InvariantCulture, @"/DELETE /F /TN ""{0}""", Constants.App.Title),
                        CreateNoWindow = true,
                        UseShellExecute = false,
                        WindowStyle = ProcessWindowStyle.Hidden
                    };

                    using (var deleteProcess = Process.Start(deleteStartInfo))
                    {
                        deleteProcess.WaitForExit();
                    }
                }
            }
            catch (Exception e)
            {
                Logger.Error(string.Format(Localizer.Culture, "An error occurred while managing the scheduled task for app startup. Error: {0}", e.GetMessage()));
            }
        }

        /// <summary>
        /// Sets the app priority for the Windows
        /// </summary>
        public static void SetPriority(Enums.Priority priority)
        {
            bool priorityBoostEnabled;
            ProcessPriorityClass processPriorityClass;
            ThreadPriority threadPriority;
            ThreadPriorityLevel threadPriorityLevel;

            switch (priority)
            {
                case Enums.Priority.Low:
                    priorityBoostEnabled = false;
                    processPriorityClass = ProcessPriorityClass.Idle;
                    threadPriority = ThreadPriority.Lowest;
                    threadPriorityLevel = ThreadPriorityLevel.Idle;
                    break;

                case Enums.Priority.Normal:
                    priorityBoostEnabled = true;
                    processPriorityClass = ProcessPriorityClass.Normal;
                    threadPriority = ThreadPriority.Normal;
                    threadPriorityLevel = ThreadPriorityLevel.Normal;
                    break;

                case Enums.Priority.High:
                    priorityBoostEnabled = true;
                    processPriorityClass = ProcessPriorityClass.High;
                    threadPriority = ThreadPriority.Highest;
                    threadPriorityLevel = ThreadPriorityLevel.Highest;
                    break;

                default:
                    throw new NotImplementedException();
            }

            try
            {
                Thread.CurrentThread.Priority = threadPriority;
            }
            catch
            {
                // ignored
            }

            try
            {
                using (var process = Process.GetCurrentProcess())
                {
                    try
                    {
                        process.PriorityBoostEnabled = priorityBoostEnabled;
                    }
                    catch
                    {
                        // ignored
                    }

                    try
                    {
                        process.PriorityClass = processPriorityClass;
                    }
                    catch
                    {
                        // ignored
                    }

                    foreach (ProcessThread thread in process.Threads)
                    {
                        try
                        {
                            thread.PriorityBoostEnabled = priorityBoostEnabled;
                        }
                        catch
                        {
                            // ignored
                        }

                        try
                        {
                            thread.PriorityLevel = threadPriorityLevel;
                        }
                        catch
                        {
                            // ignored
                        }
                    }
                }
            }
            catch
            {
                // ignored
            }

            // Efficiency mode (Windows 11 EcoQoS) while idling on low priority. No-op on older Windows versions
            Helper.SetEfficiencyMode(priority == Enums.Priority.Low);
        }

        /// <summary>
        /// Shows a dialog
        /// </summary>
        /// <param name="exception">Exception</param>
        /// <param name="message">The message.</param>
        private void ShowDialog(Exception exception, string message = null)
        {
            ShowDialog(message ?? exception.GetMessage(), MessageBoxButton.OK, MessageBoxImage.Error);
        }

        /// <summary>
        /// Shows the dialog.
        /// </summary>
        /// <param name="message">The message.</param>
        /// <param name="button">The button.</param>
        /// <param name="icon">The icon.</param>
        /// <param name="defaultResult">The default result.</param>
        /// <param name="options">The options.</param>
        private void ShowDialog(string message, MessageBoxButton button = MessageBoxButton.OK, MessageBoxImage icon = MessageBoxImage.None, MessageBoxResult defaultResult = MessageBoxResult.OK, System.Windows.MessageBoxOptions options = System.Windows.MessageBoxOptions.None)
        {
            try
            {
                System.Windows.MessageBox.Show(message, Constants.App.Title, button, icon, defaultResult, options);
            }
            catch
            {
                // ignored
            }
        }

        /// <summary>
        /// Starts a one-shot timer that force-exits the process if a graceful shutdown has not finished in time.
        /// It runs on a thread pool thread, so it still fires when the UI thread is stuck.
        /// Environment.Exit still raises ProcessExit, so the normal exit cleanup (and a pending update) still runs.
        /// </summary>
        private static void ArmShutdownWatchdog()
        {
            if (Interlocked.CompareExchange(ref _shutdownWatchdogArmed, 1, 0) != 0)
                return;

            try
            {
                // A dedicated background thread (not a thread pool timer) so pool starvation cannot delay it.
                // It dies with the process when the graceful shutdown completes in time.
                var watchdog = new Thread(() =>
                {
                    Thread.Sleep(ShutdownWatchdogTimeout);

                    // Stage 2 is armed first: if Environment.Exit (or the log below) hangs too, terminate the process
                    var killer = new Thread(() =>
                    {
                        Thread.Sleep(ShutdownWatchdogKillTimeout);

                        try
                        {
                            using (var process = Process.GetCurrentProcess())
                                process.Kill();
                        }
                        catch
                        {
                            // ignored
                        }
                    }) { IsBackground = true, Name = "ShutdownWatchdogKill" };

                    killer.Start();

                    try
                    {
                        Logger.Warning("Graceful shutdown did not complete in time. Forcing exit.");
                    }
                    catch
                    {
                        // ignored
                    }

                    // Raises ProcessExit, so the normal exit cleanup (and a pending update) still runs
                    Environment.Exit(Constants.Windows.SystemErrorCode.ErrorSuccess);
                }) { IsBackground = true, Name = "ShutdownWatchdog" };

                watchdog.Start();
            }
            catch
            {
                // ignored
            }
        }

        /// <summary>
        /// Shuts down the app
        /// </summary>
        /// <param name="force">if set to <c>true</c> [force].</param>
        public static void Shutdown(bool force = false)
        {
            try
            {
                if (force)
                {
                    Environment.Exit(Constants.Windows.SystemErrorCode.ErrorSuccess);
                    return;
                }

                // If the graceful shutdown stalls (e.g. the UI thread is blocked), force the exit instead of
                // leaving a process that only Task Manager can end
                ArmShutdownWatchdog();

                // Application.Shutdown must run on the UI thread. Callers such as the updater run on
                // background threads, where calling it directly throws and ends in a hard Environment.Exit.
                var app = Current;

                if (app == null || app.Dispatcher == null)
                {
                    Environment.Exit(Constants.Windows.SystemErrorCode.ErrorSuccess);
                    return;
                }

                if (app.Dispatcher.CheckAccess())
                {
                    app.Shutdown();
                    return;
                }

                app.Dispatcher.BeginInvoke((Action)(() =>
                {
                    try
                    {
                        app.Shutdown();
                    }
                    catch
                    {
                        Environment.Exit(Constants.Windows.SystemErrorCode.ErrorSuccess);
                    }
                }));
            }
            catch
            {
                Environment.Exit(Constants.Windows.SystemErrorCode.ErrorSuccess);
            }
        }

        #endregion

        #region Classes

        /// <summary>
        /// Trace listener that only records whether an error was logged (used for the headless optimization exit code)
        /// </summary>
        private sealed class ErrorTraceListener : TraceListener
        {
            public bool HasErrors { get; private set; }

            public override void TraceEvent(TraceEventCache eventCache, string source, TraceEventType eventType, int id, string message)
            {
                if (eventType == TraceEventType.Error || eventType == TraceEventType.Critical)
                    HasErrors = true;
            }

            public override void TraceEvent(TraceEventCache eventCache, string source, TraceEventType eventType, int id, string format, params object[] args)
            {
                if (eventType == TraceEventType.Error || eventType == TraceEventType.Critical)
                    HasErrors = true;
            }

            public override void Write(string message)
            {
                // ignored
            }

            public override void WriteLine(string message)
            {
                // ignored
            }
        }

        #endregion
    }
}
