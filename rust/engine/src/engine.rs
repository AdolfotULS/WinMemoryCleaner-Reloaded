//! The optimization itself (ComputerService: Optimize, the working set step, TrimApp, the dry run report and the
//! reclaimable estimate), on top of the memory operations (optimizer) and the process policy (trim, protection).

use crate::{
    activity, apps,
    memory::MemoryReader,
    optimizer, protection,
    settings::{Settings, now_ticks},
    snapshot,
    trim::{self, TrimCandidate, TrimContext, TrimRecord},
    types::{Memory, ProcessEntry, ProcessKey, Reason, TrimDecision, areas},
};
use std::{
    collections::HashMap,
    sync::{Mutex, MutexGuard, PoisonError, TryLockError},
    time::Instant,
};

const TICKS_PER_MINUTE: i64 = 600_000_000;

/// What TrimApp did (AppTrimResult).
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct AppTrimResult {
    pub trimmed: i32,
    pub in_use: i32,
    pub failed: i32,
}

/// A step that failed, for the log: the area and the error.
pub type StepError = (u32, String);

/// The engine of one process: its memory reader, its trim history and one optimization at a time.
#[derive(Default)]
pub struct Engine {
    reader: Mutex<MemoryReader>,
    // Processes trimmed recently (every run shares it), see trim::is_recently_trimmed
    history: Mutex<HashMap<ProcessKey, TrimRecord>>,
    running: Mutex<()>,
}

fn lock<T>(mutex: &Mutex<T>) -> MutexGuard<'_, T> {
    // A panic aborts this process (panic = "abort"), so a poisoned lock can only be seen in tests
    mutex.lock().unwrap_or_else(PoisonError::into_inner)
}

impl Engine {
    /// The memory state now (the Memory property).
    pub fn memory(&self) -> Memory {
        let processes = snapshot::take();
        lock(&self.reader).read(&processes)
    }

    /// The memory state with a snapshot the caller already took.
    pub fn memory_with(&self, processes: &[ProcessEntry]) -> Memory {
        lock(&self.reader).read(processes)
    }

    /// Whether an optimization is running now.
    pub fn is_running(&self) -> bool {
        self.running.try_lock().is_err()
    }

    /// Optimizes the areas, in the order of optimizer::optimization_steps, and then the engine's own memory. Stops between
    /// steps (and between processes in the working set step) once `cancelled` says so; a step already running goes on.
    /// `progress` gets the step number from 1 and the translation key of its name ("GarbageCollector" last).
    /// One optimization at a time: with `wait` it waits for the one running, otherwise it is ignored (None), as the app
    /// ignored a request made while another one ran. Returns the steps that failed.
    pub fn optimize(
        &self,
        reason: Reason,
        selected: u32,
        wait: bool,
        cancelled: &dyn Fn() -> bool,
        progress: &mut dyn FnMut(u8, &str),
    ) -> Option<Vec<StepError>> {
        let mut errors = Vec::new();
        if selected == areas::NONE {
            return Some(errors);
        }
        let _running = if wait {
            lock(&self.running)
        } else {
            match self.running.try_lock() {
                Ok(guard) => guard,
                Err(TryLockError::Poisoned(poisoned)) => poisoned.into_inner(),
                Err(TryLockError::WouldBlock) => return None,
            }
        };
        let mut value = 0u8;

        for area in optimizer::optimization_steps(selected, reason) {
            if cancelled() {
                break;
            }
            value = value.wrapping_add(1);
            progress(value, optimizer::step_text_key(area));

            let result = optimizer::optimize_area(area)
                .unwrap_or_else(|| self.optimize_working_set(reason, cancelled));
            if let Err(error) = result {
                errors.push((area, error.trim().to_string()));
            }
        }

        // The garbage collector step of the app: here only the engine's own working set
        value = value.wrapping_add(1);
        progress(value, "GarbageCollector");
        release_own_memory();

        Some(errors)
    }

    /// Plans the working set step (CreateTrimContext and TrimPlanner.Plan): the candidates, and whether the idle filter
    /// applied. Manual runs only honor the exclusion list; automatic runs also skip other sessions, the apps in use,
    /// recent trims and, while there is activity history and memory is not critically low, busy processes.
    fn plan(
        &self,
        settings: &Settings,
        reason: Reason,
        processes: &[ProcessEntry],
        now: i64,
    ) -> (Vec<TrimCandidate>, bool) {
        let is_automatic = reason != Reason::Manual;
        let history = self.trim_history(now);
        let minimum = i64::from(settings.auto_optimization_idle_minutes) * TICKS_PER_MINUTE;
        let is_idle = |key| activity::current().is_idle(key, now, minimum);
        let mut context = TrimContext::new(is_automatic, now);
        context.excluded_names = exclusion_list_snapshot(settings);

        if is_automatic {
            context.own_session_id = protection::get_own_session_id();
            context.history = Some(&history);
            if settings.exclude_foreground_app {
                context.protected = protection::get_protected_processes(processes);
            }
            if settings.auto_optimization_idle_minutes > 0
                && activity::current().is_active(now)
                && !crate::policy::has_low_available_memory(Some(&self.memory_with(processes)))
            {
                context.is_idle = Some(&is_idle);
            }
        }
        (trim::plan(processes, &context), context.is_idle.is_some())
    }

    /// The working set step (OptimizeWorkingSet): automatic runs, and manual ones with an exclusion list, trim process by
    /// process with the planner's rules and a time budget; a manual run without one empties every working set at once.
    fn optimize_working_set(
        &self,
        reason: Reason,
        cancelled: &dyn Fn() -> bool,
    ) -> Result<(), String> {
        let settings = Settings::load();
        let is_automatic = reason != Reason::Manual;
        if !is_automatic && settings.process_exclusion_list.is_empty() {
            return optimizer::empty_working_sets();
        }

        let access = optimizer::trim_process_access();
        optimizer::require_privilege(optimizer::SE_DEBUG)?;
        let now = now_ticks();
        let processes = snapshot::take();
        let (mut candidates, _) = self.plan(&settings, reason, &processes, now);
        let budget = trim::get_budget(is_automatic);
        // The budget counts from here, not from the start of the optimization
        let started = Instant::now();
        let mut errors = Vec::new();

        for index in 0..candidates.len() {
            if candidates[index].decision != TrimDecision::Trim {
                continue;
            }
            if cancelled() {
                break;
            }
            if started.elapsed() >= budget {
                trim::cut_by_budget(&mut candidates, index as i32);
                break;
            }
            // Access denied: protected process. Invalid parameter: it exited after the snapshot
            if let Err((code, message)) = self.trim(&candidates[index].process, access, now)
                && code != optimizer::ERROR_ACCESS_DENIED
                && code != optimizer::ERROR_INVALID_PARAMETER
            {
                errors.push(format!(
                    "{}: {}",
                    candidates[index].process.name,
                    message.trim()
                ));
            }
        }

        if errors.is_empty() {
            Ok(())
        } else {
            Err(errors.join(" | "))
        }
    }

    /// Trims one process and remembers it (TrimProcess, RecordTrim); Ok(false) when its process ID was reused.
    fn trim(&self, process: &ProcessEntry, access: u32, now: i64) -> Result<bool, (i32, String)> {
        let trimmed = optimizer::trim_process(process, access)?;
        // Without a start time a reused ID could be taken for the same process
        if trimmed && process.create_time != 0 {
            lock(&self.history).insert(
                process.key(),
                TrimRecord {
                    time: now,
                    working_set: process.working_set,
                },
            );
        }
        Ok(trimmed)
    }

    /// A copy of the recent trims, forgetting the ones older than the retrim window (GetTrimHistory).
    fn trim_history(&self, now: i64) -> HashMap<ProcessKey, TrimRecord> {
        let mut history = lock(&self.history);
        history.retain(|_, record| now - record.time < trim::RETRIM_WINDOW && now >= record.time);
        history.clone()
    }

    /// Trims every instance of an app except the ones in use (TrimApp). A manual action: the exclusion list still
    /// protects the app, but nothing else does.
    pub fn trim_app(&self, process_name: &str) -> Result<AppTrimResult, String> {
        let mut result = AppTrimResult::default();
        optimizer::require_privilege(optimizer::SE_DEBUG)?;
        let settings = Settings::load();
        let now = now_ticks();
        let processes = snapshot::take();
        let in_use = protection::get_in_use_process_ids(&processes, activity::current(), now);

        // A protected app is never trimmed, whoever asks
        if apps::is_excluded(Some(process_name), Some(&settings.process_exclusion_list)) {
            return Ok(result);
        }

        let (targets, in_use_count) =
            apps::select_instances_to_trim(&processes, Some(process_name), &in_use);
        let access = optimizer::trim_process_access();
        result.in_use = in_use_count;
        for target in targets {
            match self.trim(target, access, now) {
                Ok(true) => result.trimmed += 1,
                Ok(false) => {}
                Err(_) => result.failed += 1,
            }
        }
        Ok(result)
    }

    /// Estimates how much memory a manual optimization with these areas could free (GetReclaimableBytes). Never fails.
    pub fn reclaimable_bytes(&self, selected: u32, standby_bytes: i64) -> i64 {
        let candidates = (selected & areas::WORKING_SET != 0).then(|| {
            let processes = snapshot::take();
            self.plan(&Settings::load(), Reason::Manual, &processes, now_ticks())
                .0
        });
        let low_priority = lock(&self.reader).low_priority_standby_bytes();
        apps::compute_reclaimable(candidates.as_deref(), selected, standby_bytes, low_priority)
    }

    /// Describes what an optimization would do, without changing anything (GetDryRunReport). English, for the log.
    pub fn dry_run_report(&self, reason: Reason, selected: u32) -> String {
        let settings = Settings::load();
        let is_automatic = reason != Reason::Manual;
        let processes = snapshot::take();
        let memory = self.memory_with(&processes);
        let effective = crate::policy::get_memory_areas(&settings, reason, selected, Some(&memory));
        let mut lines = vec![
            format!(
                "Dry run ({} optimization): nothing is changed.",
                if is_automatic { "automatic" } else { "manual" }
            ),
            format!("Selected areas: {}", areas::names(selected)),
        ];
        let steps: Vec<String> = optimizer::optimization_steps(effective, reason)
            .into_iter()
            .map(areas::names)
            .collect();
        lines.push(format!(
            "Areas that would run, in order: {}",
            if steps.is_empty() {
                "none".to_string()
            } else {
                steps.join(", ")
            }
        ));

        if effective & areas::WORKING_SET != 0 {
            if !is_automatic && settings.process_exclusion_list.is_empty() {
                lines.push(
                    "Working set: every process at once (system-wide), there is no exclusion list."
                        .into(),
                );
            } else {
                let (candidates, idle_filter) =
                    self.plan(&settings, reason, &processes, now_ticks());
                if is_automatic && !idle_filter {
                    lines.push("Idle filter: not applied (off, memory critically low, or no activity history in this process).".into());
                }
                lines.push(format!(
                    "Working set: the trim stops after {} s; processes still waiting then are skipped (budget).",
                    trim::get_budget(is_automatic).as_secs()
                ));
                lines.push(format!(
                    "{:<16} {:>10}  {}",
                    "Decision", "Working set", "Process"
                ));
                for candidate in &candidates {
                    lines.push(format!(
                        "{:<16} {:>7.1} MB  {} ({})",
                        format!("{:?}", candidate.decision),
                        candidate.process.working_set as f64 / 1_048_576.0,
                        candidate.process.name,
                        candidate.process.id
                    ));
                }
                // The summary ends the report without a line break, as in the app
                return lines.join("\r\n") + "\r\n" + &format_trim_summary(&candidates);
            }
        }
        lines.join("\r\n") + "\r\n"
    }
}

/// How many processes got each decision, in the enum's order, e.g. "Trim: 12, Protected: 4" (FormatTrimSummary).
pub fn format_trim_summary(candidates: &[TrimCandidate]) -> String {
    let mut counts: Vec<(TrimDecision, usize)> = Vec::new();
    for candidate in candidates {
        match counts
            .iter_mut()
            .find(|(decision, _)| *decision == candidate.decision)
        {
            Some((_, count)) => *count += 1,
            None => counts.push((candidate.decision, 1)),
        }
    }
    counts.sort_by_key(|(decision, _)| *decision as u8);
    counts
        .iter()
        .map(|(decision, count)| format!("{decision:?}: {count}"))
        .collect::<Vec<_>>()
        .join(", ")
}

/// The exclusion list with and without ".exe" (GetProcessExclusionListSnapshot).
pub fn exclusion_list_snapshot(settings: &Settings) -> Vec<String> {
    let mut names = Vec::new();
    for name in &settings.process_exclusion_list {
        let name = name.trim();
        if name.is_empty() {
            continue;
        }
        names.push(name.to_string());
        let cut = name.len().wrapping_sub(4);
        if name.len() >= 4 && name.is_char_boundary(cut) && name[cut..].eq_ignore_ascii_case(".exe")
        {
            names.push(name[..cut].to_string());
        } else {
            names.push(format!("{name}.exe"));
        }
    }
    names
}

/// Empties the engine's own working set (the end of App.ReleaseMemory).
fn release_own_memory() {
    use windows_sys::Win32::System::{
        ProcessStatus::EmptyWorkingSet, Threading::GetCurrentProcess,
    };
    // SAFETY: the pseudo handle of this process needs no closing.
    unsafe {
        EmptyWorkingSet(GetCurrentProcess());
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn candidate(decision: TrimDecision) -> TrimCandidate {
        TrimCandidate {
            process: ProcessEntry {
                id: 1,
                parent_id: 0,
                name: "a".into(),
                session_id: 1,
                create_time: 0,
                cpu_time: 0,
                working_set: 0,
                private_working_set: -1,
            },
            decision,
        }
    }

    #[test]
    fn summary_counts_each_decision_in_enum_order() {
        let candidates = [
            candidate(TrimDecision::Protected),
            candidate(TrimDecision::Trim),
            candidate(TrimDecision::Protected),
        ];
        assert_eq!(format_trim_summary(&candidates), "Trim: 1, Protected: 2");
        assert_eq!(format_trim_summary(&[]), "");
    }

    #[test]
    fn exclusion_list_has_both_names() {
        let settings = Settings {
            process_exclusion_list: vec!["chrome".into(), "game.exe".into()],
            ..Settings::default()
        };
        assert_eq!(
            exclusion_list_snapshot(&settings),
            ["chrome", "chrome.exe", "game.exe", "game"]
        );
    }

    #[test]
    fn nothing_to_optimize_runs_nothing() {
        let mut steps = 0;
        let errors = Engine::default().optimize(
            Reason::Manual,
            areas::NONE,
            true,
            &|| false,
            &mut |_, _| steps += 1,
        );
        assert_eq!(errors, Some(Vec::new()));
        assert_eq!(steps, 0);
    }

    #[test]
    fn a_cancelled_run_only_releases_its_own_memory() {
        let mut keys = Vec::new();
        Engine::default().optimize(Reason::Manual, areas::ALL, true, &|| true, &mut |_, key| {
            keys.push(key.to_string())
        });
        assert_eq!(keys, ["GarbageCollector"]);
    }

    #[test]
    fn a_run_while_another_runs_is_ignored_unless_it_waits() {
        let engine = Engine::default();
        let _running = engine.running.lock();
        assert!(engine.is_running());
        assert_eq!(
            engine.optimize(
                Reason::Schedule,
                areas::ALL,
                false,
                &|| true,
                &mut |_, _| {}
            ),
            None
        );
    }

    #[test]
    fn dry_run_reports_without_changing_anything() {
        let report = Engine::default().dry_run_report(Reason::Manual, areas::STANDBY_LIST);
        assert!(report.starts_with(
            "Dry run (manual optimization): nothing is changed.\r\nSelected areas: StandbyList\r\n"
        ));
    }
}
