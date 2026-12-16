#nullable enable

using NUnit.Framework;

#pragma warning disable CS1591

namespace RamSweep.Test
{
    /// <summary>
    /// Keeps every test away from the real settings (HKLM\SOFTWARE\RamSweep), which the installed app shares:
    /// tests that switch the language or save settings left the app in another language (Greek) or at its defaults.
    /// </summary>
    [SetUpFixture]
    public class SettingsIsolation
    {
        private ISettingsStore? _previousStore;

        [OneTimeSetUp]
        public void UseMemoryStore()
        {
            _previousStore = Settings.Store;
            Settings.Store = new MemorySettingsStore();
            Settings.Load();
        }

        [OneTimeTearDown]
        public void RestoreStore()
        {
            if (_previousStore != null)
                Settings.Store = _previousStore;
        }
    }
}
