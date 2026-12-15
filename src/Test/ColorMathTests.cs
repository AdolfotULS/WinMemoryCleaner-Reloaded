#nullable enable

using NUnit.Framework;
using System.Drawing;

#pragma warning disable CS1591

namespace WinMemoryCleaner.Test
{
    /// <summary>
    /// Tests for the pure HSV/RGB/hex math behind the color picker.
    /// </summary>
    [TestFixture]
    public class ColorMathTests
    {
        [TestCase(0, 1, 1, 255, 0, 0)]
        [TestCase(60, 1, 1, 255, 255, 0)]
        [TestCase(120, 1, 1, 0, 255, 0)]
        [TestCase(180, 1, 1, 0, 255, 255)]
        [TestCase(240, 1, 1, 0, 0, 255)]
        [TestCase(300, 1, 1, 255, 0, 255)]
        [TestCase(0, 0, 1, 255, 255, 255)]
        [TestCase(0, 0, 0, 0, 0, 0)]
        [TestCase(200, 0, 0.5, 128, 128, 128)]
        [TestCase(0, 0, 0.5, 128, 128, 128)]
        [TestCase(120, 1, 0, 0, 0, 0)]
        [TestCase(0, 1, 0.5, 128, 0, 0)]
        [TestCase(210, 0.5, 0.5, 64, 96, 128)]
        public void HsvToRgb_KnownColors(double h, double s, double v, int r, int g, int b)
        {
            Assert.AreEqual(((byte)r, (byte)g, (byte)b), ColorMath.HsvToRgb(h, s, v));
        }

        [TestCase(360, 0)]
        [TestCase(720, 0)]
        [TestCase(-30, 330)]
        [TestCase(-360, 0)]
        [TestCase(420, 60)]
        [TestCase(-300, 60)]
        [TestCase(double.NaN, 0)]
        public void HsvToRgb_HueWrapsAround(double hue, double equivalentHue)
        {
            Assert.AreEqual(ColorMath.HsvToRgb(equivalentHue, 1, 1), ColorMath.HsvToRgb(hue, 1, 1));
        }

        [Test]
        public void HsvToRgb_Hue0And360GiveTheSameColor()
        {
            Assert.AreEqual(ColorMath.HsvToRgb(0, 0.8, 0.9), ColorMath.HsvToRgb(360, 0.8, 0.9));
        }

        [Test]
        public void HsvToRgb_NegativeHue_Is330()
        {
            Assert.AreEqual(((byte)255, (byte)0, (byte)128), ColorMath.HsvToRgb(-30, 1, 1));
        }

        [TestCase(0, 2, 1, 0, 1, 1)]
        [TestCase(0, -1, 1, 0, 0, 1)]
        [TestCase(0, 1, 5, 0, 1, 1)]
        [TestCase(0, 1, -5, 0, 1, 0)]
        [TestCase(120, double.NaN, 1, 120, 0, 1)]
        [TestCase(120, 1, double.PositiveInfinity, 120, 1, 1)]
        public void HsvToRgb_ClampsSaturationAndValue(double h, double s, double v, double ch, double cs, double cv)
        {
            Assert.AreEqual(ColorMath.HsvToRgb(ch, cs, cv), ColorMath.HsvToRgb(h, s, v));
        }

        [TestCase(255, 0, 0, 0, 1, 1)]
        [TestCase(255, 255, 0, 60, 1, 1)]
        [TestCase(0, 255, 0, 120, 1, 1)]
        [TestCase(0, 255, 255, 180, 1, 1)]
        [TestCase(0, 0, 255, 240, 1, 1)]
        [TestCase(255, 0, 255, 300, 1, 1)]
        [TestCase(255, 255, 255, 0, 0, 1)]
        [TestCase(0, 0, 0, 0, 0, 0)]
        [TestCase(128, 128, 128, 0, 0, 128 / 255.0)]
        [TestCase(51, 51, 51, 0, 0, 0.2)]
        [TestCase(255, 0, 128, 329.88235294117646, 1, 1)]
        public void RgbToHsv_KnownColors(int r, int g, int b, double h, double s, double v)
        {
            var hsv = ColorMath.RgbToHsv((byte)r, (byte)g, (byte)b);

            Assert.AreEqual(h, hsv.Hue, 1e-9);
            Assert.AreEqual(s, hsv.Saturation, 1e-9);
            Assert.AreEqual(v, hsv.Value, 1e-9);
        }

        [TestCase(0)]
        [TestCase(1)]
        [TestCase(77)]
        [TestCase(200)]
        [TestCase(255)]
        public void RgbToHsv_Grays_HaveHueAndSaturationZero(int level)
        {
            var hsv = ColorMath.RgbToHsv((byte)level, (byte)level, (byte)level);

            Assert.AreEqual(0, hsv.Hue);
            Assert.AreEqual(0, hsv.Saturation);
        }

        [Test]
        public void RgbToHsv_Black_HasValueZero()
        {
            Assert.AreEqual(0, ColorMath.RgbToHsv(0, 0, 0).Value);
        }

        [TestCase(255, 0, 1)]
        [TestCase(255, 1, 0)]
        [TestCase(1, 0, 255)]
        [TestCase(0, 1, 255)]
        [TestCase(0, 255, 1)]
        [TestCase(1, 255, 0)]
        public void RgbToHsv_HueIsAlwaysInRange(int r, int g, int b)
        {
            var hue = ColorMath.RgbToHsv((byte)r, (byte)g, (byte)b).Hue;

            Assert.GreaterOrEqual(hue, 0);
            Assert.Less(hue, 360);
        }

        [TestCase(0, 100, 100)]
        [TestCase(30, 100, 100)]
        [TestCase(90, 50, 80)]
        [TestCase(150, 25, 60)]
        [TestCase(210, 75, 90)]
        [TestCase(270, 100, 50)]
        [TestCase(330, 40, 100)]
        [TestCase(359, 100, 100)]
        public void HsvToRgbToHsv_RoundTripsWithinTolerance(int h, int sPercent, int vPercent)
        {
            double s = sPercent / 100.0;
            double v = vPercent / 100.0;

            var rgb = ColorMath.HsvToRgb(h, s, v);
            var hsv = ColorMath.RgbToHsv(rgb.R, rgb.G, rgb.B);

            Assert.AreEqual(h, hsv.Hue, 2.0, "hue");
            Assert.AreEqual(s, hsv.Saturation, 0.02, "saturation");
            Assert.AreEqual(v, hsv.Value, 0.01, "value");
        }

        [Test]
        public void RgbToHsvToRgb_PreservesEveryByteOnASampleGrid()
        {
            for (int r = 0; r <= 255; r += 17)
                for (int g = 0; g <= 255; g += 17)
                    for (int b = 0; b <= 255; b += 17)
                    {
                        var hsv = ColorMath.RgbToHsv((byte)r, (byte)g, (byte)b);
                        var rgb = ColorMath.HsvToRgb(hsv.Hue, hsv.Saturation, hsv.Value);

                        Assert.AreEqual(((byte)r, (byte)g, (byte)b), rgb, "rgb(" + r + "," + g + "," + b + ")");
                    }
        }

        [TestCase(255, 0, 0, "#FF0000")]
        [TestCase(0, 0, 0, "#000000")]
        [TestCase(255, 255, 255, "#FFFFFF")]
        [TestCase(1, 2, 3, "#010203")]
        [TestCase(171, 205, 239, "#ABCDEF")]
        [TestCase(0, 100, 0, "#006400")]
        public void ToHex_IsUpperCaseWithHash(int r, int g, int b, string expected)
        {
            Assert.AreEqual(expected, ColorMath.ToHex((byte)r, (byte)g, (byte)b));
        }

        [TestCase("#FF8000", 255, 128, 0)]
        [TestCase("FF8000", 255, 128, 0)]
        [TestCase("#ff8000", 255, 128, 0)]
        [TestCase("ff8000", 255, 128, 0)]
        [TestCase("#aBcDeF", 171, 205, 239)]
        [TestCase("  #123456  ", 18, 52, 86)]
        [TestCase("\t123456\r\n", 18, 52, 86)]
        [TestCase("#000000", 0, 0, 0)]
        [TestCase("#FFFFFF", 255, 255, 255)]
        public void TryParseHex_AcceptsValidInput(string text, int r, int g, int b)
        {
            Assert.IsTrue(ColorMath.TryParseHex(text, out var pr, out var pg, out var pb));
            Assert.AreEqual(((byte)r, (byte)g, (byte)b), (pr, pg, pb));
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("   ")]
        [TestCase("#")]
        [TestCase("#FFF")]
        [TestCase("FFF")]
        [TestCase("#FF8000FF")]
        [TestCase("FF8000FF")]
        [TestCase("#FF80")]
        [TestCase("#GG0000")]
        [TestCase("#12345Z")]
        [TestCase("##123456")]
        [TestCase("#12 3456")]
        [TestCase("DarkGreen")]
        [TestCase("0x123456")]
        [TestCase("+12345")]
        public void TryParseHex_RejectsInvalidInput_AndZeroesOutputs(string? text)
        {
            Assert.IsFalse(ColorMath.TryParseHex(text, out var r, out var g, out var b));
            Assert.AreEqual(((byte)0, (byte)0, (byte)0), (r, g, b));
        }

        [TestCase(0, 0, 0)]
        [TestCase(18, 52, 86)]
        [TestCase(255, 128, 1)]
        public void ToHex_ThenTryParseHex_RoundTrips(int r, int g, int b)
        {
            Assert.IsTrue(ColorMath.TryParseHex(ColorMath.ToHex((byte)r, (byte)g, (byte)b), out var pr, out var pg, out var pb));
            Assert.AreEqual(((byte)r, (byte)g, (byte)b), (pr, pg, pb));
        }
    }

    /// <summary>
    /// Tray colors written by older versions must keep reading the same through Settings. Uses the in-memory store, never the registry.
    /// </summary>
    [TestFixture]
    public class TrayColorSettingsRoundTripTests
    {
        private ISettingsStore? _previousStore;

        [SetUp]
        public void SetUp()
        {
            _previousStore = Settings.Store;
            Settings.Store = new MemorySettingsStore();
            Settings.Reset(true);
        }

        [TearDown]
        public void TearDown()
        {
            Settings.Store = _previousStore!;
            Settings.Load();
        }

        private static int Argb(System.Drawing.Brush brush)
        {
            return ((SolidBrush)brush).Color.ToArgb();
        }

        private static void WriteRaw(string name, object value)
        {
            using (var key = Settings.Store.CreateKey(Constants.App.Registry.Key.Settings))
                key!.SetValue(name, value);
        }

        [TestCase("TrayIconBackgroundColor")]
        [TestCase("TrayIconDangerColor")]
        [TestCase("TrayIconOptimizingColor")]
        [TestCase("TrayIconTextColor")]
        [TestCase("TrayIconWarningColor")]
        public void Load_ReadsHexWithAlphaAsWrittenBySave(string name)
        {
            WriteRaw(name, "#FF006400");

            Settings.Load();

            Assert.AreEqual(Color.FromArgb(0xFF, 0x00, 0x64, 0x00).ToArgb(), Argb(Get(name)));
        }

        [TestCase("DarkGreen", 0xFF006400)]
        [TestCase("DarkGoldenrod", 0xFFB8860B)]
        [TestCase("DarkRed", 0xFF8B0000)]
        [TestCase("DimGray", 0xFF696969)]
        [TestCase("White", 0xFFFFFFFF)]
        public void Load_ReadsNamedColors(string colorName, long argb)
        {
            WriteRaw("TrayIconBackgroundColor", colorName);

            Settings.Load();

            Assert.AreEqual(unchecked((int)argb), Argb(Settings.TrayIconBackgroundColor));
        }

        [TestCase("#123456")]
        [TestCase("#FF123456")]
        public void Load_ReadsCustomHexColors(string raw)
        {
            WriteRaw("TrayIconTextColor", raw);

            Settings.Load();

            Assert.AreEqual(0x123456, Argb(Settings.TrayIconTextColor) & 0xFFFFFF);
        }

        [Test]
        public void SaveThenLoad_KeepsACustomColor()
        {
            var custom = Color.FromArgb(0xFF, 0x12, 0x34, 0x56);
            Settings.TrayIconDangerColor = new SolidBrush(custom);

            Settings.Save();
            Settings.TrayIconDangerColor = System.Drawing.Brushes.Black;
            Settings.Load();

            Assert.AreEqual(custom.ToArgb(), Argb(Settings.TrayIconDangerColor));
        }

        [Test]
        public void Save_WritesHexWithAlpha()
        {
            Settings.TrayIconWarningColor = new SolidBrush(Color.FromArgb(0xFF, 0x12, 0x34, 0x56));

            Settings.Save();

            using (var key = Settings.Store.OpenKey(Constants.App.Registry.Key.Settings))
                Assert.AreEqual("#FF123456", key!.GetValue("TrayIconWarningColor"));
        }

        [TestCase("not a color")]
        [TestCase("#ZZZZZZ")]
        public void Load_InvalidValue_FallsBackToTheDefault(string raw)
        {
            var expected = Argb(Settings.TrayIconBackgroundColor);
            WriteRaw("TrayIconBackgroundColor", raw);

            Settings.Load();

            Assert.AreEqual(expected, Argb(Settings.TrayIconBackgroundColor));
        }

        private static System.Drawing.Brush Get(string name)
        {
            switch (name)
            {
                case "TrayIconBackgroundColor": return Settings.TrayIconBackgroundColor;
                case "TrayIconDangerColor": return Settings.TrayIconDangerColor;
                case "TrayIconOptimizingColor": return Settings.TrayIconOptimizingColor;
                case "TrayIconTextColor": return Settings.TrayIconTextColor;
                default: return Settings.TrayIconWarningColor;
            }
        }
    }
}
