using System;
using System.ServiceProcess;
using System.Threading;
using Timer = System.Timers.Timer;
using ElapsedEventArgs = System.Timers.ElapsedEventArgs;

namespace RamSweep
{
    /// <summary>
    /// RamSweep Service
    /// </summary>
    public class WinService : ServiceBase
    {
        private readonly Computer _computer;
        private readonly IComputerService _computerService;
        private DateTimeOffset _lastAutoOptimizationByInterval = DateTimeOffset.Now;
        private DateTimeOffset _lastAutoOptimizationByMemoryUsage = DateTimeOffset.Now;
        private readonly ProcessStartMonitor _processStartMonitor = new ProcessStartMonitor();
        private readonly Timer _timer = new Timer(60000);
        private int _isRunning;
        private DateTime? _lastPressureEvaluationUtc;
        private CancellationTokenSource _pressureCancellation;
        private Thread _pressureThread;

        /// <summary>
        /// Initializes a new instance of the <see cref="WinService" /> class.
        /// </summary>
        public WinService()
        {
            // App resources
            _computer = new Computer();
            _computerService = DependencyInjection.Container.Resolve<IComputerService>();

            // Service settings
            CanPauseAndContinue = false;
            ServiceName = Constants.App.Name;

            // Timer settings
            _timer.AutoReset = true;
            _timer.Elapsed += OnTimer;
        }

        /// <summary>
        /// Gets a value indicating whether the service is installed.
        /// </summary>
        /// <value>
        ///   <c>true</c> if the service is installed; otherwise, <c>false</c>.
        /// </value>
        public static bool IsInstalled
        {
            get
            {
                return Status != Enums.ServiceStatus.NotInstalled;
            }
        }

        /// <summary>
        /// Gets the status.
        /// </summary>
        /// <value>
        /// The status.
        /// </value>
        public static Enums.ServiceStatus Status
        {
            get
            {
                // Open only this service by name instead of enumerating (and leaking) a ServiceController per installed service.
                // Reading Status throws InvalidOperationException when the service does not exist.
                try
                {
                    using var service = new ServiceController(Constants.App.Name);
                    return (Enums.ServiceStatus)service.Status;
                }
                catch
                {
                    return Enums.ServiceStatus.NotInstalled;
                }
            }
        }

        /// <summary>
        /// Called when debugging the service
        /// </summary>
        /// <param name="args"></param>
        public void OnDebug(string[] args)
        {
            OnStart(args);
            OnTimer(null, null);

            System.Threading.Thread.Sleep(System.Threading.Timeout.Infinite);
        }

        /// <summary>
        /// Method specifies what code to execute each time a service is started. Here it configures parameters for the timer
        /// </summary>
        /// <param name="args"></param>
        protected override void OnStart(string[] args)
        {
            _timer.Start();

            StartPressureWatch();
        }

        /// <summary>
        /// Method specifies what code to execute each time a service is stopped. Here it configures parameters for the timer
        /// </summary>
        protected override void OnStop()
        {
            _timer.Stop();

            StopPressureWatch();
        }

        /// <summary>
        /// Starts a thread that waits for the low memory signal of Windows, so an automatic run by memory usage is considered at once
        /// instead of at the next minute tick.
        /// </summary>
        private void StartPressureWatch()
        {
            try
            {
                var cancellation = new CancellationTokenSource();
                var token = cancellation.Token;

                _pressureCancellation = cancellation;
                _pressureThread = new Thread(() =>
                {
                    using var signal = MemoryPressureSignal.Create();

                    if (!signal.IsAvailable)
                        return;

                    while (!signal.WaitForPeriod(token, TimeSpan.FromHours(1), OnLowMemory))
                    {
                        // The period only bounds a single wait
                    }
                }) { IsBackground = true, Name = "MemoryPressureWatch" };

                _pressureThread.Start();
            }
            catch (Exception ex)
            {
                Logger.Debug(ex);
            }
        }

        /// <summary>
        /// Stops the low memory watch and closes the notification handle.
        /// </summary>
        private void StopPressureWatch()
        {
            try
            {
                if (_pressureCancellation != null)
                    _pressureCancellation.Cancel();

                if (_pressureThread != null)
                    _pressureThread.Join(TimeSpan.FromSeconds(5));

                if (_pressureCancellation != null)
                    _pressureCancellation.Dispose();
            }
            catch (Exception ex)
            {
                Logger.Debug(ex);
            }
            finally
            {
                _pressureCancellation = null;
                _pressureThread = null;
            }
        }

        /// <summary>
        /// Windows signaled low memory: checks the automatic optimization now (same rules as the timer).
        /// </summary>
        private void OnLowMemory()
        {
            var nowUtc = DateTime.UtcNow;

            // The signal stays on while memory is low: no run can be due during the effective cooldown or the pause
            if (!MemoryPressureSignal.ShouldEvaluate(_lastPressureEvaluationUtc, nowUtc, Settings.AutoOptimizationMemoryUsage, _lastAutoOptimizationByMemoryUsage, DateTimeOffset.Now, OptimizationPolicy.LowGainRuns, MemoryPressureSignal.IsSeverePressure, AutoOptimizationPause.IsPaused))
                return;

            _lastPressureEvaluationUtc = nowUtc;

            if (Interlocked.CompareExchange(ref _isRunning, 1, 0) != 0)
                return;

            try
            {
                OptimizeIfNeeded(true);
            }
            catch (Exception ex)
            {
                Logger.Error(ex);
            }
            finally
            {
                Interlocked.Exchange(ref _isRunning, 0);
            }
        }

        /// <summary>
        /// Method specifies what code to execute each time a timer's interval is up
        /// /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void OnTimer(object sender, ElapsedEventArgs e)
        {
            // System.Timers.Timer raises Elapsed on the thread pool even if the previous run is still going
            // (an optimization can take longer than the interval), so skip overlapping runs
            if (Interlocked.CompareExchange(ref _isRunning, 1, 0) != 0)
                return;

            try
            {
                OptimizeIfNeeded(false);
            }
            catch (Exception ex)
            {
                // System.Timers.Timer silently swallows exceptions thrown by Elapsed handlers
                Logger.Error(ex);
            }
            finally
            {
                Interlocked.Exchange(ref _isRunning, 0);
            }
        }

        /// <summary>
        /// Updates the memory info and runs an automatic optimization when its conditions are met
        /// </summary>
        /// <param name="lowMemorySignaled">Whether Windows signaled low memory: then the settings, the priority, the pause (already checked)
        /// and the started apps are left to the timer, and only a due interval or memory usage run starts.</param>
        private void OptimizeIfNeeded(bool lowMemorySignaled)
        {
            if (!lowMemorySignaled)
            {
                // Settings (reloaded on every check so changes made in the app apply without restarting the service; it is a cheap registry read)
                Settings.Load();

                // App priority
                App.SetPriority(Settings.RunOnPriority);
            }

            // Update memory info
            _computer.Memory = _computerService.Memory;

            // Interval | Memory usage (same policy as the app)
            Enums.Memory.Optimization.Reason? reason = null;

            if (lowMemorySignaled)
            {
                reason = OptimizationPolicy.GetDueReason(_computer.Memory, _lastAutoOptimizationByInterval, _lastAutoOptimizationByMemoryUsage, true);

                if (!reason.HasValue)
                    return;

                Logger.Debug("Windows signaled low memory: automatic optimization now");
            }

            // Process activity (CPU time per process), so automatic runs trim only idle processes in the service too
            ProcessActivityTracker.Current.Sample();

            if (!lowMemorySignaled)
            {
                // Paused (/Pause, tray menu): no automatic optimizations. The started apps are still read, so they do not trigger one when it resumes
                if (AutoOptimizationPause.IsPaused())
                {
                    _processStartMonitor.Check();
                    return;
                }

                reason = OptimizationPolicy.GetDueReason(_computer.Memory, _lastAutoOptimizationByInterval, _lastAutoOptimizationByMemoryUsage, false);

                var startedProcess = _processStartMonitor.Check();

                if (!reason.HasValue && startedProcess != null)
                {
                    Logger.Debug("Automatic optimization: " + startedProcess + " started");
                    reason = Enums.Memory.Optimization.Reason.ProcessStart;
                }

                if (!reason.HasValue)
                    return;
            }

            // Hard page fault rate right now (a short window, not the average of the one-minute tick): automatic runs skip the working set while apps page in
            if ((Settings.MemoryAreas & Enums.Memory.Areas.WorkingSet) != 0)
                HardFaultMonitor.Measure(HardFaultMonitor.ShortWindow);

            var areas = OptimizationPolicy.GetMemoryAreas(reason.Value, Settings.MemoryAreas, _computer.Memory);

            // The app republishes its session with the apps in use every minute: when it has expired the list is stale or missing,
            // and without idle information either the service cannot tell what the user is using
            if ((areas & Enums.Memory.Areas.WorkingSet) != 0 &&
                OptimizationPolicy.ShouldSkipUnprotectedWorkingSet(Settings.ExcludeForegroundApp, OptimizationPolicy.GetPublishedSessionId().HasValue, Settings.AutoOptimizationIdleMinutes > 0 && ProcessActivityTracker.Current.IsActive(DateTime.UtcNow)))
            {
                Logger.Debug("Automatic optimization: working set skipped, the app has not published the apps in use and there is no idle information");
                areas &= ~Enums.Memory.Areas.WorkingSet;
            }

            // Nothing left (e.g. deferred by the hard page fault gate): not a run, retried on the next check
            if (!OptimizationPolicy.HasWorkToDo(areas))
                return;

            var availableBefore = _computer.Memory.Physical.Free.Bytes;

            using (Helper.SuspendEfficiencyMode())
                _computerService.Optimize(reason.Value, areas);

            // Runs that free little back off the memory usage check
            _computer.Memory = _computerService.Memory;
            OptimizationPolicy.RecordOptimizationResult(reason.Value, _computer.Memory.Physical.Free.Bytes - availableBefore);

            if (reason.Value == Enums.Memory.Optimization.Reason.Schedule)
                _lastAutoOptimizationByInterval = DateTimeOffset.Now;
            else if (reason.Value == Enums.Memory.Optimization.Reason.LowMemory)
                _lastAutoOptimizationByMemoryUsage = DateTimeOffset.Now;
        }
    }
}
