//! Warnings and errors in the Windows event log, under the app's source ("RamSweep") and event IDs
//! (Logger.Event, Constants.App.EventId), as JSON like the app's entries.

use crate::wide;
use std::ptr;
use windows_sys::Win32::System::EventLog::{
    DeregisterEventSource, EVENTLOG_ERROR_TYPE, EVENTLOG_WARNING_TYPE, REPORT_EVENT_TYPE,
    RegisterEventSourceW, ReportEventW,
};

#[derive(Clone, Copy)]
pub enum Level {
    Warning,
    Error,
}

pub fn warning(method: &str, message: &str) {
    write(Level::Warning, method, message);
}

pub fn error(method: &str, message: &str) {
    write(Level::Error, method, message);
}

fn write(level: Level, method: &str, message: &str) {
    let (kind, id): (REPORT_EVENT_TYPE, u32) = match level {
        Level::Warning => (EVENTLOG_WARNING_TYPE, 2000),
        Level::Error => (EVENTLOG_ERROR_TYPE, 3000),
    };
    let text = wide(&entry(level, method, message));
    let strings = [text.as_ptr()];
    // SAFETY: the source name and the string outlive the calls; a source that cannot be opened writes nothing.
    unsafe {
        let source = RegisterEventSourceW(ptr::null(), wide("RamSweep").as_ptr());
        if source.is_null() {
            return;
        }
        ReportEventW(
            source,
            kind,
            0,
            id,
            ptr::null_mut(),
            1,
            0,
            strings.as_ptr(),
            ptr::null(),
        );
        DeregisterEventSource(source);
    }
}

/// The entry text: the app's log fields that the tray knows.
fn entry(level: Level, method: &str, message: &str) -> String {
    serde_json::json!({
        "level": match level { Level::Warning => "Warning", Level::Error => "Error" },
        "method": method,
        "message": message,
        "source": "ramsweep-tray",
    })
    .to_string()
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn entries_are_json_with_the_app_fields() {
        let entry: serde_json::Value =
            serde_json::from_str(&entry(Level::Error, "Optimize", "a \"quoted\" error")).unwrap();
        assert_eq!(entry["level"], "Error");
        assert_eq!(entry["method"], "Optimize");
        assert_eq!(entry["message"], "a \"quoted\" error");
    }
}
