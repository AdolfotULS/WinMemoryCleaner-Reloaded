//! Away-time maintenance (AwayMaintenance.cs): the user's input (UserInput), when a light pass is due
//! (AwayMaintenancePolicy) and the watcher that stops it as soon as the user is back (AwayInputWatcher).

use crate::{policy, settings::MIN_AWAY_MAINTENANCE_MINUTES, types::areas};
use std::{
    mem,
    sync::mpsc::{self, RecvTimeoutError, Sender},
    thread,
    time::Duration,
};
use windows_sys::Win32::{
    Foundation::HANDLE,
    System::{SystemInformation::GetTickCount, Threading::SetEvent},
    UI::Input::KeyboardAndMouse::{GetLastInputInfo, LASTINPUTINFO},
};

const TICKS_PER_MINUTE: i64 = 600_000_000;

/// The tick (GetTickCount milliseconds) of the last input of the session; None when it cannot be read
/// (UserInput.GetLastInputTick).
pub fn get_last_input_tick() -> Option<u32> {
    let mut info = LASTINPUTINFO {
        cbSize: mem::size_of::<LASTINPUTINFO>() as u32,
        dwTime: 0,
    };
    // SAFETY: the struct has its size set; the call only writes it.
    (unsafe { GetLastInputInfo(&mut info) } != 0).then_some(info.dwTime)
}

/// How long the user has given no input, in ticks; None when unknown (UserInput.GetIdleTime).
pub fn get_idle_time() -> Option<i64> {
    // SAFETY: no arguments.
    get_last_input_tick().map(|last| compute_idle_time(last, unsafe { GetTickCount() }))
}

/// The time since the last input, in ticks, from two 32-bit GetTickCount values that wrap after 49.7 days
/// (UserInput.ComputeIdleTime).
pub fn compute_idle_time(last_input_tick: u32, now_tick: u32) -> i64 {
    now_tick.wrapping_sub(last_input_tick) as i64 * 10_000
}

/// Whether the user gave input since the pass started; an unreadable tick is no input (UserInput.HasInputSince).
pub fn has_input_since(start_tick: u32, current_tick: Option<u32>) -> bool {
    current_tick.is_some_and(|tick| tick != start_tick)
}

/// The memory areas of a pass, in the order they run (AwayMaintenancePolicy.Areas).
pub const AREAS: u32 =
    areas::STANDBY_LIST_LOW_PRIORITY | areas::WORKING_SET | areas::COMBINED_PAGE_LIST;

/// At or above this commit charge (share of the commit limit) memory is under pressure.
pub const COMMIT_PERCENTAGE: i32 = 85;

/// The free physical memory below which memory is under pressure when the memory usage trigger is off.
pub const DEFAULT_FREE_PERCENTAGE: i32 = 20;

/// The time between two passes, also after one the user interrupted (ticks, 30 minutes).
pub const COOLDOWN: i64 = 30 * TICKS_PER_MINUTE;

/// How often the input is checked during a pass.
pub const INPUT_POLL_INTERVAL: Duration = Duration::from_millis(250);

/// Whether memory is under pressure: free memory at or below the trigger (DEFAULT_FREE_PERCENTAGE when off), or commit
/// at or above COMMIT_PERCENTAGE (AwayMaintenancePolicy.IsUnderPressure).
pub fn is_under_pressure(
    free_percentage: i32,
    commit_percentage: i32,
    memory_usage_threshold: i32,
) -> bool {
    let free_threshold = if memory_usage_threshold > 0 {
        memory_usage_threshold
    } else {
        DEFAULT_FREE_PERCENTAGE
    };
    free_percentage <= free_threshold || commit_percentage >= COMMIT_PERCENTAGE
}

/// Whether a pass started within COOLDOWN; a clock moved back does not block it (AwayMaintenancePolicy.IsCoolingDown).
pub fn is_cooling_down(last_run: Option<i64>, now: i64) -> bool {
    last_run.is_some_and(|last| now >= last && now - last < COOLDOWN)
}

/// Whether a pass is due (AwayMaintenancePolicy.IsDue). `idle` in ticks; times in UTC ticks.
#[allow(clippy::too_many_arguments)]
pub fn is_due(
    enabled: bool,
    paused: bool,
    full_screen: bool,
    idle: Option<i64>,
    away_minutes: i32,
    free_percentage: i32,
    commit_percentage: i32,
    memory_usage_threshold: i32,
    last_run: Option<i64>,
    now: i64,
) -> bool {
    let Some(idle) = idle else {
        return false;
    };
    if !enabled || paused || full_screen {
        return false;
    }
    if idle < MIN_AWAY_MAINTENANCE_MINUTES.max(away_minutes) as i64 * TICKS_PER_MINUTE {
        return false;
    }
    if is_cooling_down(last_run, now) {
        return false;
    }
    is_under_pressure(free_percentage, commit_percentage, memory_usage_threshold)
}

/// The memory areas of a pass on this system; with the safe mode the combined page list is left out
/// (AwayMaintenancePolicy.GetAreas).
pub fn get_areas(
    has_working_set: bool,
    has_standby_list: bool,
    has_combined_page_list: bool,
    defer_working_set: bool,
    safe_mode: bool,
) -> u32 {
    let mut areas = AREAS;
    if !has_working_set || defer_working_set {
        areas &= !areas::WORKING_SET;
    }
    if !has_standby_list {
        areas &= !areas::STANDBY_LIST_LOW_PRIORITY;
    }
    if !has_combined_page_list {
        areas &= !areas::COMBINED_PAGE_LIST;
    }
    // Same policy as the other automatic runs
    if safe_mode {
        areas &= !policy::UNSAFE_AUTOMATIC_AREAS;
    }
    areas
}

/// Whether a pass may start: not while another optimization runs, nor while the service runs; the service state is read
/// only when no optimization runs (AwayMaintenancePolicy.CanStart).
pub fn can_start(optimization_running: bool, is_service_running: impl FnOnce() -> bool) -> bool {
    !optimization_running && !is_service_running()
}

/// Cancels a pass as soon as the user gives input: a background thread reads the last input every INPUT_POLL_INTERVAL
/// until it is disposed or dropped (AwayInputWatcher).
pub struct AwayInputWatcher {
    stop: Option<Sender<()>>,
    done: mpsc::Receiver<()>,
}

impl AwayInputWatcher {
    /// Starts watching. `cancel` is the pass's cancellation event (set on input); `read_last_input_tick` reads the tick of
    /// the last input (`get_last_input_tick`).
    pub fn new(
        start_tick: u32,
        cancel: HANDLE,
        read_last_input_tick: impl Fn() -> Option<u32> + Send + 'static,
    ) -> Self {
        let (stop, stopped) = mpsc::channel::<()>();
        let (finished, done) = mpsc::channel::<()>();
        // The handle crosses to the thread as a number; the caller keeps the event open while the pass runs
        let cancel = cancel as usize;
        let _ = thread::Builder::new()
            .name("AwayInputWatcher".into())
            .spawn(move || {
                while let Err(RecvTimeoutError::Timeout) = stopped.recv_timeout(INPUT_POLL_INTERVAL)
                {
                    if has_input_since(start_tick, read_last_input_tick()) {
                        // SAFETY: the caller's event; setting a closed one only fails (the pass already ended).
                        unsafe { SetEvent(cancel as HANDLE) };
                        break;
                    }
                }
                let _ = finished.send(());
            });
        Self {
            stop: Some(stop),
            done,
        }
    }

    /// Stops watching and waits up to 2 seconds for the thread, which wakes up at once (AwayInputWatcher.Dispose).
    pub fn dispose(&mut self) {
        if let Some(stop) = self.stop.take() {
            drop(stop);
            let _ = self.done.recv_timeout(Duration::from_secs(2));
        }
    }
}

impl Drop for AwayInputWatcher {
    fn drop(&mut self) {
        self.dispose();
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::sync::{
        Arc,
        atomic::{AtomicU32, Ordering},
    };
    use windows_sys::Win32::{
        Foundation::{CloseHandle, WAIT_OBJECT_0},
        System::Threading::{CreateEventW, WaitForSingleObject},
    };

    const NOW: i64 = 639_330_192_000_000_000;
    const SECOND: i64 = 10_000_000;

    #[test]
    fn compute_idle_time_handles_the_tick_wrap() {
        assert_eq!(compute_idle_time(1000, 61000), 60 * SECOND);
        assert_eq!(compute_idle_time(u32::MAX - 999, 1000), 2 * SECOND);
        assert_eq!(compute_idle_time(5000, 5000), 0);
    }

    #[test]
    fn has_input_since_only_a_new_tick_is_input() {
        assert!(!has_input_since(100, Some(100)));
        assert!(!has_input_since(100, None));
        assert!(has_input_since(100, Some(101)));
    }

    #[test]
    fn is_under_pressure_cases() {
        for (free, commit, threshold, expected) in [
            (25, 50, 30, true),
            (30, 50, 30, true),
            (40, 50, 30, false),
            (40, 85, 30, true),
            (19, 50, 0, true),
            (21, 84, 0, false),
        ] {
            assert_eq!(is_under_pressure(free, commit, threshold), expected);
        }
    }

    #[test]
    fn is_cooling_down_thirty_minutes_after_the_start() {
        assert!(!is_cooling_down(None, NOW));
        assert!(is_cooling_down(Some(NOW), NOW + 29 * TICKS_PER_MINUTE));
        assert!(!is_cooling_down(Some(NOW), NOW + 30 * TICKS_PER_MINUTE));
        assert!(!is_cooling_down(Some(NOW), NOW - 5 * TICKS_PER_MINUTE));
    }

    #[allow(clippy::too_many_arguments)]
    fn due(
        enabled: bool,
        paused: bool,
        full_screen: bool,
        idle_minutes: Option<f64>,
        away: i32,
        free: i32,
        last_run: Option<i64>,
    ) -> bool {
        let idle = idle_minutes.map(|minutes| (minutes * TICKS_PER_MINUTE as f64) as i64);
        is_due(
            enabled,
            paused,
            full_screen,
            idle,
            away,
            free,
            50,
            30,
            last_run,
            NOW,
        )
    }

    #[test]
    fn is_due_needs_every_condition() {
        assert!(due(true, false, false, Some(15.0), 10, 10, None));
        assert!(!due(false, false, false, Some(15.0), 10, 10, None), "off");
        assert!(!due(true, true, false, Some(15.0), 10, 10, None), "paused");
        assert!(
            !due(true, false, true, Some(15.0), 10, 10, None),
            "fullscreen"
        );
        assert!(
            !due(true, false, false, None, 10, 10, None),
            "input unknown"
        );
        assert!(
            !due(true, false, false, Some(9.9), 10, 10, None),
            "not away yet"
        );
        assert!(
            !due(true, false, false, Some(15.0), 10, 60, None),
            "no pressure"
        );
        assert!(
            !due(
                true,
                false,
                false,
                Some(15.0),
                10,
                10,
                Some(NOW - 10 * TICKS_PER_MINUTE)
            ),
            "cooldown"
        );
        assert!(due(
            true,
            false,
            false,
            Some(15.0),
            10,
            10,
            Some(NOW - 31 * TICKS_PER_MINUTE)
        ));
        // Away minutes below the minimum use the minimum
        assert!(!due(true, false, false, Some(0.5), 0, 10, None));
        assert!(due(true, false, false, Some(1.0), 0, 10, None));
    }

    #[test]
    fn areas_never_include_the_full_standby_list_or_unsafe_lists() {
        let forbidden = areas::STANDBY_LIST
            | areas::MODIFIED_PAGE_LIST
            | areas::REGISTRY_CACHE
            | areas::MODIFIED_FILE_CACHE
            | areas::SYSTEM_FILE_CACHE;
        assert_eq!(AREAS & forbidden, areas::NONE);
        assert_eq!(get_areas(true, true, true, false, false), AREAS);
    }

    #[test]
    fn get_areas_drops_what_the_system_cannot_do_and_the_deferred_working_set() {
        assert_eq!(
            get_areas(true, true, true, true, false),
            areas::STANDBY_LIST_LOW_PRIORITY | areas::COMBINED_PAGE_LIST
        );
        assert_eq!(
            get_areas(true, true, false, false, false),
            areas::STANDBY_LIST_LOW_PRIORITY | areas::WORKING_SET
        );
        assert_eq!(get_areas(false, false, false, false, false), areas::NONE);
        let safe = get_areas(true, true, true, false, true);
        assert_eq!(safe & policy::UNSAFE_AUTOMATIC_AREAS, areas::NONE);
        assert_eq!(safe, areas::STANDBY_LIST_LOW_PRIORITY | areas::WORKING_SET);
    }

    #[test]
    fn can_start_not_while_another_optimization_or_the_service_runs() {
        let mut reads = 0;
        assert!(can_start(false, || {
            reads += 1;
            false
        }));
        assert!(!can_start(false, || true));
        assert!(!can_start(true, || {
            reads += 1;
            false
        }));
        assert_eq!(reads, 1);
    }

    fn event() -> HANDLE {
        // SAFETY: a new unnamed manual-reset event.
        unsafe { CreateEventW(std::ptr::null(), 1, 0, std::ptr::null()) }
    }

    fn is_set(event: HANDLE, milliseconds: u32) -> bool {
        // SAFETY: waits on the test's own event.
        unsafe { WaitForSingleObject(event, milliseconds) == WAIT_OBJECT_0 }
    }

    #[test]
    fn watcher_cancels_on_input() {
        let tick = Arc::new(AtomicU32::new(100));
        let cancel = event();
        {
            let read = tick.clone();
            let _watcher =
                AwayInputWatcher::new(100, cancel, move || Some(read.load(Ordering::SeqCst)));
            thread::sleep(Duration::from_millis(400));
            assert!(!is_set(cancel, 0), "no input yet");
            tick.store(200, Ordering::SeqCst);
            assert!(is_set(cancel, 5000), "input must cancel the pass");
        }
        // SAFETY: created above, the watcher is gone.
        unsafe { CloseHandle(cancel) };
    }

    #[test]
    fn watcher_dispose_stops_watching() {
        let tick = Arc::new(AtomicU32::new(100));
        let cancel = event();
        let read = tick.clone();
        AwayInputWatcher::new(100, cancel, move || Some(read.load(Ordering::SeqCst))).dispose();
        tick.store(200, Ordering::SeqCst);
        thread::sleep(Duration::from_millis(400));
        assert!(!is_set(cancel, 0));
        // SAFETY: created above, the watcher is gone.
        unsafe { CloseHandle(cancel) };
        let _ = get_idle_time();
    }
}
