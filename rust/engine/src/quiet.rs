//! Whether a Windows notification may be shown, from the user's notification state (QuietNotifications.cs): not while a
//! fullscreen app or game runs, in presentation mode, in Focus Assist or when the user is not at the computer.

use windows_sys::Win32::UI::Shell::SHQueryUserNotificationState;

/// The state when it cannot be queried.
pub const UNKNOWN: i32 = -1;

const NOT_PRESENT: i32 = 1; // QUNS_NOT_PRESENT
const BUSY: i32 = 2; // QUNS_BUSY
const RUNNING_D3D_FULL_SCREEN: i32 = 3; // QUNS_RUNNING_D3D_FULL_SCREEN
const PRESENTATION_MODE: i32 = 4; // QUNS_PRESENTATION_MODE
const QUIET_TIME: i32 = 6; // QUNS_QUIET_TIME

/// Whether a notification may be shown; `is_important` (warnings and errors) gets through fullscreen apps, presentations
/// and Focus Assist (QuietNotifications.ShouldShow).
pub fn should_show(state: i32, is_important: bool) -> bool {
    match state {
        NOT_PRESENT => false,
        BUSY | RUNNING_D3D_FULL_SCREEN | PRESENTATION_MODE | QUIET_TIME => is_important,
        _ => true,
    }
}

/// The user notification state (SHQueryUserNotificationState); UNKNOWN when it cannot be queried (QuietNotifications.GetState).
pub fn get_state() -> i32 {
    let mut state = 0;
    // SAFETY: only writes the state.
    if unsafe { SHQueryUserNotificationState(&mut state) } == 0 {
        state
    } else {
        UNKNOWN
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn should_show_follows_the_user_notification_state() {
        for (state, important, expected) in [
            (UNKNOWN, false, true),
            (5, false, true), // QUNS_ACCEPTS_NOTIFICATIONS
            (7, false, true), // QUNS_APP
            (1, false, false),
            (1, true, false),
            (2, false, false),
            (3, false, false),
            (4, false, false),
            (6, false, false),
            (3, true, true),
            (6, true, true),
        ] {
            assert_eq!(
                should_show(state, important),
                expected,
                "{state} {important}"
            );
        }
        let _ = get_state();
    }
}
