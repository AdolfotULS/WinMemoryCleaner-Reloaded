//! Background efficiency mode (BackgroundEfficiency.cs, app only): while the user is active, background processes that use a
//! lot of CPU get a lower priority class (below normal, only from normal), EcoQoS and a low memory priority, and get them back
//! once they calm down, come into use, the user stops being active, or the mode is turned off or the app exits. Processes are
//! tracked by ID and start time, and only what the app changed is undone. The demotions are also stored under HKCU, so the
//! next start undoes what a crash or a kill left behind. Times are UTC .NET ticks.

use crate::{
    activity, away, memory,
    protection::{self, fold_case},
    settings::now_ticks,
    trim,
    types::{ProcessEntry, ProcessKey},
    wide,
};
use std::{
    collections::{HashMap, HashSet},
    ffi::c_void,
    mem, ptr,
    sync::{LazyLock, Mutex, MutexGuard},
};
use windows_sys::Win32::{
    Foundation::{
        CloseHandle, ERROR_FILE_NOT_FOUND, ERROR_NO_MORE_ITEMS, FILETIME, GetLastError, HANDLE,
    },
    System::{
        Registry::{
            HKEY, HKEY_CURRENT_USER, KEY_READ, KEY_WRITE, REG_SZ, RRF_RT_REG_SZ, RegCloseKey,
            RegCreateKeyExW, RegDeleteKeyExW, RegDeleteTreeW, RegEnumValueW, RegGetValueW,
            RegOpenKeyExW, RegSetValueExW,
        },
        SystemInformation::{GetSystemInfo, SYSTEM_INFO},
        Threading::{
            GetCurrentProcessId, GetPriorityClass, GetProcessInformation, GetProcessTimes,
            MEMORY_PRIORITY_INFORMATION, OpenProcess, PROCESS_INFORMATION_CLASS,
            PROCESS_POWER_THROTTLING_STATE, PROCESS_QUERY_INFORMATION,
            PROCESS_QUERY_LIMITED_INFORMATION, PROCESS_SET_INFORMATION, ProcessMemoryPriority,
            ProcessPowerThrottling, SetPriorityClass, SetProcessInformation,
        },
    },
};

/// The user is active while the last input is more recent than this (ticks, 1 minute).
pub const ACTIVE_INPUT_WINDOW: i64 = 600_000_000;

/// A demoted process is never restored for its CPU use before this time (ticks, 15 seconds).
pub const MINIMUM_HOLD: i64 = 150_000_000;

/// A demoted process is restored once its CPU use falls below this (percent of the whole machine).
pub const RESTORE_CPU_PERCENTAGE: f64 = 4.0;

/// One process at or above this CPU use (percent of the whole machine) is demoted.
pub const SINGLE_PROCESS_CPU_PERCENTAGE: f64 = 25.0;

/// While the total CPU use is at or above `TOTAL_CPU_PERCENTAGE`, processes at or above this are demoted.
pub const BUSY_PROCESS_CPU_PERCENTAGE: f64 = 12.0;

/// The total CPU use (percent of the whole machine) from which `BUSY_PROCESS_CPU_PERCENTAGE` applies.
pub const TOTAL_CPU_PERCENTAGE: f64 = 35.0;

/// A restore that cannot open the process is retried on the next steps, up to this many attempts.
pub const MAX_RESTORE_ATTEMPTS: i32 = 3;

// Session processes that are part of Windows itself (the shell, input and logon): never demoted
const CRITICAL_PROCESS_NAMES: [&str; 21] = [
    "ApplicationFrameHost",
    "audiodg",
    "csrss",
    "ctfmon",
    "dwm",
    "explorer",
    "fontdrvhost",
    "LockApp",
    "LogonUI",
    "lsass",
    "SearchHost",
    "SearchUI",
    "services",
    "ShellExperienceHost",
    "ShellHost",
    "sihost",
    "smss",
    "StartMenuExperienceHost",
    "TextInputHost",
    "wininit",
    "winlogon",
];

// ---------------------------------------------------------------------------------------------------------------------
// DemotionRecord

/// What the app changed on a process it demoted, so it can undo exactly that and nothing else (DemotionRecord).
#[derive(Clone, Debug, PartialEq, Eq)]
pub struct DemotionRecord {
    pub name: String,
    /// When it was demoted (UTC ticks).
    pub demoted_at: i64,
    /// The app lowered the priority class from normal to below normal.
    pub priority_lowered: bool,
    /// The app turned EcoQoS on (its power throttling was left to Windows before).
    pub efficiency_mode_set: bool,
    /// The app lowered the memory priority.
    pub memory_priority_lowered: bool,
    /// The memory priority before the app lowered it.
    pub original_memory_priority: u32,
    /// How many restores failed because the process could not be opened (retried up to `MAX_RESTORE_ATTEMPTS` times).
    pub restore_failures: i32,
}

impl DemotionRecord {
    pub fn new(
        name: &str,
        demoted_at: i64,
        priority_lowered: bool,
        efficiency_mode_set: bool,
        memory_priority_lowered: bool,
        original_memory_priority: u32,
    ) -> Self {
        Self {
            name: name.to_owned(),
            demoted_at,
            priority_lowered,
            efficiency_mode_set,
            memory_priority_lowered,
            original_memory_priority,
            restore_failures: 0,
        }
    }

    /// Whether the app changed anything.
    pub fn changed_anything(&self) -> bool {
        self.priority_lowered || self.efficiency_mode_set || self.memory_priority_lowered
    }
}

/// Demotes and restores processes (IProcessThrottle: the real one calls Win32; tests use a fake).
pub trait ProcessThrottle {
    /// What was changed; None when nothing was (no access, exited, reused ID or not a normal priority process).
    fn demote(&self, process: &ProcessEntry, now: i64) -> Option<DemotionRecord>;

    /// Undoes a demotion, only where the process still has the values the app set. true when it is done (restored,
    /// nothing left to undo or the process is gone); false when the process could not be opened now (retried later).
    fn restore(&self, key: ProcessKey, record: &DemotionRecord) -> bool;
}

/// Keeps the demotions outside the process, so a crash or a kill does not leave processes throttled for good
/// (IDemotionStore).
pub trait DemotionStore {
    /// The demotions a previous run left.
    fn load(&self) -> Vec<(ProcessKey, DemotionRecord)>;

    /// Replaces the stored demotions (an empty list clears them).
    fn save(&self, demotions: &[(ProcessKey, DemotionRecord)]);
}

// ---------------------------------------------------------------------------------------------------------------------
// RegistryDemotionStore

/// The key under HKCU that keeps the demotions.
pub const DEMOTED_PROCESSES_KEY: &str = r"SOFTWARE\RamSweep\DemotedProcesses";

const PRIORITY_FLAG: i32 = 1;
const EFFICIENCY_MODE_FLAG: i32 = 2;
const MEMORY_PRIORITY_FLAG: i32 = 4;

/// DateTime.MaxValue.Ticks.
const MAX_DATE_TIME_TICKS: u64 = 3_155_378_975_999_999_999;

/// Stores the demotions under HKCU (RegistryDemotionStore): one value per process, "id:createTime" =
/// "flags|memoryPriority|demotedAtTicks|name". Every call fails safe.
#[derive(Clone, Copy, Debug, Default)]
pub struct RegistryDemotionStore;

/// A demotion as a registry value name and data (RegistryDemotionStore.Format).
pub fn format(key: ProcessKey, record: &DemotionRecord) -> (String, String) {
    let flag = |set: bool, flag: i32| if set { flag } else { 0 };
    let flags = flag(record.priority_lowered, PRIORITY_FLAG)
        | flag(record.efficiency_mode_set, EFFICIENCY_MODE_FLAG)
        | flag(record.memory_priority_lowered, MEMORY_PRIORITY_FLAG);
    (
        format!("{}:{}", key.id, key.create_time),
        format!(
            "{}|{}|{}|{}",
            flags, record.original_memory_priority, record.demoted_at, record.name
        ),
    )
}

/// TryParse with NumberStyles.None and the invariant culture: ASCII digits only (trailing NULs allowed, as .NET Framework
/// accepts them), up to `max`.
fn parse_digits(text: &str, max: u64) -> Option<u64> {
    let text = text.trim_end_matches('\0');
    if text.is_empty() {
        return None;
    }
    let mut value = 0u64;
    for byte in text.bytes() {
        if !byte.is_ascii_digit() {
            return None;
        }
        value = value.checked_mul(10)?.checked_add(u64::from(byte - b'0'))?;
        if value > max {
            return None;
        }
    }
    Some(value)
}

/// A registry value written by `format` (RegistryDemotionStore.TryParse); None when it is not a valid demotion
/// (ignored), including one that changed nothing.
pub fn try_parse(name: Option<&str>, data: Option<&str>) -> Option<(ProcessKey, DemotionRecord)> {
    let (name, data) = (name?, data?);
    if name.is_empty() || data.is_empty() {
        return None;
    }
    let ids: Vec<&str> = name.split(':').collect();
    let parts: Vec<&str> = data.splitn(4, '|').collect();
    if ids.len() != 2 || parts.len() != 4 {
        return None;
    }
    let id = parse_digits(ids[0], i32::MAX as u64)? as i32;
    if id <= 0 {
        return None;
    }
    let create_time = parse_digits(ids[1], i64::MAX as u64)? as i64;
    if create_time <= 0 {
        return None;
    }
    let flags = parse_digits(parts[0], i32::MAX as u64)? as i32;
    let memory_priority = parse_digits(parts[1], u32::MAX as u64)? as u32;
    let ticks = parse_digits(parts[2], i64::MAX as u64)?;
    if ticks > MAX_DATE_TIME_TICKS {
        return None;
    }
    let record = DemotionRecord::new(
        parts[3],
        ticks as i64,
        flags & PRIORITY_FLAG != 0,
        flags & EFFICIENCY_MODE_FLAG != 0,
        flags & MEMORY_PRIORITY_FLAG != 0,
        memory_priority,
    );
    record
        .changed_anything()
        .then_some((ProcessKey { id, create_time }, record))
}

/// The names of the values of an open key, in index order; None when the enumeration fails (GetValueNames throws).
fn value_names(key: HKEY) -> Option<Vec<String>> {
    let mut names = Vec::new();
    let mut buffer = vec![0u16; 16_384];
    for index in 0.. {
        let mut length = buffer.len() as u32;
        // SAFETY: `buffer` holds `length` characters; no type or data is asked.
        let result = unsafe {
            RegEnumValueW(
                key,
                index,
                buffer.as_mut_ptr(),
                &mut length,
                ptr::null(),
                ptr::null_mut(),
                ptr::null_mut(),
                ptr::null_mut(),
            )
        };
        if result == ERROR_NO_MORE_ITEMS {
            break;
        }
        if result != 0 {
            return None;
        }
        names.push(String::from_utf16_lossy(
            &buffer[..(length as usize).min(buffer.len())],
        ));
    }
    Some(names)
}

/// A string value (REG_SZ, or REG_EXPAND_SZ expanded) as RegistryKey.GetValue gives it; None for other types or a missing value.
fn read_string(key: HKEY, name: &str) -> Option<String> {
    let name = wide(name);
    let mut size = 0u32;
    // SAFETY: the first call only asks the size; the second writes at most `size` bytes into a buffer that big.
    unsafe {
        if RegGetValueW(
            key,
            ptr::null(),
            name.as_ptr(),
            RRF_RT_REG_SZ,
            ptr::null_mut(),
            ptr::null_mut(),
            &mut size,
        ) != 0
        {
            return None;
        }
        let mut buffer = vec![0u16; size as usize / 2 + 1];
        size = (buffer.len() * 2) as u32;
        if RegGetValueW(
            key,
            ptr::null(),
            name.as_ptr(),
            RRF_RT_REG_SZ,
            ptr::null_mut(),
            buffer.as_mut_ptr().cast(),
            &mut size,
        ) != 0
        {
            return None;
        }
        let mut units = &buffer[..(size as usize / 2).min(buffer.len())];
        // .NET drops one trailing NUL
        if let [rest @ .., 0] = units {
            units = rest;
        }
        Some(String::from_utf16_lossy(units))
    }
}

impl DemotionStore for RegistryDemotionStore {
    fn load(&self) -> Vec<(ProcessKey, DemotionRecord)> {
        let mut demotions = Vec::new();
        let path = wide(DEMOTED_PROCESSES_KEY);
        let mut key: HKEY = ptr::null_mut();
        // SAFETY: `path` is zero-terminated; the handle is closed below.
        if unsafe { RegOpenKeyExW(HKEY_CURRENT_USER, path.as_ptr(), 0, KEY_READ, &mut key) } != 0 {
            return demotions;
        }
        if let Some(names) = value_names(key) {
            for name in names {
                let data = read_string(key, &name);
                if let Some(demotion) = try_parse(Some(&name), data.as_deref()) {
                    demotions.push(demotion);
                }
            }
        }
        // SAFETY: opened above.
        unsafe { RegCloseKey(key) };
        demotions
    }

    fn save(&self, demotions: &[(ProcessKey, DemotionRecord)]) {
        let path = wide(DEMOTED_PROCESSES_KEY);
        // DeleteSubKeyTree(Key, false): a missing key is fine, any other failure stops here
        // SAFETY: `path` is zero-terminated.
        let deleted = unsafe { RegDeleteTreeW(HKEY_CURRENT_USER, path.as_ptr()) };
        if deleted == 0 {
            // SAFETY: as above.
            if unsafe { RegDeleteKeyExW(HKEY_CURRENT_USER, path.as_ptr(), 0, 0) } != 0 {
                return;
            }
        } else if deleted != ERROR_FILE_NOT_FOUND {
            return;
        }
        if demotions.is_empty() {
            return;
        }
        let mut key: HKEY = ptr::null_mut();
        // SAFETY: `path` is zero-terminated; the handle is closed below.
        if unsafe {
            RegCreateKeyExW(
                HKEY_CURRENT_USER,
                path.as_ptr(),
                0,
                ptr::null(),
                0,
                KEY_READ | KEY_WRITE,
                ptr::null(),
                &mut key,
                ptr::null_mut(),
            )
        } != 0
        {
            return;
        }
        for (process, record) in demotions {
            let (name, data) = format(*process, record);
            let (name, data) = (wide(&name), wide(&data));
            // SAFETY: `name` is zero-terminated; `data` lives for the call and its byte length (with the NUL) is passed.
            let result = unsafe {
                RegSetValueExW(
                    key,
                    name.as_ptr(),
                    0,
                    REG_SZ,
                    data.as_ptr().cast(),
                    (data.len() * 2) as u32,
                )
            };
            // SetValue throws: the rest is not written
            if result != 0 {
                break;
            }
        }
        // SAFETY: created above.
        unsafe { RegCloseKey(key) };
    }
}

// ---------------------------------------------------------------------------------------------------------------------
// BackgroundEfficiencyPolicy

/// The CPU use of a process between two samples, in percent of the whole machine (all logical processors)
/// (BackgroundEfficiencyPolicy.GetCpuPercentage). CPU times and `elapsed` in 100 ns ticks.
pub fn get_cpu_percentage(
    previous_cpu_time: i64,
    cpu_time: i64,
    elapsed: i64,
    processor_count: i32,
) -> f64 {
    if elapsed <= 0 {
        return 0.0;
    }
    let used = cpu_time.wrapping_sub(previous_cpu_time).max(0);
    (used as f64 * 100.0 / (elapsed as f64 * f64::from(processor_count.max(1)))).min(100.0)
}

/// Whether the user is active: gave input within `ACTIVE_INPUT_WINDOW` (IsUserActive). `idle` None (unknown) is not active.
pub fn is_user_active(idle: Option<i64>) -> bool {
    idle.is_some_and(|idle| idle < ACTIVE_INPUT_WINDOW)
}

/// Whether a background process uses enough CPU to be demoted: `SINGLE_PROCESS_CPU_PERCENTAGE`, or
/// `BUSY_PROCESS_CPU_PERCENTAGE` while the total is at or above `TOTAL_CPU_PERCENTAGE` (ShouldDemote).
pub fn should_demote(total_cpu_percentage: f64, process_cpu_percentage: f64) -> bool {
    if process_cpu_percentage >= SINGLE_PROCESS_CPU_PERCENTAGE {
        return true;
    }
    total_cpu_percentage >= TOTAL_CPU_PERCENTAGE
        && process_cpu_percentage >= BUSY_PROCESS_CPU_PERCENTAGE
}

/// Whether a demoted process must be restored: at once when it is in use or excluded; otherwise once its CPU use is
/// below `RESTORE_CPU_PERCENTAGE` and it was held for `MINIMUM_HOLD` (ShouldRestore). `held_for` in ticks.
pub fn should_restore(process_cpu_percentage: f64, held_for: i64, in_use: bool) -> bool {
    if in_use {
        return true;
    }
    held_for >= MINIMUM_HOLD && process_cpu_percentage < RESTORE_CPU_PERCENTAGE
}

/// Whether a process may be demoted at all: a process of the user's session (not a service), not part of Windows, not this
/// app, not on the exclusion list, and with a start time (IsCandidate). `excluded` holds `fold_case` keys (OrdinalIgnoreCase);
/// `own_session_id` -1 (unknown) demotes nothing.
pub fn is_candidate(
    process: &ProcessEntry,
    own_session_id: i32,
    own_process_id: i32,
    excluded: &HashSet<String>,
) -> bool {
    if own_session_id <= 0 || process.session_id != own_session_id {
        return false;
    }
    if process.id == own_process_id || process.create_time == 0 || trim::is_system_process(process)
    {
        return false;
    }
    !CRITICAL_PROCESS_NAMES
        .iter()
        .any(|name| protection::eq_ignore_case(name, &process.name))
        && !excluded.contains(&fold_case(&process.name))
}

// ---------------------------------------------------------------------------------------------------------------------
// BackgroundEfficiency

/// The demoted processes, enumerated as a .NET Framework Dictionary does: in insertion order, with removed slots reused by
/// later additions (last freed first). The restore order and the stored order follow it.
#[derive(Debug, Default)]
struct Demotions {
    slots: Vec<Option<(ProcessKey, DemotionRecord)>>,
    free: Vec<usize>,
}

impl Demotions {
    fn index(&self, key: ProcessKey) -> Option<usize> {
        self.slots
            .iter()
            .position(|slot| matches!(slot, Some((k, _)) if *k == key))
    }

    fn len(&self) -> usize {
        self.slots.len() - self.free.len()
    }

    fn contains(&self, key: ProcessKey) -> bool {
        self.index(key).is_some()
    }

    fn get_mut(&mut self, key: ProcessKey) -> Option<&mut DemotionRecord> {
        let index = self.index(key)?;
        self.slots[index].as_mut().map(|(_, record)| record)
    }

    /// Adds a key that is not there.
    fn insert(&mut self, key: ProcessKey, record: DemotionRecord) {
        match self.free.pop() {
            Some(index) => self.slots[index] = Some((key, record)),
            None => self.slots.push(Some((key, record))),
        }
    }

    fn remove(&mut self, key: ProcessKey) {
        if let Some(index) = self.index(key) {
            self.slots[index] = None;
            self.free.push(index);
        }
    }

    fn entries(&self) -> Vec<(ProcessKey, DemotionRecord)> {
        self.slots.iter().flatten().cloned().collect()
    }

    fn keys(&self) -> Vec<ProcessKey> {
        self.slots.iter().flatten().map(|(key, _)| *key).collect()
    }
}

#[derive(Debug, Default)]
struct State {
    demoted: Demotions,
    changed: bool,
    loaded: bool,
    previous_cpu_times: HashMap<ProcessKey, i64>,
    previous_sample: Option<i64>,
    stopped: bool,
}

/// Background efficiency mode (BackgroundEfficiency). See the module documentation.
#[derive(Debug)]
pub struct BackgroundEfficiency<T = NativeProcessThrottle, S = RegistryDemotionStore> {
    throttle: T,
    store: S,
    state: Mutex<State>,
}

static CURRENT: LazyLock<BackgroundEfficiency> =
    LazyLock::new(|| BackgroundEfficiency::new(NativeProcessThrottle, RegistryDemotionStore));

/// The instance the app's monitor loop drives (BackgroundEfficiency.Current).
pub fn current() -> &'static BackgroundEfficiency {
    &CURRENT
}

/// The logical processors (Environment.ProcessorCount on .NET Framework: GetSystemInfo).
pub fn processor_count() -> i32 {
    // SAFETY: GetSystemInfo only writes the struct.
    let info = unsafe {
        let mut info: SYSTEM_INFO = mem::zeroed();
        GetSystemInfo(&mut info);
        info
    };
    info.dwNumberOfProcessors as i32
}

/// One step of the app's monitor loop (MainViewModel.UpdateBackgroundEfficiency): demotes the busy background apps and
/// restores the ones that calmed down or came into use. When the mode is off it only restores what is still demoted.
/// `excluded_names` is the process exclusion list snapshot (with and without ".exe", any case).
pub fn update_current(processes: &[ProcessEntry], enabled: bool, excluded_names: &[String]) {
    let efficiency = current();
    if !enabled && efficiency.demoted_count() == 0 {
        return;
    }
    let now = now_ticks();
    // SAFETY: no arguments.
    let own_process_id = unsafe { GetCurrentProcessId() } as i32;
    efficiency.update(
        processes,
        now,
        enabled,
        is_user_active(away::get_idle_time()),
        || protection::get_in_use_process_ids(processes, activity::current(), now),
        excluded_names,
        protection::get_own_session_id(),
        own_process_id,
        processor_count(),
    );
}

impl<T: ProcessThrottle, S: DemotionStore> BackgroundEfficiency<T, S> {
    pub fn new(throttle: T, store: S) -> Self {
        Self {
            throttle,
            store,
            state: Mutex::new(State::default()),
        }
    }

    fn lock(&self) -> MutexGuard<'_, State> {
        self.state
            .lock()
            .unwrap_or_else(|poisoned| poisoned.into_inner())
    }

    #[cfg(test)]
    fn throttle(&self) -> &T {
        &self.throttle
    }

    #[cfg(test)]
    fn store(&self) -> &S {
        &self.store
    }

    /// The processes demoted now.
    pub fn demoted_count(&self) -> usize {
        self.lock().demoted.len()
    }

    /// Whether a process is demoted now.
    pub fn is_demoted(&self, key: ProcessKey) -> bool {
        self.lock().demoted.contains(key)
    }

    /// One step of the monitor loop (Update): measures the CPU use since the previous step, restores the processes that
    /// calmed down, came into use or exited, and demotes the busy background ones while the user is active. `now` in UTC
    /// ticks; `get_in_use_process_ids` is called at most once, only when needed (it enumerates windows and audio sessions);
    /// `excluded_names` matches in any case.
    #[allow(clippy::too_many_arguments)]
    pub fn update(
        &self,
        processes: &[ProcessEntry],
        now: i64,
        enabled: bool,
        user_active: bool,
        get_in_use_process_ids: impl FnOnce() -> HashSet<i32>,
        excluded_names: &[String],
        own_session_id: i32,
        own_process_id: i32,
        processor_count: i32,
    ) {
        let excluded: HashSet<String> = excluded_names.iter().map(|name| fold_case(name)).collect();
        let mut state = self.lock();
        state.update_core(
            &self.throttle,
            &self.store,
            processes,
            now,
            enabled,
            user_active,
            get_in_use_process_ids,
            &excluded,
            own_session_id,
            own_process_id,
            processor_count,
        );
        state.persist(&self.store);
    }

    /// Restores every demoted process, including the ones a previous run stored (RestoreAll). The ones that cannot be opened
    /// now stay stored, so they are retried later or on the next start. `stop`: demote nothing more (the app exits).
    pub fn restore_all(&self, stop: bool) {
        let mut state = self.lock();
        if stop {
            state.stopped = true;
        }
        state.load_persisted(&self.store);
        state.restore_all_core(&self.throttle);
        state.persist(&self.store);
    }
}

/// The in-use set, got once and only when first needed.
fn in_use_once<'a>(
    in_use: &'a mut Option<HashSet<i32>>,
    get: &mut Option<impl FnOnce() -> HashSet<i32>>,
) -> &'a HashSet<i32> {
    in_use.get_or_insert_with(|| get.take().map(|get| get()).unwrap_or_default())
}

impl State {
    #[allow(clippy::too_many_arguments)]
    fn update_core(
        &mut self,
        throttle: &impl ProcessThrottle,
        store: &impl DemotionStore,
        processes: &[ProcessEntry],
        now: i64,
        enabled: bool,
        user_active: bool,
        get_in_use_process_ids: impl FnOnce() -> HashSet<i32>,
        excluded: &HashSet<String>,
        own_session_id: i32,
        own_process_id: i32,
        processor_count: i32,
    ) {
        self.load_persisted(store);

        if !enabled || self.stopped {
            self.restore_all_core(throttle);
            self.previous_cpu_times = HashMap::new();
            self.previous_sample = None;
            return;
        }

        // The CPU samples are kept while the user is away, so demoting can start at once when the user is back
        let cpu = self.measure_cpu(processes, now, processor_count);
        let running: HashSet<ProcessKey> = processes.iter().map(ProcessEntry::key).collect();

        // Exited (or the ID was reused): nothing to restore
        for gone in self.demoted.keys() {
            if !running.contains(&gone) {
                self.demoted.remove(gone);
                self.changed = true;
            }
        }

        // Nothing competes with the user while away: everything gets its normal priority back
        if !user_active {
            self.restore_all_core(throttle);
            return;
        }

        let Some(cpu) = cpu else {
            return;
        };
        let cpu_by_key: HashMap<ProcessKey, f64> = cpu.iter().copied().collect();
        let mut get_in_use = Some(get_in_use_process_ids);
        let mut in_use: Option<HashSet<i32>> = None;

        // Restore
        for (key, record) in self.demoted.entries() {
            let in_use = in_use_once(&mut in_use, &mut get_in_use);
            let process_cpu = cpu_by_key.get(&key).copied().unwrap_or(0.0);
            let is_in_use = in_use.contains(&key.id) || excluded.contains(&fold_case(&record.name));
            if should_restore(process_cpu, now.wrapping_sub(record.demoted_at), is_in_use) {
                self.restore(throttle, key);
            }
        }

        // Demote
        let total = cpu
            .iter()
            .filter(|(key, _)| key.id != 0)
            .fold(0.0, |sum, (_, value)| sum + value)
            .min(100.0);

        for process in processes {
            let key = process.key();
            let Some(&process_cpu) = cpu_by_key.get(&key) else {
                continue;
            };
            if !should_demote(total, process_cpu) {
                continue;
            }
            if self.demoted.contains(key)
                || !is_candidate(process, own_session_id, own_process_id, excluded)
            {
                continue;
            }
            if in_use_once(&mut in_use, &mut get_in_use).contains(&process.id) {
                continue;
            }
            let Some(record) = throttle.demote(process, now) else {
                continue;
            };
            if !record.changed_anything() {
                continue;
            }
            self.demoted.insert(key, record);
            self.changed = true;
        }
    }

    /// The CPU use of every process since the previous step, in snapshot order; None for the first sample or after a gap
    /// (sleep, stalled loop) that says nothing about the current load.
    fn measure_cpu(
        &mut self,
        processes: &[ProcessEntry],
        now: i64,
        processor_count: i32,
    ) -> Option<Vec<(ProcessKey, f64)>> {
        let previous = mem::take(&mut self.previous_cpu_times);
        let elapsed = self
            .previous_sample
            .map_or(0, |sample| now.wrapping_sub(sample));
        let mut current = Vec::new();
        let mut current_by_key = HashMap::new();

        for process in processes {
            // Without a start time a reused ID could be taken for the same process
            let key = process.key();
            if process.create_time != 0 && !current_by_key.contains_key(&key) {
                current_by_key.insert(key, process.cpu_time);
                current.push((key, process.cpu_time));
            }
        }

        self.previous_cpu_times = current_by_key;
        self.previous_sample = Some(now);

        if elapsed <= 0 || elapsed > activity::STALE_AFTER {
            return None;
        }

        Some(
            current
                .into_iter()
                .filter_map(|(key, cpu_time)| {
                    previous.get(&key).map(|&previous_cpu_time| {
                        (
                            key,
                            get_cpu_percentage(
                                previous_cpu_time,
                                cpu_time,
                                elapsed,
                                processor_count,
                            ),
                        )
                    })
                })
                .collect(),
        )
    }

    /// Takes the demotions a previous run stored (once).
    fn load_persisted(&mut self, store: &impl DemotionStore) {
        if self.loaded {
            return;
        }
        self.loaded = true;
        for (key, record) in store.load() {
            if !self.demoted.contains(key) {
                self.demoted.insert(key, record);
                self.changed = true;
            }
        }
    }

    /// Stores the demotions when they changed.
    fn persist(&mut self, store: &impl DemotionStore) {
        if !self.changed {
            return;
        }
        self.changed = false;
        store.save(&self.demoted.entries());
    }

    fn restore(&mut self, throttle: &impl ProcessThrottle, key: ProcessKey) {
        let Some(record) = self.demoted.get_mut(key) else {
            return;
        };
        if !throttle.restore(key, record) {
            record.restore_failures += 1;
            if record.restore_failures < MAX_RESTORE_ATTEMPTS {
                return;
            }
        }
        self.demoted.remove(key);
        self.changed = true;
    }

    fn restore_all_core(&mut self, throttle: &impl ProcessThrottle) {
        for key in self.demoted.keys() {
            self.restore(throttle, key);
        }
    }
}

// ---------------------------------------------------------------------------------------------------------------------
// NativeProcessThrottle

pub const ABOVE_NORMAL_PRIORITY_CLASS: u32 = 0x8000;
pub const BELOW_NORMAL_PRIORITY_CLASS: u32 = 0x4000;
pub const HIGH_PRIORITY_CLASS: u32 = 0x80;
pub const NORMAL_PRIORITY_CLASS: u32 = 0x20;
pub const REALTIME_PRIORITY_CLASS: u32 = 0x100;

/// MEMORY_PRIORITY_LOW.
pub const LOW_MEMORY_PRIORITY: u32 = 2;
/// MEMORY_PRIORITY_NORMAL.
pub const NORMAL_MEMORY_PRIORITY: u32 = 5;

const ERROR_INVALID_PARAMETER: i32 = 87;
const POWER_THROTTLING_CURRENT_VERSION: u32 = 1;
const POWER_THROTTLING_EXECUTION_SPEED: u32 = 1;
const POWER_THROTTLING_IGNORE_TIMER_RESOLUTION: u32 = 4;

/// The access rights tried in order: reading the memory priority and the power throttling state needs
/// PROCESS_QUERY_INFORMATION; a protected or elevated process may only grant PROCESS_QUERY_LIMITED_INFORMATION (then
/// those reads fail and are left alone).
pub const ACCESS_ATTEMPTS: [u32; 2] = [
    PROCESS_QUERY_INFORMATION | PROCESS_SET_INFORMATION,
    PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_SET_INFORMATION,
];

/// Demotes and restores processes with Win32 (NativeProcessThrottle). Every call fails safe.
#[derive(Clone, Copy, Debug, Default)]
pub struct NativeProcessThrottle;

/// An open process handle, closed on drop.
#[derive(Debug)]
pub struct ProcessHandle(HANDLE);

impl Drop for ProcessHandle {
    fn drop(&mut self) {
        // SAFETY: the handle came from OpenProcess and is closed once.
        unsafe { CloseHandle(self.0) };
    }
}

/// The result of opening a process (NativeProcessThrottle.OpenResult).
#[derive(Debug)]
pub enum OpenResult {
    Opened(ProcessHandle),
    /// It exited or its ID was reused: nothing to do.
    Gone,
    /// It could not be opened now (access denied...): try again later.
    Failed,
}

/// Whether an OpenProcess error means the process no longer exists (ERROR_INVALID_PARAMETER) (IsGone).
pub fn is_gone(error: i32) -> bool {
    error == ERROR_INVALID_PARAMETER
}

/// Whether the app may turn EcoQoS on: only when it knows the process left its power throttling to Windows
/// (ShouldSetEfficiencyMode). Unknown (None) is left alone, and therefore never reset on restore either.
pub fn should_set_efficiency_mode(has_own_power_throttling: Option<bool>) -> bool {
    has_own_power_throttling == Some(false)
}

/// Whether the (real) version is Windows 11 or later, where EcoQoS can ignore timer resolution requests
/// (IsWindows11OrGreater).
pub fn is_windows11_or_greater(major: i32, build: i32) -> bool {
    major > 10 || (major == 10 && build >= 22000)
}

/// Whether a priority class was chosen on purpose to run faster (above normal, high or realtime): left alone
/// (IsRaisedPriority). 0 is unknown.
pub fn is_raised_priority(priority_class: u32) -> bool {
    priority_class == ABOVE_NORMAL_PRIORITY_CLASS
        || priority_class == HIGH_PRIORITY_CLASS
        || priority_class == REALTIME_PRIORITY_CLASS
}

fn last_error() -> i32 {
    // SAFETY: reads the calling thread's last error.
    unsafe { GetLastError() as i32 }
}

/// Opens the process (see `ACCESS_ATTEMPTS`) if it is still the one in the snapshot (same start time) (Open).
pub fn open(key: ProcessKey) -> OpenResult {
    let mut handle: HANDLE = ptr::null_mut();
    let mut error = 0;
    for access in ACCESS_ATTEMPTS {
        // SAFETY: no pointers; a null handle means it failed.
        handle = unsafe { OpenProcess(access, 0, key.id as u32) };
        if !handle.is_null() {
            break;
        }
        error = last_error();
        if is_gone(error) {
            break;
        }
    }
    if handle.is_null() {
        return if is_gone(error) {
            OpenResult::Gone
        } else {
            OpenResult::Failed
        };
    }
    let handle = ProcessHandle(handle);
    let mut times = [FILETIME::default(); 4];
    let [creation, exit, kernel, user] = &mut times;
    // SAFETY: the handle is open; the call only writes the four structs.
    let opened = unsafe { GetProcessTimes(handle.0, creation, exit, kernel, user) } != 0;
    let actual = opened
        .then(|| ((times[0].dwHighDateTime as u64) << 32 | times[0].dwLowDateTime as u64) as i64);
    if crate::optimizer::is_same_process(key.create_time, actual) {
        return OpenResult::Opened(handle);
    }
    if actual.is_some() {
        OpenResult::Gone
    } else {
        OpenResult::Failed
    }
}

fn get_process_information<V>(
    handle: &ProcessHandle,
    class: PROCESS_INFORMATION_CLASS,
    value: &mut V,
) -> bool {
    // SAFETY: `value` is a writable struct of the size passed, of the type the class expects.
    unsafe {
        GetProcessInformation(
            handle.0,
            class,
            (value as *mut V).cast::<c_void>(),
            mem::size_of::<V>() as u32,
        ) != 0
    }
}

fn set_process_information<V>(
    handle: &ProcessHandle,
    class: PROCESS_INFORMATION_CLASS,
    value: &V,
) -> bool {
    // SAFETY: `value` is a struct of the size passed, of the type the class expects; only read.
    unsafe {
        SetProcessInformation(
            handle.0,
            class,
            (value as *const V).cast::<c_void>(),
            mem::size_of::<V>() as u32,
        ) != 0
    }
}

fn get_priority_class(handle: &ProcessHandle) -> u32 {
    // SAFETY: the handle is open; 0 means it failed.
    unsafe { GetPriorityClass(handle.0) }
}

fn set_priority_class(handle: &ProcessHandle, priority_class: u32) -> bool {
    // SAFETY: the handle is open.
    unsafe { SetPriorityClass(handle.0, priority_class) != 0 }
}

/// Whether the process (or someone for it) already chose its power throttling (HasOwnPowerThrottling); None when the
/// state cannot be read (not enough access): unknown, so EcoQoS is not applied.
fn has_own_power_throttling(handle: &ProcessHandle) -> Option<bool> {
    let mut state = PROCESS_POWER_THROTTLING_STATE {
        Version: POWER_THROTTLING_CURRENT_VERSION,
        ControlMask: 0,
        StateMask: 0,
    };
    get_process_information(handle, ProcessPowerThrottling, &mut state)
        .then_some(state.ControlMask != 0)
}

/// Turns EcoQoS on: execution speed throttling, plus ignoring timer resolution requests on Windows 11 (falls back without it).
fn set_efficiency_mode(handle: &ProcessHandle) -> bool {
    const WITH_TIMER_RESOLUTION: u32 =
        POWER_THROTTLING_EXECUTION_SPEED | POWER_THROTTLING_IGNORE_TIMER_RESOLUTION;
    if memory::operating_system().is_windows11_or_greater
        && set_power_throttling(handle, WITH_TIMER_RESOLUTION, WITH_TIMER_RESOLUTION)
    {
        return true;
    }
    set_power_throttling(
        handle,
        POWER_THROTTLING_EXECUTION_SPEED,
        POWER_THROTTLING_EXECUTION_SPEED,
    )
}

fn set_power_throttling(handle: &ProcessHandle, control_mask: u32, state_mask: u32) -> bool {
    let state = PROCESS_POWER_THROTTLING_STATE {
        Version: POWER_THROTTLING_CURRENT_VERSION,
        ControlMask: control_mask,
        StateMask: state_mask,
    };
    set_process_information(handle, ProcessPowerThrottling, &state)
}

/// The memory priority (TryGetMemoryPriority); Err(MEMORY_PRIORITY_NORMAL) when it cannot be read, the value the C# out
/// parameter keeps.
fn try_get_memory_priority(handle: &ProcessHandle) -> Result<u32, u32> {
    let mut information = MEMORY_PRIORITY_INFORMATION { MemoryPriority: 0 };
    if get_process_information(handle, ProcessMemoryPriority, &mut information) {
        Ok(information.MemoryPriority)
    } else {
        Err(NORMAL_MEMORY_PRIORITY)
    }
}

fn set_memory_priority(handle: &ProcessHandle, memory_priority: u32) -> bool {
    let information = MEMORY_PRIORITY_INFORMATION {
        MemoryPriority: memory_priority,
    };
    set_process_information(handle, ProcessMemoryPriority, &information)
}

impl ProcessThrottle for NativeProcessThrottle {
    fn demote(&self, process: &ProcessEntry, now: i64) -> Option<DemotionRecord> {
        let OpenResult::Opened(handle) = open(process.key()) else {
            return None;
        };
        let priority_class = get_priority_class(&handle);
        if is_raised_priority(priority_class) {
            return None;
        }
        let priority_lowered = priority_class == NORMAL_PRIORITY_CLASS
            && set_priority_class(&handle, BELOW_NORMAL_PRIORITY_CLASS);
        let efficiency_mode_set = should_set_efficiency_mode(has_own_power_throttling(&handle))
            && set_efficiency_mode(&handle);
        let memory_priority = try_get_memory_priority(&handle);
        let original_memory_priority = memory_priority.unwrap_or_else(|unread| unread);
        let memory_priority_lowered = memory_priority.is_ok()
            && original_memory_priority > LOW_MEMORY_PRIORITY
            && set_memory_priority(&handle, LOW_MEMORY_PRIORITY);
        Some(DemotionRecord::new(
            &process.name,
            now,
            priority_lowered,
            efficiency_mode_set,
            memory_priority_lowered,
            original_memory_priority,
        ))
    }

    fn restore(&self, key: ProcessKey, record: &DemotionRecord) -> bool {
        let handle = match open(key) {
            OpenResult::Opened(handle) => handle,
            OpenResult::Gone => return true,
            OpenResult::Failed => return false,
        };
        // Only what the app set and is still there: a change made since by the user or the app itself is kept
        if record.priority_lowered && get_priority_class(&handle) == BELOW_NORMAL_PRIORITY_CLASS {
            set_priority_class(&handle, NORMAL_PRIORITY_CLASS);
        }
        // ControlMask 0 hands the power throttling back to Windows (ControlMask EXECUTION_SPEED with StateMask 0 would
        // force high QoS)
        if record.efficiency_mode_set {
            set_power_throttling(&handle, 0, 0);
        }
        if record.memory_priority_lowered
            && try_get_memory_priority(&handle) == Ok(LOW_MEMORY_PRIORITY)
        {
            set_memory_priority(
                &handle,
                if record.original_memory_priority > LOW_MEMORY_PRIORITY {
                    record.original_memory_priority
                } else {
                    NORMAL_MEMORY_PRIORITY
                },
            );
        }
        true
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::cell::{Cell, RefCell};

    /// 2026-12-16 12:00 UTC.
    const NOW: i64 = 639_330_192_000_000_000;
    const ONE_SECOND: i64 = 10_000_000;
    const PROCESSORS: i32 = 4;
    const OWN_SESSION: i32 = 1;
    const OWN_PROCESS: i32 = 50;

    fn process(
        id: i32,
        name: &str,
        session_id: i32,
        create_time: i64,
        cpu_time: i64,
    ) -> ProcessEntry {
        ProcessEntry {
            id,
            parent_id: 0,
            name: name.into(),
            session_id,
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
    fn get_cpu_percentage_is_a_share_of_the_whole_machine() {
        assert!((get_cpu_percentage(0, ONE_SECOND, ONE_SECOND, 4) - 25.0).abs() < 0.001);
        assert_eq!(get_cpu_percentage(500, 100, ONE_SECOND, 4), 0.0);
        assert_eq!(get_cpu_percentage(0, 100, 0, 4), 0.0);
        assert_eq!(get_cpu_percentage(0, 10 * ONE_SECOND, ONE_SECOND, 1), 100.0);
    }

    #[test]
    fn should_demote_thresholds() {
        for (total, process, expected) in [
            (30.0, 25.0, true),
            (30.0, 24.9, false),
            (35.0, 12.0, true),
            (34.9, 12.0, false),
            (80.0, 11.9, false),
        ] {
            assert_eq!(should_demote(total, process), expected, "{total} {process}");
        }
    }

    #[test]
    fn should_restore_hysteresis_and_minimum_hold() {
        assert!(!should_restore(1.0, 14 * ONE_SECOND, false), "held < 15 s");
        assert!(should_restore(3.9, 15 * ONE_SECOND, false));
        assert!(!should_restore(4.0, 300 * ONE_SECOND, false), "still at 4%");
        assert!(!should_restore(11.0, 300 * ONE_SECOND, false), "between");
        assert!(should_restore(50.0, 0, true), "in use: at once");
    }

    #[test]
    fn is_user_active_input_within_a_minute() {
        assert!(is_user_active(Some(59 * ONE_SECOND)));
        assert!(!is_user_active(Some(60 * ONE_SECOND)));
        assert!(!is_user_active(None));
    }

    #[test]
    fn is_candidate_only_ordinary_processes_of_the_user_session() {
        let excluded: HashSet<String> = [fold_case("keepme")].into();
        let p = |id, name: &str, session, create| process(id, name, session, create, 0);
        let candidate =
            |process: ProcessEntry, session| is_candidate(&process, session, 50, &excluded);
        assert!(candidate(p(100, "worker", 1, 1000), 1));
        assert!(!candidate(p(100, "worker", 0, 1000), 1), "service");
        assert!(!candidate(p(100, "worker", 2, 1000), 1), "other user");
        assert!(!candidate(p(100, "worker", 1, 1000), -1), "session unknown");
        assert!(!candidate(p(50, "RamSweep", 1, 1000), 1), "this app");
        assert!(!candidate(p(100, "worker", 1, 0), 1), "no start time");
        assert!(!candidate(p(100, "KeepMe", 1, 1000), 1), "excluded");
        assert!(!candidate(p(100, "explorer", 1, 1000), 1), "shell");
        assert!(!candidate(p(100, "dwm", 1, 1000), 1), "dwm");
        assert!(!candidate(p(4, "System", 1, 1000), 1), "system");
    }

    #[test]
    fn native_throttle_decisions() {
        assert!(is_raised_priority(HIGH_PRIORITY_CLASS));
        assert!(is_raised_priority(ABOVE_NORMAL_PRIORITY_CLASS));
        assert!(is_raised_priority(REALTIME_PRIORITY_CLASS));
        assert!(!is_raised_priority(NORMAL_PRIORITY_CLASS));
        assert!(!is_raised_priority(BELOW_NORMAL_PRIORITY_CLASS));
        assert_eq!(ACCESS_ATTEMPTS, [1024 | 512, 4096 | 512]);
        assert!(is_gone(87));
        assert!(!is_gone(5), "access denied: retried");
        assert!(!is_gone(0));
        assert!(should_set_efficiency_mode(Some(false)));
        assert!(
            !should_set_efficiency_mode(Some(true)),
            "chosen by the process"
        );
        assert!(!should_set_efficiency_mode(None), "unknown");
        assert!(is_windows11_or_greater(10, 22000));
        assert!(is_windows11_or_greater(10, 26200));
        assert!(!is_windows11_or_greater(10, 19045));
        assert!(!is_windows11_or_greater(6, 9200), "a manifest shim");
    }

    #[test]
    fn demotion_store_format_and_parse_round_trip() {
        let record = DemotionRecord::new("my|app", NOW, true, false, true, 3);
        let (name, data) = format(key(1234, 5678), &record);
        let parsed = try_parse(Some(&name), Some(&data));
        assert_eq!(parsed, Some((key(1234, 5678), record)));
    }

    #[test]
    fn demotion_store_parse_rejects_invalid_values() {
        for (name, data) in [
            (None, "1|5|0|x"),
            (Some("1234"), "1|5|0|x"),
            (Some("1234:0"), "1|5|0|x"),
            (Some("0:5678"), "1|5|0|x"),
            (Some("x:5678"), "1|5|0|x"),
            (Some("1234:5678"), ""),
            (Some("1234:5678"), "1|5|0"),
            (Some("1234:5678"), "a|5|0|x"),
            (Some("1234:5678"), "1|-1|0|x"),
            (Some("1234:5678"), "0|5|0|x"), // nothing changed
        ] {
            assert!(try_parse(name, Some(data)).is_none(), "{name:?} {data}");
        }
    }

    #[derive(Default)]
    struct FakeStore {
        saved: RefCell<Vec<(ProcessKey, DemotionRecord)>>,
        saves: Cell<usize>,
    }

    impl DemotionStore for FakeStore {
        fn load(&self) -> Vec<(ProcessKey, DemotionRecord)> {
            self.saved.borrow().clone()
        }

        fn save(&self, demotions: &[(ProcessKey, DemotionRecord)]) {
            self.saves.set(self.saves.get() + 1);
            *self.saved.borrow_mut() = demotions.to_vec();
        }
    }

    #[derive(Default)]
    struct FakeThrottle {
        change_nothing: Cell<bool>,
        fail_restores: Cell<bool>,
        demoted: RefCell<Vec<ProcessKey>>,
        restored: RefCell<Vec<ProcessKey>>,
    }

    impl ProcessThrottle for FakeThrottle {
        fn demote(&self, process: &ProcessEntry, now: i64) -> Option<DemotionRecord> {
            self.demoted.borrow_mut().push(process.key());
            (!self.change_nothing.get()).then(|| {
                DemotionRecord::new(&process.name, now, true, true, true, NORMAL_MEMORY_PRIORITY)
            })
        }

        fn restore(&self, key: ProcessKey, _record: &DemotionRecord) -> bool {
            self.restored.borrow_mut().push(key);
            !self.fail_restores.get()
        }
    }

    struct Fixture {
        efficiency: BackgroundEfficiency<FakeThrottle, FakeStore>,
        in_use: HashSet<i32>,
        now: i64,
    }

    impl Fixture {
        fn new() -> Self {
            Self::with_store(FakeStore::default())
        }

        fn with_store(store: FakeStore) -> Self {
            Self {
                efficiency: BackgroundEfficiency::new(FakeThrottle::default(), store),
                in_use: HashSet::new(),
                now: NOW,
            }
        }

        fn step(&mut self, enabled: bool, user_active: bool, processes: &[ProcessEntry]) {
            let in_use = self.in_use.clone();
            self.efficiency.update(
                processes,
                self.now,
                enabled,
                user_active,
                || in_use,
                &[],
                OWN_SESSION,
                OWN_PROCESS,
                PROCESSORS,
            );
            self.now += 5 * ONE_SECOND;
        }

        fn throttle(&self) -> &FakeThrottle {
            self.efficiency.throttle()
        }

        fn store(&self) -> &FakeStore {
            self.efficiency.store()
        }

        fn demoted_ids(&self) -> Vec<i32> {
            self.throttle()
                .demoted
                .borrow()
                .iter()
                .map(|k| k.id)
                .collect()
        }

        fn restored_ids(&self) -> Vec<i32> {
            self.throttle()
                .restored
                .borrow()
                .iter()
                .map(|k| k.id)
                .collect()
        }
    }

    // 5 s steps on 4 processors: a CPU time growth of 20 s is 100%, 1 s is 5%
    fn busy(id: i32, name: &str, cpu_seconds: i64) -> ProcessEntry {
        busy_at(id, name, cpu_seconds, 1000)
    }

    fn busy_at(id: i32, name: &str, cpu_seconds: i64, create_time: i64) -> ProcessEntry {
        process(id, name, OWN_SESSION, create_time, cpu_seconds * ONE_SECOND)
    }

    #[test]
    fn first_sample_only_sets_the_baseline() {
        let mut f = Fixture::new();
        f.step(true, true, &[busy(100, "worker", 1000)]);
        assert!(f.demoted_ids().is_empty());
    }

    #[test]
    fn busy_background_process_is_demoted_and_calm_ones_are_not() {
        let mut f = Fixture::new();
        f.step(true, true, &[busy(100, "worker", 0), busy(101, "calm", 0)]);
        f.step(true, true, &[busy(100, "worker", 6), busy(101, "calm", 0)]);
        assert_eq!(f.demoted_ids(), [100]);
        assert!(f.efficiency.is_demoted(key(100, 1000)));
    }

    #[test]
    fn user_away_restores_everything_and_keeps_the_cpu_samples() {
        let mut f = Fixture::new();
        f.step(true, true, &[busy(100, "worker", 0)]);
        f.step(true, true, &[busy(100, "worker", 6)]);
        f.step(true, false, &[busy(100, "worker", 12)]);
        assert_eq!(f.restored_ids(), [100]);
        assert_eq!(f.efficiency.demoted_count(), 0);
        // Back: demoted again at once, the CPU baseline was kept
        f.step(true, true, &[busy(100, "worker", 18)]);
        assert_eq!(f.demoted_ids().len(), 2);
    }

    #[test]
    fn restore_that_cannot_open_is_retried_up_to_three_attempts() {
        let mut f = Fixture::new();
        f.step(true, true, &[busy(100, "worker", 0)]);
        f.step(true, true, &[busy(100, "worker", 6)]);
        f.throttle().fail_restores.set(true);
        f.efficiency.restore_all(false);
        f.efficiency.restore_all(false);
        assert_eq!(f.efficiency.demoted_count(), 1, "kept for a retry");
        assert_eq!(f.store().saved.borrow().len(), 1, "still stored");
        f.efficiency.restore_all(false);
        assert_eq!(f.restored_ids().len(), 3);
        assert_eq!(f.efficiency.demoted_count(), 0, "given up after three");
        assert!(f.store().saved.borrow().is_empty());
    }

    #[test]
    fn restore_that_cannot_open_is_retried_on_the_next_step() {
        let mut f = Fixture::new();
        f.step(true, true, &[busy(100, "worker", 0)]);
        f.step(true, true, &[busy(100, "worker", 6)]);
        f.throttle().fail_restores.set(true);
        f.step(false, true, &[busy(100, "worker", 6)]);
        assert_eq!(f.efficiency.demoted_count(), 1);
        f.throttle().fail_restores.set(false);
        f.step(false, true, &[busy(100, "worker", 6)]);
        assert_eq!(f.restored_ids().len(), 2);
        assert_eq!(f.efficiency.demoted_count(), 0);
    }

    #[test]
    fn demotions_are_stored_and_cleared_on_restore() {
        let mut f = Fixture::new();
        f.step(true, true, &[busy(100, "worker", 0)]);
        assert_eq!(f.store().saves.get(), 0, "nothing changed, nothing written");
        f.step(true, true, &[busy(100, "worker", 6)]);
        let keys: Vec<ProcessKey> = f.store().saved.borrow().iter().map(|(k, _)| *k).collect();
        assert_eq!(keys, [key(100, 1000)]);
        f.efficiency.restore_all(true);
        assert!(f.store().saved.borrow().is_empty());
    }

    fn stored_previous_run() -> FakeStore {
        let store = FakeStore::default();
        store.saved.borrow_mut().push((
            key(100, 1000),
            DemotionRecord::new("worker", NOW - 3600 * ONE_SECOND, true, true, false, 0),
        ));
        store
    }

    #[test]
    fn stored_demotions_of_a_previous_run_are_restored_on_start() {
        let f = Fixture::with_store(stored_previous_run());
        f.efficiency.restore_all(false);
        assert_eq!(*f.throttle().restored.borrow(), [key(100, 1000)]);
        assert!(f.store().saved.borrow().is_empty());
        assert_eq!(f.efficiency.demoted_count(), 0);
    }

    #[test]
    fn stored_demotions_of_an_exited_process_are_dropped() {
        let mut f = Fixture::with_store(stored_previous_run());
        f.step(true, true, &[busy_at(100, "newcomer", 0, 2000)]);
        assert!(f.restored_ids().is_empty(), "the ID was reused");
        assert!(f.store().saved.borrow().is_empty());
    }

    #[test]
    fn user_away_nothing_is_demoted() {
        let mut f = Fixture::new();
        f.step(true, false, &[busy(100, "worker", 0)]);
        f.step(true, false, &[busy(100, "worker", 10)]);
        assert!(f.demoted_ids().is_empty());
    }

    #[test]
    fn process_in_use_is_not_demoted() {
        let mut f = Fixture::new();
        f.in_use.insert(100);
        f.step(true, true, &[busy(100, "worker", 0)]);
        f.step(true, true, &[busy(100, "worker", 10)]);
        assert!(f.demoted_ids().is_empty());
    }

    #[test]
    fn demoted_is_restored_only_after_the_hold_once_it_calms_down() {
        let mut f = Fixture::new();
        f.step(true, true, &[busy(100, "worker", 0)]);
        f.step(true, true, &[busy(100, "worker", 6)]);
        f.step(true, true, &[busy(100, "worker", 6)]);
        f.step(true, true, &[busy(100, "worker", 6)]);
        assert!(f.restored_ids().is_empty(), "held less than 15 s");
        f.step(true, true, &[busy(100, "worker", 6)]);
        assert_eq!(f.restored_ids(), [100]);
        assert_eq!(f.efficiency.demoted_count(), 0);
    }

    #[test]
    fn demoted_stays_while_between_the_thresholds() {
        let mut f = Fixture::new();
        f.step(true, true, &[busy(100, "worker", 0)]);
        f.step(true, true, &[busy(100, "worker", 6)]);
        for i in 1..=6 {
            f.step(true, true, &[busy(100, "worker", 6 + i * 2)]);
        }
        assert!(f.restored_ids().is_empty());
        assert_eq!(f.efficiency.demoted_count(), 1);
    }

    #[test]
    fn demoted_is_restored_at_once_when_it_comes_into_use() {
        let mut f = Fixture::new();
        f.step(true, true, &[busy(100, "worker", 0)]);
        f.step(true, true, &[busy(100, "worker", 6)]);
        f.in_use.insert(100);
        f.step(true, true, &[busy(100, "worker", 12)]);
        assert_eq!(f.restored_ids().len(), 1);
    }

    #[test]
    fn turned_off_restores_everything() {
        let mut f = Fixture::new();
        f.step(true, true, &[busy(100, "worker", 0), busy(101, "other", 0)]);
        f.step(true, true, &[busy(100, "worker", 6), busy(101, "other", 6)]);
        assert_eq!(f.demoted_ids().len(), 2);
        f.step(
            false,
            true,
            &[busy(100, "worker", 12), busy(101, "other", 12)],
        );
        assert_eq!(f.restored_ids().len(), 2);
        assert_eq!(f.efficiency.demoted_count(), 0);
    }

    #[test]
    fn reused_process_id_is_neither_restored_nor_taken_for_the_demoted_one() {
        let mut f = Fixture::new();
        f.step(true, true, &[busy(100, "worker", 0)]);
        f.step(true, true, &[busy(100, "worker", 6)]);
        f.step(true, true, &[busy_at(100, "newcomer", 0, 2000)]);
        assert!(
            f.restored_ids().is_empty(),
            "the exited one is not restored"
        );
        assert!(!f.efficiency.is_demoted(key(100, 1000)));
        assert!(!f.efficiency.is_demoted(key(100, 2000)));
    }

    #[test]
    fn restore_all_restores_only_what_was_demoted_and_stops_for_good() {
        let mut f = Fixture::new();
        f.step(true, true, &[busy(100, "worker", 0), busy(101, "calm", 0)]);
        f.step(true, true, &[busy(100, "worker", 6), busy(101, "calm", 0)]);
        f.efficiency.restore_all(true);
        assert_eq!(f.restored_ids(), [100]);
        f.step(true, true, &[busy(100, "worker", 12)]);
        f.step(true, true, &[busy(100, "worker", 18)]);
        assert_eq!(f.demoted_ids().len(), 1, "nothing is demoted after exit");
    }

    #[test]
    fn nothing_changed_is_not_tracked() {
        let mut f = Fixture::new();
        f.throttle().change_nothing.set(true);
        f.step(true, true, &[busy(100, "worker", 0)]);
        f.step(true, true, &[busy(100, "worker", 6)]);
        assert_eq!(f.efficiency.demoted_count(), 0);
        f.efficiency.restore_all(false);
        assert!(f.restored_ids().is_empty());
    }

    #[test]
    fn demotions_enumerate_like_a_dotnet_dictionary() {
        let mut demotions = Demotions::default();
        let record = DemotionRecord::new("x", 0, true, false, false, 5);
        for id in 1..=4 {
            demotions.insert(key(id, 1), record.clone());
        }
        demotions.remove(key(2, 1));
        demotions.remove(key(3, 1));
        demotions.insert(key(5, 1), record.clone());
        demotions.insert(key(6, 1), record);
        // The last freed slot (3) is reused first, then 2
        let ids: Vec<i32> = demotions.keys().iter().map(|k| k.id).collect();
        assert_eq!(ids, [1, 6, 5, 4]);
        assert_eq!(demotions.len(), 4);
    }
}
