using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Threading;

#pragma warning disable CS1591 // Missing XML comment for publicly visible type or member

namespace RamSweep.Test
{
    /// <summary>
    /// Low memory signal, away-time maintenance and background efficiency mode.
    /// </summary>
    public static class PressureIdleEcoTests
    {
        private static readonly DateTime Now = new DateTime(2026, 12, 16, 12, 0, 0, DateTimeKind.Utc);

        private static ProcessEntry Process(int id, string name, int sessionId = 1, long createTime = 1000, long cpuTime = 0)
        {
            return new ProcessEntry(id, 0, name, sessionId, createTime, cpuTime, 100L * 1024 * 1024);
        }

        #region Memory pressure

        [TestFixture]
        public class MemoryPressureTests
        {
            private int _autoOptimizationInterval;
            private int _autoOptimizationMemoryUsage;
            private bool _skipAutoOptimizationOnFullScreen;

            [SetUp]
            public void SetUp()
            {
                _autoOptimizationInterval = Settings.AutoOptimizationInterval;
                _autoOptimizationMemoryUsage = Settings.AutoOptimizationMemoryUsage;
                _skipAutoOptimizationOnFullScreen = Settings.SkipAutoOptimizationOnFullScreen;

                Settings.AutoOptimizationInterval = 0;
                Settings.AutoOptimizationMemoryUsage = 30;
                Settings.SkipAutoOptimizationOnFullScreen = false;
                OptimizationPolicy.ResetLowGainRuns();
            }

            [TearDown]
            public void TearDown()
            {
                Settings.AutoOptimizationInterval = _autoOptimizationInterval;
                Settings.AutoOptimizationMemoryUsage = _autoOptimizationMemoryUsage;
                Settings.SkipAutoOptimizationOnFullScreen = _skipAutoOptimizationOnFullScreen;
                OptimizationPolicy.ResetLowGainRuns();
            }

            private static bool ShouldEvaluate(DateTime? lastEvaluationUtc, DateTime nowUtc, int threshold, DateTimeOffset lastByMemoryUsage, DateTimeOffset now, int lowGainRuns = 0, bool severe = false, bool paused = false)
            {
                return MemoryPressureSignal.ShouldEvaluate(lastEvaluationUtc, nowUtc, threshold, lastByMemoryUsage, now, lowGainRuns, () => severe, () => paused);
            }

            [Test]
            public void ShouldEvaluate_MemoryUsageTriggerOff_IsFalse()
            {
                Assert.IsFalse(ShouldEvaluate(null, Now, 0, DateTimeOffset.Now.AddHours(-1), DateTimeOffset.Now));
            }

            [Test]
            public void ShouldEvaluate_ThrottlesToOnceEveryTwoSeconds()
            {
                var lastRun = DateTimeOffset.Now.AddHours(-1);

                Assert.IsTrue(ShouldEvaluate(null, Now, 30, lastRun, DateTimeOffset.Now));
                Assert.IsFalse(ShouldEvaluate(Now, Now.AddSeconds(1.9), 30, lastRun, DateTimeOffset.Now));
                Assert.IsTrue(ShouldEvaluate(Now, Now.AddSeconds(2), 30, lastRun, DateTimeOffset.Now));
            }

            [Test]
            public void ShouldEvaluate_ClockMovedBack_IsNotThrottled()
            {
                Assert.IsTrue(ShouldEvaluate(Now, Now.AddMinutes(-10), 30, DateTimeOffset.Now.AddHours(-1), DateTimeOffset.Now));
            }

            [Test]
            public void ShouldEvaluate_WithinTheCooldown_IsFalse()
            {
                var now = DateTimeOffset.Now;

                Assert.IsFalse(ShouldEvaluate(null, Now, 30, now.AddMinutes(-(Constants.App.AutoOptimizationMemoryUsageInterval - 1)), now, severe: true));
                Assert.IsTrue(ShouldEvaluate(null, Now, 30, now.AddMinutes(-Constants.App.AutoOptimizationMemoryUsageInterval), now));
            }

            [Test]
            public void ShouldEvaluate_AppliesTheLowGainBackOffUnlessThePressureIsSevere()
            {
                var now = DateTimeOffset.Now;
                var lastRun = now.AddMinutes(-Constants.App.AutoOptimizationMemoryUsageInterval);

                // Two low-gain runs: the cooldown is backed off (x4)
                Assert.IsFalse(ShouldEvaluate(null, Now, 30, lastRun, now, lowGainRuns: 2), "backed off");
                Assert.IsTrue(ShouldEvaluate(null, Now, 30, lastRun, now, lowGainRuns: 2, severe: true), "severe pressure skips the back-off");
                Assert.IsTrue(ShouldEvaluate(null, Now, 30, now.AddMinutes(-4 * Constants.App.AutoOptimizationMemoryUsageInterval), now, lowGainRuns: 2), "the backed off cooldown passed");
            }

            [Test]
            public void ShouldEvaluate_Paused_IsFalse()
            {
                Assert.IsFalse(ShouldEvaluate(null, Now, 30, DateTimeOffset.Now.AddHours(-1), DateTimeOffset.Now, paused: true));
            }

            [Test]
            public void ShouldEvaluate_ReadsTheSeverityAndThePauseOnlyWhenNeeded()
            {
                var now = DateTimeOffset.Now;
                var severityReads = 0;
                var pauseReads = 0;
                Func<bool> severe = () => { severityReads++; return false; };
                Func<bool> paused = () => { pauseReads++; return false; };

                // Trigger off, throttled, within the shortest cooldown: nothing read
                MemoryPressureSignal.ShouldEvaluate(null, Now, 0, now.AddHours(-1), now, 0, severe, paused);
                MemoryPressureSignal.ShouldEvaluate(Now, Now.AddSeconds(1), 30, now.AddHours(-1), now, 0, severe, paused);
                MemoryPressureSignal.ShouldEvaluate(null, Now, 30, now, now, 0, severe, paused);

                Assert.AreEqual(0, severityReads);
                Assert.AreEqual(0, pauseReads);

                // No back-off: the severity is not needed
                Assert.IsTrue(MemoryPressureSignal.ShouldEvaluate(null, Now, 30, now.AddHours(-1), now, 0, severe, paused));
                Assert.AreEqual(0, severityReads);
                Assert.AreEqual(1, pauseReads);
            }

            [Test]
            public void GetDueReason_LowMemorySignal_MeetsTheMemoryUsageCondition()
            {
                var lastRun = DateTimeOffset.Now.AddMinutes(-(Constants.App.AutoOptimizationMemoryUsageInterval + 1));

                // 80% free: not below the 30% trigger on its own
                Assert.IsNull(OptimizationPolicy.GetDueReason(Mocker.CreateLowMemoryUsage(), DateTimeOffset.Now, lastRun, 0));
                Assert.AreEqual(Enums.Memory.Optimization.Reason.LowMemory, OptimizationPolicy.GetDueReason(Mocker.CreateLowMemoryUsage(), DateTimeOffset.Now, lastRun, 0, true));
            }

            [Test]
            public void GetDueReason_LowMemorySignal_KeepsTheCooldownAndTheBackOff()
            {
                // Within the cooldown
                Assert.IsNull(OptimizationPolicy.GetDueReason(Mocker.CreateLowMemoryUsage(), DateTimeOffset.Now, DateTimeOffset.Now, 0, true));

                // Backed off after a low-gain run
                var lastRun = DateTimeOffset.Now.AddMinutes(-(Constants.App.AutoOptimizationMemoryUsageInterval + 1));

                Assert.IsNull(OptimizationPolicy.GetDueReason(Mocker.CreateLowMemoryUsage(), DateTimeOffset.Now, lastRun, 1, true));
            }

            [Test]
            public void GetDueReason_LowMemorySignal_MemoryUsageTriggerOff_IsNotDue()
            {
                Settings.AutoOptimizationMemoryUsage = 0;

                Assert.IsNull(OptimizationPolicy.GetDueReason(Mocker.CreateCriticalMemoryUsage(), DateTimeOffset.Now, DateTimeOffset.Now.AddHours(-1), 0, true));
            }

            [Test]
            public void Wait_CancelledToken_ReturnsCancelled()
            {
                using var signal = MemoryPressureSignal.Create();
                using var cancellation = new CancellationTokenSource();

                cancellation.Cancel();

                Assert.AreEqual(MemoryPressureSignal.WaitResult.Cancelled, signal.Wait(cancellation.Token, TimeSpan.FromSeconds(5)));
                Assert.IsTrue(signal.WaitForPeriod(cancellation.Token, TimeSpan.FromSeconds(5), () => { }));
            }

            [Test]
            public void WaitForPeriod_EndsWhenThePeriodElapses()
            {
                using var signal = MemoryPressureSignal.Create();
                using var cancellation = new CancellationTokenSource();

                var started = DateTime.UtcNow;

                Assert.IsFalse(signal.WaitForPeriod(cancellation.Token, TimeSpan.FromMilliseconds(100), () => { }));
                Assert.Less((DateTime.UtcNow - started).TotalSeconds, 5);
            }

            [Test]
            public void Dispose_Twice_DoesNotThrow()
            {
                var signal = MemoryPressureSignal.Create();

                signal.Dispose();

                Assert.DoesNotThrow(signal.Dispose);
            }
        }

        #endregion

        #region Away-time maintenance

        [TestFixture]
        public class AwayMaintenanceTests
        {
            [TestCase(1000u, 61000u, 60)]
            [TestCase(uint.MaxValue - 999, 1000u, 2)] // GetTickCount wrapped
            [TestCase(5000u, 5000u, 0)]
            public void ComputeIdleTime_HandlesTheTickWrap(uint lastInputTick, uint nowTick, int expectedSeconds)
            {
                Assert.AreEqual(TimeSpan.FromSeconds(expectedSeconds), UserInput.ComputeIdleTime(lastInputTick, nowTick));
            }

            [Test]
            public void HasInputSince_OnlyANewTickIsInput()
            {
                Assert.IsFalse(UserInput.HasInputSince(100, 100));
                Assert.IsFalse(UserInput.HasInputSince(100, null));
                Assert.IsTrue(UserInput.HasInputSince(100, 101));
            }

            [TestCase(25, 50, 30, true)]   // free below the trigger
            [TestCase(30, 50, 30, true)]   // at the trigger
            [TestCase(40, 50, 30, false)]
            [TestCase(40, 85, 30, true)]   // commit
            [TestCase(19, 50, 0, true)]    // trigger off: 20% default
            [TestCase(21, 84, 0, false)]
            public void IsUnderPressure(int free, int commit, int threshold, bool expected)
            {
                Assert.AreEqual(expected, AwayMaintenancePolicy.IsUnderPressure(free, commit, threshold));
            }

            [Test]
            public void IsCoolingDown_ThirtyMinutesAfterTheStart()
            {
                Assert.IsFalse(AwayMaintenancePolicy.IsCoolingDown(null, Now));
                Assert.IsTrue(AwayMaintenancePolicy.IsCoolingDown(Now, Now.AddMinutes(29)));
                Assert.IsFalse(AwayMaintenancePolicy.IsCoolingDown(Now, Now.AddMinutes(30)));
                Assert.IsFalse(AwayMaintenancePolicy.IsCoolingDown(Now, Now.AddMinutes(-5)), "a clock moved back must not block it");
            }

            private static bool IsDue(bool enabled = true, bool paused = false, bool fullScreen = false, double? idleMinutes = 15, int awayMinutes = 10, int free = 10, int commit = 50, int threshold = 30, DateTime? lastRun = null)
            {
                return AwayMaintenancePolicy.IsDue(enabled, paused, fullScreen, idleMinutes.HasValue ? TimeSpan.FromMinutes(idleMinutes.Value) : (TimeSpan?)null, awayMinutes, free, commit, threshold, lastRun, Now);
            }

            [Test]
            public void IsDue_AwayUnderPressure()
            {
                Assert.IsTrue(IsDue());
            }

            [Test]
            public void IsDue_NeedsEveryCondition()
            {
                Assert.IsFalse(IsDue(enabled: false), "off");
                Assert.IsFalse(IsDue(paused: true), "paused");
                Assert.IsFalse(IsDue(fullScreen: true), "fullscreen");
                Assert.IsFalse(IsDue(idleMinutes: null), "input unknown");
                Assert.IsFalse(IsDue(idleMinutes: 9.9), "not away yet");
                Assert.IsFalse(IsDue(free: 60), "no pressure");
                Assert.IsFalse(IsDue(lastRun: Now.AddMinutes(-10)), "cooldown");
                Assert.IsTrue(IsDue(lastRun: Now.AddMinutes(-31)));
            }

            [Test]
            public void IsDue_AwayMinutesBelowTheMinimum_UseTheMinimum()
            {
                Assert.IsFalse(IsDue(idleMinutes: 0.5, awayMinutes: 0));
                Assert.IsTrue(IsDue(idleMinutes: 1, awayMinutes: 0));
            }

            [Test]
            public void Areas_NeverIncludeTheFullStandbyListOrUnsafeLists()
            {
                const Enums.Memory.Areas forbidden = Enums.Memory.Areas.StandbyList | Enums.Memory.Areas.ModifiedPageList | Enums.Memory.Areas.RegistryCache | Enums.Memory.Areas.ModifiedFileCache | Enums.Memory.Areas.SystemFileCache;

                Assert.AreEqual(Enums.Memory.Areas.None, AwayMaintenancePolicy.Areas & forbidden);
                Assert.AreEqual(AwayMaintenancePolicy.Areas, AwayMaintenancePolicy.GetAreas(true, true, true, false, false));
            }

            [Test]
            public void GetAreas_DropsWhatTheSystemCannotDoAndTheDeferredWorkingSet()
            {
                Assert.AreEqual(Enums.Memory.Areas.StandbyListLowPriority | Enums.Memory.Areas.CombinedPageList, AwayMaintenancePolicy.GetAreas(true, true, true, true, false));
                Assert.AreEqual(Enums.Memory.Areas.StandbyListLowPriority | Enums.Memory.Areas.WorkingSet, AwayMaintenancePolicy.GetAreas(true, true, false, false, false));
                Assert.AreEqual(Enums.Memory.Areas.None, AwayMaintenancePolicy.GetAreas(false, false, false, false, false));
            }

            [Test]
            public void GetAreas_SafeMode_NeverFlushesTheCombinedPageList()
            {
                var areas = AwayMaintenancePolicy.GetAreas(true, true, true, false, true);

                Assert.AreEqual(Enums.Memory.Areas.None, areas & OptimizationPolicy.UnsafeAutomaticAreas);
                Assert.AreEqual(Enums.Memory.Areas.StandbyListLowPriority | Enums.Memory.Areas.WorkingSet, areas);
            }

            [Test]
            public void CanStart_NotWhileAnotherOptimizationOrTheServiceRuns()
            {
                var serviceReads = 0;

                Assert.IsTrue(AwayMaintenancePolicy.CanStart(false, () => { serviceReads++; return false; }));
                Assert.IsFalse(AwayMaintenancePolicy.CanStart(false, () => true), "the service runs the automatic optimizations");
                Assert.IsFalse(AwayMaintenancePolicy.CanStart(true, () => { serviceReads++; return false; }), "another optimization runs");
                Assert.AreEqual(1, serviceReads, "the service state is read only when no optimization runs");
            }

            [Test]
            public void Steps_AwayRunsTheCombinedPageListLast()
            {
                var service = new ComputerService();

                var away = service.GetOptimizationSteps(AwayMaintenancePolicy.Areas, Enums.Memory.Optimization.Reason.Away).Select(step => step.Area).ToArray();
                var automatic = service.GetOptimizationSteps(AwayMaintenancePolicy.Areas, Enums.Memory.Optimization.Reason.LowMemory).Select(step => step.Area).ToArray();

                CollectionAssert.AreEqual(new[] { Enums.Memory.Areas.StandbyListLowPriority, Enums.Memory.Areas.WorkingSet, Enums.Memory.Areas.CombinedPageList }, away);
                CollectionAssert.AreEqual(new[] { Enums.Memory.Areas.StandbyListLowPriority, Enums.Memory.Areas.CombinedPageList, Enums.Memory.Areas.WorkingSet }, automatic);
            }

            [Test]
            public void Optimize_Cancelled_RunsNoStep()
            {
                var service = new ComputerService();
                var steps = new List<string>();

                service.OnOptimizeProgressUpdate += (value, step) => steps.Add(step);

                using var cancellation = new CancellationTokenSource();

                cancellation.Cancel();
                service.Optimize(Enums.Memory.Optimization.Reason.Away, AwayMaintenancePolicy.Areas, cancellation.Token);

                // Only the garbage collector of the app itself
                CollectionAssert.AreEqual(new[] { Localizer.String.GarbageCollector }, steps);
            }

            [Test]
            public void Watcher_CancelsOnInput()
            {
                var tick = 100u;

                using var cancellation = new CancellationTokenSource();
                using (new AwayInputWatcher(100, cancellation, () => Volatile.Read(ref tick)))
                {
                    Thread.Sleep(400);
                    Assert.IsFalse(cancellation.IsCancellationRequested, "no input yet");

                    Volatile.Write(ref tick, 200u);

                    Assert.IsTrue(cancellation.Token.WaitHandle.WaitOne(TimeSpan.FromSeconds(5)), "input must cancel the pass");
                }
            }

            [Test]
            public void Watcher_DisposeStopsWatching()
            {
                var tick = 100u;

                using var cancellation = new CancellationTokenSource();

                new AwayInputWatcher(100, cancellation, () => Volatile.Read(ref tick)).Dispose();

                Volatile.Write(ref tick, 200u);
                Thread.Sleep(400);

                Assert.IsFalse(cancellation.IsCancellationRequested);
            }

            [Test]
            public void AwayReason_HasItsOwnText()
            {
                Assert.AreEqual(Localizer.String.AwayMaintenance, Enums.Memory.Optimization.Reason.Away.GetString());
                Assert.IsFalse(string.IsNullOrWhiteSpace(Localizer.String.AwayMaintenance));
            }
        }

        #endregion

        #region Background efficiency mode

        [TestFixture]
        public class BackgroundEfficiencyPolicyTests
        {
            [Test]
            public void GetCpuPercentage_IsAShareOfTheWholeMachine()
            {
                // 1 s of CPU time in 1 s on 4 processors: 25%
                Assert.AreEqual(25, BackgroundEfficiencyPolicy.GetCpuPercentage(0, TimeSpan.FromSeconds(1).Ticks, TimeSpan.FromSeconds(1), 4), 0.001);
                Assert.AreEqual(0, BackgroundEfficiencyPolicy.GetCpuPercentage(500, 100, TimeSpan.FromSeconds(1), 4));
                Assert.AreEqual(0, BackgroundEfficiencyPolicy.GetCpuPercentage(0, 100, TimeSpan.Zero, 4));
                Assert.AreEqual(100, BackgroundEfficiencyPolicy.GetCpuPercentage(0, TimeSpan.FromSeconds(10).Ticks, TimeSpan.FromSeconds(1), 1));
            }

            [TestCase(30, 25, true)]   // one process at 25%
            [TestCase(30, 24.9, false)]
            [TestCase(35, 12, true)]   // busy machine
            [TestCase(34.9, 12, false)]
            [TestCase(80, 11.9, false)]
            public void ShouldDemote(double total, double process, bool expected)
            {
                Assert.AreEqual(expected, BackgroundEfficiencyPolicy.ShouldDemote(total, process));
            }

            [Test]
            public void ShouldRestore_HysteresisAndMinimumHold()
            {
                Assert.IsFalse(BackgroundEfficiencyPolicy.ShouldRestore(1, TimeSpan.FromSeconds(14), false), "held less than 15 s");
                Assert.IsTrue(BackgroundEfficiencyPolicy.ShouldRestore(3.9, TimeSpan.FromSeconds(15), false));
                Assert.IsFalse(BackgroundEfficiencyPolicy.ShouldRestore(4, TimeSpan.FromMinutes(5), false), "still above 4%");
                Assert.IsFalse(BackgroundEfficiencyPolicy.ShouldRestore(11, TimeSpan.FromMinutes(5), false), "between the restore and demote thresholds");
                Assert.IsTrue(BackgroundEfficiencyPolicy.ShouldRestore(50, TimeSpan.Zero, true), "in use: at once");
            }

            [Test]
            public void IsUserActive_InputWithinAMinute()
            {
                Assert.IsTrue(BackgroundEfficiencyPolicy.IsUserActive(TimeSpan.FromSeconds(59)));
                Assert.IsFalse(BackgroundEfficiencyPolicy.IsUserActive(TimeSpan.FromMinutes(1)));
                Assert.IsFalse(BackgroundEfficiencyPolicy.IsUserActive(null));
            }

            [Test]
            public void IsCandidate_OnlyOrdinaryProcessesOfTheUserSession()
            {
                var excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "keepme" };

                Assert.IsTrue(BackgroundEfficiencyPolicy.IsCandidate(Process(100, "worker"), 1, 50, excluded));
                Assert.IsFalse(BackgroundEfficiencyPolicy.IsCandidate(Process(100, "worker", sessionId: 0), 1, 50, excluded), "service");
                Assert.IsFalse(BackgroundEfficiencyPolicy.IsCandidate(Process(100, "worker", sessionId: 2), 1, 50, excluded), "other user");
                Assert.IsFalse(BackgroundEfficiencyPolicy.IsCandidate(Process(100, "worker"), -1, 50, excluded), "session unknown");
                Assert.IsFalse(BackgroundEfficiencyPolicy.IsCandidate(Process(50, "RamSweep"), 1, 50, excluded), "this app");
                Assert.IsFalse(BackgroundEfficiencyPolicy.IsCandidate(Process(100, "worker", createTime: 0), 1, 50, excluded), "no start time");
                Assert.IsFalse(BackgroundEfficiencyPolicy.IsCandidate(Process(100, "KeepMe"), 1, 50, excluded), "excluded");
                Assert.IsFalse(BackgroundEfficiencyPolicy.IsCandidate(Process(100, "explorer"), 1, 50, excluded), "shell");
                Assert.IsFalse(BackgroundEfficiencyPolicy.IsCandidate(Process(100, "dwm"), 1, 50, excluded), "desktop window manager");
                Assert.IsFalse(BackgroundEfficiencyPolicy.IsCandidate(Process(4, "System"), 1, 50, excluded), "system");
            }

            [Test]
            public void IsRaisedPriority_LeavesChosenPrioritiesAlone()
            {
                Assert.IsTrue(NativeProcessThrottle.IsRaisedPriority(NativeProcessThrottle.HighPriorityClass));
                Assert.IsTrue(NativeProcessThrottle.IsRaisedPriority(NativeProcessThrottle.AboveNormalPriorityClass));
                Assert.IsTrue(NativeProcessThrottle.IsRaisedPriority(NativeProcessThrottle.RealtimePriorityClass));
                Assert.IsFalse(NativeProcessThrottle.IsRaisedPriority(NativeProcessThrottle.NormalPriorityClass));
                Assert.IsFalse(NativeProcessThrottle.IsRaisedPriority(NativeProcessThrottle.BelowNormalPriorityClass));
            }

            [Test]
            public void AccessAttempts_FullQueryFirst_ThenLimited()
            {
                const int set = Constants.Windows.ProcessAccess.SetInformation;

                CollectionAssert.AreEqual(new[] { Constants.Windows.ProcessAccess.QueryInformation | set, Constants.Windows.ProcessAccess.QueryLimitedInformation | set }, NativeProcessThrottle.AccessAttempts);
            }

            [Test]
            public void IsGone_OnlyForAnInvalidProcessId()
            {
                Assert.IsTrue(NativeProcessThrottle.IsGone(87));
                Assert.IsFalse(NativeProcessThrottle.IsGone(5), "access denied: retried");
                Assert.IsFalse(NativeProcessThrottle.IsGone(0));
            }

            [Test]
            public void ShouldSetEfficiencyMode_OnlyWhenThePowerThrottlingIsKnownToBeLeftToWindows()
            {
                Assert.IsTrue(NativeProcessThrottle.ShouldSetEfficiencyMode(false));
                Assert.IsFalse(NativeProcessThrottle.ShouldSetEfficiencyMode(true), "chosen by the process");
                Assert.IsFalse(NativeProcessThrottle.ShouldSetEfficiencyMode(null), "unknown");
            }

            [Test]
            public void IsWindows11OrGreater_UsesTheRealBuild()
            {
                Assert.IsTrue(NativeProcessThrottle.IsWindows11OrGreater(new Version(10, 0, 22000)));
                Assert.IsTrue(NativeProcessThrottle.IsWindows11OrGreater(new Version(10, 0, 26200)));
                Assert.IsFalse(NativeProcessThrottle.IsWindows11OrGreater(new Version(10, 0, 19045)));
                Assert.IsFalse(NativeProcessThrottle.IsWindows11OrGreater(new Version(6, 2, 9200)), "the version a manifest shim reports");
            }

            [Test]
            public void DemotionStore_FormatAndParse_RoundTrip()
            {
                var record = new DemotionRecord("my|app", Now, true, false, true, 3);
                var value = RegistryDemotionStore.Format(new ProcessKey(1234, 5678), record);

                ProcessKey key;
                DemotionRecord parsed;

                Assert.IsTrue(RegistryDemotionStore.TryParse(value.Key, value.Value, out key, out parsed));
                Assert.AreEqual(new ProcessKey(1234, 5678), key);
                Assert.AreEqual("my|app", parsed.Name);
                Assert.AreEqual(Now, parsed.DemotedAt);
                Assert.IsTrue(parsed.PriorityLowered);
                Assert.IsFalse(parsed.EfficiencyModeSet);
                Assert.IsTrue(parsed.MemoryPriorityLowered);
                Assert.AreEqual(3u, parsed.OriginalMemoryPriority);
            }

            [TestCase(null, "1|5|0|x")]
            [TestCase("1234", "1|5|0|x")]
            [TestCase("1234:0", "1|5|0|x")]
            [TestCase("0:5678", "1|5|0|x")]
            [TestCase("x:5678", "1|5|0|x")]
            [TestCase("1234:5678", "")]
            [TestCase("1234:5678", "1|5|0")]
            [TestCase("1234:5678", "a|5|0|x")]
            [TestCase("1234:5678", "1|-1|0|x")]
            [TestCase("1234:5678", "0|5|0|x")]  // nothing changed
            public void DemotionStore_Parse_RejectsInvalidValues(string name, string data)
            {
                ProcessKey key;
                DemotionRecord record;

                Assert.IsFalse(RegistryDemotionStore.TryParse(name, data, out key, out record));
            }
        }

        [TestFixture]
        public class BackgroundEfficiencyTests
        {
            private const int Processors = 4;
            private const int OwnSession = 1;
            private const int OwnProcess = 50;

            private static readonly long OneSecond = TimeSpan.FromSeconds(1).Ticks;

            private FakeThrottle _throttle;
            private BackgroundEfficiency _efficiency;
            private HashSet<int> _inUse;
            private HashSet<string> _excluded;
            private DateTime _now;

            private FakeStore _store;

            [SetUp]
            public void SetUp()
            {
                _throttle = new FakeThrottle();
                _store = new FakeStore();
                _efficiency = new BackgroundEfficiency(_throttle, _store);
                _inUse = new HashSet<int>();
                _excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                _now = Now;
            }

            private void Step(bool enabled, bool userActive, params ProcessEntry[] processes)
            {
                _efficiency.Update(processes, _now, enabled, userActive, () => _inUse, _excluded, OwnSession, OwnProcess, Processors);
                _now = _now.AddSeconds(5);
            }

            // 5 s steps on 4 processors: a CPU time growth of 20 s is 100%, 1 s is 5%
            private static ProcessEntry Busy(int id, string name, long cpuSeconds, long createTime = 1000)
            {
                return Process(id, name, OwnSession, createTime, cpuSeconds * OneSecond);
            }

            [Test]
            public void FirstSample_OnlySetsTheBaseline()
            {
                Step(true, true, Busy(100, "worker", 1000));

                Assert.AreEqual(0, _throttle.Demoted.Count);
            }

            [Test]
            public void BusyBackgroundProcess_IsDemoted_AndCalmOnesAreNot()
            {
                Step(true, true, Busy(100, "worker", 0), Busy(101, "calm", 0));
                Step(true, true, Busy(100, "worker", 6), Busy(101, "calm", 0)); // 30% and 0%

                CollectionAssert.AreEqual(new[] { 100 }, _throttle.Demoted.Select(key => key.Id).ToArray());
                Assert.IsTrue(_efficiency.IsDemoted(new ProcessKey(100, 1000)));
            }

            [Test]
            public void UserAway_RestoresEverything_AndKeepsTheCpuSamples()
            {
                Step(true, true, Busy(100, "worker", 0));
                Step(true, true, Busy(100, "worker", 6));   // demoted (30%)
                Step(true, false, Busy(100, "worker", 12)); // still busy, but the user is away

                CollectionAssert.AreEqual(new[] { 100 }, _throttle.Restored.Select(key => key.Id).ToArray());
                Assert.AreEqual(0, _efficiency.DemotedCount);

                // Back: demoted again at once, the CPU baseline was kept
                Step(true, true, Busy(100, "worker", 18));

                Assert.AreEqual(2, _throttle.Demoted.Count);
            }

            [Test]
            public void RestoreThatCannotOpen_IsRetried_UpToThreeAttempts()
            {
                Step(true, true, Busy(100, "worker", 0));
                Step(true, true, Busy(100, "worker", 6));

                _throttle.FailRestores = true;

                _efficiency.RestoreAll();
                _efficiency.RestoreAll();

                Assert.AreEqual(1, _efficiency.DemotedCount, "kept for a retry");
                Assert.AreEqual(1, _store.Saved.Count, "still stored");

                _efficiency.RestoreAll();

                Assert.AreEqual(3, _throttle.Restored.Count);
                Assert.AreEqual(0, _efficiency.DemotedCount, "given up after three attempts");
                Assert.AreEqual(0, _store.Saved.Count);
            }

            [Test]
            public void RestoreThatCannotOpen_IsRetriedOnTheNextStep()
            {
                Step(true, true, Busy(100, "worker", 0));
                Step(true, true, Busy(100, "worker", 6));

                _throttle.FailRestores = true;
                Step(false, true, Busy(100, "worker", 6));

                Assert.AreEqual(1, _efficiency.DemotedCount);

                _throttle.FailRestores = false;
                Step(false, true, Busy(100, "worker", 6));

                Assert.AreEqual(2, _throttle.Restored.Count);
                Assert.AreEqual(0, _efficiency.DemotedCount);
            }

            [Test]
            public void Demotions_AreStored_AndClearedOnRestore()
            {
                Step(true, true, Busy(100, "worker", 0));

                Assert.AreEqual(0, _store.Saves, "nothing changed, nothing written");

                Step(true, true, Busy(100, "worker", 6));

                CollectionAssert.AreEqual(new[] { new ProcessKey(100, 1000) }, _store.Saved.Select(pair => pair.Key).ToArray());

                _efficiency.RestoreAll(true);

                Assert.AreEqual(0, _store.Saved.Count);
            }

            [Test]
            public void StoredDemotions_OfAPreviousRun_AreRestoredOnStart()
            {
                _store.Saved.Add(new KeyValuePair<ProcessKey, DemotionRecord>(new ProcessKey(100, 1000), new DemotionRecord("worker", Now.AddHours(-1), true, true, false, 0)));

                var efficiency = new BackgroundEfficiency(_throttle, _store);

                efficiency.RestoreAll();

                CollectionAssert.AreEqual(new[] { new ProcessKey(100, 1000) }, _throttle.Restored.ToArray());
                Assert.AreEqual(0, _store.Saved.Count);
                Assert.AreEqual(0, efficiency.DemotedCount);
            }

            [Test]
            public void StoredDemotions_OfAnExitedProcess_AreDropped()
            {
                _store.Saved.Add(new KeyValuePair<ProcessKey, DemotionRecord>(new ProcessKey(100, 1000), new DemotionRecord("worker", Now.AddHours(-1), true, true, false, 0)));

                var efficiency = new BackgroundEfficiency(_throttle, _store);

                efficiency.Update(new[] { Busy(100, "newcomer", 0, createTime: 2000) }, _now, true, true, () => _inUse, _excluded, OwnSession, OwnProcess, Processors);

                Assert.AreEqual(0, _throttle.Restored.Count, "the ID was reused");
                Assert.AreEqual(0, _store.Saved.Count);
            }

            [Test]
            public void UserAway_NothingIsDemoted()
            {
                Step(true, false, Busy(100, "worker", 0));
                Step(true, false, Busy(100, "worker", 10));

                Assert.AreEqual(0, _throttle.Demoted.Count);
            }

            [Test]
            public void ProcessInUse_IsNotDemoted()
            {
                _inUse.Add(100);

                Step(true, true, Busy(100, "worker", 0));
                Step(true, true, Busy(100, "worker", 10));

                Assert.AreEqual(0, _throttle.Demoted.Count);
            }

            [Test]
            public void Demoted_IsRestoredOnlyAfterTheHoldOnceItCalmsDown()
            {
                Step(true, true, Busy(100, "worker", 0));
                Step(true, true, Busy(100, "worker", 6));   // demoted (30%)
                Step(true, true, Busy(100, "worker", 6));   // 0%, held 5 s
                Step(true, true, Busy(100, "worker", 6));   // 0%, held 10 s

                Assert.AreEqual(0, _throttle.Restored.Count, "held less than 15 s");

                Step(true, true, Busy(100, "worker", 6));   // 0%, held 15 s

                CollectionAssert.AreEqual(new[] { 100 }, _throttle.Restored.Select(key => key.Id).ToArray());
                Assert.AreEqual(0, _efficiency.DemotedCount);
            }

            [Test]
            public void Demoted_StaysWhileBetweenTheThresholds()
            {
                Step(true, true, Busy(100, "worker", 0));
                Step(true, true, Busy(100, "worker", 6));   // demoted

                for (var i = 1; i <= 6; i++)
                    Step(true, true, Busy(100, "worker", 6 + i * 2)); // 10%: below the demote threshold, above the restore one

                Assert.AreEqual(0, _throttle.Restored.Count);
                Assert.AreEqual(1, _efficiency.DemotedCount);
            }

            [Test]
            public void Demoted_IsRestoredAtOnceWhenItComesIntoUse()
            {
                Step(true, true, Busy(100, "worker", 0));
                Step(true, true, Busy(100, "worker", 6));

                _inUse.Add(100);

                Step(true, true, Busy(100, "worker", 12)); // still busy, but now in front

                Assert.AreEqual(1, _throttle.Restored.Count);
            }

            [Test]
            public void TurnedOff_RestoresEverything()
            {
                Step(true, true, Busy(100, "worker", 0), Busy(101, "other", 0));
                Step(true, true, Busy(100, "worker", 6), Busy(101, "other", 6));

                Assert.AreEqual(2, _throttle.Demoted.Count);

                Step(false, true, Busy(100, "worker", 12), Busy(101, "other", 12));

                Assert.AreEqual(2, _throttle.Restored.Count);
                Assert.AreEqual(0, _efficiency.DemotedCount);
            }

            [Test]
            public void ReusedProcessId_IsNeitherRestoredNorTakenForTheDemotedOne()
            {
                Step(true, true, Busy(100, "worker", 0));
                Step(true, true, Busy(100, "worker", 6));   // demoted

                // The process exited and its ID was reused by another one (different start time)
                Step(true, true, Busy(100, "newcomer", 0, createTime: 2000));

                Assert.AreEqual(0, _throttle.Restored.Count, "the exited process must not be restored");
                Assert.IsFalse(_efficiency.IsDemoted(new ProcessKey(100, 1000)));
                Assert.IsFalse(_efficiency.IsDemoted(new ProcessKey(100, 2000)));
            }

            [Test]
            public void RestoreAll_RestoresOnlyWhatWasDemoted_AndStopsForGood()
            {
                Step(true, true, Busy(100, "worker", 0), Busy(101, "calm", 0));
                Step(true, true, Busy(100, "worker", 6), Busy(101, "calm", 0));

                _efficiency.RestoreAll(true);

                CollectionAssert.AreEqual(new[] { 100 }, _throttle.Restored.Select(key => key.Id).ToArray());

                Step(true, true, Busy(100, "worker", 12));
                Step(true, true, Busy(100, "worker", 18));

                Assert.AreEqual(1, _throttle.Demoted.Count, "nothing is demoted after the app exits");
            }

            [Test]
            public void NothingChanged_IsNotTracked()
            {
                _throttle.ChangeNothing = true;

                Step(true, true, Busy(100, "worker", 0));
                Step(true, true, Busy(100, "worker", 6));

                Assert.AreEqual(0, _efficiency.DemotedCount);

                _efficiency.RestoreAll();

                Assert.AreEqual(0, _throttle.Restored.Count);
            }

            private sealed class FakeStore : IDemotionStore
            {
                public List<KeyValuePair<ProcessKey, DemotionRecord>> Saved { get; private set; } = new List<KeyValuePair<ProcessKey, DemotionRecord>>();

                public int Saves { get; private set; }

                public IList<KeyValuePair<ProcessKey, DemotionRecord>> Load()
                {
                    return Saved.ToList();
                }

                public void Save(ICollection<KeyValuePair<ProcessKey, DemotionRecord>> demotions)
                {
                    Saves++;
                    Saved = demotions.ToList();
                }
            }

            private sealed class FakeThrottle : IProcessThrottle
            {
                public bool ChangeNothing { get; set; }

                public bool FailRestores { get; set; }

                public List<ProcessKey> Demoted { get; } = new List<ProcessKey>();

                public List<ProcessKey> Restored { get; } = new List<ProcessKey>();

                public DemotionRecord Demote(ProcessEntry process, DateTime now)
                {
                    Demoted.Add(process.Key);

                    return ChangeNothing ? null : new DemotionRecord(process.Name, now, true, true, true, NativeProcessThrottle.NormalMemoryPriority);
                }

                public bool Restore(ProcessKey key, DemotionRecord record)
                {
                    Restored.Add(key);

                    return !FailRestores;
                }
            }
        }

        [TestFixture, Category("Integration"), Explicit("Starts a child process and changes its memory priority. Run only on demand.")]
        public class NativeProcessThrottleIntegrationTests
        {
            [Test]
            public void MemoryPriority_SetsAndReadsBack_OnAChildProcess()
            {
                var startInfo = new System.Diagnostics.ProcessStartInfo("ping.exe", "-n 30 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false };

                using (var child = System.Diagnostics.Process.Start(startInfo))
                {
                    var handle = IntPtr.Zero;

                    try
                    {
                        long creationTime, exitTime, kernelTime, userTime;

                        Assert.IsTrue(NativeMethods.GetProcessTimes(child.Handle, out creationTime, out exitTime, out kernelTime, out userTime));
                        Assert.AreEqual(NativeProcessThrottle.OpenResult.Opened, NativeProcessThrottle.Open(new ProcessKey(child.Id, creationTime), out handle));

                        uint memoryPriority;

                        Assert.IsTrue(NativeProcessThrottle.TryGetMemoryPriority(handle, out memoryPriority), "read with the access the throttle opens");
                        Assert.AreEqual(NativeProcessThrottle.NormalMemoryPriority, memoryPriority);

                        Assert.IsTrue(NativeProcessThrottle.SetMemoryPriority(handle, NativeProcessThrottle.LowMemoryPriority));
                        Assert.IsTrue(NativeProcessThrottle.TryGetMemoryPriority(handle, out memoryPriority));
                        Assert.AreEqual(NativeProcessThrottle.LowMemoryPriority, memoryPriority);

                        Assert.IsTrue(NativeProcessThrottle.SetMemoryPriority(handle, NativeProcessThrottle.NormalMemoryPriority));
                        Assert.IsTrue(NativeProcessThrottle.TryGetMemoryPriority(handle, out memoryPriority));
                        Assert.AreEqual(NativeProcessThrottle.NormalMemoryPriority, memoryPriority);

                        // A reused ID (another start time) is never opened
                        IntPtr other;

                        Assert.AreEqual(NativeProcessThrottle.OpenResult.Gone, NativeProcessThrottle.Open(new ProcessKey(child.Id, creationTime + 1), out other));
                        Assert.AreEqual(IntPtr.Zero, other);
                    }
                    finally
                    {
                        if (handle != IntPtr.Zero)
                            NativeMethods.CloseHandle(handle);

                        try
                        {
                            child.Kill();
                        }
                        catch (InvalidOperationException)
                        {
                            // Already exited
                        }
                    }
                }
            }
        }

        #endregion

        #region Localization

        [TestFixture]
        public class PressureIdleEcoLocalizationTests
        {
            private static readonly string[] Keys = { "AwayMaintenance", "AwayMaintenanceDescription", "AwayMaintenanceMinutes", "BackgroundEfficiencyMode", "BackgroundEfficiencyModeDescription" };

            private static string LocalizationDirectory
            {
                get { return Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory, "..", "..", "..", "Resources", "Localization")); }
            }

            private static Localization Read(string file)
            {
                using (var stream = File.OpenRead(file))
                    return (Localization)new DataContractJsonSerializer(typeof(Localization)).ReadObject(stream);
            }

            private static string GetText(Localization localization, string name)
            {
                return (string)typeof(Localization).GetProperty(name).GetValue(localization, null);
            }

            [Test]
            public void NewStrings_AreTranslatedInEveryLanguage()
            {
                var files = Directory.GetFiles(LocalizationDirectory, "*.json");
                var english = Read(Path.Combine(LocalizationDirectory, "English.json"));

                Assert.AreEqual(32, files.Length);

                foreach (var file in files)
                {
                    var localization = Read(file);

                    foreach (var key in Keys)
                    {
                        var text = GetText(localization, key);

                        Assert.IsFalse(string.IsNullOrWhiteSpace(text), "{0}: {1} is empty", Path.GetFileName(file), key);

                        if (!file.EndsWith("English.json", StringComparison.OrdinalIgnoreCase))
                            Assert.AreNotEqual(GetText(english, key), text, "{0}: {1} is not translated", Path.GetFileName(file), key);
                    }

                    StringAssert.Contains("{0}", GetText(localization, "AwayMaintenanceMinutes"), Path.GetFileName(file));
                    Assert.DoesNotThrow(() => string.Format(GetText(localization, "AwayMaintenanceMinutes"), 10), Path.GetFileName(file));
                }
            }
        }

        #endregion
    }
}
