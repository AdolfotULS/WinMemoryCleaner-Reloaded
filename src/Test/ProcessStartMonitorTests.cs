using NUnit.Framework;

#pragma warning disable CS1591 // Missing XML comment for publicly visible type or member

namespace WinMemoryCleaner.Test
{
    [TestFixture]
    public class ProcessStartMonitorTests
    {
        [Test]
        public void Check_FirstCheck_OnlyRecordsRunningProcesses()
        {
            var monitor = new ProcessStartMonitor();

            Assert.IsNull(monitor.Check(new[] { "pbidesktop" }, new[] { "PBIDesktop", "explorer" }));
        }

        [Test]
        public void Check_WatchedProcessStarts_ReturnsIt()
        {
            var monitor = new ProcessStartMonitor();

            monitor.Check(new[] { "pbidesktop" }, new[] { "explorer" });

            Assert.AreEqual("pbidesktop", monitor.Check(new[] { "pbidesktop" }, new[] { "explorer", "PBIDesktop" }));
        }

        [Test]
        public void Check_WatchedProcessKeepsRunning_ReturnsNull()
        {
            var monitor = new ProcessStartMonitor();

            monitor.Check(new[] { "pbidesktop" }, new[] { "explorer" });
            monitor.Check(new[] { "pbidesktop" }, new[] { "explorer", "PBIDesktop" });

            Assert.IsNull(monitor.Check(new[] { "pbidesktop" }, new[] { "explorer", "PBIDesktop" }));
        }

        [Test]
        public void Check_WatchedProcessRestarts_ReturnsItAgain()
        {
            var monitor = new ProcessStartMonitor();

            monitor.Check(new[] { "pbidesktop" }, new[] { "PBIDesktop" });
            monitor.Check(new[] { "pbidesktop" }, new string[0]);

            Assert.AreEqual("pbidesktop", monitor.Check(new[] { "pbidesktop" }, new[] { "PBIDesktop" }));
        }

        [Test]
        public void Check_UnwatchedProcessStarts_ReturnsNull()
        {
            var monitor = new ProcessStartMonitor();

            monitor.Check(new[] { "pbidesktop" }, new[] { "explorer" });

            Assert.IsNull(monitor.Check(new[] { "pbidesktop" }, new[] { "explorer", "chrome" }));
        }

        [Test]
        public void ProcessStartReason_HasText()
        {
            Assert.AreEqual(Localizer.String.ProcessStart, Enums.Memory.Optimization.Reason.ProcessStart.GetString());
        }
    }
}

#pragma warning restore CS1591 // Missing XML comment for publicly visible type or member
