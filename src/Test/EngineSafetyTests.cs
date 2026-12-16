using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Serialization.Json;

#pragma warning disable CS1591 // Missing XML comment for publicly visible type or member

namespace RamSweep.Test
{
    /// <summary>
    /// Safe optimization engine: step order, safe automatic mode, process protection, idle-only trimming,
    /// session isolation, re-trim memory, time budget, adaptive trigger and /DryRun.
    /// </summary>
    public static class EngineSafetyTests
    {
        private const long Megabyte = 1024L * 1024L;

        private static readonly DateTime Now = new DateTime(2026, 12, 16, 12, 0, 0, DateTimeKind.Utc);

        private static ProcessEntry Process(int id, string name, long workingSetMegabytes = 100, int parentId = 0, int sessionId = 1, long createTime = 1000, long cpuTime = 0)
        {
            return new ProcessEntry(id, parentId, name, sessionId, createTime, cpuTime, workingSetMegabytes * Megabyte);
        }

        #region TrimPlanner

        [TestFixture]
        public class TrimPlannerTests
        {
            private static Enums.Memory.Optimization.TrimDecision DecisionOf(IList<TrimCandidate> candidates, int id)
            {
                return candidates.Single(candidate => candidate.Process.Id == id).Decision;
            }

            [Test]
            public void Plan_OrdersByWorkingSetDescendingAndLeavesSystemProcessesOut()
            {
                var processes = new[]
                {
                    Process(0, "Idle", 0),
                    Process(4, "System", 50),
                    Process(10, "small", 10),
                    Process(11, "Memory Compression", 900),
                    Process(12, "large", 500),
                    Process(13, "medium", 200)
                };

                var candidates = TrimPlanner.Plan(processes, new TrimContext(false, Now));

                CollectionAssert.AreEqual(new[] { 12, 13, 10 }, candidates.Select(candidate => candidate.Process.Id).ToArray());
            }

            [Test]
            public void Plan_Manual_OnlyHonorsTheExclusionList()
            {
                var processes = new[]
                {
                    Process(10, "chrome", sessionId: 2),
                    Process(11, "code", createTime: 5)
                };

                var context = new TrimContext(false, Now)
                {
                    ExcludedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "chrome", "chrome.exe" },
                    OwnSessionId = 1,
                    IsIdle = key => false,
                    Protected = new ProtectedProcesses(new HashSet<int> { 11 }, new HashSet<string>()),
                    History = new Dictionary<ProcessKey, TrimRecord> { { new ProcessKey(11, 5), new TrimRecord(Now, 1000 * Megabyte) } }
                };

                var candidates = TrimPlanner.Plan(processes, context);

                Assert.AreEqual(Enums.Memory.Optimization.TrimDecision.Excluded, DecisionOf(candidates, 10));
                Assert.AreEqual(Enums.Memory.Optimization.TrimDecision.Trim, DecisionOf(candidates, 11));
            }

            [Test]
            public void Plan_Automatic_AppliesEveryFilter()
            {
                var processes = new[]
                {
                    Process(10, "excluded"),
                    Process(11, "otheruser", sessionId: 2),
                    Process(12, "service", sessionId: 0),
                    Process(13, "inuse"),
                    Process(14, "byname"),
                    Process(15, "trimmed", createTime: 7),
                    Process(16, "busy"),
                    Process(17, "idle")
                };

                var context = new TrimContext(true, Now)
                {
                    ExcludedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "excluded" },
                    OwnSessionId = 1,
                    Protected = new ProtectedProcesses(new HashSet<int> { 13 }, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "BYNAME" }),
                    History = new Dictionary<ProcessKey, TrimRecord> { { new ProcessKey(15, 7), new TrimRecord(Now.AddMinutes(-1), 100 * Megabyte) } },
                    IsIdle = key => key.Id != 16
                };

                var candidates = TrimPlanner.Plan(processes, context);

                Assert.AreEqual(Enums.Memory.Optimization.TrimDecision.Excluded, DecisionOf(candidates, 10));
                Assert.AreEqual(Enums.Memory.Optimization.TrimDecision.OtherSession, DecisionOf(candidates, 11));
                Assert.AreEqual(Enums.Memory.Optimization.TrimDecision.Trim, DecisionOf(candidates, 12), "Session 0 is not another user's session");
                Assert.AreEqual(Enums.Memory.Optimization.TrimDecision.Protected, DecisionOf(candidates, 13));
                Assert.AreEqual(Enums.Memory.Optimization.TrimDecision.Protected, DecisionOf(candidates, 14));
                Assert.AreEqual(Enums.Memory.Optimization.TrimDecision.RecentlyTrimmed, DecisionOf(candidates, 15));
                Assert.AreEqual(Enums.Memory.Optimization.TrimDecision.NotIdle, DecisionOf(candidates, 16));
                Assert.AreEqual(Enums.Memory.Optimization.TrimDecision.Trim, DecisionOf(candidates, 17));
            }

            [Test]
            public void Plan_Automatic_WithoutIdleFilter_TrimsBusyProcesses()
            {
                var candidates = TrimPlanner.Plan(new[] { Process(16, "busy") }, new TrimContext(true, Now) { OwnSessionId = 1 });

                Assert.AreEqual(Enums.Memory.Optimization.TrimDecision.Trim, candidates[0].Decision);
            }

            [Test]
            public void Plan_Automatic_HistoryOfAReusedId_IsIgnored()
            {
                var context = new TrimContext(true, Now)
                {
                    History = new Dictionary<ProcessKey, TrimRecord> { { new ProcessKey(15, 7), new TrimRecord(Now, 100 * Megabyte) } },
                    OwnSessionId = 1
                };

                var candidates = TrimPlanner.Plan(new[] { Process(15, "new", createTime: 8) }, context);

                Assert.AreEqual(Enums.Memory.Optimization.TrimDecision.Trim, candidates[0].Decision);
            }

            [TestCase(1, 1, false)]
            [TestCase(0, 1, false)]
            [TestCase(2, 1, true)]
            [TestCase(2, -1, true)]
            [TestCase(0, -1, false)]
            [TestCase(-1, 1, false)]
            public void IsOtherSession(int sessionId, int ownSessionId, bool expected)
            {
                Assert.AreEqual(expected, TrimPlanner.IsOtherSession(sessionId, ownSessionId));
            }

            [Test]
            public void Plan_Automatic_UnknownOwnSession_LeavesEveryInteractiveSessionAlone()
            {
                var processes = new[] { Process(10, "service", sessionId: 0), Process(11, "user", sessionId: 1), Process(12, "other", sessionId: 2) };

                var candidates = TrimPlanner.Plan(processes, new TrimContext(true, Now) { OwnSessionId = -1 });

                Assert.AreEqual(Enums.Memory.Optimization.TrimDecision.Trim, DecisionOf(candidates, 10));
                Assert.AreEqual(Enums.Memory.Optimization.TrimDecision.OtherSession, DecisionOf(candidates, 11));
                Assert.AreEqual(Enums.Memory.Optimization.TrimDecision.OtherSession, DecisionOf(candidates, 12));
            }

            [TestCase(-1, true)]
            [TestCase(2.9, true)]
            [TestCase(3, false)]
            [TestCase(60, false)]
            public void IsRecentlyStarted_UsesThreeMinutes(double minutesAgo, bool expected)
            {
                Assert.AreEqual(expected, TrimPlanner.IsRecentlyStarted(Now.AddMinutes(-minutesAgo).ToFileTimeUtc(), Now));
            }

            [Test]
            public void IsRecentlyStarted_UnknownStartTime_IsNotRecent()
            {
                Assert.IsFalse(TrimPlanner.IsRecentlyStarted(0, Now));
            }

            [Test]
            public void Plan_YoungProcess_AutomaticSkipsItManualTrimsIt()
            {
                var processes = new[] { Process(10, "new", createTime: Now.AddMinutes(-1).ToFileTimeUtc()), Process(11, "old", createTime: Now.AddHours(-1).ToFileTimeUtc()) };

                var automatic = TrimPlanner.Plan(processes, new TrimContext(true, Now) { OwnSessionId = 1 });
                var manual = TrimPlanner.Plan(processes, new TrimContext(false, Now));

                Assert.AreEqual(Enums.Memory.Optimization.TrimDecision.RecentlyStarted, DecisionOf(automatic, 10));
                Assert.AreEqual(Enums.Memory.Optimization.TrimDecision.Trim, DecisionOf(automatic, 11));
                Assert.AreEqual(Enums.Memory.Optimization.TrimDecision.Trim, DecisionOf(manual, 10));
            }

            [TestCase(0, null, true)]
            [TestCase(0, 5L, true)]
            [TestCase(5, 5L, true)]
            [TestCase(5, 6L, false)]
            [TestCase(5, null, false)]
            public void IsSameProcess_ComparesTheStartTime(long snapshotCreateTime, long? actualCreateTime, bool expected)
            {
                Assert.AreEqual(expected, ComputerService.IsSameProcess(snapshotCreateTime, actualCreateTime));
            }

            [TestCase(1, 100, true)]
            [TestCase(1, 150, true)]
            [TestCase(1, 151, false)]
            [TestCase(10, 100, false)]
            [TestCase(11, 100, false)]
            [TestCase(-1, 100, false)]
            public void IsRecentlyTrimmed(int minutesAgo, long workingSetMegabytes, bool expected)
            {
                var record = new TrimRecord(Now.AddMinutes(-minutesAgo), 100 * Megabyte);

                Assert.AreEqual(expected, TrimPlanner.IsRecentlyTrimmed(record, workingSetMegabytes * Megabyte, Now));
            }

            [Test]
            public void IsRecentlyTrimmed_NeverTrimmed_IsFalse()
            {
                Assert.IsFalse(TrimPlanner.IsRecentlyTrimmed(null, 1, Now));
            }

            [Test]
            public void CutByBudget_MarksOnlyTheRemainingTrims()
            {
                var candidates = new List<TrimCandidate>
                {
                    new TrimCandidate(Process(1, "a"), Enums.Memory.Optimization.TrimDecision.Trim),
                    new TrimCandidate(Process(2, "b"), Enums.Memory.Optimization.TrimDecision.Trim),
                    new TrimCandidate(Process(3, "c"), Enums.Memory.Optimization.TrimDecision.Protected),
                    new TrimCandidate(Process(4, "d"), Enums.Memory.Optimization.TrimDecision.Trim)
                };

                Assert.AreEqual(2, TrimPlanner.CutByBudget(candidates, 1));

                CollectionAssert.AreEqual(new[]
                {
                    Enums.Memory.Optimization.TrimDecision.Trim,
                    Enums.Memory.Optimization.TrimDecision.Budget,
                    Enums.Memory.Optimization.TrimDecision.Protected,
                    Enums.Memory.Optimization.TrimDecision.Budget
                }, candidates.Select(candidate => candidate.Decision).ToArray());
            }

            [Test]
            public void GetBudget_IsShorterForAutomaticRuns()
            {
                Assert.AreEqual(TimeSpan.FromSeconds(3), TrimPlanner.GetBudget(true));
                Assert.AreEqual(TimeSpan.FromSeconds(10), TrimPlanner.GetBudget(false));
            }

            [Test]
            public void FormatTrimSummary_CountsEachDecision()
            {
                var candidates = new[]
                {
                    new TrimCandidate(Process(1, "a"), Enums.Memory.Optimization.TrimDecision.Protected),
                    new TrimCandidate(Process(2, "b"), Enums.Memory.Optimization.TrimDecision.Trim),
                    new TrimCandidate(Process(3, "c"), Enums.Memory.Optimization.TrimDecision.Trim)
                };

                Assert.AreEqual("Trim: 2, Protected: 1", ComputerService.FormatTrimSummary(candidates));
            }
        }

        #endregion

        #region ProcessProtection

        [TestFixture]
        public class ProcessProtectionTests
        {
            [TestCase("ApplicationFrameWindow", true)]
            [TestCase("applicationframewindow", false)]
            [TestCase("Windows.UI.Core.CoreWindow", false)]
            [TestCase(null, false)]
            public void IsApplicationFrameWindow(string className, bool expected)
            {
                Assert.AreEqual(expected, ProcessProtection.IsApplicationFrameWindow(className));
            }

            [Test]
            public void GetForegroundProcessIds_DoesNotThrow()
            {
                Assert.IsNotNull(ProcessProtection.GetForegroundProcessIds());
            }

            [TestCase(2, null, 1u, 2)]
            [TestCase(0, 3, 1u, 3)]
            [TestCase(0, null, 1u, 1)]
            [TestCase(0, 0, 1u, 1)]
            [TestCase(0, null, 0xFFFFFFFFu, -1)]
            [TestCase(0, 3, 0xFFFFFFFFu, 3)]
            public void ResolveOwnSessionId(int current, int? published, uint console, int expected)
            {
                Assert.AreEqual(expected, ProcessProtection.ResolveOwnSessionId(current, published, console));
            }

            [Test]
            public void Expand_AddsTheParentChainInTheSameSession()
            {
                var processes = new[]
                {
                    Process(500, "services", sessionId: 0, createTime: 1),
                    Process(600, "explorer", parentId: 500, createTime: 10),
                    Process(700, "cmd", parentId: 600, createTime: 20),
                    Process(800, "game", parentId: 700, createTime: 30),
                    Process(900, "unrelated", parentId: 600, createTime: 40)
                };

                var ids = ProcessProtection.Expand(new[] { 800 }, processes);

                CollectionAssert.AreEquivalent(new[] { 800, 700, 600 }, ids);
            }

            [Test]
            public void Expand_StopsAtAReusedParentId()
            {
                var processes = new[]
                {
                    Process(600, "newer", createTime: 50),
                    Process(800, "game", parentId: 600, createTime: 30)
                };

                CollectionAssert.AreEquivalent(new[] { 800 }, ProcessProtection.Expand(new[] { 800 }, processes));
            }

            [Test]
            public void Expand_ClimbsAtMostEightLevels()
            {
                var processes = Enumerable.Range(1, 12).Select(level => Process(100 + level, "p" + level, parentId: 100 + level + 1, createTime: 100 - level)).ToList();

                var ids = ProcessProtection.Expand(new[] { 101 }, processes);

                Assert.AreEqual(1 + ProcessProtection.MaxParentLevels, ids.Count);
                Assert.IsFalse(ids.Contains(101 + ProcessProtection.MaxParentLevels + 1));
            }

            [Test]
            public void Expand_AddsSameNameDescendantsOnly()
            {
                var processes = new[]
                {
                    Process(100, "chrome", createTime: 10),
                    Process(101, "chrome", parentId: 100, createTime: 11),
                    Process(102, "chrome", parentId: 101, createTime: 12),
                    Process(103, "crashpad", parentId: 100, createTime: 13)
                };

                CollectionAssert.AreEquivalent(new[] { 100, 101, 102 }, ProcessProtection.Expand(new[] { 100 }, processes));
            }

            [Test]
            public void Expand_KeepsSeedsMissingFromTheSnapshotAndIgnoresSystemIds()
            {
                CollectionAssert.AreEquivalent(new[] { 1234 }, ProcessProtection.Expand(new[] { 0, 4, 1234 }, new ProcessEntry[0]));
            }

            [Test]
            public void GetProcessNames_ReturnsDistinctSortedNames()
            {
                var processes = new[] { Process(1, "b"), Process(2, "a"), Process(3, "A"), Process(4, "c"), Process(5, "") };

                CollectionAssert.AreEqual(new[] { "a", "b" }, OptimizationPolicy.GetProcessNames(new HashSet<int> { 1, 2, 3, 5 }, processes));
            }

            [Test]
            public void ProtectedProcesses_MatchByIdOrName()
            {
                var protectedProcesses = new ProtectedProcesses(new HashSet<int> { 1 }, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Code" });

                Assert.IsTrue(protectedProcesses.Contains(Process(1, "x")));
                Assert.IsTrue(protectedProcesses.Contains(Process(2, "code")));
                Assert.IsFalse(protectedProcesses.Contains(Process(3, "other")));
            }

            [Test]
            public void WindowAndAudioQueries_FailSafely()
            {
                Assert.DoesNotThrow(() => ProcessProtection.GetVisibleWindowProcessIds());
                Assert.DoesNotThrow(() => ProcessProtection.GetInUseProcessIds(ProcessSnapshot.Take(), new ProcessActivityTracker(), DateTime.UtcNow));
                Assert.GreaterOrEqual(ProcessProtection.GetOwnSessionId(), -1);
            }
        }

        #endregion

        #region ProcessActivityTracker

        [TestFixture]
        public class ProcessActivityTrackerTests
        {
            private static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);
            private static readonly long OnePercentOfInterval = Interval.Ticks / 100;

            [TestCase(0, false)]
            [TestCase(1, true)]
            public void IsIdleInterval_UsesOnePercentOfOneCore(int extra, bool belowThreshold)
            {
                // Exactly 1% is not idle; anything less is
                Assert.AreEqual(belowThreshold, ProcessActivityTracker.IsIdleInterval(1000, 1000 + OnePercentOfInterval - extra, Interval));
            }

            [Test]
            public void IsIdleInterval_ZeroInterval_IsNotIdle()
            {
                Assert.IsFalse(ProcessActivityTracker.IsIdleInterval(0, 0, TimeSpan.Zero));
            }

            [Test]
            public void Update_AfterAGap_StartsOver()
            {
                var tracker = new ProcessActivityTracker();
                var key = new ProcessKey(10, 1000);

                for (var i = 0; i <= 60; i++)
                    tracker.Update(new[] { Process(10, "app", cpuTime: 0) }, Now.AddSeconds(5 * i));

                Assert.IsTrue(tracker.IsIdle(key, Now.AddMinutes(5), TimeSpan.FromMinutes(4)));

                // Sleep: a long gap with no CPU time is not proof of idleness
                var resumed = Now.AddMinutes(5) + ProcessActivityTracker.MaxSampleGap + TimeSpan.FromMinutes(1);
                tracker.Update(new[] { Process(10, "app", cpuTime: 0) }, resumed);

                Assert.IsFalse(tracker.IsIdle(key, resumed, TimeSpan.Zero));
                Assert.IsTrue(tracker.IsActive(resumed));

                tracker.Update(new[] { Process(10, "app", cpuTime: 0) }, resumed.AddSeconds(5));
                Assert.IsFalse(tracker.IsIdle(key, resumed.AddSeconds(5), TimeSpan.FromMinutes(1)), "Idle time counts again from the resume");
            }

            [Test]
            public void Update_ServiceInterval_StaysActiveAndCountsIdleTime()
            {
                var tracker = new ProcessActivityTracker();
                var key = new ProcessKey(10, 1000);

                for (var i = 0; i <= 6; i++)
                    tracker.Update(new[] { Process(10, "app", cpuTime: 0) }, Now.AddMinutes(i));

                Assert.IsTrue(tracker.IsActive(Now.AddMinutes(6).AddSeconds(90)), "A late one-minute tick is not stale");
                Assert.IsTrue(tracker.IsIdle(key, Now.AddMinutes(6), TimeSpan.FromMinutes(5)));
            }

            [Test]
            public void IsIdle_NeedsTheMinimumIdleTime()
            {
                var tracker = new ProcessActivityTracker();
                var start = Now;

                tracker.Update(new[] { Process(10, "app", cpuTime: 0) }, start);

                Assert.IsFalse(tracker.IsIdle(new ProcessKey(10, 1000), start, TimeSpan.Zero), "Seen once: not idle yet");

                for (var i = 1; i <= 60; i++)
                    tracker.Update(new[] { Process(10, "app", cpuTime: 0) }, start.AddSeconds(5 * i));

                Assert.IsTrue(tracker.IsIdle(new ProcessKey(10, 1000), start.AddMinutes(5), TimeSpan.FromMinutes(5)));
                Assert.IsFalse(tracker.IsIdle(new ProcessKey(10, 1000), start.AddMinutes(5), TimeSpan.FromMinutes(6)));
            }

            [Test]
            public void IsIdle_ResetsWhenTheProcessGetsBusy()
            {
                var tracker = new ProcessActivityTracker();

                for (var i = 0; i <= 10; i++)
                    tracker.Update(new[] { Process(10, "app", cpuTime: 0) }, Now.AddMinutes(i));

                Assert.IsTrue(tracker.IsIdle(new ProcessKey(10, 1000), Now.AddMinutes(10), TimeSpan.FromMinutes(5)));

                // A full second of CPU in 5 seconds: 20% of one core
                tracker.Update(new[] { Process(10, "app", cpuTime: TimeSpan.FromSeconds(1).Ticks) }, Now.AddMinutes(10).AddSeconds(5));

                Assert.IsFalse(tracker.IsIdle(new ProcessKey(10, 1000), Now.AddMinutes(11), TimeSpan.Zero));
            }

            [Test]
            public void Update_TellsReusedIdsApartAndForgetsExitedProcesses()
            {
                var tracker = new ProcessActivityTracker();

                for (var i = 0; i <= 10; i++)
                    tracker.Update(new[] { Process(10, "old", createTime: 1) }, Now.AddMinutes(i));

                Assert.IsTrue(tracker.IsIdle(new ProcessKey(10, 1), Now.AddMinutes(10), TimeSpan.FromMinutes(5)));

                // Same ID, new process
                tracker.Update(new[] { Process(10, "new", createTime: 2) }, Now.AddMinutes(11));

                Assert.IsFalse(tracker.IsIdle(new ProcessKey(10, 1), Now.AddMinutes(11), TimeSpan.Zero));
                Assert.IsFalse(tracker.IsIdle(new ProcessKey(10, 2), Now.AddMinutes(11), TimeSpan.Zero));
            }

            [Test]
            public void IsActive_OnlyWhileSampling()
            {
                var tracker = new ProcessActivityTracker();

                Assert.IsFalse(tracker.IsActive(Now));

                tracker.Update(new ProcessEntry[0], Now);

                Assert.IsTrue(tracker.IsActive(Now.AddSeconds(30)));
                Assert.IsTrue(tracker.IsActive(Now.AddMinutes(2)), "The service samples once a minute");
                Assert.IsFalse(tracker.IsActive(Now.AddMinutes(4)));
            }

            [Test]
            public void RecentForeground_KeepsOnlyTheLastMinutes()
            {
                var tracker = new ProcessActivityTracker();
                var keep = ProcessProtection.RecentForegroundWindow;

                tracker.RecordForeground(new ProcessKey(1, 1), Now, keep);
                tracker.RecordForeground(new ProcessKey(2, 2), Now.AddMinutes(1), keep);
                tracker.RecordForeground(null, Now.AddMinutes(2.5), keep);

                CollectionAssert.AreEqual(new[] { new ProcessKey(2, 2) }, tracker.GetRecentForeground(Now.AddMinutes(2.5), keep));
            }
        }

        #endregion

        #region HardFaultMonitor

        [TestFixture]
        public class HardFaultMonitorTests
        {
            [Test]
            public void ComputeRate_DividesByTheInterval()
            {
                Assert.AreEqual(300.0, HardFaultMonitor.ComputeRate(1000, Now, 2500, Now.AddSeconds(5)));
            }

            [Test]
            public void ComputeRate_HandlesTheCounterWrapping()
            {
                Assert.AreEqual(20.0, HardFaultMonitor.ComputeRate(uint.MaxValue - 9, Now, 10, Now.AddSeconds(1)));
            }

            [Test]
            public void ComputeRate_ZeroInterval_IsUnknown()
            {
                Assert.IsNull(HardFaultMonitor.ComputeRate(1, Now, 2, Now));
            }

            [Test]
            public void Sample_FailsSafely()
            {
                Assert.DoesNotThrow(HardFaultMonitor.Sample);
                Assert.DoesNotThrow(HardFaultMonitor.Sample);
            }
        }

        #endregion

        #region ProcessSnapshot

        [TestFixture]
        public class ProcessSnapshotTests
        {
            [Test]
            public void SystemProcessInformation_MatchesTheNativeLayout()
            {
                var offset = Marshal.OffsetOf(typeof(Structs.Windows.SystemProcessInformation), "WorkingSetSize").ToInt32();

                Assert.AreEqual(IntPtr.Size == 8 ? 144 : 104, offset);
                Assert.AreEqual(IntPtr.Size == 8 ? 80 : 68, Marshal.OffsetOf(typeof(Structs.Windows.SystemProcessInformation), "UniqueProcessId").ToInt32());
            }

            [Test]
            public void Take_FindsThisProcess()
            {
                using (var current = System.Diagnostics.Process.GetCurrentProcess())
                {
                    var entry = ProcessSnapshot.Take().SingleOrDefault(process => process.Id == current.Id);

                    Assert.IsNotNull(entry);
                    StringAssert.AreEqualIgnoringCase(current.ProcessName, entry.Name);
                    Assert.AreEqual(current.SessionId, entry.SessionId);
                    Assert.Greater(entry.WorkingSet, 0);
                    Assert.Greater(entry.CreateTime, 0);
                    Assert.Greater(entry.ParentId, 0);
                }
            }

            [TestCase("chrome.exe", "chrome")]
            [TestCase("Code.EXE", "Code")]
            [TestCase("Memory Compression", "Memory Compression")]
            [TestCase("", "")]
            [TestCase(null, "")]
            public void ToProcessName_DropsTheExeExtension(string imageName, string expected)
            {
                Assert.AreEqual(expected, ProcessSnapshot.ToProcessName(imageName));
            }
        }

        #endregion

        #region OptimizationPolicy

        [TestFixture]
        public class SafeAutomaticModeTests
        {
            private const Enums.Memory.Areas Everything = Enums.Memory.Areas.CombinedPageList | Enums.Memory.Areas.ModifiedFileCache | Enums.Memory.Areas.ModifiedPageList | Enums.Memory.Areas.RegistryCache | Enums.Memory.Areas.StandbyList | Enums.Memory.Areas.SystemFileCache | Enums.Memory.Areas.WorkingSet;

            private bool _safeMode;
            private int _standbyListThreshold;

            [SetUp]
            public void SetUp()
            {
                _safeMode = Settings.AutoOptimizationSafeMode;
                _standbyListThreshold = Settings.StandbyListThreshold;

                Settings.AutoOptimizationSafeMode = true;
                Settings.StandbyListThreshold = 0;
            }

            [TearDown]
            public void TearDown()
            {
                Settings.AutoOptimizationSafeMode = _safeMode;
                Settings.StandbyListThreshold = _standbyListThreshold;
            }

            [Test]
            public void Manual_KeepsTheFullSelection()
            {
                Assert.AreEqual(Everything, OptimizationPolicy.GetMemoryAreas(Enums.Memory.Optimization.Reason.Manual, Everything, Mocker.CreateHighMemoryUsage(), 5000));
            }

            [TestCase(Enums.Memory.Optimization.Reason.Schedule)]
            [TestCase(Enums.Memory.Optimization.Reason.LowMemory)]
            [TestCase(Enums.Memory.Optimization.Reason.ProcessStart)]
            public void Automatic_SkipsTheFreezingAreasAndUsesTheLowPriorityStandbyList(Enums.Memory.Optimization.Reason reason)
            {
                var areas = OptimizationPolicy.GetMemoryAreas(reason, Everything, Mocker.CreateHighMemoryUsage(), null);

                Assert.AreEqual(Enums.Memory.Areas.ModifiedFileCache | Enums.Memory.Areas.StandbyListLowPriority | Enums.Memory.Areas.SystemFileCache | Enums.Memory.Areas.WorkingSet, areas);
            }

            [Test]
            public void Automatic_SeverePressure_KeepsTheFullStandbyPurge()
            {
                var areas = OptimizationPolicy.GetMemoryAreas(Enums.Memory.Optimization.Reason.LowMemory, Everything, Mocker.CreateCriticalMemoryUsage(), null);

                Assert.AreEqual(Enums.Memory.Areas.ModifiedFileCache | Enums.Memory.Areas.StandbyList | Enums.Memory.Areas.SystemFileCache | Enums.Memory.Areas.WorkingSet, areas);
            }

            [Test]
            public void Automatic_SafeModeOff_KeepsTheSelection()
            {
                Settings.AutoOptimizationSafeMode = false;

                Assert.AreEqual(Everything, OptimizationPolicy.GetMemoryAreas(Enums.Memory.Optimization.Reason.Schedule, Everything, Mocker.CreateHighMemoryUsage(), null));
            }

            [Test]
            public void Automatic_HighHardFaultRate_SkipsTheWorkingSet()
            {
                var areas = OptimizationPolicy.GetMemoryAreas(Enums.Memory.Optimization.Reason.Schedule, Enums.Memory.Areas.WorkingSet | Enums.Memory.Areas.StandbyListLowPriority, Mocker.CreateHighMemoryUsage(), 1500);

                Assert.AreEqual(Enums.Memory.Areas.StandbyListLowPriority, areas);
            }

            [TestCase(1499.0, false)]
            [TestCase(1500.0, true)]
            [TestCase(null, false)]
            public void ShouldDeferWorkingSet_UsesTheThreshold(double? rate, bool expected)
            {
                Assert.AreEqual(expected, OptimizationPolicy.ShouldDeferWorkingSet(rate, Mocker.CreateHighMemoryUsage()));
            }

            [Test]
            public void ShouldDeferWorkingSet_LowAvailableMemory_StillTrims()
            {
                Assert.IsFalse(OptimizationPolicy.ShouldDeferWorkingSet(5000, Mocker.CreateCriticalMemoryUsage()));
            }

            [Test]
            public void SeverePressure_FollowsAvailableMemoryAndLoad()
            {
                Assert.IsFalse(OptimizationPolicy.IsSevereMemoryPressure(null));
                Assert.IsFalse(OptimizationPolicy.IsSevereMemoryPressure(Mocker.CreateHighMemoryUsage()));
                Assert.IsTrue(OptimizationPolicy.IsSevereMemoryPressure(Mocker.CreateCriticalMemoryUsage()));
                Assert.IsTrue(OptimizationPolicy.HasLowAvailableMemory(Mocker.CreateCriticalMemoryUsage()));
                Assert.IsFalse(OptimizationPolicy.HasLowAvailableMemory(Mocker.CreateLowMemoryUsage()));
            }
        }

        [TestFixture]
        public class AdaptiveTriggerTests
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

            [TestCase(0, false, 5)]
            [TestCase(1, false, 10)]
            [TestCase(2, false, 20)]
            [TestCase(5, false, 20)]
            [TestCase(5, true, 5)]
            public void GetMemoryUsageCooldown_DoublesUpToFourTimes(int lowGainRuns, bool severe, int expectedMinutes)
            {
                Assert.AreEqual(TimeSpan.FromMinutes(expectedMinutes), OptimizationPolicy.GetMemoryUsageCooldown(5, lowGainRuns, severe));
            }

            [TestCase(0, 0, 1)]
            [TestCase(2, 63, 3)]
            [TestCase(3, 64, 0)]
            [TestCase(1, -100, 2)]
            public void GetNextLowGainRuns_CountsRunsThatFreeLessThan64Megabytes(int lowGainRuns, long gainMegabytes, int expected)
            {
                Assert.AreEqual(expected, OptimizationPolicy.GetNextLowGainRuns(lowGainRuns, gainMegabytes * Megabyte));
            }

            [Test]
            public void GetDueReason_BacksOffAfterLowGainRuns()
            {
                var lastRun = DateTimeOffset.Now.AddMinutes(-(Constants.App.AutoOptimizationMemoryUsageInterval + 1));

                Assert.AreEqual(Enums.Memory.Optimization.Reason.LowMemory, OptimizationPolicy.GetDueReason(Mocker.CreateHighMemoryUsage(), DateTimeOffset.Now, lastRun, 0));
                Assert.IsNull(OptimizationPolicy.GetDueReason(Mocker.CreateHighMemoryUsage(), DateTimeOffset.Now, lastRun, 1));
            }

            [Test]
            public void GetDueReason_SeverePressure_IgnoresTheBackOff()
            {
                var lastRun = DateTimeOffset.Now.AddMinutes(-(Constants.App.AutoOptimizationMemoryUsageInterval + 1));

                Assert.AreEqual(Enums.Memory.Optimization.Reason.LowMemory, OptimizationPolicy.GetDueReason(Mocker.CreateCriticalMemoryUsage(), DateTimeOffset.Now, lastRun, 3));
            }

            [Test]
            public void HasWorkToDo_NoneIsNotARun()
            {
                Assert.IsFalse(OptimizationPolicy.HasWorkToDo(Enums.Memory.Areas.None));
                Assert.IsTrue(OptimizationPolicy.HasWorkToDo(Enums.Memory.Areas.StandbyListLowPriority));
            }

            [TestCase(true, false, false, true)]
            [TestCase(true, true, false, false)]
            [TestCase(true, false, true, false)]
            [TestCase(false, false, false, false)]
            public void ShouldSkipUnprotectedWorkingSet(bool protect, bool published, bool idleInfo, bool expected)
            {
                Assert.AreEqual(expected, OptimizationPolicy.ShouldSkipUnprotectedWorkingSet(protect, published, idleInfo));
            }

            [Test]
            public void RecordOptimizationResult_CountsMemoryUsageRunsOnly()
            {
                OptimizationPolicy.RecordOptimizationResult(Enums.Memory.Optimization.Reason.Manual, 0);
                Assert.AreEqual(0, OptimizationPolicy.LowGainRuns);

                OptimizationPolicy.RecordOptimizationResult(Enums.Memory.Optimization.Reason.Schedule, 10 * Megabyte);
                OptimizationPolicy.RecordOptimizationResult(Enums.Memory.Optimization.Reason.ProcessStart, 10 * Megabyte);
                Assert.AreEqual(0, OptimizationPolicy.LowGainRuns, "Only runs by memory usage count");

                OptimizationPolicy.RecordOptimizationResult(Enums.Memory.Optimization.Reason.LowMemory, 10 * Megabyte);
                OptimizationPolicy.RecordOptimizationResult(Enums.Memory.Optimization.Reason.LowMemory, 10 * Megabyte);
                Assert.AreEqual(2, OptimizationPolicy.LowGainRuns);

                OptimizationPolicy.RecordOptimizationResult(Enums.Memory.Optimization.Reason.LowMemory, 500 * Megabyte);
                Assert.AreEqual(0, OptimizationPolicy.LowGainRuns);
            }
        }

        #endregion

        #region Settings, command line, localization, dry run

        [TestFixture]
        public class EngineSettingsTests
        {
            private ISettingsStore _previousStore;
            private MemorySettingsStore _store;

            [SetUp]
            public void SetUp()
            {
                _previousStore = Settings.Store;
                _store = new MemorySettingsStore();
                Settings.Store = _store;
            }

            [TearDown]
            public void TearDown()
            {
                Settings.Store = _previousStore;
                Settings.Load();
            }

            [Test]
            public void Defaults_AreSafe()
            {
                Settings.Reset(true);

                Assert.IsTrue(Settings.AutoOptimizationSafeMode);
                Assert.AreEqual(5, Settings.AutoOptimizationIdleMinutes);
            }

            [Test]
            public void NewSettings_RoundTrip()
            {
                Settings.Reset(true);

                Settings.AutoOptimizationSafeMode = false;
                Settings.AutoOptimizationIdleMinutes = 12;
                Settings.Save();

                Settings.AutoOptimizationSafeMode = true;
                Settings.AutoOptimizationIdleMinutes = 0;
                Settings.Load();

                Assert.IsFalse(Settings.AutoOptimizationSafeMode);
                Assert.AreEqual(12, Settings.AutoOptimizationIdleMinutes);
            }

            [Test]
            public void SettingsFromAnOlderVersion_GetTheSafeDefaults()
            {
                // Saved by 3.0.35: the new values do not exist yet
                _store.SetValue(Constants.App.Registry.Key.Settings, "AutoOptimizationInterval", 2);

                Settings.Load();

                Assert.AreEqual(2, Settings.AutoOptimizationInterval);
                Assert.IsTrue(Settings.AutoOptimizationSafeMode);
                Assert.AreEqual(5, Settings.AutoOptimizationIdleMinutes);
            }

            [TestCase(-3, 0)]
            [TestCase(500, 60)]
            public void IdleMinutes_IsClampedOnLoad(int stored, int expected)
            {
                _store.SetValue(Constants.App.Registry.Key.Settings, "AutoOptimizationIdleMinutes", stored);

                Settings.Load();

                Assert.AreEqual(expected, Settings.AutoOptimizationIdleMinutes);
            }
        }

        [TestFixture]
        public class DryRunCommandLineTests
        {
            [Test]
            public void DryRun_SimulatesAnAutomaticRunHeadless()
            {
                var commandLine = CommandLine.Parse(new[] { "/DryRun" }, null);

                Assert.IsTrue(commandLine.IsDryRun);
                Assert.IsFalse(commandLine.IsOptimize);
                Assert.AreEqual(Enums.Memory.Optimization.Reason.Schedule, commandLine.DryRunReason);
                Assert.AreEqual(Enums.StartupType.Silent, commandLine.StartupType);
            }

            [Test]
            public void DryRunManual_WithAreas_SimulatesAManualRun()
            {
                var commandLine = CommandLine.Parse(new[] { "-dryrun:manual", "/Optimize:WorkingSet,StandbyList" }, null);

                Assert.IsTrue(commandLine.IsDryRun);
                Assert.AreEqual(Enums.Memory.Optimization.Reason.Manual, commandLine.DryRunReason);
                Assert.AreEqual(Enums.Memory.Areas.WorkingSet | Enums.Memory.Areas.StandbyList, commandLine.MemoryAreas);
                Assert.IsFalse(commandLine.HasInvalidMemoryArea);
            }

            [Test]
            public void WithoutDryRun_IsNotADryRun()
            {
                Assert.IsFalse(CommandLine.Parse(new[] { "/Optimize" }, null).IsDryRun);
            }

            [Test]
            public void DryRunReport_ListsTheAreasInRunOrderAndChangesNothing()
            {
                var service = new ComputerService();

                var report = service.GetDryRunReport(Enums.Memory.Optimization.Reason.Manual, Enums.Memory.Areas.WorkingSet | Enums.Memory.Areas.StandbyListLowPriority);

                StringAssert.Contains("Dry run (manual optimization)", report);
                StringAssert.Contains("StandbyListLowPriority, WorkingSet", report);
            }

            [Test]
            public void DryRunReport_Automatic_ListsTheDecisionPerProcess()
            {
                var service = new ComputerService();

                var report = service.GetDryRunReport(Enums.Memory.Optimization.Reason.LowMemory, Enums.Memory.Areas.WorkingSet);

                StringAssert.Contains("Dry run (automatic optimization)", report);

                if (report.Contains("WorkingSet"))
                    StringAssert.Contains("Decision", report);
            }
        }

        [TestFixture]
        public class EngineLocalizationTests
        {
            private static readonly string[] Keys = { "AutoOptimizationIdleMinutes", "AutoOptimizationSafeMode", "AutoOptimizationSafeModeDescription", "ExcludeForegroundApp", "ExcludeForegroundAppDescription" };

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

                    StringAssert.Contains("{0}", GetText(localization, "AutoOptimizationIdleMinutes"), Path.GetFileName(file));
                }
            }
        }

        #endregion
    }
}
