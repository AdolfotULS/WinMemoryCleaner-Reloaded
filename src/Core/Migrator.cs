#nullable enable
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

namespace RamSweep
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
            // 3.0.29+ (Windows Memory Cleaner renamed to RamSweep)
            if (App.Version >= new Version(3, 0, 29))
            {
                MigrateStartupTaskToNewName();
                RemoveLegacyStartMenuShortcut();
                MigrateServiceToNewName();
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

        /// <summary>
        /// Registry keys used up to 3.0.28, before the app was renamed to RamSweep.
        /// </summary>
        internal static class V3028
        {
            internal const string ProcessExclusionList = Constants.App.Legacy.RegistryKey + @"\ProcessExclusionList";
            internal const string Settings = Constants.App.Legacy.RegistryKey;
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
            using (var userKey = userStore.OpenKey(V3028.Settings))
            {
                if (userKey == null)
                    return false;

                var settingNames = GetSettingNames();

                using var machineKey = CreateMachineKey(machineStore, Constants.App.Registry.Key.Settings);
                foreach (var name in userKey.GetValueNames())
                {
                    var value = userKey.GetValue(name);

                    // A value deleted since GetValueNames listed it has nothing to migrate; skipping it keeps the rest of the migration going
                    if (value == null)
                        continue;

                    switch (name)
                    {
                        case V28.Registry.MemoryAreas:
                            machineKey.SetValue(name, (int)ConvertV28MemoryAreas(value));
                            break;

                        case V28.Registry.TrayIcon:
                            machineKey.SetValue(V28.Registry.TrayIconShowMemoryUsage, value);
                            break;

                        default:
                            if (settingNames.Contains(name))
                                machineKey.SetValue(name, value);
                            break;
                    }
                }
            }

            using (var userKey = userStore.OpenKey(V3028.ProcessExclusionList))
            {
                if (userKey != null)
                {
                    machineStore.DeleteKey(Constants.App.Registry.Key.ProcessExclusionList);

                    using var machineKey = CreateMachineKey(machineStore, Constants.App.Registry.Key.ProcessExclusionList);
                    foreach (var name in userKey.GetValueNames())
                        machineKey.SetValue(name, userKey.GetValue(name) ?? string.Empty);
                }
            }

            userStore.DeleteKey(V3028.ProcessExclusionList);
            userStore.DeleteKey(V3028.Settings);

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
                using var key = Registry.LocalMachine.OpenSubKey(V3028.Settings, true);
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
                if (key != null && key.GetValue(Constants.App.Legacy.Title, null) != null)
                {
                    key.DeleteValue(Constants.App.Legacy.Title);

                    Logger.Information("Migration version update: Removed startup registry entry to avoid UAC warnings.");
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
            }
        }

        /// <summary>
        /// From version 3.0.29 the app is called RamSweep: copies the old registry key, with its values and subkeys, to the new one and then deletes the old key.
        /// When the new key already exists, it is kept as it is and only the old key is deleted.
        /// <see cref="Settings" /> calls it before loading, so the settings are never read (and saved as defaults) from the empty new key.
        /// </summary>
        /// <param name="store">The settings store.</param>
        /// <returns><c>true</c> if there was an old key; otherwise, <c>false</c>.</returns>
        internal static bool MigrateRegistryKey(ISettingsStore store)
        {
            var legacy = Constants.App.Legacy.RegistryKey;
            var current = Constants.App.Registry.Key.Settings;

            if (!KeyExists(store, legacy))
                return false;

            if (!KeyExists(store, current))
                CopyKey(store, legacy, current);

            DeleteKeyTree(store, legacy);

            return true;
        }

        private static bool KeyExists(ISettingsStore store, string name)
        {
            using (var key = store.OpenKey(name))
            {
                if (key != null)
                    return true;
            }

            return store.GetSubKeyNames(name).Length > 0;
        }

        private static void CopyKey(ISettingsStore store, string source, string destination)
        {
            using (var sourceKey = store.OpenKey(source))
            {
                using var destinationKey = CreateMachineKey(store, destination);

                if (sourceKey != null)
                {
                    foreach (var name in sourceKey.GetValueNames())
                    {
                        var value = sourceKey.GetValue(name);

                        // A value deleted since GetValueNames listed it has nothing to copy
                        if (value != null)
                            destinationKey.SetValue(name, value);
                    }
                }
            }

            foreach (var subKey in store.GetSubKeyNames(source))
                CopyKey(store, source + @"\" + subKey, destination + @"\" + subKey);
        }

        private static void DeleteKeyTree(ISettingsStore store, string name)
        {
            foreach (var subKey in store.GetSubKeyNames(name))
                DeleteKeyTree(store, name + @"\" + subKey);

            store.DeleteKey(name);
        }

        /// <summary>
        /// Deletes the startup task created with the old name and, if it existed, creates it again with the new one.
        /// </summary>
        private static void MigrateStartupTaskToNewName()
        {
            try
            {
                if (StartupTask.Delete(Constants.App.Legacy.Title))
                {
                    StartupTask.Set(true);

                    Logger.Information("Migration version update: Startup task renamed to RamSweep.");
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
            }
        }

        /// <summary>
        /// Deletes the Start Menu shortcut created with the old name. The app creates the new one at startup when the setting is on.
        /// </summary>
        private static void RemoveLegacyStartMenuShortcut()
        {
            try
            {
                var shortcutPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), Constants.App.Legacy.Shortcut);

                if (File.Exists(shortcutPath) && Helper.DeleteFile(shortcutPath))
                    Logger.Information("Migration version update: Removed the Windows Memory Cleaner Start Menu shortcut.");
            }
            catch (Exception e)
            {
                Logger.Error(e);
            }
        }

        /// <summary>
        /// Replaces the service installed with the old name by one with the new name.
        /// Runs only from the interactive app: the service process must not delete itself.
        /// </summary>
        private static void MigrateServiceToNewName()
        {
            try
            {
                if (!Environment.UserInteractive)
                    return;

                using (var legacyService = new System.ServiceProcess.ServiceController(Constants.App.Legacy.Name))
                {
                    try
                    {
                        // Reading Status throws InvalidOperationException when the service does not exist
                        if (legacyService.Status != System.ServiceProcess.ServiceControllerStatus.Stopped)
                        {
                            legacyService.Stop();
                            legacyService.WaitForStatus(System.ServiceProcess.ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(30));
                        }
                    }
                    catch (InvalidOperationException)
                    {
                        return;
                    }
                }

                if (RunScDelete(Constants.App.Legacy.Name) != 0)
                    throw new InvalidOperationException(string.Format(System.Globalization.CultureInfo.InvariantCulture, "The service {0} could not be deleted.", Constants.App.Legacy.Name));

                WinServiceInstaller.Install();

                Logger.Information("Migration version update: Service renamed to RamSweep.");
            }
            catch (Exception e)
            {
                Logger.Error(e);
            }
        }

        private static int RunScDelete(string serviceName)
        {
            var startInfo = new System.Diagnostics.ProcessStartInfo(Helper.GetSystemExecutablePath("sc.exe"))
            {
                Arguments = string.Format(System.Globalization.CultureInfo.InvariantCulture, @"delete ""{0}""", serviceName),
                CreateNoWindow = true,
                UseShellExecute = false,
                WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden
            };

            using var process = System.Diagnostics.Process.Start(startInfo);
            process.WaitForExit();

            return process.ExitCode;
        }

        #endregion
    }
}
