using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security;
using System.Security.Principal;
using System.ServiceProcess;
using System.Threading;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Input;
using System.Windows.Threading;

namespace RamSweep
{
    /// <summary>
    /// RamSweep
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
        private static bool _releasingMainWindow;
        private static bool _shutdownRequested;
        private static Window _currentMainWindow;
        private DispatcherTimer _releaseMainWindowTimer;

        /// <summary>
        /// How long the main window stays in memory after it is hidden in the notification area. Then it is closed and created again
        /// the next time it is opened: a hidden WPF window keeps its whole visual tree and render resources (tens of MB).
        /// </summary>
        internal static readonly TimeSpan ReleaseMainWindowDelay = TimeSpan.FromSeconds(30);
        private const int ShutdownWatchdogTimeout = 10000; // ms before forcing Environment.Exit
        private const int ShutdownWatchdogKillTimeout = 5000; // ms before terminating the process if Environment.Exit hangs
        private static int _shutdownWatchdogArmed;
        private static int _processExitHandled;
        private static EventWaitHandle _showEvent;
        private static RegisteredWaitHandle _showEventRegistration;
        private static EventWaitHandle _pauseChangedEvent;
        private static RegisteredWaitHandle _pauseChangedEventRegistration;
        private const string ShowEventName = @"Local\RamSweep.Show"; // Signaled by a second instance to show the main window

        #endregion

        #region Constructors

        /// <summary>
        /// Initializes a new instance of the <see cref="App" /> class.
        /// </summary>
        public App()
        {
#if NETFRAMEWORK
            FrameworkCheck.Ensure();
#endif
            InitializeHandlers();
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
        /// Started by the tray process with /Window: the tray shows the notification area icon, so this instance shows only
        /// its window (never hidden in the notification area) and ends when it closes.
        /// </summary>
        public static bool IsWindowMode { get; private set; }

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
                // Give back what the efficiency mode took from other apps, before the log closes
                try
                {
                    if (!IsWindowMode) BackgroundEfficiency.Current.RestoreAll(true);
                }
                catch
                {
                    // ignored
                }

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

        /// <summary>
        /// Sets the log level and subscribes the process and dispatcher handlers.
        /// Kept out of the constructor so the JIT compiles nothing else before <c>FrameworkCheck.Ensure</c> has run.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private void InitializeHandlers()
        {
            // Log
            Logger.Level = IsInDebugMode ? Enums.Log.Levels.Debug : Enums.Log.Levels.Information;

            // Events
            AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
            AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
            Dispatcher.UnhandledException += OnDispatcherUnhandledException;
            SessionEnding += OnSessionEnding;
        }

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
        /// Reports what an optimization would do without changing anything (/DryRun, /DryRun:Manual), combined with /Optimize:areas.
        /// </summary>
        /// <param name="reason">The reason the run simulates.</param>
        /// <param name="memoryAreas">The memory areas. When none, the configured memory areas are used.</param>
        /// <param name="consoleOutput">if set to <c>true</c> the report is also written to the calling console (without /Silent).</param>
        /// <param name="hasInvalidMemoryArea">if set to <c>true</c> an invalid memory area was passed.</param>
        /// <returns>The process exit code: 0 on success; otherwise, 1.</returns>
        private static int DryRunHeadless(Enums.Memory.Optimization.Reason reason, Enums.Memory.Areas memoryAreas, bool consoleOutput, bool hasInvalidMemoryArea)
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

            try
            {
                // Logged as one entry (and written to the console, when there is one); nothing is optimized
                Logger.Information(DependencyInjection.Container.Resolve<IComputerService>().GetDryRunReport(reason, memoryAreas));
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return failure;
            }

            return success;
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
            using var listener = new ErrorTraceListener();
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
        /// Listens for /Pause and /Resume run from the command line, so this instance refreshes its pause state right away.
        /// (The pause itself is read from the registry, so it is honored even if this signal is missed.)
        /// </summary>
        private void RegisterPauseChangedEvent()
        {
            try
            {
                _pauseChangedEvent = new EventWaitHandle(false, EventResetMode.AutoReset, AutoOptimizationPause.ChangedEventName);
                _pauseChangedEventRegistration = ThreadPool.RegisterWaitForSingleObject(_pauseChangedEvent, (state, timedOut) =>
                {
                    try
                    {
                        Dispatcher.BeginInvoke((Action)AutoOptimizationPause.OnChanged);
                    }
                    catch
                    {
                        // ignored
                    }
                }, null, Timeout.Infinite, false);
            }
            catch (Exception e)
            {
                Logger.Debug("Failed to register the pause event: " + e.GetMessage());
            }
        }

        /// <summary>
        /// Applies /Pause[:minutes] or /Resume.
        /// </summary>
        /// <param name="commandLine">The command line.</param>
        /// <returns>The process exit code: 0 on success; otherwise, 1.</returns>
        private static int ApplyPauseCommand(CommandLine commandLine)
        {
            Logger.EnableConsoleOutput();

            if (commandLine.StartupType == Enums.StartupType.Resume)
            {
                AutoOptimizationPause.Resume();
                AutoOptimizationPause.SignalRunningInstance();
                Logger.Information(Localizer.String.AutoOptimizationResumed);

                return 0;
            }

            if (commandLine.HasInvalidPauseMinutes)
            {
                Logger.Error(string.Format(CultureInfo.InvariantCulture, "Invalid pause. Use /Pause or /Pause:minutes (1 to {0}).", AutoOptimizationPause.MaxMinutes));
                return 1;
            }

            var until = AutoOptimizationPause.Pause(commandLine.PauseMinutes);

            if (!until.HasValue)
            {
                Logger.Error("Failed to pause the automatic optimization.");
                return 1;
            }

            AutoOptimizationPause.SignalRunningInstance();
            Logger.Information(string.Format(Localizer.Culture, Localizer.String.AutoOptimizationPausedUntil, AutoOptimizationPause.FormatUntil(until.Value.ToLocalTime(), DateTime.Now, Localizer.Culture)));

            return 0;
        }

        /// <summary>
        /// Shows, restores and activates the main window (a notification that asks something was clicked).
        /// </summary>
        internal static void ShowMainWindowFromNotification()
        {
            var app = Current as App;

            if (app != null)
                app.ShowMainWindow();
        }

        /// <summary>
        /// Shows, restores and activates the main window (second instance launched).
        /// </summary>
        private void ShowMainWindow()
        {
            lock (_showHidelock)
            {
                if (_shutdownRequested || Dispatcher.HasShutdownStarted)
                    return;

                if (MainWindow == null)
                    MainWindow = CreateMainWindow();

                ShowAndActivateMainWindow();
            }
        }

        /// <summary>
        /// Shows, restores and activates the main window. When Windows rejects the window (for example its handle is no longer valid
        /// after the session changes, as in Parallels Coherence mode: upstream issue #175), the window is replaced by a new one
        /// instead of staying unusable. Call it while holding <see cref="_showHidelock" />.
        /// </summary>
        private void ShowAndActivateMainWindow()
        {
            try
            {
                ShowAndActivate(MainWindow);
            }
            catch (Exception e) when (IsBrokenWindowException(e))
            {
                Logger.Warning("The main window could not be shown and is created again: " + e.GetMessage());

                RecreateMainWindow();
                ShowAndActivate(MainWindow);
            }
        }

        /// <summary>
        /// Shows, restores and activates the specified window.
        /// </summary>
        /// <param name="window">The window.</param>
        private static void ShowAndActivate(Window window)
        {
            // Restore before showing, so a minimized window does not appear minimized and then animate
            if (window.WindowState == WindowState.Minimized)
                window.WindowState = WindowState.Normal;

            window.Show();

            window.ShowInTaskbar = true;
            window.Activate();
            window.Focus();

            window.SetCurrentValue(Window.TopmostProperty, true);
            window.SetCurrentValue(Window.TopmostProperty, Settings.AlwaysOnTop);
        }

        /// <summary>
        /// Determines whether the exception means the window itself is no longer usable, so a new window can fix it.
        /// </summary>
        /// <param name="exception">The exception thrown while showing the window.</param>
        /// <returns><c>true</c> if a new window should be created; otherwise, <c>false</c>.</returns>
        internal static bool IsBrokenWindowException(Exception exception)
        {
            // ArgumentException: invalid window handle or placement; InvalidOperationException: the window was already closed;
            // Win32Exception: the native window could not be shown
            return exception is ArgumentException or InvalidOperationException or Win32Exception;
        }

        /// <summary>
        /// Replaces the main window with a new one.
        /// </summary>
        private void RecreateMainWindow()
        {
            var oldWindow = MainWindow;

            // Create the new window first: closing the only window before that would shut the app down (ShutdownMode.OnLastWindowClose)
            MainWindow = CreateMainWindow();

            if (oldWindow == null)
                return;

            try
            {
                oldWindow.Close();
            }
            catch (Exception e)
            {
                Logger.Debug(e, "The broken main window could not be closed.");
            }
        }

        /// <summary>
        /// Asks the running instance to show its main window.
        /// </summary>
        /// <returns><c>true</c> if the running instance was signaled; otherwise, <c>false</c>.</returns>
        /// <summary>
        /// Starts the tray (rust/tray) next to the app and has it open the window; the tray stays in the notification area.
        /// </summary>
        /// <param name="arguments">Passed on to the window (the version after an update, which also opens it).</param>
        /// <returns><c>true</c> if the tray was started; <c>false</c> to run the app as before (no tray next to it).</returns>
        private static bool StartTray(string arguments)
        {
            var tray = StartupTask.GetTaskPath(Path);

            if (string.Equals(tray, Path, StringComparison.OrdinalIgnoreCase))
                return false;

            try
            {
                // Start minimized (also the startup task of 3.0 and earlier, which runs the app): the tray alone, as the app stayed in the notification area
                using (var process = Process.Start(new ProcessStartInfo(tray, Settings.StartMinimized && arguments.Length == 0 ? string.Empty : ("/Window " + arguments).Trim()) { UseShellExecute = false }))
                {
                    if (process == null)
                        return false;

                    // The window the tray opens takes the single-instance mutex, so this run lets it go before waiting
                    ReleaseSingleInstance();

                    // A tray that closes at once with an error (it would leave nothing in the notification area): run the app as before
                    if (!process.WaitForExit(TrayStartCheckMilliseconds) || process.ExitCode == 0)
                        return true;

                    Logger.Error(string.Format(CultureInfo.InvariantCulture, "The tray closed when it started (exit code 0x{0:X8}); RamSweep runs without it.", process.ExitCode));

                    // Unless another RamSweep started meanwhile
                    bool createdNew;
                    _mutex = new Mutex(true, Constants.App.Id, out createdNew);

                    return !createdNew;
                }
            }
            catch (Exception e)
            {
                Logger.Warning(e.GetMessage());
                return false;
            }
        }

        private const int TrayStartCheckMilliseconds = 3000;

        /// <summary>
        /// Releases the single-instance mutex this run holds.
        /// </summary>
        private static void ReleaseSingleInstance()
        {
            if (_mutex == null)
                return;

            try
            {
                _mutex.ReleaseMutex();
            }
            catch
            {
                // ignored
            }

            _mutex.Dispose();
            _mutex = null;
        }

        private static bool SignalRunningInstance()
        {
            try
            {
                using var showEvent = EventWaitHandle.OpenExisting(ShowEventName);
                // This process owns the foreground (just launched), so it can hand it to the running instance
                NativeMethods.AllowSetForegroundWindow(Constants.Windows.ShowWindow.AllowSetForegroundWindowAny);

                return showEvent.Set();
            }
            catch
            {
                return false;
            }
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
        /// Called when the user signs out or Windows shuts down.
        /// </summary>
        /// <param name="sender">The sender.</param>
        /// <param name="e">The <see cref="SessionEndingCancelEventArgs" /> instance containing the event data.</param>
        private static void OnSessionEnding(object sender, SessionEndingCancelEventArgs e)
        {
            // Sign out or shut down: give back what the efficiency mode took from other apps, and demote nothing more
            if (!IsWindowMode) BackgroundEfficiency.Current.RestoreAll(true);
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
                        if (_shutdownRequested || Dispatcher.HasShutdownStarted)
                            return;

                        // Released while hidden: create it again
                        if (MainWindow == null)
                            MainWindow = CreateMainWindow();

                        if (MainWindow.OwnedWindows.Cast<View>().Any(window => window != null && window.IsDialog))
                        {
                            MainWindow.Activate();
                            MainWindow.SetCurrentValue(Window.TopmostProperty, true);
                            MainWindow.SetCurrentValue(Window.TopmostProperty, Settings.AlwaysOnTop);

                            return;
                        }

                        // A minimized window is still Visible, so restore it instead of hiding it
                        if (MainWindow.Visibility != Visibility.Visible || MainWindow.WindowState == WindowState.Minimized)
                        {
                            ShowAndActivateMainWindow();

                            // Focus the Optimize button when restoring from notification area
                            MainWindow.Dispatcher.BeginInvoke((Action)(() =>
                            {
                                if (MainWindow is MainWindow mainWindow)
                                {
                                    if (mainWindow.FindName("Optimize") is UIElement optimizeButton)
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

                            // Only when hiding: trimming a window that is painting for the first time makes it stutter
                            ReleaseMemory();
                        }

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

                var commandLine = CommandLine.Parse(startupEvent != null ? startupEvent.Args : null, Version);

                startupType = commandLine.StartupType;
                IsWindowMode = commandLine.IsWindow;

                // Running elevated: an exe updated by 3.0.34 or earlier still has the download folder's permissions
                if (startupType == Enums.StartupType.App)
                    Updater.RepairUpdatedFileAccess(Path);

                if (commandLine.IsVersionUpdate)
                    _notifications.Add(string.Format(Localizer.Culture, Localizer.String.UpdatedToVersion, string.Format(Localizer.Culture, Constants.App.VersionFormat, Version.Major, Version.Minor, Version.Build)));

                // Update to the latest version (UI mode only: never in service, install, uninstall, reset or headless runs)
                if (startupType == Enums.StartupType.App && !_isRunning)
                    Updater.Update(commandLine.Arguments);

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

                        // The tray travels inside the app: write it next to it (new or updated) before starting it
                        if (!IsWindowMode)
                            Updater.ExtractTray(Path);

                        // With the tray next to the app, the tray is what stays running: it opens this window on demand
                        // (and applies the chosen preset again when it starts). After an update it passes the version on to the window
                        if (!IsWindowMode && StartTray(commandLine.IsVersionUpdate ? "/" + Version : string.Empty))
                        {
                            Shutdown(true);
                            return;
                        }

                        // No tray: this run starts RamSweep, so hand-made changes to the chosen preset end here
                        if (!IsWindowMode)
                            PresetStore.RestoreChosen();

                        // Efficiency mode: give back what a previous run left demoted (it crashed or was killed).
                        // In window mode the tray demotes and restores: the window must not undo it
                        if (!IsWindowMode)
                            BackgroundEfficiency.Current.RestoreAll();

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

                        // The app ends with App.Shutdown, not with its last window: the main window is closed while hidden in the notification area
                        ShutdownMode = ShutdownMode.OnExplicitShutdown;

                        // Software rendering: the GPU path keeps about 30 MB of Direct3D memory for the whole life of the process, even after the window
                        // is closed, and this small window does not need it. Set before the first window is created.
                        System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;

                        var mainWindow = CreateMainWindow();

                        MainWindow = mainWindow;

                        // Window mode: opened from the tray to be seen
                        if (Settings.StartMinimized && !IsWindowMode)
                            ScheduleMainWindowRelease();
                        else
                        {
                            mainWindow.Show();
                            mainWindow.Activate();
                            mainWindow.Focus();
                            mainWindow.SetCurrentValue(Window.TopmostProperty, true);
                            mainWindow.SetCurrentValue(Window.TopmostProperty, Settings.AlwaysOnTop);
                        }

                        // Single instance: a second launch signals this instance to show the main window
                        RegisterShowEvent();
                        RegisterPauseChangedEvent();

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

                    case Enums.StartupType.RestorePreset:
                        // Headless, run by the tray when it starts
                        PresetStore.RestoreChosen();
                        Environment.Exit(Constants.Windows.SystemErrorCode.ErrorSuccess);
                        break;

                    case Enums.StartupType.Pause:
                    case Enums.StartupType.Resume:
                        // Headless: works with or without a running instance, which is signaled to refresh its pause state
                        Environment.Exit(ApplyPauseCommand(commandLine));
                        break;

                    case Enums.StartupType.Silent:
                        // Headless: no main window, notification area icon or notification. Exit code 0 (success) or 1 (failure)
                        Environment.Exit(commandLine.IsDryRun
                            ? DryRunHeadless(commandLine.DryRunReason, commandLine.MemoryAreas, !commandLine.IsSilent, commandLine.HasInvalidMemoryArea)
                            : OptimizeHeadless(commandLine.MemoryAreas, commandLine.IsOptimize && !commandLine.IsSilent, commandLine.HasInvalidMemoryArea));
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
            if (e.ExceptionObject is Exception exception)
                Logger.Error(exception);
            else
                Logger.Error(Convert.ToString(e.ExceptionObject, CultureInfo.InvariantCulture));

            // Best effort: the process is going down, so give back what the efficiency mode took from other apps
            // (whatever cannot be restored now stays stored and is restored on the next start)
            if (e.IsTerminating && !IsWindowMode)
                BackgroundEfficiency.Current.RestoreAll(true);
        }

        /// <summary>
        /// Creates a main window that frees its memory a while after it is hidden in the notification area (see <see cref="ReleaseMainWindowDelay" />).
        /// </summary>
        /// <returns>The window.</returns>
        private MainWindow CreateMainWindow()
        {
            var window = new MainWindow();

            window.IsVisibleChanged += OnMainWindowVisibleChanged;
            window.Closed += OnMainWindowClosed;

            _currentMainWindow = window;

            return window;
        }

        /// <summary>
        /// Starts (hidden) or stops (shown) the countdown that releases the main window.
        /// </summary>
        private void OnMainWindowVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (!ReferenceEquals(sender, _currentMainWindow))
                return;

            if (e.NewValue is true)
                _releaseMainWindowTimer?.Stop();
            else
                ScheduleMainWindowRelease();
        }

        /// <summary>
        /// The user closed the main window itself (for example with Alt+F4): the app ends, as it did before the window could be released.
        /// </summary>
        private void OnMainWindowClosed(object sender, EventArgs e)
        {
            if (sender is Window window)
            {
                window.IsVisibleChanged -= OnMainWindowVisibleChanged;
                window.Closed -= OnMainWindowClosed;
            }

            // Compared with the window this app made current (not Application.MainWindow, which a closing window may already have cleared)
            if (_releasingMainWindow || _shutdownRequested || !ReferenceEquals(sender, _currentMainWindow))
                return;

            Shutdown();
        }

        /// <summary>
        /// Releases the main window after <see cref="ReleaseMainWindowDelay" />, unless it is shown again before.
        /// </summary>
        private void ScheduleMainWindowRelease()
        {
            if (_releaseMainWindowTimer == null)
            {
                _releaseMainWindowTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = ReleaseMainWindowDelay };
                _releaseMainWindowTimer.Tick += (sender, e) =>
                {
                    _releaseMainWindowTimer.Stop();
                    ReleaseMainWindow();
                };
            }

            _releaseMainWindowTimer.Stop();
            _releaseMainWindowTimer.Start();
        }

        /// <summary>
        /// Closes the hidden main window and gives its memory back. The view model keeps running (automatic optimization, tray icon, hotkey)
        /// and the next click on the tray icon creates a new window. Kept while it shows a dialog or holds a question for the user.
        /// </summary>
        private void ReleaseMainWindow()
        {
            lock (_showHidelock)
            {
                if (_shutdownRequested || MainWindow is not MainWindow window || window.IsVisible || !window.CanBeReleased)
                    return;

                _releasingMainWindow = true;

                try
                {
                    // Close first: if it fails, the window stays the main window instead of living on unreferenced
                    window.Close();

                    _currentMainWindow = null;
                    MainWindow = null;
                }
                catch (Exception e)
                {
                    Logger.Debug(e, "The hidden main window could not be closed.");

                    return;
                }
                finally
                {
                    _releasingMainWindow = false;
                }
            }

            // After the dispatcher has finished tearing the window down, so the collection can free it
            Dispatcher.BeginInvoke((Action)ReleaseMemory, DispatcherPriority.ApplicationIdle);
        }

        /// <summary>
        /// Releases the app memory
        /// </summary>
        public static void ReleaseMemory()
        {
            // Garbage Collector
            // One forced, compacting collection. It never waits for pending finalizers: that wait has no timeout,
            // so a single finalizer that blocks would freeze the caller (the UI thread on a tray icon click, or an optimization).
            // Objects with finalizers are freed by the next collection instead.
            try
            {
                // The large object heap is not compacted by default; compact it once so its free space can be returned
                System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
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
            StartupTask.Set(enable);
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
                using var process = Process.GetCurrentProcess();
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
            _shutdownRequested = true;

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
