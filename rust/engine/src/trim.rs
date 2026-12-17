//! Picks the processes the working set step trims (TrimPlanner.cs). The real run and /DryRun share it. Times are UTC
//! .NET ticks.

use crate::{
    protection::{self, ProtectedProcesses},
    settings::FILETIME_EPOCH_TICKS,
    types::{ProcessEntry, ProcessKey, TrimDecision},
};
use std::{collections::HashMap, time::Duration};

const TICKS_PER_MINUTE: i64 = 600_000_000;
/// The largest FILETIME DateTime.FromFileTimeUtc accepts (DateTime.MaxValue).
const MAX_FILE_TIME: i64 = 3_155_378_975_999_999_999 - FILETIME_EPOCH_TICKS;

/// Automatic runs stop trimming after this time.
pub const AUTOMATIC_BUDGET: Duration = Duration::from_secs(3);

/// Manual runs stop trimming after this time.
pub const MANUAL_BUDGET: Duration = Duration::from_secs(10);

/// A process trimmed within this time (ticks, 10 minutes) is skipped by automatic runs, unless it grew by RETRIM_GROWTH.
pub const RETRIM_WINDOW: i64 = 10 * TICKS_PER_MINUTE;

/// The working set growth, relative to its size right before the trim, that makes a process worth trimming again.
pub const RETRIM_GROWTH: f64 = 1.5;

/// Automatic runs leave alone processes younger than this (ticks, 3 minutes).
pub const MINIMUM_PROCESS_AGE: i64 = 3 * TICKS_PER_MINUTE;

// "Memory Compression" is the name Process.ProcessName reports (Windows 10+), "MemCompression" a fallback
const MEMORY_COMPRESSION_PROCESS_NAMES: [&str; 2] = ["Memory Compression", "MemCompression"];

/// A process trimmed earlier: when, and how large its working set was right before (TrimRecord).
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct TrimRecord {
    pub time: i64,
    pub working_set: i64,
}

/// What the working set step knows when it picks the processes to trim (TrimContext).
pub struct TrimContext<'a> {
    /// The user's exclusion list (names with and without ".exe"), matched in any case.
    pub excluded_names: Vec<String>,
    /// The trim history (automatic runs skip what was trimmed recently); None for none.
    pub history: Option<&'a HashMap<ProcessKey, TrimRecord>>,
    pub is_automatic: bool,
    /// Whether a process has been idle long enough; None when the idle filter does not apply.
    pub is_idle: Option<&'a dyn Fn(ProcessKey) -> bool>,
    pub now: i64,
    /// The session whose processes are trimmed (-1 = unknown: only session 0 processes are trimmed).
    pub own_session_id: i32,
    /// The apps in use.
    pub protected: ProtectedProcesses,
}

impl TrimContext<'_> {
    pub fn new(is_automatic: bool, now: i64) -> Self {
        Self {
            excluded_names: Vec::new(),
            history: None,
            is_automatic,
            is_idle: None,
            now,
            own_session_id: -1,
            protected: ProtectedProcesses::default(),
        }
    }
}

/// A process and what the working set step does with it (TrimCandidate).
#[derive(Clone, Debug, PartialEq, Eq)]
pub struct TrimCandidate {
    pub process: ProcessEntry,
    pub decision: TrimDecision,
}

/// The time budget of the trim loop (TrimPlanner.GetBudget).
pub fn get_budget(is_automatic: bool) -> Duration {
    if is_automatic {
        AUTOMATIC_BUDGET
    } else {
        MANUAL_BUDGET
    }
}

/// Whether a process belongs to another interactive session: not the own one and not session 0; with the own session
/// unknown (-1) every interactive session counts as another user's (TrimPlanner.IsOtherSession).
pub fn is_other_session(session_id: i32, own_session_id: i32) -> bool {
    session_id > 0 && session_id != own_session_id
}

/// Whether a process started less than MINIMUM_PROCESS_AGE ago; an unknown or invalid start time is not recent
/// (TrimPlanner.IsRecentlyStarted). `create_time` in FILETIME ticks.
pub fn is_recently_started(create_time: i64, now: i64) -> bool {
    if create_time <= 0 || create_time > MAX_FILE_TIME {
        return false;
    }
    now - (create_time + FILETIME_EPOCH_TICKS) < MINIMUM_PROCESS_AGE
}

/// Whether a process was trimmed within RETRIM_WINDOW and has not grown past RETRIM_GROWTH times its working set right
/// before that trim: the anti-thrash rule (TrimPlanner.IsRecentlyTrimmed).
pub fn is_recently_trimmed(record: Option<&TrimRecord>, working_set: i64, now: i64) -> bool {
    let Some(record) = record else {
        return false;
    };
    if now - record.time >= RETRIM_WINDOW || now < record.time {
        return false;
    }
    working_set as f64 <= record.working_set as f64 * RETRIM_GROWTH
}

/// Whether a process must never be trimmed: System Idle Process (0), System (4) and Memory Compression
/// (TrimPlanner.IsSystemProcess).
pub fn is_system_process(process: &ProcessEntry) -> bool {
    process.id == 0
        || process.id == 4
        || MEMORY_COMPRESSION_PROCESS_NAMES
            .iter()
            .any(|name| protection::eq_ignore_case(name, &process.name))
}

/// What to do with every process, largest working set first (then by ID), system processes left out
/// (TrimPlanner.Plan). The exclusion list applies to every run; the other filters to automatic runs only.
pub fn plan(processes: &[ProcessEntry], context: &TrimContext) -> Vec<TrimCandidate> {
    let mut kept: Vec<&ProcessEntry> = processes
        .iter()
        .filter(|process| !is_system_process(process))
        .collect();
    kept.sort_by(|a, b| b.working_set.cmp(&a.working_set).then(a.id.cmp(&b.id)));
    kept.into_iter()
        .map(|process| TrimCandidate {
            process: process.clone(),
            decision: decide(process, context),
        })
        .collect()
}

/// Marks every candidate still to be trimmed from `index` on as cut by the time budget; the number cut
/// (TrimPlanner.CutByBudget).
pub fn cut_by_budget(candidates: &mut [TrimCandidate], index: i32) -> i32 {
    let mut cut = 0;
    for candidate in candidates.iter_mut().skip(index.max(0) as usize) {
        if candidate.decision == TrimDecision::Trim {
            candidate.decision = TrimDecision::Budget;
            cut += 1;
        }
    }
    cut
}

fn decide(process: &ProcessEntry, context: &TrimContext) -> TrimDecision {
    if context
        .excluded_names
        .iter()
        .any(|name| protection::eq_ignore_case(name, &process.name))
    {
        return TrimDecision::Excluded;
    }
    if !context.is_automatic {
        return TrimDecision::Trim;
    }
    if is_other_session(process.session_id, context.own_session_id) {
        return TrimDecision::OtherSession;
    }
    if context.protected.contains(process) {
        return TrimDecision::Protected;
    }
    if is_recently_started(process.create_time, context.now) {
        return TrimDecision::RecentlyStarted;
    }
    let record = match context.history {
        Some(history) if process.create_time != 0 => history.get(&process.key()),
        _ => None,
    };
    if is_recently_trimmed(record, process.working_set, context.now) {
        return TrimDecision::RecentlyTrimmed;
    }
    if let Some(is_idle) = context.is_idle
        && !is_idle(process.key())
    {
        return TrimDecision::NotIdle;
    }
    TrimDecision::Trim
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::collections::HashSet;

    const MB: i64 = 1024 * 1024;
    const NOW: i64 = 639_330_192_000_000_000;

    fn process(
        id: i32,
        name: &str,
        working_set_mb: i64,
        session_id: i32,
        create_time: i64,
    ) -> ProcessEntry {
        ProcessEntry {
            id,
            parent_id: 0,
            name: name.into(),
            session_id,
            create_time,
            cpu_time: 0,
            working_set: working_set_mb * MB,
            private_working_set: -1,
        }
    }

    fn named(id: i32, name: &str) -> ProcessEntry {
        process(id, name, 100, 1, 1000)
    }

    fn decision_of(candidates: &[TrimCandidate], id: i32) -> TrimDecision {
        candidates
            .iter()
            .find(|candidate| candidate.process.id == id)
            .unwrap()
            .decision
    }

    /// DateTime.ToFileTimeUtc of a time in ticks.
    fn file_time(ticks: i64) -> i64 {
        ticks - FILETIME_EPOCH_TICKS
    }

    #[test]
    fn plan_orders_by_working_set_descending_and_leaves_system_processes_out() {
        let processes = [
            process(0, "Idle", 0, 1, 1000),
            process(4, "System", 50, 1, 1000),
            process(10, "small", 10, 1, 1000),
            process(11, "Memory Compression", 900, 1, 1000),
            process(12, "large", 500, 1, 1000),
            process(13, "medium", 200, 1, 1000),
        ];
        let ids: Vec<i32> = plan(&processes, &TrimContext::new(false, NOW))
            .iter()
            .map(|candidate| candidate.process.id)
            .collect();
        assert_eq!(ids, [12, 13, 10]);
    }

    #[test]
    fn plan_manual_only_honors_the_exclusion_list() {
        let processes = [
            process(10, "chrome", 100, 2, 1000),
            process(11, "code", 100, 1, 5),
        ];
        let history = HashMap::from([(
            ProcessKey {
                id: 11,
                create_time: 5,
            },
            TrimRecord {
                time: NOW,
                working_set: 1000 * MB,
            },
        )]);
        let never_idle = |_: ProcessKey| false;
        let context = TrimContext {
            excluded_names: vec!["chrome".into(), "chrome.exe".into()],
            own_session_id: 1,
            is_idle: Some(&never_idle),
            protected: ProtectedProcesses::new(HashSet::from([11]), []),
            history: Some(&history),
            ..TrimContext::new(false, NOW)
        };
        let candidates = plan(&processes, &context);
        assert_eq!(decision_of(&candidates, 10), TrimDecision::Excluded);
        assert_eq!(decision_of(&candidates, 11), TrimDecision::Trim);
    }

    #[test]
    fn plan_automatic_applies_every_filter() {
        let processes = [
            named(10, "excluded"),
            process(11, "otheruser", 100, 2, 1000),
            process(12, "service", 100, 0, 1000),
            named(13, "inuse"),
            named(14, "byname"),
            process(15, "trimmed", 100, 1, 7),
            named(16, "busy"),
            named(17, "idle"),
        ];
        let history = HashMap::from([(
            ProcessKey {
                id: 15,
                create_time: 7,
            },
            TrimRecord {
                time: NOW - TICKS_PER_MINUTE,
                working_set: 100 * MB,
            },
        )]);
        let idle = |key: ProcessKey| key.id != 16;
        let context = TrimContext {
            excluded_names: vec!["excluded".into()],
            own_session_id: 1,
            protected: ProtectedProcesses::new(HashSet::from([13]), ["BYNAME"]),
            history: Some(&history),
            is_idle: Some(&idle),
            ..TrimContext::new(true, NOW)
        };
        let candidates = plan(&processes, &context);
        assert_eq!(decision_of(&candidates, 10), TrimDecision::Excluded);
        assert_eq!(decision_of(&candidates, 11), TrimDecision::OtherSession);
        assert_eq!(
            decision_of(&candidates, 12),
            TrimDecision::Trim,
            "Session 0 is not another user's session"
        );
        assert_eq!(decision_of(&candidates, 13), TrimDecision::Protected);
        assert_eq!(decision_of(&candidates, 14), TrimDecision::Protected);
        assert_eq!(decision_of(&candidates, 15), TrimDecision::RecentlyTrimmed);
        assert_eq!(decision_of(&candidates, 16), TrimDecision::NotIdle);
        assert_eq!(decision_of(&candidates, 17), TrimDecision::Trim);
    }

    #[test]
    fn plan_automatic_without_idle_filter_trims_busy_processes() {
        let context = TrimContext {
            own_session_id: 1,
            ..TrimContext::new(true, NOW)
        };
        assert_eq!(
            plan(&[named(16, "busy")], &context)[0].decision,
            TrimDecision::Trim
        );
    }

    #[test]
    fn plan_automatic_history_of_a_reused_id_is_ignored() {
        let history = HashMap::from([(
            ProcessKey {
                id: 15,
                create_time: 7,
            },
            TrimRecord {
                time: NOW,
                working_set: 100 * MB,
            },
        )]);
        let context = TrimContext {
            history: Some(&history),
            own_session_id: 1,
            ..TrimContext::new(true, NOW)
        };
        assert_eq!(
            plan(&[process(15, "new", 100, 1, 8)], &context)[0].decision,
            TrimDecision::Trim
        );
    }

    #[test]
    fn is_other_session_cases() {
        for (session, own, expected) in [
            (1, 1, false),
            (0, 1, false),
            (2, 1, true),
            (2, -1, true),
            (0, -1, false),
            (-1, 1, false),
        ] {
            assert_eq!(is_other_session(session, own), expected);
        }
    }

    #[test]
    fn plan_automatic_unknown_own_session_leaves_every_interactive_session_alone() {
        let processes = [
            process(10, "service", 100, 0, 1000),
            process(11, "user", 100, 1, 1000),
            process(12, "other", 100, 2, 1000),
        ];
        let candidates = plan(&processes, &TrimContext::new(true, NOW));
        assert_eq!(decision_of(&candidates, 10), TrimDecision::Trim);
        assert_eq!(decision_of(&candidates, 11), TrimDecision::OtherSession);
        assert_eq!(decision_of(&candidates, 12), TrimDecision::OtherSession);
    }

    #[test]
    fn is_recently_started_uses_three_minutes() {
        for (minutes_ago, expected) in [(-1.0, true), (2.9, true), (3.0, false), (60.0, false)] {
            let started = NOW - (minutes_ago * TICKS_PER_MINUTE as f64) as i64;
            assert_eq!(
                is_recently_started(file_time(started), NOW),
                expected,
                "{minutes_ago}"
            );
        }
        assert!(!is_recently_started(0, NOW));
        assert!(!is_recently_started(MAX_FILE_TIME + 1, NOW));
    }

    #[test]
    fn plan_young_process_automatic_skips_it_manual_trims_it() {
        let processes = [
            process(10, "new", 100, 1, file_time(NOW - TICKS_PER_MINUTE)),
            process(11, "old", 100, 1, file_time(NOW - 60 * TICKS_PER_MINUTE)),
        ];
        let automatic = plan(
            &processes,
            &TrimContext {
                own_session_id: 1,
                ..TrimContext::new(true, NOW)
            },
        );
        let manual = plan(&processes, &TrimContext::new(false, NOW));
        assert_eq!(decision_of(&automatic, 10), TrimDecision::RecentlyStarted);
        assert_eq!(decision_of(&automatic, 11), TrimDecision::Trim);
        assert_eq!(decision_of(&manual, 10), TrimDecision::Trim);
    }

    #[test]
    fn is_recently_trimmed_cases() {
        for (minutes_ago, working_set_mb, expected) in [
            (1, 100, true),
            (1, 150, true),
            (1, 151, false),
            (10, 100, false),
            (11, 100, false),
            (-1, 100, false),
        ] {
            let record = TrimRecord {
                time: NOW - minutes_ago * TICKS_PER_MINUTE,
                working_set: 100 * MB,
            };
            assert_eq!(
                is_recently_trimmed(Some(&record), working_set_mb * MB, NOW),
                expected
            );
        }
        assert!(!is_recently_trimmed(None, 1, NOW));
    }

    #[test]
    fn cut_by_budget_marks_only_the_remaining_trims() {
        let mut candidates: Vec<TrimCandidate> = [
            (1, TrimDecision::Trim),
            (2, TrimDecision::Trim),
            (3, TrimDecision::Protected),
            (4, TrimDecision::Trim),
        ]
        .into_iter()
        .map(|(id, decision)| TrimCandidate {
            process: named(id, "a"),
            decision,
        })
        .collect();
        assert_eq!(cut_by_budget(&mut candidates, 1), 2);
        let decisions: Vec<_> = candidates
            .iter()
            .map(|candidate| candidate.decision)
            .collect();
        assert_eq!(
            decisions,
            [
                TrimDecision::Trim,
                TrimDecision::Budget,
                TrimDecision::Protected,
                TrimDecision::Budget
            ]
        );
    }

    #[test]
    fn get_budget_is_shorter_for_automatic_runs() {
        assert_eq!(get_budget(true), Duration::from_secs(3));
        assert_eq!(get_budget(false), Duration::from_secs(10));
    }
}
