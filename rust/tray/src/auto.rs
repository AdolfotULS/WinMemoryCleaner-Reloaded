//! The optimizations of the tray (menu, hotkey, middle click, the window over the pipe) and the automatic ones, as the
//! app's MainViewModel ran them: OptimizeAsync/OptimizeCore, MonitorApp (every minute, or at once when Windows signals
//! low memory) and MonitorComputer (every 5 s: process activity, hard faults, away-time maintenance).

use crate::text::Texts;
use ramsweep_engine::{
    activity, away, efficiency,
    engine::{self, Engine},
    pause, policy,
    pressure::{self, MemoryPressureSignal},
    settings::{Settings, now_ticks},
    snapshot,
    start_monitor::ProcessStartMonitor,
    types::{Memory, Priority, Reason, areas},
    wide,
};
use std::{
    collections::VecDeque,
    ptr,
    sync::{
        LazyLock, Mutex, PoisonError,
        atomic::{AtomicUsize, Ordering},
    },
    thread,
    time::Duration,
};
use windows_sys::Win32::{
    Foundation::{CloseHandle, HANDLE, WAIT_OBJECT_0},
    System::{
        Services::{
            CloseServiceHandle, OpenSCManagerW, OpenServiceW, QueryServiceStatus,
            SC_MANAGER_CONNECT, SERVICE_QUERY_STATUS, SERVICE_RUNNING, SERVICE_STATUS,
        },
        SystemInformation::GetTickCount,
        Threading::{
            CreateEventW, GetCurrentProcess, HIGH_PRIORITY_CLASS, IDLE_PRIORITY_CLASS,
            NORMAL_PRIORITY_CLASS, SetPriorityClass, WaitForSingleObject,
        },
    },
    UI::WindowsAndMessaging::{PostMessageW, WM_APP},
};

/// The engine: one optimization at a time and one trim history for the tray and its window.
pub static ENGINE: LazyLock<Engine> = LazyLock::new(Engine::default);

/// Posted to the tray window when an optimization starts or ends: the icon shows ENGINE.is_running().
pub const WM_OPTIMIZING: u32 = WM_APP + 2;
/// Posted when NOTIFICATIONS has a (title, text) to show.
pub const WM_NOTIFY: u32 = WM_APP + 3;
/// The window was closed with "close to the notification area" off: the tray ends too.
pub const WM_EXIT: u32 = WM_APP + 4;

/// The notifications for the tray window to show (a queue, so nothing crosses PostMessageW as a pointer).
pub static NOTIFICATIONS: Mutex<VecDeque<(String, String)>> = Mutex::new(VecDeque::new());

/// The last optimization the tray ran by itself, for the window to show: (number from 1, UTC ticks, details).
pub static LAST_RESULT: Mutex<Option<(u64, i64, String)>> = Mutex::new(None);

const MONITOR_APP_PERIOD: Duration = Duration::from_secs(60);
const MONITOR_COMPUTER_PERIOD: Duration = Duration::from_secs(5);
/// Below this, a change of the memory numbers is noise (OptimizationResult.NoiseBytes).
const NOISE_BYTES: i64 = 1024 * 1024;

static WINDOW: AtomicUsize = AtomicUsize::new(0);

/// The automatic optimization's own state (MainViewModel fields). Times are UTC .NET ticks.
struct Auto {
    last_by_interval: i64,
    last_by_memory_usage: i64,
    last_pressure_evaluation: Option<i64>,
    last_away: Option<i64>,
    // The settings these timestamps were set for: changing them starts the wait again, as the window did
    interval: i32,
    memory_usage: i32,
    start_monitor: ProcessStartMonitor,
}

static AUTO: LazyLock<Mutex<Auto>> = LazyLock::new(|| {
    let settings = Settings::load();
    Mutex::new(Auto {
        last_by_interval: now_ticks(),
        last_by_memory_usage: now_ticks(),
        last_pressure_evaluation: None,
        last_away: None,
        interval: settings.auto_optimization_interval,
        memory_usage: settings.auto_optimization_memory_usage,
        start_monitor: ProcessStartMonitor::default(),
    })
});

fn auto() -> std::sync::MutexGuard<'static, Auto> {
    let mut auto = AUTO.lock().unwrap_or_else(PoisonError::into_inner);
    let settings = Settings::load();
    if auto.interval != settings.auto_optimization_interval {
        auto.interval = settings.auto_optimization_interval;
        auto.last_by_interval = now_ticks();
    }
    if auto.memory_usage != settings.auto_optimization_memory_usage {
        auto.memory_usage = settings.auto_optimization_memory_usage;
        auto.last_by_memory_usage = now_ticks();
    }
    auto
}

pub fn post(message: u32, wparam: usize, lparam: isize) {
    let window = WINDOW.load(Ordering::Relaxed);
    if window != 0 {
        // SAFETY: posting to the tray window; a destroyed window only makes the call fail.
        unsafe { PostMessageW(window as _, message, wparam, lparam) };
    }
}

/// Starts the automatic optimization's monitors, which tell the tray window what happens.
pub fn start(window: *mut core::ffi::c_void) {
    WINDOW.store(window as usize, Ordering::Relaxed);
    let _ = thread::Builder::new()
        .name("MonitorApp".into())
        .spawn(monitor_app);
    let _ = thread::Builder::new()
        .name("MonitorComputer".into())
        .spawn(monitor_computer);
}

/// Starts an optimization on its own thread (menu, hotkey, middle click). Ignored while another one runs.
pub fn optimize_async(reason: Reason) {
    let _ = thread::Builder::new()
        .name("Optimize".into())
        .spawn(move || optimize(reason, None, &|| false));
}

/// Runs an optimization on this thread (OptimizeAsync and OptimizeCore): the policy picks the areas unless they are
/// fixed, an automatic run with nothing to do does not start, and the result is announced unless the run was
/// cancelled. Returns whether it started (it is ignored while another one runs).
pub fn optimize(reason: Reason, fixed_areas: Option<u32>, cancelled: &dyn Fn() -> bool) -> bool {
    // Ignored while another one runs, before reading anything
    if ENGINE.is_running() {
        return false;
    }
    let settings = Settings::load();
    let processes = snapshot::take();
    let before = ENGINE.memory_with(&processes);
    let selected = fixed_areas.unwrap_or_else(|| {
        policy::get_memory_areas(&settings, reason, settings.memory_areas, Some(&before))
    });
    if reason != Reason::Manual && !policy::has_work_to_do(selected) {
        return false;
    }

    // The start is told once the engine holds the run (the first step), so an ignored run never shows
    let ran = ENGINE.optimize(reason, selected, false, cancelled, &mut |value, _| {
        if value == 1 {
            post(WM_OPTIMIZING, 0, 0);
        }
    });
    post(WM_OPTIMIZING, 0, 0);
    let Some(errors) = ran else {
        return false;
    };
    // The app logged each area that failed as an error
    for (area, error) in &errors {
        crate::eventlog::error("Optimize", &format!("area 0x{area:X}: {error}"));
    }

    let after = ENGINE.memory();
    let (free, available) = measure(&before, &after);
    // Automatic runs that free little back off the memory usage check
    policy::record_optimization_result(reason, available);

    // A run stopped because the user came back is not announced. The open window always shows the result (it asks for it);
    // the setting only turns the Windows notification on or off
    if !cancelled() {
        let texts = Texts::load(&settings.language);
        let details = result_details(&texts, &settings, reason, &before, &after, free, available);
        {
            let mut last = LAST_RESULT.lock().unwrap_or_else(PoisonError::into_inner);
            let number = last.as_ref().map_or(1, |last| last.0 + 1);
            *last = Some((number, now_ticks(), details.clone()));
        }
        if settings.show_optimization_notifications {
            notify(texts.get("MemoryOptimized"), details);
        }
    }
    true
}

/// Shows a notification from the tray icon (the tray window shows it on its thread).
pub fn notify(title: String, text: String) {
    NOTIFICATIONS
        .lock()
        .unwrap_or_else(PoisonError::into_inner)
        .push_back((title, text));
    post(WM_NOTIFY, 0, 0);
}

/// An optimization the window asked for over the pipe: the window picked the areas and shows the result itself; it waits
/// for an optimization already running, as the window's own run waited for its turn.
pub fn run_for_window(
    reason: Reason,
    selected: u32,
    cancelled: &dyn Fn() -> bool,
    progress: &mut dyn FnMut(u8, &str),
) {
    ENGINE.optimize(reason, selected, true, cancelled, &mut |value, key| {
        if value == 1 {
            post(WM_OPTIMIZING, 0, 0);
        }
        progress(value, key);
    });
    post(WM_OPTIMIZING, 0, 0);
}

/// Free memory gained and available memory gained (OptimizationResult.Measure): purging the standby list only moves
/// memory between them.
fn measure(before: &Memory, after: &Memory) -> (i64, i64) {
    let free =
        |memory: &Memory| 0.max(memory.physical.free_bytes - 0.max(memory.standby_list_bytes));
    (
        free(after) - free(before),
        after.physical.free_bytes - before.physical.free_bytes,
    )
}

/// The notification text of a run (OptimizeCore: the reason, the physical memory result and, if shown, the virtual one).
fn result_details(
    texts: &Texts,
    settings: &Settings,
    reason: Reason,
    before: &Memory,
    after: &Memory,
    free: i64,
    available: i64,
) -> String {
    let unchanged = texts.get("MemoryUnchanged");
    let size = |bytes: i64, signed: bool| {
        let sign = match (signed, bytes < 0) {
            (false, _) => "",
            (true, true) => "-",
            (true, false) => "+",
        };
        let (value, unit) = memory_unit(bytes.abs());
        format!("{sign}{} {unit}", texts.number(value))
    };
    let (physical, percentage) = if free >= NOISE_BYTES {
        let available = if available.abs() < NOISE_BYTES {
            unchanged
        } else {
            size(available, true)
        };
        (
            texts
                .get("MemoryFreedWithAvailable")
                .replace("{0}", &size(free, false))
                .replace("{1}", &available),
            Some(free),
        )
    } else if available.abs() >= NOISE_BYTES {
        (
            texts
                .get("MemoryAvailableChange")
                .replace("{0}", &size(available, true)),
            Some(available.abs()),
        )
    } else {
        (unchanged, None)
    };
    let physical = match percentage {
        Some(bytes) => format!(
            "{physical} ({}%)",
            texts.number(policy::get_percentage(bytes, after.physical.total_bytes))
        ),
        None => physical,
    };
    let reason = texts.get(match reason {
        Reason::LowMemory => "LowMemory",
        Reason::Manual => "Manual",
        Reason::Schedule => "Schedule",
        Reason::ProcessStart => "ProcessStart",
        Reason::Away => "AwayMaintenance",
    });
    let mut details = format!(
        "{}: {reason}\r\n{}: {physical}",
        texts.get("Reason"),
        texts.get("PhysicalMemory")
    );
    if settings.show_virtual_memory {
        let change = after.virtual_memory.free_bytes - before.virtual_memory.free_bytes;
        let (value, unit) = memory_unit(change.abs());
        details += &format!(
            "\r\n{}: {} {unit}",
            texts.get("VirtualMemory"),
            texts.number(value)
        );
    }
    details
}

/// The size in the largest unit that keeps it at 1 or more (ExtensionMethods.ToMemoryUnit).
fn memory_unit(bytes: i64) -> (f64, &'static str) {
    const UNITS: [&str; 9] = ["B", "KB", "MB", "GB", "TB", "PB", "EB", "ZB", "YB"];
    if bytes < 1024 {
        return (bytes as f64, "B");
    }
    let magnitude = ((bytes as f64).ln() / 1024f64.ln()) as usize;
    (
        bytes as f64 / 1024f64.powi(magnitude as i32),
        UNITS[magnitude.min(8)],
    )
}

/// Whether the RamSweep Windows service runs: it optimizes automatically itself, so the tray must not do it twice.
fn is_service_running() -> bool {
    // SAFETY: the handles are closed below; the status is written into a local struct.
    unsafe {
        let manager = OpenSCManagerW(ptr::null(), ptr::null(), SC_MANAGER_CONNECT);
        if manager.is_null() {
            return false;
        }
        let service = OpenServiceW(manager, wide("RamSweep").as_ptr(), SERVICE_QUERY_STATUS);
        let mut status: SERVICE_STATUS = std::mem::zeroed();
        let running = !service.is_null()
            && QueryServiceStatus(service, &mut status) != 0
            && status.dwCurrentState == SERVICE_RUNNING;
        if !service.is_null() {
            CloseServiceHandle(service);
        }
        CloseServiceHandle(manager);
        running
    }
}

/// The process priority of the setting (App.SetPriority): the tray is the process that optimizes.
fn set_priority(priority: Priority) {
    let class = match priority {
        Priority::Low => IDLE_PRIORITY_CLASS,
        Priority::Normal => NORMAL_PRIORITY_CLASS,
        Priority::High => HIGH_PRIORITY_CLASS,
    };
    // SAFETY: the pseudo handle of this process.
    unsafe { SetPriorityClass(GetCurrentProcess(), class) };
}

/// An event that is never set: the monitors run until the process ends.
fn never() -> HANDLE {
    // SAFETY: an unnamed manual-reset event, kept for the life of the process.
    unsafe { CreateEventW(ptr::null(), 1, 0, ptr::null()) }
}

/// MonitorApp: every minute (or at once when Windows signals low memory), the automatic optimization that is due.
fn monitor_app() {
    let signal = MemoryPressureSignal::create();
    let cancel = never();
    loop {
        signal.wait_for_period(cancel, MONITOR_APP_PERIOD, on_low_memory_signal);
        if ENGINE.is_running() {
            continue;
        }
        let settings = Settings::load();
        set_priority(settings.run_on_priority);
        // The Windows service optimizes automatically with the same settings; it cannot see the user's fullscreen apps
        if is_service_running() {
            policy::publish_user_busy(&settings);
            continue;
        }
        check_auto_optimization(&settings, false);
    }
}

/// Starts the automatic optimization that is due, if any (interval, memory usage or a watched app started).
fn check_auto_optimization(settings: &Settings, low_memory_signaled: bool) {
    let reason = {
        let mut auto = auto();
        if pause::is_paused() {
            // Read the started apps anyway, so they do not trigger an optimization when it resumes
            auto.start_monitor.check_running(settings);
            return;
        }
        if settings.memory_areas == areas::NONE {
            return;
        }
        let memory = ENGINE.memory();
        let mut reason = policy::get_due_reason(
            settings,
            Some(&memory),
            auto.last_by_interval,
            auto.last_by_memory_usage,
            low_memory_signaled,
        );
        if reason.is_none() && auto.start_monitor.check_running(settings).is_some() {
            reason = Some(Reason::ProcessStart);
        }
        reason
    };
    if let Some(reason) = reason {
        run_automatic(reason);
    }
}

/// Runs an automatic optimization and, only if it started, moves its timestamp.
fn run_automatic(reason: Reason) {
    if optimize(reason, None, &|| false) {
        let mut auto = auto();
        match reason {
            Reason::Schedule => auto.last_by_interval = now_ticks(),
            Reason::LowMemory => auto.last_by_memory_usage = now_ticks(),
            _ => {}
        }
    }
}

/// Windows signaled low memory: the automatic optimization now when it is due, with the usual cooldown, back-off, pause
/// and fullscreen rules (OnLowMemorySignal).
fn on_low_memory_signal() {
    let settings = Settings::load();
    let now = now_ticks();
    {
        let mut auto = auto();
        if !pressure::should_evaluate(
            auto.last_pressure_evaluation,
            now,
            settings.auto_optimization_memory_usage,
            auto.last_by_memory_usage,
            now,
            policy::low_gain_runs(),
            pressure::is_severe_pressure,
            pause::is_paused,
        ) {
            return;
        }
        auto.last_pressure_evaluation = Some(now);
    }
    if ENGINE.is_running() || settings.memory_areas == areas::NONE || is_service_running() {
        return;
    }
    let reason = {
        let auto = auto();
        policy::get_due_reason(
            &settings,
            Some(&ENGINE.memory()),
            auto.last_by_interval,
            auto.last_by_memory_usage,
            true,
        )
    };
    if let Some(reason) = reason {
        // Not Schedule means memory usage here, as in the app
        if optimize(reason, None, &|| false) {
            let mut auto = auto();
            if reason == Reason::Schedule {
                auto.last_by_interval = now_ticks();
            } else {
                auto.last_by_memory_usage = now_ticks();
            }
        }
    }
}

/// MonitorComputer: every 5 s, process activity and hard page faults for the automatic runs, and away-time maintenance.
fn monitor_computer() {
    loop {
        let processes = snapshot::take();
        // Sampled even while optimizing, so an optimization does not look like activity
        activity::current().sample(Some(&processes));
        activity::sample_hard_faults();

        // Busy background apps in efficiency mode while the user is active; restores them when the mode is off
        let settings = Settings::load();
        efficiency::update_current(
            &processes,
            settings.background_efficiency_mode,
            &engine::exclusion_list_snapshot(&settings),
        );

        if !ENGINE.is_running() {
            check_away_maintenance(&ENGINE.memory_with(&processes));
        }
        thread::sleep(MONITOR_COMPUTER_PERIOD);
    }
}

/// Starts an away-time maintenance pass when it is due; it stops as soon as the user gives input, and the next one
/// waits for the cooldown even if this one was interrupted (CheckAwayMaintenance).
fn check_away_maintenance(memory: &Memory) {
    let settings = Settings::load();
    if !settings.away_maintenance {
        return;
    }
    let Some(last_input) = away::get_last_input_tick() else {
        return;
    };
    let now = now_ticks();
    // SAFETY: no arguments.
    let idle = away::compute_idle_time(last_input, unsafe { GetTickCount() });
    let last_away = auto().last_away;
    let is_due = |paused, busy| {
        away::is_due(
            true,
            paused,
            busy,
            Some(idle),
            settings.away_maintenance_minutes,
            memory.physical.free_percentage,
            memory.virtual_memory.used_percentage,
            settings.auto_optimization_memory_usage,
            last_away,
            now,
        )
    };
    // The cheap checks first; the pause (registry) and the fullscreen state only when the rest says it is due
    if !is_due(false, false) || !is_due(pause::is_paused(), policy::is_user_busy()) {
        return;
    }
    if !away::can_start(ENGINE.is_running(), is_service_running) {
        return;
    }
    let selected = away::get_areas(
        true,
        true,
        true,
        policy::should_defer_working_set(activity::get_pages_read_per_second(), Some(memory)),
        settings.auto_optimization_safe_mode,
    );
    if !policy::has_work_to_do(selected) {
        return;
    }

    // Also after an interrupted pass: the cooldown counts from the start
    auto().last_away = Some(now);
    let cancel = never();
    let watcher = away::AwayInputWatcher::new(last_input, cancel, away::get_last_input_tick);
    let cancel = cancel as usize;
    let _ = thread::Builder::new().name("Away".into()).spawn(move || {
        // SAFETY: the event stays open until the pass and its watcher are done.
        let cancelled = || unsafe { WaitForSingleObject(cancel as HANDLE, 0) } == WAIT_OBJECT_0;
        optimize(Reason::Away, Some(selected), &cancelled);
        drop(watcher);
        // SAFETY: nothing uses the event anymore.
        unsafe { CloseHandle(cancel as HANDLE) };
    });
}

#[cfg(test)]
mod tests {
    use super::*;
    use ramsweep_engine::types::MemoryStats;

    #[test]
    fn memory_units_like_the_app() {
        assert_eq!(memory_unit(1023), (1023.0, "B"));
        assert_eq!(memory_unit(1024), (1.0, "KB"));
        assert_eq!(memory_unit(1536 * 1024 * 1024), (1.5, "GB"));
    }

    #[test]
    fn purging_the_standby_list_only_moves_memory() {
        let memory = |free, standby| Memory {
            physical: MemoryStats::new(free, 16 << 30, None),
            standby_list_bytes: standby,
            ..Memory::default()
        };
        // Available unchanged, standby turned free: freed, nothing gained in available
        assert_eq!(
            measure(&memory(4 << 30, 3 << 30), &memory(4 << 30, 0)),
            (3 << 30, 0)
        );
    }

    #[test]
    fn result_text_says_what_changed() {
        let texts = Texts::load("en");
        let settings = Settings::default();
        let memory = |free| Memory {
            physical: MemoryStats::new(free, 16 << 30, None),
            ..Memory::default()
        };
        let (before, after) = (memory(4 << 30), memory(5 << 30));
        let details = result_details(
            &texts,
            &settings,
            Reason::Manual,
            &before,
            &after,
            1 << 30,
            1 << 30,
        );
        assert!(
            details.contains("1 GB") && details.contains("+1 GB") && details.contains("(6.3%)"),
            "{details}"
        );
        let details = result_details(&texts, &settings, Reason::Schedule, &before, &before, 0, 0);
        assert!(
            details.ends_with(&texts.get("MemoryUnchanged")),
            "{details}"
        );
    }
}
