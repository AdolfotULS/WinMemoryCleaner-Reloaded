#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Input;

#pragma warning disable CS1591 // Missing XML comment for publicly visible type or member

namespace RamSweep
{
    public static class Settings
    {
        private static readonly CultureInfo _culture = new CultureInfo(Constants.Windows.Locale.Name.English);
        private static readonly object _processExclusionListLock = new object();
        private static SortedSet<string> _processExclusionList = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        private static readonly object _processStartListLock = new object();
        private static SortedSet<string> _processStartList = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        private static ISettingsStore _store = new RegistrySettingsStore();

        #region Constructors

        static Settings()
        {
            // 3.0.29+: move the settings from the Windows Memory Cleaner key before reading them
            try
            {
                Migrator.MigrateRegistryKey(_store);
            }
            catch
            {
                // ignored: the settings stay in the old key and the migration runs again at the next start
            }

            // Only write the defaults on the first run (no settings key yet).
            // Saving unconditionally would overwrite every stored value with a default whenever one of them failed to load.
            if (!Load(true))
                Save();
        }

        #endregion

        #region Properties

        /// <summary>
        /// Default for <see cref="AutoOptimizationIdleMinutes" />.
        /// </summary>
        public const int DefaultAutoOptimizationIdleMinutes = 5;

        /// <summary>
        /// Maximum for <see cref="AutoOptimizationIdleMinutes" />.
        /// </summary>
        public const int MaxAutoOptimizationIdleMinutes = 60;

        /// <summary>
        /// Default for <see cref="AwayMaintenanceMinutes" />.
        /// </summary>
        public const int DefaultAwayMaintenanceMinutes = 10;

        /// <summary>
        /// Minimum for <see cref="AwayMaintenanceMinutes" />.
        /// </summary>
        public const int MinAwayMaintenanceMinutes = 1;

        /// <summary>
        /// Maximum for <see cref="AwayMaintenanceMinutes" />.
        /// </summary>
        public const int MaxAwayMaintenanceMinutes = 60;

        public static bool AlwaysOnTop { get; set; }

        /// <summary>
        /// Gets or sets how long (minutes) a process must have been near-idle before an automatic optimization trims it (0 = off).
        /// </summary>
        public static int AutoOptimizationIdleMinutes { get; set; }

        public static int AutoOptimizationInterval { get; set; }

        public static int AutoOptimizationMemoryUsage { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether automatic optimizations skip the areas that can freeze the machine
        /// (modified page list, registry cache, combined page list) and purge only the low-priority standby list (see <see cref="OptimizationPolicy.GetMemoryAreas(Enums.Memory.Optimization.Reason, Enums.Memory.Areas, Memory)" />).
        /// </summary>
        public static bool AutoOptimizationSafeMode { get; set; }

        public static bool AutoUpdate { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether the app runs a light maintenance pass while the user is away (<see cref="AwayMaintenancePolicy" />).
        /// </summary>
        public static bool AwayMaintenance { get; set; }

        /// <summary>
        /// Gets or sets how long (minutes) without keyboard or mouse input counts as away.
        /// </summary>
        public static int AwayMaintenanceMinutes { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether busy background apps are put in efficiency mode while the user is active (<see cref="BackgroundEfficiency" />).
        /// </summary>
        public static bool BackgroundEfficiencyMode { get; set; }

        public static bool CloseAfterOptimization { get; set; }

        public static bool CloseToTheNotificationArea { get; set; }

        public static bool CompactMode { get; set; }

        public static bool CreateStartMenuShortcut { get; set; }

        public static double FontSize { get; set; }

        /// <summary>
        /// Whether the font size follows the Windows text size (Settings > Accessibility > Text size) instead of <see cref="FontSize" />.
        /// </summary>
        public static bool FontSizeFollowsWindows { get; set; }

        public static string Language { get; set; }

        public static Enums.Memory.Areas MemoryAreas { get; set; }

        public static Key OptimizationKey { get; set; }

        public static ModifierKeys OptimizationModifiers { get; set; }

        /// <summary>
        /// Gets a snapshot copy of the process exclusion list (safe to enumerate from any thread).
        /// Use <see cref="AddToProcessExclusionList" /> and <see cref="RemoveFromProcessExclusionList" /> to change it.
        /// </summary>
        public static SortedSet<string> ProcessExclusionList
        {
            get
            {
                lock (_processExclusionListLock)
                {
                    return new SortedSet<string>(_processExclusionList, StringComparer.OrdinalIgnoreCase);
                }
            }
        }

        /// <summary>
        /// Gets a snapshot copy of the processes that start an automatic optimization when they start (safe to enumerate from any thread).
        /// Use <see cref="AddToProcessStartList" /> and <see cref="RemoveFromProcessStartList" /> to change it.
        /// </summary>
        public static SortedSet<string> ProcessStartList
        {
            get
            {
                lock (_processStartListLock)
                {
                    return new SortedSet<string>(_processStartList, StringComparer.OrdinalIgnoreCase);
                }
            }
        }

        public static Enums.Priority RunOnPriority { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether automatic optimizations leave the working set of the app in use (foreground window) untouched.
        /// </summary>
        public static bool ExcludeForegroundApp { get; set; }

        /// <summary>
        /// Gets or sets the preset the user chose (its id); empty when none was chosen. Changes made by hand after choosing it last
        /// until RamSweep starts again, which applies the preset again (<see cref="PresetEdited" />).
        /// </summary>
        public static string Preset { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets a value indicating whether the optimization settings were changed by hand after choosing <see cref="Preset" />.
        /// </summary>
        public static bool PresetEdited { get; set; }

        public static bool RunOnStartup { get; set; }

        /// <summary>
        /// Gets or sets the index of the main window tab that was open last.
        /// </summary>
        public static int SelectedTab { get; set; }

        public static bool ShowOptimizationNotifications { get; set; }

        public static bool ShowVirtualMemory { get; set; }

        public static bool SkipAutoOptimizationOnFullScreen { get; set; }

        public static int StandbyListThreshold { get; set; } // GB (0 = always)

        public static bool StartMinimized { get; set; }

        public static Enums.ThemeMode ThemeMode { get; set; }

        public static Brush TrayIconBackgroundColor { get; set; }

        public static Brush TrayIconDangerColor { get; set; }

        public static byte TrayIconDangerLevel { get; set; }

        public static bool TrayIconOptimizeOnMiddleMouseClick { get; set; }

        public static Brush TrayIconOptimizingColor { get; set; }

        public static bool TrayIconShowMemoryUsage { get; set; }

        public static Brush TrayIconTextColor { get; set; }

        public static bool TrayIconUseTransparentBackground { get; set; }

        public static Brush TrayIconWarningColor { get; set; }

        public static byte TrayIconWarningLevel { get; set; }

        public static bool UseHotkey { get; set; }

        /// <summary>
        /// Gets or sets the left position of the main window when it was last hidden or closed. <see cref="double.NaN"/> opens it centered.
        /// </summary>
        public static double WindowLeft { get; set; }

        /// <summary>
        /// Gets or sets the top position of the main window when it was last hidden or closed. <see cref="double.NaN"/> opens it centered.
        /// </summary>
        public static double WindowTop { get; set; }

        /// <summary>
        /// Gets or sets where the settings are stored. Defaults to the HKEY_LOCAL_MACHINE registry.
        /// </summary>
        internal static ISettingsStore Store
        {
            get { return _store; }
            set
            {
                if (value == null)
                    throw new ArgumentNullException("value");

                _store = value;
            }
        }

        #endregion

        #region Methods

        /// <summary>
        /// Adds a process to the exclusion list (normalized). Thread-safe.
        /// </summary>
        /// <returns><c>true</c> if the process was added; otherwise, <c>false</c>.</returns>
        public static bool AddToProcessExclusionList(string process)
        {
            var name = NormalizeProcessName(process);

            if (name is not { Length: > 0 })
                return false;

            lock (_processExclusionListLock)
            {
                return _processExclusionList.Add(name);
            }
        }

        /// <summary>
        /// Adds a process to the list of processes that start an automatic optimization (normalized). Thread-safe.
        /// </summary>
        /// <returns><c>true</c> if the process was added; otherwise, <c>false</c>.</returns>
        public static bool AddToProcessStartList(string process)
        {
            var name = NormalizeProcessName(process);

            if (name is not { Length: > 0 })
                return false;

            lock (_processStartListLock)
            {
                return _processStartList.Add(name);
            }
        }

        /// <summary>
        /// Loads the settings from the registry (cheap; the service calls it on every check to pick up changes made by the app)
        /// </summary>
        public static void Load()
        {
            Load(true);
        }

        /// <summary>
        /// Normalizes a process name for the exclusion list: trims it, strips a trailing ".exe" and lowercases it (invariant).
        /// Inner spaces are kept (e.g. "Code - Insiders").
        /// </summary>
        [System.Diagnostics.CodeAnalysis.SuppressMessage("Globalization", "CA1308:Normalize strings to uppercase", Justification = "Process names are stored lowercase (existing registry format)")]
        public static string? NormalizeProcessName(string? process)
        {
            if (process is null || string.IsNullOrWhiteSpace(process))
                return null;

            var name = process.Trim();

            if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                name = name.Substring(0, name.Length - 4).TrimEnd();

            return name.ToLowerInvariant();
        }

        /// <summary>
        /// Removes a process from the list of processes that start an automatic optimization. Thread-safe.
        /// </summary>
        /// <returns><c>true</c> if the process was removed; otherwise, <c>false</c>.</returns>
        public static bool RemoveFromProcessStartList(string process)
        {
            var name = NormalizeProcessName(process);

            if (name is not { Length: > 0 })
                return false;

            lock (_processStartListLock)
            {
                return _processStartList.Remove(name);
            }
        }

        /// <summary>
        /// Removes a process from the exclusion list. Thread-safe.
        /// </summary>
        /// <returns><c>true</c> if the process was removed; otherwise, <c>false</c>.</returns>
        public static bool RemoveFromProcessExclusionList(string process)
        {
            var name = NormalizeProcessName(process);

            if (name is not { Length: > 0 })
                return false;

            lock (_processExclusionListLock)
            {
                return _processExclusionList.Remove(name);
            }
        }

        /// <summary>
        /// Replaces the process exclusion list (normalized). Thread-safe.
        /// </summary>
        /// <param name="processes">The process names.</param>
        public static void ReplaceProcessExclusionList(IEnumerable<string> processes)
        {
            var list = ToProcessSet(processes);

            lock (_processExclusionListLock)
            {
                _processExclusionList = list;
            }
        }

        /// <summary>
        /// Replaces the list of processes that start an automatic optimization (normalized). Thread-safe.
        /// </summary>
        /// <param name="processes">The process names.</param>
        public static void ReplaceProcessStartList(IEnumerable<string> processes)
        {
            var list = ToProcessSet(processes);

            lock (_processStartListLock)
            {
                _processStartList = list;
            }
        }

        private static SortedSet<string> ToProcessSet(IEnumerable<string> processes)
        {
            var list = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);

            if (processes == null)
                return list;

            foreach (var process in processes)
            {
                var name = NormalizeProcessName(process);

                if (name is { Length: > 0 })
                    list.Add(name);
            }

            return list;
        }

        private static T Read<T>(ISettingsKey key, string name, T defaultValue, Func<object, T> convert)
        {
            try
            {
                var value = key.GetValue(name);

                if (value == null)
                    return defaultValue;

                return convert(value);
            }
            catch (Exception e)
            {
                // A bad value only resets itself, not every other setting
                Logger.Warning(string.Format(CultureInfo.InvariantCulture, "Invalid setting value for {0}, using the default ({1}): {2}", name, defaultValue, e.Message));
                return defaultValue;
            }
        }

        private static bool ReadBool(ISettingsKey key, string name, bool defaultValue)
        {
            return Read(key, name, defaultValue, value => Convert.ToBoolean(value, _culture));
        }

        private static Brush ReadBrush(ISettingsKey key, string name, Brush defaultValue)
        {
            return Read(key, name, defaultValue, value => Convert.ToString(value, _culture).ToBrush(defaultValue));
        }

        private static byte ReadByte(ISettingsKey key, string name, byte defaultValue)
        {
            return Read(key, name, defaultValue, value => Convert.ToByte(value, _culture));
        }

        private static double ReadDouble(ISettingsKey key, string name, double defaultValue)
        {
            return Read(key, name, defaultValue, value => Convert.ToDouble(value, _culture));
        }

        private static T ReadEnum<T>(ISettingsKey key, string name, T defaultValue) where T : struct
        {
            return Read(key, name, defaultValue, value =>
            {
                T result;

                if (Enum.TryParse(Convert.ToString(value, _culture), out result) && ((Enum)(object)result).IsValid())
                    return result;

                throw new FormatException(string.Format(CultureInfo.InvariantCulture, "'{0}' is not a valid {1}", value, typeof(T).Name));
            });
        }

        /// <summary>
        /// Reads a process list key (one value per process name). A list that cannot be read stays empty and logs a warning.
        /// </summary>
        /// <param name="path">The registry key path.</param>
        /// <param name="processes">The list to fill.</param>
        private static void ReadProcessList(string path, SortedSet<string> processes)
        {
            try
            {
                using var key = Store.OpenKey(path);
                if (key == null)
                    return;

                foreach (var name in key.GetValueNames())
                {
                    var process = NormalizeProcessName(name);

                    if (process is { Length: > 0 })
                        processes.Add(process);
                }
            }
            catch (Exception e)
            {
                Logger.Warning("Failed to load the process list " + path + ": " + e.Message);
            }
        }

        /// <summary>
        /// Saves a process list key (one value per process name); an empty list deletes the key.
        /// </summary>
        /// <param name="path">The registry key path.</param>
        /// <param name="processes">The process names.</param>
        private static void SaveProcessList(string path, IEnumerable<string> processes)
        {
            var names = processes.Select(NormalizeProcessName).OfType<string>().Where(process => process.Length > 0).ToList();

            if (!names.Any())
            {
                Store.DeleteKey(path);
                return;
            }

            using var key = Store.CreateKey(path);
            if (key == null)
                return;

            foreach (var name in key.GetValueNames().Where(name => !names.Contains(NormalizeProcessName(name), StringComparer.OrdinalIgnoreCase)))
                key.DeleteValue(name);

            foreach (var process in names)
                key.SetValue(process, string.Empty);
        }

        private static int ReadInt(ISettingsKey key, string name, int defaultValue)
        {
            return Read(key, name, defaultValue, value => Convert.ToInt32(value, _culture));
        }

        private static string ReadString(ISettingsKey key, string name, string defaultValue)
        {
            return Read(key, name, defaultValue, value => Convert.ToString(value, CultureInfo.InvariantCulture));
        }

        /// <summary>
        /// Loads the default values and, optionally, the user values
        /// </summary>
        /// <returns><c>true</c> if the settings key exists in the registry (not the first run); otherwise, <c>false</c>.</returns>
        [MemberNotNull(nameof(Language))]
        [MemberNotNull(nameof(TrayIconBackgroundColor))]
        [MemberNotNull(nameof(TrayIconDangerColor))]
        [MemberNotNull(nameof(TrayIconOptimizingColor))]
        [MemberNotNull(nameof(TrayIconTextColor))]
        [MemberNotNull(nameof(TrayIconWarningColor))]
        private static bool Load(bool loadUserValues)
        {
            var isFirstRun = false;

            // Default values
            AlwaysOnTop = false;
            AutoOptimizationIdleMinutes = DefaultAutoOptimizationIdleMinutes;
            AutoOptimizationInterval = 0;
            AutoOptimizationMemoryUsage = 0;
            AutoOptimizationSafeMode = true;
            AutoUpdate = true;
            AwayMaintenance = false;
            AwayMaintenanceMinutes = DefaultAwayMaintenanceMinutes;
            BackgroundEfficiencyMode = false;
            CloseAfterOptimization = false;
            CloseToTheNotificationArea = false;
            CompactMode = false;
            CreateStartMenuShortcut = true;
            ExcludeForegroundApp = true;
            FontSize = 14;
            FontSizeFollowsWindows = true;
            Language = Constants.Windows.Locale.Name.English;
            MemoryAreas = Enums.Memory.Areas.CombinedPageList | Enums.Memory.Areas.ModifiedFileCache | Enums.Memory.Areas.ModifiedPageList | Enums.Memory.Areas.RegistryCache | Enums.Memory.Areas.StandbyList | Enums.Memory.Areas.SystemFileCache | Enums.Memory.Areas.WorkingSet;
            OptimizationKey = Key.M;
            OptimizationModifiers = ModifierKeys.Control | ModifierKeys.Alt; // Ctrl+Shift+M clashes with Teams and VS Code

            var processExclusionList = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            var processStartList = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);

            RunOnPriority = Enums.Priority.Low;
            Preset = string.Empty;
            PresetEdited = false;
            RunOnStartup = false;
            SelectedTab = 0;
            ShowOptimizationNotifications = true;
            ShowVirtualMemory = false;
            SkipAutoOptimizationOnFullScreen = true;
            StandbyListThreshold = 0;
            StartMinimized = false;
            ThemeMode = Enums.ThemeMode.System;
            TrayIconBackgroundColor = Brushes.DarkGreen;
            TrayIconDangerColor = Brushes.DarkRed;
            TrayIconDangerLevel = 90;
            TrayIconOptimizeOnMiddleMouseClick = false;
            TrayIconOptimizingColor = Brushes.DimGray;
            TrayIconShowMemoryUsage = false;
            TrayIconTextColor = Brushes.White;
            TrayIconUseTransparentBackground = false;
            TrayIconWarningColor = Brushes.DarkGoldenrod;
            TrayIconWarningLevel = 80;
            UseHotkey = false;
            WindowLeft = double.NaN;
            WindowTop = double.NaN;

            // User values
            try
            {
                if (!loadUserValues)
                    return true;

                ReadProcessList(Constants.App.Registry.Key.ProcessExclusionList, processExclusionList);
                ReadProcessList(Constants.App.Registry.Key.ProcessStartList, processStartList);

                // Settings
                using var key = Store.OpenKey(Constants.App.Registry.Key.Settings);
                if (key != null)
                {
                    // Each value is read on its own: an invalid value keeps its default and logs a warning
                    AlwaysOnTop = ReadBool(key, Helper.NameOf(() => AlwaysOnTop), AlwaysOnTop);
                    // Missing in settings saved by 3.0.35 and earlier: the safe defaults apply (safe mode on, 5 idle minutes)
                    AutoOptimizationIdleMinutes = Math.Max(0, Math.Min(MaxAutoOptimizationIdleMinutes, ReadInt(key, Helper.NameOf(() => AutoOptimizationIdleMinutes), AutoOptimizationIdleMinutes)));
                    AutoOptimizationInterval = ReadInt(key, Helper.NameOf(() => AutoOptimizationInterval), AutoOptimizationInterval);
                    AutoOptimizationMemoryUsage = ReadInt(key, Helper.NameOf(() => AutoOptimizationMemoryUsage), AutoOptimizationMemoryUsage);
                    AutoOptimizationSafeMode = ReadBool(key, Helper.NameOf(() => AutoOptimizationSafeMode), AutoOptimizationSafeMode);
                    AutoUpdate = ReadBool(key, Helper.NameOf(() => AutoUpdate), AutoUpdate);
                    AwayMaintenance = ReadBool(key, Helper.NameOf(() => AwayMaintenance), AwayMaintenance);
                    AwayMaintenanceMinutes = Math.Max(MinAwayMaintenanceMinutes, Math.Min(MaxAwayMaintenanceMinutes, ReadInt(key, Helper.NameOf(() => AwayMaintenanceMinutes), AwayMaintenanceMinutes)));
                    BackgroundEfficiencyMode = ReadBool(key, Helper.NameOf(() => BackgroundEfficiencyMode), BackgroundEfficiencyMode);
                    CloseAfterOptimization = ReadBool(key, Helper.NameOf(() => CloseAfterOptimization), CloseAfterOptimization);
                    CloseToTheNotificationArea = ReadBool(key, Helper.NameOf(() => CloseToTheNotificationArea), CloseToTheNotificationArea);
                    CompactMode = ReadBool(key, Helper.NameOf(() => CompactMode), CompactMode);
                    CreateStartMenuShortcut = ReadBool(key, Helper.NameOf(() => CreateStartMenuShortcut), CreateStartMenuShortcut);
                    ExcludeForegroundApp = ReadBool(key, Helper.NameOf(() => ExcludeForegroundApp), ExcludeForegroundApp);
                    FontSize = ReadDouble(key, Helper.NameOf(() => FontSize), FontSize);
                    FontSizeFollowsWindows = ReadBool(key, Helper.NameOf(() => FontSizeFollowsWindows), FontSizeFollowsWindows);
                    Language = ReadString(key, Helper.NameOf(() => Language), Language);

                    var memoryAreas = ReadEnum(key, Helper.NameOf(() => MemoryAreas), MemoryAreas);

                    if ((memoryAreas & Enums.Memory.Areas.StandbyList) != 0 && (memoryAreas & Enums.Memory.Areas.StandbyListLowPriority) != 0)
                        memoryAreas &= ~Enums.Memory.Areas.StandbyListLowPriority;

                    MemoryAreas = memoryAreas;
                    OptimizationKey = ReadEnum(key, Helper.NameOf(() => OptimizationKey), OptimizationKey);
                    OptimizationModifiers = ReadEnum(key, Helper.NameOf(() => OptimizationModifiers), OptimizationModifiers);
                    RunOnPriority = ReadEnum(key, Helper.NameOf(() => RunOnPriority), RunOnPriority);
                    Preset = ReadString(key, Helper.NameOf(() => Preset), Preset);
                    PresetEdited = ReadBool(key, Helper.NameOf(() => PresetEdited), PresetEdited);
                    RunOnStartup = ReadBool(key, Helper.NameOf(() => RunOnStartup), RunOnStartup);
                    SelectedTab = ReadInt(key, Helper.NameOf(() => SelectedTab), SelectedTab);
                    ShowOptimizationNotifications = ReadBool(key, Helper.NameOf(() => ShowOptimizationNotifications), ShowOptimizationNotifications);
                    ShowVirtualMemory = ReadBool(key, Helper.NameOf(() => ShowVirtualMemory), ShowVirtualMemory);
                    SkipAutoOptimizationOnFullScreen = ReadBool(key, Helper.NameOf(() => SkipAutoOptimizationOnFullScreen), SkipAutoOptimizationOnFullScreen);
                    StandbyListThreshold = Math.Max(0, ReadInt(key, Helper.NameOf(() => StandbyListThreshold), StandbyListThreshold));
                    StartMinimized = ReadBool(key, Helper.NameOf(() => StartMinimized), StartMinimized);
                    ThemeMode = ReadEnum(key, Helper.NameOf(() => ThemeMode), ThemeMode);
                    TrayIconBackgroundColor = ReadBrush(key, Helper.NameOf(() => TrayIconBackgroundColor), TrayIconBackgroundColor);
                    TrayIconDangerColor = ReadBrush(key, Helper.NameOf(() => TrayIconDangerColor), TrayIconDangerColor);
                    TrayIconDangerLevel = ReadByte(key, Helper.NameOf(() => TrayIconDangerLevel), TrayIconDangerLevel);
                    TrayIconOptimizeOnMiddleMouseClick = ReadBool(key, Helper.NameOf(() => TrayIconOptimizeOnMiddleMouseClick), TrayIconOptimizeOnMiddleMouseClick);
                    TrayIconOptimizingColor = ReadBrush(key, Helper.NameOf(() => TrayIconOptimizingColor), TrayIconOptimizingColor);
                    TrayIconShowMemoryUsage = ReadBool(key, Helper.NameOf(() => TrayIconShowMemoryUsage), TrayIconShowMemoryUsage);
                    TrayIconTextColor = ReadBrush(key, Helper.NameOf(() => TrayIconTextColor), TrayIconTextColor);
                    TrayIconUseTransparentBackground = ReadBool(key, Helper.NameOf(() => TrayIconUseTransparentBackground), TrayIconUseTransparentBackground);
                    TrayIconWarningColor = ReadBrush(key, Helper.NameOf(() => TrayIconWarningColor), TrayIconWarningColor);
                    TrayIconWarningLevel = ReadByte(key, Helper.NameOf(() => TrayIconWarningLevel), TrayIconWarningLevel);
                    UseHotkey = ReadBool(key, Helper.NameOf(() => UseHotkey), UseHotkey);
                    WindowLeft = ReadDouble(key, Helper.NameOf(() => WindowLeft), WindowLeft);
                    WindowTop = ReadDouble(key, Helper.NameOf(() => WindowTop), WindowTop);
                }
                else
                {
                    isFirstRun = true;

                    // First run: the Windows display language, then the regional format
                    var windowsLanguage = Localizer.GetWindowsLanguageName(Localizer.Languages.Select(language => language.Name), CultureInfo.CurrentUICulture, CultureInfo.CurrentCulture);

                    if (windowsLanguage != null)
                    {
                        Localizer.Language = new Language(new CultureInfo(windowsLanguage));
                        Language = windowsLanguage;
                    }
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
            }
            finally
            {
                lock (_processExclusionListLock)
                {
                    _processExclusionList = processExclusionList;
                }

                lock (_processStartListLock)
                {
                    _processStartList = processStartList;
                }
            }

            return !isFirstRun;
        }

        public static void Reset(bool keepLanguage = false)
        {
            var language = Language;

            Load(false);

            if (keepLanguage)
                Language = language;

            Save();
        }

        public static void Save()
        {
            try
            {
                SaveProcessList(Constants.App.Registry.Key.ProcessExclusionList, ProcessExclusionList);
                SaveProcessList(Constants.App.Registry.Key.ProcessStartList, ProcessStartList);

                // Settings
                using var key = Store.CreateKey(Constants.App.Registry.Key.Settings);
                if (key != null)
                {
                    key.SetValue(Helper.NameOf(() => AlwaysOnTop), AlwaysOnTop ? 1 : 0);
                    key.SetValue(Helper.NameOf(() => AutoOptimizationIdleMinutes), AutoOptimizationIdleMinutes);
                    key.SetValue(Helper.NameOf(() => AutoOptimizationInterval), AutoOptimizationInterval);
                    key.SetValue(Helper.NameOf(() => AutoOptimizationMemoryUsage), AutoOptimizationMemoryUsage);
                    key.SetValue(Helper.NameOf(() => AutoOptimizationSafeMode), AutoOptimizationSafeMode ? 1 : 0);
                    key.SetValue(Helper.NameOf(() => AutoUpdate), AutoUpdate ? 1 : 0);
                    key.SetValue(Helper.NameOf(() => AwayMaintenance), AwayMaintenance ? 1 : 0);
                    key.SetValue(Helper.NameOf(() => AwayMaintenanceMinutes), AwayMaintenanceMinutes);
                    key.SetValue(Helper.NameOf(() => BackgroundEfficiencyMode), BackgroundEfficiencyMode ? 1 : 0);
                    key.SetValue(Helper.NameOf(() => CloseAfterOptimization), CloseAfterOptimization ? 1 : 0);
                    key.SetValue(Helper.NameOf(() => CloseToTheNotificationArea), CloseToTheNotificationArea ? 1 : 0);
                    key.SetValue(Helper.NameOf(() => CompactMode), CompactMode ? 1 : 0);
                    key.SetValue(Helper.NameOf(() => CreateStartMenuShortcut), CreateStartMenuShortcut ? 1 : 0);
                    key.SetValue(Helper.NameOf(() => ExcludeForegroundApp), ExcludeForegroundApp ? 1 : 0);
                    key.SetValue(Helper.NameOf(() => FontSize), FontSize.ToString(CultureInfo.InvariantCulture));
                    key.SetValue(Helper.NameOf(() => FontSizeFollowsWindows), FontSizeFollowsWindows ? 1 : 0);
                    key.SetValue(Helper.NameOf(() => Language), Language);
                    key.SetValue(Helper.NameOf(() => MemoryAreas), (int)MemoryAreas);
                    key.SetValue(Helper.NameOf(() => OptimizationKey), (int)OptimizationKey);
                    key.SetValue(Helper.NameOf(() => OptimizationModifiers), (int)OptimizationModifiers);
                    key.SetValue(Helper.NameOf(() => RunOnPriority), (int)RunOnPriority);
                    key.SetValue(Helper.NameOf(() => Preset), Preset);
                    key.SetValue(Helper.NameOf(() => PresetEdited), PresetEdited ? 1 : 0);
                    key.SetValue(Helper.NameOf(() => RunOnStartup), RunOnStartup ? 1 : 0);
                    key.SetValue(Helper.NameOf(() => SelectedTab), SelectedTab);
                    key.SetValue(Helper.NameOf(() => ShowOptimizationNotifications), ShowOptimizationNotifications ? 1 : 0);
                    key.SetValue(Helper.NameOf(() => ShowVirtualMemory), ShowVirtualMemory ? 1 : 0);
                    key.SetValue(Helper.NameOf(() => SkipAutoOptimizationOnFullScreen), SkipAutoOptimizationOnFullScreen ? 1 : 0);
                    key.SetValue(Helper.NameOf(() => StandbyListThreshold), StandbyListThreshold);
                    key.SetValue(Helper.NameOf(() => StartMinimized), StartMinimized ? 1 : 0);
                    key.SetValue(Helper.NameOf(() => ThemeMode), (int)ThemeMode);
                    key.SetValue(Helper.NameOf(() => TrayIconBackgroundColor), TrayIconBackgroundColor.GetHex(true));
                    key.SetValue(Helper.NameOf(() => TrayIconDangerColor), TrayIconDangerColor.GetHex(true));
                    key.SetValue(Helper.NameOf(() => TrayIconDangerLevel), TrayIconDangerLevel);
                    key.SetValue(Helper.NameOf(() => TrayIconOptimizeOnMiddleMouseClick), TrayIconOptimizeOnMiddleMouseClick ? 1 : 0);
                    key.SetValue(Helper.NameOf(() => TrayIconOptimizingColor), TrayIconOptimizingColor.GetHex(true));
                    key.SetValue(Helper.NameOf(() => TrayIconShowMemoryUsage), TrayIconShowMemoryUsage ? 1 : 0);
                    key.SetValue(Helper.NameOf(() => TrayIconTextColor), TrayIconTextColor.GetHex(true));
                    key.SetValue(Helper.NameOf(() => TrayIconUseTransparentBackground), TrayIconUseTransparentBackground ? 1 : 0);
                    key.SetValue(Helper.NameOf(() => TrayIconWarningColor), TrayIconWarningColor.GetHex(true));
                    key.SetValue(Helper.NameOf(() => TrayIconWarningLevel), TrayIconWarningLevel);
                    key.SetValue(Helper.NameOf(() => UseHotkey), UseHotkey ? 1 : 0);
                    key.SetValue(Helper.NameOf(() => WindowLeft), WindowLeft.ToString(CultureInfo.InvariantCulture));
                    key.SetValue(Helper.NameOf(() => WindowTop), WindowTop.ToString(CultureInfo.InvariantCulture));
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
            }
        }

        /// <summary>
        /// Saves only the values the Windows service needs on install, so the user's other settings are not rewritten
        /// </summary>
        public static void SaveServiceSettings()
        {
            try
            {
                using var key = Store.CreateKey(Constants.App.Registry.Key.Settings);
                if (key != null)
                {
                    key.SetValue(Helper.NameOf(() => AutoOptimizationInterval), AutoOptimizationInterval);
                    key.SetValue(Helper.NameOf(() => AutoOptimizationMemoryUsage), AutoOptimizationMemoryUsage);
                    key.SetValue(Helper.NameOf(() => RunOnStartup), RunOnStartup ? 1 : 0);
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

#pragma warning restore CS1591 // Missing XML comment for publicly visible type or member