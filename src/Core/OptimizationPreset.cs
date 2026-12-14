using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

namespace WinMemoryCleaner
{
    /// <summary>
    /// A named snapshot of the optimization policy: memory areas, automatic optimization interval and memory usage threshold,
    /// standby list threshold, the fullscreen and app-in-use rules and the process lists. UI preferences (theme, font, tray icon,
    /// hotkey, language, startup) are not part of a preset.
    /// </summary>
    /// <remarks>
    /// The built-in presets leave the process lists alone (<see cref="ProcessExclusionList" /> and <see cref="ProcessStartList" /> are
    /// <c>null</c>), so switching between them never drops the processes the user excluded. User presets capture both lists.
    /// </remarks>
    public sealed class OptimizationPreset
    {
        /// <summary>
        /// The id of the built-in aggressive preset.
        /// </summary>
        public const string AggressiveName = "Aggressive";

        /// <summary>
        /// The id of the built-in balanced preset (the default settings).
        /// </summary>
        public const string BalancedName = "Balanced";

        /// <summary>
        /// The id of the built-in light preset.
        /// </summary>
        public const string LightName = "Light";

        /// <summary>
        /// The longest name a user preset can have.
        /// </summary>
        public const int MaxNameLength = 50;

        /// <summary>
        /// The areas of the default settings: every area except the low priority standby list (the full standby list is already selected).
        /// </summary>
        private const Enums.Memory.Areas DefaultAreas =
            Enums.Memory.Areas.CombinedPageList | Enums.Memory.Areas.ModifiedFileCache | Enums.Memory.Areas.ModifiedPageList |
            Enums.Memory.Areas.RegistryCache | Enums.Memory.Areas.StandbyList | Enums.Memory.Areas.SystemFileCache | Enums.Memory.Areas.WorkingSet;

        /// <summary>
        /// Light: only the areas that are cheap to rebuild (combined, modified and low priority standby pages, registry cache).
        /// It skips the working sets, the system file cache and the full standby list, which make apps page fault and read their
        /// files again when they are used. It runs only when free memory is really low (below 10%) and the standby list is larger
        /// than 4 GB, and it leaves the app in use alone.
        /// </summary>
        private static readonly OptimizationPreset Light = new OptimizationPreset(
            LightName,
            true,
            Enums.Memory.Areas.CombinedPageList | Enums.Memory.Areas.ModifiedPageList | Enums.Memory.Areas.RegistryCache | Enums.Memory.Areas.StandbyListLowPriority,
            0,
            10,
            4,
            true,
            true,
            null,
            null);

        /// <summary>
        /// Balanced: the default settings. Every area, and no automatic optimization until the user turns it on.
        /// </summary>
        private static readonly OptimizationPreset Balanced = new OptimizationPreset(BalancedName, true, DefaultAreas, 0, 0, 0, false, true, null, null);

        /// <summary>
        /// Aggressive: every area, every hour and whenever free memory drops below 20%, with no standby list threshold and the app in
        /// use included. It still waits while a fullscreen app or game runs, because an optimization there causes stutter.
        /// </summary>
        private static readonly OptimizationPreset Aggressive = new OptimizationPreset(AggressiveName, true, DefaultAreas, 1, 20, 0, false, true, null, null);

        private static readonly ReadOnlyCollection<OptimizationPreset> _builtIn = new ReadOnlyCollection<OptimizationPreset>(new[] { Light, Balanced, Aggressive });

        /// <summary>
        /// Initializes a new instance of the <see cref="OptimizationPreset" /> class.
        /// </summary>
        /// <param name="name">The name (the id for a built-in preset).</param>
        /// <param name="isBuiltIn">Whether the preset is built in (read-only).</param>
        /// <param name="memoryAreas">The memory areas.</param>
        /// <param name="autoOptimizationInterval">The automatic optimization interval in hours (0 = off).</param>
        /// <param name="autoOptimizationMemoryUsage">The free memory percentage that starts an automatic optimization (0 = off).</param>
        /// <param name="standbyListThreshold">The standby list threshold in GB (0 = always).</param>
        /// <param name="excludeForegroundApp">Whether automatic optimizations leave the app in use alone.</param>
        /// <param name="skipAutoOptimizationOnFullScreen">Whether automatic optimizations wait while a fullscreen app runs.</param>
        /// <param name="processExclusionList">The excluded processes; <c>null</c> keeps the current list.</param>
        /// <param name="processStartList">The processes that start an optimization; <c>null</c> keeps the current list.</param>
        internal OptimizationPreset(
            string name,
            bool isBuiltIn,
            Enums.Memory.Areas memoryAreas,
            int autoOptimizationInterval,
            int autoOptimizationMemoryUsage,
            int standbyListThreshold,
            bool excludeForegroundApp,
            bool skipAutoOptimizationOnFullScreen,
            IEnumerable<string> processExclusionList,
            IEnumerable<string> processStartList)
        {
            if (name == null)
                throw new ArgumentNullException("name");

            Name = name;
            IsBuiltIn = isBuiltIn;
            MemoryAreas = NormalizeMemoryAreas(memoryAreas);
            AutoOptimizationInterval = autoOptimizationInterval;
            AutoOptimizationMemoryUsage = autoOptimizationMemoryUsage;
            StandbyListThreshold = Math.Max(0, standbyListThreshold);
            ExcludeForegroundApp = excludeForegroundApp;
            SkipAutoOptimizationOnFullScreen = skipAutoOptimizationOnFullScreen;
            ProcessExclusionList = NormalizeProcessList(processExclusionList);
            ProcessStartList = NormalizeProcessList(processStartList);
        }

        /// <summary>
        /// Gets the automatic optimization interval in hours (0 = off).
        /// </summary>
        public int AutoOptimizationInterval { get; private set; }

        /// <summary>
        /// Gets the free memory percentage that starts an automatic optimization (0 = off).
        /// </summary>
        public int AutoOptimizationMemoryUsage { get; private set; }

        /// <summary>
        /// Gets the built-in presets (Light, Balanced and Aggressive), in that order.
        /// </summary>
        public static ReadOnlyCollection<OptimizationPreset> BuiltIn
        {
            get { return _builtIn; }
        }

        /// <summary>
        /// Gets the description of a built-in preset (localized); <c>null</c> for a user preset.
        /// </summary>
        public string Description
        {
            get
            {
                if (!IsBuiltIn || Localizer.String == null)
                    return null;

                switch (Name)
                {
                    case LightName:
                        return Localizer.String.PresetLightDescription;

                    case AggressiveName:
                        return Localizer.String.PresetAggressiveDescription;

                    default:
                        return Localizer.String.PresetBalancedDescription;
                }
            }
        }

        /// <summary>
        /// Gets the name shown to the user: localized for a built-in preset, as typed for a user preset.
        /// </summary>
        public string DisplayName
        {
            get { return IsBuiltIn ? GetBuiltInDisplayName(Name) ?? Name : Name; }
        }

        /// <summary>
        /// Gets a value indicating whether automatic optimizations leave the app in use alone.
        /// </summary>
        public bool ExcludeForegroundApp { get; private set; }

        /// <summary>
        /// Gets a value indicating whether the preset is built in (read-only).
        /// </summary>
        public bool IsBuiltIn { get; private set; }

        /// <summary>
        /// Gets the memory areas.
        /// </summary>
        public Enums.Memory.Areas MemoryAreas { get; private set; }

        /// <summary>
        /// Gets the name (the id for a built-in preset).
        /// </summary>
        public string Name { get; private set; }

        /// <summary>
        /// Gets the excluded processes (normalized and sorted); <c>null</c> keeps the current list.
        /// </summary>
        public ReadOnlyCollection<string> ProcessExclusionList { get; private set; }

        /// <summary>
        /// Gets the processes that start an automatic optimization (normalized and sorted); <c>null</c> keeps the current list.
        /// </summary>
        public ReadOnlyCollection<string> ProcessStartList { get; private set; }

        /// <summary>
        /// Gets a value indicating whether automatic optimizations wait while a fullscreen app runs.
        /// </summary>
        public bool SkipAutoOptimizationOnFullScreen { get; private set; }

        /// <summary>
        /// Gets the standby list threshold in GB (0 = always).
        /// </summary>
        public int StandbyListThreshold { get; private set; }

        /// <summary>
        /// Sets the optimization policy in <see cref="Settings" /> to the values of this preset. It does not save them.
        /// </summary>
        public void ApplyToSettings()
        {
            Settings.MemoryAreas = MemoryAreas;
            Settings.AutoOptimizationInterval = AutoOptimizationInterval;
            Settings.AutoOptimizationMemoryUsage = AutoOptimizationMemoryUsage;
            Settings.StandbyListThreshold = StandbyListThreshold;
            Settings.ExcludeForegroundApp = ExcludeForegroundApp;
            Settings.SkipAutoOptimizationOnFullScreen = SkipAutoOptimizationOnFullScreen;

            if (ProcessExclusionList != null)
                Settings.ReplaceProcessExclusionList(ProcessExclusionList);

            if (ProcessStartList != null)
                Settings.ReplaceProcessStartList(ProcessStartList);
        }

        /// <summary>
        /// Creates a user preset from the current optimization policy in <see cref="Settings" />.
        /// </summary>
        /// <param name="name">The preset name.</param>
        /// <returns>The preset.</returns>
        public static OptimizationPreset Capture(string name)
        {
            return new OptimizationPreset(
                name,
                false,
                Settings.MemoryAreas,
                Settings.AutoOptimizationInterval,
                Settings.AutoOptimizationMemoryUsage,
                Settings.StandbyListThreshold,
                Settings.ExcludeForegroundApp,
                Settings.SkipAutoOptimizationOnFullScreen,
                Settings.ProcessExclusionList,
                Settings.ProcessStartList);
        }

        /// <summary>
        /// Gets the localized name of a built-in preset.
        /// </summary>
        /// <param name="name">The built-in preset id.</param>
        /// <returns>The localized name; <c>null</c> when the id is not a built-in preset or the texts are not loaded.</returns>
        internal static string GetBuiltInDisplayName(string name)
        {
            if (Localizer.String == null)
                return null;

            switch (name)
            {
                case LightName:
                    return Localizer.String.PresetLight;

                case BalancedName:
                    return Localizer.String.PresetBalanced;

                case AggressiveName:
                    return Localizer.String.PresetAggressive;

                default:
                    return null;
            }
        }

        /// <summary>
        /// Determines whether the current optimization policy in <see cref="Settings" /> has the values of this preset.
        /// </summary>
        /// <param name="supportedAreas">The memory areas this system supports; the others are left out of the comparison, because the app drops them from the settings.</param>
        /// <returns><c>true</c> if every value matches; otherwise, <c>false</c>.</returns>
        public bool MatchesSettings(Enums.Memory.Areas supportedAreas)
        {
            if ((MemoryAreas & supportedAreas) != (Settings.MemoryAreas & supportedAreas) ||
                AutoOptimizationInterval != Settings.AutoOptimizationInterval ||
                AutoOptimizationMemoryUsage != Settings.AutoOptimizationMemoryUsage ||
                StandbyListThreshold != Settings.StandbyListThreshold ||
                ExcludeForegroundApp != Settings.ExcludeForegroundApp ||
                SkipAutoOptimizationOnFullScreen != Settings.SkipAutoOptimizationOnFullScreen)
                return false;

            if (ProcessExclusionList != null && !ProcessExclusionList.SequenceEqual(Settings.ProcessExclusionList, StringComparer.OrdinalIgnoreCase))
                return false;

            if (ProcessStartList != null && !ProcessStartList.SequenceEqual(Settings.ProcessStartList, StringComparer.OrdinalIgnoreCase))
                return false;

            return true;
        }

        /// <summary>
        /// Returns the name shown to the user.
        /// </summary>
        /// <returns>The display name.</returns>
        public override string ToString()
        {
            return DisplayName;
        }

        /// <summary>
        /// Creates a copy of this preset with another name.
        /// </summary>
        /// <param name="name">The new name.</param>
        /// <returns>The copy.</returns>
        public OptimizationPreset WithName(string name)
        {
            return new OptimizationPreset(name, IsBuiltIn, MemoryAreas, AutoOptimizationInterval, AutoOptimizationMemoryUsage, StandbyListThreshold, ExcludeForegroundApp, SkipAutoOptimizationOnFullScreen, ProcessExclusionList, ProcessStartList);
        }

        /// <summary>
        /// Keeps only one of the two standby list areas (the full list wins), as <see cref="Settings" /> does on load.
        /// </summary>
        private static Enums.Memory.Areas NormalizeMemoryAreas(Enums.Memory.Areas areas)
        {
            if ((areas & Enums.Memory.Areas.StandbyList) != 0 && (areas & Enums.Memory.Areas.StandbyListLowPriority) != 0)
                areas &= ~Enums.Memory.Areas.StandbyListLowPriority;

            return areas;
        }

        /// <summary>
        /// Normalizes, deduplicates and sorts a process list, like the lists in <see cref="Settings" />.
        /// </summary>
        private static ReadOnlyCollection<string> NormalizeProcessList(IEnumerable<string> processes)
        {
            if (processes == null)
                return null;

            var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var process in processes)
            {
                var name = Settings.NormalizeProcessName(process);

                if (!string.IsNullOrEmpty(name))
                    names.Add(name);
            }

            return new ReadOnlyCollection<string>(names.ToList());
        }
    }
}
