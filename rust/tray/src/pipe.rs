//! The engine's named pipe: the window (RamSweep.exe /Window) sends its optimizations, app trims and dry runs here, so
//! there is one optimization at a time and one trim history (the protocol is in src/Service/EngineClient.cs).

use crate::{auto, text::Texts};
use ramsweep_engine::{
    settings::Settings,
    types::{Reason, areas},
    wide,
};
use std::{ptr, thread, time::Duration};
use windows_sys::Win32::{
    Foundation::{CloseHandle, ERROR_PIPE_CONNECTED, GetLastError, HANDLE, INVALID_HANDLE_VALUE},
    Storage::FileSystem::{
        FILE_FLAG_FIRST_PIPE_INSTANCE, FlushFileBuffers, PIPE_ACCESS_DUPLEX, ReadFile, WriteFile,
    },
    System::{
        Pipes::{
            ConnectNamedPipe, CreateNamedPipeW, DisconnectNamedPipe, PIPE_READMODE_BYTE,
            PIPE_REJECT_REMOTE_CLIENTS, PIPE_TYPE_BYTE, PIPE_UNLIMITED_INSTANCES, PIPE_WAIT,
            PeekNamedPipe,
        },
        RemoteDesktop::ProcessIdToSessionId,
        Threading::GetCurrentProcessId,
    },
};

/// The longest request line read: a request is a word and a process name or two numbers.
const MAX_REQUEST: usize = 1024;

/// The pipe name of this Windows session (EngineClient.PipeName).
fn name() -> String {
    let mut session = 0;
    // SAFETY: only writes the session ID.
    unsafe { ProcessIdToSessionId(GetCurrentProcessId(), &mut session) };
    format!(r"\\.\pipe\RamSweep.Engine.{session}")
}

/// Serves the pipe on its own thread, one thread per connection.
pub fn start() {
    let _ = thread::Builder::new()
        .name("EnginePipe".into())
        .spawn(serve);
}

fn serve() {
    let name = wide(&name());
    let mut first = true;
    loop {
        // The first instance claims the name: if another process holds it, the tray does not serve it (the window then
        // checks the server and optimizes by itself)
        let flags = PIPE_ACCESS_DUPLEX
            | if first {
                FILE_FLAG_FIRST_PIPE_INSTANCE
            } else {
                0
            };
        // SAFETY: the name outlives the call; the default security lets only administrators and SYSTEM write.
        let pipe = unsafe {
            CreateNamedPipeW(
                name.as_ptr(),
                flags,
                PIPE_TYPE_BYTE | PIPE_READMODE_BYTE | PIPE_WAIT | PIPE_REJECT_REMOTE_CLIENTS,
                PIPE_UNLIMITED_INSTANCES,
                4096,
                4096,
                0,
                ptr::null(),
            )
        };
        if pipe == INVALID_HANDLE_VALUE {
            // Out of resources or the name is taken: try again later instead of leaving the window without the engine
            thread::sleep(Duration::from_secs(5));
            continue;
        }
        first = false;
        // SAFETY: waits for a client on the instance just created.
        let connected = unsafe { ConnectNamedPipe(pipe, ptr::null_mut()) } != 0
            || unsafe { GetLastError() } == ERROR_PIPE_CONNECTED;
        if !connected {
            // SAFETY: the instance is owned here.
            unsafe { CloseHandle(pipe) };
            continue;
        }
        let handle_value = pipe as usize;
        let spawned = thread::Builder::new()
            .name("EngineRequest".into())
            .spawn(move || {
                let pipe = handle_value as HANDLE;
                if let Some(request) = read_line(pipe) {
                    handle(pipe, &request);
                }
                // SAFETY: the instance is owned by this thread; flushing waits for the client to read the answer.
                unsafe {
                    FlushFileBuffers(pipe);
                    DisconnectNamedPipe(pipe);
                    CloseHandle(pipe);
                }
            });
        if spawned.is_err() {
            // SAFETY: the thread never started, so the instance is still owned here; the client sees the pipe close.
            unsafe {
                DisconnectNamedPipe(pipe);
                CloseHandle(pipe);
            }
        }
    }
}

/// Reads the request line (up to "\n").
fn read_line(pipe: HANDLE) -> Option<String> {
    let mut line = Vec::new();
    let mut byte = 0u8;
    let mut read = 0;
    while line.len() < MAX_REQUEST {
        // SAFETY: reads one byte into a local.
        if unsafe { ReadFile(pipe, &mut byte, 1, &mut read, ptr::null_mut()) } == 0 || read == 0 {
            return None;
        }
        if byte == b'\n' {
            return String::from_utf8(line).ok();
        }
        line.push(byte);
    }
    None
}

/// Writes an answer line; false once the client is gone.
fn write_line(pipe: HANDLE, line: &str) -> bool {
    let bytes = format!("{line}\n");
    let mut written = 0;
    // SAFETY: writes the bytes of a local string.
    unsafe {
        WriteFile(
            pipe,
            bytes.as_ptr(),
            bytes.len() as u32,
            &mut written,
            ptr::null_mut(),
        ) != 0
    }
}

/// The client closed the pipe: the window cancelled the run.
fn is_closed(pipe: HANDLE) -> bool {
    // SAFETY: only asks whether the pipe still has its other end.
    unsafe {
        PeekNamedPipe(
            pipe,
            ptr::null_mut(),
            0,
            ptr::null_mut(),
            ptr::null_mut(),
            ptr::null_mut(),
        ) == 0
    }
}

/// The request's words: a reason and areas as the app's enums send them.
fn reason_and_areas(arguments: &str) -> Option<(Reason, u32)> {
    let (reason, selected) = arguments.split_once(' ')?;
    let reason = match reason.parse::<i32>().ok()? {
        0 => Reason::LowMemory,
        1 => Reason::Manual,
        2 => Reason::Schedule,
        3 => Reason::ProcessStart,
        4 => Reason::Away,
        _ => return None,
    };
    let selected = selected.parse::<u32>().ok()?;
    (selected & !areas::ALL == 0).then_some((reason, selected))
}

fn handle(pipe: HANDLE, request: &str) {
    let request = request.trim_end_matches('\r');
    let (command, arguments) = request.split_once(' ').unwrap_or((request, ""));
    match command {
        "optimize" => {
            if let Some((reason, selected)) = reason_and_areas(arguments) {
                let texts = Texts::load(&Settings::load().language);
                auto::run_for_window(reason, selected, &|| is_closed(pipe), &mut |value, key| {
                    write_line(pipe, &format!("progress {value} {}", texts.get(key)));
                });
            }
        }
        "trim" if !arguments.is_empty() => {
            // A failure (no debug privilege) trims nothing, as the app's TrimApp returned
            let result = auto::ENGINE.trim_app(arguments).unwrap_or_default();
            write_line(
                pipe,
                &format!(
                    "trimmed {} {} {}",
                    result.trimmed, result.in_use, result.failed
                ),
            );
        }
        // The last automatic run of the tray, for the open window ("result <number> <UTC ticks>", then its lines)
        "last" => {
            let last = auto::LAST_RESULT
                .lock()
                .unwrap_or_else(std::sync::PoisonError::into_inner)
                .clone();
            if let Some((number, ticks, details)) = last {
                write_line(pipe, &format!("result {number} {ticks}"));
                for line in details.lines() {
                    write_line(pipe, &format!("line {line}"));
                }
            }
        }
        "dryrun" => {
            if let Some((reason, selected)) = reason_and_areas(arguments) {
                for line in auto::ENGINE.dry_run_report(reason, selected).lines() {
                    if !write_line(pipe, &format!("line {line}")) {
                        return;
                    }
                }
            }
        }
        "exit" => auto::post(auto::WM_EXIT, 0, 0),
        _ => {}
    }
    write_line(pipe, "done");
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn requests_take_only_known_reasons_and_areas() {
        assert_eq!(
            reason_and_areas("1 255"),
            Some((Reason::Manual, areas::ALL))
        );
        assert_eq!(reason_and_areas("4 8"), Some((Reason::Away, 8)));
        assert_eq!(reason_and_areas("5 8"), None);
        assert_eq!(reason_and_areas("1 256"), None);
        assert_eq!(reason_and_areas("1"), None);
        assert_eq!(reason_and_areas("x 1"), None);
    }

    #[test]
    fn the_pipe_is_per_session() {
        assert!(name().starts_with(r"\\.\pipe\RamSweep.Engine."));
    }
}
