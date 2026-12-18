#nullable enable
using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

#pragma warning disable CS1591

namespace RamSweep.Test
{
    /// <summary>
    /// Renders the Carbon &amp; Sky control styles from App.xaml in memory (no window is shown) and checks the helpers behind them.
    /// The control sheet image goes to WMC_SCREENSHOT_DIR, or to the test output directory, for visual review.
    /// </summary>
    [TestFixture, Apartment(ApartmentState.STA)]
    public class ControlStyleTests
    {
        private static readonly string[] TabIcons = { "IconMemory", "IconSchedule", "IconWidgets", "IconTune", "IconApps" };

        /// <summary>
        /// Creates the WPF application when none exists, which registers the pack:// scheme the App.xaml dictionaries use.
        /// </summary>
        [SetUp]
        public void SetUp()
        {
            if (Application.Current == null)
                _ = new Application();
        }

        [Test]
        public void SegmentedTabControl_RendersIconTabsAndSwitchesContent()
        {
            var resources = ScreenshotTests.LoadAppResources(includeViewModelLocator: false);
            var primary = ((SolidColorBrush)resources["Primary"]).Color;
            var tabs = new TabControl();

            for (var i = 0; i < TabIcons.Length; i++)
                tabs.Items.Add(new TabItem { Header = "Tab " + (i + 1), Tag = resources[TabIcons[i]], Content = new TextBlock { Text = "Content " + (i + 1) } });

            var root = BuildSheet(resources, tabs);

            Layout(root);

            Assert.That(tabs.Template.FindName(Motion.SelectedContentHostPartName, tabs), Is.InstanceOf<ContentPresenter>());
            Assert.That(Motion.GetAnimateSelection(tabs), Is.True);

            var items = tabs.Items.Cast<TabItem>().ToList();
            Assert.That(items.All(t => VisualTreeHelper.GetChildrenCount(t) > 0), Is.True);
            Assert.That(items[0].ActualWidth, Is.EqualTo(items[3].ActualWidth).Within(1), "Segments share the width evenly.");
            Assert.That(HeaderColor(items[0]), Is.EqualTo(primary), "The selected tab uses the primary color.");
            Assert.That(HeaderColor(items[1]), Is.Not.EqualTo(primary));

            tabs.SelectedIndex = 2;
            Layout(root);

            Assert.That(((TextBlock)tabs.SelectedContent).Text, Is.EqualTo("Content 3"));
            Assert.That(HeaderColor(items[2]), Is.EqualTo(primary));
            Assert.That(((SolidColorBrush)((TextBlock)tabs.SelectedContent).Foreground).Color, Is.Not.EqualTo(primary), "The content does not inherit the header color.");

            var bitmap = Render(root);
            Assert.That(CountColors(bitmap), Is.GreaterThan(16), "The control sheet rendered something.");
            Save(bitmap, "control-styles.png");
        }

        /// <summary>
        /// The main window tab strip is 616 px wide (640 minus the margins): in every language each tab header must fit its segment, at worst on two lines with no word cut.
        /// </summary>
        [Test]
        public void SegmentedTabControl_HeadersFitInEveryLanguage()
        {
            var resources = ScreenshotTests.LoadAppResources(includeViewModelLocator: false);
            var directory = Path.Combine(TestContext.CurrentContext.TestDirectory, "..", "..", "..", "Resources", "Localization");
            var keys = new[] { "Memory", "Automation", "TrayIcon", "Settings", "Apps" };
            var tooWide = new List<string>();

            foreach (var file in Directory.GetFiles(directory, "*.json"))
            {
                var json = File.ReadAllText(file);
                var tabs = new TabControl { Width = 616 };

                for (var i = 0; i < keys.Length; i++)
                {
                    var text = System.Text.RegularExpressions.Regex.Match(json, "\"" + keys[i] + "\"\\s*:\\s*\"([^\"]*)\"").Groups[1].Value;
                    Assert.That(text, Is.Not.Empty, Path.GetFileName(file) + " has no " + keys[i]);
                    tabs.Items.Add(new TabItem { Header = char.ToUpper(text[0], CultureInfo.InvariantCulture) + text.Substring(1), Tag = resources[TabIcons[i]] });
                }

                var root = new Border { Child = tabs, Resources = resources, Width = 616 };
                Layout(root);

                foreach (TabItem item in tabs.Items)
                {
                    var header = (FrameworkElement)item.Template.FindName("HeaderContent", item);
                    var text = Descendants(header).OfType<TextBlock>().First();
                    var margins = header.Margin.Left + header.Margin.Right + 2;
                    var widestWord = text.Text.Split(' ').Max(word => new FormattedText(word, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(text.FontFamily, text.FontStyle, text.FontWeight, text.FontStretch), text.FontSize, Brushes.Black, 1).WidthIncludingTrailingWhitespace);

                    if (widestWord + margins > item.ActualWidth)
                        tooWide.Add(Path.GetFileNameWithoutExtension(file) + ": " + item.Header + " (" + Math.Ceiling(widestWord + margins) + " > " + Math.Floor(item.ActualWidth) + ")");
                }
            }

            Assert.That(tooWide, Is.Empty);
        }

        [TestCase(new double[] { 100, 120, 90, 110 }, 600, new double[] { 150, 150, 150, 150 })]
        [TestCase(new double[] { 100, 200, 100, 100 }, 600, new double[] { 125, 225, 125, 125 })]
        [TestCase(new double[] { 200, 400, 200, 200 }, 600, new double[] { 120, 240, 120, 120 })]
        [TestCase(new double[] { 100, 0, 100, 100 }, 600, new double[] { 200, 0, 200, 200 })]
        public void SegmentedPanel_GetSegmentWidths_FillsTheRow(double[] desired, double available, double[] expected)
        {
            var widths = SegmentedPanel.GetSegmentWidths(desired, available);

            Assert.That(widths, Is.EqualTo(expected).Within(0.001));
            Assert.That(widths.Sum(), Is.EqualTo(available).Within(0.001));
        }

        [Test]
        public void SegmentedPanel_GetSegmentWidths_KeepsEachLongestWord()
        {
            // 640 wanted in 600: the second segment's longest word (180) stays whole, the others give way
            var widths = SegmentedPanel.GetSegmentWidths(new double[] { 200, 200, 240 }, 600, new double[] { 60, 180, 100 });

            Assert.That(widths[1], Is.GreaterThanOrEqualTo(180));
            Assert.That(widths.Sum(), Is.EqualTo(600).Within(0.001));
        }

        [Test]
        public void SegmentedPanel_GetSegmentWidths_NoSegments_ReturnsEmpty()
        {
            Assert.That(SegmentedPanel.GetSegmentWidths([], 600), Is.Empty);
        }

        [Test]
        public void ControlStyles_ApplyTheirTemplates()
        {
            var resources = ScreenshotTests.LoadAppResources(includeViewModelLocator: false);
            var root = BuildSheet(resources, new TabControl());

            Layout(root);

            foreach (var control in Descendants(root).OfType<Control>())
                Assert.That(control.Template, Is.Not.Null, control.GetType().Name + " has no template.");

            var slider = Descendants(root).OfType<Slider>().Single();
            Assert.That(slider.Template.FindName("PART_Track", slider), Is.Not.Null);
            Assert.That(KeyboardFocusCue.GetIsEnabled(slider), Is.True, "The slider style opts in to the keyboard focus cue.");
            Assert.That(KeyboardFocusCue.GetIsVisible(slider), Is.False);

            var progress = Descendants(root).OfType<ProgressBar>().First();
            Assert.That(progress.Template.FindName("PART_Indicator", progress), Is.Not.Null);
        }

        /// <summary>
        /// The editable text box inside an editable ComboBox exposes the ComboBox accessible name.
        /// </summary>
        [Test]
        public void EditableComboBox_TextBoxInheritsTheAccessibleName()
        {
            var resources = ScreenshotTests.LoadAppResources(includeViewModelLocator: false);
            var combo = new ComboBox { IsEditable = true };

            System.Windows.Automation.AutomationProperties.SetName(combo, "Processes");

            var root = new Border { Child = combo, Resources = resources, Width = 200 };

            Layout(root);

            var textBox = (TextBox)combo.Template.FindName("PART_EditableTextBox", combo);

            Assert.That(textBox, Is.Not.Null);
            Assert.That(System.Windows.Automation.AutomationProperties.GetName(textBox), Is.EqualTo("Processes"));
        }

        [TestCase(12, 1, 24)]
        [TestCase(12, 1.5, 36)]
        [TestCase(12, 1.25, 30)]
        [TestCase(0, 1, 1)]
        public void GetRegionEllipse_ScalesTheDiameterWithTheDpi(double radius, double dpiScale, int expected)
        {
            Assert.That(WindowCorners.GetRegionEllipse(radius, dpiScale), Is.EqualTo(expected));
        }

        [Test]
        public void WindowCorners_MatchTheCornerSource()
        {
            var expectedRadius = WindowCorners.UseSystemCorners ? WindowCorners.SystemRadius : WindowCorners.RegionRadius;
            var expectedBorder = WindowCorners.UseSystemCorners ? 0 : 1;

            Assert.That(WindowCorners.CornerRadius.TopLeft, Is.EqualTo(expectedRadius));
            Assert.That(WindowCorners.BorderThickness.Left, Is.EqualTo(expectedBorder));
        }

        [Test]
        public void WindowCorners_Attach_RejectsNull()
        {
            Assert.Throws<ArgumentNullException>(() => WindowCorners.Attach(null!));
        }

        [Test]
        public void KeyboardFocusCue_IsNotVisibleByDefault()
        {
            var element = new Slider();

            Assert.That(KeyboardFocusCue.GetIsVisible(element), Is.False);
            Assert.That(KeyboardFocusCue.GetIsEnabled(element), Is.False);
        }

        [Test]
        public void KeyboardFocusCue_TogglingIsEnabled_DoesNotThrow()
        {
            var element = new Slider();

            Assert.DoesNotThrow(() =>
            {
                KeyboardFocusCue.SetIsEnabled(element, true);
                KeyboardFocusCue.SetIsEnabled(element, true);
                KeyboardFocusCue.SetIsEnabled(element, false);
                KeyboardFocusCue.SetIsEnabled(element, false);
            });
            Assert.That(KeyboardFocusCue.GetIsEnabled(element), Is.False);
            Assert.That(KeyboardFocusCue.GetIsVisible(element), Is.False);
        }

        [Test]
        public void KeyboardFocusCue_Accessors_RejectNull()
        {
            Assert.Throws<ArgumentNullException>(() => KeyboardFocusCue.GetIsEnabled(null!));
            Assert.Throws<ArgumentNullException>(() => KeyboardFocusCue.GetIsVisible(null!));
            Assert.Throws<ArgumentNullException>(() => KeyboardFocusCue.SetIsEnabled(null!, true));
        }

        [Test]
        public void Motion_DurationsFollowTheAnimationSetting()
        {
            var stateChange = Motion.IsEnabled ? TimeSpan.FromMilliseconds(120) : TimeSpan.Zero;
            var tabEnter = Motion.IsEnabled ? TimeSpan.FromMilliseconds(180) : TimeSpan.Zero;

            Assert.That(Motion.StateChange.TimeSpan, Is.EqualTo(stateChange));
            Assert.That(Motion.TabEnter.TimeSpan, Is.EqualTo(tabEnter));
        }

        [Test]
        public void UpperCaseConverter_UpperCasesTextAndPassesOtherValues()
        {
            var converter = new UpperCaseConverter();

            Assert.That(converter.Convert("Memory areas", typeof(string), null, CultureInfo.InvariantCulture), Is.EqualTo("MEMORY AREAS"));
            Assert.That(converter.Convert(null, typeof(string), null, CultureInfo.InvariantCulture), Is.Null);
            Assert.That(converter.Convert(5, typeof(string), null, CultureInfo.InvariantCulture), Is.EqualTo(5));
            Assert.That(converter.ConvertBack("X", typeof(string), null, CultureInfo.InvariantCulture), Is.EqualTo(Binding.DoNothing));
        }

        private static Border BuildSheet(ResourceDictionary resources, TabControl tabs)
        {
            var panel = new StackPanel { Margin = new Thickness(16) };

            panel.Children.Add(tabs);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
            buttons.Children.Add(new Button { Content = "Optimize", Style = (Style)resources["PrimaryButton"], Padding = new Thickness(16, 6, 16, 6) });
            buttons.Children.Add(new Button { Content = "Save", Margin = new Thickness(8, 0, 0, 0) });
            buttons.Children.Add(new Button { Content = "Delete", IsEnabled = false, Margin = new Thickness(8, 0, 0, 0) });
            buttons.Children.Add(new Button { Style = (Style)resources["OutlinedIconButton"], Tag = resources["IconAdd"], Margin = new Thickness(8, 0, 0, 0) });
            buttons.Children.Add(new Button { Style = (Style)resources["IconButton"], Tag = resources["IconMoreHoriz"], Margin = new Thickness(8, 0, 0, 0) });
            buttons.Children.Add(new Button { Style = (Style)resources["WindowCloseButton"], Tag = resources["IconClose"], Margin = new Thickness(8, 0, 0, 0) });
            panel.Children.Add(buttons);

            var content = new StackPanel();
            content.Children.Add(new CheckBox { Content = "Always on top", IsChecked = true });
            content.Children.Add(new CheckBox { Content = "Start minimized", Margin = new Thickness(0, 4, 0, 0) });

            var combo = new ComboBox { Margin = new Thickness(0, 8, 0, 0) };
            combo.Items.Add("Balanced");
            combo.Items.Add("Aggressive");
            combo.SelectedIndex = 0;
            content.Children.Add(combo);

            content.Children.Add(new TextBox { Text = "Preset name", Margin = new Thickness(0, 8, 0, 0) });
            content.Children.Add(new Slider { Minimum = 0, Maximum = 100, Value = 40, Margin = new Thickness(0, 8, 0, 0) });
            content.Children.Add(new ProgressBar { Minimum = 0, Maximum = 100, Value = 27, Style = (Style)resources["MemoryBar"], Margin = new Thickness(0, 8, 0, 0) });
            content.Children.Add(new ContentControl { Content = "CTRL + ALT + M", Style = (Style)resources["Chip"], HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) });
            panel.Children.Add(new GroupBox { Header = "Settings", Content = content, Margin = new Thickness(0, 12, 0, 0) });

            var root = new Border { Child = panel, Resources = resources, Width = 520 };
            root.SetResourceReference(Border.BackgroundProperty, "PrimaryBackground");
            root.SetResourceReference(TextElement.ForegroundProperty, "SecondaryForeground");

            return root;
        }

        private static Color HeaderColor(TabItem item)
        {
            return ((SolidColorBrush)TextElement.GetForeground((Panel)item.Template.FindName("HeaderContent", item))).Color;
        }

        private static int CountColors(BitmapSource bitmap)
        {
            var stride = bitmap.PixelWidth * 4;
            var pixels = new byte[stride * bitmap.PixelHeight];
            bitmap.CopyPixels(pixels, stride, 0);

            return Enumerable.Range(0, pixels.Length / 4).Select(i => BitConverter.ToInt32(pixels, i * 4)).Distinct().Take(100).Count();
        }

        private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                yield return child;

                foreach (var descendant in Descendants(child))
                    yield return descendant;
            }
        }

        private static void Layout(FrameworkElement root)
        {
            for (var i = 0; i < 3; i++)
            {
                root.Measure(new Size(root.Width, double.PositiveInfinity));
                root.Arrange(new Rect(root.DesiredSize));
                root.UpdateLayout();
            }

            var end = DateTime.UtcNow + Motion.TabEnter.TimeSpan + TimeSpan.FromMilliseconds(100);

            do
            {
                var frame = new DispatcherFrame();
                Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => frame.Continue = false));
                Dispatcher.PushFrame(frame);
                Thread.Sleep(20);
            }
            while (DateTime.UtcNow < end);

            root.UpdateLayout();
        }

        private static RenderTargetBitmap Render(FrameworkElement root)
        {
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth), (int)Math.Ceiling(root.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(root);
            return bitmap;
        }

        private static void Save(BitmapSource bitmap, string name)
        {
            var directory = Environment.GetEnvironmentVariable("WMC_SCREENSHOT_DIR");

            if (string.IsNullOrEmpty(directory))
                directory = TestContext.CurrentContext.TestDirectory;

            Directory.CreateDirectory(directory);

            var path = Path.Combine(directory, name);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));

            using (var stream = File.Create(path))
                encoder.Save(stream);

            TestContext.AddTestAttachment(path);
        }
    }
}

#pragma warning restore CS1591
