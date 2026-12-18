#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace RamSweep
{
    /// <summary>
    /// Saves, loads, renames and deletes the user optimization presets. Each preset is a key under
    /// <see cref="Constants.App.Registry.Key.Presets" /> in <see cref="Settings.Store" /> (HKEY_LOCAL_MACHINE by default).
    /// </summary>
    public static class PresetStore
    {
        /// <summary>
        /// The longest automatic optimization interval in hours, as the interval slider allows.
        /// </summary>
        private const int MaxAutoOptimizationInterval = 168;

        /// <summary>
        /// The largest standby list threshold in GB, as the threshold slider allows.
        /// </summary>
        private const int MaxStandbyListThreshold = 64;

        private static readonly char[] InvalidNameCharacters = { '\\', '/', ':', '*', '?', '"', '<', '>', '|' };

        /// <summary>
        /// Applies the chosen preset (<see cref="Settings.Preset" />) again if its values were changed by hand: those changes last
        /// until RamSweep starts again. A chosen preset that no longer exists is forgotten and the current values stay.
        /// </summary>
        /// <returns><c>true</c> if the settings changed.</returns>
        public static bool RestoreChosen()
        {
            if (!Settings.PresetEdited)
                return false;

            var preset = GetAll().FirstOrDefault(preset => string.Equals(preset.Name, Settings.Preset, StringComparison.OrdinalIgnoreCase));

            if (preset != null)
                preset.ApplyToSettings();
            else
                Settings.Preset = string.Empty;

            Settings.PresetEdited = false;
            Settings.Save();

            return preset != null;
        }

        /// <summary>
        /// Deletes a user preset. Deleting a preset that does not exist does nothing.
        /// </summary>
        /// <param name="name">The preset name.</param>
        /// <exception cref="InvalidOperationException">The preset is built in.</exception>
        public static void Delete(string name)
        {
            if (IsBuiltInName(name))
                throw new InvalidOperationException("A built-in preset cannot be deleted");

            if (string.IsNullOrWhiteSpace(name))
                return;

            Settings.Store.DeleteKey(GetKeyName(name.Trim()));
        }

        /// <summary>
        /// Gets the built-in presets followed by the user presets (sorted by name).
        /// </summary>
        /// <returns>The presets.</returns>
        public static List<OptimizationPreset> GetAll()
        {
            var presets = new List<OptimizationPreset>(OptimizationPreset.BuiltIn);

            presets.AddRange(LoadUserPresets());

            return presets;
        }

        /// <summary>
        /// Loads the user presets, sorted by name. A preset that cannot be read is skipped and logged; a value that cannot be read
        /// takes the value of the Balanced preset.
        /// </summary>
        /// <returns>The user presets.</returns>
        public static List<OptimizationPreset> LoadUserPresets()
        {
            var presets = new List<OptimizationPreset>();

            string[] names;

            try
            {
                names = Settings.Store.GetSubKeyNames(Constants.App.Registry.Key.Presets);
            }
            catch (Exception e)
            {
                Logger.Warning("Failed to list the presets: " + e.Message);
                return presets;
            }

            foreach (var name in names)
            {
                try
                {
                    var preset = Load(name);

                    if (preset != null)
                        presets.Add(preset);
                }
                catch (Exception e)
                {
                    Logger.Warning("Failed to load the preset " + name + ": " + e.Message);
                }
            }

            return presets.OrderBy(preset => preset.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>
        /// Renames a user preset.
        /// </summary>
        /// <param name="name">The current name.</param>
        /// <param name="newName">The new name (trimmed).</param>
        /// <exception cref="InvalidOperationException">The preset is built in.</exception>
        /// <exception cref="ArgumentException">The new name is not valid (<see cref="ValidateName" />) or the preset does not exist.</exception>
        public static void Rename(string name, string newName)
        {
            if (IsBuiltInName(name))
                throw new InvalidOperationException("A built-in preset cannot be renamed");

            var validation = ValidateName(newName, name);

            if (validation != Enums.PresetNameValidation.Valid)
                throw new ArgumentException(string.Format(CultureInfo.InvariantCulture, "Invalid preset name ({0})", validation), "newName");

            var preset = string.IsNullOrWhiteSpace(name) ? null : Load(name.Trim());

            if (preset == null)
                throw new ArgumentException("The preset does not exist", "name");

            var renamed = preset.WithName(newName.Trim());

            if (string.Equals(preset.Name, renamed.Name, StringComparison.OrdinalIgnoreCase))
            {
                Settings.Store.DeleteKey(GetKeyName(preset.Name));

                try
                {
                    Write(renamed);
                }
                catch
                {
                    Write(preset);
                    throw;
                }
            }
            else
            {
                Write(renamed);
                Settings.Store.DeleteKey(GetKeyName(preset.Name));
            }
        }

        /// <summary>
        /// Saves a new user preset.
        /// </summary>
        /// <param name="preset">The preset; its name is trimmed.</param>
        /// <exception cref="InvalidOperationException">The preset is built in.</exception>
        /// <exception cref="ArgumentException">The name is not valid (<see cref="ValidateName" />).</exception>
        public static void Save(OptimizationPreset preset)
        {
            if (preset == null)
                throw new ArgumentNullException("preset");

            if (preset.IsBuiltIn)
                throw new InvalidOperationException("A built-in preset cannot be saved");

            var validation = ValidateName(preset.Name, null);

            if (validation != Enums.PresetNameValidation.Valid)
                throw new ArgumentException(string.Format(CultureInfo.InvariantCulture, "Invalid preset name ({0})", validation), "preset");

            Write(preset.WithName(preset.Name.Trim()));
        }

        /// <summary>
        /// Checks a user preset name. Names are trimmed and compared without case, like registry key names.
        /// </summary>
        /// <param name="name">The name.</param>
        /// <param name="renamingFrom">The name of the preset being renamed, which the new name may repeat; <c>null</c> for a new preset.</param>
        /// <returns>The result.</returns>
        public static Enums.PresetNameValidation ValidateName(string name, string? renamingFrom)
        {
            if (string.IsNullOrWhiteSpace(name))
                return Enums.PresetNameValidation.Empty;

            var trimmed = name.Trim();

            if (trimmed.Length > OptimizationPreset.MaxNameLength)
                return Enums.PresetNameValidation.TooLong;

            if (trimmed.IndexOfAny(InvalidNameCharacters) >= 0 || trimmed.Any(char.IsControl))
                return Enums.PresetNameValidation.InvalidCharacters;

            if (GetReservedNames().Contains(trimmed, StringComparer.OrdinalIgnoreCase))
                return Enums.PresetNameValidation.Reserved;

            var isRenamingItself = renamingFrom != null && string.Equals(trimmed, renamingFrom.Trim(), StringComparison.OrdinalIgnoreCase);

            if (!isRenamingItself && LoadUserPresets().Any(preset => string.Equals(preset.Name, trimmed, StringComparison.OrdinalIgnoreCase)))
                return Enums.PresetNameValidation.Duplicate;

            return Enums.PresetNameValidation.Valid;
        }

        private static string GetKeyName(string name)
        {
            return Constants.App.Registry.Key.Presets + @"\" + name;
        }

        /// <summary>
        /// Gets the names a user preset cannot take: the built-in ids, their localized names and the localized "Custom".
        /// </summary>
        private static IEnumerable<string> GetReservedNames()
        {
            foreach (var preset in OptimizationPreset.BuiltIn)
            {
                yield return preset.Name;

                var displayName = OptimizationPreset.GetBuiltInDisplayName(preset.Name);

                if (displayName != null && !string.IsNullOrWhiteSpace(displayName))
                    yield return displayName.Trim();
            }

            if (Localizer.String != null && !string.IsNullOrWhiteSpace(Localizer.String.PresetCustom))
                yield return Localizer.String.PresetCustom.Trim();
        }

        private static bool IsBuiltInName(string name)
        {
            return name != null && OptimizationPreset.BuiltIn.Any(preset => string.Equals(preset.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Reads a user preset.
        /// </summary>
        /// <param name="name">The preset name (the key name).</param>
        /// <returns>The preset; <c>null</c> when it does not exist.</returns>
        private static OptimizationPreset? Load(string name)
        {
            var defaults = OptimizationPreset.BuiltIn.First(preset => preset.Name == OptimizationPreset.BalancedName);

            using var key = Settings.Store.OpenKey(GetKeyName(name));
            if (key == null)
                return null;

            return new OptimizationPreset(
                name,
                false,
                ReadMemoryAreas(key, defaults.MemoryAreas),
                ReadInt(key, Helper.NameOf(() => defaults.AutoOptimizationInterval), defaults.AutoOptimizationInterval, 0, MaxAutoOptimizationInterval),
                ReadInt(key, Helper.NameOf(() => defaults.AutoOptimizationMemoryUsage), defaults.AutoOptimizationMemoryUsage, 0, 100),
                ReadInt(key, Helper.NameOf(() => defaults.StandbyListThreshold), defaults.StandbyListThreshold, 0, MaxStandbyListThreshold),
                ReadBool(key, Helper.NameOf(() => defaults.ExcludeForegroundApp), defaults.ExcludeForegroundApp),
                ReadBool(key, Helper.NameOf(() => defaults.SkipAutoOptimizationOnFullScreen), defaults.SkipAutoOptimizationOnFullScreen),
                ReadList(key, Helper.NameOf(() => defaults.ProcessExclusionList)),
                ReadList(key, Helper.NameOf(() => defaults.ProcessStartList)));
        }

        private static bool ReadBool(ISettingsKey key, string name, bool defaultValue)
        {
            try
            {
                var value = key.GetValue(name);

                return value == null ? defaultValue : Convert.ToBoolean(value, CultureInfo.InvariantCulture);
            }
            catch (Exception e)
            {
                Logger.Warning(string.Format(CultureInfo.InvariantCulture, "Invalid preset value for {0}, using the default ({1}): {2}", name, defaultValue, e.Message));
                return defaultValue;
            }
        }

        /// <summary>
        /// Reads a whole number; a value that cannot be read or is out of range takes the default.
        /// </summary>
        private static int ReadInt(ISettingsKey key, string name, int defaultValue, int minimum, int maximum)
        {
            try
            {
                var value = key.GetValue(name);

                if (value == null)
                    return defaultValue;

                var number = Convert.ToInt32(value, CultureInfo.InvariantCulture);

                if (number < minimum || number > maximum)
                    throw new ArgumentOutOfRangeException(name, number, "Out of range");

                return number;
            }
            catch (Exception e)
            {
                Logger.Warning(string.Format(CultureInfo.InvariantCulture, "Invalid preset value for {0}, using the default ({1}): {2}", name, defaultValue, e.Message));
                return defaultValue;
            }
        }

        /// <summary>
        /// Reads a process list (a multi-string value); a missing value is an empty list.
        /// </summary>
        private static IEnumerable<string> ReadList(ISettingsKey key, string name)
        {
            var value = key.GetValue(name);
            var list = value as string[];

            if (list != null)
                return list;

            return value is string { Length: > 0 } single ? new[] { single } : new string[0];
        }

        private static Enums.Memory.Areas ReadMemoryAreas(ISettingsKey key, Enums.Memory.Areas defaultValue)
        {
            const string name = "MemoryAreas";

            try
            {
                var value = key.GetValue(name);

                if (value == null)
                    return defaultValue;

                var areas = (Enums.Memory.Areas)Convert.ToInt32(value, CultureInfo.InvariantCulture);

                if (!((Enum)areas).IsValid())
                    throw new FormatException(string.Format(CultureInfo.InvariantCulture, "'{0}' is not a valid memory area", value));

                return areas;
            }
            catch (Exception e)
            {
                Logger.Warning(string.Format(CultureInfo.InvariantCulture, "Invalid preset value for {0}, using the default ({1}): {2}", name, defaultValue, e.Message));
                return defaultValue;
            }
        }

        private static string[] ToArray(IEnumerable<string>? processes)
        {
            return processes == null ? new string[0] : processes.ToArray();
        }

        private static void Write(OptimizationPreset preset)
        {
            using var key = Settings.Store.CreateKey(GetKeyName(preset.Name));
            if (key == null)
                throw new InvalidOperationException("The preset key cannot be created");

            key.SetValue(Helper.NameOf(() => preset.MemoryAreas), (int)preset.MemoryAreas);
            key.SetValue(Helper.NameOf(() => preset.AutoOptimizationInterval), preset.AutoOptimizationInterval);
            key.SetValue(Helper.NameOf(() => preset.AutoOptimizationMemoryUsage), preset.AutoOptimizationMemoryUsage);
            key.SetValue(Helper.NameOf(() => preset.StandbyListThreshold), preset.StandbyListThreshold);
            key.SetValue(Helper.NameOf(() => preset.ExcludeForegroundApp), preset.ExcludeForegroundApp ? 1 : 0);
            key.SetValue(Helper.NameOf(() => preset.SkipAutoOptimizationOnFullScreen), preset.SkipAutoOptimizationOnFullScreen ? 1 : 0);
            key.SetValue(Helper.NameOf(() => preset.ProcessExclusionList), ToArray(preset.ProcessExclusionList));
            key.SetValue(Helper.NameOf(() => preset.ProcessStartList), ToArray(preset.ProcessStartList));
        }
    }
}
