//! The memory state and the Windows version (ComputerService.Memory, TryGetMemoryListSizes, GetCompressedMemorySize,
//! CreateMemorySize, OperatingSystem, GetOperatingSystemVersion).

use crate::optimizer::{SE_PROFILE_SINGLE_PROCESS, set_increase_privilege};
use crate::types::{Memory, MemoryStats, ProcessEntry};
use std::{mem, sync::OnceLock};
use windows_sys::{
    Wdk::System::{SystemInformation::NtQuerySystemInformation, SystemServices::RtlGetVersion},
    Win32::System::SystemInformation::{
        GetSystemInfo, GetVersionExW, GlobalMemoryStatusEx, MEMORYSTATUSEX, OSVERSIONINFOEXW,
        OSVERSIONINFOW, SYSTEM_INFO,
    },
};

/// SystemMemoryListInformation (Constants.Windows.SystemInformationClass).
pub(crate) const SYSTEM_MEMORY_LIST_INFORMATION: i32 = 80;

// "Memory Compression" is the name reported by Process.ProcessName (Windows 10+), "MemCompression" is kept as a fallback
const MEMORY_COMPRESSION_PROCESS_NAMES: [&str; 2] = ["Memory Compression", "MemCompression"];

/// The Windows facts the engine uses (OperatingSystem). This build runs on Windows 10 and 11 only, so every
/// `Has*` and `IsWindows{XP,Vista,7,8,81}OrGreater` check of the app is always true and left out.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct OperatingSystem {
    pub build: i32,
    pub is_windows11_or_greater: bool,
}

/// The Windows version, read once (ComputerService.OperatingSystem).
pub fn operating_system() -> OperatingSystem {
    static OS: OnceLock<OperatingSystem> = OnceLock::new();
    *OS.get_or_init(|| {
        let (major, _, build) = operating_system_version();
        OperatingSystem {
            build: build.max(0),
            is_windows11_or_greater: major > 10 || (major == 10 && build >= 22000),
        }
    })
}

/// The real version (major, minor, build) from RtlGetVersion, not affected by the manifest compatibility shims; falls back to
/// GetVersionExW, as Environment.OSVersion does (GetOperatingSystemVersion).
pub fn operating_system_version() -> (i32, i32, i32) {
    let mut info = OSVERSIONINFOEXW {
        dwOSVersionInfoSize: mem::size_of::<OSVERSIONINFOEXW>() as u32,
        ..Default::default()
    };
    // SAFETY: `info` is a writable RTL_OSVERSIONINFOEXW with its size set, which RtlGetVersion takes in place of the base struct
    let status =
        unsafe { RtlGetVersion(&mut info as *mut OSVERSIONINFOEXW as *mut OSVERSIONINFOW) };
    if status < 0 || info.dwMajorVersion as i32 <= 0 {
        info = OSVERSIONINFOEXW {
            dwOSVersionInfoSize: mem::size_of::<OSVERSIONINFOEXW>() as u32,
            ..Default::default()
        };
        // SAFETY: as above; on failure the struct stays zeroed (version 0.0.0)
        unsafe { GetVersionExW(&mut info as *mut OSVERSIONINFOEXW as *mut OSVERSIONINFOW) };
    }
    (
        info.dwMajorVersion as i32,
        info.dwMinorVersion as i32,
        (info.dwBuildNumber as i32).max(0),
    )
}

/// The memory page size (Environment.SystemPageSize).
pub(crate) fn page_size() -> i64 {
    let mut info = SYSTEM_INFO::default();
    // SAFETY: GetSystemInfo only fills the struct it is given
    unsafe { GetSystemInfo(&mut info) };
    info.dwPageSize as i64
}

/// Reads the memory state, keeping what ComputerService keeps between reads: whether the memory lists can be read
/// (once the privilege or the query fails they are not tried again) and the low priority part of the standby list.
#[derive(Debug, Default)]
pub struct MemoryReader {
    // 0 = unknown, 1 = available, -1 = unavailable (privilege not held or not supported)
    list_state: i8,
    low_priority_standby_bytes: i64,
}

impl MemoryReader {
    /// The memory state (ComputerService.Memory). `processes` is a process snapshot: the compressed memory is the
    /// working set of the "Memory Compression" process. The lists stay 0 when they cannot be read (not elevated).
    pub fn read(&mut self, processes: &[ProcessEntry]) -> Memory {
        let mut status = MEMORYSTATUSEX {
            dwLength: mem::size_of::<MEMORYSTATUSEX>() as u32,
            ..Default::default()
        };
        // SAFETY: `status` is a writable MEMORYSTATUSEX with dwLength set; on failure it stays zeroed, as in the app
        unsafe { GlobalMemoryStatusEx(&mut status) };

        let mut memory = Memory {
            physical: MemoryStats::new(
                status.ullAvailPhys as i64,
                status.ullTotalPhys as i64,
                Some(status.dwMemoryLoad as i32),
            ),
            virtual_memory: MemoryStats::new(
                status.ullAvailPageFile as i64,
                status.ullTotalPageFile as i64,
                None,
            ),
            ..Memory::default()
        };
        if let Some((standby, modified)) = self.try_get_memory_list_sizes() {
            memory.modified_list_bytes = modified;
            memory.standby_list_bytes = standby;
        }
        memory.compressed_bytes = compressed_memory_size(processes);
        memory
    }

    /// The lowest priority part of the standby list from the last read (what the low priority purge discards first).
    pub fn low_priority_standby_bytes(&self) -> i64 {
        self.low_priority_standby_bytes
    }

    /// (standby list, modified list) in bytes from NtQuerySystemInformation(SystemMemoryListInformation); needs
    /// SeProfileSingleProcessPrivilege (TryGetMemoryListSizes).
    fn try_get_memory_list_sizes(&mut self) -> Option<(i64, i64)> {
        if self.list_state < 0 {
            return None;
        }
        // The privilege is process-wide and stays enabled, so it is requested only once
        if self.list_state == 0 {
            if set_increase_privilege(SE_PROFILE_SINGLE_PROCESS) != Ok(true) {
                self.list_state = -1;
                return None;
            }
            self.list_state = 1;
        }

        // SYSTEM_MEMORY_LIST_INFORMATION (all fields are ULONG_PTR):
        // [0] ZeroPageCount, [1] FreePageCount, [2] ModifiedPageCount, [3] ModifiedNoWritePageCount, [4] BadPageCount,
        // [5..12] PageCountByPriority (standby pages per priority), [13..20] RepurposedPagesByPriority, [21] ModifiedPageCountPageFile
        let mut buffer = [0usize; 22];
        let mut return_length = 0u32;
        // SAFETY: the buffer is writable for the length passed
        let status = unsafe {
            NtQuerySystemInformation(
                SYSTEM_MEMORY_LIST_INFORMATION,
                buffer.as_mut_ptr().cast(),
                mem::size_of_val(&buffer) as u32,
                &mut return_length,
            )
        };
        if status < 0 {
            self.list_state = -1;
            return None;
        }

        let mut page_size = page_size();
        if page_size <= 0 {
            page_size = 4096;
        }
        let modified = buffer[2] as i64 * page_size;
        let standby = buffer[5..=12]
            .iter()
            .map(|&pages| pages as i64 * page_size)
            .sum();
        self.low_priority_standby_bytes = buffer[5] as i64 * page_size;
        Some((standby, modified))
    }
}

/// The working set of the "Memory Compression" process, from a process snapshot; 0 when it is not there (GetCompressedMemorySize).
pub fn compressed_memory_size(processes: &[ProcessEntry]) -> i64 {
    for name in MEMORY_COMPRESSION_PROCESS_NAMES {
        let mut found = false;
        let mut size = 0i64;
        for process in processes
            .iter()
            .filter(|p| p.name.eq_ignore_ascii_case(name))
        {
            found = true;
            size += process.working_set;
        }
        if found {
            return size;
        }
    }
    0
}

/// A size as a percentage of the physical memory, capped at 100 (CreateMemorySize: `MemorySize.Percentage`).
pub fn memory_size_percentage(bytes: i64, total_physical: i64) -> i32 {
    if bytes > 0 && total_physical > 0 {
        (bytes as f64 * 100.0 / total_physical as f64).min(100.0) as i32
    } else {
        0
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn process(id: i32, name: &str, working_set: i64) -> ProcessEntry {
        ProcessEntry {
            id,
            parent_id: 0,
            name: name.to_owned(),
            session_id: 0,
            create_time: 0,
            cpu_time: 0,
            working_set,
            private_working_set: -1,
        }
    }

    #[test]
    fn struct_sizes_match_the_app() {
        // Marshal.SizeOf of MemoryStatusEx and OsVersionInfoEx
        assert_eq!(mem::size_of::<MEMORYSTATUSEX>(), 64);
        assert_eq!(mem::size_of::<OSVERSIONINFOEXW>(), 284);
    }

    #[test]
    fn compressed_memory_is_the_memory_compression_working_set() {
        let processes = [
            process(4, "System", 100),
            process(60, "memory compression", 512),
            process(61, "MemCompression", 7),
        ];
        // The first name found wins, matched without case
        assert_eq!(compressed_memory_size(&processes), 512);
        assert_eq!(compressed_memory_size(&processes[2..]), 7);
        assert_eq!(compressed_memory_size(&processes[..1]), 0);
    }

    #[test]
    fn percentage_of_the_physical_memory() {
        assert_eq!(memory_size_percentage(25, 100), 25);
        assert_eq!(memory_size_percentage(1, 3), 33);
        assert_eq!(memory_size_percentage(300, 100), 100);
        assert_eq!(memory_size_percentage(0, 100), 0);
        assert_eq!(memory_size_percentage(10, 0), 0);
    }

    #[test]
    fn reads_this_machine_without_admin() {
        assert!(operating_system().build >= 10240);
        let memory = MemoryReader::default().read(&[]);
        assert!(memory.physical.total_bytes > 0);
        assert!(memory.virtual_memory.total_bytes > 0);
        assert_eq!(memory.compressed_bytes, 0);
    }
}
