#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32;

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

        /// <summary>Gets or sets how many restores failed because the process could not be opened (retried up to <see cref="BackgroundEfficiency.MaxRestoreAttempts" /> times).</summary>
        internal int RestoreFailures { get; set; }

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
        /// <returns><c>true</c> when it is done (restored, nothing left to undo or the process is gone); <c>false</c> when the process
        /// could not be opened now (retried later).</returns>
        bool Restore(ProcessKey key, DemotionRecord record);
    }

    /// <summary>
    /// Keeps the demotions outside the process, so a crash or a kill does not leave processes throttled for good: the next start restores them.
    /// </summary>
    internal interface IDemotionStore
    {
        /// <summary>
        /// Reads the demotions a previous run left.
        /// </summary>
        IList<KeyValuePair<ProcessKey, DemotionRecord>> Load();

        /// <summary>
        /// Replaces the stored demotions (an empty list clears them).
        /// </summary>
        void Save(ICollection<KeyValuePair<ProcessKey, DemotionRecord>> demotions);
    }

    /// <summary>
    /// Stores the demotions under HKCU (one value per process: "id:createTime" = "flags|memoryPriority|demotedAtTicks|name").
    /// Every call fails safe (logged at debug level).
    /// </summary>
    internal sealed class RegistryDemotionStore : IDemotionStore
    {
        internal const string Key = @"SOFTWARE\RamSweep\DemotedProcesses";

        private const int EfficiencyModeFlag = 2;
        private const int MemoryPriorityFlag = 4;
        private const int PriorityFlag = 1;

        /// <summary>
        /// Formats a demotion as a registry value name and data.
        /// </summary>
        internal static KeyValuePair<string, string> Format(ProcessKey key, DemotionRecord record)
        {
            var flags = (record.PriorityLowered ? PriorityFlag : 0) | (record.EfficiencyModeSet ? EfficiencyModeFlag : 0) | (record.MemoryPriorityLowered ? MemoryPriorityFlag : 0);

            return new KeyValuePair<string, string>
            (
                string.Format(CultureInfo.InvariantCulture, "{0}:{1}", key.Id, key.CreateTime),
                string.Format(CultureInfo.InvariantCulture, "{0}|{1}|{2}|{3}", flags, record.OriginalMemoryPriority, record.DemotedAt.Ticks, record.Name)
            );
        }

        /// <summary>
        /// Parses a registry value written by <see cref="Format" />.
        /// </summary>
        /// <returns><c>false</c> when it is not a valid demotion (ignored).</returns>
        internal static bool TryParse(string? name, string? data, out ProcessKey key, out DemotionRecord? record)
        {
            key = default(ProcessKey);
            record = null;

            if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(data))
                return false;

            var ids = name!.Split(':');
            var parts = data!.Split(new[] { '|' }, 4);

            int id, flags;
            long createTime, ticks;
            uint memoryPriority;

            if (ids.Length != 2 || parts.Length != 4 ||
                !int.TryParse(ids[0], NumberStyles.None, CultureInfo.InvariantCulture, out id) || id <= 0 ||
                !long.TryParse(ids[1], NumberStyles.None, CultureInfo.InvariantCulture, out createTime) || createTime <= 0 ||
                !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out flags) ||
                !uint.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out memoryPriority) ||
                !long.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out ticks) || ticks > DateTime.MaxValue.Ticks)
                return false;

            record = new DemotionRecord(parts[3], new DateTime(ticks, DateTimeKind.Utc), (flags & PriorityFlag) != 0, (flags & EfficiencyModeFlag) != 0, (flags & MemoryPriorityFlag) != 0, memoryPriority);
            key = new ProcessKey(id, createTime);

            return record.ChangedAnything;
        }

        public IList<KeyValuePair<ProcessKey, DemotionRecord>> Load()
        {
            var demotions = new List<KeyValuePair<ProcessKey, DemotionRecord>>();

            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(Key))
                {
                    if (key == null)
                        return demotions;

                    foreach (var name in key.GetValueNames())
                    {
                        ProcessKey processKey;
                        DemotionRecord? record;

                        if (TryParse(name, key.GetValue(name) as string, out processKey, out record))
                            demotions.Add(new KeyValuePair<ProcessKey, DemotionRecord>(processKey, record!));
                    }
                }
            }
            catch (Exception e)
            {
                Logger.Debug(e);
            }

            return demotions;
        }

        public void Save(ICollection<KeyValuePair<ProcessKey, DemotionRecord>> demotions)
        {
            try
            {
                Registry.CurrentUser.DeleteSubKeyTree(Key, false);

                if (demotions.Count == 0)
                    return;

                using (var key = Registry.CurrentUser.CreateSubKey(Key))
                {
                    if (key == null)
                        return;

                    foreach (var demotion in demotions)
                    {
                        var value = Format(demotion.Key, demotion.Value);

                        key.SetValue(value.Key, value.Value, RegistryValueKind.String);
                    }
                }
            }
            catch (Exception e)
            {
                Logger.Debug(e);
            }
        }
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
    /// come into use, the user stops being active, or the mode is turned off or the app exits. Processes are tracked by ID and start
    /// time, and only what the app changed is undone. The demotions are also stored (<see cref="IDemotionStore" />), so the next start
    /// undoes what a crash or a kill left behind.
    /// </summary>
    internal sealed class BackgroundEfficiency
    {
        /// <summary>A restore that cannot open the process is retried on the next steps, up to this many attempts.</summary>
        internal const int MaxRestoreAttempts = 3;

        private readonly Dictionary<ProcessKey, DemotionRecord> _demoted = new Dictionary<ProcessKey, DemotionRecord>();
        private readonly object _lock = new object();
        private readonly IDemotionStore? _store;
        private readonly IProcessThrottle _throttle;
        private bool _changed;
        private bool _loaded;
        private Dictionary<ProcessKey, long> _previousCpuTimes = new Dictionary<ProcessKey, long>();
        private DateTime? _previousSample;
        private bool _stopped;

        public BackgroundEfficiency(IProcessThrottle throttle, IDemotionStore? store = null)
        {
            _throttle = throttle;
            _store = store;
        }

        /// <summary>
        /// Gets the instance the app's monitor loop drives.
        /// </summary>
        public static BackgroundEfficiency Current { get; } = new BackgroundEfficiency(new NativeProcessThrottle(), new RegistryDemotionStore());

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
                try
                {
                    UpdateCore(processes, now, enabled, userActive, getInUseProcessIds, excludedNames, ownSessionId, ownProcessId, processorCount);
                }
                finally
                {
                    Persist();
                }
            }
        }

        private void UpdateCore(IList<ProcessEntry> processes, DateTime now, bool enabled, bool userActive, Func<ISet<int>> getInUseProcessIds, ISet<string> excludedNames, int ownSessionId, int ownProcessId, int processorCount)
        {
            LoadPersisted();

            if (!enabled || _stopped)
            {
                RestoreAllCore("efficiency mode off");
                _previousCpuTimes = new Dictionary<ProcessKey, long>();
                _previousSample = null;
                return;
            }

            // The CPU samples are kept while the user is away, so demoting can start at once when the user is back
            var cpu = MeasureCpu(processes, now, processorCount);
            var running = new HashSet<ProcessKey>(processes.Select(process => process.Key));

            // Exited (or the ID was reused): nothing to restore
            foreach (var gone in _demoted.Keys.Where(key => !running.Contains(key)).ToList())
            {
                Logger.Debug(string.Format(CultureInfo.InvariantCulture, "Efficiency mode: {0} ({1}) exited", _demoted[gone].Name, gone.Id));
                _demoted.Remove(gone);
                _changed = true;
            }

            // Nothing competes with the user while away: everything gets its normal priority back
            if (!userActive)
            {
                RestoreAllCore("the user is away");
                return;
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
                _changed = true;

                Logger.Debug(string.Format(CultureInfo.InvariantCulture, "Efficiency mode: {0} ({1}) demoted at {2:0.#}% CPU (total {3:0.#}%): priority {4}, EcoQoS {5}, memory priority {6}", process.Name, process.Id, processCpu, total, record.PriorityLowered, record.EfficiencyModeSet, record.MemoryPriorityLowered));
            }
        }

        /// <summary>
        /// Restores every demoted process, including the ones a previous run stored (the app starts, the mode was turned off, the session
        /// ends, the app exits or crashes). The ones that cannot be opened now stay stored, so they are retried later or on the next start.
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

                    try
                    {
                        LoadPersisted();
                        RestoreAllCore(stop ? "the app exits" : "restore all");
                    }
                    finally
                    {
                        Persist();
                    }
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

        /// <summary>
        /// Takes the demotions a previous run stored (once).
        /// </summary>
        private void LoadPersisted()
        {
            if (_loaded)
                return;

            _loaded = true;

            if (_store == null)
                return;

            foreach (var demotion in _store.Load())
            {
                if (!_demoted.ContainsKey(demotion.Key))
                {
                    _demoted[demotion.Key] = demotion.Value;
                    _changed = true;
                }
            }
        }

        /// <summary>
        /// Stores the demotions when they changed.
        /// </summary>
        private void Persist()
        {
            if (!_changed)
                return;

            _changed = false;

            if (_store != null)
                _store.Save(_demoted.ToList());
        }

        private void Restore(ProcessKey key, DemotionRecord record, string why)
        {
            bool done;

            try
            {
                done = _throttle.Restore(key, record);
            }
            catch (Exception e)
            {
                Logger.Debug(e);
                done = false;
            }

            if (!done && ++record.RestoreFailures < MaxRestoreAttempts)
            {
                Logger.Debug(string.Format(CultureInfo.InvariantCulture, "Efficiency mode: {0} ({1}) not restored yet ({2}), attempt {3} of {4}", record.Name, key.Id, why, record.RestoreFailures, MaxRestoreAttempts));
                return;
            }

            _demoted.Remove(key);
            _changed = true;

            Logger.Debug(string.Format(CultureInfo.InvariantCulture, done ? "Efficiency mode: {0} ({1}) restored ({2})" : "Efficiency mode: {0} ({1}) given up after {3} attempts ({2})", record.Name, key.Id, why, MaxRestoreAttempts));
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

        private const int ErrorInvalidParameter = 87;
        private const int Windows11Build = 22000;

        /// <summary>
        /// The access rights tried in order: reading the memory priority and the power throttling state needs PROCESS_QUERY_INFORMATION;
        /// a protected or elevated process may only grant PROCESS_QUERY_LIMITED_INFORMATION (then those reads fail and are left alone).
        /// </summary>
        internal static readonly int[] AccessAttempts =
        {
            Constants.Windows.ProcessAccess.QueryInformation | Constants.Windows.ProcessAccess.SetInformation,
            Constants.Windows.ProcessAccess.QueryLimitedInformation | Constants.Windows.ProcessAccess.SetInformation
        };

        private static readonly Lazy<bool> _isWindows11OrGreater = new Lazy<bool>(() => IsWindows11OrGreater(ComputerService.GetOperatingSystemVersion()));

        /// <summary>
        /// The result of opening a process.
        /// </summary>
        internal enum OpenResult
        {
            Opened,

            /// <summary>It exited or its ID was reused: nothing to do.</summary>
            Gone,

            /// <summary>It could not be opened now (access denied...): try again later.</summary>
            Failed
        }

        /// <summary>
        /// Determines whether an OpenProcess error means the process no longer exists (ERROR_INVALID_PARAMETER).
        /// </summary>
        internal static bool IsGone(int error)
        {
            return error == ErrorInvalidParameter;
        }

        /// <summary>
        /// Determines whether the app may turn EcoQoS on: only when it knows the process left its power throttling to Windows.
        /// When the state cannot be read (unknown), it is left alone, and therefore never reset on restore either.
        /// </summary>
        /// <param name="hasOwnPowerThrottling">Whether the process chose its power throttling; <c>null</c> when unknown.</param>
        internal static bool ShouldSetEfficiencyMode(bool? hasOwnPowerThrottling)
        {
            return hasOwnPowerThrottling == false;
        }

        /// <summary>
        /// Determines whether the (real, RtlGetVersion) version is Windows 11 or later, where EcoQoS can ignore timer resolution requests.
        /// </summary>
        internal static bool IsWindows11OrGreater(Version version)
        {
            return version.Major > 10 || (version.Major == 10 && version.Build >= Windows11Build);
        }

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
            IntPtr handle;

            if (Open(process.Key, out handle) != OpenResult.Opened)
                return null;

            try
            {
                var priorityClass = GetPriorityClass(handle);

                if (IsRaisedPriority(priorityClass))
                    return null;

                var priorityLowered = priorityClass == NormalPriorityClass && SetPriorityClass(handle, BelowNormalPriorityClass);
                var efficiencyModeSet = ShouldSetEfficiencyMode(HasOwnPowerThrottling(handle)) && SetEfficiencyMode(handle);

                uint originalMemoryPriority;
                var memoryPriorityLowered = TryGetMemoryPriority(handle, out originalMemoryPriority) && originalMemoryPriority > LowMemoryPriority && SetMemoryPriority(handle, LowMemoryPriority);

                return new DemotionRecord(process.Name, now, priorityLowered, efficiencyModeSet, memoryPriorityLowered, originalMemoryPriority);
            }
            finally
            {
                NativeMethods.CloseHandle(handle);
            }
        }

        public bool Restore(ProcessKey key, DemotionRecord record)
        {
            IntPtr handle;
            var result = Open(key, out handle);

            if (result != OpenResult.Opened)
                return result == OpenResult.Gone;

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

                return true;
            }
            finally
            {
                NativeMethods.CloseHandle(handle);
            }
        }

        /// <summary>
        /// Opens the process (see <see cref="AccessAttempts" />) if it is still the one in the snapshot (same start time).
        /// </summary>
        /// <param name="key">The process.</param>
        /// <param name="handle">The handle when opened (the caller closes it); otherwise <see cref="IntPtr.Zero" />.</param>
        internal static OpenResult Open(ProcessKey key, out IntPtr handle)
        {
            handle = IntPtr.Zero;

            try
            {
                var error = 0;

                foreach (var access in AccessAttempts)
                {
                    handle = NativeMethods.OpenProcess(access, false, key.Id);

                    if (handle != IntPtr.Zero)
                        break;

                    error = Marshal.GetLastWin32Error();

                    if (IsGone(error))
                        break;
                }

                if (handle == IntPtr.Zero)
                {
                    Logger.Debug(string.Format(CultureInfo.InvariantCulture, "Efficiency mode: cannot open process {0}: {1}", key.Id, new System.ComponentModel.Win32Exception(error).Message));
                    return IsGone(error) ? OpenResult.Gone : OpenResult.Failed;
                }

                long creationTime, exitTime, kernelTime, userTime;
                var actualCreateTime = NativeMethods.GetProcessTimes(handle, out creationTime, out exitTime, out kernelTime, out userTime) ? creationTime : (long?)null;

                if (ComputerService.IsSameProcess(key.CreateTime, actualCreateTime))
                    return OpenResult.Opened;

                Logger.Debug(string.Format(CultureInfo.InvariantCulture, "Efficiency mode: process {0} skipped, its ID was reused", key.Id));
                NativeMethods.CloseHandle(handle);
                handle = IntPtr.Zero;

                return actualCreateTime.HasValue ? OpenResult.Gone : OpenResult.Failed;
            }
            catch (Exception e)
            {
                Logger.Debug(e);

                if (handle != IntPtr.Zero)
                    NativeMethods.CloseHandle(handle);

                handle = IntPtr.Zero;
            }

            return OpenResult.Failed;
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
        /// </summary>
        /// <returns><c>null</c> when the state cannot be read (older Windows, or not enough access): unknown, so EcoQoS is not applied.</returns>
        private static bool? HasOwnPowerThrottling(IntPtr handle)
        {
            try
            {
                var state = new NativeMethods.ProcessPowerThrottlingState { Version = Constants.Windows.PowerThrottling.CurrentVersion };

                if (NativeMethods.GetProcessInformation(handle, Constants.Windows.PowerThrottling.ProcessPowerThrottling, ref state, Marshal.SizeOf(typeof(NativeMethods.ProcessPowerThrottlingState))))
                    return state.ControlMask != 0;

                Logger.Debug("Efficiency mode: power throttling state unknown: " + new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()).Message);
            }
            catch (EntryPointNotFoundException)
            {
                // Windows 7
            }
            catch (Exception e)
            {
                Logger.Debug(e);
            }

            return null;
        }

        /// <summary>
        /// Turns EcoQoS on: execution speed throttling, plus ignoring timer resolution requests on Windows 11 (falls back without it).
        /// </summary>
        private static bool SetEfficiencyMode(IntPtr handle)
        {
            const uint executionSpeed = Constants.Windows.PowerThrottling.ExecutionSpeed;
            const uint withTimerResolution = executionSpeed | Constants.Windows.PowerThrottling.IgnoreTimerResolution;

            if (_isWindows11OrGreater.Value && SetPowerThrottling(handle, withTimerResolution, withTimerResolution))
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

        internal static bool TryGetMemoryPriority(IntPtr handle, out uint memoryPriority)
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

        internal static bool SetMemoryPriority(IntPtr handle, uint memoryPriority)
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
