# Engineering rules

Rules the optimization engine must keep. Each one exists because breaking it froze or stuttered someone's PC. A change that breaks one needs a reason in the pull request and a test that shows the new behavior.

## Automatic optimizations

1. **Working set last.** Purges run before the working set is trimmed (`ComputerService.GetOptimizationSteps`). Trimmed pages go to the standby list; purging it afterwards throws them away and the app reads them back from disk.
2. **Safe mode by default.** Automatic runs never flush the modified page list or the registry cache and never combine pages, and use the low-priority standby purge unless memory is almost full: less than 512 MB available or 95% in use (`OptimizationPolicy.GetMemoryAreas`). Manual runs use every selected area.
3. **Apps in use are never trimmed.** Foreground app (Store apps through their `CoreWindow`), visible windows, apps playing audio, apps focused in the last 2 minutes, apps started in the last 3 minutes, their parent chain and same-name helpers (`ProcessProtection`). The Windows service can't see the desktop: it uses the list the app publishes, and without a fresh list it clears only caches.
4. **Only idle apps, a few at a time.** Automatic runs trim apps idle for the set time, skip other users' sessions and apps trimmed in the last 10 minutes (unless they grew past 1.5 times their size before that trim), go largest first and stop after 3 seconds (`TrimPlanner`). Manual runs stop after 10 seconds.
5. **No empty or useless runs.** A run with nothing left to do doesn't count and doesn't move the timestamps. Memory-usage runs back off after runs that free less than 64 MB (up to 4 times), except under severe pressure. Trimming waits while hard faults are at 1500 pages/s or more.
6. **Stay out of the way.** Nothing runs while a full-screen app, game or presentation is active or while paused, and no Windows notification shows then or during Focus Assist.
7. **Same code for `/DryRun` and the real run.** Both go through `ComputerService.CreateTrimContext` and `TrimPlanner.Plan`. A new skip reason goes in the planner, never only in the loop.

## Changing other processes

8. **Undo exactly what was done.** Efficiency mode restores a process only if it still has the value RamSweep set: `NORMAL` priority only if it is still `BELOW_NORMAL`; EcoQoS with `ControlMask = 0, StateMask = 0` (never `ControlMask = EXECUTION_SPEED, StateMask = 0`, which forces high QoS); memory priority to its previous value. When a process's own throttling state can't be read, EcoQoS is not touched.
9. **Never lose a change.** Every demotion is stored (`HKCU\SOFTWARE\RamSweep\DemotedProcesses`) and restored when the app calms down, comes into use, the user steps away, the option is turned off, at sign-out, at exit and at the next start.
10. **Process identity is PID plus start time.** Check it before changing a process, so a reused PID is never touched.

## Code

11. **Every Win32 and COM call fails safe.** Catch, log at `Debug`, continue. Nothing may escape into the monitor loop or the service timer.
12. **No slow work on the UI thread.** Snapshots, service queries and file writes run on the thread pool; results come back through the dispatcher.
13. **Decisions are pure functions with tests.** Thresholds and rules live in static methods and each has NUnit tests.
14. **Every new text is translated.** A key in `Model/Localization.cs` and in all 32 files under `Resources/Localization`, lowercase like the others, with German nouns capitalized.
15. **Build clean.** `dotnet build src/RamSweep.sln -c Release` with 0 warnings, and the tests green (`--where "cat != Integration"`). In `rust/`, clippy with `-D warnings` and `cargo test` green.
16. **The window and the tray run the same engine rules.** The tray (`rust/tray`, built into `RamSweep.exe`) runs the automatic optimizations; a rule above changes in both the C# code and `rust/engine`, with tests on both sides.
