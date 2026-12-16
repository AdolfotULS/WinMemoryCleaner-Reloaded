#nullable enable
using Microsoft.Win32.SafeHandles;
using System;
using System.Diagnostics;
using System.Threading;

namespace RamSweep
{
    /// <summary>
    /// The low memory signal of Windows (CreateMemoryResourceNotification with LowMemoryResourceNotification). The app and the
    /// service read it (QueryMemoryResourceNotification, every <see cref="PollInterval" />) while they wait for their timers, so an
    /// automatic run by memory usage is considered as soon as Windows reports low memory instead of at the next check. The state is
    /// polled instead of waited on, so a waiting thread is always in a plain managed wait (it can be aborted when an app domain unloads).
    /// The notification stays signaled while memory is low, so it is handled at most once every <see cref="MinimumEvaluationInterval" />.
    /// Every Win32 call fails safe: without the notification only the timers run.
    /// </summary>
    internal sealed class MemoryPressureSignal : IDisposable
    {
        /// <summary>
        /// The low memory signal is handled at most once in this time.
        /// </summary>
        internal static readonly TimeSpan MinimumEvaluationInterval = TimeSpan.FromSeconds(2);

        /// <summary>
        /// How often the low memory state is read during a wait.
        /// </summary>
        internal static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);

        private const int LowMemoryResourceNotification = 0;

        private SafeWaitHandle? _handle;

        private MemoryPressureSignal(SafeWaitHandle? handle)
        {
            _handle = handle;
        }

        /// <summary>
        /// What ended a wait.
        /// </summary>
        internal enum WaitResult
        {
            Timeout,
            Cancelled,
            LowMemory
        }

        /// <summary>
        /// Gets a value indicating whether Windows provided the notification.
        /// </summary>
        public bool IsAvailable
        {
            get { return _handle != null; }
        }

        /// <summary>
        /// Creates the low memory notification. Never throws: without it, <see cref="Wait" /> only waits for the timeout or cancellation.
        /// </summary>
        /// <returns>The signal.</returns>
        public static MemoryPressureSignal Create()
        {
            try
            {
                var handle = NativeMethods.CreateMemoryResourceNotification(LowMemoryResourceNotification);

                if (handle != IntPtr.Zero)
                    return new MemoryPressureSignal(new SafeWaitHandle(handle, true));

                Logger.Debug("The low memory notification is not available: " + new System.ComponentModel.Win32Exception(System.Runtime.InteropServices.Marshal.GetLastWin32Error()).Message);
            }
            catch (Exception e)
            {
                Logger.Debug(e);
            }

            return new MemoryPressureSignal(null);
        }

        /// <summary>
        /// Determines whether a low memory signal is worth handling now: the memory usage trigger is on, the signal was not handled
        /// within <see cref="MinimumEvaluationInterval" />, the effective memory usage cooldown has passed (with the low-gain back-off,
        /// unless the pressure is severe) and automatic optimizations are not paused. The checks run from the cheapest; the severity
        /// and the pause are read only when the rest allows a run.
        /// </summary>
        /// <param name="lastEvaluationUtc">When the signal was handled last; <c>null</c> if never.</param>
        /// <param name="nowUtc">The current time (UTC).</param>
        /// <param name="memoryUsageThreshold">The memory usage trigger (<see cref="Settings.AutoOptimizationMemoryUsage" />, 0 = off).</param>
        /// <param name="lastByMemoryUsage">The last automatic optimization by memory usage.</param>
        /// <param name="now">The current time.</param>
        /// <param name="lowGainRuns">The consecutive automatic runs that freed little memory (<see cref="OptimizationPolicy.LowGainRuns" />).</param>
        /// <param name="isSeverePressure">Whether the memory pressure is severe (no back-off).</param>
        /// <param name="isPaused">Whether automatic optimizations are paused.</param>
        internal static bool ShouldEvaluate(DateTime? lastEvaluationUtc, DateTime nowUtc, int memoryUsageThreshold, DateTimeOffset lastByMemoryUsage, DateTimeOffset now, int lowGainRuns, Func<bool> isSeverePressure, Func<bool> isPaused)
        {
            if (memoryUsageThreshold <= 0)
                return false;

            // A clock moved back does not block the signal
            if (lastEvaluationUtc.HasValue && nowUtc >= lastEvaluationUtc.Value && nowUtc - lastEvaluationUtc.Value < MinimumEvaluationInterval)
                return false;

            var elapsed = now - lastByMemoryUsage;

            if (elapsed < OptimizationPolicy.GetMemoryUsageCooldown(Constants.App.AutoOptimizationMemoryUsageInterval, lowGainRuns, true))
                return false;

            // Backed off after low-gain runs: only severe pressure skips the back-off
            if (elapsed < OptimizationPolicy.GetMemoryUsageCooldown(Constants.App.AutoOptimizationMemoryUsageInterval, lowGainRuns, false) && !isSeverePressure())
                return false;

            return !isPaused();
        }

        /// <summary>
        /// Determines whether the memory pressure is severe (<see cref="OptimizationPolicy.IsSevereMemoryPressure" />) with a single
        /// GlobalMemoryStatusEx call, cheaper than the full memory info. Fails safe (not severe).
        /// </summary>
        internal static bool IsSeverePressure()
        {
            try
            {
                var memoryStatusEx = new Structs.Windows.MemoryStatusEx();

                if (NativeMethods.GlobalMemoryStatusEx(memoryStatusEx))
                    return OptimizationPolicy.IsSevereMemoryPressure(new Memory(memoryStatusEx));
            }
            catch (Exception e)
            {
                Logger.Debug(e);
            }

            return false;
        }

        /// <summary>
        /// Waits until the timeout, cancellation or the low memory signal.
        /// </summary>
        /// <param name="token">The cancellation token.</param>
        /// <param name="timeout">The longest wait.</param>
        /// <returns>What ended the wait (cancelled also when the token source was disposed).</returns>
        public WaitResult Wait(CancellationToken token, TimeSpan timeout)
        {
            var stopwatch = Stopwatch.StartNew();

            while (true)
            {
                if (token.IsCancellationRequested)
                    return WaitResult.Cancelled;

                if (IsLowMemory())
                    return WaitResult.LowMemory;

                var remaining = timeout - stopwatch.Elapsed;

                if (remaining <= TimeSpan.Zero)
                    return WaitResult.Timeout;

                // Without the notification there is nothing to poll: one wait for the whole timeout
                var slice = _handle == null || remaining < PollInterval ? remaining : PollInterval;

                if (WaitForCancellation(token, slice))
                    return WaitResult.Cancelled;
            }
        }

        /// <summary>
        /// Reads the low memory state.
        /// </summary>
        /// <returns><c>true</c> if Windows reports low memory; <c>false</c> otherwise, also when it cannot be read (then it is not read again).</returns>
        private bool IsLowMemory()
        {
            var handle = _handle;

            if (handle == null)
                return false;

            try
            {
                bool state;

                if (NativeMethods.QueryMemoryResourceNotification(handle, out state))
                    return state;

                Logger.Debug("The low memory notification cannot be read: " + new System.ComponentModel.Win32Exception(System.Runtime.InteropServices.Marshal.GetLastWin32Error()).Message);
            }
            catch (ObjectDisposedException)
            {
                return false;
            }
            catch (Exception e)
            {
                Logger.Debug(e);
            }

            // Fail safe: stop polling, the timers keep running
            _handle = null;
            handle.Dispose();

            return false;
        }

        /// <summary>
        /// Waits for the period, calling <paramref name="onLowMemory" /> whenever Windows signals low memory on the way
        /// (at most once every <see cref="MinimumEvaluationInterval" />).
        /// </summary>
        /// <param name="token">The cancellation token.</param>
        /// <param name="period">The period.</param>
        /// <param name="onLowMemory">What to do on the signal (its exceptions are logged).</param>
        /// <returns><c>true</c> if cancellation was requested; otherwise, <c>false</c> (the period elapsed).</returns>
        public bool WaitForPeriod(CancellationToken token, TimeSpan period, Action onLowMemory)
        {
            var stopwatch = Stopwatch.StartNew();

            while (true)
            {
                var remaining = period - stopwatch.Elapsed;

                if (remaining <= TimeSpan.Zero)
                    return false;

                var result = Wait(token, remaining);

                if (result == WaitResult.Cancelled)
                    return true;

                if (result == WaitResult.Timeout)
                    return false;

                try
                {
                    onLowMemory();
                }
                catch (Exception e)
                {
                    Logger.Debug(e);
                }

                // The notification stays signaled while memory is low: do not handle it again for a while
                remaining = period - stopwatch.Elapsed;

                var pause = remaining < MinimumEvaluationInterval ? remaining : MinimumEvaluationInterval;

                if (pause > TimeSpan.Zero && WaitForCancellation(token, pause))
                    return true;
            }
        }

        /// <summary>
        /// Closes the notification handle.
        /// </summary>
        public void Dispose()
        {
            try
            {
                var handle = _handle;

                _handle = null;

                if (handle != null)
                    handle.Dispose();
            }
            catch (Exception e)
            {
                Logger.Debug(e);
            }
        }

        private static bool WaitForCancellation(CancellationToken token, TimeSpan timeout)
        {
            try
            {
                return token.WaitHandle.WaitOne(timeout);
            }
            catch (ObjectDisposedException)
            {
                return true;
            }
        }
    }
}
