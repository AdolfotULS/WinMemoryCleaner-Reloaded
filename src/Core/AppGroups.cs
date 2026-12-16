#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace RamSweep
{
    /// <summary>
    /// The running processes of one app (same process name), as the Apps tab lists them.
    /// </summary>
    internal sealed class AppGroup
    {
        public AppGroup(string name, string displayName, int count, long bytes, bool isPrivate, bool isSystem)
        {
            Name = name;
            DisplayName = displayName;
            Count = count;
            Bytes = bytes;
            IsPrivate = isPrivate;
            IsSystem = isSystem;
        }

        /// <summary>Gets the memory of the app, in bytes: the private working set when every process reports it, else the working set.</summary>
        public long Bytes { get; }

        /// <summary>Gets the number of processes.</summary>
        public int Count { get; }

        /// <summary>Gets the process name as Windows reports it (without ".exe").</summary>
        public string DisplayName { get; }

        /// <summary>Gets whether <see cref="Bytes" /> is the private working set (otherwise it is the whole working set, shared pages included).</summary>
        public bool IsPrivate { get; }

        /// <summary>Gets whether it is a Windows system process: always protected, never trimmed.</summary>
        public bool IsSystem { get; }

        /// <summary>Gets the normalized name (lowercase, without ".exe"): the key of the exclusion list.</summary>
        public string Name { get; }
    }

    /// <summary>
    /// Groups the running processes by app for the Apps tab, and picks the instances of an app that "Free memory" trims.
    /// </summary>
    internal static class AppGrouper
    {
        /// <summary>
        /// How many apps the tab lists.
        /// </summary>
        internal const int DefaultTop = 30;

        // Core Windows processes: they cannot be trimmed (access denied) or must never be, so they show a lock instead of the controls
        private static readonly HashSet<string> _systemNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "csrss", "fontdrvhost", "lsaiso", "lsass", "memcompression", "memory compression", "registry", "secure system", "services", "smss", "system", "system idle process", "wininit", "winlogon"
        };

        /// <summary>
        /// Determines whether a process is a Windows system process (locked in the list, never trimmed).
        /// </summary>
        internal static bool IsSystemApp(ProcessEntry process)
        {
            return TrimPlanner.IsSystemProcess(process) || _systemNames.Contains(process.Name);
        }

        /// <summary>
        /// Groups the processes by name, largest first.
        /// </summary>
        /// <param name="processes">The running processes.</param>
        /// <param name="filter">Keeps the apps whose name contains this text (case-insensitive); <c>null</c> or empty for all.</param>
        /// <param name="top">How many apps to return.</param>
        /// <param name="ownName">The name of this app, which is not listed (it is never trimmed); <c>null</c> to list it.</param>
        /// <returns>The apps, ordered by memory (descending) and then by name.</returns>
        internal static IList<AppGroup> Group(IEnumerable<ProcessEntry> processes, string? filter, int top, string? ownName)
        {
            var text = filter == null ? string.Empty : filter.Trim();
            var own = Settings.NormalizeProcessName(ownName);

            return processes
                .Where(process => process.Id != 0 && process.Name.Length > 0)
                .GroupBy(process => Settings.NormalizeProcessName(process.Name) ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                .Where(group => group.Key.Length > 0 && !string.Equals(group.Key, own, StringComparison.OrdinalIgnoreCase))
                .Select(CreateGroup)
                .Where(group => text.Length == 0 || group.DisplayName.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0)
                .OrderByDescending(group => group.Bytes)
                .ThenBy(group => group.Name, StringComparer.OrdinalIgnoreCase)
                .Take(Math.Max(0, top))
                .ToList();
        }

        /// <summary>
        /// Tells whether an app is in the exclusion list (any case, with or without ".exe").
        /// </summary>
        internal static bool IsExcluded(string? name, IEnumerable<string>? exclusionList)
        {
            var key = Settings.NormalizeProcessName(name);

            return !string.IsNullOrEmpty(key) && exclusionList != null && exclusionList.Any(item => string.Equals(Settings.NormalizeProcessName(item), key, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Picks the instances of an app to trim: not the system processes and not the ones in use.
        /// </summary>
        /// <param name="processes">The running processes.</param>
        /// <param name="name">The app name (any case, with or without ".exe").</param>
        /// <param name="inUseIds">The IDs of the processes in use (see <see cref="ProcessProtection" />).</param>
        /// <param name="inUse">How many instances were left out because they are in use.</param>
        /// <returns>The instances to trim, largest first.</returns>
        internal static IList<ProcessEntry> SelectInstancesToTrim(IEnumerable<ProcessEntry> processes, string? name, ISet<int> inUseIds, out int inUse)
        {
            inUse = 0;

            var key = Settings.NormalizeProcessName(name);

            if (key == null)
                return new List<ProcessEntry>();

            var instances = processes
                .Where(process => string.Equals(Settings.NormalizeProcessName(process.Name), key, StringComparison.OrdinalIgnoreCase) && !IsSystemApp(process))
                .ToList();

            var selected = new List<ProcessEntry>();

            foreach (var instance in instances.OrderByDescending(process => process.WorkingSet).ThenBy(process => process.Id))
            {
                if (inUseIds.Contains(instance.Id))
                    inUse++;
                else
                    selected.Add(instance);
            }

            return selected;
        }

        private static AppGroup CreateGroup(IGrouping<string, ProcessEntry> group)
        {
            var instances = group.ToList();
            var isPrivate = instances.All(process => process.PrivateWorkingSet >= 0);
            var bytes = instances.Sum(process => isPrivate ? process.PrivateWorkingSet : process.WorkingSet);
            var largest = instances.OrderByDescending(process => process.WorkingSet).First();

            return new AppGroup(group.Key, largest.Name, instances.Count, bytes, isPrivate, instances.Any(IsSystemApp));
        }
    }

    /// <summary>
    /// How much memory a manual optimization could free, for the Memory tab.
    /// </summary>
    internal static class ReclaimableEstimate
    {
        /// <summary>
        /// Adds up the working sets of the processes a manual run would trim, plus the standby memory the selected areas purge.
        /// An estimate, not a promise: apps ask for part of it back, and the working set of a process is moved to the standby list
        /// (it counts as available memory but is not free memory).
        /// </summary>
        /// <param name="candidates">What the working set step would do with every process; <c>null</c> when it is not selected.</param>
        /// <param name="areas">The selected memory areas.</param>
        /// <param name="standbyBytes">The size of the standby list, in bytes.</param>
        /// <param name="lowPriorityStandbyBytes">The lowest priority part of the standby list, in bytes.</param>
        /// <returns>The estimate, in bytes.</returns>
        internal static long Compute(IEnumerable<TrimCandidate>? candidates, Enums.Memory.Areas areas, long standbyBytes, long lowPriorityStandbyBytes)
        {
            var total = 0L;

            if (candidates != null && (areas & Enums.Memory.Areas.WorkingSet) != 0)
                total += candidates.Where(candidate => candidate.Decision == Enums.Memory.Optimization.TrimDecision.Trim).Sum(candidate => Math.Max(0, candidate.Process.WorkingSet));

            if ((areas & Enums.Memory.Areas.StandbyList) != 0)
                total += Math.Max(0, standbyBytes);
            else if ((areas & Enums.Memory.Areas.StandbyListLowPriority) != 0)
                total += Math.Max(0, lowPriorityStandbyBytes);

            return total;
        }

        /// <summary>
        /// Formats a size, e.g. "1.5 GB".
        /// </summary>
        internal static string FormatSize(long bytes, CultureInfo culture)
        {
            var size = Math.Max(0, bytes).ToMemoryUnit();

            return string.Format(culture, "{0:0.#} {1}", size.Key, size.Value);
        }
    }
}
