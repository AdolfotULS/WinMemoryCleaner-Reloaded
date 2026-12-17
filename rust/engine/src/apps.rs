//! The running processes grouped by app for the Apps tab, the instances "Free memory" trims, and how much a manual run
//! could free (AppGroups.cs: AppGroup, AppGrouper, ReclaimableEstimate).

use crate::{
    protection::{cmp_ignore_case, eq_ignore_case, fold_case},
    settings::normalize_process_name,
    trim::{self, TrimCandidate},
    types::{ProcessEntry, TrimDecision, areas},
};
use std::collections::HashSet;

/// How many apps the tab lists.
pub const DEFAULT_TOP: i32 = 30;

// Core Windows processes: they cannot or must never be trimmed, so they show a lock instead of the controls
const SYSTEM_NAMES: [&str; 14] = [
    "csrss",
    "fontdrvhost",
    "lsaiso",
    "lsass",
    "memcompression",
    "memory compression",
    "registry",
    "secure system",
    "services",
    "smss",
    "system",
    "system idle process",
    "wininit",
    "winlogon",
];

/// The running processes of one app (AppGroup).
#[derive(Clone, Debug, PartialEq, Eq)]
pub struct AppGroup {
    /// The normalized name (lower case, without ".exe"): the key of the exclusion list.
    pub name: String,
    /// The process name as Windows reports it, from the largest instance.
    pub display_name: String,
    pub count: i32,
    /// The private working set when every process reports it, else the working set.
    pub bytes: i64,
    pub is_private: bool,
    /// A Windows system process: always protected, never trimmed.
    pub is_system: bool,
}

/// Whether a process is a Windows system process (AppGrouper.IsSystemApp).
pub fn is_system_app(process: &ProcessEntry) -> bool {
    trim::is_system_process(process)
        || SYSTEM_NAMES
            .iter()
            .any(|name| eq_ignore_case(name, &process.name))
}

/// The processes grouped by name, largest first then by name, filtered by part of the name (any case) and without this
/// app (AppGrouper.Group).
pub fn group(
    processes: &[ProcessEntry],
    filter: Option<&str>,
    top: i32,
    own_name: Option<&str>,
) -> Vec<AppGroup> {
    let text = fold_case(filter.unwrap_or("").trim());
    let own = own_name.and_then(normalize_process_name);

    // GroupBy: in order of first appearance, keyed by the first instance's normalized name
    let mut groups: Vec<(String, Vec<&ProcessEntry>)> = Vec::new();
    for process in processes
        .iter()
        .filter(|process| process.id != 0 && !process.name.is_empty())
    {
        let key = normalize_process_name(&process.name).unwrap_or_default();
        match groups
            .iter_mut()
            .find(|(known, _)| eq_ignore_case(known, &key))
        {
            Some((_, instances)) => instances.push(process),
            None => groups.push((key, vec![process])),
        }
    }

    let mut result: Vec<AppGroup> = groups
        .into_iter()
        .filter(|(key, _)| {
            !key.is_empty() && !own.as_deref().is_some_and(|own| eq_ignore_case(key, own))
        })
        .map(|(key, instances)| create_group(key, &instances))
        .filter(|group| text.is_empty() || fold_case(&group.display_name).contains(&text))
        .collect();
    result.sort_by(|a, b| {
        b.bytes
            .cmp(&a.bytes)
            .then_with(|| cmp_ignore_case(&a.name, &b.name))
    });
    result.truncate(top.max(0) as usize);
    result
}

/// Whether an app is in the exclusion list, in any case, with or without ".exe" (AppGrouper.IsExcluded).
pub fn is_excluded(name: Option<&str>, exclusion_list: Option<&[String]>) -> bool {
    let Some(key) = name.and_then(normalize_process_name) else {
        return false;
    };
    exclusion_list.is_some_and(|list| {
        list.iter().any(|item| {
            normalize_process_name(item).is_some_and(|item| eq_ignore_case(&item, &key))
        })
    })
}

/// The instances of an app to trim, largest first: not the system processes and not the ones in use; also how many
/// were left out because they are in use (AppGrouper.SelectInstancesToTrim).
pub fn select_instances_to_trim<'a>(
    processes: &'a [ProcessEntry],
    name: Option<&str>,
    in_use_ids: &HashSet<i32>,
) -> (Vec<&'a ProcessEntry>, i32) {
    let Some(key) = name.and_then(normalize_process_name) else {
        return (Vec::new(), 0);
    };
    let mut instances: Vec<&ProcessEntry> = processes
        .iter()
        .filter(|process| {
            normalize_process_name(&process.name).is_some_and(|name| eq_ignore_case(&name, &key))
                && !is_system_app(process)
        })
        .collect();
    instances.sort_by(|a, b| b.working_set.cmp(&a.working_set).then(a.id.cmp(&b.id)));
    let mut in_use = 0;
    let mut selected = Vec::new();
    for instance in instances {
        if in_use_ids.contains(&instance.id) {
            in_use += 1;
        } else {
            selected.push(instance);
        }
    }
    (selected, in_use)
}

fn create_group(name: String, instances: &[&ProcessEntry]) -> AppGroup {
    let is_private = instances
        .iter()
        .all(|process| process.private_working_set >= 0);
    let bytes = instances
        .iter()
        .map(|process| {
            if is_private {
                process.private_working_set
            } else {
                process.working_set
            }
        })
        .sum();
    // OrderByDescending(...).First(): the first of the largest
    let mut largest = instances[0];
    for process in instances {
        if process.working_set > largest.working_set {
            largest = process;
        }
    }
    AppGroup {
        name,
        display_name: largest.name.clone(),
        count: instances.len() as i32,
        bytes,
        is_private,
        is_system: instances.iter().any(|process| is_system_app(process)),
    }
}

/// How much a manual run could free, in bytes: the working sets it would trim plus the standby memory the selected areas
/// purge (ReclaimableEstimate.Compute). `candidates` None when the working set step is not selected.
pub fn compute_reclaimable(
    candidates: Option<&[TrimCandidate]>,
    areas: u32,
    standby_bytes: i64,
    low_priority_standby_bytes: i64,
) -> i64 {
    let mut total = 0i64;
    if let Some(candidates) = candidates
        && areas & areas::WORKING_SET != 0
    {
        total += candidates
            .iter()
            .filter(|candidate| candidate.decision == TrimDecision::Trim)
            .map(|candidate| candidate.process.working_set.max(0))
            .sum::<i64>();
    }
    if areas & areas::STANDBY_LIST != 0 {
        total += standby_bytes.max(0);
    } else if areas & areas::STANDBY_LIST_LOW_PRIORITY != 0 {
        total += low_priority_standby_bytes.max(0);
    }
    total
}

#[cfg(test)]
mod tests {
    use super::*;

    const MB: i64 = 1024 * 1024;

    fn process(id: i32, name: &str, working_set_mb: i64, private_mb: i64) -> ProcessEntry {
        ProcessEntry {
            id,
            parent_id: 0,
            name: name.into(),
            session_id: 1,
            create_time: 1000 + id as i64,
            cpu_time: 0,
            working_set: working_set_mb * MB,
            private_working_set: if private_mb < 0 { -1 } else { private_mb * MB },
        }
    }

    fn names(groups: &[AppGroup]) -> Vec<&str> {
        groups.iter().map(|group| group.name.as_str()).collect()
    }

    #[test]
    fn group_puts_every_instance_in_one_row_and_sums_the_private_working_set() {
        let processes = [
            process(10, "chrome", 300, 200),
            process(11, "Chrome", 100, 50),
            process(12, "chrome", 80, 30),
            process(20, "notepad", 20, 10),
        ];
        let groups = group(&processes, None, 30, None);
        assert_eq!(groups.len(), 2);
        assert_eq!(groups[0].name, "chrome");
        assert_eq!(groups[0].count, 3);
        assert_eq!(groups[0].bytes, 280 * MB);
        assert!(groups[0].is_private);
        assert_eq!(groups[1].name, "notepad");
    }

    #[test]
    fn group_falls_back_to_the_working_set() {
        let groups = group(
            &[process(10, "app", 300, 200), process(11, "app", 100, -1)],
            None,
            30,
            None,
        );
        assert_eq!(groups[0].bytes, 400 * MB);
        assert!(!groups[0].is_private);
    }

    #[test]
    fn group_sorts_by_memory_descending_and_keeps_the_top() {
        let processes: Vec<_> = (1..=40)
            .map(|i| process(100 + i, &format!("app{i}"), i as i64, -1))
            .collect();
        let groups = group(&processes, None, 30, None);
        assert_eq!(groups.len(), 30);
        assert_eq!(groups[0].name, "app40");
        assert_eq!(groups[29].name, "app11");
    }

    #[test]
    fn group_filter_matches_part_of_the_name_ignoring_case() {
        let processes = [
            process(10, "chrome", 300, -1),
            process(11, "msedge", 200, -1),
            process(12, "Chromium", 50, -1),
        ];
        assert_eq!(
            names(&group(&processes, Some(" CHROM "), 30, None)),
            ["chrome", "chromium"]
        );
    }

    #[test]
    fn group_leaves_out_the_idle_process_and_the_own_app() {
        let processes = [
            process(0, "System Idle Process", 0, -1),
            process(10, "RamSweep", 80, -1),
            process(11, "other", 20, -1),
        ];
        assert_eq!(
            names(&group(&processes, None, 30, Some("RamSweep"))),
            ["other"]
        );
    }

    #[test]
    fn group_marks_windows_system_processes() {
        for (id, name) in [
            (4, "System"),
            (60, "Memory Compression"),
            (61, "Registry"),
            (62, "csrss"),
            (63, "lsass"),
            (64, "wininit"),
        ] {
            let groups = group(
                &[process(id, name, 50, -1), process(99, "chrome", 40, -1)],
                None,
                30,
                None,
            );
            assert!(
                groups
                    .iter()
                    .find(|group| group.display_name == name)
                    .unwrap()
                    .is_system
            );
        }
        assert!(!group(&[process(10, "chrome", 40, -1)], None, 30, None)[0].is_system);
    }

    #[test]
    fn select_instances_to_trim_cases() {
        let processes = [
            process(10, "chrome", 300, -1),
            process(11, "chrome", 200, -1),
            process(12, "chrome", 100, -1),
            process(20, "other", 500, -1),
        ];
        let (selected, in_use) =
            select_instances_to_trim(&processes, Some("Chrome.exe"), &HashSet::from([11]));
        assert_eq!(
            selected
                .iter()
                .map(|process| process.id)
                .collect::<Vec<_>>(),
            [10, 12]
        );
        assert_eq!(in_use, 1);

        let system = [
            process(4, "System", 100, -1),
            process(10, "lsass", 100, -1),
            process(11, "Memory Compression", 100, -1),
        ];
        for name in ["lsass", "System", "memory compression"] {
            assert!(
                select_instances_to_trim(&system, Some(name), &HashSet::new())
                    .0
                    .is_empty()
            );
        }
        for name in [None, Some(""), Some("   ")] {
            assert_eq!(
                select_instances_to_trim(&[process(10, "chrome", 100, -1)], name, &HashSet::new()),
                (Vec::new(), 0)
            );
        }
    }

    fn candidates() -> Vec<TrimCandidate> {
        [
            (10, "a", 300, TrimDecision::Trim),
            (11, "b", 200, TrimDecision::Excluded),
            (12, "c", 100, TrimDecision::Trim),
        ]
        .into_iter()
        .map(|(id, name, mb, decision)| TrimCandidate {
            process: process(id, name, mb, -1),
            decision,
        })
        .collect()
    }

    #[test]
    fn compute_reclaimable_cases() {
        let candidates = candidates();
        assert_eq!(
            compute_reclaimable(Some(&candidates), areas::WORKING_SET, 0, 0),
            400 * MB
        );
        assert_eq!(
            compute_reclaimable(
                Some(&candidates),
                areas::SYSTEM_FILE_CACHE,
                1000 * MB,
                100 * MB
            ),
            0
        );
        assert_eq!(
            compute_reclaimable(None, areas::STANDBY_LIST, 1000 * MB, 100 * MB),
            1000 * MB
        );
        assert_eq!(
            compute_reclaimable(None, areas::STANDBY_LIST_LOW_PRIORITY, 1000 * MB, 100 * MB),
            100 * MB
        );
        let both = areas::STANDBY_LIST | areas::STANDBY_LIST_LOW_PRIORITY | areas::WORKING_SET;
        assert_eq!(
            compute_reclaimable(Some(&candidates), both, 1000 * MB, 100 * MB),
            1400 * MB
        );
        assert_eq!(compute_reclaimable(None, areas::STANDBY_LIST, -5, -5), 0);
    }

    #[test]
    fn is_excluded_ignores_case_and_extension() {
        let list = vec!["chrome".to_string(), "Notepad.exe".to_string()];
        for (name, expected) in [
            (Some("chrome.exe"), true),
            (Some("CHROME"), true),
            (Some(" chrome "), true),
            (Some("firefox"), false),
            (Some(""), false),
            (None, false),
        ] {
            assert_eq!(is_excluded(name, Some(&list)), expected, "{name:?}");
        }
        assert!(is_excluded(Some("notepad"), Some(&list)));
        assert!(!is_excluded(Some("chrome"), Some(&[])));
        assert!(!is_excluded(Some("chrome"), None));
    }
}
