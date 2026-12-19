//! RamSweep notification-area process: the tray icon with the memory usage, its menu, and the app window on demand.
//! The window is the app (RamSweep.exe next to this one) started with /Window: it lives only while it is open,
//! so what stays in memory is this small process.
#![windows_subsystem = "windows"]

mod auto;
mod eventlog;
mod icon;
mod pipe;
mod text;
mod update;
mod visibility;

use ramsweep_engine::{
    efficiency, pause, quiet,
    settings::{self, Settings},
    types::Reason,
};
use std::{
    cell::RefCell,
    mem, ptr,
    sync::atomic::{AtomicBool, AtomicU32, Ordering},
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
    UI::{
        HiDpi::*,
        Input::KeyboardAndMouse::{
            IsWindowEnabled, MOD_NOREPEAT, RegisterHotKey, UnregisterHotKey,
        },
        Shell::*,
        WindowsAndMessaging::*,
    },
};

const WM_TRAY: u32 = WM_APP + 1;
const REFRESH_TIMER: usize = 1;
const HOTKEY: i32 = 1;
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
    /// The hotkey registered now (use, modifiers, key), so it is registered again only when the settings change.
    hotkey: Option<(u32, u32)>,
}

static ICON_SHOWN: AtomicBool = AtomicBool::new(false);

thread_local! {
    static STATE: RefCell<Option<State>> = const { RefCell::new(None) };
}

/// Runs `f` on the state. Calls such as ShellExecuteExW or Shell_NotifyIconW can dispatch messages, and so call this again
/// while the state is in use: that nested call is skipped (None) instead of failing.
fn with<R>(f: impl FnOnce(&mut State) -> R) -> Option<R> {
    STATE.with(|state| state.try_borrow_mut().ok()?.as_mut().map(f))
}

pub(crate) use ramsweep_engine::wide;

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
        open_window(state, "/Window");
    });
}

/// Starts the window process with the arguments. A running one is told by the new one to show itself (the app's single
/// instance), so the first handle is kept.
fn open_window(state: &mut State, arguments: &str) {
    let started = run_app(&state.app, arguments);
    if is_running(state.window_process) {
        close(started);
    } else {
        close(mem::replace(&mut state.window_process, started));
    }
}

/// The command line for the window: /Window and the arguments the tray got after it (such as the version the updater
/// installed, so the window says so), each quoted.
fn window_arguments(arguments: &[String]) -> String {
    let mut line = String::from("/Window");
    for argument in arguments
        .iter()
        .filter(|argument| !argument.eq_ignore_ascii_case("/Window"))
    {
        line += &format!(" \"{}\"", argument.replace('"', ""));
    }
    line
}

/// Runs a manual optimization in the engine; the icon shows it while it runs (WM_OPTIMIZING).
fn optimize() {
    auto::optimize_async(Reason::Manual);
}

/// Registers the optimization hotkey from the settings, or removes it (the app's HotKeyService).
fn register_hotkey(hwnd: HWND) {
    let settings = Settings::load();
    let wanted = virtual_key(settings.optimization_key)
        .filter(|_| settings.use_hotkey && settings.optimization_modifiers != 0)
        .map(|key| (settings.optimization_modifiers, key));
    // Only on a change: unregistering and registering again every few seconds would let another app take it in between
    if with(|state| mem::replace(&mut state.hotkey, wanted) == wanted) != Some(false) {
        return;
    }
    // SAFETY: the hotkey belongs to this thread's window; unregistering one that is not there only fails.
    unsafe {
        UnregisterHotKey(hwnd, HOTKEY);
        if let Some((modifiers, key)) = wanted {
            // WPF ModifierKeys and MOD_* share their values; MOD_NOREPEAT as the app used it
            if RegisterHotKey(hwnd, HOTKEY, modifiers | MOD_NOREPEAT, key) == 0 {
                // Taken by Windows or another app: say so once per change, as the window did
                let message = with(|state| state.texts.get("HotkeyIsInUseByOperatingSystem"))
                    .unwrap_or_default()
                    .replace("{0}", &hotkey_text(modifiers, key));
                eventlog::warning("RegisterHotkey", &message);
                notify(hwnd, "RamSweep", &message);
            }
        }
    }
}

/// The hotkey as the app writes it (Hotkey.ToString): modifier names by name descending, then the WPF key name, in capitals.
fn hotkey_text(modifiers: u32, key: u32) -> String {
    let mut parts: Vec<String> = [(8, "Windows"), (4, "Shift"), (2, "Control"), (1, "Alt")]
        .iter()
        .filter(|(flag, _)| modifiers & flag != 0)
        .map(|(_, name)| (*name).to_owned())
        .collect();
    parts.push(match key {
        0x30..=0x39 => format!("D{}", key - 0x30),
        0x41..=0x5A => char::from_u32(key).map_or_else(String::new, String::from),
        0x60..=0x69 => format!("NumPad{}", key - 0x60),
        0x70..=0x87 => format!("F{}", key - 0x6F),
        _ => key.to_string(),
    });
    parts.join(" + ").to_uppercase()
}

/// The virtual key of a WPF Key value (KeyInterop.VirtualKeyFromKey) for the keys a hotkey can use here.
/// shortcut: letters, digits, F1-F24 and the number pad; other keys leave the hotkey off, add them when asked.
fn virtual_key(key: i32) -> Option<u32> {
    let key = u32::try_from(key).ok()?;
    match key {
        34..=43 => Some(key - 34 + 0x30),  // D0-D9
        44..=69 => Some(key - 44 + 0x41),  // A-Z
        74..=83 => Some(key - 74 + 0x60),  // NumPad0-NumPad9
        90..=113 => Some(key - 90 + 0x70), // F1-F24
        _ => None,
    }
}

/// Shows a notification from the tray icon, unless Windows says not to disturb now (fullscreen, presentation, focus).
fn notify(hwnd: HWND, title: &str, text: &str) {
    // The window in front shows the result itself (it asks the tray for it), as the app skipped the balloon then
    let window_in_front = with(|state| main_window(state.window_process))
        .flatten()
        // SAFETY: no arguments.
        .is_some_and(|window| unsafe { GetForegroundWindow() } == window);
    if window_in_front || !quiet::should_show(quiet::get_state(), false) {
        return;
    }
    let mut data = icon_data(hwnd);
    data.uFlags = NIF_INFO;
    data.dwInfoFlags = NIIF_INFO;
    for (slot, c) in data
        .szInfoTitle
        .iter_mut()
        .zip(title.encode_utf16().take(63))
    {
        *slot = c;
    }
    for (slot, c) in data.szInfo.iter_mut().zip(text.encode_utf16().take(255)) {
        *slot = c;
    }
    // SAFETY: `data` lives for the call.
    unsafe { Shell_NotifyIconW(NIM_MODIFY, &data) };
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
        let optimizing = auto::ENGINE.is_running();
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
            auto::ENGINE.is_running(),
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
        MENU_OPTIMIZE => optimize(),
        // The pause is in the registry; the open window is told so it shows it at once
        MENU_PAUSE => {
            pause::pause(pause::DEFAULT_MINUTES);
            pause::signal_running_instance();
            refresh(hwnd, NIM_MODIFY);
        }
        MENU_RESUME => {
            pause::resume();
            pause::signal_running_instance();
            refresh(hwnd, NIM_MODIFY);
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
        WM_TIMER => {
            refresh(hwnd, NIM_MODIFY);
            // Windows 11 hides a new exe's icon; the app's icon was visible, so the tray's is shown once Windows lists it
            if !ICON_SHOWN.load(Ordering::Relaxed)
                && std::env::current_exe()
                    .is_ok_and(|exe| visibility::show_icon_once(&exe.to_string_lossy()))
            {
                ICON_SHOWN.store(true, Ordering::Relaxed);
            }
            // The window may have changed the hotkey
            register_hotkey(hwnd);
        }
        WM_HOTKEY if wparam == HOTKEY as usize => optimize(),
        auto::WM_OPTIMIZING => refresh(hwnd, NIM_MODIFY),
        // SAFETY: destroying this thread's own window ends the message loop (WM_DESTROY), as the menu's Exit does.
        auto::WM_EXIT => unsafe {
            DestroyWindow(hwnd);
        },
        auto::WM_NOTIFY => {
            let queued = mem::take(
                &mut *auto::NOTIFICATIONS
                    .lock()
                    .unwrap_or_else(std::sync::PoisonError::into_inner),
            );
            for (title, text) in queued {
                notify(hwnd, &title, &text);
            }
        }
        WM_TRAY => match lparam as u32 {
            WM_LBUTTONUP => toggle_window(),
            WM_MBUTTONUP if Settings::load().optimize_on_middle_click => optimize(),
            WM_RBUTTONUP => show_menu(hwnd),
            // A click on a notification (a result, or a new version: the window's updater then asks) opens the window
            NIN_BALLOONUSERCLICK
                if with(|state| main_window(state.window_process))
                    .flatten()
                    .is_none() =>
            {
                toggle_window()
            }
            _ => {}
        },
        // Sign out or shut down: give back what the efficiency mode took, and demote nothing more
        WM_ENDSESSION if wparam != 0 => efficiency::current().restore_all(true),
        WM_DESTROY => {
            efficiency::current().restore_all(true);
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
    // A panic ends the tray: leave the reason in the event log, as the app's unhandled exceptions
    let default_hook = std::panic::take_hook();
    std::panic::set_hook(Box::new(move |info| {
        eventlog::error("Panic", &info.to_string());
        default_hook(info);
    }));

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

        // RamSweep starts: changes made by hand to the chosen preset end here, so the app applies it again (before the tray
        // reads the settings). Only when there are any: it costs a .NET start
        if Settings::load().preset_edited {
            let restore = run_app(&app, "/RestorePreset");
            if !restore.is_null() {
                WaitForSingleObject(restore, 30_000);
            }
            close(restore);
        }

        // The icon is drawn at the system small icon size, as the app (system DPI aware)
        SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_SYSTEM_AWARE);
        icon::start();

        let mut app_icon = ptr::null_mut();
        ExtractIconExW(app.as_ptr(), 0, ptr::null_mut(), &mut app_icon, 1);
        if app_icon.is_null() {
            app_icon = LoadIconW(ptr::null_mut(), IDI_APPLICATION);
        }
        let language = Settings::load().language;
        update::start(app.clone());
        STATE.set(Some(State {
            app,
            app_icon,
            icon: ptr::null_mut(),
            texts: Texts::load(&language),
            window_process: ptr::null_mut(),
            hotkey: None,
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
        register_hotkey(hwnd);
        // Give back what a previous run left demoted (it crashed or was killed)
        efficiency::current().restore_all(false);
        auto::start(hwnd);
        pipe::start();

        // Started by the app (RamSweep.exe without the tray running) or by the updater: open the window it was asked for
        let arguments: Vec<String> = std::env::args().skip(1).collect();
        if arguments
            .iter()
            .any(|argument| argument.eq_ignore_ascii_case("/Window"))
        {
            with(|state| open_window(state, &window_arguments(&arguments)));
        }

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
    fn hotkey_text_is_written_as_the_app_writes_it() {
        assert_eq!(hotkey_text(3, 0x4D), "CONTROL + ALT + M");
        assert_eq!(hotkey_text(13, 0x31), "WINDOWS + SHIFT + ALT + D1");
        assert_eq!(hotkey_text(2, 0x70), "CONTROL + F1");
        assert_eq!(hotkey_text(4, 0x65), "SHIFT + NUMPAD5");
    }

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
            hotkey: None,
        }));
        assert_eq!(with(|_| with(|_| 1)), Some(None));
    }

    #[test]
    fn window_arguments_keep_what_follows_window() {
        let arguments = |list: &[&str]| {
            window_arguments(&list.iter().map(|a| a.to_string()).collect::<Vec<_>>())
        };
        assert_eq!(arguments(&["/Window"]), "/Window");
        assert_eq!(
            arguments(&["/window", "/3.0.46.0"]),
            "/Window \"/3.0.46.0\""
        );
        assert_eq!(arguments(&["/Window", "a\"b"]), "/Window \"ab\"");
    }

    #[test]
    fn hotkey_keys_map_to_virtual_keys() {
        assert_eq!(virtual_key(56), Some(0x4D)); // M
        assert_eq!(virtual_key(34), Some(0x30)); // D0
        assert_eq!(virtual_key(90), Some(0x70)); // F1
        assert_eq!(virtual_key(0), None);
        assert_eq!(virtual_key(-1), None);
    }

    #[test]
    fn memory_is_a_percentage() {
        let (physical, virtual_memory) = memory();
        assert!((1..=100).contains(&physical));
        assert!(virtual_memory <= 100);
    }
}
