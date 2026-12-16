using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using WpfApplication = System.Windows.Application;

namespace RamSweep
{
    /// <summary>
    /// The Apps tab, the reclaimable memory estimate, the system status and the diagnostics export.
    /// </summary>
    public partial class MainViewModel
    {
        /// <summary>
        /// The index of the Apps tab.
        /// </summary>
        internal const int AppsTab = 4;

        /// <summary>
        /// The index of the Settings tab (where the system status is).
        /// </summary>
        internal const int SettingsTab = 3;

        private static readonly TimeSpan ReclaimableInterval = TimeSpan.FromSeconds(4.5);
        private static readonly TimeSpan SystemStatusInterval = TimeSpan.FromSeconds(10);

        private DateTime _lastReclaimableUtc = DateTime.MinValue;
        private DateTime _lastSystemStatusUtc = DateTime.MinValue;
        private long _reclaimableBytes;
        private int _reclaimableRunning;
        private int _systemStatusRunning;
        private volatile bool _systemStatusActive;
        private SystemStatus _systemStatus;
        private volatile bool _windowShown; // The window is visible and not in compact mode (the tabs are on screen)
        private volatile bool _windowVisible;

        /// <summary>
        /// Gets the apps tab.
        /// </summary>
        public AppsViewModel Apps { get; private set; }

        /// <summary>
        /// Gets the text under the memory areas: how much a manual optimization could free; <c>null</c> when it is not worth saying.
        /// </summary>
        public string ReclaimableText
        {
            get
            {
                var bytes = Interlocked.Read(ref _reclaimableBytes);

                return bytes >= OptimizationResult.NoiseBytes
                    ? string.Format(Localizer.Culture, Localizer.String.CanFreeAbout, ReclaimableEstimate.FormatSize(bytes, Localizer.Culture))
                    : null;
            }
        }

        /// <summary>
        /// Gets the tooltip of the Optimize button: the last result and what it could free now.
        /// </summary>
        public string OptimizeToolTip
        {
            get
            {
                return string.Join(Environment.NewLine + Environment.NewLine, new[] { LastOptimization, ReclaimableText }.Where(text => !string.IsNullOrEmpty(text)).ToArray());
            }
        }

        /// <summary>
        /// Gets the system status lines (memory compression, commit charge, page file, kernel pools, SysMain), in the app language.
        /// </summary>
        public IList<StatusLine> SystemStatusLines
        {
            get
            {
                var status = _systemStatus;

                return status == null
                    ? new List<StatusLine>()
                    : SystemStatusEvaluator.CreateLines(status, Computer.OperatingSystem.Build, Localizer.String, Localizer.Culture);
            }
        }

        /// <summary>
        /// Tells the view model which tab the user is looking at, so only that tab's data is refreshed.
        /// </summary>
        /// <param name="windowVisible">Whether the window is visible (not minimized or hidden in the notification area).</param>
        public void UpdateTabActivity(bool windowVisible)
        {
            _windowVisible = windowVisible;

            // The compact mode hides the tabs
            var windowShown = windowVisible && !CompactMode;

            _windowShown = windowShown;

            var settingsShown = windowShown && SelectedTab == SettingsTab;
            var becameActive = settingsShown && !_systemStatusActive;

            _systemStatusActive = settingsShown;

            Apps.SetActive(windowShown && SelectedTab == AppsTab);

            if (windowShown)
                ThreadPool.QueueUserWorkItem(_ => RefreshReclaimable(true));

            if (becameActive)
                ThreadPool.QueueUserWorkItem(_ => RefreshSystemStatus(true));
        }

        /// <summary>
        /// Builds the text of the diagnostics file (see <see cref="DiagnosticsReport" />). Reads the system, so call it off the UI thread.
        /// </summary>
        /// <returns>The report.</returns>
        public string BuildDiagnostics()
        {
            var memory = _computerService.Memory;
            var status = _computerService.GetSystemStatus(memory.Compressed.Bytes);
            var text = DiagnosticsReport.LoadEnglish() ?? Localizer.String;
            var lines = SystemStatusEvaluator.CreateLines(status, Computer.OperatingSystem.Build, text, CultureInfo.InvariantCulture);
            var processes = ProcessSnapshot.Take();
            var apps = AppGrouper.Group(processes, null, AppGrouper.DefaultTop, GetOwnProcessName());
            string dryRun;

            try
            {
                dryRun = _computerService.GetDryRunReport(Enums.Memory.Optimization.Reason.Schedule, Settings.MemoryAreas);
            }
            catch (Exception e)
            {
                Logger.Debug(e);
                dryRun = "Not available: " + e.Message;
            }

            var osVersion = string.Format(CultureInfo.InvariantCulture, "{0}, build {1}, {2}", Environment.OSVersion.VersionString, Computer.OperatingSystem.Build, Computer.OperatingSystem.Is64Bit ? "64-bit" : "32-bit");

            return DiagnosticsReport.Build(DateTime.Now, App.Version != null ? App.Version.ToString() : "unknown", osVersion, DiagnosticsReport.GetRuntime(), DiagnosticsReport.IsElevated(), DiagnosticsReport.DescribeSettings(), memory, lines, dryRun, apps);
        }

        /// <summary>
        /// Describes what "Free memory" did to an app.
        /// </summary>
        internal static string DescribeAppTrim(AppTrimResult trim, OptimizationResult measured, string name, Localization text, CultureInfo culture)
        {
            if (trim.Trimmed == 0 && trim.InUse > 0)
                return string.Format(culture, text.AppNothingToTrim, name);

            if (trim.Trimmed == 0)
                return text.MemoryUnchanged;

            return measured.Format(text.MemoryFreedWithAvailable, text.MemoryAvailableChange, text.MemoryUnchanged, culture);
        }

        private static string GetOwnProcessName()
        {
            try
            {
                return System.IO.Path.GetFileNameWithoutExtension(App.Path);
            }
            catch (Exception e)
            {
                Logger.Debug(e);

                return null;
            }
        }

        private void InitializeApps()
        {
            Apps = new AppsViewModel(ProcessSnapshot.Take, GetProtectedAppNames, SetAppProtected, FreeApp, GetOwnProcessName());

            PropertyChanged += OnAppsPropertyChanged;
        }

        private void DisposeApps()
        {
            PropertyChanged -= OnAppsPropertyChanged;

            if (Apps != null)
                Apps.Dispose();
        }

        private static ISet<string> GetProtectedAppNames()
        {
            return new HashSet<string>(Settings.ProcessExclusionList, StringComparer.OrdinalIgnoreCase);
        }

        private void OnAppsPropertyChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(ProcessExclusionList))
            {
                // The chips changed the exclusion list: keep the switches in the Apps tab in sync (RefreshProtection marshals to the UI thread)
                Apps.RefreshProtection();

                if (_windowShown)
                    ThreadPool.QueueUserWorkItem(_ => RefreshReclaimable(true));
            }
            else if (e.PropertyName == nameof(MemoryAreas) && _windowShown)
            {
                ThreadPool.QueueUserWorkItem(_ => RefreshReclaimable(true));
            }
            else if (e.PropertyName == nameof(SelectedTab) || e.PropertyName == nameof(CompactMode))
            {
                // The window follows the tab (it is the one that knows if it is shown)
                UpdateTabActivity(_windowVisible);
            }
        }

        /// <summary>
        /// Adds an app to the exclusion list (or removes it): the same list the chips in the Automation tab edit.
        /// </summary>
        private void SetAppProtected(string name, bool value)
        {
            try
            {
                var changed = value ? Settings.AddToProcessExclusionList(name) : Settings.RemoveFromProcessExclusionList(name);

                if (!changed)
                {
                    // The list already says that: show what it says
                    Apps.RefreshProtection();

                    return;
                }

                Settings.Save();

                RaisePropertyChanged(() => Processes);
                RaisePropertyChanged(() => ProcessExclusionList);
            }
            catch (Exception e)
            {
                Logger.Error(e);

                // The switch must not say something that was not saved
                Apps.RefreshProtection();

                try
                {
                    NotificationService.Notify(e.GetMessage(), Localizer.String.ProtectApp, windowOnly: true);
                }
                catch (Exception notifyException)
                {
                    Logger.Debug(notifyException);
                }
            }
        }

        /// <summary>
        /// Trims every instance of an app that is not in use, off the UI thread, and says what happened.
        /// </summary>
        private void FreeApp(AppItem item)
        {
            if (item == null || item.IsSystem || item.IsBusy)
                return;

            item.IsBusy = true;

            ThreadPool.QueueUserWorkItem(_ => FreeAppCore(item));
        }

        private void FreeAppCore(AppItem item)
        {
            var title = string.Format(Localizer.Culture, "{0}: {1}", Localizer.String.FreeAppMemory, item.DisplayName);

            try
            {
                var before = _computerService.Memory;
                var trim = _computerService.TrimApp(item.Name);
                var after = _computerService.Memory;
                var message = DescribeAppTrim(trim, OptimizationResult.Measure(before, after), item.DisplayName, Localizer.String, Localizer.Culture);

                // The result always shows in the open window; the setting only turns the Windows notification on or off
                NotificationService.Notify(message, title, windowOnly: !Settings.ShowOptimizationNotifications);
            }
            catch (Exception e)
            {
                Logger.Debug(e);

                NotificationService.Notify(e.GetMessage(), title);
            }
            finally
            {
                var application = WpfApplication.Current;

                if (application != null)
                    application.Dispatcher.BeginInvoke((Action)(() => item.IsBusy = false));
                else
                    item.IsBusy = false;
            }
        }

        /// <summary>
        /// Refreshes the reclaimable memory estimate (at most every few seconds, on the calling thread).
        /// </summary>
        /// <param name="force">Ignore the interval (the areas or the exclusion list changed).</param>
        private void RefreshReclaimable(bool force = false)
        {
            if (!_windowShown || IsOptimizationRunning || _isReiniziliating)
                return;

            if (!force && DateTime.UtcNow - _lastReclaimableUtc < ReclaimableInterval)
                return;

            if (Interlocked.CompareExchange(ref _reclaimableRunning, 1, 0) != 0)
                return;

            try
            {
                _lastReclaimableUtc = DateTime.UtcNow;

                var bytes = _computerService.GetReclaimableBytes(MemoryAreas, Computer.Memory.StandbyList.Bytes);

                if (Interlocked.Exchange(ref _reclaimableBytes, bytes) != bytes)
                {
                    RaisePropertyChanged(() => ReclaimableText);
                    RaisePropertyChanged(() => OptimizeToolTip);
                }
            }
            catch (Exception e)
            {
                Logger.Debug(e);
            }
            finally
            {
                Interlocked.Exchange(ref _reclaimableRunning, 0);
            }
        }

        /// <summary>
        /// Refreshes the system status while it is on screen (at most every few seconds, on the calling thread).
        /// </summary>
        private void RefreshSystemStatus(bool force = false)
        {
            if (!_systemStatusActive)
                return;

            if (!force && DateTime.UtcNow - _lastSystemStatusUtc < SystemStatusInterval)
                return;

            if (Interlocked.CompareExchange(ref _systemStatusRunning, 1, 0) != 0)
                return;

            try
            {
                _lastSystemStatusUtc = DateTime.UtcNow;
                _systemStatus = _computerService.GetSystemStatus(Computer.Memory.Compressed.Bytes);

                RaisePropertyChanged(() => SystemStatusLines);
            }
            catch (Exception e)
            {
                Logger.Debug(e);
            }
            finally
            {
                Interlocked.Exchange(ref _systemStatusRunning, 0);
            }
        }

        /// <summary>
        /// Called by the monitor loop after the memory info was refreshed.
        /// </summary>
        private void RefreshAppsData()
        {
            // Off the monitor loop: the memory refresh must not wait for these reads (their running guards prevent overlap)
            ThreadPool.QueueUserWorkItem(_ => RefreshReclaimable());
            ThreadPool.QueueUserWorkItem(_ => RefreshSystemStatus());
        }
    }
}
