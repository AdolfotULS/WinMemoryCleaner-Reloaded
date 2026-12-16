using System;
using System.Globalization;
using NUnit.Framework;

#pragma warning disable CS1591 // Missing XML comment for publicly visible type or member

namespace RamSweep.Test
{
    [TestFixture]
    public class PauseAndResultTests
    {
        private const long Mb = 1024 * 1024;
        private static readonly Version Version = new Version(3, 0, 36, 0);
        private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;

        // Pause

        [Test]
        public void GetActiveUntil_FutureTicks_ReturnsTheEnd()
        {
            var now = new DateTime(2026, 1, 1, 10, 0, 0, DateTimeKind.Utc);
            var until = now.AddMinutes(30);

            Assert.AreEqual(until, AutoOptimizationPause.GetActiveUntil(until.Ticks, now));
        }

        [TestCase(null)]
        [TestCase(0L)]
        [TestCase(-5L)]
        public void GetActiveUntil_NoPause_ReturnsNull(long? ticks)
        {
            Assert.IsNull(AutoOptimizationPause.GetActiveUntil(ticks, DateTime.UtcNow));
        }

        [Test]
        public void GetActiveUntil_ExpiredPause_ReturnsNull()
        {
            var now = new DateTime(2026, 1, 1, 10, 0, 0, DateTimeKind.Utc);

            Assert.IsNull(AutoOptimizationPause.GetActiveUntil(now.Ticks, now));
            Assert.IsNull(AutoOptimizationPause.GetActiveUntil(now.AddSeconds(-1).Ticks, now));
        }

        [TestCase("90", true, 90)]
        [TestCase("1", true, 1)]
        [TestCase("99999999", true, AutoOptimizationPause.MaxMinutes)]
        [TestCase("0", false, 60)]
        [TestCase("-5", false, 60)]
        [TestCase("1.5", false, 60)]
        [TestCase("abc", false, 60)]
        [TestCase("", false, 60)]
        [TestCase(null, false, 60)]
        public void TryParseMinutes_ParsesPositiveWholeNumbers(string value, bool expected, int expectedMinutes)
        {
            int minutes;

            Assert.AreEqual(expected, AutoOptimizationPause.TryParseMinutes(value, out minutes));
            Assert.AreEqual(expectedMinutes, minutes);
        }

        [Test]
        public void FormatUntil_SameDay_ShowsOnlyTheTime()
        {
            var now = new DateTime(2026, 1, 1, 10, 0, 0);

            Assert.AreEqual(new DateTime(2026, 1, 1, 11, 0, 0).ToString("t", Culture), AutoOptimizationPause.FormatUntil(new DateTime(2026, 1, 1, 11, 0, 0), now, Culture));
            Assert.AreEqual(new DateTime(2026, 1, 2, 9, 0, 0).ToString("g", Culture), AutoOptimizationPause.FormatUntil(new DateTime(2026, 1, 2, 9, 0, 0), now, Culture));
        }

        [Test]
        public void CommandLine_Pause_DefaultsToAnHour()
        {
            var commandLine = CommandLine.Parse(new[] { "/Pause" }, Version);

            Assert.AreEqual(Enums.StartupType.Pause, commandLine.StartupType);
            Assert.AreEqual(60, commandLine.PauseMinutes);
            Assert.IsFalse(commandLine.HasInvalidPauseMinutes);
        }

        [Test]
        public void CommandLine_PauseWithMinutes_UsesThem()
        {
            var commandLine = CommandLine.Parse(new[] { "-pause:15" }, Version);

            Assert.AreEqual(Enums.StartupType.Pause, commandLine.StartupType);
            Assert.AreEqual(15, commandLine.PauseMinutes);
        }

        [TestCase("/Pause:0")]
        [TestCase("/Pause:abc")]
        [TestCase("/Pause:")]
        public void CommandLine_PauseWithInvalidMinutes_IsFlagged(string argument)
        {
            var commandLine = CommandLine.Parse(new[] { argument }, Version);

            Assert.AreEqual(Enums.StartupType.Pause, commandLine.StartupType);
            Assert.IsTrue(commandLine.HasInvalidPauseMinutes);
        }

        [Test]
        public void CommandLine_Resume_SetsStartupType()
        {
            Assert.AreEqual(Enums.StartupType.Resume, CommandLine.Parse(new[] { "/Resume" }, Version).StartupType);
        }

        // Quiet notifications

        [TestCase(0, false, true)]  // QUNS_ACCEPTS_NOTIFICATIONS... any non-quiet state
        [TestCase(5, false, true)]  // QUNS_ACCEPTS_NOTIFICATIONS
        [TestCase(QuietNotifications.Unknown, false, true)]
        [TestCase(1, false, false)] // QUNS_NOT_PRESENT
        [TestCase(1, true, false)]
        [TestCase(2, false, false)] // QUNS_BUSY
        [TestCase(3, false, false)] // QUNS_RUNNING_D3D_FULL_SCREEN
        [TestCase(4, false, false)] // QUNS_PRESENTATION_MODE
        [TestCase(6, false, false)] // QUNS_QUIET_TIME
        [TestCase(3, true, true)]   // warnings and errors still get through
        [TestCase(6, true, true)]
        public void ShouldShow_FollowsTheUserNotificationState(int state, bool isImportant, bool expected)
        {
            Assert.AreEqual(expected, QuietNotifications.ShouldShow(state, isImportant));
        }

        // Honest results

        private static Memory CreateMemory(long availableMb, long standbyMb)
        {
            var memory = new Memory(new Structs.Windows.MemoryStatusEx { AvailPhys = availableMb * Mb, TotalPhys = 16L * 1024 * Mb, MemoryLoad = 50 })
            {
                StandbyList = new MemorySize(standbyMb * Mb)
            };

            return memory;
        }

        private static string Describe(OptimizationResult result)
        {
            return result.Format("freed {0} (available {1})", "available {0}", "unchanged", Culture);
        }

        [Test]
        public void Measure_StandbyPurge_FreesMemoryButAvailableStaysTheSame()
        {
            // Available 4000 = free 1000 + standby 3000 -> free 2200 + standby 1800
            var result = OptimizationResult.Measure(CreateMemory(4000, 3000), CreateMemory(4000, 1800));

            Assert.AreEqual(1200 * Mb, result.FreeBytes);
            Assert.AreEqual(0, result.AvailableBytes);
            Assert.AreEqual(OptimizationResult.Kind.FreedAndAvailable, result.Description);
            Assert.AreEqual("freed 1.2 GB (available unchanged)", Describe(result));
        }

        [Test]
        public void Measure_FreedAndAvailableBothGrow_ShowsBoth()
        {
            var result = OptimizationResult.Measure(CreateMemory(4000, 3000), CreateMemory(4300, 1800));

            Assert.AreEqual(1500 * Mb, result.FreeBytes);
            Assert.AreEqual(300 * Mb, result.AvailableBytes);
            Assert.AreEqual("freed 1.5 GB (available +300 MB)", Describe(result));
        }

        [Test]
        public void Measure_OnlyAvailableGrows_NeverSaysFreedZero()
        {
            // Working set trimmed into the standby list: available +500, free unchanged
            var result = OptimizationResult.Measure(CreateMemory(4000, 3000), CreateMemory(4500, 3500));

            Assert.AreEqual(OptimizationResult.Kind.AvailableOnly, result.Description);
            Assert.AreEqual("available +500 MB", Describe(result));
            StringAssert.DoesNotContain("freed", Describe(result));
        }

        [Test]
        public void Measure_AvailableShrinks_ShowsTheSign()
        {
            var result = OptimizationResult.Measure(CreateMemory(4000, 3000), CreateMemory(3800, 2800));

            Assert.AreEqual("available -200 MB", Describe(result));
        }

        [Test]
        public void Measure_TinyChanges_AreUnchanged()
        {
            var result = OptimizationResult.Measure(CreateMemory(4000, 3000), CreateMemory(4000, 3000));

            Assert.AreEqual(OptimizationResult.Kind.Unchanged, result.Description);
            Assert.AreEqual("unchanged", Describe(result));
            Assert.AreEqual(0, result.GetPercentage(16L * 1024 * Mb));
        }

        [Test]
        public void Measure_UnknownStandbyList_FreeEqualsAvailable()
        {
            var result = OptimizationResult.Measure(CreateMemory(4000, 0), CreateMemory(4600, 0));

            Assert.AreEqual(600 * Mb, result.FreeBytes);
            Assert.AreEqual(600 * Mb, result.AvailableBytes);
            Assert.AreEqual("freed 600 MB (available +600 MB)", Describe(result));
        }

        [Test]
        public void GetPercentage_UsesTheHeadlineNumber()
        {
            var total = 16L * 1024 * Mb;

            Assert.AreEqual(OptimizationPolicy.GetPercentage(1500 * Mb, total), OptimizationResult.Measure(CreateMemory(4000, 3000), CreateMemory(4300, 1800)).GetPercentage(total), 0.0001);
            Assert.AreEqual(OptimizationPolicy.GetPercentage(500 * Mb, total), OptimizationResult.Measure(CreateMemory(4000, 3000), CreateMemory(4500, 3500)).GetPercentage(total), 0.0001);
        }
    }
}
