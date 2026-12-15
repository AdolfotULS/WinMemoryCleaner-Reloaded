#nullable enable

using NUnit.Framework;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

#pragma warning disable CS1591

namespace WinMemoryCleaner.Test
{
    /// <summary>
    /// Tests for the color picker control: pending edits, keyboard, hex validation and reset.
    /// </summary>
    [TestFixture, Apartment(ApartmentState.STA)]
    public class ColorPickerControlTests
    {
        private static readonly Color DarkGreen = Color.FromRgb(0x00, 0x64, 0x00);

        [SetUp]
        public void SetUp()
        {
            if (Application.Current == null)
                _ = new Application();
        }

        private static ColorPicker CreatePicker(Color selected)
        {
            return new ColorPicker { SelectedColor = selected, DefaultColor = DarkGreen };
        }

        [Test]
        public void SelectedColor_SetsTheHexAndThePendingColor()
        {
            var picker = CreatePicker(Color.FromRgb(0x12, 0x34, 0x56));

            Assert.AreEqual("#123456", picker.SelectedHex);
            Assert.AreEqual(picker.SelectedColor, picker.PendingColor);
        }

        [Test]
        public void SelectedColor_DropsTheAlphaChannelFromThePendingColor()
        {
            var picker = CreatePicker(Color.FromArgb(0x80, 0x12, 0x34, 0x56));

            Assert.AreEqual(Color.FromRgb(0x12, 0x34, 0x56), picker.PendingColor);
        }

        [Test]
        public void Arrows_MoveSaturationAndBrightnessByOnePercent_AndTenWithShift()
        {
            var picker = CreatePicker(Color.FromRgb(0x80, 0x40, 0x40));
            var saturation = picker.Saturation;
            var brightness = picker.Brightness;

            picker.BeginEdit();

            Assert.IsTrue(picker.HandleKey(Key.Right, ModifierKeys.None, onSpectrum: true));
            Assert.AreEqual(saturation + 0.01, picker.Saturation, 1e-9);

            Assert.IsTrue(picker.HandleKey(Key.Up, ModifierKeys.Shift, onSpectrum: true));
            Assert.AreEqual(brightness + 0.1, picker.Brightness, 1e-9);

            Assert.IsTrue(picker.HandleKey(Key.Left, ModifierKeys.None, onSpectrum: true));
            Assert.IsTrue(picker.HandleKey(Key.Down, ModifierKeys.None, onSpectrum: true));
            Assert.AreEqual(saturation, picker.Saturation, 1e-9);
            Assert.AreEqual(brightness + 0.09, picker.Brightness, 1e-9);
        }

        [Test]
        public void Arrows_AreClampedAtTheEdgesOfTheSquare()
        {
            var picker = CreatePicker(Colors.White);

            picker.BeginEdit();
            picker.HandleKey(Key.Up, ModifierKeys.Shift, onSpectrum: true);
            picker.HandleKey(Key.Home, ModifierKeys.None, onSpectrum: true);
            picker.HandleKey(Key.Left, ModifierKeys.None, onSpectrum: true);

            Assert.AreEqual(1, picker.Brightness);
            Assert.AreEqual(0, picker.Saturation);
            Assert.AreEqual(Colors.White, picker.PendingColor);
        }

        [Test]
        public void Arrows_OutsideTheSquare_AreLeftToTheFocusedControl()
        {
            var picker = CreatePicker(DarkGreen);

            picker.BeginEdit();

            Assert.IsFalse(picker.HandleKey(Key.Right, ModifierKeys.None, onSpectrum: false));
            Assert.AreEqual(DarkGreen, picker.PendingColor);
        }

        [Test]
        public void Enter_ConfirmsThePendingColor()
        {
            var picker = CreatePicker(DarkGreen);

            picker.BeginEdit();
            picker.SetHue(240);

            Assert.AreEqual(DarkGreen, picker.SelectedColor, "Editing does not change the confirmed color yet.");
            Assert.IsTrue(picker.HandleKey(Key.Enter, ModifierKeys.None, onSpectrum: false));
            Assert.AreEqual(Color.FromRgb(0x00, 0x00, 0x64), picker.SelectedColor);
        }

        [Test]
        public void Escape_DiscardsThePendingColor()
        {
            var picker = CreatePicker(DarkGreen);

            picker.BeginEdit();
            picker.SetSaturationAndBrightness(0.5, 0.5);

            Assert.IsTrue(picker.HandleKey(Key.Escape, ModifierKeys.None, onSpectrum: false));
            Assert.AreEqual(DarkGreen, picker.SelectedColor);
            Assert.AreEqual(DarkGreen, picker.PendingColor);
        }

        [Test]
        public void IsOpen_ClosingConfirms_AndEscapeWhileOpenCancels()
        {
            var picker = CreatePicker(DarkGreen);

            picker.IsOpen = true;
            picker.PickPending(Colors.Navy);
            picker.IsOpen = false;

            Assert.AreEqual(Colors.Navy, picker.SelectedColor, "Closing the popup by clicking outside keeps the change.");

            picker.IsOpen = true;
            picker.PickPending(Colors.Orange);
            picker.HandleKey(Key.Escape, ModifierKeys.None, onSpectrum: false);

            Assert.IsFalse(picker.IsOpen);
            Assert.AreEqual(Colors.Navy, picker.SelectedColor);
        }

        [Test]
        public void ConfirmWithoutEditing_KeepsTheAlphaOfTheSelectedColor()
        {
            var translucent = Color.FromArgb(0x80, 0x12, 0x34, 0x56);
            var picker = CreatePicker(translucent);

            picker.IsOpen = true;
            picker.IsOpen = false;

            Assert.AreEqual(translucent, picker.SelectedColor, "Opening and closing without a change does not rewrite the color.");
        }

        [Test]
        public void SelectedColorChangedWhileOpen_IsNotOverwrittenByAnUntouchedPicker()
        {
            var picker = CreatePicker(DarkGreen);

            picker.IsOpen = true;
            picker.SelectedColor = Colors.Navy;
            picker.IsOpen = false;

            Assert.AreEqual(Colors.Navy, picker.SelectedColor);
        }

        [Test]
        public void SelectedColorChangedWhileOpen_RestartsTheEdit()
        {
            var picker = CreatePicker(DarkGreen);

            picker.IsOpen = true;
            picker.SelectedColor = Colors.Navy;

            Assert.AreEqual(Colors.Navy, picker.PendingColor);
        }

        [TestCase("#B8860B")]
        [TestCase("b8860b")]
        [TestCase("  #b8860B ")]
        public void SetHexText_ValidCode_BecomesThePendingColor(string text)
        {
            var picker = CreatePicker(DarkGreen);

            picker.BeginEdit();
            picker.SetHexText(text);

            Assert.IsTrue(picker.IsHexValid);
            Assert.AreEqual(Color.FromRgb(0xB8, 0x86, 0x0B), picker.PendingColor);
        }

        [TestCase("")]
        [TestCase("#B886")]
        [TestCase("#B8860BFF")]
        [TestCase("#GGGGGG")]
        [TestCase("DarkGreen")]
        public void SetHexText_InvalidCode_IsNotApplied(string text)
        {
            var picker = CreatePicker(DarkGreen);

            picker.BeginEdit();
            picker.SetHexText(text);

            Assert.IsFalse(picker.IsHexValid);
            Assert.AreEqual(DarkGreen, picker.PendingColor);

            picker.HandleKey(Key.Enter, ModifierKeys.None, onSpectrum: false);
            Assert.AreEqual(DarkGreen, picker.SelectedColor);
        }

        [Test]
        public void ResetPending_GoesBackToTheDefaultColor()
        {
            var picker = CreatePicker(Colors.Orange);

            picker.BeginEdit();
            picker.ResetPending();
            picker.EndEdit(confirm: true);

            Assert.AreEqual(DarkGreen, picker.SelectedColor);
        }

        [Test]
        public void Hue_IsKeptWhenTheColorBecomesGray()
        {
            var picker = CreatePicker(Color.FromRgb(0x00, 0x00, 0xFF));

            picker.BeginEdit();
            picker.SetSaturationAndBrightness(0, 0.5);

            Assert.AreEqual(240, picker.Hue, 1e-9);

            picker.SetSaturationAndBrightness(1, 1);
            Assert.AreEqual(Color.FromRgb(0x00, 0x00, 0xFF), picker.PendingColor, "Bringing the saturation back restores the same hue.");
        }

        [TestCase(0)]
        [TestCase(360)]
        public void SetHue_ZeroAnd360_AreBothRed(double hue)
        {
            var picker = CreatePicker(Color.FromRgb(0x00, 0xFF, 0x00));

            picker.BeginEdit();
            picker.SetHue(hue);

            Assert.AreEqual(Color.FromRgb(0xFF, 0x00, 0x00), picker.PendingColor);
            Assert.AreEqual(Color.FromRgb(0xFF, 0x00, 0x00), picker.HueColor);
        }

        /// <summary>
        /// The real template from App.xaml: every part is found, and the hue bar, hex box, swatches and reset button drive the pending color.
        /// A popup outside a visible window is always closed, so the test detaches it from IsOpen and drives its content directly.
        /// </summary>
        [Test]
        public void Template_PartsDriveThePendingColor()
        {
            var resources = ScreenshotTests.LoadAppResources(includeViewModelLocator: false);
            var picker = CreatePicker(DarkGreen);
            picker.Swatches = new[] { DarkGreen, Colors.White };

            var root = new Border { Child = picker, Resources = resources, Width = 320, Height = 80 };
            root.Measure(new Size(320, 80));
            root.Arrange(new Rect(0, 0, 320, 80));
            root.UpdateLayout();

            Assert.IsNotNull(picker.Template, "App.xaml has an implicit ColorPicker style.");

            var popup = (Popup)picker.Template.FindName(ColorPicker.PartPopup, picker);
            var hue = (RangeBase)picker.Template.FindName(ColorPicker.PartHueSlider, picker);
            var hex = (TextBox)picker.Template.FindName(ColorPicker.PartHexBox, picker);
            var reset = (ButtonBase)picker.Template.FindName(ColorPicker.PartReset, picker);
            var swatches = (ItemsControl)picker.Template.FindName(ColorPicker.PartSwatches, picker);

            Assert.IsNotNull(picker.Template.FindName(ColorPicker.PartSpectrum, picker));
            Assert.IsNotNull(picker.Template.FindName(ColorPicker.PartSpectrumThumb, picker));
            Assert.AreEqual(120, hue.Value, 1e-9, "The hue bar starts at the hue of the selected color.");
            Assert.AreEqual("#006400", hex.Text);

            Assert.IsNotNull(System.Windows.Data.BindingOperations.GetBinding(popup, Popup.IsOpenProperty), "The popup follows IsOpen.");
            System.Windows.Data.BindingOperations.ClearBinding(popup, Popup.IsOpenProperty);
            picker.IsOpen = true;

            hue.Value = 0;
            Assert.AreEqual(Color.FromRgb(0x64, 0x00, 0x00), picker.PendingColor);
            Assert.AreEqual("#640000", hex.Text);

            hex.Text = "#ZZZ";
            Assert.IsFalse(picker.IsHexValid);
            Assert.AreEqual(Color.FromRgb(0x64, 0x00, 0x00), picker.PendingColor);

            hex.Text = "ffffff";
            Assert.AreEqual(Colors.White, picker.PendingColor);

            reset.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, reset));
            Assert.AreEqual(DarkGreen, picker.PendingColor);

            var popupRoot = (FrameworkElement)popup.Child;
            popupRoot.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            popupRoot.Arrange(new Rect(popupRoot.DesiredSize));
            popupRoot.UpdateLayout();

            var white = Descendants(swatches).OfType<ButtonBase>().First(b => b.DataContext is Color c && c == Colors.White);
            Assert.AreEqual("#FFFFFF", AutomationProperties.GetName(white), "Swatches are named by their #RRGGBB code.");

            var tabOrder = Descendants(popupRoot).Where(d => d == hex || d == reset).ToList();
            CollectionAssert.AreEqual(new DependencyObject[] { hex, reset }, tabOrder, "Tab reaches the hex field before Reset.");

            Assert.IsTrue(picker.HandleEnter(white), "Enter on a swatch picks it and confirms.");
            Assert.IsFalse(picker.IsOpen);
            Assert.AreEqual(Colors.White, picker.SelectedColor);
            Assert.AreEqual("#FFFFFF", picker.SelectedHex);
        }

        private static System.Collections.Generic.IEnumerable<DependencyObject> Descendants(DependencyObject parent)
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);

                yield return child;

                foreach (var descendant in Descendants(child))
                    yield return descendant;
            }
        }
    }

    /// <summary>
    /// Tests for the tray icon colors in the view model: any color is kept as it is (no snapping to a named color) and saved as hex.
    /// Settings live in an in-memory store, so the registry is never touched.
    /// </summary>
    [TestFixture]
    public class TrayColorViewModelTests
    {
        private System.Action? _previousApplySystemSettings;
        private ISettingsStore? _previousStore;

        [SetUp]
        public void SetUp()
        {
            if (Application.Current == null)
                _ = new Application();

            if (App.Version == null)
                typeof(App).GetProperty("Version")!.SetValue(null, typeof(App).Assembly.GetName().Version, null);

            _previousStore = Settings.Store;
            _previousApplySystemSettings = MainViewModel.ApplySystemSettings;

            Settings.Store = new MemorySettingsStore();
            Settings.Reset(true);
            Settings.ThemeMode = Enums.ThemeMode.Dark;
            Settings.AutoUpdate = false;
            MainViewModel.ApplySystemSettings = () => { };
        }

        [TearDown]
        public void TearDown()
        {
            MainViewModel.ApplySystemSettings = _previousApplySystemSettings;
            Settings.Store = _previousStore!;
            Settings.Load();
        }

        private static MainViewModel CreateViewModel()
        {
            return new MainViewModel(new ComputerService(), new FeatureReviewTests.RecordingHotkeyService(), new FeatureReviewTests.SilentNotificationService());
        }

        [Test]
        public void Defaults_MatchTheSettingsDefaults()
        {
            var viewModel = CreateViewModel();

            Assert.AreEqual(MainViewModel.DefaultTrayIconBackgroundColor, viewModel.TrayIconBackgroundColor);
            Assert.AreEqual(MainViewModel.DefaultTrayIconTextColor, viewModel.TrayIconTextColor);
            Assert.AreEqual(MainViewModel.DefaultTrayIconOptimizingColor, viewModel.TrayIconOptimizingColor);
            Assert.AreEqual(MainViewModel.DefaultTrayIconWarningColor, viewModel.TrayIconWarningColor);
            Assert.AreEqual(MainViewModel.DefaultTrayIconDangerColor, viewModel.TrayIconDangerColor);
        }

        [Test]
        public void Swatches_AreTheFiveTrayDefaults()
        {
            CollectionAssert.AreEqual(
                new[]
                {
                    Color.FromRgb(0x00, 0x64, 0x00),
                    Color.FromRgb(0xFF, 0xFF, 0xFF),
                    Color.FromRgb(0x69, 0x69, 0x69),
                    Color.FromRgb(0xB8, 0x86, 0x0B),
                    Color.FromRgb(0x8B, 0x00, 0x00)
                },
                MainViewModel.TrayIconSwatches.ToArray());
        }

        [Test]
        public void CustomColor_IsKeptExactly_AndSavedAsHex()
        {
            var viewModel = CreateViewModel();
            var custom = Color.FromRgb(0x12, 0x34, 0x56);
            var raised = 0;
            viewModel.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MainViewModel.TrayIconWarningColor)) raised++; };

            viewModel.TrayIconWarningColor = custom;

            Assert.AreEqual(custom, viewModel.TrayIconWarningColor, "No snapping to the nearest named color.");
            Assert.AreEqual(1, raised);

            Settings.Load();
            Assert.AreEqual(System.Drawing.Color.FromArgb(0xFF, 0x12, 0x34, 0x56).ToArgb(), ((System.Drawing.SolidBrush)Settings.TrayIconWarningColor).Color.ToArgb());
        }

        [Test]
        public void NamedColorFromAnOlderVersion_ReadsAsTheSameColor()
        {
            Settings.TrayIconDangerColor = "DarkGoldenrod".ToBrush(Settings.TrayIconDangerColor);

            Assert.AreEqual(Color.FromRgb(0xB8, 0x86, 0x0B), CreateViewModel().TrayIconDangerColor);
        }
    }
}
