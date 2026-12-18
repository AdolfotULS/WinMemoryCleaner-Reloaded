//! Detects when a process of the process start list starts, to run an automatic optimization for it
//! (ProcessStartMonitor.cs). The first check only records what is already running.

use crate::{
    protection::{cmp_ignore_case, fold_case},
    settings::{Settings, normalize_process_name},
    snapshot,
};
use std::collections::HashSet;

/// The process names seen at the last check (ProcessStartMonitor).
#[derive(Debug, Default)]
pub struct ProcessStartMonitor {
    /// `fold_case` keys of the normalized names; None before the first check.
    running: Option<HashSet<String>>,
}

impl ProcessStartMonitor {
    /// Records the running process names and returns the first watched one (in the given order) that started since the
    /// last check; None if none did, and always on the first check (ProcessStartMonitor.Check).
    pub fn check<'a>(
        &mut self,
        watched: Option<&'a [String]>,
        running: impl IntoIterator<Item = impl AsRef<str>>,
    ) -> Option<&'a str> {
        let current: HashSet<String> = running
            .into_iter()
            .filter_map(|name| normalize_process_name(name.as_ref()))
            .map(|name| fold_case(&name))
            .collect();
        let previous = self.running.replace(current);
        let (Some(previous), Some(watched)) = (previous, watched) else {
            return None;
        };
        let current = self.running.as_ref()?;
        watched
            .iter()
            .find(|name| {
                let key = fold_case(name);
                current.contains(&key) && !previous.contains(&key)
            })
            .map(String::as_str)
    }

    /// Checks the processes running now against the process start list, in the order of the app's SortedSet (any case)
    /// (ProcessStartMonitor.Check()). An empty list resets the monitor.
    pub fn check_running(&mut self, settings: &Settings) -> Option<String> {
        if settings.process_start_list.is_empty() {
            self.running = None;
            return None;
        }
        let mut watched = settings.process_start_list.clone();
        watched.sort_by(|a, b| cmp_ignore_case(a, b));
        let names: Vec<String> = snapshot::take()
            .into_iter()
            .map(|process| process.name)
            .collect();
        self.check(Some(&watched), names).map(str::to_string)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn watched() -> Vec<String> {
        vec!["pbidesktop".into()]
    }

    #[test]
    fn first_check_only_records_running_processes() {
        let mut monitor = ProcessStartMonitor::default();
        assert_eq!(
            monitor.check(Some(&watched()), ["PBIDesktop", "explorer"]),
            None
        );
    }

    #[test]
    fn watched_process_starts_keeps_running_and_restarts() {
        let watched = watched();
        let mut monitor = ProcessStartMonitor::default();
        monitor.check(Some(&watched), ["explorer"]);
        assert_eq!(
            monitor.check(Some(&watched), ["explorer", "PBIDesktop"]),
            Some("pbidesktop")
        );
        assert_eq!(
            monitor.check(Some(&watched), ["explorer", "PBIDesktop"]),
            None
        );
        monitor.check(Some(&watched), Vec::<&str>::new());
        assert_eq!(
            monitor.check(Some(&watched), ["PBIDesktop"]),
            Some("pbidesktop")
        );
    }

    #[test]
    fn unwatched_process_starts_returns_none() {
        let mut monitor = ProcessStartMonitor::default();
        monitor.check(Some(&watched()), ["explorer"]);
        assert_eq!(
            monitor.check(Some(&watched()), ["explorer", "chrome"]),
            None
        );
        assert_eq!(
            monitor.check(None, ["explorer", "chrome", "pbidesktop"]),
            None
        );
    }

    #[test]
    fn check_running_with_an_empty_list_resets() {
        let mut monitor = ProcessStartMonitor::default();
        monitor.check(Some(&watched()), ["explorer"]);
        assert_eq!(monitor.check_running(&Settings::default()), None);
        assert!(monitor.running.is_none());
    }
}
