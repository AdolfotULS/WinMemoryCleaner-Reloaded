#nullable enable
using Microsoft.Win32;
using System;

namespace WinMemoryCleaner
{
    /// <summary>
    /// Storage for the app settings, so they can be read and written without touching the registry in tests.
    /// </summary>
    internal interface ISettingsStore
    {
        /// <summary>
        /// Creates or opens a key for writing.
        /// </summary>
        /// <param name="name">The key name.</param>
        /// <returns>The key, or <c>null</c> when it cannot be created.</returns>
        ISettingsKey? CreateKey(string name);

        /// <summary>
        /// Deletes a key and its values, if it exists.
        /// </summary>
        /// <param name="name">The key name.</param>
        void DeleteKey(string name);

        /// <summary>
        /// Gets the names of the subkeys of a key.
        /// </summary>
        /// <param name="name">The key name.</param>
        /// <returns>The subkey names; empty when the key does not exist.</returns>
        string[] GetSubKeyNames(string name);

        /// <summary>
        /// Opens an existing key for reading.
        /// </summary>
        /// <param name="name">The key name.</param>
        /// <returns>The key, or <c>null</c> when it does not exist.</returns>
        ISettingsKey? OpenKey(string name);
    }

    /// <summary>
    /// A settings key.
    /// </summary>
    internal interface ISettingsKey : IDisposable
    {
        /// <summary>
        /// Deletes a value, if it exists.
        /// </summary>
        /// <param name="name">The value name.</param>
        void DeleteValue(string name);

        /// <summary>
        /// Gets a value.
        /// </summary>
        /// <param name="name">The value name.</param>
        /// <returns>The value, or <c>null</c> when it does not exist.</returns>
        object? GetValue(string name);

        /// <summary>
        /// Gets the value names.
        /// </summary>
        /// <returns>The value names.</returns>
        string[] GetValueNames();

        /// <summary>
        /// Sets a value. The stored type follows the value type, as in <see cref="RegistryKey.SetValue(string, object)" />.
        /// </summary>
        /// <param name="name">The value name.</param>
        /// <param name="value">The value.</param>
        void SetValue(string name, object value);
    }

    /// <summary>
    /// Settings stored in the registry, under HKEY_LOCAL_MACHINE by default.
    /// </summary>
    internal sealed class RegistrySettingsStore : ISettingsStore
    {
        private readonly RegistryKey _root;

        /// <summary>
        /// Initializes a new instance of the <see cref="RegistrySettingsStore" /> class for HKEY_LOCAL_MACHINE.
        /// </summary>
        public RegistrySettingsStore()
            : this(Registry.LocalMachine)
        {
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="RegistrySettingsStore" /> class.
        /// </summary>
        /// <param name="root">The registry root key.</param>
        public RegistrySettingsStore(RegistryKey root)
        {
            if (root == null)
                throw new ArgumentNullException("root");

            _root = root;
        }
        /// <summary>
        /// Creates or opens a key for writing.
        /// </summary>
        /// <param name="name">The key name.</param>
        /// <returns>The key, or <c>null</c> when it cannot be created.</returns>
        public ISettingsKey? CreateKey(string name)
        {
            return Wrap(_root.CreateSubKey(name));
        }

        /// <summary>
        /// Deletes a key and its values, if it exists.
        /// </summary>
        /// <param name="name">The key name.</param>
        public void DeleteKey(string name)
        {
            _root.DeleteSubKey(name, false);
        }

        /// <summary>
        /// Gets the names of the subkeys of a key.
        /// </summary>
        /// <param name="name">The key name.</param>
        /// <returns>The subkey names; empty when the key does not exist.</returns>
        public string[] GetSubKeyNames(string name)
        {
            using (var key = _root.OpenSubKey(name))
                return key == null ? new string[0] : key.GetSubKeyNames();
        }

        /// <summary>
        /// Opens an existing key for reading.
        /// </summary>
        /// <param name="name">The key name.</param>
        /// <returns>The key, or <c>null</c> when it does not exist.</returns>
        public ISettingsKey? OpenKey(string name)
        {
            return Wrap(_root.OpenSubKey(name));
        }

        [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(key))]
        private static ISettingsKey? Wrap(RegistryKey? key)
        {
            return key == null ? null : new RegistrySettingsKey(key);
        }

        private sealed class RegistrySettingsKey : ISettingsKey
        {
            private readonly RegistryKey _key;

            public RegistrySettingsKey(RegistryKey key)
            {
                _key = key;
            }

            public void DeleteValue(string name)
            {
                _key.DeleteValue(name, false);
            }

            public void Dispose()
            {
                _key.Dispose();
            }

            public object? GetValue(string name)
            {
                return _key.GetValue(name, null);
            }

            public string[] GetValueNames()
            {
                return _key.GetValueNames();
            }

            public void SetValue(string name, object value)
            {
                _key.SetValue(name, value);
            }
        }
    }
}
