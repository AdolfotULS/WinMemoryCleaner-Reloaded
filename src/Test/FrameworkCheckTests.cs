using NUnit.Framework;

#pragma warning disable CS1591

namespace WinMemoryCleaner.Test
{
    [TestFixture]
    public class FrameworkCheckTests
    {
        [Test]
        public void GetInstalledRelease_RunningOnNet48_IsSupported()
        {
            Assert.IsTrue(FrameworkCheck.IsSupported(FrameworkCheck.GetInstalledRelease()));
        }

        [TestCase("/Service")]
        [TestCase("/Silent")]
        [TestCase("/Install")]
        [TestCase("/Uninstall")]
        [TestCase("/Reset")]
        [TestCase("/Optimize")]
        public void IsInteractive_NonAppStart_IsFalse(string argument)
        {
            Assert.IsFalse(FrameworkCheck.IsInteractive(new[] { argument }));
        }

        [TestCase(null, false)]
        [TestCase(378389, false)]
        [TestCase(528039, false)]
        [TestCase(528040, true)]
        [TestCase(528049, true)]
        [TestCase(533320, true)]
        public void IsSupported_Release_MatchesNet48OrLater(int? release, bool expected)
        {
            Assert.AreEqual(expected, FrameworkCheck.IsSupported(release));
        }

        [Test]
        public void Message_IncludesDownloadAndLegacyRelease()
        {
            StringAssert.Contains(FrameworkCheck.DownloadUrl, FrameworkCheck.Message);
            StringAssert.Contains(FrameworkCheck.LegacyReleaseUrl, FrameworkCheck.Message);
        }
    }
}
