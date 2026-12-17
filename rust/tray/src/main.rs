//! RamSweep notification-area process: the tray icon with the memory usage, its menu, and the app window on demand.
//! The window is the app (RamSweep.exe next to this one) started with /Window: it lives only while it is open,
//! so what stays in memory is this small process.
#![windows_subsystem = "windows"]

mod icon;
mod settings;
mod text;

use settings::Settings;
use std::{
    cell::RefCell,
    mem, ptr,
    sync::atomic::{AtomicU32, Ordering},
};
use text::Texts;
use windows_sys::Win32::{
    Foundation::{
        CloseHandle, ERROR_ALREADY_EXISTS, GetLastError, HANDLE, HWND, LPARAM, LRESULT,
        WAIT_TIMEOUT, WPARAM,
    },
    System::{
        Com::{COINIT_APARTMENTTHREADED, COINIT_DISABLE_OLE1DDE, CoInitializeEx},
        SystemInformation::{GlobalMemoryStatusEx, MEMORYSTATUSEX},
        Threading::{CreateMutexW, GetProcessId, WaitForSingleObject},
    },
    UI::{HiDpi::*, Input::KeyboardAndMouse::IsWindowEnabled, Shell::*, WindowsAndMessaging::*},
};

const WM_TRAY: u32 = WM_APP + 1;
const REFRESH_TIMER: usize = 1;
const OPTIMIZE_TIMER: usize = 2;
const MENU_OPTIMIZE: usize = 1;
const MENU_PAUSE: usize = 2;
const MENU_RESUME: usize = 3;
const MENU_EXIT: usize = 4;

/// Sent by Explorer when it restarts: the icon has to be added again.
static TASKBAR_CREATED: AtomicU32 = AtomicU32::new(0);

struct State {
    app: Vec<u16>,
    app_icon: HICON,
    /// The memory usage icon shown now (destroyed when replaced).
    icon: HICON,
    texts: Texts,
    window_process: HANDLE,
    optimize_process: HANDLE,
}

thread_local! {
    static STATE: RefCell<Option<State>> = const { RefCell::new(None) };
}

/// Runs `f` on the state. Calls such as ShellExecuteExW or Shell_NotifyIconW can dispatch messages, and so call this again
/// while the state is in use: that nested call is skipped (None) instead of failing.
fn with<R>(f: impl FnOnce(&mut State) -> R) -> Option<R> {
    STATE.with(|state| state.try_borrow_mut().ok()?.as_mut().map(f))
}

pub(crate) fn wide(text: &str) -> Vec<u16> {
    text.encode_utf16().chain(Some(0)).collect()
}

/// The physical memory in use (as Windows reports it) and the commit charge, in percent (Memory, MemoryStats).
fn memory() -> (u32, u32) {
    // SAFETY: GlobalMemoryStatusEx only writes into the struct, whose size field is set as the API requires.
    let status = unsafe {
        let mut status: MEMORYSTATUSEX = mem::zeroed();
        status.dwLength = mem::size_of::<MEMORYSTATUSEX>() as u32;
        if GlobalMemoryStatusEx(&mut status) == 0 {
            return (0, 0);
        }
        status
    };
    let used = status.ullTotalPageFile.abs_diff(status.ullAvailPageFile);
    let virtual_memory = if used > 0 && status.ullTotalPageFile > 0 {
        (used as f64 * 100.0 / status.ullTotalPageFile as f64) as u32
    } else {
        0
    };
    (status.dwMemoryLoad, virtual_memory)
}

fn is_running(process: HANDLE) -> bool {
    // SAFETY: a zero wait only reads the state of a handle this process owns.
    !process.is_null() && unsafe { WaitForSingleObject(process, 0) } == WAIT_TIMEOUT
}

fn close(handle: HANDLE) {
    if !handle.is_null() {
        // SAFETY: the handle is owned here and not used afterwards.
        unsafe { CloseHandle(handle) };
    }
}

/// Starts the app with the arguments; returns its process handle (null if it could not start).
fn run_app(app: &[u16], arguments: &str) -> HANDLE {
    let arguments = wide(arguments);
    // SAFETY: the strings outlive the call; ShellExecuteExW fills hProcess because of SEE_MASK_NOCLOSEPROCESS.
    unsafe {
        let mut info: SHELLEXECUTEINFOW = mem::zeroed();
        info.cbSize = mem::size_of::<SHELLEXECUTEINFOW>() as u32;
        info.fMask = SEE_MASK_NOCLOSEPROCESS;
        info.lpFile = app.as_ptr();
        info.lpParameters = arguments.as_ptr();
        info.nShow = SW_SHOWNORMAL;
        if ShellExecuteExW(&mut info) == 0 {
            ptr::null_mut()
        } else {
            info.hProcess
        }
    }
}

/// The visible top-level window of the window process, if it is open.
fn main_window(process: HANDLE) -> Option<HWND> {
    if !is_running(process) {
        return None;
    }
    struct Search {
        process_id: u32,
        found: HWND,
    }
    unsafe extern "system" fn visit(window: HWND, search: LPARAM) -> i32 {
        // SAFETY: `search` is the Search passed to EnumWindows below, alive for the whole enumeration.
        unsafe {
            let search = &mut *(search as *mut Search);
            let mut process_id = 0;
            GetWindowThreadProcessId(window, &mut process_id);
            if process_id == search.process_id
                && IsWindowVisible(window) != 0
                && GetWindow(window, GW_OWNER).is_null()
            {
                search.found = window;
                return 0;
            }
        }
        1
    }
    // SAFETY: the process handle is open; the callback only reads windows and writes the Search on this stack.
    let mut search = Search {
        process_id: unsafe { GetProcessId(process) },
        found: ptr::null_mut(),
    };
    unsafe { EnumWindows(Some(visit), (&raw mut search) as LPARAM) };
    (!search.found.is_null()).then_some(search.found)
}

/// Like a click on the app's own tray icon: hides (closes) the window when it is shown, shows it otherwise.
fn toggle_window() {
    with(|state| {
        if let Some(window) = main_window(state.window_process) {
            // A disabled window has a dialog open: it is brought to the front (below), never closed under the dialog.
            // SAFETY: posting to a window of the app; it closes and its process ends.
            if unsafe { IsIconic(window) == 0 && IsWindowEnabled(window) != 0 } {
                unsafe { PostMessageW(window, WM_CLOSE, 0, 0) };
                return;
            }
        }
        // A running window process is told by the new one to show itself (the app's single instance), so keep the first handle
        let started = run_app(&state.app, "/Window");
        if is_running(state.window_process) {
            close(started);
        } else {
            close(mem::replace(&mut state.window_process, started));
        }
    });
}

/// Runs an optimization (the app with /Silent, as the tray menu did) and shows the optimizing state until it ends.
fn optimize(hwnd: HWND) {
    let started = with(|state| {
        if is_running(state.optimize_process) {
            return false;
        }
        let process = run_app(&state.app, "/Silent");
        close(mem::replace(&mut state.optimize_process, process));
        !process.is_null()
    });
    if started == Some(true) {
        refresh(hwnd, NIM_MODIFY);
        // SAFETY: a timer on this thread's window.
        unsafe { SetTimer(hwnd, OPTIMIZE_TIMER, 500, None) };
    }
}

fn icon_data(hwnd: HWND) -> NOTIFYICONDATAW {
    // SAFETY: NOTIFYICONDATAW is plain data and all-zero is its empty state.
    let mut data: NOTIFYICONDATAW = unsafe { mem::zeroed() };
    data.cbSize = mem::size_of::<NOTIFYICONDATAW>() as u32;
    data.hWnd = hwnd;
    data.uID = 1;
    data
}

/// Tooltip text, cut to the 127 characters `szTip` holds (plus the terminating zero), never in the middle of a surrogate pair.
fn tip(text: &str) -> [u16; 128] {
    let mut tip = [0u16; 128];
    for (slot, c) in tip.iter_mut().zip(text.encode_utf16().take(127)) {
        *slot = c;
    }
    if (0xD800..0xDC00).contains(&tip[126]) {
        tip[126] = 0;
    }
    tip
}

/// Updates (or adds) the tray icon and tooltip from the current memory use and settings, which the window may have changed.
fn refresh(hwnd: HWND, message: NOTIFY_ICON_MESSAGE) {
    let settings = Settings::load();
    let (physical, virtual_memory) = memory();
    let paused_until = settings::paused_until();

    with(|state| {
        if state.texts.language != settings.language {
            state.texts = Texts::load(&settings.language);
        }
        let optimizing = is_running(state.optimize_process);
        let drawn = if settings.show_memory_usage {
            let (background, text) = icon::colors(
                &settings,
                physical,
                optimizing,
                settings::taskbar_is_light(),
            );
            icon::memory_icon(physical, background, text)
        } else {
            ptr::null_mut()
        };

        let mut data = icon_data(hwnd);
        data.uFlags = NIF_ICON | NIF_TIP | NIF_MESSAGE;
        data.uCallbackMessage = WM_TRAY;
        data.hIcon = if drawn.is_null() {
            state.app_icon
        } else {
            drawn
        };
        data.szTip = tip(&state.texts.tooltip(
            physical,
            settings.show_virtual_memory.then_some(virtual_memory),
            optimizing,
            paused_until,
        ));

        // SAFETY: `data` lives for the calls; the previous drawn icon is destroyed only after the shell has the new one.
        unsafe {
            // shortcut: a failed modify means the shell lost the icon, so it is added again
            if Shell_NotifyIconW(message, &data) == 0 && message == NIM_MODIFY {
                Shell_NotifyIconW(NIM_ADD, &data);
            }
            let previous = mem::replace(&mut state.icon, drawn);
            if !previous.is_null() {
                DestroyIcon(previous);
            }
        }
    });
}

fn show_menu(hwnd: HWND) {
    let Some((labels, optimizing)) = with(|state| {
        let get = |key| state.texts.get(key);
        (
            [
                get("Optimize"),
                get("PauseForOneHour"),
                get("ResumeAutoOptimization"),
                get("Exit"),
            ],
            is_running(state.optimize_process),
        )
    }) else {
        return;
    };
    let paused = settings::paused_until().is_some();

    // SAFETY: the menu is created, shown and destroyed here; the labels outlive AppendMenuW, which copies them.
    let chosen = unsafe {
        let menu = CreatePopupMenu();
        let add = |id: usize, label: &str, flags: u32| {
            AppendMenuW(menu, MF_STRING | flags, id, wide(label).as_ptr())
        };
        add(
            MENU_OPTIMIZE,
            &labels[0],
            if optimizing { MF_GRAYED } else { 0 },
        );
        // Only the one that applies is shown, as in the app
        if paused {
            add(MENU_RESUME, &labels[2], 0);
        } else {
            add(MENU_PAUSE, &labels[1], 0);
        }
        AppendMenuW(menu, MF_SEPARATOR, 0, ptr::null());
        add(MENU_EXIT, &labels[3], 0);

        let mut cursor = mem::zeroed();
        GetCursorPos(&mut cursor);
        // Without this the menu does not close when the user clicks elsewhere
        SetForegroundWindow(hwnd);
        let chosen = TrackPopupMenu(
            menu,
            TPM_RETURNCMD | TPM_RIGHTBUTTON,
            cursor.x,
            cursor.y,
            0,
            hwnd,
            ptr::null(),
        );
        PostMessageW(hwnd, WM_NULL, 0, 0);
        DestroyMenu(menu);
        chosen as usize
    };

    match chosen {
        MENU_OPTIMIZE => optimize(hwnd),
        // The app applies the pause (registry and the signal its window listens to); the tooltip shows it at the next refresh
        MENU_PAUSE => {
            with(|state| close(run_app(&state.app, "/Pause")));
        }
        MENU_RESUME => {
            with(|state| close(run_app(&state.app, "/Resume")));
        }
        // SAFETY: destroying this thread's own window ends the message loop (WM_DESTROY).
        MENU_EXIT => unsafe {
            DestroyWindow(hwnd);
        },
        _ => {}
    }
}

unsafe extern "system" fn window_proc(
    hwnd: HWND,
    message: u32,
    wparam: WPARAM,
    lparam: LPARAM,
) -> LRESULT {
    match message {
        WM_TIMER if wparam == OPTIMIZE_TIMER => {
            if with(|state| is_running(state.optimize_process)) == Some(false) {
                // SAFETY: the timer belongs to this window.
                unsafe { KillTimer(hwnd, OPTIMIZE_TIMER) };
                with(|state| close(mem::replace(&mut state.optimize_process, ptr::null_mut())));
                refresh(hwnd, NIM_MODIFY);
            }
        }
        WM_TIMER => refresh(hwnd, NIM_MODIFY),
        WM_TRAY => match lparam as u32 {
            WM_LBUTTONUP => toggle_window(),
            WM_MBUTTONUP if Settings::load().optimize_on_middle_click => optimize(hwnd),
            WM_RBUTTONUP => show_menu(hwnd),
            _ => {}
        },
        WM_DESTROY => {
            // Exit closes the window too, as the app's Exit did
            let window = with(|state| main_window(state.window_process)).flatten();
            // SAFETY: the icon belongs to this window; posting WM_CLOSE to the app window ends its process.
            unsafe {
                if let Some(window) = window {
                    PostMessageW(window, WM_CLOSE, 0, 0);
                }
                Shell_NotifyIconW(NIM_DELETE, &icon_data(hwnd));
                PostQuitMessage(0);
            }
        }
        _ if message == TASKBAR_CREATED.load(Ordering::Relaxed) && message != 0 => {
            refresh(hwnd, NIM_ADD)
        }
        // SAFETY: default handling of every other message.
        _ => return unsafe { DefWindowProcW(hwnd, message, wparam, lparam) },
    }
    0
}

fn main() {
    let app = std::env::current_exe()
        .ok()
        .and_then(|path| Some(path.parent()?.join("RamSweep.exe")))
        .unwrap_or_else(|| "RamSweep.exe".into());
    let app: Vec<u16> = app
        .as_os_str()
        .to_string_lossy()
        .encode_utf16()
        .chain(Some(0))
        .collect();

    // SAFETY: standard Win32 setup and message loop on this thread; every buffer passed outlives its call.
    unsafe {
        // One tray: starting it again opens the window, as starting the app again did
        let _mutex = CreateMutexW(ptr::null(), 0, wide(r"Local\RamSweep.Tray").as_ptr());
        if GetLastError() == ERROR_ALREADY_EXISTS {
            close(run_app(&app, "/Window"));
            return;
        }

        // ShellExecuteExW may use COM, which it expects initialized on the calling thread
        CoInitializeEx(
            ptr::null(),
            (COINIT_APARTMENTTHREADED | COINIT_DISABLE_OLE1DDE) as u32,
        );

        // The icon is drawn at the system small icon size, as the app (system DPI aware)
        SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_SYSTEM_AWARE);
        icon::start();

        let mut app_icon = ptr::null_mut();
        ExtractIconExW(app.as_ptr(), 0, ptr::null_mut(), &mut app_icon, 1);
        if app_icon.is_null() {
            app_icon = LoadIconW(ptr::null_mut(), IDI_APPLICATION);
        }
        let language = Settings::load().language;
        STATE.set(Some(State {
            app,
            app_icon,
            icon: ptr::null_mut(),
            texts: Texts::load(&language),
            window_process: ptr::null_mut(),
            optimize_process: ptr::null_mut(),
        }));

        let class = wide("RamSweepTray");
        let mut window_class: WNDCLASSW = mem::zeroed();
        window_class.lpfnWndProc = Some(window_proc);
        window_class.lpszClassName = class.as_ptr();
        RegisterClassW(&window_class);

        // A hidden top-level window (not message-only): only those get the TaskbarCreated broadcast
        let hwnd = CreateWindowExW(
            0,
            class.as_ptr(),
            class.as_ptr(),
            0,
            0,
            0,
            0,
            0,
            ptr::null_mut(),
            ptr::null_mut(),
            ptr::null_mut(),
            ptr::null(),
        );
        let taskbar_created = RegisterWindowMessageW(wide("TaskbarCreated").as_ptr());
        TASKBAR_CREATED.store(taskbar_created, Ordering::Relaxed);
        // Elevated: let Explorer's broadcast through the UIPI filter
        ChangeWindowMessageFilterEx(hwnd, taskbar_created, MSGFLT_ALLOW, ptr::null_mut());

        refresh(hwnd, NIM_ADD);
        SetTimer(hwnd, REFRESH_TIMER, 5000, None);

        let mut message: MSG = mem::zeroed();
        while GetMessageW(&mut message, ptr::null_mut(), 0, 0) > 0 {
            DispatchMessageW(&message);
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn tip_is_cut_and_zero_terminated() {
        let tip = tip(&"x".repeat(200));
        assert_eq!(tip[126], u16::from(b'x'));
        assert_eq!(tip[127], 0);
        // A character outside the BMP that would be cut in half is left out
        let tip = super::tip(&format!("{}😀", "x".repeat(126)));
        assert_eq!(tip[126], 0);
    }

    #[test]
    fn nested_state_use_is_skipped() {
        STATE.set(Some(State {
            app: wide("RamSweep.exe"),
            app_icon: ptr::null_mut(),
            icon: ptr::null_mut(),
            texts: Texts::load("en"),
            window_process: ptr::null_mut(),
            optimize_process: ptr::null_mut(),
        }));
        assert_eq!(with(|_| with(|_| 1)), Some(None));
    }

    #[test]
    fn memory_is_a_percentage() {
        let (physical, virtual_memory) = memory();
        assert!((1..=100).contains(&physical));
        assert!(virtual_memory <= 100);
    }
}
