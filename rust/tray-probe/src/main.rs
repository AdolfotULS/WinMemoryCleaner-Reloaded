//! Phase 0 prototype: the smallest RamSweep tray process (icon, memory use in the tooltip every 5 s, a menu with Exit),
//! to measure how much memory a Rust tray needs next to the ~71 MB of the WPF app hidden in the tray.
#![windows_subsystem = "windows"]

use std::{mem, ptr};
use windows_sys::Win32::{
    Foundation::{HWND, LPARAM, LRESULT, WPARAM},
    System::{LibraryLoader::GetModuleHandleW, SystemInformation::{GlobalMemoryStatusEx, MEMORYSTATUSEX}},
    UI::{Shell::*, WindowsAndMessaging::*},
};

const WM_TRAY: u32 = WM_APP + 1;
const TIMER_ID: usize = 1;
const EXIT_ID: usize = 1;

fn wide(s: &str) -> Vec<u16> {
    s.encode_utf16().chain(Some(0)).collect()
}

/// Tooltip text, cut to the 127 characters `szTip` holds (plus the terminating zero).
fn tip(load: u32) -> [u16; 128] {
    let mut out = [0u16; 128];
    for (slot, c) in out.iter_mut().zip(format!("RamSweep: {load}%").encode_utf16().take(127)) {
        *slot = c;
    }
    out
}

fn memory_load() -> u32 {
    // SAFETY: GlobalMemoryStatusEx only writes into the struct, whose size field is set as the API requires.
    unsafe {
        let mut status: MEMORYSTATUSEX = mem::zeroed();
        status.dwLength = mem::size_of::<MEMORYSTATUSEX>() as u32;
        if GlobalMemoryStatusEx(&mut status) == 0 { 0 } else { status.dwMemoryLoad }
    }
}

fn icon_data(hwnd: HWND) -> NOTIFYICONDATAW {
    // SAFETY: NOTIFYICONDATAW is plain data and all-zero is its documented empty state.
    let mut data: NOTIFYICONDATAW = unsafe { mem::zeroed() };
    data.cbSize = mem::size_of::<NOTIFYICONDATAW>() as u32;
    data.hWnd = hwnd;
    data.uID = 1;
    data
}

fn update(hwnd: HWND, message: NOTIFY_ICON_MESSAGE) {
    let mut data = icon_data(hwnd);
    data.uFlags = NIF_ICON | NIF_TIP | NIF_MESSAGE;
    data.uCallbackMessage = WM_TRAY;
    data.szTip = tip(memory_load());
    // SAFETY: a null instance with IDI_APPLICATION loads a shared system icon; `data` lives for the call.
    unsafe {
        data.hIcon = LoadIconW(ptr::null_mut(), IDI_APPLICATION);
        Shell_NotifyIconW(message, &data);
    }
}

unsafe extern "system" fn window_proc(hwnd: HWND, msg: u32, wparam: WPARAM, lparam: LPARAM) -> LRESULT {
    // SAFETY: every call below gets the window handle Windows passed in and pointers that outlive the call.
    unsafe {
        match msg {
            WM_TIMER => update(hwnd, NIM_MODIFY),
            WM_TRAY if lparam as u32 == WM_RBUTTONUP => {
                let menu = CreatePopupMenu();
                AppendMenuW(menu, MF_STRING, EXIT_ID, wide("Exit").as_ptr());
                let mut cursor = mem::zeroed();
                GetCursorPos(&mut cursor);
                // Without this the menu does not close when the user clicks elsewhere
                SetForegroundWindow(hwnd);
                let chosen = TrackPopupMenu(menu, TPM_RETURNCMD | TPM_RIGHTBUTTON, cursor.x, cursor.y, 0, hwnd, ptr::null());
                DestroyMenu(menu);
                if chosen as usize == EXIT_ID {
                    DestroyWindow(hwnd);
                }
            }
            WM_DESTROY => {
                Shell_NotifyIconW(NIM_DELETE, &icon_data(hwnd));
                PostQuitMessage(0);
            }
            _ => return DefWindowProcW(hwnd, msg, wparam, lparam),
        }
        0
    }
}

fn main() {
    let class = wide("RamSweepTrayProbe");
    // SAFETY: standard Win32 window setup and message loop; the class name buffer outlives the window.
    unsafe {
        let instance = GetModuleHandleW(ptr::null());
        let mut wc: WNDCLASSW = mem::zeroed();
        wc.lpfnWndProc = Some(window_proc);
        wc.hInstance = instance;
        wc.lpszClassName = class.as_ptr();
        RegisterClassW(&wc);

        // Message-only window: receives the tray callbacks without showing anything
        let hwnd = CreateWindowExW(0, class.as_ptr(), class.as_ptr(), 0, 0, 0, 0, 0, HWND_MESSAGE, ptr::null_mut(), instance, ptr::null());
        update(hwnd, NIM_ADD);
        SetTimer(hwnd, TIMER_ID, 5000, None);

        let mut msg: MSG = mem::zeroed();
        while GetMessageW(&mut msg, ptr::null_mut(), 0, 0) > 0 {
            DispatchMessageW(&msg);
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn tip_is_zero_terminated_and_readable() {
        let t = tip(42);
        let end = t.iter().position(|&c| c == 0).unwrap();
        assert_eq!(String::from_utf16(&t[..end]).unwrap(), "RamSweep: 42%");
    }
}
