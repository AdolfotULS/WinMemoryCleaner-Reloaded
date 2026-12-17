//! Pause of the automatic optimizations (AutoOptimizationPause.cs). The end of the pause (UTC .NET ticks) is stored next
//! to the settings, so the app, the command line (/Pause, /Resume) and the service see the same state. An expired pause
//! clears itself. Manual optimizations are never affected.

use crate::{
    settings::{self, Value, now_ticks},
    wide,
};
use std::sync::Mutex;
use windows_sys::Win32::{
    Foundation::CloseHandle,
    System::Threading::{EVENT_MODIFY_STATE, OpenEventW, SetEvent},
};

/// The pause length of /Pause without a value and of "Pause for 1 hour".
pub const DEFAULT_MINUTES: i32 = 60;

/// The longest pause (one week).
pub const MAX_MINUTES: i32 = 7 * 24 * 60;

/// The event a command line run signals so the running instance refreshes its pause state.
pub const CHANGED_EVENT_NAME: &str = r"Local\RamSweep.PauseChanged";

const VALUE_NAME: &str = "AutoOptimizationPausedUntil";
const TICKS_PER_MINUTE: i64 = 600_000_000;
/// DateTime.MaxValue.Ticks.
const MAX_TICKS: i64 = 3_155_378_975_999_999_999;

/// The handlers of AutoOptimizationPause.Changed.
static CHANGED: Mutex<Vec<fn()>> = Mutex::new(Vec::new());

/// The end of the pause while it is still active (AutoOptimizationPause.GetActiveUntil): None when nothing is stored, it
/// is not positive, past DateTime.MaxValue or not after `now`.
pub fn get_active_until(stored_ticks: Option<i64>, now: i64) -> Option<i64> {
    let until = stored_ticks.filter(|&ticks| ticks > 0 && ticks <= MAX_TICKS)?;
    (until > now).then_some(until)
}

/// The minutes of /Pause:minutes, limited to MAX_MINUTES; None (DEFAULT_MINUTES applies) unless the text is a positive
/// whole number of plain digits (AutoOptimizationPause.TryParseMinutes).
pub fn try_parse_minutes(value: Option<&str>) -> Option<i32> {
    let value = value?;
    // NumberStyles.None: digits only, no sign, no spaces; long.TryParse fails past long.MaxValue
    if value.is_empty() || !value.bytes().all(|b| b.is_ascii_digit()) {
        return None;
    }
    let parsed: i64 = value.parse().ok()?;
    (parsed > 0).then(|| parsed.min(MAX_MINUTES as i64) as i32)
}

/// The end of the pause, if the automatic optimizations are paused; clears a pause that has expired
/// (AutoOptimizationPause.GetPausedUntilUtc). Only a QWORD counts, as the C# `is long`.
pub fn get_paused_until() -> Option<i64> {
    let stored = match settings::read(VALUE_NAME) {
        Some(Value::Qword(value)) => value as i64,
        _ => return None,
    };
    let until = get_active_until(Some(stored), now_ticks());
    if until.is_none() {
        clear();
    }
    until
}

/// Whether the automatic optimizations are paused.
pub fn is_paused() -> bool {
    get_paused_until().is_some()
}

/// Pauses the automatic optimizations for 1 to MAX_MINUTES minutes; the end of the pause, None when it could not be saved
/// (AutoOptimizationPause.Pause).
pub fn pause(minutes: i32) -> Option<i64> {
    let minutes = minutes.clamp(1, MAX_MINUTES);
    let until = now_ticks() + minutes as i64 * TICKS_PER_MINUTE;
    if !settings::write(VALUE_NAME, &Value::Qword(until as u64)) {
        return None;
    }
    on_changed();
    Some(until)
}

/// Ends the pause (AutoOptimizationPause.Resume).
pub fn resume() {
    clear();
    on_changed();
}

/// Adds a handler of AutoOptimizationPause.Changed: the pause started or ended, here or (signaled) by a command line run.
pub fn subscribe_changed(handler: fn()) {
    if let Ok(mut handlers) = CHANGED.lock() {
        handlers.push(handler);
    }
}

/// Raises Changed, e.g. when a command line run signaled that it changed the pause (AutoOptimizationPause.OnChanged).
pub fn on_changed() {
    let handlers = match CHANGED.lock() {
        Ok(handlers) => handlers.clone(),
        Err(_) => return,
    };
    for handler in handlers {
        handler();
    }
}

/// Tells the running instance, if any, that the pause changed (AutoOptimizationPause.SignalRunningInstance).
pub fn signal_running_instance() {
    let name = wide(CHANGED_EVENT_NAME);
    // SAFETY: the handle is closed right after setting the event; a null handle means no running instance.
    unsafe {
        let event = OpenEventW(EVENT_MODIFY_STATE, 0, name.as_ptr());
        if !event.is_null() {
            SetEvent(event);
            CloseHandle(event);
        }
    }
}

fn clear() {
    settings::delete(VALUE_NAME);
}

#[cfg(test)]
mod tests {
    use super::*;

    const NOW: i64 = 639_028_584_000_000_000; // 2026-01-01 10:00 UTC

    #[test]
    fn get_active_until_cases() {
        let until = NOW + 30 * TICKS_PER_MINUTE;
        assert_eq!(get_active_until(Some(until), NOW), Some(until));
        for ticks in [None, Some(0), Some(-5)] {
            assert_eq!(get_active_until(ticks, now_ticks()), None);
        }
        assert_eq!(get_active_until(Some(NOW), NOW), None);
        assert_eq!(get_active_until(Some(NOW - 10_000_000), NOW), None);
        assert_eq!(get_active_until(Some(MAX_TICKS + 1), NOW), None);
    }

    #[test]
    fn try_parse_minutes_parses_positive_whole_numbers() {
        for (value, expected) in [
            (Some("90"), Some(90)),
            (Some("1"), Some(1)),
            (Some("99999999"), Some(MAX_MINUTES)),
            (Some("0"), None),
            (Some("-5"), None),
            (Some("1.5"), None),
            (Some("abc"), None),
            (Some(""), None),
            (Some(" 5"), None),
            (Some("+5"), None),
            (Some("99999999999999999999"), None),
            (None, None),
        ] {
            assert_eq!(try_parse_minutes(value), expected, "{value:?}");
        }
    }

    #[test]
    fn signaling_without_a_running_instance_does_not_fail() {
        // Reading the pause is left out: an expired pause would be cleared in the real settings key
        signal_running_instance();
    }
}
