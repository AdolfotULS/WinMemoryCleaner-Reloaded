using System.Runtime.Serialization;

#pragma warning disable CS1591 // Missing XML comment for publicly visible type or member

namespace RamSweep
{
    /// <summary>
    /// Localization (L10N)
    /// </summary>
    [DataContract]
    public class Localization
    {
        #region Fields

        private string _about, _add, _alwaysOnTop, _autoOptimization, _autoOptimizationInterval, _autoUpdate;
        private string _autoOptimizationIdleMinutes, _autoOptimizationSafeMode, _autoOptimizationSafeModeDescription, _excludeForegroundAppDescription;
        private string _awayMaintenance, _awayMaintenanceDescription, _awayMaintenanceMinutes;
        private string _background, _backgroundEfficiencyMode, _backgroundEfficiencyModeDescription;
        private string _close, _closeAfterOptimization, _closeToTheNotificationArea, _collapse, _combinedPageList, _createStartMenuShortcut;
        private string _dangerLevel;
        private string _error, _errorAdminPrivilegeRequired, _errorCanNotSaveLog, _errorMemoryAreaOptimizationNotSupported, _errorResetCommand, _everyHour, _exit, _expand;
        private string _fontSize, _fontSizeFollowsWindows, _free;
        private string _garbageCollector;
        private string _help, _hotkeyIsInUseByOperatingSystem;
        private string _invalid, _language, _later;
        private string _lowMemory;
        private string _manual, _memoryAreas, _memoryOptimized, _memoryUsage, _minimize, _modifiedFileCache, _modifiedPageList;
        private string _no;
        private string _optimizationHotkey, _optimize, _optimizeOnMiddleMouseClick, _optimizing;
        private string _excludeForegroundApp, _optimizeOnProcessStart, _physicalMemory, _processExclusionList, _processStart;
        private string _reason, _registryCache, _remove, _reset, _resetCommand, _resetConfirmation, _runOnLowPriority, _runOnStartup;
        private string _schedule, _seconds, _settings, _showMemoryUsage, _showOptimizationNotifications, _showVirtualMemory, _skipAutoOptimizationOnFullScreen, _standbyList, _standbyListLowPriority, _standbyListThreshold, _startMinimized, _systemFileCache;
        private string _text, _theme, _themeDark, _themeLight, _themeSystem, _trayIcon;
        private string _updateAvailable, _updateFailed, _updateNow, _updatedToVersion, _updating, _used, _useTransparentBackground;
        private string _virtualMemory;
        private string _warningLevel, _whenFreePhysicalMemoryIsBelow, _workingSet;
        private string _yes;
        private string _combinedPageListDescription, _modifiedFileCacheDescription, _modifiedPageListDescription, _registryCacheDescription, _standbyListDescription, _standbyListLowPriorityDescription, _systemFileCacheDescription, _workingSetDescription;
        private string _automation, _behaviorAndStartup, _colorsAndThresholds, _memory, _memoryAreasSelected, _noAppsConfigured, _noExcludedProcesses, _optimizationHotkeyDescription, _trayBehavior;
        private string _deletePreset, _presetAggressive, _presetAggressiveDescription, _presetBalanced, _presetBalancedDescription, _presetCustom, _presetCustomDescription, _presetLight, _presetLightDescription, _presetName, _presetNameDuplicate, _presetNameInvalid, _presetNameReserved, _presets, _renamePreset, _savePreset;
        private string _defaultColors, _hexColor, _hue, _invalidHexColor, _saturationAndBrightness;

        private string _apps, _appsDescription, _appNothingToTrim, _canFreeAbout, _commitCharge, _disabled, _enabled, _diagnosticsFailed, _diagnosticsSaved, _exportDiagnostics, _filterApps, _freeAppMemory, _kernelPools, _memoryCompression, _noAppsFound, _pageFile, _protectApp, _protectedAppNoFree, _protectedSystemProcess, _running, _stopped, _systemStatus, _warningCommitHigh, _warningCompressionOff, _warningNoPageFile;
        private string _pauseForOneHour, _resumeAutoOptimization, _autoOptimizationPausedUntil, _autoOptimizationResumed, _memoryFreedWithAvailable, _memoryAvailableChange, _memoryUnchanged;

        #endregion

        #region Properties

        [DataMember]
        public string About
        {
            get { return _about; }
            private set { _about = value.Capitalize(); }
        }

        [DataMember]
        public string Add
        {
            get { return _add; }
            private set { _add = value.Capitalize(); }
        }

        [DataMember]
        public string AlwaysOnTop
        {
            get { return _alwaysOnTop; }
            private set { _alwaysOnTop = value.Capitalize(); }
        }

        [DataMember]
        public string Automation
        {
            get { return _automation; }
            private set { _automation = value.Capitalize(); }
        }

        [DataMember]
        public string AutoOptimization
        {
            get { return _autoOptimization; }
            private set { _autoOptimization = value.Capitalize(); }
        }

        [DataMember]
        public string AutoOptimizationInterval
        {
            get { return _autoOptimizationInterval; }
            private set { _autoOptimizationInterval = value.Capitalize(); }
        }

        [DataMember]
        public string AutoOptimizationIdleMinutes
        {
            get { return _autoOptimizationIdleMinutes; }
            private set { _autoOptimizationIdleMinutes = value.Capitalize(); }
        }

        [DataMember]
        public string AutoOptimizationSafeMode
        {
            get { return _autoOptimizationSafeMode; }
            private set { _autoOptimizationSafeMode = value.Capitalize(); }
        }

        [DataMember]
        public string AutoOptimizationSafeModeDescription
        {
            get { return _autoOptimizationSafeModeDescription; }
            private set { _autoOptimizationSafeModeDescription = value.Capitalize(); }
        }

        [DataMember]
        public string AutoUpdate
        {
            get { return _autoUpdate; }
            private set { _autoUpdate = value.Capitalize(); }
        }

        [DataMember]
        public string AwayMaintenance
        {
            get { return _awayMaintenance; }
            private set { _awayMaintenance = value.Capitalize(); }
        }

        [DataMember]
        public string AwayMaintenanceDescription
        {
            get { return _awayMaintenanceDescription; }
            private set { _awayMaintenanceDescription = value.Capitalize(); }
        }

        [DataMember]
        public string AwayMaintenanceMinutes
        {
            get { return _awayMaintenanceMinutes; }
            private set { _awayMaintenanceMinutes = value.Capitalize(); }
        }

        [DataMember]
        public string Background
        {
            get { return _background; }
            private set { _background = value.Capitalize(); }
        }

        [DataMember]
        public string BackgroundEfficiencyMode
        {
            get { return _backgroundEfficiencyMode; }
            private set { _backgroundEfficiencyMode = value.Capitalize(); }
        }

        [DataMember]
        public string BackgroundEfficiencyModeDescription
        {
            get { return _backgroundEfficiencyModeDescription; }
            private set { _backgroundEfficiencyModeDescription = value.Capitalize(); }
        }

        [DataMember]
        public string BehaviorAndStartup
        {
            get { return _behaviorAndStartup; }
            private set { _behaviorAndStartup = value.Capitalize(); }
        }

        [DataMember]
        public string Close
        {
            get { return _close; }
            private set { _close = value.Capitalize(); }
        }

        [DataMember]
        public string CloseAfterOptimization
        {
            get { return _closeAfterOptimization; }
            private set { _closeAfterOptimization = value.Capitalize(); }
        }

        [DataMember]
        public string CloseToTheNotificationArea
        {
            get { return _closeToTheNotificationArea; }
            private set { _closeToTheNotificationArea = value.Capitalize(); }
        }

        [DataMember]
        public string Collapse
        {
            get { return _collapse; }
            private set { _collapse = value.Capitalize(); }
        }

        [DataMember]
        public string ColorsAndThresholds
        {
            get { return _colorsAndThresholds; }
            private set { _colorsAndThresholds = value.Capitalize(); }
        }

        [DataMember]
        public string CombinedPageList
        {
            get { return _combinedPageList; }
            private set { _combinedPageList = value.Capitalize(); }
        }

        [DataMember]
        public string CombinedPageListDescription
        {
            get { return _combinedPageListDescription; }
            private set { _combinedPageListDescription = value.Capitalize(); }
        }

        [DataMember]
        public string CreateStartMenuShortcut
        {
            get { return _createStartMenuShortcut; }
            private set { _createStartMenuShortcut = value.Capitalize(); }
        }

        [DataMember]
        public string DangerLevel
        {
            get { return _dangerLevel; }
            private set { _dangerLevel = value.Capitalize(); }
        }

        [DataMember]
        public string FontSizeFollowsWindows
        {
            get { return _fontSizeFollowsWindows; }
            private set { _fontSizeFollowsWindows = value.Capitalize(); }
        }

        [DataMember]
        public string Error
        {
            get { return _error; }
            private set { _error = value.Capitalize(); }
        }

        [DataMember]
        public string ErrorAdminPrivilegeRequired
        {
            get { return _errorAdminPrivilegeRequired; }
            private set { _errorAdminPrivilegeRequired = value.Capitalize(); }
        }

        [DataMember]
        public string ErrorCanNotSaveLog
        {
            get { return _errorCanNotSaveLog; }
            private set { _errorCanNotSaveLog = value.Capitalize(); }
        }

        [DataMember]
        public string ErrorMemoryAreaOptimizationNotSupported
        {
            get { return _errorMemoryAreaOptimizationNotSupported; }
            private set { _errorMemoryAreaOptimizationNotSupported = value.Capitalize(); }
        }

        [DataMember]
        public string ErrorResetCommand
        {
            get { return _errorResetCommand; }
            private set { _errorResetCommand = value.Capitalize(); }
        }

        [DataMember]
        public string EveryHour
        {
            get { return _everyHour; }
            private set { _everyHour = value.Capitalize(); }
        }

        [DataMember]
        public string Exit
        {
            get { return _exit; }
            private set { _exit = value.Capitalize(); }
        }

        [DataMember]
        public string Expand
        {
            get { return _expand; }
            private set { _expand = value.Capitalize(); }
        }

        [DataMember]
        public string FontSize
        {
            get { return _fontSize; }
            private set { _fontSize = value.Capitalize(); }
        }

        [DataMember]
        public string Free
        {
            get { return _free; }
            private set { _free = value.Capitalize(); }
        }

        [DataMember]
        public string GarbageCollector
        {
            get { return _garbageCollector; }
            private set { _garbageCollector = value.Capitalize(); }
        }

        [DataMember]
        public string Help
        {
            get { return _help; }
            private set { _help = value.Capitalize(); }
        }

        [DataMember]
        public string HotkeyIsInUseByOperatingSystem
        {
            get { return _hotkeyIsInUseByOperatingSystem; }
            private set { _hotkeyIsInUseByOperatingSystem = value.Capitalize(); }
        }

        [DataMember]
        public string Invalid
        {
            get { return _invalid; }
            private set { _invalid = value.Capitalize(); }
        }

        [DataMember]
        public string Language
        {
            get { return _language; }
            private set { _language = value.Capitalize(); }
        }

        [DataMember]
        public string Later
        {
            get { return _later; }
            private set { _later = value.Capitalize(); }
        }

        [DataMember]
        public string LowMemory
        {
            get { return _lowMemory; }
            private set { _lowMemory = value.Capitalize(); }
        }

        [DataMember]
        public string Manual
        {
            get { return _manual; }
            private set { _manual = value.Capitalize(); }
        }

        [DataMember]
        public string Memory
        {
            get { return _memory; }
            private set { _memory = value.Capitalize(); }
        }

        [DataMember]
        public string MemoryAreas
        {
            get { return _memoryAreas; }
            private set { _memoryAreas = value.Capitalize(); }
        }

        [DataMember]
        public string MemoryAreasSelected
        {
            get { return _memoryAreasSelected; }
            private set { _memoryAreasSelected = value.Capitalize(); }
        }

        [DataMember]
        public string MemoryOptimized
        {
            get { return _memoryOptimized; }
            private set { _memoryOptimized = value.Capitalize(); }
        }

        [DataMember]
        public string MemoryUsage
        {
            get { return _memoryUsage; }
            private set { _memoryUsage = value.Capitalize(); }
        }

        [DataMember]
        public string Minimize
        {
            get { return _minimize; }
            private set { _minimize = value.Capitalize(); }
        }

        [DataMember]
        public string ModifiedFileCache
        {
            get { return _modifiedFileCache; }
            private set { _modifiedFileCache = value.Capitalize(); }
        }

        [DataMember]
        public string ModifiedFileCacheDescription
        {
            get { return _modifiedFileCacheDescription; }
            private set { _modifiedFileCacheDescription = value.Capitalize(); }
        }

        [DataMember]
        public string ModifiedPageList
        {
            get { return _modifiedPageList; }
            private set { _modifiedPageList = value.Capitalize(); }
        }

        [DataMember]
        public string ModifiedPageListDescription
        {
            get { return _modifiedPageListDescription; }
            private set { _modifiedPageListDescription = value.Capitalize(); }
        }

        [DataMember]
        public string No
        {
            get { return _no; }
            private set { _no = value.Capitalize(); }
        }

        [DataMember]
        public string NoAppsConfigured
        {
            get { return _noAppsConfigured; }
            private set { _noAppsConfigured = value.Capitalize(); }
        }

        [DataMember]
        public string NoExcludedProcesses
        {
            get { return _noExcludedProcesses; }
            private set { _noExcludedProcesses = value.Capitalize(); }
        }

        [DataMember]
        public string OptimizationHotkey
        {
            get { return _optimizationHotkey; }
            private set { _optimizationHotkey = value.Capitalize(); }
        }

        [DataMember]
        public string OptimizationHotkeyDescription
        {
            get { return _optimizationHotkeyDescription; }
            private set { _optimizationHotkeyDescription = value.Capitalize(); }
        }

        [DataMember]
        public string Optimize
        {
            get { return _optimize; }
            private set { _optimize = value.Capitalize(); }
        }

        [DataMember]
        public string OptimizeOnMiddleMouseClick
        {
            get { return _optimizeOnMiddleMouseClick; }
            private set { _optimizeOnMiddleMouseClick = value.Capitalize(); }
        }

        [DataMember]
        public string Optimizing
        {
            get { return _optimizing; }
            private set { _optimizing = value.Capitalize(); }
        }

        [DataMember]
        public string PhysicalMemory
        {
            get { return _physicalMemory; }
            private set { _physicalMemory = value.Capitalize(); }
        }

        [DataMember]
        public string ExcludeForegroundApp
        {
            get { return _excludeForegroundApp; }
            private set { _excludeForegroundApp = value.Capitalize(); }
        }

        [DataMember]
        public string ExcludeForegroundAppDescription
        {
            get { return _excludeForegroundAppDescription; }
            private set { _excludeForegroundAppDescription = value.Capitalize(); }
        }

        [DataMember]
        public string OptimizeOnProcessStart
        {
            get { return _optimizeOnProcessStart; }
            private set { _optimizeOnProcessStart = value.Capitalize(); }
        }

        [DataMember]
        public string ProcessExclusionList
        {
            get { return _processExclusionList; }
            private set { _processExclusionList = value.Capitalize(); }
        }

        [DataMember]
        public string ProcessStart
        {
            get { return _processStart; }
            private set { _processStart = value.Capitalize(); }
        }

        [DataMember]
        public string Reason
        {
            get { return _reason; }
            private set { _reason = value.Capitalize(); }
        }

        [DataMember]
        public string RegistryCache
        {
            get { return _registryCache; }
            private set { _registryCache = value.Capitalize(); }
        }

        [DataMember]
        public string RegistryCacheDescription
        {
            get { return _registryCacheDescription; }
            private set { _registryCacheDescription = value.Capitalize(); }
        }

        [DataMember]
        public string Remove
        {
            get { return _remove; }
            private set { _remove = value.Capitalize(); }
        }

        [DataMember]
        public string Reset
        {
            get { return _reset; }
            private set { _reset = value.Capitalize(); }
        }

        [DataMember]
        public string ResetCommand
        {
            get { return _resetCommand; }
            private set { _resetCommand = value.Capitalize(); }
        }

        [DataMember]
        public string ResetConfirmation
        {
            get { return _resetConfirmation; }
            private set { _resetConfirmation = value.Capitalize(); }
        }

        [DataMember]
        public string RunOnLowPriority
        {
            get { return _runOnLowPriority; }
            private set { _runOnLowPriority = value.Capitalize(); }
        }

        [DataMember]
        public string RunOnStartup
        {
            get { return _runOnStartup; }
            private set { _runOnStartup = value.Capitalize(); }
        }

        [DataMember]
        public string Schedule
        {
            get { return _schedule; }
            private set { _schedule = value.Capitalize(); }
        }

        [DataMember]
        public string Seconds
        {
            get { return _seconds; }
            private set { _seconds = value.Capitalize(); }
        }

        [DataMember]
        public string Settings
        {
            get { return _settings; }
            private set { _settings = value.Capitalize(); }
        }

        [DataMember]
        public string ShowMemoryUsage
        {
            get { return _showMemoryUsage; }
            private set { _showMemoryUsage = value.Capitalize(); }
        }

        [DataMember]
        public string ShowOptimizationNotifications
        {
            get { return _showOptimizationNotifications; }
            private set { _showOptimizationNotifications = value.Capitalize(); }
        }

        [DataMember]
        public string ShowVirtualMemory
        {
            get { return _showVirtualMemory; }
            private set { _showVirtualMemory = value.Capitalize(); }
        }

        [DataMember]
        public string SkipAutoOptimizationOnFullScreen
        {
            get { return _skipAutoOptimizationOnFullScreen; }
            private set { _skipAutoOptimizationOnFullScreen = value.Capitalize(); }
        }

        [DataMember]
        public string StandbyList
        {
            get { return _standbyList; }
            private set { _standbyList = value.Capitalize(); }
        }

        [DataMember]
        public string StandbyListDescription
        {
            get { return _standbyListDescription; }
            private set { _standbyListDescription = value.Capitalize(); }
        }

        [DataMember]
        public string StandbyListLowPriority
        {
            get { return _standbyListLowPriority; }
            private set { _standbyListLowPriority = value.Capitalize(); }
        }

        [DataMember]
        public string StandbyListLowPriorityDescription
        {
            get { return _standbyListLowPriorityDescription; }
            private set { _standbyListLowPriorityDescription = value.Capitalize(); }
        }

        [DataMember]
        public string StandbyListThreshold
        {
            get { return _standbyListThreshold; }
            private set { _standbyListThreshold = value.Capitalize(); }
        }

        [DataMember]
        public string StartMinimized
        {
            get { return _startMinimized; }
            private set { _startMinimized = value.Capitalize(); }
        }

        [DataMember]
        public string SystemFileCache
        {
            get { return _systemFileCache; }
            private set { _systemFileCache = value.Capitalize(); }
        }

        [DataMember]
        public string SystemFileCacheDescription
        {
            get { return _systemFileCacheDescription; }
            private set { _systemFileCacheDescription = value.Capitalize(); }
        }

        [DataMember]
        public string Text
        {
            get { return _text; }
            private set { _text = value.Capitalize(); }
        }

        [DataMember]
        public string Theme
        {
            get { return _theme; }
            private set { _theme = value.Capitalize(); }
        }

        [DataMember]
        public string ThemeDark
        {
            get { return _themeDark; }
            private set { _themeDark = value.Capitalize(); }
        }

        [DataMember]
        public string ThemeLight
        {
            get { return _themeLight; }
            private set { _themeLight = value.Capitalize(); }
        }

        [DataMember]
        public string ThemeSystem
        {
            get { return _themeSystem; }
            private set { _themeSystem = value.Capitalize(); }
        }

        [DataMember]
        public string TrayBehavior
        {
            get { return _trayBehavior; }
            private set { _trayBehavior = value.Capitalize(); }
        }

        [DataMember]
        public string TrayIcon
        {
            get { return _trayIcon; }
            private set { _trayIcon = value.Capitalize(); }
        }

        [DataMember]
        public string UpdateAvailable
        {
            get { return _updateAvailable; }
            private set { _updateAvailable = value.Capitalize(); }
        }

        [DataMember]
        public string UpdateFailed
        {
            get { return _updateFailed; }
            private set { _updateFailed = value.Capitalize(); }
        }

        [DataMember]
        public string UpdateNow
        {
            get { return _updateNow; }
            private set { _updateNow = value.Capitalize(); }
        }

        [DataMember]
        public string UpdatedToVersion
        {
            get { return _updatedToVersion; }
            private set { _updatedToVersion = value.Capitalize(); }
        }

        [DataMember]
        public string Updating
        {
            get { return _updating; }
            private set { _updating = value.Capitalize(); }
        }

        [DataMember]
        public string UseTransparentBackground
        {
            get { return _useTransparentBackground; }
            private set { _useTransparentBackground = value.Capitalize(); }
        }

        [DataMember]
        public string Used
        {
            get { return _used; }
            private set { _used = value.Capitalize(); }
        }

        [DataMember]
        public string VirtualMemory
        {
            get { return _virtualMemory; }
            private set { _virtualMemory = value.Capitalize(); }
        }

        [DataMember]
        public string WhenFreePhysicalMemoryIsBelow
        {
            get { return _whenFreePhysicalMemoryIsBelow; }
            private set { _whenFreePhysicalMemoryIsBelow = value.Capitalize(); }
        }

        [DataMember]
        public string WarningLevel
        {
            get { return _warningLevel; }
            private set { _warningLevel = value.Capitalize(); }
        }

        [DataMember]
        public string WorkingSet 
        {
            get { return _workingSet; }
            private set { _workingSet = value.Capitalize(); }
        }

        [DataMember]
        public string WorkingSetDescription
        {
            get { return _workingSetDescription; }
            private set { _workingSetDescription = value.Capitalize(); }
        }

        [DataMember]
        public string DeletePreset
        {
            get { return _deletePreset; }
            private set { _deletePreset = value.Capitalize(); }
        }

        [DataMember]
        public string PresetAggressive
        {
            get { return _presetAggressive; }
            private set { _presetAggressive = value.Capitalize(); }
        }

        [DataMember]
        public string PresetAggressiveDescription
        {
            get { return _presetAggressiveDescription; }
            private set { _presetAggressiveDescription = value.Capitalize(); }
        }

        [DataMember]
        public string PresetBalanced
        {
            get { return _presetBalanced; }
            private set { _presetBalanced = value.Capitalize(); }
        }

        [DataMember]
        public string PresetBalancedDescription
        {
            get { return _presetBalancedDescription; }
            private set { _presetBalancedDescription = value.Capitalize(); }
        }

        [DataMember]
        public string PresetCustom
        {
            get { return _presetCustom; }
            private set { _presetCustom = value.Capitalize(); }
        }

        [DataMember]
        public string PresetCustomDescription
        {
            get { return _presetCustomDescription; }
            private set { _presetCustomDescription = value.Capitalize(); }
        }

        [DataMember]
        public string PresetLight
        {
            get { return _presetLight; }
            private set { _presetLight = value.Capitalize(); }
        }

        [DataMember]
        public string PresetLightDescription
        {
            get { return _presetLightDescription; }
            private set { _presetLightDescription = value.Capitalize(); }
        }

        [DataMember]
        public string PresetName
        {
            get { return _presetName; }
            private set { _presetName = value.Capitalize(); }
        }

        [DataMember]
        public string PresetNameDuplicate
        {
            get { return _presetNameDuplicate; }
            private set { _presetNameDuplicate = value.Capitalize(); }
        }

        [DataMember]
        public string PresetNameInvalid
        {
            get { return _presetNameInvalid; }
            private set { _presetNameInvalid = value.Capitalize(); }
        }

        [DataMember]
        public string PresetNameReserved
        {
            get { return _presetNameReserved; }
            private set { _presetNameReserved = value.Capitalize(); }
        }

        [DataMember]
        public string Presets
        {
            get { return _presets; }
            private set { _presets = value.Capitalize(); }
        }

        [DataMember]
        public string RenamePreset
        {
            get { return _renamePreset; }
            private set { _renamePreset = value.Capitalize(); }
        }

        [DataMember]
        public string SavePreset
        {
            get { return _savePreset; }
            private set { _savePreset = value.Capitalize(); }
        }

        [DataMember]
        public string DefaultColors
        {
            get { return _defaultColors; }
            private set { _defaultColors = value.Capitalize(); }
        }

        [DataMember]
        public string HexColor
        {
            get { return _hexColor; }
            private set { _hexColor = value.Capitalize(); }
        }

        [DataMember]
        public string Hue
        {
            get { return _hue; }
            private set { _hue = value.Capitalize(); }
        }

        [DataMember]
        public string InvalidHexColor
        {
            get { return _invalidHexColor; }
            private set { _invalidHexColor = value.Capitalize(); }
        }

        [DataMember]
        public string SaturationAndBrightness
        {
            get { return _saturationAndBrightness; }
            private set { _saturationAndBrightness = value.Capitalize(); }
        }

        [DataMember]
        public string Yes
        {
            get { return _yes; }
            private set { _yes = value.Capitalize(); }
        }

        [DataMember]
        public string PauseForOneHour
        {
            get { return _pauseForOneHour; }
            private set { _pauseForOneHour = value.Capitalize(); }
        }

        [DataMember]
        public string ResumeAutoOptimization
        {
            get { return _resumeAutoOptimization; }
            private set { _resumeAutoOptimization = value.Capitalize(); }
        }

        [DataMember]
        public string AutoOptimizationPausedUntil
        {
            get { return _autoOptimizationPausedUntil; }
            private set { _autoOptimizationPausedUntil = value.Capitalize(); }
        }

        [DataMember]
        public string AutoOptimizationResumed
        {
            get { return _autoOptimizationResumed; }
            private set { _autoOptimizationResumed = value.Capitalize(); }
        }

        [DataMember]
        public string MemoryFreedWithAvailable
        {
            get { return _memoryFreedWithAvailable; }
            private set { _memoryFreedWithAvailable = value.Capitalize(); }
        }

        [DataMember]
        public string MemoryAvailableChange
        {
            get { return _memoryAvailableChange; }
            private set { _memoryAvailableChange = value.Capitalize(); }
        }

        [DataMember]
        public string MemoryUnchanged
        {
            get { return _memoryUnchanged; }
            private set { _memoryUnchanged = value.Capitalize(); }
        }

        [DataMember]
        public string Apps
        {
            get { return _apps; }
            private set { _apps = value.Capitalize(); }
        }

        [DataMember]
        public string AppsDescription
        {
            get { return _appsDescription; }
            private set { _appsDescription = value.Capitalize(); }
        }

        [DataMember]
        public string AppNothingToTrim
        {
            get { return _appNothingToTrim; }
            private set { _appNothingToTrim = value.Capitalize(); }
        }

        [DataMember]
        public string CanFreeAbout
        {
            get { return _canFreeAbout; }
            private set { _canFreeAbout = value.Capitalize(); }
        }

        [DataMember]
        public string CommitCharge
        {
            get { return _commitCharge; }
            private set { _commitCharge = value.Capitalize(); }
        }

        [DataMember]
        public string Disabled
        {
            get { return _disabled; }
            private set { _disabled = value.Capitalize(); }
        }

        [DataMember]
        public string Enabled
        {
            get { return _enabled; }
            private set { _enabled = value.Capitalize(); }
        }

        [DataMember]
        public string DiagnosticsFailed
        {
            get { return _diagnosticsFailed; }
            private set { _diagnosticsFailed = value.Capitalize(); }
        }

        [DataMember]
        public string DiagnosticsSaved
        {
            get { return _diagnosticsSaved; }
            private set { _diagnosticsSaved = value.Capitalize(); }
        }

        [DataMember]
        public string ExportDiagnostics
        {
            get { return _exportDiagnostics; }
            private set { _exportDiagnostics = value.Capitalize(); }
        }

        [DataMember]
        public string FilterApps
        {
            get { return _filterApps; }
            private set { _filterApps = value.Capitalize(); }
        }

        [DataMember]
        public string FreeAppMemory
        {
            get { return _freeAppMemory; }
            private set { _freeAppMemory = value.Capitalize(); }
        }

        [DataMember]
        public string KernelPools
        {
            get { return _kernelPools; }
            private set { _kernelPools = value.Capitalize(); }
        }

        [DataMember]
        public string MemoryCompression
        {
            get { return _memoryCompression; }
            private set { _memoryCompression = value.Capitalize(); }
        }

        [DataMember]
        public string NoAppsFound
        {
            get { return _noAppsFound; }
            private set { _noAppsFound = value.Capitalize(); }
        }

        [DataMember]
        public string PageFile
        {
            get { return _pageFile; }
            private set { _pageFile = value.Capitalize(); }
        }

        [DataMember]
        public string ProtectApp
        {
            get { return _protectApp; }
            private set { _protectApp = value.Capitalize(); }
        }

        [DataMember]
        public string ProtectedAppNoFree
        {
            get { return _protectedAppNoFree; }
            private set { _protectedAppNoFree = value.Capitalize(); }
        }

        [DataMember]
        public string ProtectedSystemProcess
        {
            get { return _protectedSystemProcess; }
            private set { _protectedSystemProcess = value.Capitalize(); }
        }

        [DataMember]
        public string Running
        {
            get { return _running; }
            private set { _running = value.Capitalize(); }
        }

        [DataMember]
        public string Stopped
        {
            get { return _stopped; }
            private set { _stopped = value.Capitalize(); }
        }

        [DataMember]
        public string SystemStatus
        {
            get { return _systemStatus; }
            private set { _systemStatus = value.Capitalize(); }
        }

        [DataMember]
        public string WarningCommitHigh
        {
            get { return _warningCommitHigh; }
            private set { _warningCommitHigh = value.Capitalize(); }
        }

        [DataMember]
        public string WarningCompressionOff
        {
            get { return _warningCompressionOff; }
            private set { _warningCompressionOff = value.Capitalize(); }
        }

        [DataMember]
        public string WarningNoPageFile
        {
            get { return _warningNoPageFile; }
            private set { _warningNoPageFile = value.Capitalize(); }
        }

        #endregion
    }
}

#pragma warning restore CS1591 // Missing XML comment for publicly visible type or member