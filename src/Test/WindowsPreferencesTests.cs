#nullable enable

using NUnit.Framework;
using System.Globalization;

#pragma warning disable CS1591

namespace RamSweep.Test
{
    [TestFixture]
    public class WindowsPreferencesTests
    {
        private static readonly string[] Available = { "en", "es", "el", "pt-BR", "pt-PT", "zh-Hans", "zh-Hant", "sr-Latn" };

        [TestCase("es-ES", "en-US", ExpectedResult = "es")]
        [TestCase("es-CL", "el-GR", ExpectedResult = "es")]
        [TestCase("pt-BR", "en-US", ExpectedResult = "pt-BR")]
        [TestCase("zh-CN", "en-US", ExpectedResult = "zh-Hans")]
        [TestCase("zh-TW", "en-US", ExpectedResult = "zh-Hant")]
        [TestCase("sr-Latn-RS", "en-US", ExpectedResult = "sr-Latn")]
        [TestCase("sw-KE", "es-CL", ExpectedResult = "es")]
        public string? GetWindowsLanguageName_PrefersTheDisplayLanguage(string displayLanguage, string regionalFormat)
        {
            return Localizer.GetWindowsLanguageName(Available, new CultureInfo(displayLanguage), new CultureInfo(regionalFormat));
        }

        [Test]
        public void GetWindowsLanguageName_WithoutMatch_ReturnsNull()
        {
            Assert.IsNull(Localizer.GetWindowsLanguageName(Available, new CultureInfo("sw-KE"), CultureInfo.InvariantCulture, null));
        }

        [TestCase(12, ExpectedResult = 12)]
        [TestCase(15, ExpectedResult = 15)]
        [TestCase(13.5, ExpectedResult = 14)]
        [TestCase(8, ExpectedResult = TypeScale.MinimumFontSize)]
        [TestCase(27, ExpectedResult = TypeScale.MaximumFontSize)]
        [TestCase(0, ExpectedResult = 12)]
        [TestCase(double.NaN, ExpectedResult = 12)]
        public double FromWindows_RoundsIntoTheSliderRange(double messageFontSize)
        {
            return TypeScale.FromWindows(messageFontSize);
        }

        [Test]
        public void Resolve_FollowsWindowsOrTheSlider()
        {
            Assert.AreEqual(12, TypeScale.Resolve(true, 16, 12));
            Assert.AreEqual(16, TypeScale.Resolve(false, 16, 12));
            Assert.AreEqual(TypeScale.MinimumFontSize, TypeScale.Resolve(false, 4, 12));
            Assert.AreEqual(12, TypeScale.Resolve(false, 0, 12));
        }

        [Test]
        public void FontSizeFollowsWindows_IsOnByDefaultAndSaved()
        {
            var previousStore = Settings.Store;

            try
            {
                Settings.Store = new MemorySettingsStore();
                Settings.Reset();

                Assert.IsTrue(Settings.FontSizeFollowsWindows);

                Settings.FontSizeFollowsWindows = false;
                Settings.Save();
                Settings.FontSizeFollowsWindows = true;
                Settings.Load();

                Assert.IsFalse(Settings.FontSizeFollowsWindows);
            }
            finally
            {
                Settings.Store = previousStore;
                Settings.Load();
            }
        }
    }
}
