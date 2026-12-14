using Microsoft.Win32;
using NUnit.Framework;
using System.Collections.Generic;

#pragma warning disable CS1591 // Missing XML comment for publicly visible type or member

namespace WinMemoryCleaner.Test
{
    /// <summary>
    /// Protects the real app settings (HKLM) from the tests.
    /// Tests call Settings.Save, which writes to HKEY_LOCAL_MACHINE when the runner is elevated.
    /// The registry values are captured before any test runs and restored after all of them, so the user's settings survive.
    /// </summary>
    [SetUpFixture]
    public sealed class TestCleanup
    {
        private RegistrySnapshot _processExclusionList;
        private RegistrySnapshot _settings;

        [SetUp]
        public void CaptureSettingsBeforeAllTests()
        {
            _settings = RegistrySnapshot.Capture(Constants.App.Registry.Key.Settings);
            _processExclusionList = RegistrySnapshot.Capture(Constants.App.Registry.Key.ProcessExclusionList);
        }

        [TearDown]
        public void RestoreSettingsAfterAllTests()
        {
            // Without elevation, Settings.Save could not write either: the restore fails the same way and nothing changed
            try
            {
                if (_settings != null)
                    _settings.Restore();

                if (_processExclusionList != null)
                    _processExclusionList.Restore();
            }
            catch (System.UnauthorizedAccessException)
            {
                // Not elevated
            }
            catch (System.Security.SecurityException)
            {
                // Not elevated
            }

            // Reload the static settings from the restored registry
            Settings.Load();
        }

        /// <summary>
        /// The values of one registry key (not its subkeys), or the fact that the key did not exist
        /// </summary>
        internal sealed class RegistrySnapshot
        {
            private readonly bool _existed;
            private readonly string _keyName;
            private readonly Dictionary<string, KeyValuePair<object, RegistryValueKind>> _values = new Dictionary<string, KeyValuePair<object, RegistryValueKind>>();

            private RegistrySnapshot(string keyName, bool existed)
            {
                _keyName = keyName;
                _existed = existed;
            }

            internal static RegistrySnapshot Capture(string keyName)
            {
                using (var key = Registry.LocalMachine.OpenSubKey(keyName))
                {
                    var snapshot = new RegistrySnapshot(keyName, key != null);

                    if (key != null)
                    {
                        foreach (var name in key.GetValueNames())
                            snapshot._values[name] = new KeyValuePair<object, RegistryValueKind>(key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames), key.GetValueKind(name));
                    }

                    return snapshot;
                }
            }

            internal void Restore()
            {
                if (!_existed)
                {
                    if (_keyName == Constants.App.Registry.Key.ProcessExclusionList)
                    {
                        Registry.LocalMachine.DeleteSubKeyTree(_keyName, false);
                        return;
                    }

                    using (var key = Registry.LocalMachine.OpenSubKey(_keyName, true))
                    {
                        if (key == null)
                            return;

                        // Only the values: the settings key also holds the ProcessExclusionList subkey, restored on its own
                        foreach (var name in key.GetValueNames())
                            key.DeleteValue(name, false);
                    }

                    return;
                }

                using (var key = Registry.LocalMachine.CreateSubKey(_keyName))
                {
                    if (key == null)
                        return;

                    foreach (var name in key.GetValueNames())
                    {
                        if (!_values.ContainsKey(name))
                            key.DeleteValue(name, false);
                    }

                    foreach (var value in _values)
                        key.SetValue(value.Key, value.Value.Key, value.Value.Value);
                }
            }
        }
    }
}

#pragma warning restore CS1591 // Missing XML comment for publicly visible type or member
