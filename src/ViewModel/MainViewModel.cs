using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Input;
using System.Windows.Media;
using WpfApplication = System.Windows.Application;

namespace RamSweep
{
    /// <summary>
    /// Main View Model
    /// </summary>
    public partial class MainViewModel : ViewModel, IDisposable
    {
        #region Fields

        private const int TabCount = 5;

        private readonly CancellationTokenSource _cancellationTokenSource = new CancellationTokenSource();
        private readonly IComputerService _computerService;
        private readonly IHotkeyService _hotKeyService;
        private volatile bool _isOptimizationRunning; // Read by the monitor threads without a lock
        private int _optimizationClaimed; // 1 while an optimization is queued or running (see OptimizeAsync)
        private bool _isReiniziliating;
        private DateTimeOffset _lastAutoOptimizationByInterval = DateTimeOffset.Now;
        private DateTimeOffset _lastAutoOptimizationByMemoryUsage = DateTimeOffset.Now;
        private DateTime? _lastAwayMaintenanceUtc;
        private DateTime? _lastPressureEvaluationUtc;
        // The number of the tray's last result this window has seen (window mode)
        private long? _lastTrayResult;
        private readonly HashSet<string> _policyPropertyNames;
        private readonly ObservableCollection<OptimizationPreset> _presets = new ObservableCollection<OptimizationPreset>();
        private readonly ProcessStartMonitor _processStartMonitor = new ProcessStartMonitor();
        private readonly object _lockObject = new object();
        private DateTime? _pausedUntilUtc;
        private readonly ObservableCollection<LocalizedOption<Enums.ThemeMode>> _themeModes = new ObservableCollection<LocalizedOption<Enums.ThemeMode>>
        {
            new LocalizedOption<Enums.ThemeMode>(Enums.ThemeMode.System),
            new LocalizedOption<Enums.ThemeMode>(Enums.ThemeMode.Dark),
            new LocalizedOption<Enums.ThemeMode>(Enums.ThemeMode.Light)
        };
        private ObservableCollection<ObservableItem<bool>> _trayIconItems;

        #endregion

        /// <summary>
        /// Applies the settings that live outside the app (startup task, Start menu shortcut and process priority).
        /// Tests replace it so they never change the real machine.
        /// </summary>
        internal static Action ApplySystemSettings = () =>
        {
            App.RunOnStartup(Settings.RunOnStartup);
            Helper.StartMenuShortcut(Settings.CreateStartMenuShortcut);
            App.SetPriority(Settings.RunOnPriority);
        };

        #region Constructors

        /// <summary>
        /// Initializes a new instance of the <see cref="MainViewModel" /> class.
        /// </summary>
        /// <param name="computerService">Computer service</param>
        /// <param name="hotKeyService">Hotkey service.</param>
        /// <param name="notificationService">Notification service</param>
        public MainViewModel(IComputerService computerService, IHotkeyService hotKeyService, INotificationService notificationService)
            : base(notificationService)
        {
            _computerService = computerService;
            _hotKeyService = hotKeyService;

            // Commands
            AddProcessToExclusionListCommand = new RelayCommand<string>(AddProcessToExclusionList, () => CanAddProcessToExclusionList);
            OptimizeCommand = new RelayCommand(() => OptimizeAsync(Enums.Memory.Optimization.Reason.Manual), () => CanOptimize);
            RemoveProcessFromExclusionListCommand = new RelayCommand<string>(RemoveProcessFromExclusionList);
            AddProcessToStartListCommand = new RelayCommand<string>(AddProcessToStartList);
            RemoveProcessFromStartListCommand = new RelayCommand<string>(RemoveProcessFromStartList);
            ResetSettingsToDefaultConfigurationCommand = new RelayCommand(ResetSettingsToDefaultConfiguration);
            SavePresetCommand = new RelayCommand(SavePreset);
            RenamePresetCommand = new RelayCommand(RenamePreset, () => CanEditSelectedPreset);
            DeletePresetCommand = new RelayCommand(DeletePreset, () => CanEditSelectedPreset);

            _policyPropertyNames = new HashSet<string>(StringComparer.Ordinal)
            {
                string.Empty,
                Helper.NameOf(() => AutoOptimizationInterval),
                Helper.NameOf(() => AutoOptimizationMemoryUsage),
                Helper.NameOf(() => ExcludeForegroundApp),
                Helper.NameOf(() => MemoryAreas),
                Helper.NameOf(() => ProcessExclusionList),
                Helper.NameOf(() => ProcessStartList),
                Helper.NameOf(() => SkipAutoOptimizationOnFullScreen),
                Helper.NameOf(() => StandbyListThreshold)
            };

            PropertyChanged += OnPolicyPropertyChanged;
            InitializeApps();

            TogglePauseCommand = new RelayCommand(TogglePause);
            AutoOptimizationPause.Changed += OnPauseChanged;
            _pausedUntilUtc = AutoOptimizationPause.GetPausedUntilUtc();

            if (notificationService != null)
                notificationService.OptimizeRequested += OnOptimizeRequested;

            // Properties
            ApplyFontSize(EffectiveFontSize);

            // Models
            Computer = new Computer();
            ReloadPresets();

            if (App.IsInDesignMode)
            {
                _computerService = new ComputerService();
                _hotKeyService = new HotkeyService();

                Settings.AutoUpdate = true;

                Computer.OperatingSystem.IsWindows81OrGreater = true;
                Computer.OperatingSystem.IsWindows8OrGreater = true;
                Computer.OperatingSystem.IsWindowsVistaOrGreater = true;
                Computer.OperatingSystem.IsWindowsXpOrGreater = true;
                IsOptimizationKeyValid = true;
            }
            else
            {
                _computerService.OnOptimizeProgressUpdate += OnOptimizeProgressUpdate;

                Computer.OperatingSystem = _computerService.OperatingSystem;
                UseHotkey = Settings.UseHotkey;

                // Theme (persisted preference; System follows the Windows app theme)
                ThemeManager.ThemeChanged += OnThemeChanged;
                ThemeManager.Apply(Settings.ThemeMode);

                MonitorAsync();
            }
        }

        #endregion

        #region Properties

        /// <summary>
        /// Gets or sets a value indicating whether [always on top].
        /// </summary>
        /// <value>
        ///   <c>true</c> if [always on top]; otherwise, <c>false</c>.
        /// </value>
        public bool AlwaysOnTop
        {
            get { return Settings.AlwaysOnTop; }
            set
            {
                try
                {
                    IsBusy = true;

                    Settings.AlwaysOnTop = value;
                    Settings.Save();

                    RaisePropertyChanged();
                }
                finally
                {
                    IsBusy = false;
                }
            }
        }

        /// <summary>
        /// Gets or sets the automatic optimization interval.
        /// </summary>
        /// <value>
        /// The automatic optimization interval.
        /// </value>
        public int AutoOptimizationInterval
        {
            get { return Settings.AutoOptimizationInterval; }
            set
            {
                try
                {
                    IsBusy = true;

                    _lastAutoOptimizationByInterval = DateTimeOffset.Now;

                    Settings.AutoOptimizationInterval = value;
                    Settings.Save();

                    RaisePropertyChanged();
                    RaisePropertyChanged(() => AutoOptimizationMemoryIntervalDescription);
                }
                finally
                {
                    IsBusy = false;
                }
            }
        }

        /// <summary>
        /// Gets or sets the automatic optimization memory usage.
        /// </summary>
        /// <value>
        /// The automatic optimization memory usage.
        /// </value>
        public int AutoOptimizationMemoryUsage
        {
            get { return Settings.AutoOptimizationMemoryUsage; }
            set
            {
                try
                {
                    IsBusy = true;

                    _lastAutoOptimizationByMemoryUsage = DateTimeOffset.Now;

                    Settings.AutoOptimizationMemoryUsage = value;
                    Settings.Save();

                    RaisePropertyChanged();
                    RaisePropertyChanged(() => AutoOptimizationMemoryUsageDescription);
                }
                finally
                {
                    IsBusy = false;
                }
            }
        }

        /// <summary>
        /// Gets the automatic optimization memory interval description.
        /// </summary>
        /// <value>
        /// The automatic optimization memory interval description.
        /// </value>
        public string AutoOptimizationMemoryIntervalDescription
        {
            get { return string.Format(Localizer.Culture, Localizer.String.EveryHour, AutoOptimizationInterval); }
        }

        /// <summary>
        /// Gets the automatic optimization memory usage description.
        /// </summary>
        /// <value>
        /// The automatic optimization memory usage description.
        /// </value>
        public string AutoOptimizationMemoryUsageDescription
        {
            get { return string.Format(Localizer.Culture, Localizer.String.WhenFreePhysicalMemoryIsBelow, AutoOptimizationMemoryUsage); }
        }

        /// <summary>
        /// Gets the automatic optimization memory usage warning.
        /// </summary>
        /// <value>
        /// The automatic optimization memory usage warning.
        /// </value>
        public string AutoOptimizationMemoryUsageWarning
        {
            get { return string.Format(Localizer.Culture, Localizer.String.AutoOptimizationInterval, Constants.App.AutoOptimizationMemoryUsageInterval); }
        }

        /// <summary>
        /// Gets or sets a value indicating whether [automatic update].
        /// </summary>
        /// <value>
        ///   <c>true</c> if [automatic update]; otherwise, <c>false</c>.
        /// </value>
        public bool AutoUpdate
        {
            get { return Settings.AutoUpdate; }
            set
            {
                try
                {
                    IsBusy = true;

                    Settings.AutoUpdate = Helper.IsAutoUpdateSupported && value;
                    Settings.Save();

                    RaisePropertyChanged();
                }
                finally
                {
                    IsBusy = false;
                }
            }
        }

        /// <summary>
        /// Gets the default tray icon background color.
        /// </summary>
        public static Color DefaultTrayIconBackgroundColor => Colors.DarkGreen;

        /// <summary>
        /// Gets the default tray icon color on the danger level.
        /// </summary>
        public static Color DefaultTrayIconDangerColor => Colors.DarkRed;

        /// <summary>
        /// Gets the default tray icon color while optimizing.
        /// </summary>
        public static Color DefaultTrayIconOptimizingColor => Colors.DimGray;

        /// <summary>
        /// Gets the default tray icon text color.
        /// </summary>
        public static Color DefaultTrayIconTextColor => Colors.White;

        /// <summary>
        /// Gets the default tray icon color on the warning level.
        /// </summary>
        public static Color DefaultTrayIconWarningColor => Colors.DarkGoldenrod;

        /// <summary>
        /// Gets the quick swatches of the tray color pickers: the five tray icon defaults.
        /// </summary>
        public static IReadOnlyList<Color> TrayIconSwatches { get; } = Array.AsReadOnly(new[] { DefaultTrayIconBackgroundColor, DefaultTrayIconTextColor, DefaultTrayIconOptimizingColor, DefaultTrayIconWarningColor, DefaultTrayIconDangerColor });

        /// <summary>
        /// Gets a value indicating whether this instance can add process to exclusion list.
        /// </summary>
        /// <value>
        ///   <c>true</c> if this instance can add process to exclusion list; otherwise, <c>false</c>.
        /// </value>
        public bool CanAddProcessToExclusionList
        {
            get { return !string.IsNullOrWhiteSpace(SelectedProcess); }
        }

        /// <summary>
        /// Gets a value indicating whether this instance can optimize.
        /// </summary>
        /// <value>
        ///   <c>true</c> if this instance can optimize; otherwise, <c>false</c>.
        /// </value>
        public bool CanOptimize
        {
            get { return MemoryAreas != Enums.Memory.Areas.None && !IsOptimizationRunning; }
        }

        /// <summary>
        /// Gets a value indicating whether this instance can run on startup.
        /// </summary>
        /// <value>
        ///   <c>true</c> if this instance can run on startup; otherwise, <c>false</c>.
        /// </value>
        public bool CanRunOnStartup
        {
            get { return !WinService.IsInstalled; }
        }

        /// <summary>
        /// Gets or sets a value indicating whether [close after optimization].
        /// </summary>
        /// <value>
        ///   <c>true</c> if [close after optimization]; otherwise, <c>false</c>.
        /// </value>
        public bool CloseAfterOptimization
        {
            get { return Settings.CloseAfterOptimization; }
            set
            {
                try
                {
                    IsBusy = true;

                    Settings.CloseAfterOptimization = value;
                    Settings.Save();

                    RaisePropertyChanged();
                }
                finally
                {
                    IsBusy = false;
                }
            }
        }

        /// <summary>
        /// Gets or sets a value indicating whether [close to the notification area].
        /// </summary>
        /// <value>
        ///   <c>true</c> if [close to the notification area]; otherwise, <c>false</c>.
        /// </value>
        public bool CloseToTheNotificationArea
        {
            get { return Settings.CloseToTheNotificationArea; }
            set
            {
                try
                {
                    IsBusy = true;

                    Settings.CloseToTheNotificationArea = value;
                    Settings.Save();

                    RaisePropertyChanged();
                }
                finally
                {
                    IsBusy = false;
                }
            }
        }

        /// <summary>
        /// Gets or sets a value indicating whether [compact mode].
        /// </summary>
        /// <value>
        ///   <c>true</c> if [compact mode]; otherwise, <c>false</c>.
        /// </value>
        public bool CompactMode
        {
            get { return Settings.CompactMode; }
            set
            {
                try
                {
                    IsBusy = true;

                    Settings.CompactMode = value;
                    Settings.Save();

                    RaisePropertyChanged();
                    RaisePropertyChanged(() => Title);

                    App.ReleaseMemory();
                }
                finally
                {
                    IsBusy = false;
                }
            }
        }

        /// <summary>
        /// Gets or sets a value indicating whether [create start menu shortcut].
        /// </summary>
        /// <value>
        ///   <c>true</c> if [create start menu shortcut]; otherwise, <c>false</c>.
        /// </value>
        public bool CreateStartMenuShortcut
        {
            get { return Settings.CreateStartMenuShortcut; }
            set
            {
                try
                {
                    IsBusy = true;

                    Settings.CreateStartMenuShortcut = value;
                    Settings.Save();

                    Helper.StartMenuShortcut(value);

                    RaisePropertyChanged();
                }
                finally
                {
                    IsBusy = false;
                }
            }
        }

        /// <summary>
        /// Gets or sets the computer.
        /// </summary>
        /// <value>
        /// The computer.
        /// </value>
        public Computer Computer
        {
            get { return field; }
            private set
            {
                field = value;
                RaisePropertyChanged();
            }
        }

        /// <summary>
        /// Gets or sets the size of the font.
        /// </summary>
        /// <value>
        /// The size of the font.
        /// </value>
        public double FontSize
        {
            get { return EffectiveFontSize; }
            set
            {
                // The slider writes back the size it shows; only a real change leaves the Windows text size
                if (value.Equals(EffectiveFontSize))
                    return;

                try
                {
                    IsBusy = true;

                    Settings.FontSize = value;
                    Settings.FontSizeFollowsWindows = false;
                    Settings.Save();

                    ApplyFontSize(EffectiveFontSize);

                    RaisePropertyChanged();
                    RaisePropertyChanged(() => FontSizeFollowsWindows);
                }
                finally
                {
                    IsBusy = false;
                }
            }
        }

        /// <summary>
        /// Gets or sets a value indicating whether the font size follows the Windows text size.
        /// </summary>
        public bool FontSizeFollowsWindows
        {
            get { return Settings.FontSizeFollowsWindows; }
            set
            {
                if (Settings.FontSizeFollowsWindows == value)
                    return;

                try
                {
                    IsBusy = true;

                    Settings.FontSizeFollowsWindows = value;
                    Settings.Save();

                    ApplyFontSize(EffectiveFontSize);

                    RaisePropertyChanged();
                    RaisePropertyChanged(() => FontSize);
                }
                finally
                {
                    IsBusy = false;
                }
            }
        }

        /// <summary>
        /// Gets the font size in use (the Windows text size or the slider).
        /// </summary>
        private static double EffectiveFontSize
        {
            get { return TypeScale.Resolve(Settings.FontSizeFollowsWindows, Settings.FontSize, System.Windows.SystemFonts.MessageFontSize); }
        }

        /// <summary>
        /// Gets or sets a value indicating whether optimization key is valid.
        /// </summary>
        /// <value>
        ///   <c>true</c> if optimization key is valid; otherwise, <c>false</c>.
        /// </value>
        public bool IsOptimizationKeyValid
        {
            get { return field; }
            set
            {
                if (_isReiniziliating)
                    return;

                field = value;
                RaisePropertyChanged();
            }
        }

        /// <summary>
        /// Gets the result of the last optimization (time, reason and memory released), shown as the Optimize button tooltip.
        /// </summary>
        /// <value>
        /// The last optimization result; <c>null</c> before the first optimization.
        /// </value>
        public string LastOptimization
        {
            get { return field; }
            private set
            {
                if (field == value)
                    return;

                field = value;
                RaisePropertyChanged(() => LastOptimization);
                RaisePropertyChanged(() => OptimizeToolTip);
            }
        }

        /// <summary>
        /// Gets or sets a value indicating whether is optimization running.
        /// </summary>
        /// <value>
        ///   <c>true</c> if is optimization running; otherwise, <c>false</c>.
        /// </value>
        public bool IsOptimizationRunning
        {
            get { return _isOptimizationRunning; }
            set
            {
                _isOptimizationRunning = value;
                RaisePropertyChanged();
            }
        }

        /// <summary>
        /// Gets the keyboard keys.
        /// </summary>
        /// <value>
        /// The keyboard keys.
        /// </value>
        public List<Key> KeyboardKeys
        {
            get
            {
                return _hotKeyService.Keys;
            }
        }

        /// <summary>
        /// Gets the keyboard modifiers.
        /// </summary>
        /// <value>
        /// The keyboard modifiers.
        /// </value>
        public Dictionary<ModifierKeys, string> KeyboardModifiers
        {
            get
            {
                return _hotKeyService.Modifiers;
            }
        }

        /// <summary>
        /// Gets or sets the language.
        /// </summary>
        /// <value>
        /// The language.
        /// </value>
        public Language Language
        {
            get
            {
                return Localizer.Language;
            }
            set
            {
                try
                {
                    IsBusy = true;

                    if (Localizer.Language != null && Localizer.Language.Equals(value))
                        return;

                    Localizer.Language = value;

                    if (!App.IsInDesignMode)
                    {
                        Computer.Memory = _computerService.Memory;
                        RaisePropertyChanged(() => Computer);

                        _trayIconItems = null;

                        NotificationService.Initialize();
                        NotificationService.Update(Computer.Memory, IsOptimizationRunning);
                    }

                    ReloadPresets();
                    RaisePropertyChanged(string.Empty);

                    if (OnLanguageChangeCompleted != null)
                    {
                        WpfApplication.Current.Dispatcher.Invoke((Action)delegate
                        {
                            OnLanguageChangeCompleted();
                        });
                    }
                }
                catch (Exception e)
                {
                    NotificationService.Notify(e.GetMessage());
                    Logger.Error(e);
                }
                finally
                {
                    IsBusy = false;
                }
            }
        }

        /// <summary>
        /// Gets the memory area items.
        /// </summary>
        /// <value>
        /// The memory area items.
        /// </value>
        public ObservableCollection<ObservableItem<bool>> MemoryAreaItems
        {
            get
            {
                var items = new List<ObservableItem<bool>>();

                Action<string, Enums.Memory.Areas, bool, string> add = (name, area, isEnabled, toolTip) =>
                {

                    items.Add(new ObservableItem<bool>
                    (
                        name,
                        () => (MemoryAreas & area) == area,
                        (value) => { MemoryAreas = area; },
                        isEnabled,
                        toolTip
                    ));
                };

                add(Localizer.String.CombinedPageList, Enums.Memory.Areas.CombinedPageList, Computer.OperatingSystem.HasCombinedPageList, Localizer.String.CombinedPageListDescription + "\n\n" + Constants.App.MemoryAreaSupport.CombinedPageList);
                add(Localizer.String.ModifiedFileCache, Enums.Memory.Areas.ModifiedFileCache, Computer.OperatingSystem.HasModifiedFileCache, Localizer.String.ModifiedFileCacheDescription + "\n\n" + Constants.App.MemoryAreaSupport.ModifiedFileCache);
                add(Localizer.String.ModifiedPageList, Enums.Memory.Areas.ModifiedPageList, Computer.OperatingSystem.HasModifiedPageList, Localizer.String.ModifiedPageListDescription + "\n\n" + Constants.App.MemoryAreaSupport.ModifiedPageList);
                add(Localizer.String.RegistryCache, Enums.Memory.Areas.RegistryCache, Computer.OperatingSystem.HasRegistryHive, Localizer.String.RegistryCacheDescription + "\n\n" + Constants.App.MemoryAreaSupport.RegistryCache);
                add(Localizer.String.StandbyList, Enums.Memory.Areas.StandbyList, Computer.OperatingSystem.HasStandbyList, Localizer.String.StandbyListDescription + "\n\n" + Constants.App.MemoryAreaSupport.StandbyList);
                add(Localizer.String.StandbyListLowPriority, Enums.Memory.Areas.StandbyListLowPriority, Computer.OperatingSystem.HasStandbyList, Localizer.String.StandbyListLowPriorityDescription + "\n\n" + Constants.App.MemoryAreaSupport.StandbyListLowPriority);
                add(Localizer.String.SystemFileCache, Enums.Memory.Areas.SystemFileCache, Computer.OperatingSystem.HasSystemFileCache, Localizer.String.SystemFileCacheDescription + "\n\n" + Constants.App.MemoryAreaSupport.SystemFileCache);
                add(Localizer.String.WorkingSet, Enums.Memory.Areas.WorkingSet, Computer.OperatingSystem.HasWorkingSet, Localizer.String.WorkingSetDescription + "\n\n" + Constants.App.MemoryAreaSupport.WorkingSet);

                return new ObservableCollection<ObservableItem<bool>>(items.OrderBy(item => item.Name));
            }
        }

        /// <summary>
        /// Gets or sets the memory areas.
        /// </summary>
        /// <value>
        /// The memory areas.
        /// </value>
        public Enums.Memory.Areas MemoryAreas
        {
            get
            {
                if (!Computer.OperatingSystem.HasCombinedPageList)
                    Settings.MemoryAreas &= ~Enums.Memory.Areas.CombinedPageList;

                if (!Computer.OperatingSystem.HasModifiedPageList)
                    Settings.MemoryAreas &= ~Enums.Memory.Areas.ModifiedPageList;

                if (!Computer.OperatingSystem.HasRegistryHive)
                    Settings.MemoryAreas &= ~Enums.Memory.Areas.RegistryCache;

                if (!Computer.OperatingSystem.HasStandbyList)
                {
                    Settings.MemoryAreas &= ~Enums.Memory.Areas.StandbyList;
                    Settings.MemoryAreas &= ~Enums.Memory.Areas.StandbyListLowPriority;
                }

                if (!Computer.OperatingSystem.HasSystemFileCache)
                    Settings.MemoryAreas &= ~Enums.Memory.Areas.SystemFileCache;

                if (!Computer.OperatingSystem.HasWorkingSet)
                    Settings.MemoryAreas &= ~Enums.Memory.Areas.WorkingSet;

                return Settings.MemoryAreas;
            }
            set
            {
                try
                {
                    IsBusy = true;

                    if ((Settings.MemoryAreas & value) != 0)
                        Settings.MemoryAreas &= ~value;
                    else
                        Settings.MemoryAreas |= value;

                    switch (value)
                    {
                        case Enums.Memory.Areas.StandbyList:
                            if ((Settings.MemoryAreas & Enums.Memory.Areas.StandbyListLowPriority) != 0)
                                Settings.MemoryAreas &= ~Enums.Memory.Areas.StandbyListLowPriority;
                            break;

                        case Enums.Memory.Areas.StandbyListLowPriority:
                            if ((Settings.MemoryAreas & Enums.Memory.Areas.StandbyList) != 0)
                                Settings.MemoryAreas &= ~Enums.Memory.Areas.StandbyList;
                            break;
                    }

                    Settings.Save();

                    RaisePropertyChanged();
                    RaisePropertyChanged(() => CanOptimize);
                    RaisePropertyChanged(() => MemoryAreaItems);
                    RaisePropertyChanged(() => MemoryAreasSelectedDescription);
                }
                finally
                {
                    IsBusy = false;
                }
            }
        }

        /// <summary>
        /// Gets how many of the memory areas this system supports are selected, as "N of M selected".
        /// </summary>
        public string MemoryAreasSelectedDescription
        {
            get
            {
                var supported = SupportedMemoryAreas;

                return string.Format(Localizer.Culture, Localizer.String.MemoryAreasSelected, CountAreas(MemoryAreas & supported), CountAreas(supported));
            }
        }

        /// <summary>
        /// Counts the memory areas set in a combination of flags.
        /// </summary>
        /// <param name="areas">The memory areas.</param>
        /// <returns>The number of areas.</returns>
        internal static int CountAreas(Enums.Memory.Areas areas)
        {
            var count = 0;

            for (var value = (int)areas; value != 0; value &= value - 1)
                count++;

            return count;
        }

        /// <summary>
        /// Gets or sets the optimization key.
        /// </summary>
        /// <value>
        /// The optimization key.
        /// </value>
        public Key OptimizationKey
        {
            get { return Settings.OptimizationKey; }
            set
            {
                try
                {
                    IsBusy = true;

                    RegisterOptimizationHotkey(Settings.OptimizationModifiers, value);
                }
                finally
                {
                    IsBusy = false;
                }
            }
        }

        /// <summary>
        /// Gets or sets the optimization modifiers.
        /// </summary>
        /// <value>
        /// The optimization modifiers.
        /// </value>
        public ModifierKeys OptimizationModifiers
        {
            get { return Settings.OptimizationModifiers; }
            set
            {
                try
                {
                    IsBusy = true;

                    RegisterOptimizationHotkey(value, Settings.OptimizationKey);
                }
                finally
                {
                    IsBusy = false;
                }
            }
        }

        /// <summary>
        /// Gets or sets the optimization progress percentage.
        /// </summary>
        /// <value>
        /// The optimization progress percentage.
        /// </value>
        public byte OptimizationProgressPercentage
        {
            get { return field; }
            set
            {
                field = value;
                RaisePropertyChanged();
            }
        }

        /// <summary>
        /// Gets or sets the optimization progress step.
        /// </summary>
        /// <value>
        /// The optimization progress step.
        /// </value>
        public string OptimizationProgressStep
        {
            get { return field; }
            set
            {
                field = value;
                RaisePropertyChanged();
            }
        } = Localizer.String.Optimize;

        /// <summary>
        /// Gets or sets the optimization progress total.
        /// </summary>
        /// <value>
        /// The optimization progress total.
        /// </value>
        public byte OptimizationProgressTotal
        {
            get { return field; }
            set
            {
                field = value;
                RaisePropertyChanged();
            }
        } = byte.MaxValue;

        /// <summary>
        /// Gets or sets the optimization progress value.
        /// </summary>
        /// <value>
        /// The optimization progress value.
        /// </value>
        public byte OptimizationProgressValue
        {
            get { return field; }
            set
            {
                field = value;
                RaisePropertyChanged();
            }
        } = byte.MinValue;

        /// <summary>
        /// Physical Memory Header
        /// </summary>
        public string PhysicalMemoryHeader
        {
            get
            {
                return string.Format(Localizer.Culture, "{0} ({1:0.#} {2})", Localizer.String.PhysicalMemory, Computer.Memory.Physical.Total.Value, Computer.Memory.Physical.Total.Unit);
            }
        }

        /// <summary>
        /// Gets a value indicating whether the selected preset is a user preset, which can be renamed and deleted.
        /// </summary>
        public bool CanEditSelectedPreset
        {
            get
            {
                var preset = SelectedPreset;

                return preset != null && !preset.IsBuiltIn;
            }
        }

        /// <summary>
        /// Gets a value indicating whether the current optimization settings match no preset ("Custom").
        /// </summary>
        public bool IsCustomPreset
        {
            get { return SelectedPreset == null; }
        }

        /// <summary>
        /// Gets or sets the name typed for a new preset or for renaming the selected one. Changing it clears <see cref="PresetNameError" />.
        /// </summary>
        public string NewPresetName
        {
            get { return field; }
            set
            {
                field = value ?? string.Empty;

                RaisePropertyChanged();
                PresetNameError = null;
            }
        } = string.Empty;

        /// <summary>
        /// Gets the message that explains why the typed preset name was refused; <c>null</c> when there is none.
        /// </summary>
        public string PresetNameError
        {
            get { return field; }
            private set
            {
                if (field == value)
                    return;

                field = value;

                RaisePropertyChanged();
            }
        }

        /// <summary>
        /// Gets the built-in presets followed by the user presets.
        /// </summary>
        public ObservableCollection<OptimizationPreset> Presets
        {
            get { return _presets; }
        }

        /// <summary>
        /// Gets the tooltip of the preset selector: the description of the selected built-in preset, or what "Custom" means.
        /// </summary>
        public string PresetToolTip
        {
            get
            {
                var preset = SelectedPreset;

                if (preset == null)
                    return Localizer.String.PresetCustomDescription;

                return preset.Description;
            }
        }

        /// <summary>
        /// Gets or sets the preset that matches the current optimization settings; <c>null</c> when none does ("Custom").
        /// Setting a preset applies and saves its values, so the Windows service, which reloads the settings before every check,
        /// uses them from its next check on. Setting <c>null</c> does nothing.
        /// </summary>
        /// <remarks>
        /// When several presets have the same values, the one applied or saved last is shown.
        /// </remarks>
        public OptimizationPreset SelectedPreset
        {
            get
            {
                var supportedAreas = SupportedMemoryAreas;
                OptimizationPreset match = null;

                foreach (var preset in _presets)
                {
                    if (!preset.MatchesSettings(supportedAreas))
                        continue;

                    if (string.Equals(preset.Name, Settings.Preset, StringComparison.OrdinalIgnoreCase))
                        return preset;

                    if (match == null)
                        match = preset;
                }

                return match;
            }
            set
            {
                if (value == null)
                    return;

                if (value == SelectedPreset && string.Equals(value.Name, Settings.Preset, StringComparison.OrdinalIgnoreCase))
                    return;

                try
                {
                    IsBusy = true;

                    value.ApplyToSettings();
                    Settings.Preset = value.Name;
                    Settings.PresetEdited = false;
                    Settings.Save();

                    _lastAutoOptimizationByInterval = DateTimeOffset.Now;
                    _lastAutoOptimizationByMemoryUsage = DateTimeOffset.Now;

                    RaisePropertyChanged(() => AutoOptimizationInterval);
                    RaisePropertyChanged(() => AutoOptimizationMemoryIntervalDescription);
                    RaisePropertyChanged(() => AutoOptimizationMemoryUsage);
                    RaisePropertyChanged(() => AutoOptimizationMemoryUsageDescription);
                    RaisePropertyChanged(() => CanOptimize);
                    RaisePropertyChanged(() => ExcludeForegroundApp);
                    RaisePropertyChanged(() => MemoryAreas);
                    RaisePropertyChanged(() => MemoryAreaItems);
                    RaisePropertyChanged(() => MemoryAreasSelectedDescription);
                    RaisePropertyChanged(() => Processes);
                    RaisePropertyChanged(() => ProcessExclusionList);
                    RaisePropertyChanged(() => ProcessStartList);
                    RaisePropertyChanged(() => SkipAutoOptimizationOnFullScreen);
                    RaisePropertyChanged(() => StandbyListThreshold);
                    RaisePropertyChanged(() => StandbyListThresholdDescription);
                }
                catch (Exception e)
                {
                    NotificationService.Notify(e.GetMessage());
                    Logger.Error(e);
                }
                finally
                {
                    IsBusy = false;
                }
            }
        }

        /// <summary>
        /// Gets the memory areas this system supports (the others are dropped from the settings by <see cref="MemoryAreas" />).
        /// </summary>
        internal Enums.Memory.Areas SupportedMemoryAreas
        {
            get
            {
                var operatingSystem = Computer.OperatingSystem;
                var areas = Enums.Memory.Areas.None;

                if (operatingSystem.HasCombinedPageList)
                    areas |= Enums.Memory.Areas.CombinedPageList;

                if (operatingSystem.HasModifiedFileCache)
                    areas |= Enums.Memory.Areas.ModifiedFileCache;

                if (operatingSystem.HasModifiedPageList)
                    areas |= Enums.Memory.Areas.ModifiedPageList;

                if (operatingSystem.HasRegistryHive)
                    areas |= Enums.Memory.Areas.RegistryCache;

                if (operatingSystem.HasStandbyList)
                    areas |= Enums.Memory.Areas.StandbyList | Enums.Memory.Areas.StandbyListLowPriority;

                if (operatingSystem.HasSystemFileCache)
                    areas |= Enums.Memory.Areas.SystemFileCache;

                if (operatingSystem.HasWorkingSet)
                    areas |= Enums.Memory.Areas.WorkingSet;

                return areas;
            }
        }

        /// <summary>
        /// Gets the processes.
        /// </summary>
        /// <value>
        /// The processes.
        /// </value>
        public ObservableCollection<string> Processes
        {
            get
            {
                var names = new List<string>();
                var processExclusionList = Settings.ProcessExclusionList; // Snapshot (one copy instead of one per process)
                var allProcesses = Process.GetProcesses();

                try
                {
                    foreach (var process in allProcesses)
                    {
                        if (process == null)
                            continue;

                        string name;

                        try
                        {
                            name = process.ProcessName;
                        }
                        catch (InvalidOperationException)
                        {
                            // The process exited after the snapshot
                            continue;
                        }

                        // Same normalization as the stored exclusion list (keeps inner spaces, e.g. "Code - Insiders")
                        name = Settings.NormalizeProcessName(name);

                        if (string.IsNullOrEmpty(name) || name.Equals(System.IO.Path.GetFileNameWithoutExtension(App.Path), StringComparison.OrdinalIgnoreCase) || processExclusionList.Contains(name))
                            continue;

                        names.Add(name);
                    }
                }
                finally
                {
                    // Every Process holds an OS handle; this getter runs each time the list is refreshed
                    Helper.DisposeProcesses(allProcesses);
                }

                var processes = new ObservableCollection<string>(names.Distinct().OrderBy(name => name));

                if (!processes.Contains(SelectedProcess, StringComparer.OrdinalIgnoreCase))
                    SelectedProcess = processes.FirstOrDefault();

                return processes;
            }
        }

        /// <summary>
        /// Gets or sets the process exclusion list.
        /// </summary>
        /// <value>
        /// The process exclusion list.
        /// </value>
        public ObservableCollection<string> ProcessExclusionList
        {
            get { return new ObservableCollection<string>(Settings.ProcessExclusionList); }
        }

        /// <summary>
        /// Gets the processes that start an automatic optimization when they start.
        /// </summary>
        /// <value>
        /// The process names.
        /// </value>
        public ObservableCollection<string> ProcessStartList
        {
            get { return new ObservableCollection<string>(Settings.ProcessStartList); }
        }

        /// <summary>
        /// Gets or sets a value indicating whether automatic optimizations leave the app in use untouched.
        /// </summary>
        /// <value>
        ///   <c>true</c> to skip the app in use; otherwise, <c>false</c>.
        /// </value>
        public bool ExcludeForegroundApp
        {
            get { return Settings.ExcludeForegroundApp; }
            set
            {
                try
                {
                    IsBusy = true;

                    Settings.ExcludeForegroundApp = value;
                    Settings.Save();

                    RaisePropertyChanged();
                }
                finally
                {
                    IsBusy = false;
                }
            }
        }

        /// <summary>
        /// Gets or sets how long (minutes) an app must have been idle before an automatic optimization trims it (0 = off).
        /// </summary>
        public int AutoOptimizationIdleMinutes
        {
            get { return Settings.AutoOptimizationIdleMinutes; }
            set
            {
                try
                {
                    IsBusy = true;

                    Settings.AutoOptimizationIdleMinutes = Math.Max(0, Math.Min(Settings.MaxAutoOptimizationIdleMinutes, value));
                    Settings.Save();

                    RaisePropertyChanged();
                    RaisePropertyChanged(() => AutoOptimizationIdleMinutesDescription);
                }
                finally
                {
                    IsBusy = false;
                }
            }
        }

        /// <summary>
        /// Gets the automatic optimization idle time description.
        /// </summary>
        public string AutoOptimizationIdleMinutesDescription
        {
            get { return string.Format(Localizer.Culture, Localizer.String.AutoOptimizationIdleMinutes, AutoOptimizationIdleMinutes); }
        }

        /// <summary>
        /// Gets or sets a value indicating whether automatic optimizations skip the areas that can freeze the machine.
        /// </summary>
        public bool AutoOptimizationSafeMode
        {
            get { return Settings.AutoOptimizationSafeMode; }
            set
            {
                try
                {
                    IsBusy = true;

                    Settings.AutoOptimizationSafeMode = value;
                    Settings.Save();

                    RaisePropertyChanged();
                }
                finally
                {
                    IsBusy = false;
                }
            }
        }

        /// <summary>
        /// Gets or sets a value indicating whether the app runs a light maintenance pass while the user is away.
        /// </summary>
        public bool AwayMaintenance
        {
            get { return Settings.AwayMaintenance; }
            set
            {
                try
                {
                    IsBusy = true;

                    Settings.AwayMaintenance = value;
                    Settings.Save();

                    RaisePropertyChanged();
                }
                finally
                {
                    IsBusy = false;
                }
            }
        }

        /// <summary>
        /// Gets or sets how long (minutes) without input counts as away.
        /// </summary>
        public int AwayMaintenanceMinutes
        {
            get { return Settings.AwayMaintenanceMinutes; }
            set
            {
                try
                {
                    IsBusy = true;

                    Settings.AwayMaintenanceMinutes = Math.Max(Settings.MinAwayMaintenanceMinutes, Math.Min(Settings.MaxAwayMaintenanceMinutes, value));
                    Settings.Save();

                    RaisePropertyChanged();
                    RaisePropertyChanged(() => AwayMaintenanceMinutesDescription);
                }
                finally
                {
                    IsBusy = false;
                }
            }
        }

        /// <summary>
        /// Gets the away time description.
        /// </summary>
        public string AwayMaintenanceMinutesDescription
        {
            get { return string.Format(Localizer.Culture, Localizer.String.AwayMaintenanceMinutes, AwayMaintenanceMinutes); }
        }

        /// <summary>
        /// Gets or sets a value indicating whether busy background apps are put in efficiency mode while the user is active.
        /// Turning it off restores every app it demoted.
        /// </summary>
        public bool BackgroundEfficiencyMode
        {
            get { return Settings.BackgroundEfficiencyMode; }
            set
            {
                try
                {
                    IsBusy = true;

                    Settings.BackgroundEfficiencyMode = value;
                    Settings.Save();

                    if (!value && !App.IsWindowMode)
                        BackgroundEfficiency.Current.RestoreAll();

                    RaisePropertyChanged();
                }
                finally
                {
                    IsBusy = false;
                }
            }
        }

        /// <summary>
        /// Gets or sets a value indicating whether [skip automatic optimization while a fullscreen app is running].
        /// </summary>
        /// <value>
        ///   <c>true</c> if [skip automatic optimization while a fullscreen app is running]; otherwise, <c>false</c>.
        /// </value>
        public bool SkipAutoOptimizationOnFullScreen
        {
            get { return Settings.SkipAutoOptimizationOnFullScreen; }
            set
            {
                try
                {
                    IsBusy = true;

                    Settings.SkipAutoOptimizationOnFullScreen = value;
                    Settings.Save();

                    RaisePropertyChanged();
                }
                finally
                {
                    IsBusy = false;
                }
            }
        }

        /// <summary>
        /// Gets or sets the standby list threshold in GB (0 = always).
        /// </summary>
        /// <value>
        /// The standby list threshold in GB.
        /// </value>
        public int StandbyListThreshold
        {
            get { return Settings.StandbyListThreshold; }
            set
            {
                try
                {
                    IsBusy = true;

                    Settings.StandbyListThreshold = Math.Max(0, value);
                    Settings.Save();

                    RaisePropertyChanged();
                    RaisePropertyChanged(() => StandbyListThresholdDescription);
                }
                finally
                {
                    IsBusy = false;
                }
            }
        }

        /// <summary>
        /// Gets the standby list threshold description.
        /// </summary>
        /// <value>
        /// The standby list threshold description.
        /// </value>
        public string StandbyListThresholdDescription
        {
            get { return string.Format(Localizer.Culture, Localizer.String.StandbyListThreshold, StandbyListThreshold); }
        }

        /// <summary>
        /// Gets or sets the theme preference.
        /// </summary>
        /// <value>
        /// The theme preference.
        /// </value>
        public Enums.ThemeMode ThemeMode
        {
            get { return Settings.ThemeMode; }
            set
            {
                try
                {
                    IsBusy = true;

                    Settings.ThemeMode = value;
                    Settings.Save();

                    ThemeManager.Apply(value);

                    RaisePropertyChanged();
                }
                finally
                {
                    IsBusy = false;
                }
            }
        }

        /// <summary>
        /// Gets the theme preferences (value and localized name).
        /// The list instance never changes: a new list would reset the selection when the language changes.
        /// </summary>
        /// <value>
        /// The theme preferences.
        /// </value>
        public ObservableCollection<LocalizedOption<Enums.ThemeMode>> ThemeModes
        {
            get
            {
                foreach (var option in _themeModes)
                {
                    option.Name = option.Value switch
                    {
                        Enums.ThemeMode.Dark => Localizer.String.ThemeDark,
                        Enums.ThemeMode.Light => Localizer.String.ThemeLight,
                        _ => Localizer.String.ThemeSystem,
                    };
                }

                return _themeModes;
            }
        }

        /// <summary>
        /// Gets or sets a value indicating whether [run on low priority].
        /// </summary>
        /// <value>
        ///   <c>true</c> if [run on low priority]; otherwise, <c>false</c>.
        /// </value>
        public bool RunOnLowPriority
        {
            get { return Settings.RunOnPriority == Enums.Priority.Low; }
            set
            {
                try
                {
                    IsBusy = true;

                    var priority = value ? Enums.Priority.Low : Enums.Priority.Normal;

                    App.SetPriority(priority);

                    Settings.RunOnPriority = priority;
                    Settings.Save();

                    RaisePropertyChanged();
                }
                finally
                {
                    IsBusy = false;
                }
            }
        }

        /// <summary>
        /// Gets or sets a value indicating whether [run on startup].
        /// </summary>
        /// <value>
        ///   <c>true</c> if [run on startup]; otherwise, <c>false</c>.
        /// </value>
        public bool RunOnStartup
        {
            get { return Settings.RunOnStartup; }
            set
            {
                try
                {
                    IsBusy = true;

                    App.RunOnStartup(value);

                    Settings.RunOnStartup = value;
                    Settings.Save();

                    RaisePropertyChanged();
                }
                finally
                {
                    IsBusy = false;
                }
            }
        }

        /// <summary>
        /// Gets or sets the selected process.
        /// </summary>
        /// <value>
        /// The selected process.
        /// </value>
        public string SelectedProcess
        {
            get { return field; }
            set
            {
                field = value;
                RaisePropertyChanged();
            }
        }

        /// <summary>
        /// Gets or sets the index of the main window tab that is open; it is saved so the window opens on it next time.
        /// </summary>
        public int SelectedTab
        {
            get { return Settings.SelectedTab is >= 0 and < TabCount ? Settings.SelectedTab : 0; }
            set
            {
                if (value is < 0 or >= TabCount || value == Settings.SelectedTab)
                    return;

                Settings.SelectedTab = value;
                Settings.Save();

                RaisePropertyChanged();
            }
        }

        /// <summary>
        /// Gets the setting items.
        /// </summary>
        /// <value>
        /// The setting items.
        /// </value>
        public ObservableCollection<ObservableItem<bool>> SettingItems
        {
            get
            {
                return new ObservableCollection<ObservableItem<bool>>
                (
                    new List<ObservableItem<bool>>
                    {
                       new ObservableItem<bool>(Localizer.String.AlwaysOnTop, () => AlwaysOnTop, value => AlwaysOnTop = value),
                       new ObservableItem<bool>(Localizer.String.AutoUpdate, () => AutoUpdate, value => AutoUpdate = value, Helper.IsAutoUpdateSupported),
                       new ObservableItem<bool>(Localizer.String.CloseAfterOptimization, () => CloseAfterOptimization, value => CloseAfterOptimization = value),
                       new ObservableItem<bool>(Localizer.String.CloseToTheNotificationArea, () => CloseToTheNotificationArea, value => CloseToTheNotificationArea = value),
                       new ObservableItem<bool>(Localizer.String.CreateStartMenuShortcut, () => CreateStartMenuShortcut, value => CreateStartMenuShortcut = value),
                       new ObservableItem<bool>(Localizer.String.RunOnLowPriority, () => RunOnLowPriority, value => RunOnLowPriority = value),
                       new ObservableItem<bool>(Localizer.String.RunOnStartup, () => RunOnStartup, value => RunOnStartup = value),
                       new ObservableItem<bool>(Localizer.String.ShowOptimizationNotifications, () => ShowOptimizationNotifications, value => ShowOptimizationNotifications = value),
                       new ObservableItem<bool>(Localizer.String.ShowVirtualMemory, () => ShowVirtualMemory, value => ShowVirtualMemory = value),
                       new ObservableItem<bool>(Localizer.String.StartMinimized, () => StartMinimized, value => StartMinimized = value)
                    }
                    .OrderBy(item => item.Name)
                );
            }
        }

        /// <summary>
        /// Gets or sets a value indicating whether [show optimization notifications].
        /// </summary>
        /// <value>
        ///   <c>true</c> if [show optimization notifications]; otherwise, <c>false</c>.
        /// </value>
        public bool ShowOptimizationNotifications
        {
            get { return Settings.ShowOptimizationNotifications; }
            set
            {
                try
                {
                    IsBusy = true;

                    Settings.ShowOptimizationNotifications = value;
                    Settings.Save();

                    RaisePropertyChanged();
                }
                finally
                {
                    IsBusy = false;
                }
            }
        }

        /// <summary>
        /// Gets or sets a value indicating whether [show virtual memory].
        /// </summary>
        /// <value>
        ///   <c>true</c> if [show virtual memory]; otherwise, <c>false</c>.
        /// </value>
        public bool ShowVirtualMemory
        {
            get { return Settings.ShowVirtualMemory; }
            set
            {
                try
                {
                    IsBusy = true;

                    Settings.ShowVirtualMemory = value;
                    Settings.Save();

                    NotificationService.Update(Computer.Memory, IsOptimizationRunning);

                    RaisePropertyChanged();
                }
                finally
                {
                    IsBusy = false;
                }
            }
        }

        /// <summary>
        /// Gets or sets a value indicating whether [start minimized].
        /// </summary>
        /// <value>
        ///   <c>true</c> if [start minimized]; otherwise, <c>false</c>.
        /// </value>
        public bool StartMinimized
        {
            get { return Settings.StartMinimized; }
            set
            {
                try
                {
                    IsBusy = true;

                    Settings.StartMinimized = value;
                    Settings.Save();

                    RaisePropertyChanged();
                }
                finally
                {
                    IsBusy = false;
                }
            }
        }

        /// <summary>
        /// Gets or sets a value indicating can [use hotkey].
        /// </summary>
        /// <value>
        ///   <c>true</c> if [use hotkey]; otherwise, <c>false</c>.
        /// </value>
        public bool UseHotkey
        {
            get { return Settings.UseHotkey; }
            set
            {
                try
                {
                    IsBusy = true;

                    Settings.UseHotkey = value;
                    Settings.Save();

                    if (value)
                        RegisterOptimizationHotkey(Settings.OptimizationModifiers, Settings.OptimizationKey);
                    else
                        UnregisterOptimizationHotkey();

                    RaisePropertyChanged();
                }
                finally
                {
                    IsBusy = false;
                }
            }
        }

        /// <summary>
        /// Gets the title.
        /// </summary>
        public string Title
        {
            get
            {
                var beta = App.IsInDebugMode ? "\u200E‎ (BETA)\u200E" : null;
                var version = App.IsInDesignMode ? Assembly.GetExecutingAssembly().GetName().Version : App.Version;

                return CompactMode
                    ? string.Format(Localizer.Culture, "{0}{1}", Constants.App.Title, beta)
                    : string.Format(Localizer.Culture, "{0} {1}{2}", Constants.App.Title, string.Format(Localizer.Culture, Constants.App.VersionFormat, version.Major, version.Minor, version.Build), beta);
            }
        }

        /// <summary>
        /// Gets or sets the color of the tray icon background.
        /// </summary>
        /// <value>
        /// The color of the tray icon background.
        /// </value>
        public Color TrayIconBackgroundColor
        {
            get { return ToMediaColor(Settings.TrayIconBackgroundColor, DefaultTrayIconBackgroundColor); }
            set
            {
                if (value == TrayIconBackgroundColor)
                    return;

                Settings.TrayIconBackgroundColor = ToDrawingBrush(value);
                Settings.Save();

                NotificationService.Update(Computer.Memory, IsOptimizationRunning);

                RaisePropertyChanged();
            }
        }

        /// <summary>
        /// Gets or sets the color of the tray icon on the danger level.
        /// </summary>
        /// <value>
        /// The color of the tray icon on the danger level.
        /// </value>
        public Color TrayIconDangerColor
        {
            get { return ToMediaColor(Settings.TrayIconDangerColor, DefaultTrayIconDangerColor); }
            set
            {
                if (value == TrayIconDangerColor)
                    return;

                Settings.TrayIconDangerColor = ToDrawingBrush(value);
                Settings.Save();

                NotificationService.Update(Computer.Memory, IsOptimizationRunning);

                RaisePropertyChanged();
            }
        }

        /// <summary>
        /// Gets or sets the tray icon danger level value.
        /// </summary>
        /// <value>
        /// The tray icon danger level value.
        /// </value>
        public byte TrayIconDangerLevel
        {
            get { return Settings.TrayIconDangerLevel; }
            set
            {
                try
                {
                    IsBusy = true;

                    Settings.TrayIconDangerLevel = value;
                    Settings.Save();

                    NotificationService.Update(Computer.Memory, IsOptimizationRunning);

                    RaisePropertyChanged();
                }
                finally
                {
                    IsBusy = false;
                }
            }
        }

        /// <summary>
        /// Gets or sets a value indicating whether [tray icon optimize on middle mouse click].
        /// </summary>
        /// <value>
        ///   <c>true</c> if [tray icon optimize on middle mouse click]; otherwise, <c>false</c>.
        /// </value>
        public bool TrayIconOptimizeOnMiddleMouseClick
        {
            get { return Settings.TrayIconOptimizeOnMiddleMouseClick; }
            set
            {
                try
                {
                    IsBusy = true;

                    Settings.TrayIconOptimizeOnMiddleMouseClick = value;
                    Settings.Save();

                    RaisePropertyChanged();
                }
                finally
                {
                    IsBusy = false;
                }
            }
        }

        /// <summary>
        /// Gets or sets the color of the tray icon optimizing.
        /// </summary>
        /// <value>
        /// The color of the tray icon optimizing.
        /// </value>
        public Color TrayIconOptimizingColor
        {
            get { return ToMediaColor(Settings.TrayIconOptimizingColor, DefaultTrayIconOptimizingColor); }
            set
            {
                if (value == TrayIconOptimizingColor)
                    return;

                Settings.TrayIconOptimizingColor = ToDrawingBrush(value);
                Settings.Save();

                NotificationService.Update(Computer.Memory, IsOptimizationRunning);

                RaisePropertyChanged();
            }
        }

        /// <summary>
        /// Gets the tray icon items.
        /// </summary>
        /// <value>
        /// The tray icon items.
        /// </value>
        public ObservableCollection<ObservableItem<bool>> TrayIconItems
        {
            get
            {
                if (_trayIconItems == null)
                {
                    _trayIconItems = new ObservableCollection<ObservableItem<bool>>
                    (
                        new List<ObservableItem<bool>>
                        {
                            new ObservableItem<bool>(Localizer.String.OptimizeOnMiddleMouseClick, () => TrayIconOptimizeOnMiddleMouseClick, value => TrayIconOptimizeOnMiddleMouseClick = value),
                            new ObservableItem<bool>(Localizer.String.ShowMemoryUsage, () => TrayIconShowMemoryUsage, value => TrayIconShowMemoryUsage = value),
                            new ObservableItem<bool>(Localizer.String.UseTransparentBackground, () => TrayIconUseTransparentBackground, value => TrayIconUseTransparentBackground = value, TrayIconShowMemoryUsage)
                        }
                    );
                }
                return _trayIconItems;
            }
        }

        /// <summary>
        /// Gets or sets a value indicating whether [tray icon show memory usage].
        /// </summary>
        /// <value>
        ///   <c>true</c> if [tray icon show memory usage]; otherwise, <c>false</c>.
        /// </value>
        public bool TrayIconShowMemoryUsage
        {
            get { return Settings.TrayIconShowMemoryUsage; }
            set
            {
                try
                {
                    IsBusy = true;

                    Settings.TrayIconShowMemoryUsage = value;
                    Settings.Save();

                    NotificationService.Update(Computer.Memory, IsOptimizationRunning);

                    RaisePropertyChanged();

                    var useTransparentBackgroundItem = TrayIconItems.FirstOrDefault(item => item.Name == Localizer.String.UseTransparentBackground);

                    if (useTransparentBackgroundItem != null)
                        useTransparentBackgroundItem.IsEnabled = value;
                }
                finally
                {
                    IsBusy = false;
                }
            }
        }

        /// <summary>
        /// Gets or sets the color of the tray icon text.
        /// </summary>
        /// <value>
        /// The color of the tray icon text.
        /// </value>
        public Color TrayIconTextColor
        {
            get { return ToMediaColor(Settings.TrayIconTextColor, DefaultTrayIconTextColor); }
            set
            {
                if (value == TrayIconTextColor)
                    return;

                Settings.TrayIconTextColor = ToDrawingBrush(value);
                Settings.Save();

                NotificationService.Update(Computer.Memory, IsOptimizationRunning);

                RaisePropertyChanged();
            }
        }

        /// <summary>
        /// Gets or sets a value indicating whether [tray icon use transparent background].
        /// </summary>
        /// <value>
        ///   <c>true</c> if [tray icon use transparent background]; otherwise, <c>false</c>.
        /// </value>
        public bool TrayIconUseTransparentBackground
        {
            get { return Settings.TrayIconUseTransparentBackground; }
            set
            {
                try
                {
                    IsBusy = true;

                    Settings.TrayIconUseTransparentBackground = value;
                    Settings.Save();

                    NotificationService.Update(Computer.Memory, IsOptimizationRunning);

                    RaisePropertyChanged();
                }
                finally
                {
                    IsBusy = false;
                }
            }
        }

        /// <summary>
        /// Gets or sets the color of the tray icon on the warning level.
        /// </summary>
        /// <value>
        /// The color of the tray icon on the warning level.
        /// </value>
        public Color TrayIconWarningColor
        {
            get { return ToMediaColor(Settings.TrayIconWarningColor, DefaultTrayIconWarningColor); }
            set
            {
                if (value == TrayIconWarningColor)
                    return;

                Settings.TrayIconWarningColor = ToDrawingBrush(value);
                Settings.Save();

                NotificationService.Update(Computer.Memory, IsOptimizationRunning);

                RaisePropertyChanged();
            }
        }

        /// <summary>
        /// Converts a WPF color to the opaque brush the settings and the tray icon use.
        /// </summary>
        /// <param name="color">The color; its alpha channel is ignored.</param>
        /// <returns>An opaque solid brush.</returns>
        private static System.Drawing.Brush ToDrawingBrush(Color color)
        {
            return new System.Drawing.SolidBrush(System.Drawing.Color.FromArgb(255, color.R, color.G, color.B));
        }

        /// <summary>
        /// Converts a stored tray icon brush to an opaque WPF color.
        /// </summary>
        /// <param name="brush">The stored brush.</param>
        /// <param name="fallback">The color used when the brush is not a solid color.</param>
        /// <returns>The opaque color.</returns>
        private static Color ToMediaColor(System.Drawing.Brush brush, Color fallback)
        {
            return brush is System.Drawing.SolidBrush solid ? Color.FromRgb(solid.Color.R, solid.Color.G, solid.Color.B) : fallback;
        }

        /// <summary>
        /// Gets or sets the tray icon warning level value.
        /// </summary>
        /// <value>
        /// The tray icon warning level value.
        /// </value>
        public byte TrayIconWarningLevel
        {
            get { return Settings.TrayIconWarningLevel; }
            set
            {
                try
                {
                    IsBusy = true;

                    Settings.TrayIconWarningLevel = value;
                    Settings.Save();

                    NotificationService.Update(Computer.Memory, IsOptimizationRunning);

                    RaisePropertyChanged();
                }
                finally
                {
                    IsBusy = false;
                }
            }
        }

        /// <summary>
        /// Virtual Memory Header
        /// </summary>
        public string VirtualMemoryHeader
        {
            get
            {
                return string.Format(Localizer.Culture, "{0} ({1:0.#} {2})", Localizer.String.VirtualMemory, Computer.Memory.Virtual.Total.Value, Computer.Memory.Virtual.Total.Unit);
            }
        }

        #endregion

        #region IDisposable

        /// <summary>
        /// Performs application-defined tasks associated with freeing, releasing, or resetting unmanaged resources.
        /// </summary>
        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        /// <summary>
        /// Releases unmanaged and - optionally - managed resources.
        /// </summary>
        /// <param name="disposing"><c>true</c> to release both managed and unmanaged resources; <c>false</c> to release only unmanaged resources.</param>
        protected virtual void Dispose(bool disposing)
        {
            if (disposing)
            {
                AutoOptimizationPause.Changed -= OnPauseChanged;
                DisposeApps();

                // Give back what the efficiency mode took from other apps, and demote nothing more (the app exits)
                if (!App.IsWindowMode) BackgroundEfficiency.Current.RestoreAll(true);

                if (NotificationService != null)
                    NotificationService.OptimizeRequested -= OnOptimizeRequested;

                if (_cancellationTokenSource != null)
                {
                    try
                    {
                        _cancellationTokenSource.Cancel();
                    }
                    catch
                    {
                        // ignored
                    }

                    // The monitor loops wake up on Cancel() and treat a disposed token source as cancellation
                    try
                    {
                        _cancellationTokenSource.Dispose();
                    }
                    catch
                    {
                        // ignored
                    }
                }

                if (_hotKeyService != null)
                {
                    try
                    {
                        _hotKeyService.Dispose();
                    }
                    catch
                    {
                        // ignored
                    }
                }

                // Stop following the Windows theme
                try
                {
                    ThemeManager.ThemeChanged -= OnThemeChanged;
                    ThemeManager.Cleanup();
                }
                catch
                {
                    // ignored
                }
            }
        }

        #endregion

        #region Commands

        /// <summary>
        /// Gets the add process to exclusion list.
        /// </summary>
        /// <value>
        /// The add process to exclusion list.
        /// </value>
        public ICommand AddProcessToExclusionListCommand { get; private set; }

        /// <summary>
        /// Gets the command that adds a process to the list of processes that start an automatic optimization.
        /// </summary>
        public ICommand AddProcessToStartListCommand { get; private set; }

        /// <summary>
        /// Gets the command that removes a process from the list of processes that start an automatic optimization.
        /// </summary>
        public ICommand RemoveProcessFromStartListCommand { get; private set; }

        /// <summary>
        /// Gets the optimize command.
        /// </summary>
        /// <value>
        /// The optimize command.
        /// </value>
        public ICommand OptimizeCommand { get; private set; }

        /// <summary>
        /// Gets the remove process from exclusion list command.
        /// </summary>
        /// <value>
        /// The remove process from exclusion list command.
        /// </value>
        public ICommand RemoveProcessFromExclusionListCommand { get; private set; }

        /// <summary>
        /// Gets the reset settings to default configuration command.
        /// </summary>
        /// <value>
        /// The reset settings to default configuration command.
        /// </value>
        public ICommand ResetSettingsToDefaultConfigurationCommand { get; private set; }

        /// <summary>
        /// Gets the command that deletes the selected user preset. The settings keep their values.
        /// </summary>
        public ICommand DeletePresetCommand { get; private set; }

        /// <summary>
        /// Gets the command that renames the selected user preset to <see cref="NewPresetName" />.
        /// </summary>
        public ICommand RenamePresetCommand { get; private set; }

        /// <summary>
        /// Gets the command that saves the current optimization settings as a new preset named <see cref="NewPresetName" />.
        /// </summary>
        public ICommand SavePresetCommand { get; private set; }

        /// <summary>
        /// Gets the command that pauses the automatic optimization for 1 hour, or resumes it when it is paused.
        /// </summary>
        public ICommand TogglePauseCommand { get; private set; }

        /// <summary>
        /// Gets a value indicating whether the automatic optimization is paused.
        /// </summary>
        public bool IsAutoOptimizationPaused
        {
            get { return _pausedUntilUtc.HasValue; }
        }

        /// <summary>
        /// Gets the text that says until when the automatic optimization is paused; empty when it is not.
        /// </summary>
        public string AutoOptimizationPausedText
        {
            get
            {
                if (!_pausedUntilUtc.HasValue)
                    return string.Empty;

                return string.Format(Localizer.Culture, Localizer.String.AutoOptimizationPausedUntil, AutoOptimizationPause.FormatUntil(_pausedUntilUtc.Value.ToLocalTime(), DateTime.Now, Localizer.Culture));
            }
        }

        /// <summary>
        /// Gets the text of the button that pauses or resumes the automatic optimization.
        /// </summary>
        public string PauseToggleText
        {
            get { return _pausedUntilUtc.HasValue ? Localizer.String.ResumeAutoOptimization : Localizer.String.PauseForOneHour; }
        }

        #endregion

        #region Actions

        /// <summary>
        /// Occurs when [on add process to exclusion list command completed].
        /// </summary>
        public event Action OnAddProcessToExclusionListCommandCompleted;

        /// <summary>
        /// Occurs when [on language change completed].
        /// </summary>
        public event Action OnLanguageChangeCompleted;

        /// <summary>
        /// Occurs when [on optimize command completed].
        /// </summary>
        public event Action OnOptimizeCommandCompleted;

        /// <summary>
        /// Occurs when [on remove process from exclusion list command completed].
        /// </summary>
        public event Action OnRemoveProcessFromExclusionListCommandCompleted;

        #endregion

        #region Methods

        /// <summary>
        /// Optimizes when the user asks for it from the notification area menu.
        /// </summary>
        /// <param name="sender">The sender.</param>
        /// <param name="e">The <see cref="EventArgs" /> instance containing the event data.</param>
        private void OnOptimizeRequested(object sender, EventArgs e)
        {
            if (OptimizeCommand.CanExecute(null))
                OptimizeCommand.Execute(null);
        }

        /// <summary>
        /// Applies the font size to the application resources.
        /// </summary>
        /// <param name="fontSize">The font size.</param>
        private static void ApplyFontSize(double fontSize)
        {
            var application = WpfApplication.Current;

            if (application == null)
                return;

            application.Dispatcher.Invoke((Action)(() =>
            {
                application.Resources["FontSize"] = fontSize;

                if (fontSize > 0 && !double.IsInfinity(fontSize))
                    TypeScale.Apply(application.Resources, fontSize);
            }));
        }

        /// <summary>
        /// Adds the process to exclusion list.
        /// </summary>
        /// <param name="process">The process.</param>
        private void AddProcessToExclusionList(string process)
        {
            try
            {
                IsBusy = true;

                // Normalized the same way as on load, so the list does not change after a restart
                if (Settings.AddToProcessExclusionList(process))
                {
                    Settings.Save();

                    RaisePropertyChanged(() => Processes);
                    RaisePropertyChanged(() => ProcessExclusionList);

                    if (OnAddProcessToExclusionListCommandCompleted != null && WpfApplication.Current != null)
                    {
                        WpfApplication.Current.Dispatcher.Invoke((Action)delegate
                        {
                            OnAddProcessToExclusionListCommandCompleted();
                        });
                    }
                }
            }
            finally
            {
                IsBusy = false;
            }
        }

        /// <summary>
        /// Monitor App Resources
        /// </summary>
        private void MonitorApp()
        {
            CancellationToken token;

            // The token source may already be disposed if the app closes before this thread starts
            try
            {
                token = _cancellationTokenSource.Token;
            }
            catch (ObjectDisposedException)
            {
                return;
            }

            // The low memory signal of Windows: an automatic run by memory usage is considered at once instead of at the next check
            using var pressureSignal = MemoryPressureSignal.Create();

            while (!token.IsCancellationRequested)
            {
                // Delay (always waits, so a busy app never makes this loop spin)
                if (pressureSignal.WaitForPeriod(token, TimeSpan.FromMinutes(1), OnLowMemorySignal))
                    break;

                try
                {
                    // Check if it's busy
                    if (IsBusy)
                        continue;

                    // Update app
                    Updater.Update();

                    // App priority
                    App.SetPriority(Settings.RunOnPriority);

                    // Auto Optimization
                    // The Windows service already optimizes automatically (same settings), so the app must not do it twice
                    // A stopped or disabled service does not optimize, so the app keeps doing it in that case
                    // The tray (window mode) optimizes automatically itself and tells the service
                    if (App.IsWindowMode || WinService.Status == Enums.ServiceStatus.Running)
                    {
                        // The service runs in session 0 and cannot see the user's fullscreen apps, so the app tells it
                        if (!App.IsWindowMode)
                            OptimizationPolicy.PublishUserBusy();

                        RefreshPauseState();
                        continue;
                    }

                    // The pause may have ended or been changed by /Pause or /Resume
                    RefreshPauseState();

                    CheckAutoOptimization(false);
                }
                catch (Exception e)
                {
                    Logger.Debug(e);
                }
            }
        }

        /// <summary>
        /// Starts the automatic optimization that is due, if any (interval, memory usage or a watched app started).
        /// </summary>
        /// <param name="lowMemorySignaled">Whether Windows signaled low memory.</param>
        private void CheckAutoOptimization(bool lowMemorySignaled)
        {
            lock (_lockObject)
            {
                if (AutoOptimizationPause.IsPaused())
                {
                    // Read the started apps anyway, so they do not trigger an optimization when it resumes
                    _processStartMonitor.Check();
                }
                else if (CanOptimize)
                {
                    // Interval | Memory usage (same policy as the Windows service)
                    var reason = OptimizationPolicy.GetDueReason(Computer.Memory, _lastAutoOptimizationByInterval, _lastAutoOptimizationByMemoryUsage, lowMemorySignaled);

                    // A watched app started
                    if (!reason.HasValue && _processStartMonitor.Check() != null)
                        reason = Enums.Memory.Optimization.Reason.ProcessStart;

                    // Only move the timestamp when the optimization really started (it is ignored while another one runs)
                    if (reason.HasValue && OptimizeAsync(reason.Value))
                    {
                        if (reason.Value == Enums.Memory.Optimization.Reason.Schedule)
                            _lastAutoOptimizationByInterval = DateTimeOffset.Now;
                        else if (reason.Value == Enums.Memory.Optimization.Reason.LowMemory)
                            _lastAutoOptimizationByMemoryUsage = DateTimeOffset.Now;
                    }
                }
            }
        }

        /// <summary>
        /// Windows signaled low memory (polled every second while it lasts): starts the automatic optimization now when it is due,
        /// with the usual cooldown, back-off, pause and fullscreen rules. Nothing else runs on this path (no started apps check and no
        /// property changes) unless an optimization starts.
        /// </summary>
        private void OnLowMemorySignal()
        {
            var nowUtc = DateTime.UtcNow;

            // The signal stays on while memory is low: no run can be due during the effective cooldown or the pause
            if (!MemoryPressureSignal.ShouldEvaluate(_lastPressureEvaluationUtc, nowUtc, Settings.AutoOptimizationMemoryUsage, _lastAutoOptimizationByMemoryUsage, DateTimeOffset.Now, OptimizationPolicy.LowGainRuns, MemoryPressureSignal.IsSeverePressure, AutoOptimizationPause.IsPaused))
                return;

            _lastPressureEvaluationUtc = nowUtc;

            // The tray (window mode) handles the signal itself
            if (App.IsWindowMode || IsBusy || !CanOptimize || WinService.Status == Enums.ServiceStatus.Running)
                return;

            lock (_lockObject)
            {
                // Fresh numbers: the monitor refreshes them only every few seconds
                var memory = _computerService.Memory;
                var reason = OptimizationPolicy.GetDueReason(memory, _lastAutoOptimizationByInterval, _lastAutoOptimizationByMemoryUsage, true);

                if (!reason.HasValue)
                    return;

                Logger.Debug("Windows signaled low memory: automatic optimization now");

                Computer.Memory = memory;

                // Only move the timestamp when the optimization really started (it is ignored while another one runs)
                if (!OptimizeAsync(reason.Value))
                    return;

                if (reason.Value == Enums.Memory.Optimization.Reason.Schedule)
                    _lastAutoOptimizationByInterval = DateTimeOffset.Now;
                else
                    _lastAutoOptimizationByMemoryUsage = DateTimeOffset.Now;
            }

            RaisePropertyChanged(() => Computer);
        }

        /// <summary>
        /// Monitor Background Tasks
        /// </summary>
        private void MonitorAsync()
        {
            // Monitor App Resources
            try
            {
                ThreadPool.QueueUserWorkItem(_ => MonitorApp());
            }
            catch (Exception e)
            {
                Logger.Error(e);
            }

            // Monitor Computer Resources
            try
            {
                ThreadPool.QueueUserWorkItem(_ => MonitorComputer());
            }
            catch (Exception e)
            {
                Logger.Error(e);
            }
        }

        /// <summary>
        /// Monitor Computer Resources
        /// </summary>
        private void MonitorComputer()
        {
            // App priority
            App.SetPriority(Settings.RunOnPriority);

            CancellationToken token;

            // The token source may already be disposed if the app closes before this thread starts
            try
            {
                token = _cancellationTokenSource.Token;
            }
            catch (ObjectDisposedException)
            {
                return;
            }

            while (!token.IsCancellationRequested)
            {
                try
                {
                    // Process activity (idle time, recent foreground apps) and hard page faults for automatic optimizations.
                    // Sampled even while busy, so an optimization does not look like activity; both fail silently.
                    var processes = ProcessSnapshot.Take();

                    ProcessActivityTracker.Current.Sample(processes);
                    HardFaultMonitor.Sample();

                    // Busy background apps in efficiency mode while the user is active (app only; the tray does it in window mode)
                    if (!App.IsWindowMode)
                        UpdateBackgroundEfficiency(processes);

                    // Skip the refresh while busy, but still wait below (no busy-spin)
                    if (!IsBusy)
                    {
                        lock (_lockObject)
                        {
                            // Update memory info
                            Computer.Memory = _computerService.Memory;

                            RaisePropertyChanged(() => Computer);
                            RaisePropertyChanged(() => VirtualMemoryHeader);

                            NotificationService.Update(Computer.Memory, IsOptimizationRunning);
                        }

                        // Estimate and system status (only while the window shows them)
                        RefreshAppsData();

                        // Away-time maintenance (app only: the service cannot see the user's input; the tray does it in window mode)
                        if (!App.IsWindowMode)
                            CheckAwayMaintenance(token);
                        else
                            ShowTrayResult();
                    }
                }
                catch (Exception e)
                {
                    Logger.Debug(e);
                }

                // Delay
                if (WaitForCancellation(5000, token))
                    break;
            }
        }

        /// <summary>
        /// Window mode: shows the optimizations the tray ran by itself as this window shows its own (the last result and the
        /// in-window notification). The result the tray had when the window opened is shown without a notification.
        /// </summary>
        private void ShowTrayResult()
        {
            var result = EngineClient.GetLastResult();

            // No result yet: the next one (numbered from 1) is new
            if (!result.HasValue)
            {
                _lastTrayResult ??= 0;
                return;
            }

            if (result.Value.Number == _lastTrayResult)
                return;

            var isNew = _lastTrayResult.HasValue;

            _lastTrayResult = result.Value.Number;
            LastOptimization = string.Format(Localizer.Culture, "{1} ({2:t}){0}{3}", Environment.NewLine, Localizer.String.MemoryOptimized, result.Value.Time, result.Value.Details);

            if (isNew)
                NotificationService.Notify(result.Value.Details, Localizer.String.MemoryOptimized, windowOnly: true);
        }

        /// <summary>
        /// Demotes the busy background apps and restores the ones that calmed down or came into use (<see cref="BackgroundEfficiency" />).
        /// When the mode is off it only restores what is still demoted.
        /// </summary>
        /// <param name="processes">The running processes.</param>
        private static void UpdateBackgroundEfficiency(IList<ProcessEntry> processes)
        {
            try
            {
                var efficiency = BackgroundEfficiency.Current;
                var enabled = Settings.BackgroundEfficiencyMode;

                if (!enabled && efficiency.DemotedCount == 0)
                    return;

                var now = DateTime.UtcNow;
                int ownProcessId;

                using (var current = Process.GetCurrentProcess())
                    ownProcessId = current.Id;

                efficiency.Update
                (
                    processes,
                    now,
                    enabled,
                    BackgroundEfficiencyPolicy.IsUserActive(UserInput.GetIdleTime()),
                    () => ProcessProtection.GetInUseProcessIds(processes, ProcessActivityTracker.Current, now),
                    ComputerService.GetProcessExclusionListSnapshot(),
                    ProcessProtection.GetOwnSessionId(),
                    ownProcessId,
                    Environment.ProcessorCount
                );
            }
            catch (Exception e)
            {
                Logger.Debug(e);
            }
        }

        /// <summary>
        /// Starts an away-time maintenance pass when it is due (<see cref="AwayMaintenancePolicy" />). The pass stops as soon as the user
        /// gives input, and the next one waits for the cooldown even if this one was interrupted.
        /// </summary>
        /// <param name="appToken">The app's cancellation token (the pass also stops when the app closes).</param>
        private void CheckAwayMaintenance(CancellationToken appToken)
        {
            if (!Settings.AwayMaintenance || IsBusy)
                return;

            var lastInputTick = UserInput.GetLastInputTick();

            if (!lastInputTick.HasValue)
                return;

            var nowUtc = DateTime.UtcNow;
            var idle = UserInput.ComputeIdleTime(lastInputTick.Value, unchecked((uint)Environment.TickCount));
            var memory = Computer.Memory;

            // The cheap checks first; the pause (registry) and the fullscreen state only when the rest says it is due
            if (!AwayMaintenancePolicy.IsDue(true, false, false, idle, Settings.AwayMaintenanceMinutes, memory.Physical.Free.Percentage, memory.Virtual.Used.Percentage, Settings.AutoOptimizationMemoryUsage, _lastAwayMaintenanceUtc, nowUtc))
                return;

            if (!AwayMaintenancePolicy.IsDue(true, AutoOptimizationPause.IsPaused(), OptimizationPolicy.IsUserBusy(), idle, Settings.AwayMaintenanceMinutes, memory.Physical.Free.Percentage, memory.Virtual.Used.Percentage, Settings.AutoOptimizationMemoryUsage, _lastAwayMaintenanceUtc, nowUtc))
                return;

            if (!AwayMaintenancePolicy.CanStart(IsOptimizationRunning, () => WinService.Status == Enums.ServiceStatus.Running))
                return;

            var operatingSystem = Computer.OperatingSystem;
            var areas = AwayMaintenancePolicy.GetAreas
            (
                operatingSystem.HasWorkingSet,
                operatingSystem.HasStandbyList,
                operatingSystem.HasCombinedPageList,
                OptimizationPolicy.ShouldDeferWorkingSet(HardFaultMonitor.GetPagesReadPerSecond(), memory),
                Settings.AutoOptimizationSafeMode
            );

            if (!OptimizationPolicy.HasWorkToDo(areas))
                return;

            CancellationTokenSource cancellation;

            try
            {
                cancellation = CancellationTokenSource.CreateLinkedTokenSource(appToken);
            }
            catch (ObjectDisposedException)
            {
                return;
            }

            var watcher = new AwayInputWatcher(lastInputTick.Value, cancellation, UserInput.GetLastInputTick);

            Action completed = () =>
            {
                watcher.Dispose();
                cancellation.Dispose();
            };

            if (!OptimizeAsync(Enums.Memory.Optimization.Reason.Away, areas, cancellation.Token, completed))
            {
                completed();
                return;
            }

            // Also after an interrupted pass: the cooldown counts from the start
            _lastAwayMaintenanceUtc = nowUtc;

            Logger.Debug(string.Format(CultureInfo.InvariantCulture, "Away-time maintenance: away for {0:0} min, {1}% free, {2}% commit: {3}", idle.TotalMinutes, memory.Physical.Free.Percentage, memory.Virtual.Used.Percentage, areas));
        }

        /// <summary>
        /// Waits for the specified time or until cancellation is requested.
        /// </summary>
        /// <param name="millisecondsTimeout">The time to wait, in milliseconds.</param>
        /// <param name="token">The cancellation token.</param>
        /// <returns><c>true</c> if cancellation was requested (or the token source was disposed); otherwise, <c>false</c>.</returns>
        private static bool WaitForCancellation(int millisecondsTimeout, CancellationToken token)
        {
            try
            {
                return token.WaitHandle.WaitOne(millisecondsTimeout);
            }
            catch (ObjectDisposedException)
            {
                // The token source was disposed during shutdown
                return true;
            }
        }

        /// <summary>
        /// Pauses the automatic optimization for 1 hour, or resumes it when it is paused.
        /// </summary>
        private void TogglePause()
        {
            if (AutoOptimizationPause.IsPaused())
                AutoOptimizationPause.Resume();
            else
                AutoOptimizationPause.Pause(AutoOptimizationPause.DefaultMinutes);
        }

        /// <summary>
        /// Called when the pause started, ended or was changed by /Pause or /Resume.
        /// </summary>
        private void OnPauseChanged()
        {
            RefreshPauseState();
        }

        /// <summary>
        /// Re-reads the pause state (it also ends on its own) and updates what shows it.
        /// </summary>
        private void RefreshPauseState()
        {
            var pausedUntil = AutoOptimizationPause.GetPausedUntilUtc();

            if (pausedUntil == _pausedUntilUtc)
                return;

            _pausedUntilUtc = pausedUntil;

            RaisePropertyChanged(() => IsAutoOptimizationPaused);
            RaisePropertyChanged(() => AutoOptimizationPausedText);
            RaisePropertyChanged(() => PauseToggleText);
        }

        /// <summary>
        /// Called when [optimize progress is update].
        /// </summary>
        /// <param name="value">The value.</param>
        /// <param name="step">The step.</param>
        private void OnOptimizeProgressUpdate(byte value, string step)
        {
            OptimizationProgressPercentage = (byte)(value * 100 / OptimizationProgressTotal);
            OptimizationProgressStep = step;
            OptimizationProgressValue = value;
        }

        /// <summary>
        /// Called when the applied theme changes (e.g. Windows switched between light and dark).
        /// </summary>
        /// <param name="sender">The sender.</param>
        /// <param name="e">The <see cref="EventArgs" /> instance containing the event data.</param>
        private void OnThemeChanged(object sender, EventArgs e)
        {
            try
            {
                NotificationService.RefreshTheme();
            }
            catch (Exception ex)
            {
                Logger.Error(ex);
            }
        }

        /// <summary>
        /// Optimize
        /// </summary>
        /// <param name="reason">Optimization reason</param>
        /// <param name="areas">Memory areas</param>
        /// <param name="cancellationToken">Stops the run between steps</param>
        /// <param name="completed">Called when the run ends (also when it fails); <c>null</c> for none</param>
        private void Optimize(Enums.Memory.Optimization.Reason reason, Enums.Memory.Areas areas, CancellationToken cancellationToken, Action completed)
        {
            try
            {
                OptimizeCore(reason, areas, cancellationToken);
            }
            catch (Exception e)
            {
                // Runs on the thread pool: an unhandled exception here would terminate the app
                Logger.Error(e);
            }
            finally
            {
                // Release the slot claimed in OptimizeAsync
                Interlocked.Exchange(ref _optimizationClaimed, 0);

                if (completed != null)
                {
                    try
                    {
                        completed();
                    }
                    catch (Exception e)
                    {
                        Logger.Debug(e);
                    }
                }
            }
        }

        /// <summary>
        /// Optimize (runs on a worker thread)
        /// </summary>
        /// <param name="reason">Optimization reason</param>
        /// <param name="areas">Memory areas</param>
        /// <param name="cancellationToken">Stops the run between steps</param>
        private void OptimizeCore(Enums.Memory.Optimization.Reason reason, Enums.Memory.Areas areas, CancellationToken cancellationToken)
        {
            lock (_lockObject)
            {
                try
                {
                    IsBusy = true;
                    IsOptimizationRunning = true;

                    NotificationService.Update(Computer.Memory, IsOptimizationRunning);

                    // App priority
                    App.SetPriority(Settings.RunOnPriority);

                    // Memory optimize
                    var memoryBefore = Computer.Memory;
                    var tempVirtualAvailable = Computer.Memory.Virtual.Free.Bytes;

                    // In low priority mode the app runs in efficiency mode (EcoQoS); leave it while optimizing so the optimization is not throttled
                    var isLowPriority = Settings.RunOnPriority == Enums.Priority.Low;

                    using (Helper.SuspendEfficiencyMode())
                    {
                        if (areas != Enums.Memory.Areas.None)
                            _computerService.Optimize(reason, areas, cancellationToken);
                    }

                    var cancelled = cancellationToken.IsCancellationRequested;

                    if (cancelled)
                        Logger.Debug(string.Format(CultureInfo.InvariantCulture, "{0} optimization stopped early", reason));

                    if (isLowPriority)
                        Helper.SetEfficiencyMode(true);

                    // Update memory info
                    Computer.Memory = _computerService.Memory;
                    RaisePropertyChanged(() => Computer);

                    // Free memory gained and available memory gained (purging the standby list only moves memory between them)
                    var result = OptimizationResult.Measure(memoryBefore, Computer.Memory);
                    var physicalResult = result.Format(Localizer.String.MemoryFreedWithAvailable, Localizer.String.MemoryAvailableChange, Localizer.String.MemoryUnchanged, Localizer.Culture);

                    // Automatic runs that free little back off the memory usage check
                    OptimizationPolicy.RecordOptimizationResult(reason, result.AvailableBytes);
                    var virtualReleased = (Computer.Memory.Virtual.Free.Bytes > tempVirtualAvailable ? Computer.Memory.Virtual.Free.Bytes - tempVirtualAvailable : tempVirtualAvailable - Computer.Memory.Virtual.Free.Bytes).ToMemoryUnit();

                    // The number the result is about, as a share of the installed RAM
                    var physicalReleasedPercentage = result.GetPercentage(Computer.Memory.Physical.Total.Bytes);
                    var physicalDetails = result.Description == OptimizationResult.Kind.Unchanged
                        ? physicalResult
                        : string.Format(Localizer.Culture, "{0} ({1:0.#}%)", physicalResult, physicalReleasedPercentage);

                    var details = Settings.ShowVirtualMemory
                        ? string.Format(Localizer.Culture, "{1}: {2}{0}{3}: {4}{0}{5}: {6:0.#} {7}", Environment.NewLine, Localizer.String.Reason, reason.GetString(), Localizer.String.PhysicalMemory, physicalDetails, Localizer.String.VirtualMemory, virtualReleased.Key, virtualReleased.Value)
                        : string.Format(Localizer.Culture, "{1}: {2}{0}{3}: {4}", Environment.NewLine, Localizer.String.Reason, reason.GetString(), Localizer.String.PhysicalMemory, physicalDetails);

                    LastOptimization = string.Format(Localizer.Culture, "{1} ({2:t}){0}{3}", Environment.NewLine, Localizer.String.MemoryOptimized, DateTime.Now, details);

                    // Notification
                    // The result always shows in the open window; the setting only turns the Windows notification on or off
                    // A run stopped because the user came back is not announced
                    if (!cancelled)
                        NotificationService.Notify(details, Localizer.String.MemoryOptimized, windowOnly: !Settings.ShowOptimizationNotifications);
                }
                finally
                {
                    IsOptimizationRunning = false;
                    IsBusy = false;

                    NotificationService.Update(Computer.Memory, IsOptimizationRunning);

                    // Application.Current is null once the app is shutting down
                    var application = WpfApplication.Current;

                    if (application != null)
                    {
                        // Raise the event after IsOptimizationRunning is set to false
                        // Use BeginInvoke to ensure it runs after all property changes propagate
                        application.Dispatcher.BeginInvoke((Action)(() =>
                        {
                            // Force command manager to re-evaluate CanExecute on all commands
                            CommandManager.InvalidateRequerySuggested();
                        }), System.Windows.Threading.DispatcherPriority.Normal);

                        // Raise completion event with lower priority to ensure commands are refreshed first
                        if (OnOptimizeCommandCompleted != null)
                        {
                            application.Dispatcher.BeginInvoke((Action)(() =>
                             {
                                 OnOptimizeCommandCompleted();
                             }), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                        }
                    }
                }
            }
        }

        /// <summary>
        /// Optimize
        /// </summary>
        /// <param name="reason">Optimization reason</param>
        /// <returns><c>true</c> if the optimization was started; <c>false</c> if it was ignored (another one is queued or running) or failed to start.</returns>
        private bool OptimizeAsync(Enums.Memory.Optimization.Reason reason)
        {
            return OptimizeAsync(reason, null, CancellationToken.None, null);
        }

        /// <summary>
        /// Optimize
        /// </summary>
        /// <param name="reason">Optimization reason</param>
        /// <param name="fixedAreas">The memory areas to optimize as they are; <c>null</c> to apply the policy to the selected ones</param>
        /// <param name="cancellationToken">Stops the run between steps</param>
        /// <param name="completed">Called when a started run ends; not called when it does not start</param>
        /// <returns><c>true</c> if the optimization was started; <c>false</c> if it was ignored (another one is queued or running) or failed to start.</returns>
        private bool OptimizeAsync(Enums.Memory.Optimization.Reason reason, Enums.Memory.Areas? fixedAreas, CancellationToken cancellationToken, Action completed)
        {
            // The button, the hotkey and the monitor (schedule/low memory) can all request an optimization at the same time.
            // IsOptimizationRunning only becomes true once the worker starts, so claim the slot atomically here instead:
            // a request made while another one is queued or running is ignored rather than queued behind it.
            if (Interlocked.CompareExchange(ref _optimizationClaimed, 1, 0) != 0)
                return false;

            try
            {
                // Standby list threshold, safe mode and hard page faults (automatic optimizations only)
                var areas = fixedAreas ?? OptimizationPolicy.GetMemoryAreas(reason, Settings.MemoryAreas, Computer.Memory);

                // Nothing left for an automatic run: not started, so its timestamp does not move and it is retried on the next check
                if (reason != Enums.Memory.Optimization.Reason.Manual && !OptimizationPolicy.HasWorkToDo(areas))
                {
                    Interlocked.Exchange(ref _optimizationClaimed, 0);
                    return false;
                }

                OptimizationProgressStep = Localizer.String.Optimize;
                OptimizationProgressValue = 0;
                OptimizationProgressTotal = (byte)(new BitArray(new[] { (int)areas }).OfType<bool>().Count(x => x) + 1);

                ThreadPool.QueueUserWorkItem(_ => Optimize(reason, areas, cancellationToken, completed));

                return true;
            }
            catch (Exception e)
            {
                Interlocked.Exchange(ref _optimizationClaimed, 0);

                Logger.Error(e);

                return false;
            }
        }

        /// <summary>
        /// Registers the optimization hotkey.
        /// </summary>
        /// <param name="modifiers">The modifiers.</param>
        /// <param name="key">The key.</param>
        private void RegisterOptimizationHotkey(ModifierKeys modifiers, Key key)
        {
            UnregisterOptimizationHotkey();

            Settings.OptimizationKey = key;
            Settings.OptimizationModifiers = modifiers;

            var hotKey = new Hotkey(Settings.OptimizationModifiers, Settings.OptimizationKey);

            // The tray (window mode) registers the hotkey from the saved settings: registering it here too would fail as in use
            IsOptimizationKeyValid = App.IsWindowMode || _hotKeyService.Register(hotKey, () => OptimizeAsync(Enums.Memory.Optimization.Reason.Manual));

            if (!_isReiniziliating && !IsOptimizationKeyValid)
            {
                var message = string.Format(Localizer.Culture, Localizer.String.HotkeyIsInUseByOperatingSystem, hotKey);

                Logger.Warning(message);
                NotificationService.Notify(message);

                return;
            }

            Settings.Save();

            RaisePropertyChanged(() => OptimizationKey);
            RaisePropertyChanged(() => OptimizationModifiers);
        }

        /// <summary>
        /// Reinitializes app after system resume from hibernation.
        /// </summary>
        public void ReinitializeAfterHibernation()
        {
            try
            {
                _isReiniziliating = true;

                // Called from a thread pool thread (power mode event): the hotkey belongs to the UI thread's window,
                // so register it through the UI dispatcher (outside the lock, so the UI thread can never wait on it)
                if (UseHotkey)
                    RunOnUiThread(() => RegisterOptimizationHotkey(Settings.OptimizationModifiers, Settings.OptimizationKey));

                lock (_lockObject)
                {
                    Computer.Memory = _computerService.Memory;

                    NotificationService.Update(Computer.Memory, IsOptimizationRunning);

                    RaisePropertyChanged(string.Empty);

                    App.ReleaseMemory();
                }
            }
            catch (Exception e)
            {
                Logger.Error("Error after system resume from hibernation: " + e.GetMessage());
            }
            finally
            {
                _isReiniziliating = false;
            }
        }

        /// <summary>
        /// Removes the process from exclusion list.
        /// </summary>
        /// <param name="process">The process.</param>
        private void AddProcessToStartList(string process)
        {
            try
            {
                IsBusy = true;

                if (Settings.AddToProcessStartList(process))
                    Settings.Save();

                RaisePropertyChanged(() => ProcessStartList);
            }
            finally
            {
                IsBusy = false;
            }
        }

        private void RemoveProcessFromStartList(string process)
        {
            try
            {
                IsBusy = true;

                if (Settings.RemoveFromProcessStartList(process))
                    Settings.Save();

                RaisePropertyChanged(() => ProcessStartList);
            }
            finally
            {
                IsBusy = false;
            }
        }

        private void RemoveProcessFromExclusionList(string process)
        {
            try
            {
                IsBusy = true;

                if (Settings.RemoveFromProcessExclusionList(process))
                    Settings.Save();

                RaisePropertyChanged(() => Processes);
                RaisePropertyChanged(() => ProcessExclusionList);

                if (OnRemoveProcessFromExclusionListCommandCompleted != null && WpfApplication.Current != null)
                {
                    WpfApplication.Current.Dispatcher.Invoke((Action)delegate
                    {
                        OnRemoveProcessFromExclusionListCommandCompleted();
                    });
                }
            }
            finally
            {
                IsBusy = false;
            }
        }

        /// <summary>
        /// Deletes the selected user preset.
        /// </summary>
        private void DeletePreset()
        {
            var preset = SelectedPreset;

            if (preset == null || preset.IsBuiltIn)
                return;

            try
            {
                IsBusy = true;

                PresetStore.Delete(preset.Name);

                // The current values stay; the next preset that matches them is chosen (RaisePresetSelectionChanged)
                if (string.Equals(preset.Name, Settings.Preset, StringComparison.OrdinalIgnoreCase))
                {
                    Settings.Preset = string.Empty;
                    Settings.PresetEdited = false;
                    Settings.Save();
                }

                ReloadPresets();
            }
            catch (Exception e)
            {
                NotificationService.Notify(e.GetMessage());
                Logger.Error(e);
            }
            finally
            {
                IsBusy = false;
            }
        }

        /// <summary>
        /// Gets the message for a refused preset name.
        /// </summary>
        /// <param name="validation">The validation result.</param>
        /// <returns>The message; <c>null</c> when the name is valid.</returns>
        private static string GetPresetNameError(Enums.PresetNameValidation validation)
        {
            return validation switch
            {
                Enums.PresetNameValidation.Valid => null,
                Enums.PresetNameValidation.Duplicate => Localizer.String.PresetNameDuplicate,
                Enums.PresetNameValidation.Reserved => Localizer.String.PresetNameReserved,
                _ => string.Format(Localizer.Culture, Localizer.String.PresetNameInvalid, OptimizationPreset.MaxNameLength),
            };
        }

        /// <summary>
        /// Updates the preset selector when an optimization setting changes, so a hand-made change shows "Custom".
        /// </summary>
        /// <param name="sender">The sender.</param>
        /// <param name="e">The <see cref="System.ComponentModel.PropertyChangedEventArgs" /> instance containing the event data.</param>
        private void OnPolicyPropertyChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == null || !_policyPropertyNames.Contains(e.PropertyName))
                return;

            RaisePresetSelectionChanged();
        }

        /// <summary>
        /// Raises the change of the preset selector properties.
        /// </summary>
        private void RaisePresetSelectionChanged()
        {
            UpdateChosenPreset();

            RaisePropertyChanged(() => SelectedPreset);
            RaisePropertyChanged(() => IsCustomPreset);
            RaisePropertyChanged(() => CanEditSelectedPreset);
            RaisePropertyChanged(() => PresetToolTip);

            CommandManager.InvalidateRequerySuggested();
        }

        /// <summary>
        /// Keeps <see cref="Settings.Preset" /> and <see cref="Settings.PresetEdited" /> current: a hand-made change marks the chosen
        /// preset as edited (RamSweep applies it again when it starts), and with no preset chosen (first run, 3.0 or a deleted preset)
        /// the one that matches the settings is chosen.
        /// </summary>
        private void UpdateChosenPreset()
        {
            var chosen = _presets.FirstOrDefault(preset => string.Equals(preset.Name, Settings.Preset, StringComparison.OrdinalIgnoreCase));

            if (chosen == null)
            {
                var match = SelectedPreset;

                if (match == null)
                    return;

                Settings.Preset = match.Name;
                Settings.PresetEdited = false;
            }
            else
            {
                var edited = !chosen.MatchesSettings(SupportedMemoryAreas);

                if (edited == Settings.PresetEdited)
                    return;

                Settings.PresetEdited = edited;
            }

            Settings.Save();
        }

        /// <summary>
        /// Reloads the built-in and user presets.
        /// </summary>
        private void ReloadPresets()
        {
            _presets.Clear();

            foreach (var preset in PresetStore.GetAll())
                _presets.Add(preset);

            RaisePresetSelectionChanged();
        }

        /// <summary>
        /// Renames the selected user preset to <see cref="NewPresetName" />.
        /// </summary>
        private void RenamePreset()
        {
            var preset = SelectedPreset;

            if (preset == null || preset.IsBuiltIn)
                return;

            var error = GetPresetNameError(PresetStore.ValidateName(NewPresetName, preset.Name));

            if (error != null)
            {
                PresetNameError = error;
                return;
            }

            try
            {
                IsBusy = true;

                var newName = NewPresetName.Trim();

                PresetStore.Rename(preset.Name, newName);

                Settings.Preset = newName;
                Settings.Save();

                ReloadPresets();
                NewPresetName = string.Empty;
            }
            catch (Exception e)
            {
                NotificationService.Notify(e.GetMessage());
                Logger.Error(e);
            }
            finally
            {
                IsBusy = false;
            }
        }

        /// <summary>
        /// Saves the current optimization settings as a new preset named <see cref="NewPresetName" /> and selects it.
        /// </summary>
        private void SavePreset()
        {
            var error = GetPresetNameError(PresetStore.ValidateName(NewPresetName, null));

            if (error != null)
            {
                PresetNameError = error;
                return;
            }

            try
            {
                IsBusy = true;

                var preset = OptimizationPreset.Capture(NewPresetName.Trim());

                PresetStore.Save(preset);

                Settings.Preset = preset.Name;
                Settings.PresetEdited = false;
                Settings.Save();

                ReloadPresets();
                NewPresetName = string.Empty;
            }
            catch (Exception e)
            {
                NotificationService.Notify(e.GetMessage());
                Logger.Error(e);
            }
            finally
            {
                IsBusy = false;
            }
        }

        /// <summary>
        /// Resets settings to the default configuration.
        /// </summary>
        private void ResetSettingsToDefaultConfiguration()
        {
            try
            {
                IsBusy = true;

                UnregisterOptimizationHotkey();

                Settings.Reset(true);
                ThemeManager.Apply(Settings.ThemeMode);

                ApplyFontSize(EffectiveFontSize);

                if (Settings.UseHotkey)
                    RegisterOptimizationHotkey(Settings.OptimizationModifiers, Settings.OptimizationKey);

                ApplySystemSettings();

                _trayIconItems = null;

                NotificationService.Initialize();
                NotificationService.Update(Computer.Memory, IsOptimizationRunning);

                // The defaults turn the efficiency mode off
                if (!Settings.BackgroundEfficiencyMode && !App.IsWindowMode)
                    BackgroundEfficiency.Current.RestoreAll();

                RaisePropertyChanged(string.Empty);
            }
            finally
            {
                IsBusy = false;
            }
        }

        /// <summary>
        /// Runs the action on the UI thread (synchronously), or directly when there is no dispatcher (e.g. unit tests).
        /// </summary>
        /// <param name="action">The action.</param>
        private static void RunOnUiThread(Action action)
        {
            var application = WpfApplication.Current;

            if (application == null || application.Dispatcher.CheckAccess())
            {
                action();
                return;
            }

            if (application.Dispatcher.HasShutdownStarted)
                return;

            application.Dispatcher.Invoke(action);
        }

        /// <summary>
        /// Unregisters the optimization hotkey.
        /// </summary>
        private void UnregisterOptimizationHotkey()
        {
            _hotKeyService.Unregister(new Hotkey(Settings.OptimizationModifiers, Settings.OptimizationKey));

            IsOptimizationKeyValid = true;
        }

        #endregion
    }
}
