using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;

#pragma warning disable CS1591 // Missing XML comment for publicly visible type or member

namespace RamSweep.Test
{
    /// <summary>
    /// The Apps tab, the reclaimable estimate, the system status and the diagnostics export.
    /// </summary>
    public static class ProcessesStatusTests
    {
        private const long Mb = 1024L * 1024L;

        private static ProcessEntry Process(int id, string name, long workingSetMb = 100, long privateMb = -1, int parentId = 0)
        {
            return new ProcessEntry(id, parentId, name, 1, 1000 + id, 0, workingSetMb * Mb, privateMb < 0 ? -1 : privateMb * Mb);
        }

        [TestFixture]
        public class AppGrouperTests
        {
            [Test]
            public void Group_PutsEveryInstanceInOneRow_AndSumsThePrivateWorkingSet()
            {
                var processes = new[]
                {
                    Process(10, "chrome", 300, 200),
                    Process(11, "Chrome", 100, 50),
                    Process(12, "chrome", 80, 30),
                    Process(20, "notepad", 20, 10)
                };

                var groups = AppGrouper.Group(processes, null, 30, null);

                Assert.AreEqual(2, groups.Count);
                Assert.AreEqual("chrome", groups[0].Name);
                Assert.AreEqual(3, groups[0].Count);
                Assert.AreEqual(280 * Mb, groups[0].Bytes);
                Assert.IsTrue(groups[0].IsPrivate);
                Assert.AreEqual("notepad", groups[1].Name);
            }

            [Test]
            public void Group_FallsBackToTheWorkingSet_WhenAnInstanceHasNoPrivateWorkingSet()
            {
                var groups = AppGrouper.Group(new[] { Process(10, "app", 300, 200), Process(11, "app", 100) }, null, 30, null);

                Assert.AreEqual(400 * Mb, groups[0].Bytes);
                Assert.IsFalse(groups[0].IsPrivate);
            }

            [Test]
            public void Group_SortsByMemoryDescending_AndKeepsTheTop()
            {
                var processes = Enumerable.Range(1, 40).Select(i => Process(100 + i, "app" + i, i)).ToList();

                var groups = AppGrouper.Group(processes, null, 30, null);

                Assert.AreEqual(30, groups.Count);
                Assert.AreEqual("app40", groups[0].Name);
                Assert.AreEqual("app11", groups[29].Name);
            }

            [Test]
            public void Group_Filter_MatchesPartOfTheName_IgnoringCase()
            {
                var processes = new[] { Process(10, "chrome", 300), Process(11, "msedge", 200), Process(12, "Chromium", 50) };

                var groups = AppGrouper.Group(processes, " CHROM ", 30, null);

                CollectionAssert.AreEqual(new[] { "chrome", "chromium" }, groups.Select(group => group.Name).ToArray());
            }

            [Test]
            public void Group_LeavesOutTheIdleProcessAndTheOwnApp()
            {
                var processes = new[] { Process(0, "System Idle Process", 0), Process(10, "RamSweep", 80), Process(11, "other", 20) };

                var groups = AppGrouper.Group(processes, null, 30, "RamSweep");

                CollectionAssert.AreEqual(new[] { "other" }, groups.Select(group => group.Name).ToArray());
            }

            [TestCase(4, "System")]
            [TestCase(60, "Memory Compression")]
            [TestCase(61, "Registry")]
            [TestCase(62, "csrss")]
            [TestCase(63, "lsass")]
            [TestCase(64, "wininit")]
            public void Group_MarksWindowsSystemProcesses(int id, string name)
            {
                var group = AppGrouper.Group(new[] { Process(id, name, 50), Process(99, "chrome", 40) }, null, 30, null).Single(item => item.DisplayName == name);

                Assert.IsTrue(group.IsSystem);
            }

            [Test]
            public void Group_DoesNotMarkNormalAppsAsSystem()
            {
                Assert.IsFalse(AppGrouper.Group(new[] { Process(10, "chrome", 40) }, null, 30, null).Single().IsSystem);
            }

            [Test]
            public void SelectInstancesToTrim_SkipsTheInstancesInUse_AndCountsThem()
            {
                var processes = new[] { Process(10, "chrome", 300), Process(11, "chrome", 200), Process(12, "chrome", 100), Process(20, "other", 500) };

                var selected = AppGrouper.SelectInstancesToTrim(processes, "Chrome.exe", new HashSet<int> { 11 }, out var inUse);

                CollectionAssert.AreEqual(new[] { 10, 12 }, selected.Select(process => process.Id).ToArray());
                Assert.AreEqual(1, inUse);
            }

            [Test]
            public void SelectInstancesToTrim_NeverSelectsSystemProcesses()
            {
                var processes = new[] { Process(4, "System", 100), Process(10, "lsass", 100), Process(11, "Memory Compression", 100) };

                Assert.IsEmpty(AppGrouper.SelectInstancesToTrim(processes, "lsass", new HashSet<int>(), out _));
                Assert.IsEmpty(AppGrouper.SelectInstancesToTrim(processes, "System", new HashSet<int>(), out _));
                Assert.IsEmpty(AppGrouper.SelectInstancesToTrim(processes, "memory compression", new HashSet<int>(), out _));
            }

            [TestCase(null)]
            [TestCase("")]
            [TestCase("   ")]
            public void SelectInstancesToTrim_NoName_SelectsNothing(string name)
            {
                Assert.IsEmpty(AppGrouper.SelectInstancesToTrim(new[] { Process(10, "chrome") }, name, new HashSet<int>(), out var inUse));
                Assert.AreEqual(0, inUse);
            }
        }

        [TestFixture]
        public class ReclaimableEstimateTests
        {
            private static IList<TrimCandidate> Candidates()
            {
                return new List<TrimCandidate>
                {
                    new TrimCandidate(Process(10, "a", 300), Enums.Memory.Optimization.TrimDecision.Trim),
                    new TrimCandidate(Process(11, "b", 200), Enums.Memory.Optimization.TrimDecision.Excluded),
                    new TrimCandidate(Process(12, "c", 100), Enums.Memory.Optimization.TrimDecision.Trim)
                };
            }

            [Test]
            public void Compute_AddsTheWorkingSetsThatWouldBeTrimmed_ButNotTheExcludedOnes()
            {
                Assert.AreEqual(400 * Mb, ReclaimableEstimate.Compute(Candidates(), Enums.Memory.Areas.WorkingSet, 0, 0));
            }

            [Test]
            public void Compute_WorkingSetNotSelected_IgnoresTheProcesses()
            {
                Assert.AreEqual(0, ReclaimableEstimate.Compute(Candidates(), Enums.Memory.Areas.SystemFileCache, 1000 * Mb, 100 * Mb));
            }

            [Test]
            public void Compute_StandbyList_AddsTheWholeList()
            {
                Assert.AreEqual(1000 * Mb, ReclaimableEstimate.Compute(null, Enums.Memory.Areas.StandbyList, 1000 * Mb, 100 * Mb));
            }

            [Test]
            public void Compute_LowPriorityStandby_AddsOnlyTheLowPriorityPart()
            {
                Assert.AreEqual(100 * Mb, ReclaimableEstimate.Compute(null, Enums.Memory.Areas.StandbyListLowPriority, 1000 * Mb, 100 * Mb));
            }

            [Test]
            public void Compute_BothStandbyAreas_CountsTheStandbyOnce()
            {
                var areas = Enums.Memory.Areas.StandbyList | Enums.Memory.Areas.StandbyListLowPriority | Enums.Memory.Areas.WorkingSet;

                Assert.AreEqual(1400 * Mb, ReclaimableEstimate.Compute(Candidates(), areas, 1000 * Mb, 100 * Mb));
            }

            [Test]
            public void Compute_NegativeSizes_AreIgnored()
            {
                Assert.AreEqual(0, ReclaimableEstimate.Compute(null, Enums.Memory.Areas.StandbyList, -5, -5));
            }

            [TestCase(0L, "0 B")]
            [TestCase(1536L * 1024, "1.5 MB")]
            [TestCase(3L * 1024 * 1024 * 1024, "3 GB")]
            public void FormatSize_UsesTheUnitThatFits(long bytes, string expected)
            {
                Assert.AreEqual(expected, ReclaimableEstimate.FormatSize(bytes, CultureInfo.InvariantCulture));
            }
        }

        [TestFixture]
        public class SystemStatusTests
        {
            [TestCase(85, false)]
            [TestCase(86, true)]
            [TestCase(100, true)]
            [TestCase(40, false)]
            [TestCase(-1, false)]
            public void IsCommitHigh_WarnsAbove85Percent(int percent, bool expected)
            {
                Assert.AreEqual(expected, SystemStatusEvaluator.IsCommitHigh(percent));
            }

            [TestCase(false, 19045, true)]
            [TestCase(false, 9600, false)]
            [TestCase(true, 19045, false)]
            public void IsCompressionMissing_OnlyWarnsOnWindows10AndLater(bool enabled, int build, bool expected)
            {
                Assert.AreEqual(expected, SystemStatusEvaluator.IsCompressionMissing(enabled, build));
            }

            [Test]
            public void IsCompressionMissing_UnknownState_DoesNotWarn()
            {
                Assert.IsFalse(SystemStatusEvaluator.IsCompressionMissing(null, 19045));
            }

            [TestCase(50L, 100L, 50)]
            [TestCase(0L, 100L, 0)]
            [TestCase(150L, 100L, 100)]
            [TestCase(-1L, 100L, -1)]
            [TestCase(10L, 0L, -1)]
            public void GetPercent_ClampsAndHandlesUnknownValues(long part, long whole, int expected)
            {
                Assert.AreEqual(expected, SystemStatusEvaluator.GetPercent(part, whole));
            }

            private static SystemStatus Status(int commitPercent = 50, long pageFile = 4096 * Mb, bool? compression = true)
            {
                return new SystemStatus
                {
                    CompressionEnabled = compression,
                    CompressedBytes = 512 * Mb,
                    CommitUsedBytes = commitPercent * 100 * Mb,
                    CommitLimitBytes = 10000 * Mb,
                    PageFileBytes = pageFile,
                    PageFileUsedBytes = 100 * Mb,
                    PagedPoolBytes = 300 * Mb,
                    NonPagedPoolBytes = 200 * Mb,
                    SysMain = SysMainState.Running
                };
            }

            [Test]
            public void CreateLines_HealthySystem_HasNoWarnings()
            {
                var lines = SystemStatusEvaluator.CreateLines(Status(), 22631, Localizer.String, CultureInfo.InvariantCulture);

                Assert.IsFalse(lines.Any(line => line.HasWarning));
                Assert.AreEqual(5, lines.Count);
            }

            [Test]
            public void CreateLines_HighCommit_IsACriticalWarning()
            {
                var line = SystemStatusEvaluator.CreateLines(Status(commitPercent: 90), 22631, Localizer.String, CultureInfo.InvariantCulture).Single(item => item.Label == Localizer.String.CommitCharge);

                Assert.IsTrue(line.HasWarning);
                Assert.IsTrue(line.IsCritical);
                StringAssert.Contains("90%", line.Value);
            }

            [Test]
            public void CreateLines_NoPageFile_Warns()
            {
                var line = SystemStatusEvaluator.CreateLines(Status(pageFile: 0), 22631, Localizer.String, CultureInfo.InvariantCulture).Single(item => item.Label == Localizer.String.PageFile);

                Assert.AreEqual(Localizer.String.WarningNoPageFile, line.Warning);
                Assert.IsFalse(line.IsCritical);
            }

            [Test]
            public void CreateLines_CompressionOffOnWindows10_Warns_ButNotBefore()
            {
                var windows10 = SystemStatusEvaluator.CreateLines(Status(compression: false), 19045, Localizer.String, CultureInfo.InvariantCulture).Single(item => item.Label == Localizer.String.MemoryCompression);
                var windows81 = SystemStatusEvaluator.CreateLines(Status(compression: false), 9600, Localizer.String, CultureInfo.InvariantCulture).Single(item => item.Label == Localizer.String.MemoryCompression);

                Assert.IsTrue(windows10.HasWarning);
                Assert.IsFalse(windows81.HasWarning);
            }

            [Test]
            public void CreateLines_NoCompressionOnThisWindows_LeavesTheLineOut()
            {
                var lines = SystemStatusEvaluator.CreateLines(Status(compression: null), 9600, Localizer.String, CultureInfo.InvariantCulture);

                Assert.IsFalse(lines.Any(line => line.Label == Localizer.String.MemoryCompression));
            }

            [Test]
            public void CreateLines_UnknownValues_ShowADashAndNoWarning()
            {
                var lines = SystemStatusEvaluator.CreateLines(new SystemStatus(), 22631, Localizer.String, CultureInfo.InvariantCulture);

                Assert.IsFalse(lines.Any(line => line.HasWarning));
                Assert.AreEqual("-", lines.Single(line => line.Label == Localizer.String.CommitCharge).Value);
                Assert.AreEqual("-", lines.Single(line => line.Label == "SysMain").Value);
            }

            [Test]
            public void IsCompressionRunning_LooksForTheMemoryCompressionProcess()
            {
                Assert.IsTrue(SystemStatusReader.IsCompressionRunning(new[] { Process(4, "System"), Process(60, "Memory Compression") }));
                Assert.IsFalse(SystemStatusReader.IsCompressionRunning(new[] { Process(4, "System") }));
            }

            [Test]
            public void Read_ThisMachine_FillsTheCommitChargeAndNeverThrows()
            {
                var status = SystemStatusReader.Read(22631, null, 0);

                Assert.Greater(status.CommitLimitBytes, 0);
                Assert.Greater(status.CommitUsedBytes, 0);
                Assert.That(status.CommitPercent, Is.InRange(0, 100));
                Assert.Greater(status.PagedPoolBytes + status.NonPagedPoolBytes, 0);
                Assert.GreaterOrEqual(status.PageFileBytes, -1);
            }
        }

        [TestFixture]
        public class ProcessSnapshotTests
        {
            [Test]
            public void Take_ReportsThePrivateWorkingSetOfThisProcess()
            {
                var own = System.Diagnostics.Process.GetCurrentProcess().Id;
                var entry = ProcessSnapshot.Take().Single(process => process.Id == own);

                Assert.Greater(entry.PrivateWorkingSet, 0);
                Assert.LessOrEqual(entry.PrivateWorkingSet, entry.WorkingSet);
            }

            [Test]
            public void ProcessEntry_WithoutPrivateWorkingSet_ReportsUnknown()
            {
                Assert.AreEqual(-1, new ProcessEntry(1, 0, "a", 1, 1, 0, 10).PrivateWorkingSet);
            }
        }

        [TestFixture]
        public class AppsViewModelTests
        {
            private static AppGroup Group(string name, long mb, int count = 1, bool system = false)
            {
                return new AppGroup(name, name, count, mb * Mb, true, system);
            }

            private static AppsViewModel Create(out List<(string Name, bool Value)> changes, out List<string> freed, params string[] protectedNames)
            {
                var changeList = new List<(string, bool)>();
                var freedList = new List<string>();

                changes = changeList;
                freed = freedList;

                return new AppsViewModel
                (
                    () => new List<ProcessEntry>(),
                    () => new HashSet<string>(protectedNames, StringComparer.OrdinalIgnoreCase),
                    (name, value) => changeList.Add((name, value)),
                    item => freedList.Add(item.Name),
                    null
                );
            }

            [Test]
            public void Apply_KeepsTheRowsAndMovesThemWhenTheOrderChanges()
            {
                using var apps = Create(out _, out _);
                var none = new HashSet<string>();

                apps.Apply(new[] { Group("a", 300), Group("b", 200), Group("c", 100) }, none);
                var a = apps.Items[0];
                var c = apps.Items[2];

                apps.Apply(new[] { Group("c", 400), Group("a", 300), Group("b", 200) }, none);

                CollectionAssert.AreEqual(new[] { "c", "a", "b" }, apps.Items.Select(item => item.Name).ToArray());
                Assert.AreSame(c, apps.Items[0]);
                Assert.AreSame(a, apps.Items[1]);
                Assert.AreEqual(400 * Mb, c.Bytes);
            }

            [Test]
            public void Apply_RemovesTheAppsThatAreGone_AndAddsTheNewOnes()
            {
                using var apps = Create(out _, out _);
                var none = new HashSet<string>();

                apps.Apply(new[] { Group("a", 300), Group("b", 200) }, none);
                apps.Apply(new[] { Group("b", 200), Group("d", 50) }, none);

                CollectionAssert.AreEqual(new[] { "b", "d" }, apps.Items.Select(item => item.Name).ToArray());
                Assert.IsFalse(apps.IsEmpty);

                apps.Apply(new List<AppGroup>(), none);

                Assert.IsTrue(apps.IsEmpty);
            }

            [Test]
            public void Apply_MarksTheProtectedApps_WithoutCallingBack()
            {
                using var apps = Create(out var changes, out _);

                apps.Apply(new[] { Group("a", 300), Group("b", 200) }, new HashSet<string> { "b" });

                Assert.IsFalse(apps.Items[0].IsProtected);
                Assert.IsTrue(apps.Items[1].IsProtected);
                Assert.IsEmpty(changes);
            }

            [Test]
            public void SettingIsProtected_TellsTheOwner_OnlyWhenItChanges()
            {
                using var apps = Create(out var changes, out _);

                apps.Apply(new[] { Group("a", 300) }, new HashSet<string>());

                apps.Items[0].IsProtected = true;
                apps.Items[0].IsProtected = true;
                apps.Items[0].IsProtected = false;

                CollectionAssert.AreEqual(new[] { ("a", true), ("a", false) }, changes);
            }

            [Test]
            public void RefreshProtection_FollowsTheExclusionList()
            {
                var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                using var apps = new AppsViewModel(() => new List<ProcessEntry>(), () => names, (name, value) => { }, item => { }, null);

                apps.Apply(new[] { Group("a", 300), Group("b", 200) }, names);
                names.Add("b");
                apps.RefreshProtection();

                Assert.IsFalse(apps.Items[0].IsProtected);
                Assert.IsTrue(apps.Items[1].IsProtected);

                names.Clear();
                apps.RefreshProtection();

                Assert.IsFalse(apps.Items[1].IsProtected);
            }

            [Test]
            public void SystemProcess_IsAlwaysProtected_AndCannotBeChangedOrFreed()
            {
                using var apps = Create(out var changes, out var freed);

                apps.Apply(new[] { Group("lsass", 30, system: true) }, new HashSet<string>());
                var item = apps.Items[0];

                item.IsProtected = false;

                Assert.IsTrue(item.IsProtected);
                Assert.IsEmpty(changes);
                Assert.IsFalse(item.FreeCommand.CanExecute(null));
            }

            [Test]
            public void FreeCommand_AsksTheOwnerToFreeTheApp_UnlessItIsBusy()
            {
                using var apps = Create(out _, out var freed);

                apps.Apply(new[] { Group("a", 300) }, new HashSet<string>());
                var item = apps.Items[0];

                Assert.IsTrue(item.FreeCommand.CanExecute(null));
                item.FreeCommand.Execute(null);

                CollectionAssert.AreEqual(new[] { "a" }, freed);

                item.IsBusy = true;

                Assert.IsFalse(item.FreeCommand.CanExecute(null));
            }

            [Test]
            public void ProtectedApp_CannotBeFreed_AndExplainsWhy()
            {
                using var apps = Create(out _, out var freed);

                apps.Apply(new[] { Group("a", 300) }, new HashSet<string>());
                var item = apps.Items[0];

                Assert.IsNull(item.FreeToolTip);
                Assert.IsTrue(item.FreeCommand.CanExecute(null));

                item.IsProtected = true;

                Assert.IsFalse(item.FreeCommand.CanExecute(null));
                Assert.AreEqual(Localizer.String.ProtectedAppNoFree, item.FreeToolTip);

                item.SetProtectedSilently(false);

                Assert.IsTrue(item.FreeCommand.CanExecute(null));
                Assert.IsNull(item.FreeToolTip);
            }

            [Test]
            public void FilterChangedDuringARefresh_RunsAgainWhenItFinishes()
            {
                var calls = 0;
                using var release = new System.Threading.ManualResetEventSlim(false);
                using var apps = new AppsViewModel(() =>
                {
                    if (System.Threading.Interlocked.Increment(ref calls) == 1)
                        release.Wait(5000);

                    return new List<ProcessEntry>();
                }, () => new HashSet<string>(), (name, value) => { }, item => { }, null);

                apps.SetActive(true);
                System.Threading.Thread.Sleep(300);
                apps.Filter = "chrome";
                release.Set();
                System.Threading.Thread.Sleep(1000);

                Assert.GreaterOrEqual(calls, 2, "The refresh did not run again with the new filter");
            }

            [Test]
            public void CountText_IsEmptyForOneProcess()
            {
                using var apps = Create(out _, out _);

                apps.Apply(new[] { Group("a", 300), Group("b", 200, 12) }, new HashSet<string>());

                Assert.AreEqual(string.Empty, apps.Items[0].CountText);
                StringAssert.EndsWith("12", apps.Items[1].CountText);
            }

            [Test]
            public void SetActive_StartsAndStopsTheRefresh()
            {
                var snapshots = 0;
                using var apps = new AppsViewModel(() => { snapshots++; return new List<ProcessEntry>(); }, () => new HashSet<string>(), (name, value) => { }, item => { }, null);

                apps.SetActive(true);
                System.Threading.Thread.Sleep(300);
                apps.SetActive(false);

                var count = snapshots;

                System.Threading.Thread.Sleep(4000);

                Assert.GreaterOrEqual(count, 1);
                Assert.AreEqual(count, snapshots, "The list kept refreshing after the tab was hidden");
            }
        }

        [TestFixture]
        public class ExclusionTests
        {
            [TestCase("chrome.exe", true)]
            [TestCase("CHROME", true)]
            [TestCase(" chrome ", true)]
            [TestCase("firefox", false)]
            [TestCase("", false)]
            [TestCase(null, false)]
            public void IsExcluded_IgnoresCaseAndExtension(string name, bool expected)
            {
                Assert.AreEqual(expected, AppGrouper.IsExcluded(name, new[] { "chrome", "Notepad.exe" }));
            }

            [Test]
            public void IsExcluded_EmptyList_IsFalse()
            {
                Assert.IsFalse(AppGrouper.IsExcluded("chrome", new string[0]));
                Assert.IsFalse(AppGrouper.IsExcluded("chrome", null));
            }
        }

        [TestFixture]
        public class DiagnosticsTests
        {
            [TestCase(255, 0, 128, 255, "#FF0080")]
            [TestCase(0, 100, 0, 255, "#006400")]
            [TestCase(10, 255, 255, 255, "#0AFFFF")]
            [TestCase(1, 2, 3, 128, "#80010203")]
            public void FormatColor_UsesHex(int r, int g, int b, int a, string expected)
            {
                Assert.AreEqual(expected, DiagnosticsReport.FormatColor(System.Windows.Media.Color.FromArgb((byte)a, (byte)r, (byte)g, (byte)b)));
            }

            [Test]
            public void DescribeSettings_ColorsAreHex_NotTypeNames()
            {
                var settings = DiagnosticsReport.DescribeSettings();
                var color = settings.Single(pair => pair.Key == nameof(Settings.TrayIconDangerColor)).Value;

                StringAssert.IsMatch("^#[0-9A-F]{6}([0-9A-F]{2})?$", color);
                Assert.IsFalse(settings.Any(pair => pair.Value.Contains("System.Windows") || pair.Value.Contains("System.Drawing")));
            }

            [Test]
            public void GetDefaultFileName_HasTheDateAndTime()
            {
                Assert.AreEqual("RamSweep-diagnostics-20261216-0905.txt", DiagnosticsReport.GetDefaultFileName(new DateTime(2026, 12, 16, 9, 5, 30)));
            }

            [Test]
            public void Build_HasEverySection_AndNoNetworkOrUserData()
            {
                var memory = new Memory(new Structs.Windows.MemoryStatusEx { AvailPhys = 8192 * Mb, TotalPhys = 16384 * Mb, MemoryLoad = 50 });
                var status = new[] { new StatusLine("Commit charge", "90%", "too high", true) };
                var apps = new[] { new AppGroup("chrome", "chrome", 3, 600 * Mb, true, false) };

                var report = DiagnosticsReport.Build(new DateTime(2026, 12, 16, 9, 5, 30), "3.0.38.0", "Windows 11, build 22631, 64-bit", ".NET Framework 4.8", true, new[] { new KeyValuePair<string, string>("Language", "en") }, memory, status, "Dry run text", apps);

                foreach (var section in new[] { "[App]", "[Settings]", "[Memory]", "[System status]", "[Dry run: automatic optimization]", "[Top apps]" })
                    StringAssert.Contains(section, report);

                StringAssert.Contains("Version: 3.0.38.0", report);
                StringAssert.Contains("Elevated (administrator): yes", report);
                StringAssert.Contains("Language: en", report);
                StringAssert.Contains("Commit charge: 90% (warning: too high)", report);
                StringAssert.Contains("Dry run text", report);
                StringAssert.Contains("chrome", report);
                StringAssert.DoesNotContain(Environment.UserName + "\\", report);
            }

            [Test]
            public void DescribeSettings_ListsTheSettings_ExceptSecrets()
            {
                var names = DiagnosticsReport.DescribeSettings().Select(pair => pair.Key).ToList();

                CollectionAssert.Contains(names, nameof(Settings.Language));
                CollectionAssert.Contains(names, nameof(Settings.MemoryAreas));
                CollectionAssert.Contains(names, nameof(Settings.ProcessExclusionList));
                Assert.IsFalse(names.Any(name => name.IndexOf("token", StringComparison.OrdinalIgnoreCase) >= 0 || name.IndexOf("password", StringComparison.OrdinalIgnoreCase) >= 0));
            }

            [Test]
            public void LoadEnglish_ReadsTheEmbeddedTexts()
            {
                var english = DiagnosticsReport.LoadEnglish();

                Assert.IsNotNull(english);
                Assert.AreEqual("Running", english.Running);
            }
        }

        [TestFixture]
        public class AppTrimMessageTests
        {
            private static Memory Memory(long availableMb, long standbyMb)
            {
                return new Memory(new Structs.Windows.MemoryStatusEx { AvailPhys = availableMb * Mb, TotalPhys = 16L * 1024 * Mb, MemoryLoad = 50 })
                {
                    StandbyList = new MemorySize(standbyMb * Mb)
                };
            }

            [Test]
            public void Describe_EverythingInUse_SaysSoInsteadOfClaimingAResult()
            {
                var text = MainViewModel.DescribeAppTrim(new AppTrimResult { InUse = 3 }, OptimizationResult.Measure(Memory(4000, 1000), Memory(5000, 1000)), "chrome", Localizer.String, CultureInfo.InvariantCulture);

                StringAssert.Contains("chrome", text);
                Assert.AreEqual(string.Format(CultureInfo.InvariantCulture, Localizer.String.AppNothingToTrim, "chrome"), text);
            }

            [Test]
            public void Describe_NothingTrimmed_IsUnchanged()
            {
                var text = MainViewModel.DescribeAppTrim(new AppTrimResult { Failed = 2 }, OptimizationResult.Measure(Memory(4000, 1000), Memory(4000, 1000)), "chrome", Localizer.String, CultureInfo.InvariantCulture);

                Assert.AreEqual(Localizer.String.MemoryUnchanged, text);
            }

            [Test]
            public void Describe_Trimmed_UsesTheHonestWording()
            {
                var measured = OptimizationResult.Measure(Memory(4000, 1000), Memory(4300, 1000));
                var text = MainViewModel.DescribeAppTrim(new AppTrimResult { Trimmed = 4 }, measured, "chrome", Localizer.String, CultureInfo.InvariantCulture);

                Assert.AreEqual(measured.Format(Localizer.String.MemoryFreedWithAvailable, Localizer.String.MemoryAvailableChange, Localizer.String.MemoryUnchanged, CultureInfo.InvariantCulture), text);
                StringAssert.DoesNotContain(" 0 ", text);
            }
        }

        [TestFixture]
        public class LocalizationTests
        {
            private static readonly string[] Keys =
            {
                "Apps", "AppsDescription", "AppNothingToTrim", "CanFreeAbout", "CommitCharge", "Disabled", "Enabled", "DiagnosticsFailed", "DiagnosticsSaved", "ExportDiagnostics",
                "FilterApps", "FreeAppMemory", "KernelPools", "MemoryCompression", "NoAppsFound", "PageFile", "ProtectApp", "ProtectedAppNoFree", "ProtectedSystemProcess", "Running", "Stopped",
                "SystemStatus", "WarningCommitHigh", "WarningCompressionOff", "WarningNoPageFile"
            };

            private static readonly string[] Placeholders = { "AppNothingToTrim", "CanFreeAbout", "DiagnosticsFailed", "DiagnosticsSaved" };

            private static string Directory
            {
                get { return Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory, "..", "..", "..", "Resources", "Localization")); }
            }

            private static Localization Read(string file)
            {
                using (var stream = File.OpenRead(file))
                    return (Localization)new DataContractJsonSerializer(typeof(Localization)).ReadObject(stream);
            }

            private static string Text(Localization localization, string name)
            {
                return (string)typeof(Localization).GetProperty(name).GetValue(localization, null);
            }

            [Test]
            public void NewStrings_AreTranslatedInEveryLanguage()
            {
                var files = System.IO.Directory.GetFiles(Directory, "*.json");
                var english = Read(Path.Combine(Directory, "English.json"));

                Assert.AreEqual(32, files.Length);

                foreach (var file in files)
                {
                    var localization = Read(file);

                    foreach (var key in Keys)
                    {
                        var text = Text(localization, key);

                        Assert.IsFalse(string.IsNullOrWhiteSpace(text), "{0}: {1} is empty", Path.GetFileName(file), key);

                        // "Apps" is the same word in some languages
                        if (!file.EndsWith("English.json", StringComparison.OrdinalIgnoreCase) && key != "Apps")
                            Assert.AreNotEqual(Text(english, key), text, "{0}: {1} is not translated", Path.GetFileName(file), key);
                    }

                    foreach (var key in Placeholders)
                        StringAssert.Contains("{0}", Text(localization, key), Path.GetFileName(file) + " " + key);
                }
            }
        }
    }
}
