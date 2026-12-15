#nullable enable
using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Xml.Linq;

#pragma warning disable CS1591 // Missing XML comment for publicly visible type or member

namespace WinMemoryCleaner.Test
{
    /// <summary>
    /// Checks the Carbon &amp; Sky resources: theme tokens and their WCAG AA contrast, the embedded fonts, the icons and the type scale.
    /// </summary>
    [TestFixture, Apartment(ApartmentState.STA)]
    public class ThemeResourceTests
    {
        private static readonly string[] Tokens =
        {
            "Primary", "PrimaryContainer", "OnPrimary", "OnPrimaryContainer", "Surface", "SurfaceContainerLowest", "SurfaceContainerLow", "SurfaceContainer",
            "SurfaceContainerHigh", "SurfaceContainerHighest", "OnSurface", "OnSurfaceVariant", "Outline", "OutlineVariant", "Success", "Warning", "Danger"
        };

        private static readonly string[] Icons =
        {
            "IconAdd", "IconCheck", "IconCleaningServices", "IconClose", "IconExpandLess", "IconExpandMore", "IconHelpOutline",
            "IconMemory", "IconMoreHoriz", "IconRemove", "IconSchedule", "IconTune", "IconWidgets"
        };

        [OneTimeSetUp]
        public void EnsureApplication()
        {
            if (Application.Current == null)
                _ = new Application();
        }

        [TestCase(Enums.Theme.Dark)]
        [TestCase(Enums.Theme.Light)]
        public void Theme_HasEveryToken(Enums.Theme theme)
        {
            var dictionary = Load("Themes/" + theme + ".xaml");

            foreach (var token in Tokens)
            {
                Assert.IsInstanceOf<SolidColorBrush>(dictionary[token], token);
                Assert.IsTrue(((SolidColorBrush)dictionary[token]).IsFrozen, token);
                Assert.IsInstanceOf<Color>(dictionary[token + "Color"], token + "Color");
            }
        }

        [TestCase(Enums.Theme.Dark, "SecondaryForeground", 4.5)]
        [TestCase(Enums.Theme.Dark, "OnSurface", 4.5)]
        [TestCase(Enums.Theme.Dark, "OnSurfaceVariant", 4.5)]
        [TestCase(Enums.Theme.Dark, "Accent", 4.5)]
        [TestCase(Enums.Theme.Dark, "SecondaryDisabled", 4.5)]
        [TestCase(Enums.Theme.Dark, "SecondaryBorder", 3)]
        [TestCase(Enums.Theme.Dark, "MemoryBarIndicatorBackground", 3)]
        [TestCase(Enums.Theme.Dark, "MemoryBarTrackBackground", 3)]
        [TestCase(Enums.Theme.Light, "SecondaryForeground", 4.5)]
        [TestCase(Enums.Theme.Light, "OnSurface", 4.5)]
        [TestCase(Enums.Theme.Light, "OnSurfaceVariant", 4.5)]
        [TestCase(Enums.Theme.Light, "Accent", 4.5)]
        [TestCase(Enums.Theme.Light, "SecondaryDisabled", 4.5)]
        [TestCase(Enums.Theme.Light, "SecondaryBorder", 3)]
        [TestCase(Enums.Theme.Light, "MemoryBarIndicatorBackground", 3)]
        [TestCase(Enums.Theme.Light, "MemoryBarTrackBackground", 3)]
        public void Theme_MeetsWcagAaContrast(Enums.Theme theme, string foreground, double minimum)
        {
            var dictionary = Load("Themes/" + theme + ".xaml");

            foreach (var background in new[] { "PrimaryBackground", "SecondaryBackground", "CardBackground" })
            {
                var ratio = ContrastRatio((Color)dictionary[foreground + "Color"], (Color)dictionary[background + "Color"]);

                Assert.GreaterOrEqual(ratio, minimum, "{0} on {1}: {2:0.00}:1", foreground, background, ratio);
            }
        }

        [TestCase(Enums.Theme.Dark)]
        [TestCase(Enums.Theme.Light)]
        public void Theme_OnPrimaryMeetsWcagAaOnPrimary(Enums.Theme theme)
        {
            var dictionary = Load("Themes/" + theme + ".xaml");

            Assert.GreaterOrEqual(ContrastRatio((Color)dictionary["OnPrimaryColor"], (Color)dictionary["PrimaryColor"]), 4.5);
        }

        [TestCase(Enums.Theme.Dark)]
        [TestCase(Enums.Theme.Light)]
        public void Theme_OnPrimaryContainerMeetsWcagAaOnPrimaryContainer(Enums.Theme theme)
        {
            var dictionary = Load("Themes/" + theme + ".xaml");

            Assert.GreaterOrEqual(ContrastRatio((Color)dictionary["OnPrimaryContainerColor"], (Color)dictionary["PrimaryContainerColor"]), 4.5);
        }

        [TestCase("FontFamilyText", "Cascadia Mono", new[] { 400, 600 })]
        [TestCase("FontFamilyDisplay", "Cascadia Mono", new[] { 600 })]
        [TestCase("FontFamilyMono", "Cascadia Mono", new[] { 400, 600 })]
        public void Font_ResolvesToTheEmbeddedFamily(string key, string family, int[] weights)
        {
            var fontFamily = (FontFamily)Load("Resources/Typography.xaml")[key];

            foreach (var weight in weights)
            {
                var typeface = new Typeface(fontFamily, FontStyles.Normal, FontWeight.FromOpenTypeWeight(weight), FontStretches.Normal);

                Assert.IsTrue(typeface.TryGetGlyphTypeface(out var glyphTypeface), "{0} {1}", family, weight);
                Assert.That(glyphTypeface.Win32FamilyNames.Values.Concat(glyphTypeface.FamilyNames.Values), Has.Some.StartsWith(family), "{0} {1}", family, weight);
                Assert.AreEqual(weight, glyphTypeface.Weight.ToOpenTypeWeight(), "{0} {1}", family, weight);
                Assert.That(glyphTypeface.FontUri.ToString(), Does.Contain("Resources/Fonts/"), "{0} {1}", family, weight);
            }
        }

        [Test]
        public void Icons_AreFrozenGeometriesInA24PixelBox()
        {
            var dictionary = Load("Resources/Icons.xaml");

            foreach (var icon in Icons)
            {
                var geometry = dictionary[icon] as Geometry;

                Assert.IsNotNull(geometry, icon);
                Assert.IsTrue(geometry!.IsFrozen, icon);
                Assert.IsFalse(geometry.Bounds.IsEmpty, icon);
                Assert.That(geometry.Bounds.Left, Is.GreaterThanOrEqualTo(-0.01), icon);
                Assert.That(geometry.Bounds.Top, Is.GreaterThanOrEqualTo(-0.01), icon);
                Assert.That(geometry.Bounds.Right, Is.LessThanOrEqualTo(24.01), icon);
                Assert.That(geometry.Bounds.Bottom, Is.LessThanOrEqualTo(24.01), icon);
            }
        }

        [Test]
        public void TypeScale_DefaultsMatchTheDefaultFontSize()
        {
            var defaults = Load("Resources/Typography.xaml");
            var scaled = new ResourceDictionary();

            TypeScale.Apply(scaled, 15);

            foreach (var role in TypeScale.Roles)
            {
                Assert.AreEqual((double)scaled["FontSize" + role.Item1], (double)defaults["FontSize" + role.Item1], 0.01, role.Item1);
                Assert.AreEqual((double)scaled["LineHeight" + role.Item1], (double)defaults["LineHeight" + role.Item1], 0.01, role.Item1);
                Assert.IsInstanceOf<Style>(defaults["Text" + role.Item1], role.Item1);
            }
        }

        [TestCase(10)]
        [TestCase(13)]
        [TestCase(20)]
        public void TypeScale_Apply_ScalesWithTheFontSize(double fontSize)
        {
            var resources = new ResourceDictionary();

            TypeScale.Apply(resources, fontSize);

            Assert.AreEqual(fontSize, (double)resources["FontSizeBodyMd"], 1e-9);
            Assert.AreEqual(20 * fontSize / 13, (double)resources["FontSizeHeadlineLg"], 1e-9);
            Assert.AreEqual(14 * fontSize / 13, (double)resources["LineHeightMonoSm"], 1e-9);
        }

        [TestCase(0)]
        [TestCase(-1)]
        [TestCase(double.NaN)]
        [TestCase(double.PositiveInfinity)]
        public void TypeScale_Apply_RejectsInvalidSizes(double fontSize)
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => TypeScale.Apply(new ResourceDictionary(), fontSize));
        }

        [Test]
        public void TypeScale_Apply_RejectsNullResources()
        {
            Assert.Throws<ArgumentNullException>(() => TypeScale.Apply(null!, 15));
        }

        private static double ContrastRatio(Color foreground, Color background)
        {
            var lighter = Math.Max(RelativeLuminance(foreground), RelativeLuminance(background));
            var darker = Math.Min(RelativeLuminance(foreground), RelativeLuminance(background));

            return (lighter + 0.05) / (darker + 0.05);
        }

        private static ResourceDictionary Load(string path)
        {
            return new ResourceDictionary { Source = new Uri("pack://application:,,,/" + typeof(ThemeManager).Assembly.GetName().Name + ";component/" + path, UriKind.Absolute) };
        }

        private static double RelativeLuminance(Color color)
        {
            Func<byte, double> channel = value =>
            {
                var c = value / 255d;

                return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
            };

            return 0.2126 * channel(color.R) + 0.7152 * channel(color.G) + 0.0722 * channel(color.B);
        }

        /// <summary>
        /// A StaticResource or DynamicResource element as a direct entry of Application.Resources breaks the compiled dictionary at startup
        /// ("Cannot find resource 'ViewModelLocator'", 3.0.21), while the tests that parse the dictionary on its own still pass.
        /// </summary>
        [Test]
        public void AppResources_HaveNoResourceReferenceEntries()
        {
            var path = Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory, "..", "..", "..", "App.xaml"));
            XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
            var dictionary = XDocument.Load(path).Root!.Element(presentation + "Application.Resources")!.Element(presentation + "ResourceDictionary")!;

            var references = dictionary.Elements()
                .Where(e => e.Name == presentation + "StaticResource" || e.Name == presentation + "DynamicResource")
                .Select(e => e.ToString())
                .ToList();

            Assert.That(references, Is.Empty);
        }
    }
}

#pragma warning restore CS1591 // Missing XML comment for publicly visible type or member
