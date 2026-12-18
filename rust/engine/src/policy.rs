//! The automatic optimization policy shared by the app and the Windows service (OptimizationPolicy.cs). Times are UTC
//! .NET ticks (`settings::now_ticks`).

use crate::{
    activity, protection, quiet,
    settings::{self, Settings, Value, now_ticks},
    snapshot,
    types::{Memory, ProcessEntry, Reason, areas},
    wide,
};
use std::{
    collections::HashSet,
    ptr,
    sync::atomic::{AtomicI32, Ordering},
};
use windows_sys::Win32::{
    System::{
        Registry::{
            HKEY, HKEY_LOCAL_MACHINE, KEY_WRITE, REG_MULTI_SZ, RRF_RT_REG_MULTI_SZ, RegCloseKey,
            RegCreateKeyExW, RegGetValueW, RegSetValueExW,
        },
        RemoteDesktop::ProcessIdToSessionId,
        Threading::GetCurrentProcessId,
    },
    UI::WindowsAndMessaging::{GetForegroundWindow, GetWindowThreadProcessId},
};

const BYTES_PER_GIGABYTE: i64 = 1024 * 1024 * 1024;
const BYTES_PER_MEGABYTE: i64 = 1024 * 1024;
const TICKS_PER_MINUTE: i64 = 600_000_000;
/// TimeSpan.TotalHours multiplies by this constant (HoursPerTick), it does not divide.
const HOURS_PER_TICK: f64 = 1.0 / 36_000_000_000.0;
const FOREGROUND_PROCESS_UNTIL: &str = "ForegroundProcessUntil";
const FOREGROUND_PROCESS: &str = "ForegroundProcess";
const APP_SESSION_UNTIL: &str = "AppSessionUntil";
const APP_SESSION: &str = "AppSession";
const PROTECTED_PROCESSES_UNTIL: &str = "ProtectedProcessesUntil";
const PROTECTED_PROCESSES: &str = "ProtectedProcesses";
const USER_BUSY_UNTIL: &str = "UserBusyUntil";
const USER_BUSY_EXPIRATION: i64 = 3 * TICKS_PER_MINUTE;

/// The memory usage cooldown, in minutes (Constants.App.AutoOptimizationMemoryUsageInterval).
pub const AUTO_OPTIMIZATION_MEMORY_USAGE_INTERVAL: i32 = 5;

/// Automatic runs never flush these areas while the safe mode is on.
pub const UNSAFE_AUTOMATIC_AREAS: u32 =
    areas::COMBINED_PAGE_LIST | areas::MODIFIED_PAGE_LIST | areas::REGISTRY_CACHE;

/// Below this available physical memory the system is under severe pressure.
pub const SEVERE_AVAILABLE_BYTES: i64 = 512 * BYTES_PER_MEGABYTE;

/// At or above this physical memory load the system is under severe pressure.
pub const SEVERE_USED_PERCENTAGE: i32 = 95;

/// An automatic run that frees less available memory than this is a low-gain run.
pub const LOW_GAIN_BYTES: i64 = 64 * BYTES_PER_MEGABYTE;

/// The memory usage cooldown grows up to this multiple after consecutive low-gain runs.
pub const MAX_COOLDOWN_MULTIPLIER: i32 = 4;

/// At or above this hard page fault rate apps are already paging in: automatic runs do not trim.
pub const HARD_FAULTS_PER_SECOND_THRESHOLD: f64 = 1500.0;

/// The consecutive automatic runs that freed little memory, in this process (OptimizationPolicy._lowGainRuns).
static LOW_GAIN_RUNS: AtomicI32 = AtomicI32::new(0);

/// The reason of the automatic optimization that is due, if any, with the low-gain runs of this process, the clock and
/// the busy state (OptimizationPolicy.GetDueReason).
pub fn get_due_reason(
    settings: &Settings,
    memory: Option<&Memory>,
    last_by_interval: i64,
    last_by_memory_usage: i64,
    low_memory_signaled: bool,
) -> Option<Reason> {
    due_reason(
        settings,
        memory,
        now_ticks(),
        last_by_interval,
        last_by_memory_usage,
        low_gain_runs(),
        low_memory_signaled,
        || is_user_busy() || is_published_user_busy(),
    )
}

/// The decision of `get_due_reason`. `is_busy` (a fullscreen app runs) is read only when a run is due and the setting
/// to skip it is on.
#[allow(clippy::too_many_arguments)]
pub fn due_reason(
    settings: &Settings,
    memory: Option<&Memory>,
    now: i64,
    last_by_interval: i64,
    last_by_memory_usage: i64,
    low_gain_runs: i32,
    low_memory_signaled: bool,
    is_busy: impl FnOnce() -> bool,
) -> Option<Reason> {
    let mut reason = None;
    if settings.auto_optimization_interval > 0
        && (now - last_by_interval) as f64 * HOURS_PER_TICK
            >= settings.auto_optimization_interval as f64
    {
        reason = Some(Reason::Schedule);
    } else if settings.auto_optimization_memory_usage > 0
        && (low_memory_signaled
            || memory.is_some_and(|memory| {
                memory.physical.free_percentage < settings.auto_optimization_memory_usage
            }))
        && now - last_by_memory_usage
            >= get_memory_usage_cooldown(
                AUTO_OPTIMIZATION_MEMORY_USAGE_INTERVAL,
                low_gain_runs,
                is_severe_memory_pressure(memory),
            )
    {
        reason = Some(Reason::LowMemory);
    }

    // Fullscreen app/game: postpone (the timestamps are not updated, so it runs once the user is done)
    if reason.is_some() && settings.skip_auto_optimization_on_full_screen && is_busy() {
        return None;
    }
    reason
}

/// The memory areas to optimize, with the hard page fault rate measured last (OptimizationPolicy.GetMemoryAreas).
pub fn get_memory_areas(
    settings: &Settings,
    reason: Reason,
    areas: u32,
    memory: Option<&Memory>,
) -> u32 {
    get_memory_areas_with_rate(
        settings,
        reason,
        areas,
        memory,
        activity::get_pages_read_per_second(),
    )
}

/// The memory areas to optimize. Manual runs use every selected area; automatic runs skip the standby list up to its
/// threshold, follow the safe mode and skip the working set while apps page in. `hard_faults_per_second` None: no gate.
pub fn get_memory_areas_with_rate(
    settings: &Settings,
    reason: Reason,
    mut areas: u32,
    memory: Option<&Memory>,
    hard_faults_per_second: Option<f64>,
) -> u32 {
    const STANDBY_LIST_AREAS: u32 = areas::STANDBY_LIST | areas::STANDBY_LIST_LOW_PRIORITY;

    if reason == Reason::Manual {
        return areas;
    }

    // Standby list threshold; an unknown size (0) keeps the user's selection
    let threshold = settings.standby_list_threshold;
    let standby_list_bytes = memory.map_or(0, |memory| memory.standby_list_bytes);
    if threshold > 0
        && areas & STANDBY_LIST_AREAS != 0
        && standby_list_bytes > 0
        && standby_list_bytes <= threshold as i64 * BYTES_PER_GIGABYTE
    {
        areas &= !STANDBY_LIST_AREAS;
    }

    if settings.auto_optimization_safe_mode {
        areas &= !UNSAFE_AUTOMATIC_AREAS;
        if areas & areas::STANDBY_LIST != 0 && !is_severe_memory_pressure(memory) {
            areas = (areas & !areas::STANDBY_LIST) | areas::STANDBY_LIST_LOW_PRIORITY;
        }
    }

    if areas & areas::WORKING_SET != 0 && should_defer_working_set(hard_faults_per_second, memory) {
        areas &= !areas::WORKING_SET;
    }
    areas
}

/// The cooldown between automatic runs by memory usage, in ticks: it doubles after each consecutive low-gain run, up
/// to MAX_COOLDOWN_MULTIPLIER times, and never backs off under severe pressure (OptimizationPolicy.GetMemoryUsageCooldown).
pub fn get_memory_usage_cooldown(
    base_minutes: i32,
    low_gain_runs: i32,
    severe_pressure: bool,
) -> i64 {
    let mut multiplier = 1;
    if !severe_pressure {
        let mut i = 0;
        while i < low_gain_runs && multiplier < MAX_COOLDOWN_MULTIPLIER {
            multiplier *= 2;
            i += 1;
        }
    }
    // int arithmetic, unchecked as in the C#
    base_minutes
        .max(0)
        .wrapping_mul(multiplier.min(MAX_COOLDOWN_MULTIPLIER)) as i64
        * TICKS_PER_MINUTE
}

/// The consecutive low-gain runs after an automatic run (OptimizationPolicy.GetNextLowGainRuns).
pub fn get_next_low_gain_runs(low_gain_runs: i32, available_gain_bytes: i64) -> i32 {
    if available_gain_bytes >= LOW_GAIN_BYTES {
        return 0;
    }
    // Capped: it only needs to reach the maximum multiplier (int.MaxValue + 1 wraps, as in the C#)
    low_gain_runs.max(0).wrapping_add(1).min(16)
}

/// The consecutive automatic runs that freed little memory, in this process.
pub fn low_gain_runs() -> i32 {
    LOW_GAIN_RUNS.load(Ordering::SeqCst)
}

/// Records how much available memory an optimization freed; only runs by memory usage count
/// (OptimizationPolicy.RecordOptimizationResult).
pub fn record_optimization_result(reason: Reason, available_gain_bytes: i64) {
    if reason != Reason::LowMemory {
        return;
    }
    LOW_GAIN_RUNS.store(
        get_next_low_gain_runs(low_gain_runs(), available_gain_bytes),
        Ordering::SeqCst,
    );
}

/// Resets the low-gain run count (OptimizationPolicy.ResetLowGainRuns, for tests).
pub fn reset_low_gain_runs() {
    LOW_GAIN_RUNS.store(0, Ordering::SeqCst);
}

/// Whether an automatic run still has an area to optimize after the policy (OptimizationPolicy.HasWorkToDo).
pub fn has_work_to_do(areas: u32) -> bool {
    areas != areas::NONE
}

/// Whether the service must leave the working set alone: the apps in use must be protected but it cannot tell which
/// they are (OptimizationPolicy.ShouldSkipUnprotectedWorkingSet).
pub fn should_skip_unprotected_working_set(
    protect_apps_in_use: bool,
    has_published_protection: bool,
    has_idle_information: bool,
) -> bool {
    protect_apps_in_use && !has_published_protection && !has_idle_information
}

/// Whether available physical memory is below SEVERE_AVAILABLE_BYTES (OptimizationPolicy.HasLowAvailableMemory).
pub fn has_low_available_memory(memory: Option<&Memory>) -> bool {
    match memory {
        Some(memory) if memory.physical.total_bytes > 0 => {
            memory.physical.free_bytes < SEVERE_AVAILABLE_BYTES
        }
        _ => false,
    }
}

/// Whether the system is under severe memory pressure (OptimizationPolicy.IsSevereMemoryPressure).
pub fn is_severe_memory_pressure(memory: Option<&Memory>) -> bool {
    match memory {
        Some(stats) if stats.physical.total_bytes > 0 => {
            has_low_available_memory(memory)
                || stats.physical.used_percentage >= SEVERE_USED_PERCENTAGE
        }
        _ => false,
    }
}

/// Whether an automatic run must skip the working set: apps are paging in and memory is not critically low
/// (OptimizationPolicy.ShouldDeferWorkingSet).
pub fn should_defer_working_set(
    hard_faults_per_second: Option<f64>,
    memory: Option<&Memory>,
) -> bool {
    hard_faults_per_second.is_some_and(|rate| rate >= HARD_FAULTS_PER_SECOND_THRESHOLD)
        && !has_low_available_memory(memory)
}

/// Publishes for the Windows service the user's busy state, the apps in use, the app's session and the foreground app;
/// each expires on its own if the app stops publishing (OptimizationPolicy.PublishUserBusy). Stops at the first value it
/// cannot write, as the C# does on an exception.
pub fn publish_user_busy(settings: &Settings) {
    let until = || Value::Qword((now_ticks() + USER_BUSY_EXPIRATION) as u64);
    let ok = if is_user_busy() {
        settings::write(USER_BUSY_UNTIL, &until())
    } else {
        settings::delete(USER_BUSY_UNTIL)
    };
    if !ok {
        return;
    }

    let foreground_process = if settings.exclude_foreground_app {
        get_foreground_process_name()
    } else {
        None
    };

    // The apps in use (foreground, visible windows, audio, recent focus and their families), for the service
    let protected_names = if settings.exclude_foreground_app {
        get_in_use_process_names()
    } else {
        Vec::new()
    };
    let ok = if !protected_names.is_empty() {
        write_multi_string(PROTECTED_PROCESSES, &protected_names)
            && settings::write(PROTECTED_PROCESSES_UNTIL, &until())
    } else {
        settings::delete(PROTECTED_PROCESSES) && settings::delete(PROTECTED_PROCESSES_UNTIL)
    };
    if !ok {
        return;
    }

    // The app's session: the service (session 0) trims only that interactive session
    if !settings::write(APP_SESSION, &Value::Dword(current_session_id() as u32))
        || !settings::write(APP_SESSION_UNTIL, &until())
    {
        return;
    }

    // Kept for services of 3.0.35 and earlier, which only read the foreground app
    match foreground_process {
        Some(name) => {
            let _ = settings::write(FOREGROUND_PROCESS, &Value::Text(name))
                && settings::write(FOREGROUND_PROCESS_UNTIL, &until());
        }
        None => {
            let _ =
                settings::delete(FOREGROUND_PROCESS) && settings::delete(FOREGROUND_PROCESS_UNTIL);
        }
    }
}

/// The process whose working set an automatic optimization leaves untouched: the foreground app, or the one the app
/// published for the service (OptimizationPolicy.GetExcludedForegroundProcess).
pub fn get_excluded_foreground_process(settings: &Settings, reason: Reason) -> Option<String> {
    if !settings.exclude_foreground_app || reason == Reason::Manual {
        return None;
    }
    get_foreground_process_name().or_else(get_published_foreground_process_name)
}

/// The name of the process that owns the foreground window, other than this app; None in the service
/// (OptimizationPolicy.GetForegroundProcessName). The name is the one Process.ProcessName reports, from a snapshot.
pub fn get_foreground_process_name() -> Option<String> {
    // SAFETY: no arguments; a null window means none.
    let window = unsafe { GetForegroundWindow() };
    if window.is_null() {
        return None;
    }
    let mut process_id = 0u32;
    // SAFETY: only writes the ID.
    unsafe { GetWindowThreadProcessId(window, &mut process_id) };
    let process_id = process_id as i32;
    // SAFETY: no arguments.
    if process_id <= 0 || process_id == unsafe { GetCurrentProcessId() } as i32 {
        return None;
    }
    snapshot::take()
        .into_iter()
        .find(|process| process.id == process_id)
        .map(|process| process.name)
}

fn get_in_use_process_names() -> Vec<String> {
    let processes = snapshot::take();
    let ids = protection::get_in_use_process_ids(&processes, activity::current(), now_ticks());
    get_process_names(&ids, &processes)
}

/// The distinct names (any case, first kept) of the given processes, sorted ignoring case
/// (OptimizationPolicy.GetProcessNames).
pub fn get_process_names(ids: &HashSet<i32>, processes: &[ProcessEntry]) -> Vec<String> {
    let mut names: Vec<String> = Vec::new();
    for process in processes {
        if ids.contains(&process.id)
            && !process.name.trim().is_empty()
            && !names
                .iter()
                .any(|name| protection::eq_ignore_case(name, &process.name))
        {
            names.push(process.name.clone());
        }
    }
    names.sort_by(|a, b| protection::cmp_ignore_case(a, b));
    names
}

/// The names of the apps in use the app published and that have not expired, plus the foreground app published by
/// 3.0.35 and earlier (OptimizationPolicy.GetPublishedProtectedProcessNames).
pub fn get_published_protected_process_names() -> Vec<String> {
    let mut names = Vec::new();
    if read_qword(PROTECTED_PROCESSES_UNTIL).is_some_and(|until| now_ticks() < until)
        && let Some(published) = read_multi_string(PROTECTED_PROCESSES)
    {
        names.extend(published.into_iter().filter(|name| !name.trim().is_empty()));
    }
    if let Some(foreground) = get_published_foreground_process_name()
        && !foreground.trim().is_empty()
    {
        names.push(foreground);
    }
    names
}

/// The session the app published, if it has not expired (OptimizationPolicy.GetPublishedSessionId).
pub fn get_published_session_id() -> Option<i32> {
    if !read_qword(APP_SESSION_UNTIL).is_some_and(|until| now_ticks() < until) {
        return None;
    }
    match settings::read(APP_SESSION) {
        Some(Value::Dword(session)) if session as i32 > 0 => Some(session as i32),
        _ => None,
    }
}

fn current_session_id() -> i32 {
    let mut session = 0u32;
    // SAFETY: only writes the session ID.
    unsafe { ProcessIdToSessionId(GetCurrentProcessId(), &mut session) };
    session as i32
}

fn get_published_foreground_process_name() -> Option<String> {
    if !read_qword(FOREGROUND_PROCESS_UNTIL).is_some_and(|until| now_ticks() < until) {
        return None;
    }
    match settings::read(FOREGROUND_PROCESS) {
        Some(Value::Text(name)) => Some(name),
        _ => None,
    }
}

/// Whether the app published that the user is busy and the flag has not expired (OptimizationPolicy.IsPublishedUserBusy).
pub fn is_published_user_busy() -> bool {
    read_qword(USER_BUSY_UNTIL).is_some_and(|until| now_ticks() < until)
}

/// The share of the total, as a percentage (0 when the total is unknown) (OptimizationPolicy.GetPercentage).
pub fn get_percentage(part: i64, total: i64) -> f64 {
    if total > 0 {
        part as f64 * 100.0 / total as f64
    } else {
        0.0
    }
}

/// Whether a fullscreen app or game, a presentation or a busy fullscreen app runs (OptimizationPolicy.IsUserBusy);
/// false in the service and when the state cannot be read.
pub fn is_user_busy() -> bool {
    matches!(quiet::get_state(), 2..=4)
}

/// A value the C# reads with `is long`: only a QWORD counts.
fn read_qword(name: &str) -> Option<i64> {
    match settings::read(name) {
        Some(Value::Qword(value)) => Some(value as i64),
        _ => None,
    }
}

/// A REG_MULTI_SZ value of the settings key, without its empty strings.
fn read_multi_string(name: &str) -> Option<Vec<String>> {
    let (key, name) = (wide(settings::KEY), wide(name));
    let mut size = 0u32;
    // SAFETY: the first call only asks the size; the second writes at most `size` bytes into a buffer that big.
    unsafe {
        if RegGetValueW(
            HKEY_LOCAL_MACHINE,
            key.as_ptr(),
            name.as_ptr(),
            RRF_RT_REG_MULTI_SZ,
            ptr::null_mut(),
            ptr::null_mut(),
            &mut size,
        ) != 0
        {
            return None;
        }
        let mut buffer = vec![0u16; size as usize / 2 + 2];
        size = (buffer.len() * 2) as u32;
        if RegGetValueW(
            HKEY_LOCAL_MACHINE,
            key.as_ptr(),
            name.as_ptr(),
            RRF_RT_REG_MULTI_SZ,
            ptr::null_mut(),
            buffer.as_mut_ptr().cast(),
            &mut size,
        ) != 0
        {
            return None;
        }
        buffer.truncate(size as usize / 2);
        Some(
            buffer
                .split(|&unit| unit == 0)
                .filter(|part| !part.is_empty())
                .map(String::from_utf16_lossy)
                .collect(),
        )
    }
}

fn write_multi_string(name: &str, values: &[String]) -> bool {
    let (key, name) = (wide(settings::KEY), wide(name));
    let mut data: Vec<u16> = Vec::new();
    for value in values {
        data.extend(value.encode_utf16());
        data.push(0);
    }
    data.push(0);
    // SAFETY: the key handle is closed below; `data` lives for the call and its length in bytes is passed.
    unsafe {
        let mut handle: HKEY = ptr::null_mut();
        if RegCreateKeyExW(
            HKEY_LOCAL_MACHINE,
            key.as_ptr(),
            0,
            ptr::null(),
            0,
            KEY_WRITE,
            ptr::null(),
            &mut handle,
            ptr::null_mut(),
        ) != 0
        {
            return false;
        }
        let status = RegSetValueExW(
            handle,
            name.as_ptr(),
            0,
            REG_MULTI_SZ,
            data.as_ptr().cast(),
            (data.len() * 2) as u32,
        );
        RegCloseKey(handle);
        status == 0
    }
}

#[cfg(test)]
pub(crate) mod tests {
    use super::*;
    use crate::types::MemoryStats;

    const MB: i64 = 1024 * 1024;
    const GB: i64 = 1024 * MB;
    const EVERYTHING: u32 = areas::COMBINED_PAGE_LIST
        | areas::MODIFIED_FILE_CACHE
        | areas::MODIFIED_PAGE_LIST
        | areas::REGISTRY_CACHE
        | areas::STANDBY_LIST
        | areas::SYSTEM_FILE_CACHE
        | areas::WORKING_SET;

    fn memory(total: i64, available: i64, load: i32) -> Memory {
        Memory {
            physical: MemoryStats::new(available, total, Some(load)),
            ..Memory::default()
        }
    }

    /// Mocker.CreateHighMemoryUsage: 8 GB, 80% used.
    pub(crate) fn high() -> Memory {
        memory(8_589_934_592, 1_717_986_918, 80)
    }

    /// Mocker.CreateLowMemoryUsage: 8 GB, 20% used.
    pub(crate) fn low() -> Memory {
        memory(8_589_934_592, 6_871_947_674, 20)
    }

    /// Mocker.CreateCriticalMemoryUsage: 8 GB, ~400 MB available, 95% used.
    pub(crate) fn critical() -> Memory {
        memory(8_589_934_592, 429_496_730, 95)
    }

    fn safe() -> Settings {
        Settings {
            auto_optimization_safe_mode: true,
            standby_list_threshold: 0,
            ..Settings::default()
        }
    }

    #[test]
    fn manual_keeps_the_full_selection() {
        assert_eq!(
            get_memory_areas_with_rate(
                &safe(),
                Reason::Manual,
                EVERYTHING,
                Some(&high()),
                Some(5000.0)
            ),
            EVERYTHING
        );
    }

    #[test]
    fn automatic_skips_the_freezing_areas_and_uses_the_low_priority_standby_list() {
        for reason in [Reason::Schedule, Reason::LowMemory, Reason::ProcessStart] {
            assert_eq!(
                get_memory_areas_with_rate(&safe(), reason, EVERYTHING, Some(&high()), None),
                areas::MODIFIED_FILE_CACHE
                    | areas::STANDBY_LIST_LOW_PRIORITY
                    | areas::SYSTEM_FILE_CACHE
                    | areas::WORKING_SET
            );
        }
    }

    #[test]
    fn automatic_severe_pressure_keeps_the_full_standby_purge() {
        assert_eq!(
            get_memory_areas_with_rate(
                &safe(),
                Reason::LowMemory,
                EVERYTHING,
                Some(&critical()),
                None
            ),
            areas::MODIFIED_FILE_CACHE
                | areas::STANDBY_LIST
                | areas::SYSTEM_FILE_CACHE
                | areas::WORKING_SET
        );
    }

    #[test]
    fn automatic_safe_mode_off_keeps_the_selection() {
        let settings = Settings {
            auto_optimization_safe_mode: false,
            ..safe()
        };
        assert_eq!(
            get_memory_areas_with_rate(
                &settings,
                Reason::Schedule,
                EVERYTHING,
                Some(&high()),
                None
            ),
            EVERYTHING
        );
    }

    #[test]
    fn automatic_high_hard_fault_rate_skips_the_working_set() {
        assert_eq!(
            get_memory_areas_with_rate(
                &safe(),
                Reason::Schedule,
                areas::WORKING_SET | areas::STANDBY_LIST_LOW_PRIORITY,
                Some(&high()),
                Some(1500.0)
            ),
            areas::STANDBY_LIST_LOW_PRIORITY
        );
    }

    #[test]
    fn should_defer_working_set_uses_the_threshold() {
        assert!(!should_defer_working_set(Some(1499.0), Some(&high())));
        assert!(should_defer_working_set(Some(1500.0), Some(&high())));
        assert!(!should_defer_working_set(None, Some(&high())));
        assert!(!should_defer_working_set(Some(5000.0), Some(&critical())));
    }

    #[test]
    fn severe_pressure_follows_available_memory_and_load() {
        assert!(!is_severe_memory_pressure(None));
        assert!(!is_severe_memory_pressure(Some(&high())));
        assert!(is_severe_memory_pressure(Some(&critical())));
        assert!(has_low_available_memory(Some(&critical())));
        assert!(!has_low_available_memory(Some(&low())));
    }

    fn with_standby(bytes: i64) -> Memory {
        Memory {
            standby_list_bytes: bytes,
            ..high()
        }
    }

    fn threshold(gigabytes: i32) -> Settings {
        Settings {
            auto_optimization_safe_mode: false,
            skip_auto_optimization_on_full_screen: false,
            standby_list_threshold: gigabytes,
            ..Settings::default()
        }
    }

    #[test]
    fn standby_list_threshold() {
        const ALL: u32 = areas::COMBINED_PAGE_LIST | areas::STANDBY_LIST | areas::WORKING_SET;
        let areas_of = |settings: &Settings, reason, areas, standby| {
            get_memory_areas_with_rate(settings, reason, areas, Some(&with_standby(standby)), None)
        };
        // Manual keeps the standby list below the threshold; threshold 0 keeps it
        assert_eq!(areas_of(&threshold(4), Reason::Manual, ALL, GB), ALL);
        assert_eq!(areas_of(&threshold(0), Reason::Schedule, ALL, GB), ALL);
        // Automatic skips it at or below the threshold
        for reason in [Reason::Schedule, Reason::LowMemory] {
            assert_eq!(
                areas_of(
                    &threshold(4),
                    reason,
                    ALL | areas::STANDBY_LIST_LOW_PRIORITY,
                    4 * GB
                ),
                areas::COMBINED_PAGE_LIST | areas::WORKING_SET
            );
        }
        assert_eq!(areas_of(&threshold(4), Reason::Schedule, ALL, 5 * GB), ALL);
        // Unknown size keeps the selection
        assert_eq!(areas_of(&threshold(4), Reason::Schedule, ALL, 0), ALL);
    }

    fn triggers(interval: i32, usage: i32) -> Settings {
        Settings {
            auto_optimization_interval: interval,
            auto_optimization_memory_usage: usage,
            ..threshold(0)
        }
    }

    const NOW: i64 = 639_330_192_000_000_000; // 2026-12-16 12:00 UTC

    fn due(
        settings: &Settings,
        memory: &Memory,
        by_interval: i64,
        by_usage: i64,
        runs: i32,
        signaled: bool,
    ) -> Option<Reason> {
        due_reason(
            settings,
            Some(memory),
            NOW,
            by_interval,
            by_usage,
            runs,
            signaled,
            || true,
        )
    }

    #[test]
    fn get_due_reason_cases() {
        let minutes = |m: i64| NOW - m * TICKS_PER_MINUTE;
        let past_cooldown = minutes(AUTO_OPTIMIZATION_MEMORY_USAGE_INTERVAL as i64 + 1);
        // Nothing configured
        assert_eq!(due(&triggers(0, 0), &critical(), 0, 0, 0, false), None);
        // Interval elapsed or not
        assert_eq!(
            due(&triggers(1, 0), &low(), minutes(120), NOW, 0, false),
            Some(Reason::Schedule)
        );
        assert_eq!(
            due(&triggers(1, 0), &low(), minutes(30), NOW, 0, false),
            None
        );
        // Free memory below or above the threshold, and the cooldown
        assert_eq!(
            due(&triggers(0, 30), &high(), NOW, past_cooldown, 0, false),
            Some(Reason::LowMemory)
        );
        assert_eq!(due(&triggers(0, 30), &low(), NOW, 0, 0, false), None);
        assert_eq!(due(&triggers(0, 30), &high(), NOW, NOW, 0, false), None);
        // Back-off after low-gain runs, ignored under severe pressure
        assert_eq!(
            due(&triggers(0, 30), &high(), NOW, past_cooldown, 1, false),
            None
        );
        assert_eq!(
            due(&triggers(0, 30), &critical(), NOW, past_cooldown, 3, false),
            Some(Reason::LowMemory)
        );
        // The low memory signal meets the memory usage condition, keeps the cooldown and the back-off
        assert_eq!(
            due(&triggers(0, 30), &low(), NOW, past_cooldown, 0, true),
            Some(Reason::LowMemory)
        );
        assert_eq!(due(&triggers(0, 30), &low(), NOW, NOW, 0, true), None);
        assert_eq!(
            due(&triggers(0, 30), &low(), NOW, past_cooldown, 1, true),
            None
        );
        assert_eq!(
            due(&triggers(0, 0), &critical(), NOW, minutes(60), 0, true),
            None
        );
        // A fullscreen app postpones it, read only when a run is due
        let skip = Settings {
            skip_auto_optimization_on_full_screen: true,
            ..triggers(1, 0)
        };
        assert_eq!(due_reason(&skip, None, NOW, 0, 0, 0, false, || true), None);
        assert_eq!(
            due_reason(&skip, None, NOW, 0, 0, 0, false, || false),
            Some(Reason::Schedule)
        );
        assert_eq!(
            due_reason(&skip, None, NOW, NOW, 0, 0, false, || panic!("read")),
            None
        );
    }

    #[test]
    fn get_memory_usage_cooldown_doubles_up_to_four_times() {
        for (runs, severe, minutes) in [
            (0, false, 5),
            (1, false, 10),
            (2, false, 20),
            (5, false, 20),
            (5, true, 5),
        ] {
            assert_eq!(
                get_memory_usage_cooldown(5, runs, severe),
                minutes * TICKS_PER_MINUTE
            );
        }
    }

    #[test]
    fn get_next_low_gain_runs_counts_runs_that_free_less_than_64_megabytes() {
        for (runs, gain, expected) in [(0, 0, 1), (2, 63, 3), (3, 64, 0), (1, -100, 2)] {
            assert_eq!(get_next_low_gain_runs(runs, gain * MB), expected);
        }
        // int.MaxValue + 1 wraps in the C#
        assert_eq!(get_next_low_gain_runs(i32::MAX, 0), i32::MIN);
    }

    #[test]
    fn has_work_to_do_none_is_not_a_run() {
        assert!(!has_work_to_do(areas::NONE));
        assert!(has_work_to_do(areas::STANDBY_LIST_LOW_PRIORITY));
    }

    #[test]
    fn should_skip_unprotected_working_set_cases() {
        for (protect, published, idle, expected) in [
            (true, false, false, true),
            (true, true, false, false),
            (true, false, true, false),
            (false, false, false, false),
        ] {
            assert_eq!(
                should_skip_unprotected_working_set(protect, published, idle),
                expected
            );
        }
    }

    #[test]
    fn record_optimization_result_counts_memory_usage_runs_only() {
        reset_low_gain_runs();
        record_optimization_result(Reason::Manual, 0);
        assert_eq!(low_gain_runs(), 0);
        record_optimization_result(Reason::Schedule, 10 * MB);
        record_optimization_result(Reason::ProcessStart, 10 * MB);
        assert_eq!(low_gain_runs(), 0);
        record_optimization_result(Reason::LowMemory, 10 * MB);
        record_optimization_result(Reason::LowMemory, 10 * MB);
        assert_eq!(low_gain_runs(), 2);
        record_optimization_result(Reason::LowMemory, 500 * MB);
        assert_eq!(low_gain_runs(), 0);
    }

    #[test]
    fn get_process_names_returns_distinct_sorted_names() {
        let processes: Vec<ProcessEntry> = [(1, "b"), (2, "a"), (3, "A"), (4, "c"), (5, "")]
            .into_iter()
            .map(|(id, name)| ProcessEntry {
                id,
                parent_id: 0,
                name: name.into(),
                session_id: 1,
                create_time: 1000,
                cpu_time: 0,
                working_set: 100 * MB,
                private_working_set: -1,
            })
            .collect();
        assert_eq!(
            get_process_names(&HashSet::from([1, 2, 3, 5]), &processes),
            ["a", "b"]
        );
    }

    #[test]
    fn get_percentage_cases() {
        for (part, total, expected) in [(0, 0, 0.0), (1, 0, 0.0), (1, 4, 25.0), (4, 4, 100.0)] {
            assert_eq!(get_percentage(part, total), expected);
        }
    }

    #[test]
    fn get_excluded_foreground_process_is_none_when_off_or_manual() {
        let off = Settings {
            exclude_foreground_app: false,
            ..Settings::default()
        };
        assert_eq!(
            get_excluded_foreground_process(&off, Reason::Schedule),
            None
        );
        assert_eq!(
            get_excluded_foreground_process(&Settings::default(), Reason::Manual),
            None
        );
    }

    #[test]
    fn published_values_read_without_failing() {
        let _ = get_published_protected_process_names();
        let _ = get_published_session_id();
        let _ = is_published_user_busy();
        let _ = is_user_busy();
    }
}
