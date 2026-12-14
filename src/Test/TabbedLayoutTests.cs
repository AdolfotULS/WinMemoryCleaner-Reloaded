#nullable enable

using NUnit.Framework;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

#pragma warning disable CS1591

namespace WinMemoryCleaner.Test
{
    /// <summary>
    /// Tests for the state behind the tabbed main window: the tab that was open last and the "N of M selected" memory areas counter.
    /// Settings live in an in-memory store, so the registry is never touched.
    /// </summary>
    [TestFixture]
    public class TabbedLayoutTests
    {
        private System.Action? _previousApplySystemSettings;
        private ISettingsStore? _previousStore;

        [SetUp]
        public void SetUp()
        {
            if (System.Windows.Application.Current == null)
                new System.Windows.Application();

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
        public void SelectedTab_DefaultsToTheFirstTabAndRoundTrips()
        {
            Assert.AreEqual(0, Settings.SelectedTab);

            Settings.SelectedTab = 3;
            Settings.Save();

            Settings.SelectedTab = 0;
            Settings.Load();

            Assert.AreEqual(3, Settings.SelectedTab);
        }

        [Test]
        public void SelectedTab_Set_SavesTheTabAndRaisesTheChange()
        {
            using var viewModel = CreateViewModel();
            var changed = new List<string?>();
            viewModel.PropertyChanged += (sender, e) => changed.Add(e.PropertyName);

            viewModel.SelectedTab = 2;

            Assert.AreEqual(2, viewModel.SelectedTab);
            CollectionAssert.Contains(changed, nameof(MainViewModel.SelectedTab));

            Settings.SelectedTab = 0;
            Settings.Load();

            Assert.AreEqual(2, Settings.SelectedTab);
        }

        [TestCase(-1)]
        [TestCase(4)]
        [TestCase(99)]
        public void SelectedTab_SetOutOfRange_IsIgnored(int tab)
        {
            using var viewModel = CreateViewModel();
            viewModel.SelectedTab = 1;
            var changed = new List<string?>();
            viewModel.PropertyChanged += (sender, e) => changed.Add(e.PropertyName);

            viewModel.SelectedTab = tab;

            Assert.AreEqual(1, viewModel.SelectedTab);
            Assert.AreEqual(1, Settings.SelectedTab);
            CollectionAssert.DoesNotContain(changed, nameof(MainViewModel.SelectedTab));
        }

        [TestCase(0, "Visible")]
        [TestCase(3, "Collapsed")]
        [TestCase(null, "Visible")]
        [TestCase("text", "Visible")]
        public void ZeroToVisibilityConverter_ShowsTheEmptyStateOnlyForZero(object? count, string expected)
        {
            var visibility = new ZeroToVisibilityConverter().Convert(count, typeof(System.Windows.Visibility), null, System.Globalization.CultureInfo.InvariantCulture);

            Assert.AreEqual(expected, visibility.ToString());
        }

        [TestCase(-5)]
        [TestCase(4)]
        public void SelectedTab_StoredValueOutOfRange_OpensTheFirstTab(int stored)
        {
            Settings.SelectedTab = stored;

            using var viewModel = CreateViewModel();

            Assert.AreEqual(0, viewModel.SelectedTab);
        }

        [TestCase(Enums.Memory.Areas.None, 0)]
        [TestCase(Enums.Memory.Areas.WorkingSet, 1)]
        [TestCase(Enums.Memory.Areas.StandbyList | Enums.Memory.Areas.StandbyListLowPriority | Enums.Memory.Areas.RegistryCache, 3)]
        public void CountAreas_CountsEachFlag(Enums.Memory.Areas areas, int expected)
        {
            Assert.AreEqual(expected, MainViewModel.CountAreas(areas));
        }

        [Test]
        public void MemoryAreasSelectedDescription_FollowsTheSelectedAreas()
        {
            using var viewModel = CreateViewModel();
            var changed = new List<string?>();
            viewModel.PropertyChanged += (sender, e) => changed.Add(e.PropertyName);

            var total = viewModel.MemoryAreaItems.Count(item => item.IsEnabled);
            var selectedBefore = MainViewModel.CountAreas(viewModel.MemoryAreas & viewModel.SupportedMemoryAreas);

            Assert.AreEqual(Expected(selectedBefore, total), viewModel.MemoryAreasSelectedDescription);

            viewModel.MemoryAreas = Enums.Memory.Areas.WorkingSet;

            var selectedAfter = MainViewModel.CountAreas(viewModel.MemoryAreas & viewModel.SupportedMemoryAreas);

            Assert.AreNotEqual(selectedBefore, selectedAfter);
            Assert.AreEqual(Expected(selectedAfter, total), viewModel.MemoryAreasSelectedDescription);
            CollectionAssert.Contains(changed, nameof(MainViewModel.MemoryAreasSelectedDescription));
        }

        private static string Expected(int selected, int total)
        {
            return string.Format(Localizer.Culture ?? CultureInfo.InvariantCulture, Localizer.String.MemoryAreasSelected, selected, total);
        }
    }
}
