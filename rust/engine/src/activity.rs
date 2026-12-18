//! Per-process activity the app records in its periodic loop (ProcessActivity.cs, ProcessActivityTracker): which
//! processes have been near-idle and for how long, and which were in the foreground recently. Also the hard page fault
//! rate (HardFaultMonitor). Times are UTC .NET ticks.

use crate::{
    protection,
    settings::now_ticks,
    snapshot,
    types::{ProcessEntry, ProcessKey},
};
use std::{
    collections::{HashMap, HashSet},
    sync::{LazyLock, Mutex, MutexGuard},
    thread,
    time::Duration,
};
use windows_sys::Wdk::System::SystemInformation::NtQuerySystemInformation;

/// A process is idle while its CPU time grows less than this share of one core.
pub const IDLE_CPU_SHARE: f64 = 0.01;

/// The tracker is stale (not sampling) when the last sample is older than this (ticks, 3 minutes).
pub const STALE_AFTER: i64 = 3 * 600_000_000;

/// A gap between two samples longer than this says nothing about activity: the process starts over.
pub const MAX_SAMPLE_GAP: i64 = STALE_AFTER * 2;

#[derive(Clone, Copy, Debug)]
struct CpuState {
    cpu_time: i64,
    idle_since: Option<i64>,
    last_sample: i64,
}

#[derive(Debug, Default)]
struct TrackerState {
    /// In insertion order, as the C# Dictionary enumerates it.
    foreground: Vec<(ProcessKey, i64)>,
    processes: HashMap<ProcessKey, CpuState>,
    last_sample: Option<i64>,
}

/// The CPU and foreground history of the processes (ProcessActivityTracker).
#[derive(Debug, Default)]
pub struct ProcessActivityTracker {
    state: Mutex<TrackerState>,
}

static CURRENT: LazyLock<ProcessActivityTracker> = LazyLock::new(ProcessActivityTracker::default);

/// The tracker the app samples and the optimization reads (ProcessActivityTracker.Current).
pub fn current() -> &'static ProcessActivityTracker {
    &CURRENT
}

impl ProcessActivityTracker {
    fn lock(&self) -> MutexGuard<'_, TrackerState> {
        self.state
            .lock()
            .unwrap_or_else(|poisoned| poisoned.into_inner())
    }

    /// Whether the tracker has a recent sample, so its idle information can be trusted (IsActive).
    pub fn is_active(&self, now: i64) -> bool {
        self.lock()
            .last_sample
            .is_some_and(|last| now - last <= STALE_AFTER && now >= last)
    }

    /// Whether a process has been near-idle for at least `minimum` ticks; one seen for the first time is not (IsIdle).
    pub fn is_idle(&self, key: ProcessKey, now: i64, minimum: i64) -> bool {
        match self.lock().processes.get(&key) {
            Some(CpuState {
                idle_since: Some(since),
                ..
            }) => now - since >= minimum,
            _ => false,
        }
    }

    /// The processes that were in the foreground within `window` ticks (GetRecentForeground).
    pub fn get_recent_foreground(&self, now: i64, window: i64) -> Vec<ProcessKey> {
        self.lock()
            .foreground
            .iter()
            .filter(|(_, time)| now - time <= window)
            .map(|(key, _)| *key)
            .collect()
    }

    /// Records the process that owns the foreground window (None for none); entries older than `keep` are forgotten
    /// (RecordForeground).
    pub fn record_foreground(&self, key: Option<ProcessKey>, now: i64, keep: i64) {
        let mut state = self.lock();
        if let Some(key) = key {
            match state.foreground.iter_mut().find(|(known, _)| *known == key) {
                Some(entry) => entry.1 = now,
                None => state.foreground.push((key, now)),
            }
        }
        state.foreground.retain(|(_, time)| now - time <= keep);
    }

    /// Records the CPU time of every process: one whose CPU time grew less than IDLE_CPU_SHARE of one core since the
    /// previous sample becomes (or stays) idle, a busier interval resets it; processes that are gone are forgotten
    /// (Update).
    pub fn update(&self, processes: &[ProcessEntry], now: i64) {
        let mut state = self.lock();
        let mut seen = HashSet::new();
        for process in processes {
            // Without a start time a reused ID could be taken for the same process
            if process.create_time == 0 || process.id == 0 {
                continue;
            }
            let key = process.key();
            seen.insert(key);
            match state.processes.get_mut(&key) {
                Some(cpu) => {
                    let elapsed = now - cpu.last_sample;
                    if elapsed > MAX_SAMPLE_GAP {
                        cpu.idle_since = None;
                        cpu.cpu_time = process.cpu_time;
                        cpu.last_sample = now;
                    } else if elapsed > 0 {
                        cpu.idle_since =
                            if is_idle_interval(cpu.cpu_time, process.cpu_time, elapsed) {
                                cpu.idle_since.or(Some(cpu.last_sample))
                            } else {
                                None
                            };
                        cpu.cpu_time = process.cpu_time;
                        cpu.last_sample = now;
                    }
                }
                None => {
                    state.processes.insert(
                        key,
                        CpuState {
                            cpu_time: process.cpu_time,
                            idle_since: None,
                            last_sample: now,
                        },
                    );
                }
            }
        }
        state.processes.retain(|key, _| seen.contains(key));
        state.last_sample = Some(now);
    }

    /// Samples the given processes (or a new snapshot) and the foreground window (Sample).
    pub fn sample(&self, processes: Option<&[ProcessEntry]>) {
        let now = now_ticks();
        let taken;
        let processes = match processes {
            Some(processes) => processes,
            None => {
                taken = snapshot::take();
                &taken
            }
        };
        self.update(processes, now);

        // A packaged (UWP) app in front counts as the frame host and the app itself
        let foreground = protection::get_foreground_process_ids();
        let mut recorded = false;
        for entry in processes
            .iter()
            .filter(|process| foreground.contains(&process.id))
        {
            self.record_foreground(Some(entry.key()), now, protection::RECENT_FOREGROUND_WINDOW);
            recorded = true;
        }
        if !recorded {
            self.record_foreground(None, now, protection::RECENT_FOREGROUND_WINDOW);
        }
    }
}

/// Whether the CPU time grew less than IDLE_CPU_SHARE of one core over the interval (both in 100 ns ticks)
/// (ProcessActivityTracker.IsIdleInterval).
pub fn is_idle_interval(previous_cpu_time: i64, cpu_time: i64, elapsed: i64) -> bool {
    if elapsed <= 0 {
        return false;
    }
    let used = cpu_time.wrapping_sub(previous_cpu_time).max(0);
    (used as f64) < elapsed as f64 * IDLE_CPU_SHARE
}

// SYSTEM_PERFORMANCE_INFORMATION.PageReadCount: after 4 LARGE_INTEGER (32 bytes) and 12 ULONG (48 bytes)
const PAGE_READ_COUNT_OFFSET: usize = 80;
const BUFFER_SIZE: usize = 1024;
const SYSTEM_PERFORMANCE_INFORMATION: i32 = 2;
/// TimeSpan.TotalSeconds multiplies by this constant (SecondsPerTick).
const SECONDS_PER_TICK: f64 = 1.0 / 10_000_000.0;

/// Short window the service measures right before an automatic run.
pub const SHORT_WINDOW: Duration = Duration::from_secs(2);

struct HardFaults {
    last_count: Option<u32>,
    last_time: i64,
    rate: Option<f64>,
    rate_time: i64,
    unavailable: bool,
}

static HARD_FAULTS: Mutex<HardFaults> = Mutex::new(HardFaults {
    last_count: None,
    last_time: 0,
    rate: None,
    rate_time: 0,
    unavailable: false,
});

fn hard_faults() -> MutexGuard<'static, HardFaults> {
    HARD_FAULTS
        .lock()
        .unwrap_or_else(|poisoned| poisoned.into_inner())
}

/// The pages read per second between two readings of the 32-bit, wrapping counter; None when the interval is not
/// positive (HardFaultMonitor.ComputeRate).
pub fn compute_rate(previous_count: u32, previous_time: i64, count: u32, time: i64) -> Option<f64> {
    let seconds = (time - previous_time) as f64 * SECONDS_PER_TICK;
    if seconds <= 0.0 {
        return None;
    }
    Some(count.wrapping_sub(previous_count) as f64 / seconds)
}

/// The hard page fault rate of the last two samples; None when not sampled, not available or stale
/// (HardFaultMonitor.GetPagesReadPerSecond).
pub fn get_pages_read_per_second() -> Option<f64> {
    let state = hard_faults();
    if state.rate.is_none() || now_ticks() - state.rate_time > STALE_AFTER {
        return None;
    }
    state.rate
}

/// Measures the current rate over a short window: two reads, `window` apart (HardFaultMonitor.Measure).
pub fn measure(window: Duration) {
    sample_hard_faults();
    thread::sleep(window);
    sample_hard_faults();
}

/// Reads the counter and updates the rate; once the counter is not available it is not read again
/// (HardFaultMonitor.Sample).
pub fn sample_hard_faults() {
    let mut state = hard_faults();
    if state.unavailable {
        return;
    }
    let mut buffer = [0u64; BUFFER_SIZE / 8];
    let mut return_length = 0u32;
    // SAFETY: the buffer is BUFFER_SIZE bytes long and lives for the call.
    let status = unsafe {
        NtQuerySystemInformation(
            SYSTEM_PERFORMANCE_INFORMATION,
            buffer.as_mut_ptr().cast(),
            BUFFER_SIZE as u32,
            &mut return_length,
        )
    };
    if status < 0 || (return_length as usize) < PAGE_READ_COUNT_OFFSET + 4 {
        state.unavailable = true;
        return;
    }
    let word = buffer[PAGE_READ_COUNT_OFFSET / 8];
    let count = (word >> ((PAGE_READ_COUNT_OFFSET % 8) * 8)) as u32;
    let now = now_ticks();
    if let Some(last) = state.last_count
        && let Some(rate) = compute_rate(last, state.last_time, count, now)
    {
        state.rate = Some(rate);
        state.rate_time = now;
    }
    state.last_count = Some(count);
    state.last_time = now;
}

#[cfg(test)]
mod tests {
    use super::*;

    const NOW: i64 = 639_330_192_000_000_000;
    const SECOND: i64 = 10_000_000;
    const MINUTE: i64 = 60 * SECOND;

    fn process(id: i32, create_time: i64, cpu_time: i64) -> ProcessEntry {
        ProcessEntry {
            id,
            parent_id: 0,
            name: "app".into(),
            session_id: 1,
            create_time,
            cpu_time,
            working_set: 100 * 1024 * 1024,
            private_working_set: -1,
        }
    }

    fn key(id: i32, create_time: i64) -> ProcessKey {
        ProcessKey { id, create_time }
    }

    #[test]
    fn is_idle_interval_uses_one_percent_of_one_core() {
        let interval = 5 * SECOND;
        let one_percent = interval / 100;
        // Exactly 1% is not idle; anything less is
        assert!(!is_idle_interval(1000, 1000 + one_percent, interval));
        assert!(is_idle_interval(1000, 1000 + one_percent - 1, interval));
        assert!(!is_idle_interval(0, 0, 0));
    }

    #[test]
    fn update_after_a_gap_starts_over() {
        let tracker = ProcessActivityTracker::default();
        for i in 0..=60 {
            tracker.update(&[process(10, 1000, 0)], NOW + 5 * SECOND * i);
        }
        assert!(tracker.is_idle(key(10, 1000), NOW + 5 * MINUTE, 4 * MINUTE));
        // Sleep: a long gap with no CPU time is not proof of idleness
        let resumed = NOW + 5 * MINUTE + MAX_SAMPLE_GAP + MINUTE;
        tracker.update(&[process(10, 1000, 0)], resumed);
        assert!(!tracker.is_idle(key(10, 1000), resumed, 0));
        assert!(tracker.is_active(resumed));
        tracker.update(&[process(10, 1000, 0)], resumed + 5 * SECOND);
        assert!(!tracker.is_idle(key(10, 1000), resumed + 5 * SECOND, MINUTE));
    }

    #[test]
    fn update_service_interval_stays_active_and_counts_idle_time() {
        let tracker = ProcessActivityTracker::default();
        for i in 0..=6 {
            tracker.update(&[process(10, 1000, 0)], NOW + MINUTE * i);
        }
        assert!(tracker.is_active(NOW + 6 * MINUTE + 90 * SECOND));
        assert!(tracker.is_idle(key(10, 1000), NOW + 6 * MINUTE, 5 * MINUTE));
    }

    #[test]
    fn is_idle_needs_the_minimum_idle_time() {
        let tracker = ProcessActivityTracker::default();
        tracker.update(&[process(10, 1000, 0)], NOW);
        assert!(
            !tracker.is_idle(key(10, 1000), NOW, 0),
            "Seen once: not idle yet"
        );
        for i in 1..=60 {
            tracker.update(&[process(10, 1000, 0)], NOW + 5 * SECOND * i);
        }
        assert!(tracker.is_idle(key(10, 1000), NOW + 5 * MINUTE, 5 * MINUTE));
        assert!(!tracker.is_idle(key(10, 1000), NOW + 5 * MINUTE, 6 * MINUTE));
    }

    #[test]
    fn is_idle_resets_when_the_process_gets_busy() {
        let tracker = ProcessActivityTracker::default();
        for i in 0..=10 {
            tracker.update(&[process(10, 1000, 0)], NOW + MINUTE * i);
        }
        assert!(tracker.is_idle(key(10, 1000), NOW + 10 * MINUTE, 5 * MINUTE));
        // A full second of CPU in 5 seconds: 20% of one core
        tracker.update(&[process(10, 1000, SECOND)], NOW + 10 * MINUTE + 5 * SECOND);
        assert!(!tracker.is_idle(key(10, 1000), NOW + 11 * MINUTE, 0));
    }

    #[test]
    fn update_tells_reused_ids_apart_and_forgets_exited_processes() {
        let tracker = ProcessActivityTracker::default();
        for i in 0..=10 {
            tracker.update(&[process(10, 1, 0)], NOW + MINUTE * i);
        }
        assert!(tracker.is_idle(key(10, 1), NOW + 10 * MINUTE, 5 * MINUTE));
        tracker.update(&[process(10, 2, 0)], NOW + 11 * MINUTE);
        assert!(!tracker.is_idle(key(10, 1), NOW + 11 * MINUTE, 0));
        assert!(!tracker.is_idle(key(10, 2), NOW + 11 * MINUTE, 0));
    }

    #[test]
    fn is_active_only_while_sampling() {
        let tracker = ProcessActivityTracker::default();
        assert!(!tracker.is_active(NOW));
        tracker.update(&[], NOW);
        assert!(tracker.is_active(NOW + 30 * SECOND));
        assert!(tracker.is_active(NOW + 2 * MINUTE));
        assert!(!tracker.is_active(NOW + 4 * MINUTE));
    }

    #[test]
    fn recent_foreground_keeps_only_the_last_minutes() {
        let tracker = ProcessActivityTracker::default();
        let keep = protection::RECENT_FOREGROUND_WINDOW;
        tracker.record_foreground(Some(key(1, 1)), NOW, keep);
        tracker.record_foreground(Some(key(2, 2)), NOW + MINUTE, keep);
        tracker.record_foreground(None, NOW + 5 * MINUTE / 2, keep);
        assert_eq!(
            tracker.get_recent_foreground(NOW + 5 * MINUTE / 2, keep),
            [key(2, 2)]
        );
    }

    #[test]
    fn compute_rate_cases() {
        assert_eq!(compute_rate(1000, NOW, 2500, NOW + 5 * SECOND), Some(300.0));
        assert_eq!(
            compute_rate(u32::MAX - 9, NOW, 10, NOW + SECOND),
            Some(20.0)
        );
        assert_eq!(compute_rate(1, NOW, 2, NOW), None);
    }

    #[test]
    fn sampling_fails_safely() {
        sample_hard_faults();
        sample_hard_faults();
        let _ = get_pages_read_per_second();
        current().sample(None);
    }
}
