#nullable enable
using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace RamSweep
{
    /// <summary>
    /// Keyboard and mouse input of the user's session (GetLastInputInfo). Only the app can read it: the service runs in session 0.
    /// </summary>
    internal static class UserInput
    {
        /// <summary>
        /// Gets the tick (GetTickCount milliseconds) of the last input of the session.
        /// </summary>
        /// <returns>The tick; <c>null</c> when it cannot be read.</returns>
        public static uint? GetLastInputTick()
        {
            try
            {
                var info = new NativeMethods.LastInputInfo { Size = (uint)Marshal.SizeOf(typeof(NativeMethods.LastInputInfo)) };

                return NativeMethods.GetLastInputInfo(ref info) ? info.Time : (uint?)null;
            }
            catch (Exception e)
            {
                Logger.Debug(e);
                return null;
            }
        }

        /// <summary>
        /// Gets how long the user has given no input.
        /// </summary>
        /// <returns>The idle time; <c>null</c> when unknown.</returns>
        public static TimeSpan? GetIdleTime()
        {
            var lastInputTick = GetLastInputTick();

            return lastInputTick.HasValue ? ComputeIdleTime(lastInputTick.Value, unchecked((uint)Environment.TickCount)) : (TimeSpan?)null;
        }

        /// <summary>
        /// Computes the time since the last input from two GetTickCount values (32-bit, they wrap after 49.7 days).
        /// </summary>
        /// <param name="lastInputTick">The tick of the last input.</param>
        /// <param name="nowTick">The current tick.</param>
        internal static TimeSpan ComputeIdleTime(uint lastInputTick, uint nowTick)
        {
            return TimeSpan.FromMilliseconds(unchecked(nowTick - lastInputTick));
        }

        /// <summary>
        /// Determines whether the user gave input after the tick read at the start of a run.
        /// </summary>
        /// <param name="startTick">The tick of the last input when the run started.</param>
        /// <param name="currentTick">The tick of the last input now; <c>null</c> when it cannot be read (no input assumed).</param>
        internal static bool HasInputSince(uint startTick, uint? currentTick)
        {
            return currentTick.HasValue && currentTick.Value != startTick;
        }
    }

    /// <summary>
    /// Away-time maintenance (app only): when the user has been away for <see cref="Settings.AwayMaintenanceMinutes" /> and memory is
    /// under pressure, a light pass trims idle background apps (same planner and protection as automatic runs), purges the low-priority
    /// standby list and flushes the combined page list. It never purges the whole standby list or flushes the modified page list or the
    /// registry cache, and it stops as soon as the user gives input (<see cref="AwayInputWatcher" />).
    /// </summary>
    internal static class AwayMaintenancePolicy
    {
        /// <summary>
        /// The memory areas of a pass, in the order they run (the combined page list last: it cannot be interrupted).
        /// </summary>
        internal const Enums.Memory.Areas Areas = Enums.Memory.Areas.StandbyListLowPriority | Enums.Memory.Areas.WorkingSet | Enums.Memory.Areas.CombinedPageList;

        /// <summary>
        /// At or above this commit charge (share of the commit limit) memory is under pressure.
        /// </summary>
        internal const int CommitPercentage = 85;

        /// <summary>
        /// The free physical memory below which memory is under pressure when the memory usage trigger is off.
        /// </summary>
        internal const int DefaultFreePercentage = 20;

        /// <summary>
        /// The time between two passes, also after one the user interrupted.
        /// </summary>
        internal static readonly TimeSpan Cooldown = TimeSpan.FromMinutes(30);

        /// <summary>
        /// How often the input is checked during a pass.
        /// </summary>
        internal static readonly TimeSpan InputPollInterval = TimeSpan.FromMilliseconds(250);

        /// <summary>
        /// Determines whether memory is under pressure: free physical memory at or below the memory usage trigger
        /// (<see cref="DefaultFreePercentage" /> when it is off), or commit charge at or above <see cref="CommitPercentage" />.
        /// </summary>
        /// <param name="freePercentage">The free physical memory, in percent.</param>
        /// <param name="commitPercentage">The commit charge, in percent of the commit limit (0 when unknown).</param>
        /// <param name="memoryUsageThreshold">The memory usage trigger (<see cref="Settings.AutoOptimizationMemoryUsage" />, 0 = off).</param>
        internal static bool IsUnderPressure(int freePercentage, int commitPercentage, int memoryUsageThreshold)
        {
            var freeThreshold = memoryUsageThreshold > 0 ? memoryUsageThreshold : DefaultFreePercentage;

            return freePercentage <= freeThreshold || commitPercentage >= CommitPercentage;
        }

        /// <summary>
        /// Determines whether a pass ran (or was interrupted) within <see cref="Cooldown" />.
        /// </summary>
        /// <param name="lastRunUtc">When the last pass started; <c>null</c> if never.</param>
        /// <param name="nowUtc">The current time (UTC).</param>
        internal static bool IsCoolingDown(DateTime? lastRunUtc, DateTime nowUtc)
        {
            // A clock moved back does not block the next pass forever
            return lastRunUtc.HasValue && nowUtc >= lastRunUtc.Value && nowUtc - lastRunUtc.Value < Cooldown;
        }

        /// <summary>
        /// Determines whether a pass is due.
        /// </summary>
        /// <param name="enabled">Whether <see cref="Settings.AwayMaintenance" /> is on.</param>
        /// <param name="paused">Whether the automatic optimizations are paused.</param>
        /// <param name="fullScreen">Whether a fullscreen app or game is running (e.g. a video without input).</param>
        /// <param name="idle">The time without input; <c>null</c> when unknown.</param>
        /// <param name="awayMinutes">The minutes without input that count as away.</param>
        /// <param name="freePercentage">The free physical memory, in percent.</param>
        /// <param name="commitPercentage">The commit charge, in percent.</param>
        /// <param name="memoryUsageThreshold">The memory usage trigger (0 = off).</param>
        /// <param name="lastRunUtc">When the last pass started; <c>null</c> if never.</param>
        /// <param name="nowUtc">The current time (UTC).</param>
        internal static bool IsDue(bool enabled, bool paused, bool fullScreen, TimeSpan? idle, int awayMinutes, int freePercentage, int commitPercentage, int memoryUsageThreshold, DateTime? lastRunUtc, DateTime nowUtc)
        {
            if (!enabled || paused || fullScreen || !idle.HasValue)
                return false;

            if (idle.Value < TimeSpan.FromMinutes(Math.Max(Settings.MinAwayMaintenanceMinutes, awayMinutes)))
                return false;

            if (IsCoolingDown(lastRunUtc, nowUtc))
                return false;

            return IsUnderPressure(freePercentage, commitPercentage, memoryUsageThreshold);
        }

        /// <summary>
        /// Gets the memory areas of a pass on this system.
        /// </summary>
        /// <param name="hasWorkingSet">Whether the working set can be trimmed.</param>
        /// <param name="hasStandbyList">Whether the standby list can be purged.</param>
        /// <param name="hasCombinedPageList">Whether the combined page list can be flushed.</param>
        /// <param name="deferWorkingSet">Whether apps are paging in (<see cref="OptimizationPolicy.ShouldDeferWorkingSet" />).</param>
        /// <param name="safeMode">Whether <see cref="Settings.AutoOptimizationSafeMode" /> is on: the combined page list (it cannot be
        /// interrupted when the user comes back) is flushed only with safe mode off.</param>
        internal static Enums.Memory.Areas GetAreas(bool hasWorkingSet, bool hasStandbyList, bool hasCombinedPageList, bool deferWorkingSet, bool safeMode)
        {
            var areas = Areas;

            if (!hasWorkingSet || deferWorkingSet)
                areas &= ~Enums.Memory.Areas.WorkingSet;

            if (!hasStandbyList)
                areas &= ~Enums.Memory.Areas.StandbyListLowPriority;

            if (!hasCombinedPageList)
                areas &= ~Enums.Memory.Areas.CombinedPageList;

            // Same policy as the other automatic runs
            if (safeMode)
                areas &= ~OptimizationPolicy.UnsafeAutomaticAreas;

            return areas;
        }

        /// <summary>
        /// Determines whether a pass may start now: not while another optimization runs, nor while the Windows service runs (it does the
        /// automatic optimizations then). The service state is read only when no optimization runs.
        /// </summary>
        /// <param name="optimizationRunning">Whether an optimization runs.</param>
        /// <param name="isServiceRunning">Gets whether the Windows service is installed and running.</param>
        internal static bool CanStart(bool optimizationRunning, Func<bool> isServiceRunning)
        {
            return !optimizationRunning && !isServiceRunning();
        }
    }

    /// <summary>
    /// Cancels an away-time maintenance pass as soon as the user gives input: a background thread reads the last input
    /// every <see cref="AwayMaintenancePolicy.InputPollInterval" /> until it is disposed.
    /// </summary>
    internal sealed class AwayInputWatcher : IDisposable
    {
        private readonly CancellationTokenSource _cancellation;
        private readonly Func<uint?> _readLastInputTick;
        private readonly uint _startTick;
        private readonly ManualResetEvent _stop = new ManualResetEvent(false);
        private readonly Thread _thread;
        private int _disposed;

        /// <summary>
        /// Starts watching.
        /// </summary>
        /// <param name="startTick">The tick of the last input when the pass started.</param>
        /// <param name="cancellation">The pass cancellation, cancelled on input.</param>
        /// <param name="readLastInputTick">Reads the tick of the last input (<see cref="UserInput.GetLastInputTick" />).</param>
        public AwayInputWatcher(uint startTick, CancellationTokenSource cancellation, Func<uint?> readLastInputTick)
        {
            _startTick = startTick;
            _cancellation = cancellation;
            _readLastInputTick = readLastInputTick;
            _thread = new Thread(Watch) { IsBackground = true, Name = "AwayInputWatcher" };
            _thread.Start();
        }

        /// <summary>
        /// Stops watching (waits for the thread, which wakes up at once).
        /// </summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            try
            {
                _stop.Set();

                if (_thread.ManagedThreadId != Thread.CurrentThread.ManagedThreadId)
                    _thread.Join(TimeSpan.FromSeconds(2));

                _stop.Dispose();
            }
            catch (Exception e)
            {
                Logger.Debug(e);
            }
        }

        private void Watch()
        {
            try
            {
                while (!_stop.WaitOne(AwayMaintenancePolicy.InputPollInterval))
                {
                    if (!UserInput.HasInputSince(_startTick, _readLastInputTick()))
                        continue;

                    Logger.Debug("Away-time maintenance: the user is back, stopping");

                    try
                    {
                        _cancellation.Cancel();
                    }
                    catch (ObjectDisposedException)
                    {
                        // The pass already ended
                    }

                    return;
                }
            }
            catch (ObjectDisposedException)
            {
                // Disposed while waiting
            }
            catch (Exception e)
            {
                Logger.Debug(e);
            }
        }
    }
}
