//! The system status: memory compression, commit charge, page file, kernel pools and the SysMain service
//! (SystemStatus.cs: SysMainState, StatusLine, SystemStatus, SystemStatusEvaluator, SystemStatusReader).

use crate::memory::page_size;
use crate::types::ProcessEntry;
use crate::wide;
use std::{mem, ptr};
use windows_sys::{
    Wdk::System::SystemInformation::NtQuerySystemInformation,
    Win32::System::{
        ProcessStatus::{GetPerformanceInfo, PERFORMANCE_INFORMATION},
        Services::{
            CloseServiceHandle, OpenSCManagerW, OpenServiceW, QUERY_SERVICE_CONFIGW,
            QueryServiceConfigW, QueryServiceStatus, SC_MANAGER_CONNECT, SERVICE_DISABLED,
            SERVICE_QUERY_CONFIG, SERVICE_QUERY_STATUS, SERVICE_RUNNING, SERVICE_STATUS,
        },
    },
};

/// A commit charge above this share of the limit is a warning: allocations start to fail near the limit.
pub const COMMIT_WARNING_PERCENT: i32 = 85;
/// The first Windows 10 build: it has memory compression, so a missing one is worth a warning.
pub const WINDOWS10_BUILD: i32 = 10240;

const SYSTEM_PAGE_FILE_INFORMATION: i32 = 18;
const STATUS_INFO_LENGTH_MISMATCH: i32 = 0xC000_0004_u32 as i32;
const SYS_MAIN_SERVICE_NAMES: [&str; 2] = ["SysMain", "SuperFetch"];

/// What the SysMain (Superfetch) service is doing.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub enum SysMainState {
    /// It could not be read (or the service does not exist).
    #[default]
    Unknown,
    Running,
    Stopped,
    /// Turned off (start type disabled).
    Disabled,
}

/// A line of the system status: a label, its value and, when something is wrong, why.
#[derive(Clone, Debug, PartialEq, Eq)]
pub struct StatusLine {
    pub label: String,
    pub value: String,
    pub warning: Option<String>,
    /// The warning is serious (shown with the danger color instead of the warning one).
    pub is_critical: bool,
}

impl StatusLine {
    pub fn has_warning(&self) -> bool {
        self.warning.is_some()
    }
}

/// A reading of the system-wide memory state. Sizes in bytes, -1 when unknown.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct SystemStatus {
    /// None when the system has none (before Windows 10) or it is unknown.
    pub compression_enabled: Option<bool>,
    pub compressed_bytes: i64,
    pub commit_used_bytes: i64,
    /// Physical memory plus page files.
    pub commit_limit_bytes: i64,
    pub non_paged_pool_bytes: i64,
    pub paged_pool_bytes: i64,
    /// 0 when there is none.
    pub page_file_bytes: i64,
    pub page_file_used_bytes: i64,
    pub sys_main: SysMainState,
}

impl Default for SystemStatus {
    fn default() -> Self {
        Self {
            compression_enabled: None,
            compressed_bytes: 0,
            commit_used_bytes: -1,
            commit_limit_bytes: -1,
            non_paged_pool_bytes: -1,
            paged_pool_bytes: -1,
            page_file_bytes: -1,
            page_file_used_bytes: -1,
            sys_main: SysMainState::Unknown,
        }
    }
}

impl SystemStatus {
    /// The commit charge as a percentage of the limit; -1 when unknown.
    pub fn commit_percent(&self) -> i32 {
        get_percent(self.commit_used_bytes, self.commit_limit_bytes)
    }
}

/// `part` as a percentage of `whole` (0 to 100, rounded half to even as Math.Round); -1 when either is unknown.
pub fn get_percent(part: i64, whole: i64) -> i32 {
    if part < 0 || whole <= 0 {
        return -1;
    }
    (part as f64 * 100.0 / whole as f64)
        .round_ties_even()
        .min(100.0) as i32
}

pub fn is_commit_high(percent: i32) -> bool {
    percent > COMMIT_WARNING_PERCENT
}

/// A missing memory compression is a warning on Windows 10 and later, which have it on by default.
pub fn is_compression_missing(compression_enabled: Option<bool>, os_build: i32) -> bool {
    compression_enabled == Some(false) && os_build >= WINDOWS10_BUILD
}

/// The texts of the status lines, capitalized as the app shows them.
#[derive(Clone, Copy, Debug)]
pub struct StatusTexts<'a> {
    pub commit_charge: &'a str,
    pub disabled: &'a str,
    pub enabled: &'a str,
    pub kernel_pools: &'a str,
    pub memory_compression: &'a str,
    pub page_file: &'a str,
    pub running: &'a str,
    pub stopped: &'a str,
    pub warning_commit_high: &'a str,
    pub warning_compression_off: &'a str,
    pub warning_no_page_file: &'a str,
}

/// The English texts (English.json, capitalized).
pub const ENGLISH: StatusTexts<'static> = StatusTexts {
    commit_charge: "Commit charge",
    disabled: "Disabled",
    enabled: "Enabled",
    kernel_pools: "Kernel pools (paged / non-paged)",
    memory_compression: "Memory compression",
    page_file: "Page file",
    running: "Running",
    stopped: "Stopped",
    warning_commit_high: "The commit charge is above 85%: apps may fail to allocate memory",
    warning_compression_off: "Memory compression is off: Windows 10 and later use it to keep more data in RAM",
    warning_no_page_file: "No page file: apps may crash when memory runs out",
};

/// The status lines (SystemStatusEvaluator.CreateLines). `format_size` formats a size in the app culture
/// (ReclaimableEstimate.FormatSize, e.g. "1.5 GB").
pub fn create_lines(
    status: &SystemStatus,
    os_build: i32,
    text: &StatusTexts,
    format_size: impl Fn(i64) -> String,
) -> Vec<StatusLine> {
    let line = |label: &str, value: String, warning: Option<&str>, is_critical: bool| StatusLine {
        label: label.to_owned(),
        value,
        warning: warning.map(str::to_owned),
        is_critical,
    };
    let none = "-".to_owned();
    let mut lines = Vec::new();

    // Memory compression
    if let Some(enabled) = status.compression_enabled {
        let value = if enabled {
            format!(
                "{} ({})",
                text.enabled,
                format_size(status.compressed_bytes)
            )
        } else {
            text.disabled.to_owned()
        };
        let warning = is_compression_missing(status.compression_enabled, os_build)
            .then_some(text.warning_compression_off);
        lines.push(line(text.memory_compression, value, warning, false));
    }

    // Commit charge
    let percent = status.commit_percent();
    let value = if percent < 0 {
        none.clone()
    } else {
        format!(
            "{} / {} ({percent}%)",
            format_size(status.commit_used_bytes),
            format_size(status.commit_limit_bytes)
        )
    };
    let high = is_commit_high(percent);
    lines.push(line(
        text.commit_charge,
        value,
        high.then_some(text.warning_commit_high),
        high,
    ));

    // Page file
    lines.push(match status.page_file_bytes {
        ..0 => line(text.page_file, none.clone(), None, false),
        0 => line(
            text.page_file,
            text.disabled.to_owned(),
            Some(text.warning_no_page_file),
            false,
        ),
        _ => line(
            text.page_file,
            format!(
                "{} / {}",
                format_size(status.page_file_used_bytes.max(0)),
                format_size(status.page_file_bytes)
            ),
            None,
            false,
        ),
    });

    // Kernel pools
    let value = if status.paged_pool_bytes < 0 || status.non_paged_pool_bytes < 0 {
        none.clone()
    } else {
        format!(
            "{} / {}",
            format_size(status.paged_pool_bytes),
            format_size(status.non_paged_pool_bytes)
        )
    };
    lines.push(line(text.kernel_pools, value, None, false));

    // SysMain
    let sys_main = match status.sys_main {
        SysMainState::Running => text.running.to_owned(),
        SysMainState::Stopped => text.stopped.to_owned(),
        SysMainState::Disabled => text.disabled.to_owned(),
        SysMainState::Unknown => none,
    };
    lines.push(line("SysMain", sys_main, None, false));
    lines
}

/// Reads the status (SystemStatusReader.Read; on a background thread: the service query can take a moment). Every part
/// fails safe: what cannot be read stays unknown. `processes` is a process snapshot (tells whether compression runs).
pub fn read(os_build: i32, processes: &[ProcessEntry], compressed_bytes: i64) -> SystemStatus {
    let mut status = SystemStatus {
        compressed_bytes,
        ..SystemStatus::default()
    };
    if os_build >= WINDOWS10_BUILD {
        status.compression_enabled = Some(is_compression_running(processes));
    }
    read_performance_info(&mut status);
    read_page_files(&mut status);
    status.sys_main = read_sys_main();
    status
}

/// The Memory Compression process exists while compression is on.
pub fn is_compression_running(processes: &[ProcessEntry]) -> bool {
    processes.iter().any(|p| {
        p.name.eq_ignore_ascii_case("Memory Compression")
            || p.name.eq_ignore_ascii_case("MemCompression")
    })
}

fn read_performance_info(status: &mut SystemStatus) {
    let size = mem::size_of::<PERFORMANCE_INFORMATION>() as u32;
    let mut information = PERFORMANCE_INFORMATION {
        cb: size,
        ..Default::default()
    };
    // SAFETY: the struct is writable for the size passed
    if unsafe { GetPerformanceInfo(&mut information, size) } == 0 {
        return;
    }
    let page = information.PageSize as i64;
    if page <= 0 {
        return;
    }
    status.commit_used_bytes = (information.CommitTotal as i64).wrapping_mul(page);
    status.commit_limit_bytes = (information.CommitLimit as i64).wrapping_mul(page);
    status.paged_pool_bytes = (information.KernelPaged as i64).wrapping_mul(page);
    status.non_paged_pool_bytes = (information.KernelNonpaged as i64).wrapping_mul(page);
}

// SYSTEM_PAGEFILE_INFORMATION: a chain of { ULONG NextEntryOffset; ULONG TotalSize; ULONG TotalInUse; ULONG PeakUsage; UNICODE_STRING Name } (sizes in pages)
fn read_page_files(status: &mut SystemStatus) {
    let mut size: usize = 4096;
    while size <= 1024 * 1024 {
        // u64 elements keep the buffer aligned for the pointers in the entries
        let mut buffer = vec![0u64; size.div_ceil(8)];
        let mut return_length = 0u32;
        // SAFETY: the buffer is writable for at least `size` bytes
        let code = unsafe {
            NtQuerySystemInformation(
                SYSTEM_PAGE_FILE_INFORMATION,
                buffer.as_mut_ptr().cast(),
                size as u32,
                &mut return_length,
            )
        };
        if code == STATUS_INFO_LENGTH_MISMATCH {
            size = (size * 2).max((1024 * 1024).min(return_length as usize + 1024));
            continue;
        }
        if code < 0 {
            return;
        }

        let bytes: Vec<u8> = buffer.iter().flat_map(|v| v.to_ne_bytes()).collect();
        let read = |offset: usize| {
            u32::from_ne_bytes(bytes[offset..offset + 4].try_into().unwrap_or_default())
        };
        let page_size = page_size();
        let mut total = 0i64;
        let mut used = 0i64;
        // No page file: the call succeeds without returning an entry
        if return_length >= 16 {
            let mut offset = 0usize;
            // As the app, the walk is bounded by the buffer size, not by the returned length
            while offset + 16 <= size {
                let next = read(offset);
                total += read(offset + 4) as i64 * page_size;
                used += read(offset + 8) as i64 * page_size;
                if next == 0 {
                    break;
                }
                offset += next as usize;
            }
        }
        status.page_file_bytes = total;
        status.page_file_used_bytes = used;
        return;
    }
}

/// ServiceController(name).Status and .StartType, trying "SysMain" then "SuperFetch" (service names only: the app's
/// ServiceController also accepts a display name).
fn read_sys_main() -> SysMainState {
    // SAFETY: connects to the local service manager; the handle is closed below
    let manager = unsafe { OpenSCManagerW(ptr::null(), ptr::null(), SC_MANAGER_CONNECT) };
    if manager.is_null() {
        return SysMainState::Unknown;
    }
    let mut state = SysMainState::Unknown;
    for name in SYS_MAIN_SERVICE_NAMES {
        let name = wide(name);
        // SAFETY: the name is zero-terminated; the handle is closed below
        let service = unsafe {
            OpenServiceW(
                manager,
                name.as_ptr(),
                SERVICE_QUERY_STATUS | SERVICE_QUERY_CONFIG,
            )
        };
        if service.is_null() {
            continue;
        }
        if let Some(found) = read_service(service) {
            state = found;
        }
        // SAFETY: closes the service handle opened above
        unsafe { CloseServiceHandle(service) };
        if state != SysMainState::Unknown {
            break;
        }
    }
    // SAFETY: closes the manager handle opened above
    unsafe { CloseServiceHandle(manager) };
    state
}

fn read_service(service: *mut core::ffi::c_void) -> Option<SysMainState> {
    let mut current = SERVICE_STATUS::default();
    // SAFETY: the handle has SERVICE_QUERY_STATUS and the struct is writable
    if unsafe { QueryServiceStatus(service, &mut current) } == 0 {
        return None;
    }
    let mut needed = 0u32;
    // SAFETY: asks the size only (no buffer)
    unsafe { QueryServiceConfigW(service, ptr::null_mut(), 0, &mut needed) };
    let mut buffer = vec![0u64; (needed as usize).div_ceil(8).max(1)];
    let config = buffer.as_mut_ptr().cast::<QUERY_SERVICE_CONFIGW>();
    // SAFETY: the buffer is aligned and holds `needed` bytes
    if needed == 0 || unsafe { QueryServiceConfigW(service, config, needed, &mut needed) } == 0 {
        return None;
    }
    // SAFETY: filled by the call above
    if unsafe { (*config).dwStartType } == SERVICE_DISABLED {
        return Some(SysMainState::Disabled);
    }
    Some(if current.dwCurrentState == SERVICE_RUNNING {
        SysMainState::Running
    } else {
        SysMainState::Stopped
    })
}

#[cfg(test)]
mod tests {
    use super::*;

    const MB: i64 = 1024 * 1024;

    fn status(commit_percent: i64, page_file: i64, compression: Option<bool>) -> SystemStatus {
        SystemStatus {
            compression_enabled: compression,
            compressed_bytes: 512 * MB,
            commit_used_bytes: commit_percent * 100 * MB,
            commit_limit_bytes: 10000 * MB,
            page_file_bytes: page_file,
            page_file_used_bytes: 100 * MB,
            paged_pool_bytes: 300 * MB,
            non_paged_pool_bytes: 200 * MB,
            sys_main: SysMainState::Running,
        }
    }

    fn healthy() -> SystemStatus {
        status(50, 4096 * MB, Some(true))
    }

    fn lines(status: &SystemStatus, build: i32) -> Vec<StatusLine> {
        create_lines(status, build, &ENGLISH, |bytes| {
            format!("{} MB", bytes / MB)
        })
    }

    fn line(lines: &[StatusLine], label: &str) -> StatusLine {
        lines.iter().find(|l| l.label == label).unwrap().clone()
    }

    #[test]
    fn commit_warns_above_85_percent() {
        for (percent, expected) in [
            (85, false),
            (86, true),
            (100, true),
            (40, false),
            (-1, false),
        ] {
            assert_eq!(is_commit_high(percent), expected, "{percent}");
        }
    }

    #[test]
    fn compression_missing_only_warns_on_windows_10_and_later() {
        assert!(is_compression_missing(Some(false), 19045));
        assert!(!is_compression_missing(Some(false), 9600));
        assert!(!is_compression_missing(Some(true), 19045));
        assert!(!is_compression_missing(None, 19045));
    }

    #[test]
    fn percent_clamps_and_handles_unknown_values() {
        for (part, whole, expected) in [
            (50, 100, 50),
            (0, 100, 0),
            (150, 100, 100),
            (-1, 100, -1),
            (10, 0, -1),
        ] {
            assert_eq!(get_percent(part, whole), expected);
        }
        // Math.Round rounds half to even
        assert_eq!(get_percent(1, 200), 0);
        assert_eq!(get_percent(3, 200), 2);
    }

    #[test]
    fn healthy_system_has_no_warnings() {
        let lines = lines(&healthy(), 22631);
        assert_eq!(lines.len(), 5);
        assert!(!lines.iter().any(StatusLine::has_warning));
    }

    #[test]
    fn high_commit_is_a_critical_warning() {
        let line = line(
            &lines(&status(90, 4096 * MB, Some(true)), 22631),
            ENGLISH.commit_charge,
        );
        assert!(line.has_warning() && line.is_critical);
        assert!(line.value.contains("90%"));
    }

    #[test]
    fn no_page_file_warns() {
        let line = line(&lines(&status(50, 0, Some(true)), 22631), ENGLISH.page_file);
        assert_eq!(line.warning.as_deref(), Some(ENGLISH.warning_no_page_file));
        assert!(!line.is_critical);
    }

    #[test]
    fn compression_off_warns_on_windows_10_but_not_before() {
        let off = status(50, 4096 * MB, Some(false));
        assert!(line(&lines(&off, 19045), ENGLISH.memory_compression).has_warning());
        assert!(!line(&lines(&off, 9600), ENGLISH.memory_compression).has_warning());
        let none = lines(&status(50, 4096 * MB, None), 9600);
        assert!(!none.iter().any(|l| l.label == ENGLISH.memory_compression));
    }

    #[test]
    fn unknown_values_show_a_dash_and_no_warning() {
        let lines = lines(&SystemStatus::default(), 22631);
        assert!(!lines.iter().any(StatusLine::has_warning));
        assert_eq!(line(&lines, ENGLISH.commit_charge).value, "-");
        assert_eq!(line(&lines, "SysMain").value, "-");
    }

    #[test]
    fn compression_runs_with_the_memory_compression_process() {
        let process = |id, name: &str| ProcessEntry {
            id,
            parent_id: 0,
            name: name.to_owned(),
            session_id: 0,
            create_time: 0,
            cpu_time: 0,
            working_set: 0,
            private_working_set: -1,
        };
        assert!(is_compression_running(&[
            process(4, "System"),
            process(60, "Memory Compression")
        ]));
        assert!(!is_compression_running(&[process(4, "System")]));
    }

    #[test]
    fn reads_this_machine_and_never_fails() {
        let status = read(22631, &[], 0);
        assert!(status.commit_limit_bytes > 0 && status.commit_used_bytes > 0);
        assert!((0..=100).contains(&status.commit_percent()));
        assert!(status.paged_pool_bytes + status.non_paged_pool_bytes > 0);
        assert!(status.page_file_bytes >= -1);
        assert_eq!(mem::size_of::<PERFORMANCE_INFORMATION>(), 104);
    }
}
