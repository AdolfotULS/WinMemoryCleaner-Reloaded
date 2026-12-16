#nullable enable
using System;

namespace RamSweep
{
    /// <summary>
    /// Automatic optimization policy shared by the app (<see cref="MainViewModel" />) and the Windows service (<see cref="WinService" />)
    /// </summary>
    public static class OptimizationPolicy
    {
        private const long BytesPerGigabyte = 1024L * 1024L * 1024L;
        private const string ForegroundProcessUntilValueName = "ForegroundProcessUntil";
        private const string ForegroundProcessValueName = "ForegroundProcess";
        private const string UserBusyUntilValueName = "UserBusyUntil";
        private static readonly TimeSpan UserBusyExpiration = TimeSpan.FromMinutes(3);

        // SHQueryUserNotificationState states
        private const int QunsBusy = 2;
        private const int QunsPresentationMode = 4;
        private const int QunsRunningD3DFullScreen = 3;

        /// <summary>
        /// Gets the reason of the automatic optimization that is due, if any.
        /// </summary>
        /// <param name="memory">The current memory info.</param>
        /// <param name="lastByInterval">The last automatic optimization by interval.</param>
        /// <param name="lastByMemoryUsage">The last automatic optimization by memory usage.</param>
        /// <returns>The reason (<see cref="Enums.Memory.Optimization.Reason.Schedule" /> or <see cref="Enums.Memory.Optimization.Reason.LowMemory" />), or <c>null</c> when nothing is due.</returns>
        public static Enums.Memory.Optimization.Reason? GetDueReason(Memory? memory, DateTimeOffset lastByInterval, DateTimeOffset lastByMemoryUsage)
        {
            Enums.Memory.Optimization.Reason? reason = null;
            var now = DateTimeOffset.Now;

            // Interval
            if (Settings.AutoOptimizationInterval > 0 &&
                now.Subtract(lastByInterval).TotalHours >= Settings.AutoOptimizationInterval)
            {
                reason = Enums.Memory.Optimization.Reason.Schedule;
            }
            // Memory usage
            else if (Settings.AutoOptimizationMemoryUsage > 0 &&
                memory != null &&
                memory.Physical.Free.Percentage < Settings.AutoOptimizationMemoryUsage &&
                now.Subtract(lastByMemoryUsage).TotalMinutes >= Constants.App.AutoOptimizationMemoryUsageInterval)
            {
                reason = Enums.Memory.Optimization.Reason.LowMemory;
            }

            // Fullscreen app/game: postpone (the timestamps are not updated, so it runs once the user is done)
            if (reason.HasValue && Settings.SkipAutoOptimizationOnFullScreen && (IsUserBusy() || IsPublishedUserBusy()))
            {
                Logger.Debug("Automatic optimization postponed: a fullscreen app is running");
                return null;
            }

            return reason;
        }

        /// <summary>
        /// Gets the memory areas to optimize. For automatic optimizations, the standby list areas are skipped while the standby list
        /// is not larger than <see cref="Settings.StandbyListThreshold" /> GB (0 = always). Manual optimizations use every selected area.
        /// </summary>
        /// <param name="reason">The optimization reason.</param>
        /// <param name="areas">The selected memory areas.</param>
        /// <param name="memory">The current memory info.</param>
        /// <returns>The memory areas to optimize.</returns>
        public static Enums.Memory.Areas GetMemoryAreas(Enums.Memory.Optimization.Reason reason, Enums.Memory.Areas areas, Memory? memory)
        {
            const Enums.Memory.Areas standbyListAreas = Enums.Memory.Areas.StandbyList | Enums.Memory.Areas.StandbyListLowPriority;

            var threshold = Settings.StandbyListThreshold;

            if (reason == Enums.Memory.Optimization.Reason.Manual || threshold <= 0 || (areas & standbyListAreas) == 0)
                return areas;

            var standbyListBytes = memory != null && memory.StandbyList != null ? memory.StandbyList.Bytes : 0;

            // Unknown size (not available on this system): keep the user's selection
            if (standbyListBytes <= 0)
                return areas;

            if (standbyListBytes <= threshold * BytesPerGigabyte)
                areas &= ~standbyListAreas;

            return areas;
        }

        /// <summary>
        /// Publishes the user's busy state (fullscreen app/game) for the Windows service, which runs in session 0 and cannot query it.
        /// The app calls it periodically; the flag expires on its own if the app stops publishing it.
        /// </summary>
        public static void PublishUserBusy()
        {
            try
            {
                using var key = Microsoft.Win32.Registry.LocalMachine.CreateSubKey(Constants.App.Registry.Key.Settings);
                if (key == null)
                    return;

                if (IsUserBusy())
                    key.SetValue(UserBusyUntilValueName, DateTime.UtcNow.Add(UserBusyExpiration).Ticks, Microsoft.Win32.RegistryValueKind.QWord);
                else
                    key.DeleteValue(UserBusyUntilValueName, false);

                var foregroundProcess = Settings.ExcludeForegroundApp ? GetForegroundProcessName() : null;

                if (foregroundProcess != null)
                {
                    key.SetValue(ForegroundProcessValueName, foregroundProcess, Microsoft.Win32.RegistryValueKind.String);
                    key.SetValue(ForegroundProcessUntilValueName, DateTime.UtcNow.Add(UserBusyExpiration).Ticks, Microsoft.Win32.RegistryValueKind.QWord);
                }
                else
                {
                    key.DeleteValue(ForegroundProcessValueName, false);
                    key.DeleteValue(ForegroundProcessUntilValueName, false);
                }
            }
            catch (Exception e)
            {
                Logger.Debug(e);
            }
        }

        /// <summary>
        /// Gets the process whose working set an optimization must leave untouched: the app in use (foreground window),
        /// for automatic optimizations when <see cref="Settings.ExcludeForegroundApp" /> is on. The Windows service, which cannot see
        /// the user's windows, uses the name the app published (<see cref="PublishUserBusy" />).
        /// </summary>
        /// <param name="reason">The optimization reason.</param>
        /// <returns>The process name; <c>null</c> when nothing is excluded.</returns>
        public static string? GetExcludedForegroundProcess(Enums.Memory.Optimization.Reason reason)
        {
            if (!Settings.ExcludeForegroundApp || reason == Enums.Memory.Optimization.Reason.Manual)
                return null;

            return GetForegroundProcessName() ?? GetPublishedForegroundProcessName();
        }

        /// <summary>
        /// Gets the name of the process that owns the foreground window, other than this app.
        /// In the service (session 0) there is no foreground window, so this returns <c>null</c>.
        /// </summary>
        /// <returns>The process name; otherwise, <c>null</c>.</returns>
        public static string? GetForegroundProcessName()
        {
            try
            {
                var window = NativeMethods.GetForegroundWindow();

                if (window == IntPtr.Zero)
                    return null;

                int processId;

                NativeMethods.GetWindowThreadProcessId(window, out processId);

                if (processId <= 0)
                    return null;

                using (var current = System.Diagnostics.Process.GetCurrentProcess())
                {
                    if (processId == current.Id)
                        return null;
                }

                using (var process = System.Diagnostics.Process.GetProcessById(processId))
                    return process.ProcessName;
            }
            catch (Exception e)
            {
                Logger.Debug(e);
                return null;
            }
        }

        private static string? GetPublishedForegroundProcessName()
        {
            try
            {
                using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(Constants.App.Registry.Key.Settings);
                if (key == null)
                    return null;

                var until = key.GetValue(ForegroundProcessUntilValueName);

                if (!(until is long) || DateTime.UtcNow.Ticks >= (long)until)
                    return null;

                return key.GetValue(ForegroundProcessValueName) as string;
            }
            catch (Exception e)
            {
                Logger.Debug(e);
                return null;
            }
        }

        /// <summary>
        /// Determines whether the app published (<see cref="PublishUserBusy" />) that the user is busy and the flag has not expired.
        /// </summary>
        /// <returns><c>true</c> if the user is busy; otherwise, <c>false</c>.</returns>
        public static bool IsPublishedUserBusy()
        {
            try
            {
                using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(Constants.App.Registry.Key.Settings);
                if (key == null)
                    return false;

                var value = key.GetValue(UserBusyUntilValueName);

                if (!(value is long))
                    return false;

                return DateTime.UtcNow.Ticks < (long)value;
            }
            catch (Exception e)
            {
                Logger.Debug(e);
                return false;
            }
        }

        /// <summary>
        /// Gets the share of the total, as a percentage (0 when the total is unknown).
        /// </summary>
        public static double GetPercentage(long part, long total)
        {
            return total > 0 ? part * 100.0 / total : 0;
        }

        /// <summary>
        /// Determines whether a fullscreen app or game, a presentation or a busy fullscreen app is running (SHQueryUserNotificationState).
        /// In the service (session 0) this always returns <c>false</c>.
        /// </summary>
        /// <returns><c>true</c> if the user is busy; otherwise, <c>false</c> (also when the state cannot be queried).</returns>
        public static bool IsUserBusy()
        {
            try
            {
                // Windows Vista or later
                if (Environment.OSVersion.Version.Major < 6)
                    return false;

                int state;

                if (NativeMethods.SHQueryUserNotificationState(out state) != 0)
                    return false;

                return state == QunsBusy || state == QunsRunningD3DFullScreen || state == QunsPresentationMode;
            }
            catch (Exception e)
            {
                Logger.Debug(e);
                return false;
            }
        }
    }
}
