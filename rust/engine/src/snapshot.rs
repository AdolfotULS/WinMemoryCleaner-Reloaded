//! Every process (ID, parent, session, start time, CPU time and working set) in one NtQuerySystemInformation call,
//! without opening a handle to any of them (ProcessSnapshot.cs).

use crate::types::ProcessEntry;
use std::{mem, slice};
use windows_sys::Wdk::System::SystemInformation::NtQuerySystemInformation;

const MAX_BUFFER_SIZE: usize = 64 * 1024 * 1024;
const SYSTEM_PROCESS_INFORMATION: i32 = 5;
const STATUS_INFO_LENGTH_MISMATCH: i32 = 0xC000_0004_u32 as i32;

/// SYSTEM_PROCESS_INFORMATION, as far as the working set (Structs.Windows.SystemProcessInformation).
#[repr(C)]
#[derive(Clone, Copy)]
struct SystemProcessInformation {
    next_entry_offset: u32,
    number_of_threads: u32,
    working_set_private_size: i64,
    hard_fault_count: u32,
    number_of_threads_high_watermark: u32,
    cycle_time: u64,
    create_time: i64,
    user_time: i64,
    kernel_time: i64,
    image_name_length: u16,
    image_name_maximum_length: u16,
    image_name_buffer: *const u16,
    base_priority: i32,
    unique_process_id: isize,
    inherited_from_unique_process_id: isize,
    handle_count: u32,
    session_id: u32,
    unique_process_key: usize,
    peak_virtual_size: usize,
    virtual_size: usize,
    page_fault_count: u32,
    peak_working_set_size: usize,
    working_set_size: usize,
}

/// Takes a snapshot of the running processes (ProcessSnapshot.Take). Never fails: an empty list when Windows does not
/// report them. The C# falls back to Process.GetProcesses, which reads the same NtQuerySystemInformation class and
/// fails the same way, so the fallback is left out.
pub fn take() -> Vec<ProcessEntry> {
    query().unwrap_or_default()
}

/// Removes the ".exe" extension, the way Process.ProcessName reports names (ProcessSnapshot.ToProcessName).
pub fn to_process_name(image_name: &str) -> String {
    let cut = image_name.len().wrapping_sub(4);
    if image_name.len() >= 4
        && image_name.is_char_boundary(cut)
        && image_name[cut..].eq_ignore_ascii_case(".exe")
    {
        image_name[..cut].to_string()
    } else {
        image_name.to_string()
    }
}

fn query() -> Option<Vec<ProcessEntry>> {
    let mut size = 512 * 1024;
    while size <= MAX_BUFFER_SIZE {
        // u64 units keep the entries aligned
        let mut buffer = vec![0u64; size / 8];
        let mut return_length = 0u32;
        // SAFETY: the buffer is `size` bytes long and lives for the call.
        let status = unsafe {
            NtQuerySystemInformation(
                SYSTEM_PROCESS_INFORMATION,
                buffer.as_mut_ptr().cast(),
                size as u32,
                &mut return_length,
            )
        };
        if status == STATUS_INFO_LENGTH_MISMATCH {
            // Processes can start between the calls: leave some room
            size = (size * 2).max(MAX_BUFFER_SIZE.min(return_length as usize + 64 * 1024));
            continue;
        }
        if status < 0 {
            return None;
        }
        let length = if return_length > 0 {
            (return_length as usize).min(size)
        } else {
            size
        };
        return Some(parse(&buffer, length));
    }
    None
}

fn parse(buffer: &[u64], length: usize) -> Vec<ProcessEntry> {
    let mut processes = Vec::new();
    let entry_size = mem::size_of::<SystemProcessInformation>();
    let base = buffer.as_ptr().cast::<u8>();
    let mut offset = 0usize;
    while offset + entry_size <= length {
        // SAFETY: the entry lies inside the buffer (checked above); the name points into the same buffer, as Windows
        // writes it, with the length Windows reports.
        let (information, name) = unsafe {
            let information = base
                .add(offset)
                .cast::<SystemProcessInformation>()
                .read_unaligned();
            let name =
                if !information.image_name_buffer.is_null() && information.image_name_length > 0 {
                    String::from_utf16_lossy(slice::from_raw_parts(
                        information.image_name_buffer,
                        information.image_name_length as usize / 2,
                    ))
                } else {
                    String::new()
                };
            (information, name)
        };
        processes.push(ProcessEntry {
            id: information.unique_process_id as i32,
            parent_id: information.inherited_from_unique_process_id as i32,
            name: to_process_name(&name),
            session_id: information.session_id as i32,
            create_time: information.create_time,
            cpu_time: information.user_time.wrapping_add(information.kernel_time),
            working_set: information.working_set_size as i64,
            private_working_set: if information.working_set_private_size > 0 {
                information.working_set_private_size
            } else {
                -1
            },
        });
        if information.next_entry_offset == 0 {
            break;
        }
        offset += information.next_entry_offset as usize;
    }
    processes
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn layout_matches_the_native_struct() {
        let (working_set, process_id) = if cfg!(target_pointer_width = "64") {
            (144, 80)
        } else {
            (104, 68)
        };
        assert_eq!(
            mem::offset_of!(SystemProcessInformation, working_set_size),
            working_set
        );
        assert_eq!(
            mem::offset_of!(SystemProcessInformation, unique_process_id),
            process_id
        );
    }

    #[test]
    fn take_finds_this_process() {
        let id = std::process::id() as i32;
        let processes = take();
        let entry = processes.iter().find(|process| process.id == id).unwrap();
        let mut session = 0u32;
        // SAFETY: only writes the session ID.
        unsafe {
            windows_sys::Win32::System::RemoteDesktop::ProcessIdToSessionId(id as u32, &mut session)
        };
        let exe = std::env::current_exe().unwrap();
        let stem = exe.file_stem().unwrap().to_string_lossy();
        assert!(entry.name.eq_ignore_ascii_case(&stem));
        assert_eq!(entry.session_id, session as i32);
        assert!(entry.working_set > 0);
        assert!(entry.create_time > 0);
        assert!(entry.parent_id > 0);
        // Take_ReportsThePrivateWorkingSetOfThisProcess
        assert!(entry.private_working_set > 0);
        assert!(entry.private_working_set <= entry.working_set);
    }

    #[test]
    fn to_process_name_drops_the_exe_extension() {
        for (image, expected) in [
            ("chrome.exe", "chrome"),
            ("Code.EXE", "Code"),
            ("Memory Compression", "Memory Compression"),
            ("", ""),
        ] {
            assert_eq!(to_process_name(image), expected);
        }
    }
}
