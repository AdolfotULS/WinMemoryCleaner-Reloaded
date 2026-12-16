#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace RamSweep
{
    /// <summary>
    /// Per-process activity the app records in its periodic loop: which processes have been near-idle (CPU) and for how long,
    /// and which ones were in the foreground recently. Automatic optimizations use it to trim only idle apps and to protect
    /// the ones the user has just used. The Windows service has no tracker (it does not sample), so it skips the idle filter.
    /// </summary>
    internal sealed class ProcessActivityTracker
    {
        /// <summary>
        /// A process is idle while its CPU time grows less than this share of one core.
        /// </summary>
        internal const double IdleCpuShare = 0.01;

        /// <summary>
        /// The tracker is considered stale (not sampling) when the last sample is older than this.
        /// The app samples every 5 seconds and the service every minute, so this leaves room for a late tick.
        /// </summary>
        internal static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(3);

        /// <summary>
        /// A gap between two samples longer than this (sleep, hibernation, a stalled loop) says nothing about activity:
        /// the process starts over instead of looking idle for the whole gap.
        /// </summary>
        internal static readonly TimeSpan MaxSampleGap = TimeSpan.FromTicks(StaleAfter.Ticks * 2);

        private readonly Dictionary<ProcessKey, DateTime> _foreground = new Dictionary<ProcessKey, DateTime>();
        private readonly object _lock = new object();
        private readonly Dictionary<ProcessKey, CpuState> _processes = new Dictionary<ProcessKey, CpuState>();
        private DateTime? _lastSample;

        /// <summary>
        /// Gets the tracker the app samples (<see cref="MainViewModel" />) and the optimization reads (<see cref="ComputerService" />).
        /// </summary>
        public static ProcessActivityTracker Current { get; } = new ProcessActivityTracker();

        /// <summary>
        /// Determines whether the tracker has a recent sample, so its idle information can be trusted.
        /// </summary>
        /// <param name="now">The current time (UTC).</param>
        public bool IsActive(DateTime now)
        {
            lock (_lock)
                return _lastSample.HasValue && now - _lastSample.Value <= StaleAfter && now >= _lastSample.Value;
        }

        /// <summary>
        /// Determines whether a process has been near-idle for at least the given time.
        /// A process seen for the first time (or never sampled twice) is not idle yet.
        /// </summary>
        /// <param name="key">The process.</param>
        /// <param name="now">The current time (UTC).</param>
        /// <param name="minimum">The minimum idle time.</param>
        public bool IsIdle(ProcessKey key, DateTime now, TimeSpan minimum)
        {
            lock (_lock)
            {
                CpuState state;

                if (!_processes.TryGetValue(key, out state) || !state.IdleSince.HasValue)
                    return false;

                return now - state.IdleSince.Value >= minimum;
            }
        }

        /// <summary>
        /// Gets the processes that were in the foreground within the given time.
        /// </summary>
        /// <param name="now">The current time (UTC).</param>
        /// <param name="window">How far back to look.</param>
        public IList<ProcessKey> GetRecentForeground(DateTime now, TimeSpan window)
        {
            lock (_lock)
                return _foreground.Where(pair => now - pair.Value <= window).Select(pair => pair.Key).ToList();
        }

        /// <summary>
        /// Records the process that owns the foreground window. Entries older than <paramref name="keep" /> are forgotten.
        /// </summary>
        /// <param name="key">The foreground process; <c>null</c> for none.</param>
        /// <param name="now">The current time (UTC).</param>
        /// <param name="keep">How long to remember a foreground process.</param>
        public void RecordForeground(ProcessKey? key, DateTime now, TimeSpan keep)
        {
            lock (_lock)
            {
                if (key.HasValue)
                    _foreground[key.Value] = now;

                foreach (var old in _foreground.Where(pair => now - pair.Value > keep).Select(pair => pair.Key).ToList())
                    _foreground.Remove(old);
            }
        }

        /// <summary>
        /// Records the CPU time of every process. A process whose CPU time grew less than <see cref="IdleCpuShare" /> of one core
        /// since the previous sample becomes (or stays) idle; any busier interval resets it. Processes that are gone are forgotten.
        /// </summary>
        /// <param name="processes">The processes (with their CPU time).</param>
        /// <param name="now">The current time (UTC).</param>
        public void Update(IEnumerable<ProcessEntry> processes, DateTime now)
        {
            lock (_lock)
            {
                var seen = new HashSet<ProcessKey>();

                foreach (var process in processes)
                {
                    // Without a start time a reused ID could be taken for the same process
                    if (process.CreateTime == 0 || process.Id == 0)
                        continue;

                    var key = process.Key;

                    seen.Add(key);

                    CpuState state;

                    if (_processes.TryGetValue(key, out state))
                    {
                        var elapsed = now - state.LastSample;

                        if (elapsed > MaxSampleGap)
                        {
                            state.IdleSince = null;
                            state.CpuTime = process.CpuTime;
                            state.LastSample = now;
                        }
                        else if (elapsed > TimeSpan.Zero)
                        {
                            state.IdleSince = IsIdleInterval(state.CpuTime, process.CpuTime, elapsed)
                                ? state.IdleSince ?? state.LastSample
                                : (DateTime?)null;
                            state.CpuTime = process.CpuTime;
                            state.LastSample = now;
                        }
                    }
                    else
                    {
                        _processes[key] = new CpuState { CpuTime = process.CpuTime, LastSample = now };
                    }
                }

                foreach (var gone in _processes.Keys.Where(key => !seen.Contains(key)).ToList())
                    _processes.Remove(gone);

                _lastSample = now;
            }
        }

        /// <summary>
        /// Determines whether the CPU time grew less than <see cref="IdleCpuShare" /> of one core over the interval.
        /// </summary>
        /// <param name="previousCpuTime">The CPU time at the start of the interval (100 ns).</param>
        /// <param name="cpuTime">The CPU time at the end of the interval (100 ns).</param>
        /// <param name="elapsed">The interval.</param>
        internal static bool IsIdleInterval(long previousCpuTime, long cpuTime, TimeSpan elapsed)
        {
            if (elapsed <= TimeSpan.Zero)
                return false;

            var used = Math.Max(0, cpuTime - previousCpuTime); // TimeSpan ticks are 100 ns, like the CPU time

            return used < elapsed.Ticks * IdleCpuShare;
        }

        /// <summary>
        /// Samples the running processes and the foreground window (app only; fails silently).
        /// </summary>
        public void Sample()
        {
            Sample(null);
        }

        /// <summary>
        /// Samples the given processes (a snapshot taken by the caller, so it is not taken twice) and the foreground window (app only; fails silently).
        /// </summary>
        /// <param name="processes">The running processes; <c>null</c> to take a snapshot.</param>
        public void Sample(IList<ProcessEntry>? processes)
        {
            try
            {
                var now = DateTime.UtcNow;

                processes ??= ProcessSnapshot.Take();

                Update(processes, now);

                // A packaged (UWP) app in front counts as the frame host and the app itself
                var foregroundIds = ProcessProtection.GetForegroundProcessIds();
                var recorded = false;

                foreach (var entry in processes.Where(process => foregroundIds.Contains(process.Id)))
                {
                    RecordForeground(entry.Key, now, ProcessProtection.RecentForegroundWindow);
                    recorded = true;
                }

                if (!recorded)
                    RecordForeground(null, now, ProcessProtection.RecentForegroundWindow);
            }
            catch (Exception e)
            {
                Logger.Debug(e);
            }
        }

        private sealed class CpuState
        {
            public long CpuTime;
            public DateTime? IdleSince;
            public DateTime LastSample;
        }
    }

    /// <summary>
    /// Hard page faults (pages read from disk per second), from the system-wide counter of NtQuerySystemInformation
    /// (SystemPerformanceInformation). It does not depend on the language of Windows, unlike the performance counters.
    /// </summary>
    internal static class HardFaultMonitor
    {
        // SYSTEM_PERFORMANCE_INFORMATION.PageReadCount: after 4 LARGE_INTEGER (32 bytes) and 12 ULONG (48 bytes)
        private const int PageReadCountOffset = 80;
        private const int BufferSize = 1024;
        private static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(3);

        private static readonly object _lock = new object();
        private static uint? _lastCount;
        private static DateTime _lastTime;
        private static double? _rate;
        private static DateTime _rateTime;
        private static bool _unavailable;

        /// <summary>
        /// Computes the pages read per second between two readings of the (32-bit, wrapping) counter.
        /// </summary>
        /// <returns>The rate; <c>null</c> when the interval is not positive.</returns>
        internal static double? ComputeRate(uint previousCount, DateTime previousTime, uint count, DateTime time)
        {
            var seconds = (time - previousTime).TotalSeconds;

            if (seconds <= 0)
                return null;

            var pages = unchecked(count - previousCount); // Wraps like the counter

            return pages / seconds;
        }

        /// <summary>
        /// Gets the hard page fault rate measured by the last two samples.
        /// </summary>
        /// <returns>The pages read per second; <c>null</c> when unknown (not sampled, not available or stale).</returns>
        public static double? GetPagesReadPerSecond()
        {
            lock (_lock)
            {
                if (!_rate.HasValue || DateTime.UtcNow - _rateTime > StaleAfter)
                    return null;

                return _rate;
            }
        }

        /// <summary>
        /// Short window the service measures right before an automatic run, instead of averaging over its one-minute tick.
        /// </summary>
        internal static readonly TimeSpan ShortWindow = TimeSpan.FromSeconds(2);

        /// <summary>
        /// Measures the current rate over a short window (two reads, <paramref name="window" /> apart). Fails silently.
        /// </summary>
        /// <param name="window">The window.</param>
        public static void Measure(TimeSpan window)
        {
            Sample();
            System.Threading.Thread.Sleep(window);
            Sample();
        }

        /// <summary>
        /// Reads the counter and updates the rate. Fails silently; once the counter is not available, it is not read again.
        /// </summary>
        public static void Sample()
        {
            lock (_lock)
            {
                if (_unavailable)
                    return;

                try
                {
                    var buffer = System.Runtime.InteropServices.Marshal.AllocHGlobal(BufferSize);

                    try
                    {
                        uint returnLength;
                        var status = NativeMethods.NtQuerySystemInformation(Constants.Windows.SystemInformationClass.SystemPerformanceInformation, buffer, BufferSize, out returnLength);

                        if (status < 0 || returnLength < PageReadCountOffset + 4)
                        {
                            _unavailable = true;
                            Logger.Debug(string.Format(System.Globalization.CultureInfo.InvariantCulture, "SystemPerformanceInformation is not available (NTSTATUS 0x{0:X8})", status));
                            return;
                        }

                        var count = unchecked((uint)System.Runtime.InteropServices.Marshal.ReadInt32(buffer, PageReadCountOffset));
                        var now = DateTime.UtcNow;

                        if (_lastCount.HasValue)
                        {
                            var rate = ComputeRate(_lastCount.Value, _lastTime, count, now);

                            if (rate.HasValue)
                            {
                                _rate = rate;
                                _rateTime = now;
                            }
                        }

                        _lastCount = count;
                        _lastTime = now;
                    }
                    finally
                    {
                        System.Runtime.InteropServices.Marshal.FreeHGlobal(buffer);
                    }
                }
                catch (Exception e)
                {
                    _unavailable = true;
                    Logger.Debug(e);
                }
            }
        }
    }
}
