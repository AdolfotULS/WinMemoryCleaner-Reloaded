#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;

namespace RamSweep
{
    /// <summary>
    /// What the app changed on a process it demoted, so it can undo exactly that and nothing else.
    /// </summary>
    internal sealed class DemotionRecord
    {
        public DemotionRecord(string name, DateTime demotedAt, bool priorityLowered, bool efficiencyModeSet, bool memoryPriorityLowered, uint originalMemoryPriority)
        {
            Name = name;
            DemotedAt = demotedAt;
            PriorityLowered = priorityLowered;
            EfficiencyModeSet = efficiencyModeSet;
            MemoryPriorityLowered = memoryPriorityLowered;
            OriginalMemoryPriority = originalMemoryPriority;
        }

        /// <summary>Gets when it was demoted (UTC).</summary>
        public DateTime DemotedAt { get; }

        /// <summary>Gets whether the app turned EcoQoS on (its power throttling was left to Windows before).</summary>
        public bool EfficiencyModeSet { get; }

        /// <summary>Gets whether the app lowered the memory priority.</summary>
        public bool MemoryPriorityLowered { get; }

        public string Name { get; }

        /// <summary>Gets the memory priority before the app lowered it.</summary>
        public uint OriginalMemoryPriority { get; }

        /// <summary>Gets whether the app lowered the priority class from normal to below normal.</summary>
        public bool PriorityLowered { get; }

        /// <summary>Gets whether the app changed anything.</summary>
        public bool ChangedAnything
        {
            get { return PriorityLowered || EfficiencyModeSet || MemoryPriorityLowered; }
        }
    }

    /// <summary>
    /// Demotes and restores processes (the real one calls Win32; tests use a fake).
    /// </summary>
    internal interface IProcessThrottle
    {
        /// <summary>
        /// Demotes a process.
        /// </summary>
        /// <param name="process">The process.</param>
        /// <param name="now">The current time (UTC).</param>
        /// <returns>What was changed; <c>null</c> when nothing was (no access, exited, reused ID or not a normal priority process).</returns>
        DemotionRecord? Demote(ProcessEntry process, DateTime now);

        /// <summary>
        /// Undoes a demotion, only where the process still has the values the app set.
        /// </summary>
        /// <param name="key">The process.</param>
        /// <param name="record">What was changed.</param>
        void Restore(ProcessKey key, DemotionRecord record);
    }

    /// <summary>
    /// The decisions of the background efficiency mode, with hysteresis: demote at high CPU, restore at low CPU after a minimum hold.
    /// </summary>
    internal static class BackgroundEfficiencyPolicy
    {
        /// <summary>The user is active while the last input is more recent than this.</summary>
        internal static readonly TimeSpan ActiveInputWindow = TimeSpan.FromMinutes(1);

        /// <summary>A demoted process is never restored for its CPU use before this time.</summary>
        internal static readonly TimeSpan MinimumHold = TimeSpan.FromSeconds(15);

        /// <summary>A demoted process is restored once its CPU use falls below this (percent of the whole machine).</summary>
        internal const double RestoreCpuPercentage = 4;

        /// <summary>One process at or above this CPU use (percent of the whole machine) is demoted.</summary>
        internal const double SingleProcessCpuPercentage = 25;

        /// <summary>While the total CPU use is at or above <see cref="TotalCpuPercentage" />, processes at or above this are demoted.</summary>
        internal const double BusyProcessCpuPercentage = 12;

        /// <summary>The total CPU use (percent of the whole machine) from which <see cref="BusyProcessCpuPercentage" /> applies.</summary>
        internal const double TotalCpuPercentage = 35;

        // Session processes that are part of Windows itself (the shell, input and logon): never demoted
        private static readonly HashSet<string> _criticalProcessNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "ApplicationFrameHost", "audiodg", "csrss", "ctfmon", "dwm", "explorer", "fontdrvhost", "LockApp", "LogonUI", "lsass",
            "SearchHost", "SearchUI", "services", "ShellExperienceHost", "ShellHost", "sihost", "smss", "StartMenuExperienceHost",
            "TextInputHost", "wininit", "winlogon"
        };

        /// <summary>
        /// Gets the CPU use of a process between two samples, in percent of the whole machine (all logical processors).
        /// </summary>
        /// <param name="previousCpuTime">The CPU time at the first sample (100 ns).</param>
        /// <param name="cpuTime">The CPU time at the second sample (100 ns).</param>
        /// <param name="elapsed">The time between the samples.</param>
        /// <param name="processorCount">The logical processors.</param>
        internal static double GetCpuPercentage(long previousCpuTime, long cpuTime, TimeSpan elapsed, int processorCount)
        {
            if (elapsed <= TimeSpan.Zero)
                return 0;

            var used = Math.Max(0, cpuTime - previousCpuTime); // TimeSpan ticks are 100 ns, like the CPU time

            return Math.Min(100, used * 100.0 / (elapsed.Ticks * (double)Math.Max(1, processorCount)));
        }

        /// <summary>
        /// Determines whether the user is active (gave input within <see cref="ActiveInputWindow" />).
        /// </summary>
        /// <param name="idle">The time without input; <c>null</c> when unknown (not active).</param>
        internal static bool IsUserActive(TimeSpan? idle)
        {
            return idle.HasValue && idle.Value < ActiveInputWindow;
        }

        /// <summary>
        /// Determines whether a background process uses enough CPU to be demoted: <see cref="SingleProcessCpuPercentage" />, or
        /// <see cref="BusyProcessCpuPercentage" /> while the total is at or above <see cref="TotalCpuPercentage" />.
        /// </summary>
        /// <param name="totalCpuPercentage">The total CPU use, in percent of the machine.</param>
        /// <param name="processCpuPercentage">The CPU use of the process, in percent of the machine.</param>
        internal static bool ShouldDemote(double totalCpuPercentage, double processCpuPercentage)
        {
            if (processCpuPercentage >= SingleProcessCpuPercentage)
                return true;

            return totalCpuPercentage >= TotalCpuPercentage && processCpuPercentage >= BusyProcessCpuPercentage;
        }

        /// <summary>
        /// Determines whether a demoted process must be restored: at once when it is in use (foreground, visible window, audio...)
        /// or excluded; otherwise once its CPU use is below <see cref="RestoreCpuPercentage" /> and it was held for <see cref="MinimumHold" />.
        /// </summary>
        /// <param name="processCpuPercentage">The CPU use of the process, in percent of the machine.</param>
        /// <param name="heldFor">How long it has been demoted.</param>
        /// <param name="inUse">Whether it is in use or excluded now.</param>
        internal static bool ShouldRestore(double processCpuPercentage, TimeSpan heldFor, bool inUse)
        {
            if (inUse)
                return true;

            return heldFor >= MinimumHold && processCpuPercentage < RestoreCpuPercentage;
        }

        /// <summary>
        /// Determines whether a process may be demoted at all: a process of the user's session (not a service), not part of
        /// Windows, not this app, not on the exclusion list, and with a start time (so a reused ID is never taken for it).
        /// </summary>
        /// <param name="process">The process.</param>
        /// <param name="ownSessionId">The user's session (-1 when unknown: nothing is demoted).</param>
        /// <param name="ownProcessId">This app's process ID.</param>
        /// <param name="excludedNames">The user's process exclusion list.</param>
        internal static bool IsCandidate(ProcessEntry process, int ownSessionId, int ownProcessId, ISet<string> excludedNames)
        {
            if (ownSessionId <= 0 || process.SessionId != ownSessionId)
                return false;

            if (process.Id == ownProcessId || process.CreateTime == 0 || TrimPlanner.IsSystemProcess(process))
                return false;

            return !_criticalProcessNames.Contains(process.Name) && !excludedNames.Contains(process.Name);
        }
    }

    /// <summary>
    /// Background efficiency mode (app only): while the user is active, background processes that use a lot of CPU get a lower
    /// priority class (below normal, only from normal), EcoQoS and a low memory priority, and get them back once they calm down,
    /// come into use, or the mode is turned off or the app exits. Processes are tracked by ID and start time, and only what the app
    /// changed is undone.
    /// </summary>
    internal sealed class BackgroundEfficiency
    {
        private readonly Dictionary<ProcessKey, DemotionRecord> _demoted = new Dictionary<ProcessKey, DemotionRecord>();
        private readonly object _lock = new object();
        private readonly IProcessThrottle _throttle;
        private Dictionary<ProcessKey, long> _previousCpuTimes = new Dictionary<ProcessKey, long>();
        private DateTime? _previousSample;
        private bool _stopped;

        public BackgroundEfficiency(IProcessThrottle throttle)
        {
            _throttle = throttle;
        }

        /// <summary>
        /// Gets the instance the app's monitor loop drives.
        /// </summary>
        public static BackgroundEfficiency Current { get; } = new BackgroundEfficiency(new NativeProcessThrottle());

        /// <summary>
        /// Gets the processes demoted now.
        /// </summary>
        public int DemotedCount
        {
            get
            {
                lock (_lock)
                    return _demoted.Count;
            }
        }

        /// <summary>
        /// Gets whether a process is demoted now.
        /// </summary>
        internal bool IsDemoted(ProcessKey key)
        {
            lock (_lock)
                return _demoted.ContainsKey(key);
        }

        /// <summary>
        /// One step of the monitor loop: measures the CPU use since the previous step, restores the processes that calmed down,
        /// came into use or exited, and demotes the busy background ones while the user is active.
        /// </summary>
        /// <param name="processes">The running processes (with their CPU time).</param>
        /// <param name="now">The current time (UTC).</param>
        /// <param name="enabled">Whether <see cref="Settings.BackgroundEfficiencyMode" /> is on (off restores everything).</param>
        /// <param name="userActive">Whether the user is active.</param>
        /// <param name="getInUseProcessIds">Gets the apps in use (called only when needed: it enumerates windows and audio sessions).</param>
        /// <param name="excludedNames">The user's process exclusion list.</param>
        /// <param name="ownSessionId">The user's session.</param>
        /// <param name="ownProcessId">This app's process ID.</param>
        /// <param name="processorCount">The logical processors.</param>
        internal void Update(IList<ProcessEntry> processes, DateTime now, bool enabled, bool userActive, Func<ISet<int>> getInUseProcessIds, ISet<string> excludedNames, int ownSessionId, int ownProcessId, int processorCount)
        {
            lock (_lock)
            {
                if (!enabled || _stopped)
                {
                    RestoreAllCore("efficiency mode off");
                    _previousCpuTimes = new Dictionary<ProcessKey, long>();
                    _previousSample = null;
                    return;
                }

                var cpu = MeasureCpu(processes, now, processorCount);
                var running = new HashSet<ProcessKey>(processes.Select(process => process.Key));

                // Exited (or the ID was reused): nothing to restore
                foreach (var gone in _demoted.Keys.Where(key => !running.Contains(key)).ToList())
                {
                    Logger.Debug(string.Format(CultureInfo.InvariantCulture, "Efficiency mode: {0} ({1}) exited", _demoted[gone].Name, gone.Id));
                    _demoted.Remove(gone);
                }

                if (cpu == null)
                    return;

                ISet<int>? inUse = null;

                // Restore
                foreach (var pair in _demoted.ToList())
                {
                    inUse ??= getInUseProcessIds();

                    double processCpu;

                    cpu.TryGetValue(pair.Key, out processCpu);

                    var isInUse = inUse.Contains(pair.Key.Id) || excludedNames.Contains(pair.Value.Name);

                    if (BackgroundEfficiencyPolicy.ShouldRestore(processCpu, now - pair.Value.DemotedAt, isInUse))
                        Restore(pair.Key, pair.Value, isInUse ? "in use" : string.Format(CultureInfo.InvariantCulture, "{0:0.#}% CPU", processCpu));
                }

                if (!userActive)
                    return;

                // Demote
                var total = Math.Min(100, cpu.Where(pair => pair.Key.Id != 0).Sum(pair => pair.Value));

                foreach (var process in processes)
                {
                    double processCpu;

                    if (!cpu.TryGetValue(process.Key, out processCpu) || !BackgroundEfficiencyPolicy.ShouldDemote(total, processCpu))
                        continue;

                    if (_demoted.ContainsKey(process.Key) || !BackgroundEfficiencyPolicy.IsCandidate(process, ownSessionId, ownProcessId, excludedNames))
                        continue;

                    inUse ??= getInUseProcessIds();

                    if (inUse.Contains(process.Id))
                        continue;

                    var record = _throttle.Demote(process, now);

                    if (record == null || !record.ChangedAnything)
                        continue;

                    _demoted[process.Key] = record;

                    Logger.Debug(string.Format(CultureInfo.InvariantCulture, "Efficiency mode: {0} ({1}) demoted at {2:0.#}% CPU (total {3:0.#}%): priority {4}, EcoQoS {5}, memory priority {6}", process.Name, process.Id, processCpu, total, record.PriorityLowered, record.EfficiencyModeSet, record.MemoryPriorityLowered));
                }
            }
        }

        /// <summary>
        /// Restores every demoted process (the mode was turned off, the session ends or the app exits).
        /// </summary>
        /// <param name="stop">Whether to stop demoting for good (the app exits).</param>
        public void RestoreAll(bool stop = false)
        {
            try
            {
                lock (_lock)
                {
                    if (stop)
                        _stopped = true;

                    RestoreAllCore(stop ? "the app exits" : "restore all");
                }
            }
            catch (Exception e)
            {
                Logger.Debug(e);
            }
        }

        private Dictionary<ProcessKey, double>? MeasureCpu(IList<ProcessEntry> processes, DateTime now, int processorCount)
        {
            var previous = _previousCpuTimes;
            var elapsed = _previousSample.HasValue ? now - _previousSample.Value : TimeSpan.Zero;
            var current = new Dictionary<ProcessKey, long>();

            foreach (var process in processes)
            {
                // Without a start time a reused ID could be taken for the same process
                if (process.CreateTime != 0 && !current.ContainsKey(process.Key))
                    current.Add(process.Key, process.CpuTime);
            }

            _previousCpuTimes = current;
            _previousSample = now;

            // First sample, or a gap (sleep, stalled loop) that says nothing about the current load
            if (elapsed <= TimeSpan.Zero || elapsed > ProcessActivityTracker.StaleAfter)
                return null;

            var cpu = new Dictionary<ProcessKey, double>();

            foreach (var pair in current)
            {
                long previousCpuTime;

                if (previous.TryGetValue(pair.Key, out previousCpuTime))
                    cpu[pair.Key] = BackgroundEfficiencyPolicy.GetCpuPercentage(previousCpuTime, pair.Value, elapsed, processorCount);
            }

            return cpu;
        }

        private void Restore(ProcessKey key, DemotionRecord record, string why)
        {
            _demoted.Remove(key);

            try
            {
                _throttle.Restore(key, record);

                Logger.Debug(string.Format(CultureInfo.InvariantCulture, "Efficiency mode: {0} ({1}) restored ({2})", record.Name, key.Id, why));
            }
            catch (Exception e)
            {
                Logger.Debug(e);
            }
        }

        private void RestoreAllCore(string why)
        {
            foreach (var pair in _demoted.ToList())
                Restore(pair.Key, pair.Value, why);
        }
    }

    /// <summary>
    /// Demotes and restores processes with Win32. Every call fails safe (logged at debug level).
    /// </summary>
    internal sealed class NativeProcessThrottle : IProcessThrottle
    {
        // GetPriorityClass / SetPriorityClass
        internal const uint AboveNormalPriorityClass = 0x8000;
        internal const uint BelowNormalPriorityClass = 0x4000;
        internal const uint HighPriorityClass = 0x80;
        internal const uint NormalPriorityClass = 0x20;
        internal const uint RealtimePriorityClass = 0x100;

        // MEMORY_PRIORITY_*
        internal const uint LowMemoryPriority = 2;
        internal const uint NormalMemoryPriority = 5;

        private const int Windows11Build = 22000;

        private static readonly int _access = Constants.Windows.ProcessAccess.SetInformation | Constants.Windows.ProcessAccess.QueryLimitedInformation;

        /// <summary>
        /// Determines whether a priority class was chosen on purpose to run faster (above normal, high or realtime): left alone.
        /// </summary>
        /// <param name="priorityClass">The priority class (0 when unknown).</param>
        internal static bool IsRaisedPriority(uint priorityClass)
        {
            return priorityClass == AboveNormalPriorityClass || priorityClass == HighPriorityClass || priorityClass == RealtimePriorityClass;
        }

        public DemotionRecord? Demote(ProcessEntry process, DateTime now)
        {
            var handle = Open(process.Key);

            if (handle == IntPtr.Zero)
                return null;

            try
            {
                var priorityClass = GetPriorityClass(handle);

                if (IsRaisedPriority(priorityClass))
                    return null;

                var priorityLowered = priorityClass == NormalPriorityClass && SetPriorityClass(handle, BelowNormalPriorityClass);
                var efficiencyModeSet = !HasOwnPowerThrottling(handle) && SetEfficiencyMode(handle);

                uint originalMemoryPriority;
                var memoryPriorityLowered = TryGetMemoryPriority(handle, out originalMemoryPriority) && originalMemoryPriority > LowMemoryPriority && SetMemoryPriority(handle, LowMemoryPriority);

                return new DemotionRecord(process.Name, now, priorityLowered, efficiencyModeSet, memoryPriorityLowered, originalMemoryPriority);
            }
            finally
            {
                NativeMethods.CloseHandle(handle);
            }
        }

        public void Restore(ProcessKey key, DemotionRecord record)
        {
            var handle = Open(key);

            if (handle == IntPtr.Zero)
                return;

            try
            {
                // Only what the app set and is still there: a change made since by the user or the app itself is kept
                if (record.PriorityLowered && GetPriorityClass(handle) == BelowNormalPriorityClass)
                    SetPriorityClass(handle, NormalPriorityClass);

                // ControlMask 0 hands the power throttling back to Windows (ControlMask EXECUTION_SPEED with StateMask 0 would force high QoS)
                if (record.EfficiencyModeSet)
                    SetPowerThrottling(handle, 0, 0);

                uint memoryPriority;

                if (record.MemoryPriorityLowered && TryGetMemoryPriority(handle, out memoryPriority) && memoryPriority == LowMemoryPriority)
                    SetMemoryPriority(handle, record.OriginalMemoryPriority > LowMemoryPriority ? record.OriginalMemoryPriority : NormalMemoryPriority);
            }
            finally
            {
                NativeMethods.CloseHandle(handle);
            }
        }

        /// <summary>
        /// Opens the process if it is still the one in the snapshot (same start time).
        /// </summary>
        private static IntPtr Open(ProcessKey key)
        {
            try
            {
                var handle = NativeMethods.OpenProcess(_access, false, key.Id);

                if (handle == IntPtr.Zero)
                {
                    Logger.Debug(string.Format(CultureInfo.InvariantCulture, "Efficiency mode: cannot open process {0}: {1}", key.Id, new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()).Message));
                    return IntPtr.Zero;
                }

                long creationTime, exitTime, kernelTime, userTime;
                var actualCreateTime = NativeMethods.GetProcessTimes(handle, out creationTime, out exitTime, out kernelTime, out userTime) ? creationTime : (long?)null;

                if (ComputerService.IsSameProcess(key.CreateTime, actualCreateTime))
                    return handle;

                Logger.Debug(string.Format(CultureInfo.InvariantCulture, "Efficiency mode: process {0} skipped, its ID was reused", key.Id));
                NativeMethods.CloseHandle(handle);
            }
            catch (Exception e)
            {
                Logger.Debug(e);
            }

            return IntPtr.Zero;
        }

        private static uint GetPriorityClass(IntPtr handle)
        {
            try
            {
                return NativeMethods.GetPriorityClass(handle);
            }
            catch (Exception e)
            {
                Logger.Debug(e);
                return 0;
            }
        }

        private static bool SetPriorityClass(IntPtr handle, uint priorityClass)
        {
            try
            {
                if (NativeMethods.SetPriorityClass(handle, priorityClass))
                    return true;

                Logger.Debug("Efficiency mode: SetPriorityClass failed: " + new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()).Message);
            }
            catch (Exception e)
            {
                Logger.Debug(e);
            }

            return false;
        }

        /// <summary>
        /// Determines whether the process (or someone for it) already chose its power throttling: then the app leaves it alone.
        /// The state can only be queried on recent Windows 11 builds; elsewhere it counts as not chosen.
        /// </summary>
        private static bool HasOwnPowerThrottling(IntPtr handle)
        {
            try
            {
                var state = new NativeMethods.ProcessPowerThrottlingState { Version = Constants.Windows.PowerThrottling.CurrentVersion };

                return NativeMethods.GetProcessInformation(handle, Constants.Windows.PowerThrottling.ProcessPowerThrottling, ref state, Marshal.SizeOf(typeof(NativeMethods.ProcessPowerThrottlingState))) && state.ControlMask != 0;
            }
            catch (EntryPointNotFoundException)
            {
                // Windows 7
            }
            catch (Exception e)
            {
                Logger.Debug(e);
            }

            return false;
        }

        /// <summary>
        /// Turns EcoQoS on: execution speed throttling, plus ignoring timer resolution requests on Windows 11 (falls back without it).
        /// </summary>
        private static bool SetEfficiencyMode(IntPtr handle)
        {
            const uint executionSpeed = Constants.Windows.PowerThrottling.ExecutionSpeed;
            const uint withTimerResolution = executionSpeed | Constants.Windows.PowerThrottling.IgnoreTimerResolution;

            if (Environment.OSVersion.Version.Build >= Windows11Build && SetPowerThrottling(handle, withTimerResolution, withTimerResolution))
                return true;

            return SetPowerThrottling(handle, executionSpeed, executionSpeed);
        }

        private static bool SetPowerThrottling(IntPtr handle, uint controlMask, uint stateMask)
        {
            try
            {
                var state = new NativeMethods.ProcessPowerThrottlingState
                {
                    Version = Constants.Windows.PowerThrottling.CurrentVersion,
                    ControlMask = controlMask,
                    StateMask = stateMask
                };

                if (NativeMethods.SetProcessInformation(handle, Constants.Windows.PowerThrottling.ProcessPowerThrottling, ref state, Marshal.SizeOf(typeof(NativeMethods.ProcessPowerThrottlingState))))
                    return true;

                Logger.Debug(string.Format(CultureInfo.InvariantCulture, "Efficiency mode: power throttling 0x{0:X}/0x{1:X} failed: {2}", controlMask, stateMask, new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()).Message));
            }
            catch (EntryPointNotFoundException)
            {
                // Windows 7
            }
            catch (Exception e)
            {
                Logger.Debug(e);
            }

            return false;
        }

        private static bool TryGetMemoryPriority(IntPtr handle, out uint memoryPriority)
        {
            memoryPriority = NormalMemoryPriority;

            try
            {
                var information = new NativeMethods.MemoryPriorityInformation();

                if (!NativeMethods.GetProcessInformation(handle, Constants.Windows.PowerThrottling.ProcessMemoryPriority, ref information, Marshal.SizeOf(typeof(NativeMethods.MemoryPriorityInformation))))
                    return false;

                memoryPriority = information.MemoryPriority;
                return true;
            }
            catch (EntryPointNotFoundException)
            {
                // Windows 7
            }
            catch (Exception e)
            {
                Logger.Debug(e);
            }

            return false;
        }

        private static bool SetMemoryPriority(IntPtr handle, uint memoryPriority)
        {
            try
            {
                var information = new NativeMethods.MemoryPriorityInformation { MemoryPriority = memoryPriority };

                if (NativeMethods.SetProcessInformation(handle, Constants.Windows.PowerThrottling.ProcessMemoryPriority, ref information, Marshal.SizeOf(typeof(NativeMethods.MemoryPriorityInformation))))
                    return true;

                Logger.Debug("Efficiency mode: memory priority failed: " + new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()).Message);
            }
            catch (EntryPointNotFoundException)
            {
                // Windows 7
            }
            catch (Exception e)
            {
                Logger.Debug(e);
            }

            return false;
        }
    }
}
