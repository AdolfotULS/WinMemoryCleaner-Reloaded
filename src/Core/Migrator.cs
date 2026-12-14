#nullable enable
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

namespace WinMemoryCleaner
{
    /// <summary>  
    /// Migrator  
    /// </summary>  
    public static class Migrator
    {
        /// <summary>  
        /// Check and run migration if needed  
        /// </summary>  
        public static void Run()
        {
            // 2.9+  
            if (App.Version >= new Version(2, 9))
            {
                MigrateSettingsFromCurrentUserToLocalMachine();
                RemoveStartupRegistry();
            }
            // 3.0+
            if (App.Version >= new Version(3, 0))
            {
                RemoveRegistryPath();
            }
            // 3.0.8+
            if (App.Version >= new Version(3, 0, 8))
            {
                CleanupOrphanedOldUpdateFiles();
            }
        }

        #region Classes  

        private static class V28
        {
            internal class Enums
            {
                [Flags]
                internal enum MemoryAreas
                {
                    None = 0,
                    CombinedPageList = 1,
                    ModifiedPageList = 2,
                    ProcessesWorkingSet = 4,
                    StandbyList = 8,
                    StandbyListLowPriority = 16,
                    SystemWorkingSet = 32
                }
            }

            internal class Registry
            {
                internal const string MemoryAreas = "MemoryAreas";
                internal const string TrayIcon = "TrayIcon";
                internal const string TrayIconShowMemoryUsage = "TrayIconShowMemoryUsage";
            }
        }

        private static class V30
        {
            internal class Registry
            {
                internal const string Path = "Path";
            }
        }

        #endregion

        #region Methods

        /// <summary>
        /// Cleans up orphaned old update files from the temp directory. 
        /// These files were created by the old update mechanism and are no longer needed.
        /// </summary>
        private static void CleanupOrphanedOldUpdateFiles()
        {
            try
            {
                var tempPath = Path.GetTempPath();
                var exeName = Path.GetFileName(App.Path);
                
                if (string.IsNullOrWhiteSpace(tempPath) || string.IsNullOrWhiteSpace(exeName))
                    return;

                var patterns = new[]
                {
                    exeName + ".*.new",
                    exeName + ".*.download"
                };
                
                var filesDeleted = 0;
                
                foreach (var pattern in patterns)
                {
                    try
                    {
                        var orphanedFiles = Directory.GetFiles(tempPath, pattern, SearchOption.TopDirectoryOnly);
                        
                        foreach (var file in orphanedFiles)
                        {
                            try
                            {
                                if (Helper.DeleteFile(file))
                                    filesDeleted++;
                            }
                            catch (Exception ex)
                            {
                                Logger.Debug(string.Format(Localizer.Culture, "Failed to delete orphaned update file '{0}': {1}", file, ex.GetMessage()));
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Logger.Debug(string.Format(Localizer.Culture, "Failed to search for orphaned update files with pattern '{0}': {1}", pattern, ex.GetMessage()));
                    }
                }
                
                if (filesDeleted > 0)
                    Logger.Information(string.Format(Localizer.Culture, "Migration cleanup: Removed {0} orphaned old update file(s) from the temp directory", filesDeleted));
            }
            catch (Exception e)
            {
                Logger.Error(e);
            }
        }

        /// <summary>
        /// From version 2.9, settings were moved from the current user key to the local machine to support a new feature that enables the app to run in service mode.
        /// </summary>
        private static void MigrateSettingsFromCurrentUserToLocalMachine()
        {
            try
            {
                if (MigrateSettings(new RegistrySettingsStore(Registry.CurrentUser), new RegistrySettingsStore(Registry.LocalMachine)))
                    Logger.Information("Migration version update: Settings migrated from Current User to Local Machine on registry.");
            }
            catch (Exception e)
            {
                Logger.Error(e);
            }
        }

        /// <summary>
        /// Copies the known settings and the process exclusion list from the user store to the machine store, then deletes them from the user store.
        /// </summary>
        /// <param name="userStore">The user (HKEY_CURRENT_USER) store.</param>
        /// <param name="machineStore">The machine (HKEY_LOCAL_MACHINE) store.</param>
        /// <returns><c>true</c> if there were user settings to migrate; otherwise, <c>false</c>.</returns>
        internal static bool MigrateSettings(ISettingsStore userStore, ISettingsStore machineStore)
        {
            using (var userKey = userStore.OpenKey(Constants.App.Registry.Key.Settings))
            {
                if (userKey == null)
                    return false;

                var settingNames = GetSettingNames();

                using var machineKey = CreateMachineKey(machineStore, Constants.App.Registry.Key.Settings);
                foreach (var name in userKey.GetValueNames())
                {
                    var value = userKey.GetValue(name);

                    switch (name)
                    {
                        case V28.Registry.MemoryAreas:
                            machineKey.SetValue(name, (int)ConvertV28MemoryAreas(value));
                            break;

                        case V28.Registry.TrayIcon:
                            // value! (here and below): the name was just listed by GetValueNames on this open key, so the value exists.
                            // If another process deletes it in between, RegistryKey.SetValue throws ArgumentNullException before writing,
                            // the caller logs it and the user settings are kept, because they are deleted only after every copy succeeds.
                            machineKey.SetValue(V28.Registry.TrayIconShowMemoryUsage, value!);
                            break;

                        default:
                            if (settingNames.Contains(name))
                                machineKey.SetValue(name, value!);
                            break;
                    }
                }
            }

            using (var userKey = userStore.OpenKey(Constants.App.Registry.Key.ProcessExclusionList))
            {
                if (userKey != null)
                {
                    machineStore.DeleteKey(Constants.App.Registry.Key.ProcessExclusionList);

                    using var machineKey = CreateMachineKey(machineStore, Constants.App.Registry.Key.ProcessExclusionList);
                    foreach (var name in userKey.GetValueNames())
                        machineKey.SetValue(name, userKey.GetValue(name) ?? string.Empty);
                }
            }

            userStore.DeleteKey(Constants.App.Registry.Key.ProcessExclusionList);
            userStore.DeleteKey(Constants.App.Registry.Key.Settings);

            return true;
        }

        /// <summary>
        /// Creates (or opens) a machine key, failing with a clear error instead of a null reference when the registry refuses it.
        /// The user settings are deleted only after both copies succeed, so a failure here keeps them for the next start.
        /// </summary>
        private static ISettingsKey CreateMachineKey(ISettingsStore machineStore, string name)
        {
            var key = machineStore.CreateKey(name);

            if (key == null)
                throw new InvalidOperationException(string.Format(System.Globalization.CultureInfo.InvariantCulture, "The registry key {0} could not be created; the user settings were kept.", name));

            return key;
        }

        /// <summary>
        /// Converts the memory areas stored by version 2.8 to the current flags. Registry cache and modified file cache did not exist then, so they are turned on.
        /// </summary>
        /// <param name="value">The stored 2.8 value.</param>
        /// <returns>The current memory areas.</returns>
        internal static Enums.Memory.Areas ConvertV28MemoryAreas(object? value)
        {
            var newMemoryAreas = Enums.Memory.Areas.None;
            V28.Enums.MemoryAreas oldMemoryAreas;

            if (Enum.TryParse(Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture), out oldMemoryAreas) && oldMemoryAreas.IsValid())
            {
                if ((oldMemoryAreas & V28.Enums.MemoryAreas.StandbyList) != 0 && (oldMemoryAreas & V28.Enums.MemoryAreas.StandbyListLowPriority) != 0)
                    oldMemoryAreas &= ~V28.Enums.MemoryAreas.StandbyListLowPriority;
            }

            if ((oldMemoryAreas & V28.Enums.MemoryAreas.CombinedPageList) != 0)
                newMemoryAreas |= Enums.Memory.Areas.CombinedPageList;

            if ((oldMemoryAreas & V28.Enums.MemoryAreas.ModifiedPageList) != 0)
                newMemoryAreas |= Enums.Memory.Areas.ModifiedPageList;

            if ((oldMemoryAreas & V28.Enums.MemoryAreas.ProcessesWorkingSet) != 0)
                newMemoryAreas |= Enums.Memory.Areas.WorkingSet;

            if ((oldMemoryAreas & V28.Enums.MemoryAreas.StandbyList) != 0)
                newMemoryAreas |= Enums.Memory.Areas.StandbyList;

            if ((oldMemoryAreas & V28.Enums.MemoryAreas.StandbyListLowPriority) != 0)
                newMemoryAreas |= Enums.Memory.Areas.StandbyListLowPriority;

            if ((oldMemoryAreas & V28.Enums.MemoryAreas.SystemWorkingSet) != 0)
                newMemoryAreas |= Enums.Memory.Areas.SystemFileCache;

            return newMemoryAreas | Enums.Memory.Areas.RegistryCache | Enums.Memory.Areas.ModifiedFileCache;
        }

        /// <summary>
        /// Gets the names of the settings the app reads, so the migration never copies unknown values from the user's registry.
        /// </summary>
        /// <returns>The setting names.</returns>
        internal static HashSet<string> GetSettingNames()
        {
            return new HashSet<string>(typeof(Settings).GetProperties(BindingFlags.Public | BindingFlags.Static).Select(property => property.Name), StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Removes the registry path.
        /// </summary>
        private static void RemoveRegistryPath()
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(Constants.App.Registry.Key.Settings, true);
                if (key != null && key.GetValue(V30.Registry.Path, null) != null)
                {
                    key.DeleteValue(V30.Registry.Path, false);

                    Logger.Information("Migration version update: Removed path registry entry.");
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
            }
        }

        /// <summary>
        /// Removes the startup registry to avoid UAC warnings. Use a scheduled task instead to run at startup.
        /// </summary>
        private static void RemoveStartupRegistry()
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", true);
                if (key != null && key.GetValue(Constants.App.Title, null) != null)
                {
                    key.DeleteValue(Constants.App.Title);

                    Logger.Information("Migration version update: Removed startup registry entry to avoid UAC warnings.");
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
            }
        }

        #endregion
    }
}
