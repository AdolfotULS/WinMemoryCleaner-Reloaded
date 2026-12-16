#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace RamSweep
{
    /// <summary>
    /// Automatic optimization policy shared by the app (<see cref="MainViewModel" />) and the Windows service (<see cref="WinService" />)
    /// </summary>
    public static class OptimizationPolicy
    {
        private const long BytesPerGigabyte = 1024L * 1024L * 1024L;
        private const long BytesPerMegabyte = 1024L * 1024L;
        private const string ForegroundProcessUntilValueName = "ForegroundProcessUntil";
        private const string ForegroundProcessValueName = "ForegroundProcess";
        private const string AppSessionUntilValueName = "AppSessionUntil";
        private const string AppSessionValueName = "AppSession";
        private const string ProtectedProcessesUntilValueName = "ProtectedProcessesUntil";
        private const string ProtectedProcessesValueName = "ProtectedProcesses";

        /// <summary>
        /// Automatic runs never flush these areas while the safe mode is on: flushing them on a timer is what freezes machines.
        /// </summary>
        internal const Enums.Memory.Areas UnsafeAutomaticAreas = Enums.Memory.Areas.CombinedPageList | Enums.Memory.Areas.ModifiedPageList | Enums.Memory.Areas.RegistryCache;

        /// <summary>
        /// Below this available physical memory the system is under severe pressure.
        /// </summary>
        internal const long SevereAvailableBytes = 512L * BytesPerMegabyte;

        /// <summary>
        /// At or above this physical memory load the system is under severe pressure.
        /// </summary>
        internal const int SevereUsedPercentage = 95;

        /// <summary>
        /// An automatic run that frees less available memory than this is a low-gain run.
        /// </summary>
        internal const long LowGainBytes = 64L * BytesPerMegabyte;

        /// <summary>
        /// The memory usage cooldown grows up to this multiple after consecutive low-gain runs.
        /// </summary>
        internal const int MaxCooldownMultiplier = 4;

        /// <summary>
        /// At or above this hard page fault rate (pages read from disk per second) apps are already paging in: automatic runs do not trim.
        /// </summary>
        internal const double HardFaultsPerSecondThreshold = 1500;

        private static int _lowGainRuns;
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
        /// <param name="lowMemorySignaled">Whether Windows signaled low memory (<see cref="MemoryPressureSignal" />): it meets the memory usage
        /// condition while the memory usage trigger is on; the cooldown, back-off and fullscreen rules still apply.</param>
        /// <returns>The reason (<see cref="Enums.Memory.Optimization.Reason.Schedule" /> or <see cref="Enums.Memory.Optimization.Reason.LowMemory" />), or <c>null</c> when nothing is due.</returns>
        public static Enums.Memory.Optimization.Reason? GetDueReason(Memory? memory, DateTimeOffset lastByInterval, DateTimeOffset lastByMemoryUsage, bool lowMemorySignaled = false)
        {
            return GetDueReason(memory, lastByInterval, lastByMemoryUsage, LowGainRuns, lowMemorySignaled);
        }

        /// <summary>
        /// Gets the reason of the automatic optimization that is due, if any. After consecutive low-gain runs the memory usage
        /// cooldown backs off (see <see cref="GetMemoryUsageCooldown" />).
        /// </summary>
        /// <param name="memory">The current memory info.</param>
        /// <param name="lastByInterval">The last automatic optimization by interval.</param>
        /// <param name="lastByMemoryUsage">The last automatic optimization by memory usage.</param>
        /// <param name="lowGainRuns">The consecutive automatic runs that freed little memory.</param>
        /// <param name="lowMemorySignaled">Whether Windows signaled low memory.</param>
        /// <returns>The reason, or <c>null</c> when nothing is due.</returns>
        internal static Enums.Memory.Optimization.Reason? GetDueReason(Memory? memory, DateTimeOffset lastByInterval, DateTimeOffset lastByMemoryUsage, int lowGainRuns, bool lowMemorySignaled = false)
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
                (lowMemorySignaled || (memory != null && memory.Physical.Free.Percentage < Settings.AutoOptimizationMemoryUsage)) &&
                now.Subtract(lastByMemoryUsage) >= GetMemoryUsageCooldown(Constants.App.AutoOptimizationMemoryUsageInterval, lowGainRuns, IsSevereMemoryPressure(memory)))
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
        /// Gets the memory areas to optimize (see <see cref="GetMemoryAreas(Enums.Memory.Optimization.Reason, Enums.Memory.Areas, Memory, double?)" />),
        /// with the hard page fault rate the app or the service measured last.
        /// </summary>
        /// <param name="reason">The optimization reason.</param>
        /// <param name="areas">The selected memory areas.</param>
        /// <param name="memory">The current memory info.</param>
        /// <returns>The memory areas to optimize.</returns>
        public static Enums.Memory.Areas GetMemoryAreas(Enums.Memory.Optimization.Reason reason, Enums.Memory.Areas areas, Memory? memory)
        {
            return GetMemoryAreas(reason, areas, memory, HardFaultMonitor.GetPagesReadPerSecond());
        }

        /// <summary>
        /// Gets the memory areas to optimize. Manual optimizations use every selected area. Automatic optimizations:
        /// <list type="bullet">
        /// <item>skip the standby list areas while the standby list is not larger than <see cref="Settings.StandbyListThreshold" /> GB (0 = always);</item>
        /// <item>with <see cref="Settings.AutoOptimizationSafeMode" />, never flush the modified page list, the registry cache or the combined page list,
        /// and purge only the low-priority standby list unless the system is under severe pressure (<see cref="IsSevereMemoryPressure" />);</item>
        /// <item>skip the working set while apps are already paging in (<see cref="ShouldDeferWorkingSet" />).</item>
        /// </list>
        /// </summary>
        /// <param name="reason">The optimization reason.</param>
        /// <param name="areas">The selected memory areas.</param>
        /// <param name="memory">The current memory info.</param>
        /// <param name="hardFaultsPerSecond">The hard page fault rate; <c>null</c> when unknown (no gate).</param>
        /// <returns>The memory areas to optimize.</returns>
        internal static Enums.Memory.Areas GetMemoryAreas(Enums.Memory.Optimization.Reason reason, Enums.Memory.Areas areas, Memory? memory, double? hardFaultsPerSecond)
        {
            const Enums.Memory.Areas standbyListAreas = Enums.Memory.Areas.StandbyList | Enums.Memory.Areas.StandbyListLowPriority;

            if (reason == Enums.Memory.Optimization.Reason.Manual)
                return areas;

            // Standby list threshold
            var threshold = Settings.StandbyListThreshold;
            var standbyListBytes = memory != null && memory.StandbyList != null ? memory.StandbyList.Bytes : 0;

            // Unknown size (not available on this system): keep the user's selection
            if (threshold > 0 && (areas & standbyListAreas) != 0 && standbyListBytes > 0 && standbyListBytes <= threshold * BytesPerGigabyte)
                areas &= ~standbyListAreas;

            // Safe mode
            if (Settings.AutoOptimizationSafeMode)
            {
                areas &= ~UnsafeAutomaticAreas;

                if ((areas & Enums.Memory.Areas.StandbyList) != 0 && !IsSevereMemoryPressure(memory))
                    areas = (areas & ~Enums.Memory.Areas.StandbyList) | Enums.Memory.Areas.StandbyListLowPriority;
            }

            // Hard page faults
            if ((areas & Enums.Memory.Areas.WorkingSet) != 0 && ShouldDeferWorkingSet(hardFaultsPerSecond, memory))
            {
                Logger.Debug(string.Format(System.Globalization.CultureInfo.InvariantCulture, "Automatic optimization: working set skipped, {0:0} hard page faults/s", hardFaultsPerSecond));
                areas &= ~Enums.Memory.Areas.WorkingSet;
            }

            return areas;
        }

        /// <summary>
        /// Gets the cooldown between automatic optimizations by memory usage: it doubles after each consecutive low-gain run,
        /// up to <see cref="MaxCooldownMultiplier" /> times, and never backs off under severe pressure.
        /// </summary>
        /// <param name="baseMinutes">The normal cooldown, in minutes.</param>
        /// <param name="lowGainRuns">The consecutive low-gain runs.</param>
        /// <param name="severePressure">Whether the system is under severe pressure.</param>
        internal static TimeSpan GetMemoryUsageCooldown(int baseMinutes, int lowGainRuns, bool severePressure)
        {
            var multiplier = 1;

            if (!severePressure)
            {
                for (var i = 0; i < lowGainRuns && multiplier < MaxCooldownMultiplier; i++)
                    multiplier *= 2;
            }

            return TimeSpan.FromMinutes(Math.Max(0, baseMinutes) * Math.Min(multiplier, MaxCooldownMultiplier));
        }

        /// <summary>
        /// Gets the consecutive low-gain runs after an automatic run: one more when it freed less than <see cref="LowGainBytes" />, otherwise 0.
        /// </summary>
        /// <param name="lowGainRuns">The consecutive low-gain runs before the run.</param>
        /// <param name="availableGainBytes">The available physical memory the run freed (negative if it dropped).</param>
        internal static int GetNextLowGainRuns(int lowGainRuns, long availableGainBytes)
        {
            if (availableGainBytes >= LowGainBytes)
                return 0;

            // Capped: it only needs to reach the maximum multiplier
            return Math.Min(Math.Max(0, lowGainRuns) + 1, 16);
        }

        /// <summary>
        /// Gets the consecutive automatic runs that freed little memory (shared by the app and the service, each in its own process).
        /// </summary>
        public static int LowGainRuns
        {
            get { return Volatile.Read(ref _lowGainRuns); }
        }

        /// <summary>
        /// Records how much available physical memory an optimization freed. Only runs by memory usage count: the back-off
        /// is for the memory usage check, and scheduled or process start runs say nothing about it.
        /// </summary>
        /// <param name="reason">The optimization reason.</param>
        /// <param name="availableGainBytes">The available physical memory it freed (negative if it dropped).</param>
        public static void RecordOptimizationResult(Enums.Memory.Optimization.Reason reason, long availableGainBytes)
        {
            if (reason != Enums.Memory.Optimization.Reason.LowMemory)
                return;

            var lowGainRuns = GetNextLowGainRuns(LowGainRuns, availableGainBytes);

            Volatile.Write(ref _lowGainRuns, lowGainRuns);

            if (lowGainRuns > 0)
                Logger.Debug(string.Format(System.Globalization.CultureInfo.InvariantCulture, "Automatic optimization freed {0} MB: {1} low-gain run(s) in a row, the memory usage check backs off", availableGainBytes / BytesPerMegabyte, lowGainRuns));
        }

        /// <summary>
        /// Resets the low-gain run count (tests).
        /// </summary>
        internal static void ResetLowGainRuns()
        {
            Volatile.Write(ref _lowGainRuns, 0);
        }

        /// <summary>
        /// Determines whether an automatic run can start: there is still something to optimize after the policy
        /// (e.g. the hard page fault gate can remove the only selected area). When it cannot, the caller must not
        /// start it, record a result or move its timestamps, so it is retried on the next check.
        /// </summary>
        /// <param name="areas">The memory areas after <see cref="GetMemoryAreas(Enums.Memory.Optimization.Reason, Enums.Memory.Areas, Memory)" />.</param>
        public static bool HasWorkToDo(Enums.Memory.Areas areas)
        {
            return areas != Enums.Memory.Areas.None;
        }

        /// <summary>
        /// Determines whether the service must leave the working set alone in an automatic run: the user wants the apps in use
        /// protected, but the app has not published them (not running, or the list expired) and there is no idle information
        /// to fall back on, so the service cannot tell which apps are in use.
        /// </summary>
        /// <param name="protectAppsInUse">Whether <see cref="Settings.ExcludeForegroundApp" /> is on.</param>
        /// <param name="hasPublishedProtection">Whether a fresh list of apps in use was published.</param>
        /// <param name="hasIdleInformation">Whether the idle filter applies (tracker sampling and idle minutes above 0).</param>
        internal static bool ShouldSkipUnprotectedWorkingSet(bool protectAppsInUse, bool hasPublishedProtection, bool hasIdleInformation)
        {
            return protectAppsInUse && !hasPublishedProtection && !hasIdleInformation;
        }

        /// <summary>
        /// Determines whether available physical memory is below <see cref="SevereAvailableBytes" />.
        /// </summary>
        /// <param name="memory">The memory info; <c>null</c> when unknown.</param>
        public static bool HasLowAvailableMemory(Memory? memory)
        {
            if (memory == null || memory.Physical == null || memory.Physical.Total.Bytes <= 0)
                return false;

            return memory.Physical.Free.Bytes < SevereAvailableBytes;
        }

        /// <summary>
        /// Determines whether the system is under severe memory pressure: available physical memory below <see cref="SevereAvailableBytes" />
        /// or memory load at or above <see cref="SevereUsedPercentage" />%.
        /// </summary>
        /// <param name="memory">The memory info; <c>null</c> when unknown.</param>
        public static bool IsSevereMemoryPressure(Memory? memory)
        {
            if (memory == null || memory.Physical == null || memory.Physical.Total.Bytes <= 0)
                return false;

            return HasLowAvailableMemory(memory) || memory.Physical.Used.Percentage >= SevereUsedPercentage;
        }

        /// <summary>
        /// Determines whether an automatic run must skip the working set: apps are paging in from disk
        /// (at least <see cref="HardFaultsPerSecondThreshold" /> pages read per second) and memory is not critically low.
        /// </summary>
        /// <param name="hardFaultsPerSecond">The hard page fault rate; <c>null</c> when unknown (no gate).</param>
        /// <param name="memory">The memory info.</param>
        internal static bool ShouldDeferWorkingSet(double? hardFaultsPerSecond, Memory? memory)
        {
            return hardFaultsPerSecond.HasValue && hardFaultsPerSecond.Value >= HardFaultsPerSecondThreshold && !HasLowAvailableMemory(memory);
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

                // The apps in use (foreground, visible windows, audio, recent focus and their families), for the service
                var protectedNames = Settings.ExcludeForegroundApp ? GetInUseProcessNames() : new string[0];

                if (protectedNames.Length > 0)
                {
                    key.SetValue(ProtectedProcessesValueName, protectedNames, Microsoft.Win32.RegistryValueKind.MultiString);
                    key.SetValue(ProtectedProcessesUntilValueName, DateTime.UtcNow.Add(UserBusyExpiration).Ticks, Microsoft.Win32.RegistryValueKind.QWord);
                }
                else
                {
                    key.DeleteValue(ProtectedProcessesValueName, false);
                    key.DeleteValue(ProtectedProcessesUntilValueName, false);
                }

                // The app's session: the service (session 0) trims only that interactive session
                key.SetValue(AppSessionValueName, GetCurrentSessionId(), Microsoft.Win32.RegistryValueKind.DWord);
                key.SetValue(AppSessionUntilValueName, DateTime.UtcNow.Add(UserBusyExpiration).Ticks, Microsoft.Win32.RegistryValueKind.QWord);

                // Kept for services of 3.0.35 and earlier, which only read the foreground app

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

        /// <summary>
        /// Gets the names of the apps in use (see <see cref="ProcessProtection.GetInUseProcessIds" />).
        /// </summary>
        private static string[] GetInUseProcessNames()
        {
            try
            {
                var processes = ProcessSnapshot.Take();
                var ids = ProcessProtection.GetInUseProcessIds(processes, ProcessActivityTracker.Current, DateTime.UtcNow);

                return GetProcessNames(ids, processes);
            }
            catch (Exception e)
            {
                Logger.Debug(e);
                return new string[0];
            }
        }

        /// <summary>
        /// Gets the distinct names of the given processes, sorted.
        /// </summary>
        /// <param name="ids">The process IDs.</param>
        /// <param name="processes">The running processes.</param>
        internal static string[] GetProcessNames(ICollection<int> ids, IEnumerable<ProcessEntry> processes)
        {
            return processes
                .Where(process => ids.Contains(process.Id) && !string.IsNullOrWhiteSpace(process.Name))
                .Select(process => process.Name)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        /// <summary>
        /// Gets the names of the apps in use that the app published (<see cref="PublishUserBusy" />) and have not expired,
        /// including the foreground app published by 3.0.35 and earlier.
        /// </summary>
        /// <returns>The process names (empty when there are none).</returns>
        public static IList<string> GetPublishedProtectedProcessNames()
        {
            var names = new List<string>();

            try
            {
                using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(Constants.App.Registry.Key.Settings);
                if (key == null)
                    return names;

                var until = key.GetValue(ProtectedProcessesUntilValueName);

                if (until is long && DateTime.UtcNow.Ticks < (long)until && key.GetValue(ProtectedProcessesValueName) is string[] published)
                    names.AddRange(published.Where(name => !string.IsNullOrWhiteSpace(name)));
            }
            catch (Exception e)
            {
                Logger.Debug(e);
            }

            var foreground = GetPublishedForegroundProcessName();

            if (!string.IsNullOrWhiteSpace(foreground))
                names.Add(foreground!);

            return names;
        }

        /// <summary>
        /// Gets the session the app published (<see cref="PublishUserBusy" />), if it has not expired.
        /// </summary>
        /// <returns>The session ID; <c>null</c> when missing or expired.</returns>
        public static int? GetPublishedSessionId()
        {
            try
            {
                using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(Constants.App.Registry.Key.Settings);
                if (key == null)
                    return null;

                var until = key.GetValue(AppSessionUntilValueName);

                if (!(until is long) || DateTime.UtcNow.Ticks >= (long)until)
                    return null;

                return key.GetValue(AppSessionValueName) is int session && session > 0 ? session : (int?)null;
            }
            catch (Exception e)
            {
                Logger.Debug(e);
                return null;
            }
        }

        private static int GetCurrentSessionId()
        {
            using (var current = System.Diagnostics.Process.GetCurrentProcess())
                return current.SessionId;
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
