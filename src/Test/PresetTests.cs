using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.Linq;

#pragma warning disable CS1591

namespace RamSweep.Test
{
    /// <summary>
    /// Optimization presets: built-in presets, user presets stored through <see cref="ISettingsStore" />, applying them and the "Custom" state.
    /// Settings live in an in-memory store, so the real HKEY_LOCAL_MACHINE registry is never touched.
    /// </summary>
    [TestFixture]
    public class PresetTests
    {
        private const Enums.Memory.Areas AllAreas = (Enums.Memory.Areas)0x7FFFFFFF;

        private Action _previousApplySystemSettings;
        private ISettingsStore _previousStore;
        private MemorySettingsStore _store;

        [SetUp]
        public void SetUp()
        {
            if (System.Windows.Application.Current == null)
                new System.Windows.Application();

            if (App.Version == null)
                typeof(App).GetProperty("Version").SetValue(null, typeof(App).Assembly.GetName().Version, null);

            _previousStore = Settings.Store;
            _previousApplySystemSettings = MainViewModel.ApplySystemSettings;

            _store = new MemorySettingsStore();
            Settings.Store = _store;
            Settings.Reset(true);
            Settings.ThemeMode = Enums.ThemeMode.Dark;
            Settings.AutoUpdate = false;

            MainViewModel.ApplySystemSettings = () => { };
        }

        [TearDown]
        public void TearDown()
        {
            MainViewModel.ApplySystemSettings = _previousApplySystemSettings;
            Settings.Store = _previousStore;
            Settings.Load();
        }

        private static OptimizationPreset BuiltIn(string name)
        {
            return OptimizationPreset.BuiltIn.Single(preset => preset.Name == name);
        }

        private static MainViewModel CreateViewModel()
        {
            return new MainViewModel(new ComputerService(), new FeatureReviewTests.RecordingHotkeyService(), new FeatureReviewTests.SilentNotificationService());
        }

        private static OptimizationPreset Find(MainViewModel viewModel, string name)
        {
            return viewModel.Presets.Single(preset => preset.Name == name);
        }

        #region Built-in presets

        [Test]
        public void BuiltIn_AreLightBalancedAndAggressive()
        {
            CollectionAssert.AreEqual(
                new[] { OptimizationPreset.LightName, OptimizationPreset.BalancedName, OptimizationPreset.AggressiveName },
                OptimizationPreset.BuiltIn.Select(preset => preset.Name).ToArray());

            Assert.IsTrue(OptimizationPreset.BuiltIn.All(preset => preset.IsBuiltIn));
        }

        [Test]
        public void BuiltIn_BalancedMatchesTheDefaultSettings()
        {
            Settings.Reset(true);

            Assert.IsTrue(BuiltIn(OptimizationPreset.BalancedName).MatchesSettings(AllAreas));
            Assert.IsFalse(BuiltIn(OptimizationPreset.LightName).MatchesSettings(AllAreas));
            Assert.IsFalse(BuiltIn(OptimizationPreset.AggressiveName).MatchesSettings(AllAreas));
        }

        [Test]
        public void BuiltIn_StandbyListAndItsLowPriorityVariantAreNeverBothSelected()
        {
            const Enums.Memory.Areas both = Enums.Memory.Areas.StandbyList | Enums.Memory.Areas.StandbyListLowPriority;

            foreach (var preset in OptimizationPreset.BuiltIn)
                Assert.AreNotEqual(both, preset.MemoryAreas & both, preset.Name);
        }

        [Test]
        public void BuiltIn_KeepTheUsersProcessLists()
        {
            Settings.AddToProcessExclusionList("chrome");
            Settings.AddToProcessStartList("pbidesktop");

            BuiltIn(OptimizationPreset.AggressiveName).ApplyToSettings();

            CollectionAssert.AreEqual(new[] { "chrome" }, Settings.ProcessExclusionList);
            CollectionAssert.AreEqual(new[] { "pbidesktop" }, Settings.ProcessStartList);
            Assert.IsTrue(BuiltIn(OptimizationPreset.AggressiveName).MatchesSettings(AllAreas));
        }

        [Test]
        public void BuiltIn_ApplyingAPresetSetsEveryPolicyValue()
        {
            var light = BuiltIn(OptimizationPreset.LightName);

            light.ApplyToSettings();

            Assert.AreEqual(light.MemoryAreas, Settings.MemoryAreas);
            Assert.AreEqual(light.AutoOptimizationInterval, Settings.AutoOptimizationInterval);
            Assert.AreEqual(light.AutoOptimizationMemoryUsage, Settings.AutoOptimizationMemoryUsage);
            Assert.AreEqual(light.StandbyListThreshold, Settings.StandbyListThreshold);
            Assert.AreEqual(light.ExcludeForegroundApp, Settings.ExcludeForegroundApp);
            Assert.AreEqual(light.SkipAutoOptimizationOnFullScreen, Settings.SkipAutoOptimizationOnFullScreen);
        }

        [Test]
        public void MatchesSettings_IgnoresAreasTheSystemDoesNotSupport()
        {
            var aggressive = BuiltIn(OptimizationPreset.AggressiveName);

            aggressive.ApplyToSettings();
            Settings.MemoryAreas &= ~Enums.Memory.Areas.CombinedPageList;

            Assert.IsFalse(aggressive.MatchesSettings(AllAreas));
            Assert.IsTrue(aggressive.MatchesSettings(AllAreas & ~Enums.Memory.Areas.CombinedPageList));
        }

        #endregion

        #region User presets (store)

        [Test]
        public void Save_StoresThePresetUnderThePresetsKey()
        {
            PresetStore.Save(OptimizationPreset.Capture("Gaming"));

            Assert.IsNotNull(_store.OpenKey(Constants.App.Registry.Key.Presets + @"\Gaming"));
            CollectionAssert.AreEqual(new[] { "Gaming" }, _store.GetSubKeyNames(Constants.App.Registry.Key.Presets));
        }

        [Test]
        public void SaveAndLoad_RoundTripsEveryValue()
        {
            Settings.MemoryAreas = Enums.Memory.Areas.WorkingSet | Enums.Memory.Areas.StandbyListLowPriority;
            Settings.AutoOptimizationInterval = 6;
            Settings.AutoOptimizationMemoryUsage = 15;
            Settings.StandbyListThreshold = 8;
            Settings.ExcludeForegroundApp = true;
            Settings.SkipAutoOptimizationOnFullScreen = false;
            Settings.AddToProcessExclusionList("Code - Insiders.exe");
            Settings.AddToProcessStartList("PBIDesktop");

            PresetStore.Save(OptimizationPreset.Capture("Work"));

            var loaded = PresetStore.LoadUserPresets().Single();

            Assert.AreEqual("Work", loaded.Name);
            Assert.IsFalse(loaded.IsBuiltIn);
            Assert.AreEqual(Enums.Memory.Areas.WorkingSet | Enums.Memory.Areas.StandbyListLowPriority, loaded.MemoryAreas);
            Assert.AreEqual(6, loaded.AutoOptimizationInterval);
            Assert.AreEqual(15, loaded.AutoOptimizationMemoryUsage);
            Assert.AreEqual(8, loaded.StandbyListThreshold);
            Assert.IsTrue(loaded.ExcludeForegroundApp);
            Assert.IsFalse(loaded.SkipAutoOptimizationOnFullScreen);
            CollectionAssert.AreEqual(new[] { "code - insiders" }, loaded.ProcessExclusionList);
            CollectionAssert.AreEqual(new[] { "pbidesktop" }, loaded.ProcessStartList);
            Assert.IsTrue(loaded.MatchesSettings(AllAreas));
        }

        [Test]
        public void UserPreset_ReplacesTheProcessLists()
        {
            Settings.AddToProcessExclusionList("chrome");
            var withChrome = OptimizationPreset.Capture("WithChrome");

            Settings.RemoveFromProcessExclusionList("chrome");
            Settings.AddToProcessExclusionList("firefox");
            Settings.AddToProcessStartList("game");

            Assert.IsFalse(withChrome.MatchesSettings(AllAreas));

            withChrome.ApplyToSettings();

            CollectionAssert.AreEqual(new[] { "chrome" }, Settings.ProcessExclusionList);
            CollectionAssert.IsEmpty(Settings.ProcessStartList);
            Assert.IsTrue(withChrome.MatchesSettings(AllAreas));
        }

        [Test]
        public void Load_SkipsAnInvalidValueAndKeepsTheRest()
        {
            PresetStore.Save(OptimizationPreset.Capture("Broken"));

            using (var key = _store.CreateKey(Constants.App.Registry.Key.Presets + @"\Broken"))
            {
                key.SetValue("AutoOptimizationInterval", "not a number");
                key.SetValue("StandbyListThreshold", -5);
            }

            var loaded = PresetStore.LoadUserPresets().Single();

            Assert.AreEqual(0, loaded.AutoOptimizationInterval);
            Assert.AreEqual(0, loaded.StandbyListThreshold);
            Assert.AreEqual(Settings.MemoryAreas, loaded.MemoryAreas);
        }

        [Test]
        public void Load_RefusesValuesAboveTheSliderLimits()
        {
            PresetStore.Save(OptimizationPreset.Capture("Huge"));

            using (var key = _store.CreateKey(Constants.App.Registry.Key.Presets + @"\Huge"))
            {
                key.SetValue("AutoOptimizationInterval", 169);
                key.SetValue("StandbyListThreshold", 65);
            }

            var loaded = PresetStore.LoadUserPresets().Single();

            Assert.AreEqual(0, loaded.AutoOptimizationInterval);
            Assert.AreEqual(0, loaded.StandbyListThreshold);
        }

        [Test]
        public void LoadUserPresets_IsEmptyWithoutThePresetsKey()
        {
            CollectionAssert.IsEmpty(PresetStore.LoadUserPresets());
        }

        [Test]
        public void GetAll_ListsTheBuiltInPresetsFirstThenTheUserPresetsByName()
        {
            PresetStore.Save(OptimizationPreset.Capture("Zeta"));
            PresetStore.Save(OptimizationPreset.Capture("alpha"));

            CollectionAssert.AreEqual(
                new[] { OptimizationPreset.LightName, OptimizationPreset.BalancedName, OptimizationPreset.AggressiveName, "alpha", "Zeta" },
                PresetStore.GetAll().Select(preset => preset.Name).ToArray());
        }

        [Test]
        public void Delete_RemovesThePreset()
        {
            PresetStore.Save(OptimizationPreset.Capture("Temp"));

            PresetStore.Delete("Temp");

            CollectionAssert.IsEmpty(PresetStore.LoadUserPresets());
            Assert.IsNull(_store.OpenKey(Constants.App.Registry.Key.Presets + @"\Temp"));
        }

        [Test]
        public void Delete_RefusesABuiltInPreset()
        {
            Assert.Throws<InvalidOperationException>(() => PresetStore.Delete(OptimizationPreset.BalancedName));
        }

        [Test]
        public void Rename_MovesTheValuesToTheNewName()
        {
            Settings.AutoOptimizationInterval = 3;
            PresetStore.Save(OptimizationPreset.Capture("Old"));

            PresetStore.Rename("Old", "New");

            var loaded = PresetStore.LoadUserPresets().Single();

            Assert.AreEqual("New", loaded.Name);
            Assert.AreEqual(3, loaded.AutoOptimizationInterval);
            Assert.IsNull(_store.OpenKey(Constants.App.Registry.Key.Presets + @"\Old"));
        }

        [Test]
        public void Rename_CanChangeOnlyTheCase()
        {
            PresetStore.Save(OptimizationPreset.Capture("gaming"));

            PresetStore.Rename("gaming", "Gaming");

            CollectionAssert.AreEqual(new[] { "Gaming" }, PresetStore.LoadUserPresets().Select(preset => preset.Name).ToArray());
        }

        [Test]
        public void Rename_RefusesADuplicateName()
        {
            PresetStore.Save(OptimizationPreset.Capture("One"));
            PresetStore.Save(OptimizationPreset.Capture("Two"));

            Assert.Throws<ArgumentException>(() => PresetStore.Rename("One", "two"));
            Assert.AreEqual(2, PresetStore.LoadUserPresets().Count);
        }

        [Test]
        public void Rename_RefusesABuiltInPreset()
        {
            Assert.Throws<InvalidOperationException>(() => PresetStore.Rename(OptimizationPreset.LightName, "Mine"));
        }

        #endregion

        #region Names

        [TestCase(null, Enums.PresetNameValidation.Empty)]
        [TestCase("", Enums.PresetNameValidation.Empty)]
        [TestCase("   ", Enums.PresetNameValidation.Empty)]
        [TestCase(@"a\b", Enums.PresetNameValidation.InvalidCharacters)]
        [TestCase("a/b", Enums.PresetNameValidation.InvalidCharacters)]
        [TestCase("a|b", Enums.PresetNameValidation.InvalidCharacters)]
        [TestCase("tab\there", Enums.PresetNameValidation.InvalidCharacters)]
        [TestCase("light", Enums.PresetNameValidation.Reserved)]
        [TestCase("BALANCED", Enums.PresetNameValidation.Reserved)]
        [TestCase("Aggressive", Enums.PresetNameValidation.Reserved)]
        [TestCase("My preset", Enums.PresetNameValidation.Valid)]
        [TestCase("  Trimmed  ", Enums.PresetNameValidation.Valid)]
        public void ValidateName(string name, Enums.PresetNameValidation expected)
        {
            Assert.AreEqual(expected, PresetStore.ValidateName(name, null));
        }

        [Test]
        public void ValidateName_RefusesTooLongNames()
        {
            Assert.AreEqual(Enums.PresetNameValidation.Valid, PresetStore.ValidateName(new string('a', OptimizationPreset.MaxNameLength), null));
            Assert.AreEqual(Enums.PresetNameValidation.TooLong, PresetStore.ValidateName(new string('a', OptimizationPreset.MaxNameLength + 1), null));
        }

        [Test]
        public void ValidateName_RefusesTheLocalizedBuiltInAndCustomNames()
        {
            Assert.AreEqual(Enums.PresetNameValidation.Reserved, PresetStore.ValidateName(Localizer.String.PresetCustom, null));
            Assert.AreEqual(Enums.PresetNameValidation.Reserved, PresetStore.ValidateName(Localizer.String.PresetAggressive.ToUpperInvariant(), null));
        }

        [Test]
        public void ValidateName_RefusesADuplicateButNotTheNameBeingRenamed()
        {
            PresetStore.Save(OptimizationPreset.Capture("Mine"));

            Assert.AreEqual(Enums.PresetNameValidation.Duplicate, PresetStore.ValidateName("MINE", null));
            Assert.AreEqual(Enums.PresetNameValidation.Valid, PresetStore.ValidateName("MINE", "Mine"));
        }

        [Test]
        public void Save_RefusesAnInvalidNameAndStoresNothing()
        {
            Assert.Throws<ArgumentException>(() => PresetStore.Save(OptimizationPreset.Capture(@"bad\name")));
            Assert.Throws<ArgumentException>(() => PresetStore.Save(OptimizationPreset.Capture("Balanced")));

            CollectionAssert.IsEmpty(PresetStore.LoadUserPresets());
        }

        [Test]
        public void Save_TrimsTheName()
        {
            PresetStore.Save(OptimizationPreset.Capture("  Spaced  "));

            Assert.AreEqual("Spaced", PresetStore.LoadUserPresets().Single().Name);
        }

        #endregion

        #region View model

        [Test]
        public void ViewModel_DefaultSettingsShowTheBalancedPreset()
        {
            using var viewModel = CreateViewModel();
            Assert.IsNotNull(viewModel.SelectedPreset);
            Assert.AreEqual(OptimizationPreset.BalancedName, viewModel.SelectedPreset.Name);
            Assert.IsFalse(viewModel.IsCustomPreset);
        }

        [Test]
        public void ViewModel_SelectingAPresetAppliesAndSavesIt_SoTheServiceReadsTheSameValues()
        {
            using var viewModel = CreateViewModel();
            var aggressive = Find(viewModel, OptimizationPreset.AggressiveName);

            viewModel.SelectedPreset = aggressive;

            Assert.AreEqual(aggressive.AutoOptimizationInterval, viewModel.AutoOptimizationInterval);

            Settings.AutoOptimizationInterval = 0;
            Settings.Load();

            Assert.AreEqual(aggressive.AutoOptimizationInterval, Settings.AutoOptimizationInterval);
            Assert.AreEqual(aggressive.AutoOptimizationMemoryUsage, Settings.AutoOptimizationMemoryUsage);
            Assert.AreEqual(aggressive.MemoryAreas, Settings.MemoryAreas);
        }

        [Test]
        public void ViewModel_ChangingAValueByHandShowsCustom()
        {
            using var viewModel = CreateViewModel();
            var changed = new List<string>();

            viewModel.SelectedPreset = Find(viewModel, OptimizationPreset.LightName);
            viewModel.PropertyChanged += (sender, e) => changed.Add(e.PropertyName);

            viewModel.AutoOptimizationInterval = 12;

            Assert.IsNull(viewModel.SelectedPreset);
            Assert.IsTrue(viewModel.IsCustomPreset);
            CollectionAssert.Contains(changed, "SelectedPreset");
            CollectionAssert.Contains(changed, "IsCustomPreset");
        }

        [Test]
        public void ViewModel_AChangeByHandLastsUntilRamSweepStartsAgain()
        {
            using (var viewModel = CreateViewModel())
            {
                viewModel.SelectedPreset = Find(viewModel, OptimizationPreset.LightName);
                viewModel.AutoOptimizationInterval = 12;

                // Saved, so the tray and the service use it now
                Settings.Load();
                Assert.AreEqual(12, Settings.AutoOptimizationInterval);
                Assert.AreEqual(OptimizationPreset.LightName, Settings.Preset);
                Assert.IsTrue(Settings.PresetEdited);
            }

            // RamSweep starts again (the tray runs /RestorePreset)
            Assert.IsTrue(PresetStore.RestoreChosen());
            Settings.Load();

            Assert.AreEqual(BuiltIn(OptimizationPreset.LightName).AutoOptimizationInterval, Settings.AutoOptimizationInterval);
            Assert.IsFalse(Settings.PresetEdited);
            Assert.IsFalse(PresetStore.RestoreChosen());

            using (var viewModel = CreateViewModel())
                Assert.AreEqual(OptimizationPreset.LightName, viewModel.SelectedPreset.Name);
        }

        [Test]
        public void ViewModel_ChoosesTheMatchingPresetWhenNoneWasChosen_AndLeavesCustomValuesAlone()
        {
            Settings.Preset = string.Empty;
            Settings.Save();

            using (CreateViewModel())
                Assert.AreEqual(OptimizationPreset.BalancedName, Settings.Preset);

            // 3.0 with values that match no preset: nothing is chosen, so nothing is undone at the next start
            Settings.Preset = string.Empty;
            Settings.AutoOptimizationInterval = 7;
            Settings.Save();

            using (CreateViewModel())
                Assert.AreEqual(string.Empty, Settings.Preset);

            Assert.IsFalse(PresetStore.RestoreChosen());
            Assert.AreEqual(7, Settings.AutoOptimizationInterval);
        }

        [Test]
        public void ViewModel_DeletingTheChosenPresetKeepsItsValues()
        {
            using var viewModel = CreateViewModel();
            viewModel.AutoOptimizationInterval = 5;
            viewModel.NewPresetName = "Five";
            viewModel.SavePresetCommand.Execute(null);
            viewModel.AutoOptimizationInterval = 6;

            viewModel.SelectedPreset = Find(viewModel, "Five");
            viewModel.DeletePresetCommand.Execute(null);

            Assert.AreEqual(5, Settings.AutoOptimizationInterval);
            Assert.IsFalse(PresetStore.RestoreChosen());
            Assert.AreEqual(5, Settings.AutoOptimizationInterval);
        }

        [Test]
        public void ViewModel_ShowsTheLastAppliedPresetWhenTwoPresetsHaveTheSameValues()
        {
            using var viewModel = CreateViewModel();
            viewModel.SelectedPreset = Find(viewModel, OptimizationPreset.BalancedName);
            viewModel.NewPresetName = "Copy";
            viewModel.SavePresetCommand.Execute(null);

            Assert.AreEqual("Copy", viewModel.SelectedPreset.Name);

            viewModel.SelectedPreset = Find(viewModel, OptimizationPreset.BalancedName);

            Assert.AreEqual(OptimizationPreset.BalancedName, viewModel.SelectedPreset.Name);
        }

        [Test]
        public void ViewModel_SavePresetAddsAndSelectsIt()
        {
            using var viewModel = CreateViewModel();
            viewModel.AutoOptimizationInterval = 5;
            viewModel.NewPresetName = "Five";
            viewModel.SavePresetCommand.Execute(null);

            Assert.IsTrue(viewModel.Presets.Any(preset => preset.Name == "Five"));
            Assert.AreEqual("Five", viewModel.SelectedPreset.Name);
            Assert.IsNull(viewModel.PresetNameError);
            Assert.AreEqual(string.Empty, viewModel.NewPresetName);
        }

        [Test]
        public void ViewModel_SavePresetWithAnInvalidNameShowsAnErrorAndSavesNothing()
        {
            using var viewModel = CreateViewModel();
            viewModel.NewPresetName = "light";
            viewModel.SavePresetCommand.Execute(null);

            Assert.IsNotNull(viewModel.PresetNameError);
            Assert.AreEqual(3, viewModel.Presets.Count);
            CollectionAssert.IsEmpty(PresetStore.LoadUserPresets());

            viewModel.NewPresetName = "light 2";

            Assert.IsNull(viewModel.PresetNameError, "Typing clears the error");
        }

        [Test]
        public void ViewModel_RenameAndDeleteWorkOnlyOnUserPresets()
        {
            using var viewModel = CreateViewModel();
            Assert.IsFalse(viewModel.DeletePresetCommand.CanExecute(null), "Balanced is built in");
            Assert.IsFalse(viewModel.RenamePresetCommand.CanExecute(null), "Balanced is built in");

            viewModel.AutoOptimizationInterval = 2;
            viewModel.NewPresetName = "Mine";
            viewModel.SavePresetCommand.Execute(null);

            Assert.IsTrue(viewModel.RenamePresetCommand.CanExecute(null));

            viewModel.NewPresetName = "Ours";
            viewModel.RenamePresetCommand.Execute(null);

            Assert.AreEqual("Ours", viewModel.SelectedPreset.Name);
            Assert.IsFalse(viewModel.Presets.Any(preset => preset.Name == "Mine"));

            viewModel.DeletePresetCommand.Execute(null);

            Assert.IsFalse(viewModel.Presets.Any(preset => preset.Name == "Ours"));
            CollectionAssert.IsEmpty(PresetStore.LoadUserPresets());
            Assert.IsTrue(viewModel.IsCustomPreset, "The values stay; no preset matches them any more");
        }

        [Test]
        public void ViewModel_ResetShowsTheBalancedPresetAgain()
        {
            using var viewModel = CreateViewModel();
            viewModel.AutoOptimizationInterval = 9;
            Assert.IsTrue(viewModel.IsCustomPreset);

            viewModel.ResetSettingsToDefaultConfigurationCommand.Execute(null);

            Assert.AreEqual(OptimizationPreset.BalancedName, viewModel.SelectedPreset.Name);
        }

        #endregion
    }
}

#pragma warning restore CS1591
