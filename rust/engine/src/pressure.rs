//! The low memory signal of Windows (MemoryPressure.cs, MemoryPressureSignal): read every POLL_INTERVAL while the app
//! and the service wait for their timers, so a run by memory usage is considered as soon as Windows reports low memory.
//! Every Win32 call fails safe: without the notification only the timers run.
//!
//! The C# CancellationToken is a Win32 event the caller owns (manual reset): set means cancelled.

use crate::{
    policy,
    types::{Memory, MemoryStats},
};
use std::{
    mem,
    sync::atomic::{AtomicPtr, Ordering},
    time::{Duration, Instant},
};
use windows_sys::Win32::{
    Foundation::{CloseHandle, HANDLE, WAIT_OBJECT_0, WAIT_TIMEOUT},
    System::{
        Memory::{
            CreateMemoryResourceNotification, LowMemoryResourceNotification,
            QueryMemoryResourceNotification,
        },
        SystemInformation::{GlobalMemoryStatusEx, MEMORYSTATUSEX},
        Threading::WaitForSingleObject,
    },
};

/// The low memory signal is handled at most once in this time.
pub const MINIMUM_EVALUATION_INTERVAL: Duration = Duration::from_secs(2);

/// How often the low memory state is read during a wait.
pub const POLL_INTERVAL: Duration = Duration::from_secs(1);

/// MINIMUM_EVALUATION_INTERVAL in ticks, for the clock comparisons.
const MINIMUM_EVALUATION_TICKS: i64 = 20_000_000;

/// What ended a wait.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum WaitResult {
    Timeout,
    Cancelled,
    LowMemory,
}

/// The low memory notification handle (null when Windows did not provide it, or once it could not be read).
pub struct MemoryPressureSignal {
    handle: AtomicPtr<core::ffi::c_void>,
}

impl MemoryPressureSignal {
    /// Creates the low memory notification; never fails (MemoryPressureSignal.Create).
    pub fn create() -> Self {
        // SAFETY: no pointers; a null handle means not available.
        let handle = unsafe { CreateMemoryResourceNotification(LowMemoryResourceNotification) };
        Self {
            handle: AtomicPtr::new(handle),
        }
    }

    /// Whether Windows provided the notification.
    pub fn is_available(&self) -> bool {
        !self.handle.load(Ordering::SeqCst).is_null()
    }

    /// Waits until the timeout, cancellation or the low memory signal (MemoryPressureSignal.Wait).
    pub fn wait(&self, cancel: HANDLE, timeout: Duration) -> WaitResult {
        let stopwatch = Instant::now();
        loop {
            if is_cancelled(cancel) {
                return WaitResult::Cancelled;
            }
            if self.is_low_memory() {
                return WaitResult::LowMemory;
            }
            let remaining = timeout.saturating_sub(stopwatch.elapsed());
            if remaining.is_zero() {
                return WaitResult::Timeout;
            }
            // Without the notification there is nothing to poll: one wait for the whole timeout
            let slice = if !self.is_available() || remaining < POLL_INTERVAL {
                remaining
            } else {
                POLL_INTERVAL
            };
            if wait_for_cancellation(cancel, slice) {
                return WaitResult::Cancelled;
            }
        }
    }

    /// Reads the low memory state; false also when it cannot be read, and then it is not read again.
    fn is_low_memory(&self) -> bool {
        let handle = self.handle.load(Ordering::SeqCst);
        if handle.is_null() {
            return false;
        }
        let mut state = 0;
        // SAFETY: the handle is open (it is closed only after being swapped out); only writes the state.
        if unsafe { QueryMemoryResourceNotification(handle, &mut state) } != 0 {
            return state != 0;
        }
        // Fail safe: stop polling, the timers keep running
        self.close(handle);
        false
    }

    /// Waits for the period, calling `on_low_memory` whenever Windows signals low memory on the way (at most once every
    /// MINIMUM_EVALUATION_INTERVAL); true if cancelled, false when the period elapsed (MemoryPressureSignal.WaitForPeriod).
    pub fn wait_for_period(
        &self,
        cancel: HANDLE,
        period: Duration,
        mut on_low_memory: impl FnMut(),
    ) -> bool {
        let stopwatch = Instant::now();
        loop {
            let remaining = period.saturating_sub(stopwatch.elapsed());
            if remaining.is_zero() {
                return false;
            }
            match self.wait(cancel, remaining) {
                WaitResult::Cancelled => return true,
                WaitResult::Timeout => return false,
                WaitResult::LowMemory => {}
            }
            on_low_memory();

            // The notification stays signaled while memory is low: do not handle it again for a while
            let remaining = period.saturating_sub(stopwatch.elapsed());
            let pause = remaining.min(MINIMUM_EVALUATION_INTERVAL);
            if !pause.is_zero() && wait_for_cancellation(cancel, pause) {
                return true;
            }
        }
    }

    /// Closes the notification handle (MemoryPressureSignal.Dispose); safe to call twice.
    pub fn dispose(&self) {
        self.close(self.handle.load(Ordering::SeqCst));
    }

    fn close(&self, handle: HANDLE) {
        if !handle.is_null()
            && self
                .handle
                .compare_exchange(
                    handle,
                    std::ptr::null_mut(),
                    Ordering::SeqCst,
                    Ordering::SeqCst,
                )
                .is_ok()
        {
            // SAFETY: swapped out above, so it is closed once.
            unsafe { CloseHandle(handle) };
        }
    }
}

impl Drop for MemoryPressureSignal {
    fn drop(&mut self) {
        self.dispose();
    }
}

/// Whether a low memory signal is worth handling now: the memory usage trigger is on, the signal was not handled within
/// MINIMUM_EVALUATION_INTERVAL, the memory usage cooldown has passed (with the low-gain back-off unless the pressure is
/// severe) and the automatic optimizations are not paused. `is_severe_pressure` and `is_paused` are read only when needed
/// (MemoryPressureSignal.ShouldEvaluate). Times are UTC ticks.
#[allow(clippy::too_many_arguments)]
pub fn should_evaluate(
    last_evaluation: Option<i64>,
    now_utc: i64,
    memory_usage_threshold: i32,
    last_by_memory_usage: i64,
    now: i64,
    low_gain_runs: i32,
    is_severe_pressure: impl FnOnce() -> bool,
    is_paused: impl FnOnce() -> bool,
) -> bool {
    if memory_usage_threshold <= 0 {
        return false;
    }
    // A clock moved back does not block the signal
    if let Some(last) = last_evaluation
        && now_utc >= last
        && now_utc - last < MINIMUM_EVALUATION_TICKS
    {
        return false;
    }
    let elapsed = now - last_by_memory_usage;
    let interval = policy::AUTO_OPTIMIZATION_MEMORY_USAGE_INTERVAL;
    if elapsed < policy::get_memory_usage_cooldown(interval, low_gain_runs, true) {
        return false;
    }
    // Backed off after low-gain runs: only severe pressure skips the back-off
    if elapsed < policy::get_memory_usage_cooldown(interval, low_gain_runs, false)
        && !is_severe_pressure()
    {
        return false;
    }
    !is_paused()
}

/// Whether the memory pressure is severe, from one GlobalMemoryStatusEx call; false when it cannot be read
/// (MemoryPressureSignal.IsSeverePressure).
pub fn is_severe_pressure() -> bool {
    // SAFETY: a zeroed MEMORYSTATUSEX with its size set; the call only writes it.
    unsafe {
        let mut status: MEMORYSTATUSEX = mem::zeroed();
        status.dwLength = mem::size_of::<MEMORYSTATUSEX>() as u32;
        if GlobalMemoryStatusEx(&mut status) == 0 {
            return false;
        }
        // new Memory(MemoryStatusEx): the physical memory with the load Windows reports
        let memory = Memory {
            physical: MemoryStats::new(
                status.ullAvailPhys as i64,
                status.ullTotalPhys as i64,
                Some(status.dwMemoryLoad as i32),
            ),
            ..Memory::default()
        };
        policy::is_severe_memory_pressure(Some(&memory))
    }
}

fn is_cancelled(cancel: HANDLE) -> bool {
    // SAFETY: a zero wait only reads the state of the event.
    unsafe { WaitForSingleObject(cancel, 0) == WAIT_OBJECT_0 }
}

/// Waits for the cancellation up to the timeout; true when cancelled (or the event is no longer valid, as a disposed token).
fn wait_for_cancellation(cancel: HANDLE, timeout: Duration) -> bool {
    let milliseconds = timeout.as_millis().min(u32::MAX as u128 - 1) as u32;
    // SAFETY: waits on the caller's event; an invalid handle fails, counted as cancelled.
    unsafe { WaitForSingleObject(cancel, milliseconds) != WAIT_TIMEOUT }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::cell::Cell;
    use windows_sys::Win32::System::Threading::{CreateEventW, SetEvent};

    const NOW: i64 = 639_330_192_000_000_000;
    const SECOND: i64 = 10_000_000;
    const MINUTE: i64 = 60 * SECOND;
    const INTERVAL: i64 = policy::AUTO_OPTIMIZATION_MEMORY_USAGE_INTERVAL as i64;

    #[allow(clippy::too_many_arguments)]
    fn evaluate(
        last: Option<i64>,
        now_utc: i64,
        threshold: i32,
        by_usage: i64,
        now: i64,
        runs: i32,
        severe: bool,
        paused: bool,
    ) -> bool {
        should_evaluate(
            last,
            now_utc,
            threshold,
            by_usage,
            now,
            runs,
            || severe,
            || paused,
        )
    }

    #[test]
    fn should_evaluate_cases() {
        let hour_ago = NOW - 60 * MINUTE;
        // Memory usage trigger off
        assert!(!evaluate(None, NOW, 0, hour_ago, NOW, 0, false, false));
        // Throttled to once every two seconds
        assert!(evaluate(None, NOW, 30, hour_ago, NOW, 0, false, false));
        assert!(!evaluate(
            Some(NOW),
            NOW + 19 * SECOND / 10,
            30,
            hour_ago,
            NOW,
            0,
            false,
            false
        ));
        assert!(evaluate(
            Some(NOW),
            NOW + 2 * SECOND,
            30,
            hour_ago,
            NOW,
            0,
            false,
            false
        ));
        // A clock moved back is not throttled
        assert!(evaluate(
            Some(NOW),
            NOW - 10 * MINUTE,
            30,
            hour_ago,
            NOW,
            0,
            false,
            false
        ));
        // Within the cooldown
        assert!(!evaluate(
            None,
            NOW,
            30,
            NOW - (INTERVAL - 1) * MINUTE,
            NOW,
            0,
            true,
            false
        ));
        assert!(evaluate(
            None,
            NOW,
            30,
            NOW - INTERVAL * MINUTE,
            NOW,
            0,
            false,
            false
        ));
        // The low-gain back-off, unless the pressure is severe
        let last_run = NOW - INTERVAL * MINUTE;
        assert!(!evaluate(None, NOW, 30, last_run, NOW, 2, false, false));
        assert!(evaluate(None, NOW, 30, last_run, NOW, 2, true, false));
        assert!(evaluate(
            None,
            NOW,
            30,
            NOW - 4 * INTERVAL * MINUTE,
            NOW,
            2,
            false,
            false
        ));
        // Paused
        assert!(!evaluate(None, NOW, 30, hour_ago, NOW, 0, false, true));
    }

    #[test]
    fn should_evaluate_reads_the_severity_and_the_pause_only_when_needed() {
        let (severity, pause) = (Cell::new(0), Cell::new(0));
        let severe = || {
            severity.set(severity.get() + 1);
            false
        };
        let paused = || {
            pause.set(pause.get() + 1);
            false
        };
        let hour_ago = NOW - 60 * MINUTE;
        should_evaluate(None, NOW, 0, hour_ago, NOW, 0, severe, paused);
        should_evaluate(
            Some(NOW),
            NOW + SECOND,
            30,
            hour_ago,
            NOW,
            0,
            severe,
            paused,
        );
        should_evaluate(None, NOW, 30, NOW, NOW, 0, severe, paused);
        assert_eq!((severity.get(), pause.get()), (0, 0));
        assert!(should_evaluate(
            None, NOW, 30, hour_ago, NOW, 0, severe, paused
        ));
        assert_eq!((severity.get(), pause.get()), (0, 1));
    }

    fn event(set: bool) -> HANDLE {
        // SAFETY: a new unnamed manual-reset event.
        let event = unsafe { CreateEventW(std::ptr::null(), 1, 0, std::ptr::null()) };
        if set {
            // SAFETY: the event was just created.
            unsafe { SetEvent(event) };
        }
        event
    }

    #[test]
    fn wait_cancelled_token_returns_cancelled() {
        let signal = MemoryPressureSignal::create();
        let cancel = event(true);
        assert_eq!(
            signal.wait(cancel, Duration::from_secs(5)),
            WaitResult::Cancelled
        );
        assert!(signal.wait_for_period(cancel, Duration::from_secs(5), || {}));
        // SAFETY: created above, not used afterwards.
        unsafe { CloseHandle(cancel) };
    }

    #[test]
    fn wait_for_period_ends_when_the_period_elapses() {
        let signal = MemoryPressureSignal::create();
        let cancel = event(false);
        let started = Instant::now();
        assert!(!signal.wait_for_period(cancel, Duration::from_millis(100), || {}));
        assert!(started.elapsed() < Duration::from_secs(5));
        // SAFETY: created above, not used afterwards.
        unsafe { CloseHandle(cancel) };
    }

    #[test]
    fn dispose_twice_does_not_fail() {
        let signal = MemoryPressureSignal::create();
        signal.dispose();
        signal.dispose();
        assert!(!signal.is_available());
        let _ = is_severe_pressure();
    }
}
