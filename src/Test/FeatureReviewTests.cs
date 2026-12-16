using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Windows.Input;
using System.Xml.Linq;

#pragma warning disable CS1591 // Missing XML comment for publicly visible type or member

namespace RamSweep.Test
{
    /// <summary>
    /// Regression tests for bugs that only show up when the app is used (found by reviewing each feature end to end).
    /// Settings live in an in-memory store and the startup task, shortcut and hotkeys are faked, so the machine is never changed.
    /// </summary>
    [TestFixture]
    public class FeatureReviewTests
    {
        private Action _previousApplySystemSettings;
        private ISettingsStore _previousStore;

        private static string SourceDirectory
        {
            get { return Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory, "..", "..", "..")); }
        }

        [SetUp]
        public void SetUp()
        {
            if (System.Windows.Application.Current == null)
                new System.Windows.Application();

            if (App.Version == null)
                typeof(App).GetProperty("Version").SetValue(null, typeof(App).Assembly.GetName().Version, null);

            _previousStore = Settings.Store;
            _previousApplySystemSettings = MainViewModel.ApplySystemSettings;

            Settings.Store = new MemorySettingsStore();
            Settings.Reset(true);
            Settings.ThemeMode = Enums.ThemeMode.Dark;
            Settings.AutoUpdate = false;
        }

        [TearDown]
        public void TearDown()
        {
            MainViewModel.ApplySystemSettings = _previousApplySystemSettings;
            Settings.Store = _previousStore;
            Settings.Load();
        }

        [Test]
        public void ResetSettings_UnregistersTheCustomHotkeyAndLeavesTheHotkeyOff()
        {
            MainViewModel.ApplySystemSettings = () => { };

            var hotkeys = new RecordingHotkeyService();

            using var viewModel = new MainViewModel(new ComputerService(), hotkeys, new SilentNotificationService());
            viewModel.UseHotkey = true;
            viewModel.OptimizationKey = Key.F5;

            CollectionAssert.AreEquivalent(new[] { new Hotkey(ModifierKeys.Control | ModifierKeys.Alt, Key.F5) }, hotkeys.Registered);

            viewModel.ResetSettingsToDefaultConfigurationCommand.Execute(null);

            Assert.IsFalse(viewModel.UseHotkey);
            CollectionAssert.IsEmpty(hotkeys.Registered, "The hotkey must not work after a reset: the default turns it off");
        }

        [Test]
        public void ResetSettings_AppliesTheStartupTaskShortcutAndPriorityRightAway()
        {
            var calls = new List<string>();

            MainViewModel.ApplySystemSettings = () => calls.Add(string.Format("{0}|{1}|{2}", Settings.RunOnStartup, Settings.CreateStartMenuShortcut, Settings.RunOnPriority));

            using (var viewModel = new MainViewModel(new ComputerService(), new RecordingHotkeyService(), new SilentNotificationService()))
            {
                Settings.RunOnStartup = true;
                Settings.CreateStartMenuShortcut = false;
                Settings.RunOnPriority = Enums.Priority.Normal;

                viewModel.ResetSettingsToDefaultConfigurationCommand.Execute(null);
            }

            CollectionAssert.AreEqual(new[] { "False|True|Low" }, calls);
        }

        [Test]
        public void ProcessExclusionList_CanBeTypedByHand()
        {
            var window = XDocument.Load(Path.Combine(SourceDirectory, "View", "Window", "MainWindow.xaml"));
            var comboBox = window.Descendants().Single(element => element.Name.LocalName == "ComboBox" && (string)element.Attribute("Name") == "Processes");

            Assert.AreEqual("True", (string)comboBox.Attribute("IsEditable"));
            StringAssert.Contains("SelectedProcess", (string)comboBox.Attribute("Text"));
        }

        [Test]
        public void ProcessExclusionList_TypedNameCanBeAdded()
        {
            MainViewModel.ApplySystemSettings = () => { };

            using var viewModel = new MainViewModel(new ComputerService(), new RecordingHotkeyService(), new SilentNotificationService());
            viewModel.SelectedProcess = "   ";
            Assert.IsFalse(viewModel.AddProcessToExclusionListCommand.CanExecute(viewModel.SelectedProcess));

            viewModel.SelectedProcess = "Not Running App.exe";
            Assert.IsTrue(viewModel.AddProcessToExclusionListCommand.CanExecute(viewModel.SelectedProcess));

            viewModel.AddProcessToExclusionListCommand.Execute(viewModel.SelectedProcess);

            CollectionAssert.Contains(Settings.ProcessExclusionList, "not running app");
        }

        private static readonly string[] MemoryAreaNames =
        {
            "CombinedPageList", "ModifiedFileCache", "ModifiedPageList", "RegistryCache",
            "StandbyList", "StandbyListLowPriority", "SystemFileCache", "WorkingSet"
        };

        private static string GetText(Localization localization, string name)
        {
            var property = typeof(Localization).GetProperty(name);

            Assert.IsNotNull(property, "Localization has no {0} text", name);

            return (string)property.GetValue(localization, null);
        }

        [Test]
        public void GermanTexts_CapitalizeNounsInsideTheText()
        {
            // The app capitalizes only the first letter (Capitalize keeps the rest), so German nouns after it must be stored capitalized
            var nouns = new[] { "apps", "arbeitsspeicher", "hintergrund", "liste", "optimierung", "priorität", "prozesse", "seiten", "speicher", "start", "version" };
            var text = File.ReadAllText(Path.Combine(SourceDirectory, "Resources", "Localization", "German.json"));

            foreach (System.Text.RegularExpressions.Match match in System.Text.RegularExpressions.Regex.Matches(text, "\"(\\w+)\": \"([^\"]*)\""))
                foreach (var noun in nouns)
                    Assert.IsFalse(System.Text.RegularExpressions.Regex.IsMatch(match.Groups[2].Value, "[\\s(-]" + noun + "\\b"), "German {0}: \"{1}\" has the noun \"{2}\" in lowercase", match.Groups[1].Value, match.Groups[2].Value, noun);
        }

        [Test]
        public void MemoryAreaToolTips_AreTranslatedInEveryLanguage()
        {
            var directory = Path.Combine(SourceDirectory, "Resources", "Localization");
            var serializer = new DataContractJsonSerializer(typeof(Localization));
            Localization english;

            using (var stream = File.OpenRead(Path.Combine(directory, "English.json")))
                english = (Localization)serializer.ReadObject(stream);

            foreach (var file in Directory.GetFiles(directory, "*.json"))
            {
                Localization localization;

                using (var stream = File.OpenRead(file))
                    localization = (Localization)serializer.ReadObject(stream);

                foreach (var name in MemoryAreaNames)
                {
                    var text = GetText(localization, name + "Description");

                    Assert.IsFalse(string.IsNullOrWhiteSpace(text), "{0}: {1}Description is empty", Path.GetFileName(file), name);

                    if (!file.EndsWith("English.json", StringComparison.OrdinalIgnoreCase))
                        Assert.AreNotEqual(GetText(english, name + "Description"), text, "{0}: {1}Description is not translated", Path.GetFileName(file), name);
                }
            }
        }

        [Test]
        public void MemoryAreaToolTips_UseTheSelectedLanguage()
        {
            MainViewModel.ApplySystemSettings = () => { };

            using var viewModel = new MainViewModel(new ComputerService(), new RecordingHotkeyService(), new SilentNotificationService());
            var items = viewModel.MemoryAreaItems;

            foreach (var name in MemoryAreaNames)
            {
                var item = items.Single(i => i.Name == GetText(Localizer.String, name));

                StringAssert.StartsWith(GetText(Localizer.String, name + "Description"), item.ToolTip);
                StringAssert.Contains("Windows:", item.ToolTip);
            }
        }

        internal sealed class RecordingHotkeyService : IHotkeyService
        {
            public RecordingHotkeyService()
            {
                Registered = new HashSet<Hotkey>();
            }

            public List<Key> Keys
            {
                get { return new List<Key> { Key.F5, Key.M }; }
            }

            public Dictionary<ModifierKeys, string> Modifiers
            {
                get { return new Dictionary<ModifierKeys, string> { { ModifierKeys.Control | ModifierKeys.Alt, "CTRL + ALT" } }; }
            }

            public HashSet<Hotkey> Registered { get; private set; }

            public void Dispose()
            {
            }

            public bool Register(Hotkey hotkey, Action action)
            {
                Registered.Add(hotkey);
                return true;
            }

            public bool Unregister(Hotkey hotkey)
            {
                return Registered.Remove(hotkey);
            }
        }

        internal sealed class SilentNotificationService : INotificationService
        {
            public event EventHandler<NotificationEventArgs> Notified
            {
                add { }
                remove { }
            }

            public void Ask(string message, string acceptText, Action accept, string declineText, Action decline)
            {
            }

            public event EventHandler OptimizeRequested
            {
                add { }
                remove { }
            }

            public void Dispose()
            {
            }

            public void Initialize()
            {
            }

            public void Loading(bool running)
            {
            }

            public void Notify(string message, string title = null, int timeout = 5, Enums.Icon.Notification icon = Enums.Icon.Notification.None, Uri link = null, bool windowOnly = false)
            {
            }

            public void RefreshTheme()
            {
            }

            public void Update(Memory memory, bool isOptimizing = false)
            {
            }
        }
    }
}

#pragma warning restore CS1591 // Missing XML comment for publicly visible type or member
