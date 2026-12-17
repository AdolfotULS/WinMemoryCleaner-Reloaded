//! The processes an automatic optimization leaves untouched: the apps in use (ProcessProtection.cs). Every Win32 and COM
//! call fails silently.

use crate::{
    activity::{self, ProcessActivityTracker},
    policy,
    settings::now_ticks,
    types::{ProcessEntry, ProcessKey},
};
use std::{
    cmp::Ordering,
    collections::{HashMap, HashSet, VecDeque},
    ffi::c_void,
    mem, ptr,
};
use windows_sys::{
    Win32::{
        Foundation::{HWND, LPARAM},
        Graphics::Dwm::DwmGetWindowAttribute,
        System::{
            Com::{CoCreateInstance, CoInitializeEx, CoUninitialize},
            RemoteDesktop::{ProcessIdToSessionId, WTSGetActiveConsoleSessionId},
            Threading::GetCurrentProcessId,
        },
        UI::WindowsAndMessaging::{
            EnumChildWindows, EnumWindows, GetClassNameW, GetForegroundWindow,
            GetWindowThreadProcessId, IsIconic, IsWindowVisible,
        },
    },
    core::{BOOL, GUID, HRESULT},
};

/// How far up the parent chain of an app in use the protection goes.
pub const MAX_PARENT_LEVELS: usize = 8;

/// An app that was in the foreground within this time (ticks, 2 minutes) is still in use.
pub const RECENT_FOREGROUND_WINDOW: i64 = 2 * 600_000_000;

const APPLICATION_FRAME_WINDOW_CLASS: &str = "ApplicationFrameWindow";
const DWMWA_CLOAKED: u32 = 14;

/// The key a name has under StringComparer.OrdinalIgnoreCase: every character in upper case (simple, one-to-one mapping).
pub fn fold_case(text: &str) -> String {
    text.chars()
        .map(|c| {
            let mut upper = c.to_uppercase();
            match (upper.next(), upper.next()) {
                (Some(single), None) => single,
                _ => c,
            }
        })
        .collect()
}

/// string.Equals(a, b, StringComparison.OrdinalIgnoreCase).
pub fn eq_ignore_case(a: &str, b: &str) -> bool {
    fold_case(a) == fold_case(b)
}

/// StringComparer.OrdinalIgnoreCase.Compare: the upper-case UTF-16 units, in order.
pub fn cmp_ignore_case(a: &str, b: &str) -> Ordering {
    fold_case(a).encode_utf16().cmp(fold_case(b).encode_utf16())
}

/// The apps in use, matched by ID (found by the app) or by name (published by the app for the service) (ProtectedProcesses).
#[derive(Clone, Debug, Default, PartialEq, Eq)]
pub struct ProtectedProcesses {
    pub ids: HashSet<i32>,
    /// `fold_case` keys: names match in any case.
    names: HashSet<String>,
}

impl ProtectedProcesses {
    pub fn new<'a>(ids: HashSet<i32>, names: impl IntoIterator<Item = &'a str>) -> Self {
        Self {
            ids,
            names: names.into_iter().map(fold_case).collect(),
        }
    }

    pub fn contains(&self, process: &ProcessEntry) -> bool {
        self.ids.contains(&process.id) || self.names.contains(&fold_case(&process.name))
    }
}

fn is_system_process_id(id: i32) -> bool {
    id == 0 || id == 4
}

/// Adds the ID if it is not there yet: a HashSet<int> of the C#, which enumerates in insertion order.
fn push_unique(ids: &mut Vec<i32>, id: i32) {
    if !ids.contains(&id) {
        ids.push(id);
    }
}

/// Expands the processes in use with their parent chain (up to MAX_PARENT_LEVELS, same session only, stopping at a
/// reused parent ID) and their same-name descendants (ProcessProtection.Expand). The seed order matters, as in the C#:
/// a seed already added as the parent of an earlier one does not climb its own chain.
pub fn expand(seeds: &[i32], processes: &[ProcessEntry]) -> HashSet<i32> {
    let mut by_id: HashMap<i32, &ProcessEntry> = HashMap::new();
    let mut children: HashMap<i32, Vec<&ProcessEntry>> = HashMap::new();
    for process in processes {
        by_id.entry(process.id).or_insert(process);
        if process.parent_id != process.id {
            children.entry(process.parent_id).or_default().push(process);
        }
    }
    let mut protected = HashSet::new();
    for &seed in seeds {
        if seed <= 0 || is_system_process_id(seed) || !protected.insert(seed) {
            continue;
        }
        let Some(&(mut current)) = by_id.get(&seed) else {
            continue;
        };
        for _ in 0..MAX_PARENT_LEVELS {
            if current.parent_id <= 0
                || current.parent_id == current.id
                || is_system_process_id(current.parent_id)
            {
                break;
            }
            let Some(&parent) = by_id.get(&current.parent_id) else {
                break;
            };
            // Services and other sessions are not part of what the user is using
            if parent.session_id != current.session_id {
                break;
            }
            // A parent that started after its child is a reused ID, not the real parent
            if current.create_time > 0 && parent.create_time > current.create_time {
                break;
            }
            protected.insert(parent.id);
            current = parent;
        }
    }

    // Same-name descendants (browser tabs, Electron helpers...)
    let mut queue: VecDeque<i32> = protected.iter().copied().collect();
    while let Some(id) = queue.pop_front() {
        let Some(process) = by_id.get(&id) else {
            continue;
        };
        for child in children.get(&process.id).into_iter().flatten() {
            if !eq_ignore_case(&child.name, &process.name) {
                continue;
            }
            if process.create_time > 0
                && child.create_time > 0
                && child.create_time < process.create_time
            {
                continue;
            }
            if protected.insert(child.id) {
                queue.push_back(child.id);
            }
        }
    }
    protected
}

/// The processes protected for an automatic optimization: the apps in use found here (none in the service) and the
/// names the app published (ProcessProtection.GetProtectedProcesses).
pub fn get_protected_processes(processes: &[ProcessEntry]) -> ProtectedProcesses {
    let ids = get_in_use_process_ids(processes, activity::current(), now_ticks());
    let names = policy::get_published_protected_process_names();
    ProtectedProcesses::new(ids, names.iter().map(String::as_str))
}

/// The IDs of the apps in use: foreground, visible windows, audio and recently in the foreground, expanded
/// (ProcessProtection.GetInUseProcessIds).
pub fn get_in_use_process_ids(
    processes: &[ProcessEntry],
    tracker: &ProcessActivityTracker,
    now: i64,
) -> HashSet<i32> {
    let mut seeds = Vec::new();
    for id in get_foreground_process_ids()
        .into_iter()
        .chain(get_visible_window_process_ids())
        .chain(get_active_audio_process_ids())
    {
        push_unique(&mut seeds, id);
    }
    // Recently in the foreground: matched by ID and start time, so a reused ID is not protected
    let recent: HashSet<ProcessKey> = tracker
        .get_recent_foreground(now, RECENT_FOREGROUND_WINDOW)
        .into_iter()
        .collect();
    for process in processes {
        if recent.contains(&process.key()) {
            push_unique(&mut seeds, process.id);
        }
    }
    expand(&seeds, processes)
}

/// The processes that own the foreground window; for a packaged (UWP) app also the owners of its child windows
/// (ProcessProtection.GetForegroundProcessIds). In insertion order, without repeats.
pub fn get_foreground_process_ids() -> Vec<i32> {
    // SAFETY: no arguments; a null window means none.
    let window = unsafe { GetForegroundWindow() };
    if window.is_null() {
        Vec::new()
    } else {
        get_window_process_ids(window)
    }
}

/// Whether a window class is the frame ApplicationFrameHost draws around packaged apps (case-sensitive).
pub fn is_application_frame_window(class_name: Option<&str>) -> bool {
    class_name == Some(APPLICATION_FRAME_WINDOW_CLASS)
}

/// The session whose processes automatic optimizations trim (ProcessProtection.ResolveOwnSessionId); -1 when unknown.
pub fn resolve_own_session_id(
    current_session_id: i32,
    published_session_id: Option<i32>,
    console_session_id: u32,
) -> i32 {
    if current_session_id > 0 {
        return current_session_id;
    }
    if let Some(published) = published_session_id
        && published > 0
    {
        return published;
    }
    if console_session_id == u32::MAX || console_session_id > i32::MAX as u32 {
        -1
    } else {
        console_session_id as i32
    }
}

/// The session of this process (ProcessProtection.GetOwnSessionId), or for the service the published or console one.
pub fn get_own_session_id() -> i32 {
    let mut current = 0u32;
    // SAFETY: only writes the session ID.
    if unsafe { ProcessIdToSessionId(GetCurrentProcessId(), &mut current) } == 0 {
        return -1;
    }
    let current = current as i32;
    if current > 0 {
        return current;
    }
    // SAFETY: no arguments.
    let console = unsafe { WTSGetActiveConsoleSessionId() };
    resolve_own_session_id(current, policy::get_published_session_id(), console)
}

/// The ID of the process that owns a window (0 when unknown).
fn window_process_id(window: HWND) -> i32 {
    let mut id = 0u32;
    // SAFETY: only writes the ID.
    unsafe { GetWindowThreadProcessId(window, &mut id) };
    id as i32
}

fn get_window_process_ids(window: HWND) -> Vec<i32> {
    let mut ids = Vec::new();
    let id = window_process_id(window);
    if id > 0 {
        ids.push(id);
    }
    if !is_application_frame_window(class_name(window).as_deref()) {
        return ids;
    }
    unsafe extern "system" fn child(window: HWND, parameter: LPARAM) -> BOOL {
        // SAFETY: the parameter is the Vec below, alive for the whole enumeration.
        let ids = unsafe { &mut *(parameter as *mut Vec<i32>) };
        let id = window_process_id(window);
        if id > 0 {
            push_unique(ids, id);
        }
        1
    }
    // SAFETY: the callback only touches the Vec passed in the parameter, which outlives the call.
    unsafe { EnumChildWindows(window, Some(child), &mut ids as *mut Vec<i32> as LPARAM) };
    ids
}

fn class_name(window: HWND) -> Option<String> {
    let mut buffer = [0u16; 256];
    // SAFETY: writes at most 256 characters into the buffer.
    let length = unsafe { GetClassNameW(window, buffer.as_mut_ptr(), buffer.len() as i32) };
    (length > 0).then(|| String::from_utf16_lossy(&buffer[..length as usize]))
}

/// The processes that own a visible, not minimized and not cloaked top-level window
/// (ProcessProtection.GetVisibleWindowProcessIds). In insertion order, without repeats.
pub fn get_visible_window_process_ids() -> Vec<i32> {
    unsafe extern "system" fn window(window: HWND, parameter: LPARAM) -> BOOL {
        // SAFETY: the parameter is the Vec below, alive for the whole enumeration; the other calls only read the window.
        unsafe {
            let ids = &mut *(parameter as *mut Vec<i32>);
            if IsWindowVisible(window) == 0 || IsIconic(window) != 0 || is_cloaked(window) {
                return 1;
            }
            for id in get_window_process_ids(window) {
                push_unique(ids, id);
            }
        }
        1
    }
    let mut ids = Vec::new();
    // SAFETY: the callback only touches the Vec passed in the parameter, which outlives the call.
    unsafe { EnumWindows(Some(window), &mut ids as *mut Vec<i32> as LPARAM) };
    ids
}

fn is_cloaked(window: HWND) -> bool {
    let mut cloaked = 0i32;
    // SAFETY: writes 4 bytes into the int. Fails without DWM: not cloaked.
    unsafe {
        DwmGetWindowAttribute(
            window,
            DWMWA_CLOAKED,
            (&mut cloaked as *mut i32).cast(),
            mem::size_of::<i32>() as u32,
        ) == 0
            && cloaked != 0
    }
}

// Core Audio, called through the vtables (ProcessProtection.AudioSessions)
const CLSID_MM_DEVICE_ENUMERATOR: GUID = GUID::from_u128(0xBCDE0395_E52F_467C_8E3D_C4579291692E);
const IID_IMM_DEVICE_ENUMERATOR: GUID = GUID::from_u128(0xA95664D2_9614_4F35_A746_DE8DB63617E6);
const IID_IAUDIO_SESSION_MANAGER2: GUID = GUID::from_u128(0x77AA99A0_1BD6_484F_8BC7_2C654C9A9B6F);
const IID_IAUDIO_SESSION_CONTROL2: GUID = GUID::from_u128(0xBFB7FF88_7239_4FC9_8FA2_07C950BE9C6D);
const CLSCTX_ALL: u32 = 0x17;
const DEVICE_STATE_ACTIVE: u32 = 1;
const E_RENDER: i32 = 0;
const AUDIO_SESSION_STATE_ACTIVE: i32 = 1;
const COINIT_MULTITHREADED: u32 = 0;

/// The method at a vtable slot of a COM object.
///
/// # Safety
/// `object` must be a live COM interface pointer with at least `slot + 1` methods, and `F` its exact signature.
unsafe fn method<F: Copy>(object: *mut c_void, slot: usize) -> F {
    // SAFETY: per the contract, the object starts with its vtable pointer and the slot holds a function of type F.
    unsafe {
        let vtable = *(object as *const *const usize);
        mem::transmute_copy(&*vtable.add(slot))
    }
}

/// IUnknown::Release.
unsafe fn release(object: *mut c_void) {
    if !object.is_null() {
        // SAFETY: a live COM object; slot 2 is Release.
        unsafe { method::<unsafe extern "system" fn(*mut c_void) -> u32>(object, 2)(object) };
    }
}

/// The processes with an active audio session on any active playback device; empty on any error.
pub fn get_active_audio_process_ids() -> Vec<i32> {
    // SAFETY: COM is initialized on this thread for the duration of the query, and uninitialized only if this call did it.
    unsafe {
        let initialized = CoInitializeEx(ptr::null(), COINIT_MULTITHREADED) >= 0;
        let ids = audio_process_ids();
        if initialized {
            CoUninitialize();
        }
        ids
    }
}

unsafe fn audio_process_ids() -> Vec<i32> {
    type GetCount = unsafe extern "system" fn(*mut c_void, *mut u32) -> HRESULT;
    type Item = unsafe extern "system" fn(*mut c_void, u32, *mut *mut c_void) -> HRESULT;
    type EnumEndpoints =
        unsafe extern "system" fn(*mut c_void, i32, u32, *mut *mut c_void) -> HRESULT;
    type Activate = unsafe extern "system" fn(
        *mut c_void,
        *const GUID,
        u32,
        *const c_void,
        *mut *mut c_void,
    ) -> HRESULT;
    type GetEnumerator = unsafe extern "system" fn(*mut c_void, *mut *mut c_void) -> HRESULT;
    type GetSessionCount = unsafe extern "system" fn(*mut c_void, *mut i32) -> HRESULT;
    type GetSession = unsafe extern "system" fn(*mut c_void, i32, *mut *mut c_void) -> HRESULT;
    type QueryInterface =
        unsafe extern "system" fn(*mut c_void, *const GUID, *mut *mut c_void) -> HRESULT;
    type GetState = unsafe extern "system" fn(*mut c_void, *mut i32) -> HRESULT;
    type GetProcessId = unsafe extern "system" fn(*mut c_void, *mut u32) -> HRESULT;

    let mut ids = Vec::new();
    // Released at the end, as the C# does with its list
    let mut objects: Vec<*mut c_void> = Vec::new();
    // SAFETY: every pointer is a COM interface returned by the call before, used with its documented vtable slots, and
    // released once at the end.
    unsafe {
        let mut enumerator = ptr::null_mut();
        if CoCreateInstance(
            &CLSID_MM_DEVICE_ENUMERATOR,
            ptr::null_mut(),
            CLSCTX_ALL,
            &IID_IMM_DEVICE_ENUMERATOR,
            &mut enumerator,
        ) < 0
            || enumerator.is_null()
        {
            return ids;
        }
        objects.push(enumerator);
        'devices: {
            let mut devices = ptr::null_mut();
            if method::<EnumEndpoints>(enumerator, 3)(
                enumerator,
                E_RENDER,
                DEVICE_STATE_ACTIVE,
                &mut devices,
            ) != 0
                || devices.is_null()
            {
                break 'devices;
            }
            objects.push(devices);
            let mut device_count = 0u32;
            if method::<GetCount>(devices, 3)(devices, &mut device_count) != 0 {
                break 'devices;
            }
            for d in 0..device_count {
                let mut device = ptr::null_mut();
                if method::<Item>(devices, 4)(devices, d, &mut device) != 0 || device.is_null() {
                    continue;
                }
                objects.push(device);
                let mut manager = ptr::null_mut();
                if method::<Activate>(device, 3)(
                    device,
                    &IID_IAUDIO_SESSION_MANAGER2,
                    CLSCTX_ALL,
                    ptr::null(),
                    &mut manager,
                ) != 0
                    || manager.is_null()
                {
                    continue;
                }
                objects.push(manager);
                let mut sessions = ptr::null_mut();
                if method::<GetEnumerator>(manager, 5)(manager, &mut sessions) != 0
                    || sessions.is_null()
                {
                    continue;
                }
                objects.push(sessions);
                let mut session_count = 0i32;
                if method::<GetSessionCount>(sessions, 3)(sessions, &mut session_count) != 0 {
                    continue;
                }
                for s in 0..session_count {
                    let mut control = ptr::null_mut();
                    if method::<GetSession>(sessions, 4)(sessions, s, &mut control) != 0
                        || control.is_null()
                    {
                        continue;
                    }
                    objects.push(control);
                    // The C# cast `as IAudioSessionControl2`
                    let mut session = ptr::null_mut();
                    if method::<QueryInterface>(control, 0)(
                        control,
                        &IID_IAUDIO_SESSION_CONTROL2,
                        &mut session,
                    ) < 0
                        || session.is_null()
                    {
                        continue;
                    }
                    objects.push(session);
                    let mut state = 0i32;
                    if method::<GetState>(session, 3)(session, &mut state) != 0
                        || state != AUDIO_SESSION_STATE_ACTIVE
                    {
                        continue;
                    }
                    // 0 is the system sounds session
                    let mut process_id = 0u32;
                    if method::<GetProcessId>(session, 14)(session, &mut process_id) >= 0
                        && process_id > 0
                        && process_id <= i32::MAX as u32
                    {
                        push_unique(&mut ids, process_id as i32);
                    }
                }
            }
        }
        for object in objects {
            release(object);
        }
    }
    ids
}

#[cfg(test)]
mod tests {
    use super::*;

    const MB: i64 = 1024 * 1024;

    pub(crate) fn process(
        id: i32,
        name: &str,
        parent_id: i32,
        session_id: i32,
        create_time: i64,
    ) -> ProcessEntry {
        ProcessEntry {
            id,
            parent_id,
            name: name.into(),
            session_id,
            create_time,
            cpu_time: 0,
            working_set: 100 * MB,
            private_working_set: -1,
        }
    }

    fn sorted(ids: HashSet<i32>) -> Vec<i32> {
        let mut ids: Vec<i32> = ids.into_iter().collect();
        ids.sort();
        ids
    }

    #[test]
    fn is_application_frame_window_is_case_sensitive() {
        assert!(is_application_frame_window(Some("ApplicationFrameWindow")));
        assert!(!is_application_frame_window(Some("applicationframewindow")));
        assert!(!is_application_frame_window(Some(
            "Windows.UI.Core.CoreWindow"
        )));
        assert!(!is_application_frame_window(None));
    }

    #[test]
    fn resolve_own_session_id_cases() {
        for (current, published, console, expected) in [
            (2, None, 1u32, 2),
            (0, Some(3), 1, 3),
            (0, None, 1, 1),
            (0, Some(0), 1, 1),
            (0, None, 0xFFFF_FFFF, -1),
            (0, Some(3), 0xFFFF_FFFF, 3),
        ] {
            assert_eq!(
                resolve_own_session_id(current, published, console),
                expected
            );
        }
    }

    #[test]
    fn expand_adds_the_parent_chain_in_the_same_session() {
        let processes = [
            process(500, "services", 0, 0, 1),
            process(600, "explorer", 500, 1, 10),
            process(700, "cmd", 600, 1, 20),
            process(800, "game", 700, 1, 30),
            process(900, "unrelated", 600, 1, 40),
        ];
        assert_eq!(sorted(expand(&[800], &processes)), [600, 700, 800]);
    }

    #[test]
    fn expand_stops_at_a_reused_parent_id() {
        let processes = [
            process(600, "newer", 0, 1, 50),
            process(800, "game", 600, 1, 30),
        ];
        assert_eq!(sorted(expand(&[800], &processes)), [800]);
    }

    #[test]
    fn expand_climbs_at_most_eight_levels() {
        let processes: Vec<_> = (1..=12)
            .map(|level| {
                process(
                    100 + level,
                    &format!("p{level}"),
                    100 + level + 1,
                    1,
                    100 - level as i64,
                )
            })
            .collect();
        let ids = expand(&[101], &processes);
        assert_eq!(ids.len(), 1 + MAX_PARENT_LEVELS);
        assert!(!ids.contains(&(101 + MAX_PARENT_LEVELS as i32 + 1)));
    }

    #[test]
    fn expand_adds_same_name_descendants_only() {
        let processes = [
            process(100, "chrome", 0, 1, 10),
            process(101, "chrome", 100, 1, 11),
            process(102, "chrome", 101, 1, 12),
            process(103, "crashpad", 100, 1, 13),
        ];
        assert_eq!(sorted(expand(&[100], &processes)), [100, 101, 102]);
    }

    #[test]
    fn expand_keeps_seeds_missing_from_the_snapshot_and_ignores_system_ids() {
        assert_eq!(sorted(expand(&[0, 4, 1234], &[])), [1234]);
    }

    #[test]
    fn protected_processes_match_by_id_or_name() {
        let protected = ProtectedProcesses::new(HashSet::from([1]), ["Code"]);
        assert!(protected.contains(&process(1, "x", 0, 1, 1000)));
        assert!(protected.contains(&process(2, "code", 0, 1, 1000)));
        assert!(!protected.contains(&process(3, "other", 0, 1, 1000)));
    }

    #[test]
    fn window_and_audio_queries_fail_safely() {
        let _ = get_foreground_process_ids();
        let _ = get_visible_window_process_ids();
        let _ = get_active_audio_process_ids();
        let _ = get_in_use_process_ids(
            &crate::snapshot::take(),
            &ProcessActivityTracker::default(),
            now_ticks(),
        );
        assert!(get_own_session_id() >= -1);
    }

    #[test]
    fn ignore_case_follows_ordinal_ignore_case() {
        assert!(eq_ignore_case("ÑANDÚ", "ñandú"));
        assert!(!eq_ignore_case("ß", "SS"));
        // Upper case: '_' sorts after the letters
        assert_eq!(cmp_ignore_case("ab", "a_"), Ordering::Less);
    }
}
