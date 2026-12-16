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
        }

        /// <summary>
        /// Method specifies what code to execute each time a service is stopped. Here it configures parameters for the timer
        /// </summary>
        protected override void OnStop()
        {
            _timer.Stop();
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
                OptimizeIfNeeded();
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
        private void OptimizeIfNeeded()
        {
            // Settings (reloaded on every check so changes made in the app apply without restarting the service; it is a cheap registry read)
            Settings.Load();

            // App priority
            App.SetPriority(Settings.RunOnPriority);

            // Update memory info
            _computer.Memory = _computerService.Memory;

            // Hard page fault rate since the previous check (automatic runs skip the working set while apps page in)
            HardFaultMonitor.Sample();

            // Paused (/Pause, tray menu): no automatic optimizations. The started apps are still read, so they do not trigger one when it resumes
            if (AutoOptimizationPause.IsPaused())
            {
                _processStartMonitor.Check();
                return;
            }

            // Interval | Memory usage (same policy as the app)
            var reason = OptimizationPolicy.GetDueReason(_computer.Memory, _lastAutoOptimizationByInterval, _lastAutoOptimizationByMemoryUsage);
            var startedProcess = _processStartMonitor.Check();

            if (!reason.HasValue && startedProcess != null)
            {
                Logger.Debug("Automatic optimization: " + startedProcess + " started");
                reason = Enums.Memory.Optimization.Reason.ProcessStart;
            }

            if (!reason.HasValue)
                return;

            var areas = OptimizationPolicy.GetMemoryAreas(reason.Value, Settings.MemoryAreas, _computer.Memory);

            if (areas != Enums.Memory.Areas.None)
            {
                var availableBefore = _computer.Memory.Physical.Free.Bytes;

                using (Helper.SuspendEfficiencyMode())
                    _computerService.Optimize(reason.Value, areas);

                // Runs that free little back off the memory usage check
                _computer.Memory = _computerService.Memory;
                OptimizationPolicy.RecordOptimizationResult(reason.Value, _computer.Memory.Physical.Free.Bytes - availableBefore);
            }

            if (reason.Value == Enums.Memory.Optimization.Reason.Schedule)
                _lastAutoOptimizationByInterval = DateTimeOffset.Now;
            else if (reason.Value == Enums.Memory.Optimization.Reason.LowMemory)
                _lastAutoOptimizationByMemoryUsage = DateTimeOffset.Now;
        }
    }
}
