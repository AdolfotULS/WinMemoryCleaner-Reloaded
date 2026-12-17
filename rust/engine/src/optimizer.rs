//! The native part of the optimization (ComputerService): privileges, NTSTATUS errors, one function per memory area,
//! the trim of one process and the step order. Every optimization needs an elevated process.

use crate::memory::SYSTEM_MEMORY_LIST_INFORMATION;
use crate::types::{ProcessEntry, Reason, areas};
use crate::wide;
use std::{ffi::c_void, mem, ptr};
use windows_sys::Win32::{
    Foundation::{
        CloseHandle, ERROR_NOT_ALL_ASSIGNED, FILETIME, GetLastError, HANDLE, INVALID_HANDLE_VALUE,
        LUID, RtlNtStatusToDosError,
    },
    Security::{
        AdjustTokenPrivileges, LUID_AND_ATTRIBUTES, LookupPrivilegeValueW, SE_PRIVILEGE_ENABLED,
        TOKEN_ADJUST_PRIVILEGES, TOKEN_PRIVILEGES, TOKEN_QUERY,
    },
    Storage::FileSystem::{
        CreateFileW, FILE_ATTRIBUTE_NORMAL, FILE_FLAG_NO_BUFFERING, FILE_SHARE_READ,
        FILE_SHARE_WRITE, FlushFileBuffers, GetDriveTypeW, GetLogicalDrives, OPEN_EXISTING,
    },
    System::{
        Diagnostics::Debug::{
            FORMAT_MESSAGE_ARGUMENT_ARRAY, FORMAT_MESSAGE_FROM_SYSTEM,
            FORMAT_MESSAGE_IGNORE_INSERTS, FormatMessageW,
        },
        IO::DeviceIoControl,
        Memory::SetSystemFileCacheSize,
        ProcessStatus::EmptyWorkingSet,
        Threading::{
            GetCurrentProcess, GetProcessTimes, OpenProcess, OpenProcessToken,
            PROCESS_QUERY_LIMITED_INFORMATION, PROCESS_SET_QUOTA,
        },
        WindowsProgramming::DRIVE_FIXED,
    },
};

#[link(name = "ntdll", kind = "raw-dylib")]
unsafe extern "system" {
    // Returns an NTSTATUS code, it does not set the last Win32 error (missing from windows-sys)
    fn NtSetSystemInformation(class: i32, information: *const c_void, length: u32) -> i32;
}

pub const SE_DEBUG: &str = "SeDebugPrivilege";
pub const SE_INCREASE_QUOTA: &str = "SeIncreaseQuotaPrivilege";
pub const SE_PROFILE_SINGLE_PROCESS: &str = "SeProfileSingleProcessPrivilege";

/// ERROR_ACCESS_DENIED and ERROR_INVALID_PARAMETER: what `trim_process` reports for a protected process and for one that
/// already exited; the working set step does not count them as errors.
pub const ERROR_ACCESS_DENIED: i32 = 5;
pub const ERROR_INVALID_PARAMETER: i32 = 87;

const SYSTEM_COMBINE_PHYSICAL_MEMORY_INFORMATION: i32 = 130;
const SYSTEM_FILE_CACHE_INFORMATION: i32 = 21;
const SYSTEM_REGISTRY_RECONCILIATION_INFORMATION: i32 = 155;

// SYSTEM_MEMORY_LIST_COMMAND
const MEMORY_EMPTY_WORKING_SETS: i32 = 2;
const MEMORY_FLUSH_MODIFIED_LIST: i32 = 3;
const MEMORY_PURGE_STANDBY_LIST: i32 = 4;
const MEMORY_PURGE_LOW_PRIORITY_STANDBY_LIST: i32 = 5;

const STATUS_INVALID_INFO_CLASS: i32 = 0xC000_0003_u32 as i32;
const STATUS_NOT_SUPPORTED: i32 = 0xC000_00BB_u32 as i32;

const FSCTL_DISCARD_VOLUME_CACHE: u32 = 0x0009_0294;
const FSCTL_RESET_WRITE_ORDER: u32 = 0x0009_03E0;
const GENERIC_READ_WRITE: u32 = 0xC000_0000;

/// MEMORY_COMBINE_INFORMATION_EX (Structs.MemoryCombineInformationEx).
#[repr(C)]
struct MemoryCombineInformationEx {
    handle: HANDLE,
    pages_combined: usize,
    flags: u32,
}

/// SYSTEM_FILECACHE_INFORMATION (Structs.SystemFileCacheInformation64 / 32, Pack = 1): every field is pointer sized.
#[repr(C)]
#[derive(Default)]
struct SystemFileCacheInformation {
    current_size: isize,
    peak_size: isize,
    page_fault_count: isize,
    minimum_working_set: isize,
    maximum_working_set: isize,
    current_size_including_transition_in_pages: isize,
    peak_size_including_transition_in_pages: isize,
    transition_re_purpose_count: isize,
    flags: isize,
}

// The app flushes with -1 in the 64-bit layout and int.MaxValue in the 32-bit one
#[cfg(target_pointer_width = "64")]
const FILE_CACHE_FLUSH: isize = -1;
#[cfg(target_pointer_width = "32")]
const FILE_CACHE_FLUSH: isize = i32::MAX as isize;

/// The message of a Win32 error code, as `Win32Exception.Message` gives it on .NET Framework: the system text without
/// its trailing dots and spaces, or "Unknown error (0x…)".
pub fn win32_message(code: i32) -> String {
    // .NET grows its buffer up to 64 KB characters before it gives up
    let mut buffer = vec![0u16; 65 * 1024];
    // SAFETY: FormatMessageW writes at most `buffer.len()` characters into the buffer; no inserts are read
    let length = unsafe {
        FormatMessageW(
            FORMAT_MESSAGE_IGNORE_INSERTS
                | FORMAT_MESSAGE_FROM_SYSTEM
                | FORMAT_MESSAGE_ARGUMENT_ARRAY,
            ptr::null(),
            code as u32,
            0,
            buffer.as_mut_ptr(),
            buffer.len() as u32,
            ptr::null(),
        )
    };
    if length == 0 {
        return format!("Unknown error (0x{code:x})");
    }
    let text = String::from_utf16_lossy(&buffer[..length as usize]);
    text.trim_end_matches(|c: char| c <= ' ' || c == '.')
        .to_owned()
}

fn last_error() -> i32 {
    // SAFETY: reads the calling thread's last error
    unsafe { GetLastError() as i32 }
}

/// The Win32 error code and message of an NTSTATUS (CreateNtStatusException): a status with no Win32 equivalent
/// (0 or ERROR_MR_MID_NOT_FOUND) reports the raw status instead of a misleading message.
pub fn nt_status_error(status: i32) -> (i32, String) {
    // SAFETY: a pure conversion of the status code
    let error = unsafe { RtlNtStatusToDosError(status) } as i32;
    if error == 0 || error == 317 {
        return (error, format!("NTSTATUS 0x{:08X}", status as u32));
    }
    (error, win32_message(error))
}

/// ThrowIfNtStatusFailed: success and informational codes are non-negative.
fn check_nt_status(status: i32) -> Result<(), String> {
    if status >= 0 {
        Ok(())
    } else {
        Err(nt_status_error(status).1)
    }
}

/// The information class is not supported (e.g. combined page list with VBS/HVCI enabled) (IsNtStatusNotSupported).
fn is_nt_status_not_supported(status: i32) -> bool {
    status == STATUS_NOT_SUPPORTED || status == STATUS_INVALID_INFO_CLASS
}

/// ErrorAdminPrivilegeRequired, in English (the app shows it in its language).
fn admin_privilege_required(privilege: &str) -> String {
    format!("This operation requires administrator privileges ({privilege})")
}

/// Enables a privilege in the process token (SetIncreasePrivilege): Ok(false) when it is unknown or not held (not
/// elevated); Err when the token cannot be opened, as `WindowsIdentity.GetCurrent` throws.
pub fn set_increase_privilege(privilege: &str) -> Result<bool, String> {
    let mut token: HANDLE = ptr::null_mut();
    // SAFETY: opens the token of this process into `token`
    if unsafe {
        OpenProcessToken(
            GetCurrentProcess(),
            TOKEN_QUERY | TOKEN_ADJUST_PRIVILEGES,
            &mut token,
        )
    } == 0
    {
        return Err(win32_message(last_error()));
    }
    let mut state = TOKEN_PRIVILEGES {
        PrivilegeCount: 1,
        Privileges: [LUID_AND_ATTRIBUTES {
            Luid: LUID::default(),
            Attributes: SE_PRIVILEGE_ENABLED,
        }],
    };
    let name = wide(privilege);
    // SAFETY: `name` is zero-terminated and the LUID is writable
    let enabled = if unsafe {
        LookupPrivilegeValueW(ptr::null(), name.as_ptr(), &mut state.Privileges[0].Luid)
    } == 0
    {
        false
    } else {
        // It returns TRUE even when the privilege is not held, reporting ERROR_NOT_ALL_ASSIGNED: read the last error at once
        // SAFETY: `token` was opened with TOKEN_ADJUST_PRIVILEGES and `state` holds one privilege; no previous state is asked
        let adjusted =
            unsafe { AdjustTokenPrivileges(token, 0, &state, 0, ptr::null_mut(), ptr::null_mut()) };
        let error = last_error();
        adjusted != 0 && error != ERROR_NOT_ALL_ASSIGNED as i32
    };
    // SAFETY: closes the token opened above
    unsafe { CloseHandle(token) };
    Ok(enabled)
}

/// The privilege check every area does first.
pub fn require_privilege(privilege: &str) -> Result<(), String> {
    if set_increase_privilege(privilege)? {
        Ok(())
    } else {
        Err(admin_privilege_required(privilege))
    }
}

/// NtSetSystemInformation(SystemMemoryListInformation) with a SYSTEM_MEMORY_LIST_COMMAND (an int, as the app pins it).
fn memory_list_command(command: i32) -> i32 {
    // SAFETY: passes a pointer to a 4-byte command, the size given
    unsafe {
        NtSetSystemInformation(
            SYSTEM_MEMORY_LIST_INFORMATION,
            ptr::from_ref(&command).cast(),
            mem::size_of::<i32>() as u32,
        )
    }
}

/// OptimizeCombinedPageList. Not supported (VBS/HVCI) is not an error.
pub fn optimize_combined_page_list() -> Result<(), String> {
    require_privilege(SE_PROFILE_SINGLE_PROCESS)?;
    let information = MemoryCombineInformationEx {
        handle: ptr::null_mut(),
        pages_combined: 0,
        flags: 0,
    };
    // SAFETY: passes the struct and its size; the call only reads it
    let status = unsafe {
        NtSetSystemInformation(
            SYSTEM_COMBINE_PHYSICAL_MEMORY_INFORMATION,
            ptr::from_ref(&information).cast(),
            mem::size_of::<MemoryCombineInformationEx>() as u32,
        )
    };
    if is_nt_status_not_supported(status) {
        return Ok(());
    }
    check_nt_status(status)
}

/// OptimizeModifiedFileCache: flushes every fixed volume (no privilege check, as in the app). Failures to reset the write
/// order or discard the cache are ignored per volume (the app only logs them); flush failures are joined with " | ".
pub fn optimize_modified_file_cache() -> Result<(), String> {
    let mut errors = String::new();
    // SAFETY: no arguments
    let drives = unsafe { GetLogicalDrives() };
    for letter in 0..26u8 {
        if drives & (1 << letter) == 0 {
            continue;
        }
        let name = format!("{}:\\", (b'A' + letter) as char);
        // SAFETY: the root path is zero-terminated
        if unsafe { GetDriveTypeW(wide(&name).as_ptr()) } != DRIVE_FIXED {
            continue;
        }
        let path = wide(&format!(r"\\.\{}:", (b'A' + letter) as char));
        // SAFETY: the path is zero-terminated; no security attributes or template
        let handle = unsafe {
            CreateFileW(
                path.as_ptr(),
                GENERIC_READ_WRITE,
                FILE_SHARE_READ | FILE_SHARE_WRITE,
                ptr::null(),
                OPEN_EXISTING,
                FILE_ATTRIBUTE_NORMAL | FILE_FLAG_NO_BUFFERING,
                ptr::null_mut(),
            )
        };
        if handle.is_null() || handle == INVALID_HANDLE_VALUE {
            continue;
        }
        for code in [FSCTL_RESET_WRITE_ORDER, FSCTL_DISCARD_VOLUME_CACHE] {
            let mut returned = 0u32;
            // SAFETY: a control code without buffers on the open volume handle
            unsafe {
                DeviceIoControl(
                    handle,
                    code,
                    ptr::null(),
                    0,
                    ptr::null_mut(),
                    0,
                    &mut returned,
                    ptr::null_mut(),
                )
            };
        }
        // SAFETY: flushes the open volume handle
        if unsafe { FlushFileBuffers(handle) } == 0 {
            let error = last_error();
            if !errors.is_empty() {
                errors.push_str(" | ");
            }
            errors.push_str(&format!("{name}: {}", win32_message(error)));
        }
        // SAFETY: closes the handle opened above
        unsafe { CloseHandle(handle) };
    }
    if errors.is_empty() {
        Ok(())
    } else {
        Err(errors)
    }
}

/// OptimizeModifiedPageList: writes the modified pages to disk.
pub fn optimize_modified_page_list() -> Result<(), String> {
    require_privilege(SE_PROFILE_SINGLE_PROCESS)?;
    check_nt_status(memory_list_command(MEMORY_FLUSH_MODIFIED_LIST))
}

/// OptimizeRegistryCache (no privilege check, as in the app).
pub fn optimize_registry_cache() -> Result<(), String> {
    // SAFETY: this class takes no buffer
    check_nt_status(unsafe {
        NtSetSystemInformation(SYSTEM_REGISTRY_RECONCILIATION_INFORMATION, ptr::null(), 0)
    })
}

/// OptimizeStandbyList: the whole list, or only its lowest priority.
pub fn optimize_standby_list(low_priority: bool) -> Result<(), String> {
    require_privilege(SE_PROFILE_SINGLE_PROCESS)?;
    check_nt_status(memory_list_command(if low_priority {
        MEMORY_PURGE_LOW_PRIORITY_STANDBY_LIST
    } else {
        MEMORY_PURGE_STANDBY_LIST
    }))
}

/// OptimizeSystemFileCache: SystemFileCacheInformation, and SetSystemFileCacheSize(-1, -1) only when that fails.
pub fn optimize_system_file_cache() -> Result<(), String> {
    require_privilege(SE_INCREASE_QUOTA)?;
    let information = SystemFileCacheInformation {
        minimum_working_set: FILE_CACHE_FLUSH,
        maximum_working_set: FILE_CACHE_FLUSH,
        ..Default::default()
    };
    // SAFETY: passes the struct and its size; the call only reads it
    let status = unsafe {
        NtSetSystemInformation(
            SYSTEM_FILE_CACHE_INFORMATION,
            ptr::from_ref(&information).cast(),
            mem::size_of::<SystemFileCacheInformation>() as u32,
        )
    };
    // The primary path already flushed the cache: do not flush it twice
    if status >= 0 {
        return Ok(());
    }
    // SAFETY: (SIZE_T)-1 for both sizes flushes the system file cache
    if unsafe { SetSystemFileCacheSize(usize::MAX, usize::MAX, 0) } == 0 {
        return Err(win32_message(last_error()));
    }
    Ok(())
}

/// The system-wide working set trim of a manual run without an exclusion list (the `else` branch of OptimizeWorkingSet).
pub fn empty_working_sets() -> Result<(), String> {
    require_privilege(SE_PROFILE_SINGLE_PROCESS)?;
    check_nt_status(memory_list_command(MEMORY_EMPTY_WORKING_SETS))
}

/// The access a handle needs to trim a process (GetTrimProcessAccess; PROCESS_QUERY_LIMITED_INFORMATION exists since Vista).
pub fn trim_process_access() -> u32 {
    PROCESS_SET_QUOTA | PROCESS_QUERY_LIMITED_INFORMATION
}

/// Whether an opened process is the one in the snapshot (same start time), so a reused process ID is not trimmed
/// (IsSameProcess). A snapshot start time of 0 is unknown: nothing to compare.
pub fn is_same_process(snapshot_create_time: i64, actual_create_time: Option<i64>) -> bool {
    snapshot_create_time == 0 || actual_create_time == Some(snapshot_create_time)
}

/// Empties the working set of one process if it is still the one in the snapshot (TrimProcess, without RecordTrim: the
/// caller records the trim when this returns Ok(true)). Ok(false): its ID was reused. Err: (Win32 error, message) when it
/// could not be opened or trimmed (see ERROR_ACCESS_DENIED and ERROR_INVALID_PARAMETER).
pub fn trim_process(process: &ProcessEntry, access: u32) -> Result<bool, (i32, String)> {
    // Process.Handle asks PROCESS_ALL_ACCESS, which fails on protected processes: ask only what EmptyWorkingSet needs
    // SAFETY: opens a handle that is closed below
    let handle = unsafe { OpenProcess(access, 0, process.id as u32) };
    if handle.is_null() {
        let error = last_error();
        return Err((error, win32_message(error)));
    }
    let mut times = [FILETIME::default(); 4];
    let [creation, exit, kernel, user] = &mut times;
    // SAFETY: the handle has query access and the four FILETIMEs are writable
    let actual = (unsafe { GetProcessTimes(handle, creation, exit, kernel, user) } != 0)
        .then_some(((creation.dwHighDateTime as i64) << 32) | creation.dwLowDateTime as i64);
    let result = if !is_same_process(process.create_time, actual) {
        Ok(false)
    // SAFETY: the handle has PROCESS_SET_QUOTA
    } else if unsafe { EmptyWorkingSet(handle) } == 0 {
        let error = last_error();
        Err((error, win32_message(error)))
    } else {
        Ok(true)
    };
    // SAFETY: closes the handle opened above
    unsafe { CloseHandle(handle) };
    result
}

/// The steps of a run for the selected areas, in the order they run (GetOptimizationSteps): modified page list, standby list
/// (low priority only when the full one is not selected), system file cache, modified file cache, combined page list,
/// registry cache, working set. An away-time pass runs the combined page list last (it cannot be interrupted).
pub fn optimization_steps(selected: u32, reason: Reason) -> Vec<u32> {
    let mut steps = Vec::new();
    if selected & areas::MODIFIED_PAGE_LIST != 0 {
        steps.push(areas::MODIFIED_PAGE_LIST);
    }
    if selected & (areas::STANDBY_LIST | areas::STANDBY_LIST_LOW_PRIORITY) != 0 {
        steps.push(if selected & areas::STANDBY_LIST == 0 {
            areas::STANDBY_LIST_LOW_PRIORITY
        } else {
            areas::STANDBY_LIST
        });
    }
    for area in [
        areas::SYSTEM_FILE_CACHE,
        areas::MODIFIED_FILE_CACHE,
        areas::COMBINED_PAGE_LIST,
        areas::REGISTRY_CACHE,
        areas::WORKING_SET,
    ] {
        if selected & area != 0 {
            steps.push(area);
        }
    }
    if reason == Reason::Away
        && let Some(index) = steps.iter().position(|&s| s == areas::COMBINED_PAGE_LIST)
    {
        let step = steps.remove(index);
        steps.push(step);
    }
    steps
}

/// The translation key of a step's name (OptimizationStep.Name), e.g. "StandbyListLowPriority".
pub fn step_text_key(area: u32) -> &'static str {
    match area {
        areas::COMBINED_PAGE_LIST => "CombinedPageList",
        areas::MODIFIED_FILE_CACHE => "ModifiedFileCache",
        areas::MODIFIED_PAGE_LIST => "ModifiedPageList",
        areas::REGISTRY_CACHE => "RegistryCache",
        areas::STANDBY_LIST => "StandbyList",
        areas::STANDBY_LIST_LOW_PRIORITY => "StandbyListLowPriority",
        areas::SYSTEM_FILE_CACHE => "SystemFileCache",
        areas::WORKING_SET => "WorkingSet",
        _ => "",
    }
}

/// Runs one step (OptimizationStep.Optimize) except the working set, which needs the process policy: None for it.
pub fn optimize_area(area: u32) -> Option<Result<(), String>> {
    Some(match area {
        areas::COMBINED_PAGE_LIST => optimize_combined_page_list(),
        areas::MODIFIED_FILE_CACHE => optimize_modified_file_cache(),
        areas::MODIFIED_PAGE_LIST => optimize_modified_page_list(),
        areas::REGISTRY_CACHE => optimize_registry_cache(),
        areas::STANDBY_LIST => optimize_standby_list(false),
        areas::STANDBY_LIST_LOW_PRIORITY => optimize_standby_list(true),
        areas::SYSTEM_FILE_CACHE => optimize_system_file_cache(),
        _ => return None,
    })
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn struct_sizes_match_the_app() {
        // Marshal.SizeOf on x64: MemoryCombineInformationEx 24, SystemFileCacheInformation64 72, TokenPrivileges 16
        assert_eq!(mem::size_of::<MemoryCombineInformationEx>(), 24);
        assert_eq!(mem::size_of::<SystemFileCacheInformation>(), 72);
        assert_eq!(mem::size_of::<TOKEN_PRIVILEGES>(), 16);
    }

    #[test]
    fn steps_keep_the_run_order() {
        let order = [
            areas::MODIFIED_PAGE_LIST,
            areas::STANDBY_LIST,
            areas::SYSTEM_FILE_CACHE,
            areas::MODIFIED_FILE_CACHE,
            areas::COMBINED_PAGE_LIST,
            areas::REGISTRY_CACHE,
            areas::WORKING_SET,
        ];
        assert_eq!(optimization_steps(areas::ALL, Reason::Manual), order);
        assert_eq!(optimization_steps(areas::NONE, Reason::Manual), []);
        // An automatic run keeps the same steps
        let some = areas::WORKING_SET | areas::STANDBY_LIST;
        assert_eq!(
            optimization_steps(some, Reason::Schedule),
            optimization_steps(some, Reason::Manual)
        );
        assert_eq!(
            optimization_steps(
                areas::WORKING_SET | areas::STANDBY_LIST_LOW_PRIORITY | areas::MODIFIED_PAGE_LIST,
                Reason::Manual
            ),
            [
                areas::MODIFIED_PAGE_LIST,
                areas::STANDBY_LIST_LOW_PRIORITY,
                areas::WORKING_SET
            ]
        );
        assert_eq!(
            optimization_steps(areas::STANDBY_LIST_LOW_PRIORITY, Reason::Manual),
            [areas::STANDBY_LIST_LOW_PRIORITY]
        );
        assert_eq!(
            step_text_key(areas::STANDBY_LIST_LOW_PRIORITY),
            "StandbyListLowPriority"
        );
    }

    #[test]
    fn away_runs_the_combined_page_list_last() {
        let away =
            areas::STANDBY_LIST_LOW_PRIORITY | areas::WORKING_SET | areas::COMBINED_PAGE_LIST;
        assert_eq!(
            optimization_steps(away, Reason::Away),
            [
                areas::STANDBY_LIST_LOW_PRIORITY,
                areas::WORKING_SET,
                areas::COMBINED_PAGE_LIST
            ]
        );
        assert_eq!(
            optimization_steps(away, Reason::LowMemory),
            [
                areas::STANDBY_LIST_LOW_PRIORITY,
                areas::COMBINED_PAGE_LIST,
                areas::WORKING_SET
            ]
        );
    }

    #[test]
    fn nt_status_errors() {
        // STATUS_ACCESS_DENIED maps to ERROR_ACCESS_DENIED, STATUS_PRIVILEGE_NOT_HELD to ERROR_PRIVILEGE_NOT_HELD
        assert_eq!(
            nt_status_error(0xC000_0022_u32 as i32).0,
            ERROR_ACCESS_DENIED
        );
        assert_eq!(nt_status_error(0xC000_0061_u32 as i32).0, 1314);
        // A status with no Win32 equivalent reports the raw status
        assert!(
            nt_status_error(0xC0FF_EE01_u32 as i32)
                .1
                .contains("0xC0FFEE01")
        );
        assert!(check_nt_status(0).is_ok() && check_nt_status(0x103).is_ok());
        assert!(is_nt_status_not_supported(STATUS_NOT_SUPPORTED));
        assert!(!is_nt_status_not_supported(0xC000_0022_u32 as i32));
    }

    #[test]
    fn same_process_compares_the_start_time() {
        assert!(is_same_process(0, None));
        assert!(is_same_process(0, Some(5)));
        assert!(is_same_process(5, Some(5)));
        assert!(!is_same_process(5, Some(6)));
        assert!(!is_same_process(5, None));
    }

    #[test]
    fn privileges_fail_cleanly_when_not_held() {
        // An unknown name fails the lookup; without elevation the optimizations stop at the privilege check
        assert_eq!(set_increase_privilege("SeNoSuchPrivilege"), Ok(false));
        if set_increase_privilege(SE_PROFILE_SINGLE_PROCESS) == Ok(false) {
            assert_eq!(
                optimize_standby_list(true),
                Err(
                    "This operation requires administrator privileges (SeProfileSingleProcessPrivilege)"
                        .to_owned()
                )
            );
        }
    }

    #[test]
    fn trimming_a_missing_process_reports_invalid_parameter() {
        let process = ProcessEntry {
            id: -4,
            parent_id: 0,
            name: String::new(),
            session_id: 0,
            create_time: 0,
            cpu_time: 0,
            working_set: 0,
            private_working_set: -1,
        };
        assert_eq!(
            trim_process(&process, trim_process_access()).map_err(|e| e.0),
            Err(ERROR_INVALID_PARAMETER)
        );
    }
}
