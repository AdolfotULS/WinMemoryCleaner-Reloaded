#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace RamSweep
{
    /// <summary>
    /// A process trimmed earlier: when, and how large its working set was right before.
    /// </summary>
    internal sealed class TrimRecord
    {
        public TrimRecord(DateTime time, long workingSet)
        {
            Time = time;
            WorkingSet = workingSet;
        }

        public DateTime Time { get; }

        public long WorkingSet { get; }
    }

    /// <summary>
    /// What the working set step knows when it picks the processes to trim.
    /// </summary>
    internal sealed class TrimContext
    {
        public TrimContext(bool isAutomatic, DateTime now)
        {
            IsAutomatic = isAutomatic;
            Now = now;
        }

        /// <summary>Gets or sets the user's process exclusion list (names with and without ".exe").</summary>
        public ISet<string> ExcludedNames { get; set; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Gets or sets the trim history (automatic runs skip what was trimmed recently); <c>null</c> for none.</summary>
        public IDictionary<ProcessKey, TrimRecord>? History { get; set; }

        public bool IsAutomatic { get; }

        /// <summary>Gets or sets whether a process has been idle long enough; <c>null</c> when the idle filter does not apply.</summary>
        public Func<ProcessKey, bool>? IsIdle { get; set; }

        public DateTime Now { get; }

        /// <summary>Gets or sets the session whose processes are trimmed (-1 = no session filter).</summary>
        public int OwnSessionId { get; set; } = -1;

        /// <summary>Gets or sets the apps in use.</summary>
        public ProtectedProcesses Protected { get; set; } = ProtectedProcesses.None;
    }

    /// <summary>
    /// A process and what the working set step does with it.
    /// </summary>
    internal sealed class TrimCandidate
    {
        public TrimCandidate(ProcessEntry process, Enums.Memory.Optimization.TrimDecision decision)
        {
            Process = process;
            Decision = decision;
        }

        public Enums.Memory.Optimization.TrimDecision Decision { get; set; }

        public ProcessEntry Process { get; }
    }

    /// <summary>
    /// Picks the processes the working set step trims. The real run and /DryRun share it, so the dry run shows exactly what would happen.
    /// </summary>
    internal static class TrimPlanner
    {
        /// <summary>
        /// Automatic runs stop trimming after this time, so a run never stalls the machine for long.
        /// </summary>
        internal static readonly TimeSpan AutomaticBudget = TimeSpan.FromSeconds(3);

        /// <summary>
        /// Manual runs stop trimming after this time.
        /// </summary>
        internal static readonly TimeSpan ManualBudget = TimeSpan.FromSeconds(10);

        /// <summary>
        /// A process trimmed within this time is skipped by automatic runs, unless its working set grew by <see cref="RetrimGrowth" />.
        /// </summary>
        internal static readonly TimeSpan RetrimWindow = TimeSpan.FromMinutes(10);

        /// <summary>
        /// The working set growth (relative to its size when it was trimmed) that makes a recently trimmed process worth trimming again.
        /// </summary>
        internal const double RetrimGrowth = 1.5;

        // "Memory Compression" is the name reported by Process.ProcessName (Windows 10+), "MemCompression" is kept as a fallback
        private static readonly string[] _memoryCompressionProcessNames = { "Memory Compression", "MemCompression" };

        /// <summary>
        /// Gets the time budget of the trim loop.
        /// </summary>
        /// <param name="isAutomatic">Whether the run is automatic.</param>
        internal static TimeSpan GetBudget(bool isAutomatic)
        {
            return isAutomatic ? AutomaticBudget : ManualBudget;
        }

        /// <summary>
        /// Determines whether a process belongs to another interactive user session (not the own one and not session 0).
        /// </summary>
        /// <param name="sessionId">The process session (-1 when unknown).</param>
        /// <param name="ownSessionId">The own session (-1 when unknown: no filter).</param>
        internal static bool IsOtherSession(int sessionId, int ownSessionId)
        {
            return ownSessionId >= 0 && sessionId > 0 && sessionId != ownSessionId;
        }

        /// <summary>
        /// Determines whether a process was trimmed within <see cref="RetrimWindow" /> and has not grown past <see cref="RetrimGrowth" /> since.
        /// </summary>
        /// <param name="record">The last trim of the process; <c>null</c> if it was not trimmed.</param>
        /// <param name="workingSet">The current working set.</param>
        /// <param name="now">The current time (UTC).</param>
        internal static bool IsRecentlyTrimmed(TrimRecord? record, long workingSet, DateTime now)
        {
            if (record == null || now - record.Time >= RetrimWindow || now < record.Time)
                return false;

            return workingSet <= record.WorkingSet * RetrimGrowth;
        }

        /// <summary>
        /// Determines whether a process must never be trimmed: System Idle Process (0), System (4) and Memory Compression.
        /// </summary>
        internal static bool IsSystemProcess(ProcessEntry process)
        {
            return process.Id == 0 || process.Id == 4 || _memoryCompressionProcessNames.Contains(process.Name, StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Decides what to do with every process, largest working set first. The user's exclusion list applies to every run;
        /// other sessions, apps in use, recently trimmed and busy processes are skipped by automatic runs only.
        /// </summary>
        /// <param name="processes">The running processes.</param>
        /// <param name="context">The context.</param>
        /// <returns>The candidates, ordered by working set (descending); system processes are left out.</returns>
        internal static IList<TrimCandidate> Plan(IEnumerable<ProcessEntry> processes, TrimContext context)
        {
            return processes
                .Where(process => !IsSystemProcess(process))
                .OrderByDescending(process => process.WorkingSet)
                .ThenBy(process => process.Id)
                .Select(process => new TrimCandidate(process, Decide(process, context)))
                .ToList();
        }

        /// <summary>
        /// Marks every candidate still to be trimmed from <paramref name="index" /> on as cut by the time budget.
        /// </summary>
        /// <returns>The number of candidates cut.</returns>
        internal static int CutByBudget(IList<TrimCandidate> candidates, int index)
        {
            var cut = 0;

            for (var i = Math.Max(0, index); i < candidates.Count; i++)
            {
                if (candidates[i].Decision != Enums.Memory.Optimization.TrimDecision.Trim)
                    continue;

                candidates[i].Decision = Enums.Memory.Optimization.TrimDecision.Budget;
                cut++;
            }

            return cut;
        }

        private static Enums.Memory.Optimization.TrimDecision Decide(ProcessEntry process, TrimContext context)
        {
            if (context.ExcludedNames.Contains(process.Name))
                return Enums.Memory.Optimization.TrimDecision.Excluded;

            if (!context.IsAutomatic)
                return Enums.Memory.Optimization.TrimDecision.Trim;

            if (IsOtherSession(process.SessionId, context.OwnSessionId))
                return Enums.Memory.Optimization.TrimDecision.OtherSession;

            if (context.Protected.Contains(process))
                return Enums.Memory.Optimization.TrimDecision.Protected;

            TrimRecord? record = null;

            if (context.History != null && process.CreateTime != 0)
                context.History.TryGetValue(process.Key, out record);

            if (IsRecentlyTrimmed(record, process.WorkingSet, context.Now))
                return Enums.Memory.Optimization.TrimDecision.RecentlyTrimmed;

            if (context.IsIdle != null && !context.IsIdle(process.Key))
                return Enums.Memory.Optimization.TrimDecision.NotIdle;

            return Enums.Memory.Optimization.TrimDecision.Trim;
        }
    }
}
