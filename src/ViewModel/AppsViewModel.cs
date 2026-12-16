#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Windows.Input;
using WpfApplication = System.Windows.Application;

namespace RamSweep
{
    /// <summary>
    /// An app (all the processes with the same name) in the Apps tab.
    /// </summary>
    public sealed class AppItem : ObservableObject
    {
        private readonly AppsViewModel _owner;
        private long _bytes;
        private int _count;
        private bool _isBusy;
        private bool _isProtected;

        internal AppItem(AppsViewModel owner, AppGroup group, bool isProtected)
        {
            _owner = owner;
            _isProtected = isProtected;

            Name = group.Name;
            DisplayName = group.DisplayName;
            IsSystem = group.IsSystem;
            FreeCommand = new RelayCommand(() => _owner.RequestFree(this), () => !IsSystem && !IsBusy && !IsProtected);

            Update(group);
        }

        /// <summary>Gets the name shown.</summary>
        public string DisplayName { get; }

        /// <summary>Gets the tooltip of the Free memory button: why it is disabled when the app is protected; <c>null</c> otherwise.</summary>
        public string? FreeToolTip
        {
            get { return !IsSystem && IsProtected ? Localizer.String.ProtectedAppNoFree : null; }
        }

        /// <summary>Gets the command that frees the memory of the app.</summary>
        public ICommand FreeCommand { get; }

        /// <summary>Gets a value indicating whether it is a Windows system process (always protected, cannot be changed).</summary>
        public bool IsSystem { get; }

        /// <summary>Gets the normalized name: the key of the exclusion list.</summary>
        public string Name { get; }

        /// <summary>Gets the memory of the app, in bytes.</summary>
        public long Bytes
        {
            get { return _bytes; }
        }

        /// <summary>Gets the number of processes.</summary>
        public int Count
        {
            get { return _count; }
        }

        /// <summary>Gets the number of processes as text ("x12"), empty for one.</summary>
        public string CountText
        {
            get { return _count > 1 ? string.Format(Localizer.Culture, "×{0}", _count) : string.Empty; }
        }

        /// <summary>Gets or sets a value indicating whether the app is trimmed while it is being freed.</summary>
        public bool IsBusy
        {
            get { return _isBusy; }
            set
            {
                if (_isBusy == value)
                    return;

                _isBusy = value;
                RaisePropertyChanged();
                CommandManager.InvalidateRequerySuggested();
            }
        }

        /// <summary>Gets or sets a value indicating whether the app is protected (in the exclusion list): no optimization trims it.</summary>
        public bool IsProtected
        {
            get { return IsSystem || _isProtected; }
            set
            {
                if (IsSystem || _isProtected == value)
                    return;

                _isProtected = value;
                RaisePropertyChanged();
                RaisePropertyChanged(nameof(FreeToolTip));
                CommandManager.InvalidateRequerySuggested();
                _owner.RequestProtect(this, value);
            }
        }

        /// <summary>Gets the memory as text, e.g. "1.5 GB".</summary>
        public string MemoryText
        {
            get { return ReclaimableEstimate.FormatSize(_bytes, Localizer.Culture); }
        }

        internal void SetProtectedSilently(bool value)
        {
            if (IsSystem || _isProtected == value)
                return;

            _isProtected = value;
            RaisePropertyChanged(nameof(IsProtected));
            RaisePropertyChanged(nameof(FreeToolTip));
            CommandManager.InvalidateRequerySuggested();
        }

        internal void Update(AppGroup group)
        {
            if (_bytes != group.Bytes || _count != group.Count)
            {
                _bytes = group.Bytes;
                _count = group.Count;

                RaisePropertyChanged(nameof(Bytes));
                RaisePropertyChanged(nameof(Count));
                RaisePropertyChanged(nameof(CountText));
                RaisePropertyChanged(nameof(MemoryText));
            }
        }
    }

    /// <summary>
    /// The Apps tab: the running apps grouped by process name, refreshed every few seconds while the tab is visible.
    /// </summary>
    public sealed class AppsViewModel : ObservableObject, IDisposable
    {
        /// <summary>
        /// How often the list refreshes while the tab is visible.
        /// </summary>
        internal static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(3);

        private readonly Func<IList<ProcessEntry>> _snapshot;
        private readonly Func<ISet<string>> _protectedNames;
        private readonly Action<string, bool> _setProtected;
        private readonly Action<AppItem> _free;
        private readonly string? _ownName;
        private readonly object _timerLock = new object();
        private string _filter = string.Empty;
        private int _refreshing;
        private int _dirty;
        private Timer? _timer;
        private bool _isActive;
        private bool _isDisposed;

        /// <summary>
        /// Initializes a new instance of the <see cref="AppsViewModel" /> class.
        /// </summary>
        internal AppsViewModel(Func<IList<ProcessEntry>> snapshot, Func<ISet<string>> protectedNames, Action<string, bool> setProtected, Action<AppItem> free, string? ownName)
        {
            _snapshot = snapshot;
            _protectedNames = protectedNames;
            _setProtected = setProtected;
            _free = free;
            _ownName = ownName;
        }

        /// <summary>Gets the apps, largest first.</summary>
        public ObservableCollection<AppItem> Items { get; } = new ObservableCollection<AppItem>();

        /// <summary>Gets or sets the text the app names are filtered by.</summary>
        public string Filter
        {
            get { return _filter; }
            set
            {
                value = value ?? string.Empty;

                if (_filter == value)
                    return;

                _filter = value;
                RaisePropertyChanged();

                // If a refresh is running with the old filter, it runs again when it finishes
                Interlocked.Exchange(ref _dirty, 1);

                if (_isActive)
                    ThreadPool.QueueUserWorkItem(_ => Refresh());
            }
        }

        /// <summary>Gets a value indicating whether the list is empty.</summary>
        public bool IsEmpty
        {
            get { return Items.Count == 0; }
        }

        /// <summary>
        /// Starts or stops the refresh: the list only refreshes while the tab is visible (and the window is not minimized or hidden).
        /// </summary>
        /// <param name="active">Whether the tab is visible.</param>
        public void SetActive(bool active)
        {
            lock (_timerLock)
            {
                if (_isDisposed || _isActive == active)
                    return;

                _isActive = active;

                if (active)
                {
                    _timer = new Timer(_ => Refresh(), null, TimeSpan.Zero, RefreshInterval);
                }
                else if (_timer != null)
                {
                    _timer.Dispose();
                    _timer = null;
                }
            }
        }

        /// <summary>
        /// Updates the protect switches after the exclusion list changed elsewhere (the chips in the Automation tab).
        /// </summary>
        public void RefreshProtection()
        {
            var application = WpfApplication.Current;

            // The items are bound to the UI: change them on its thread
            if (application != null && !application.Dispatcher.CheckAccess())
            {
                if (!application.Dispatcher.HasShutdownStarted)
                    application.Dispatcher.BeginInvoke((Action)RefreshProtection);

                return;
            }

            try
            {
                var names = _protectedNames();

                foreach (var item in Items)
                    item.SetProtectedSilently(names.Contains(item.Name));
            }
            catch (Exception e)
            {
                Logger.Debug(e);
            }
        }

        /// <inheritdoc />
        public void Dispose()
        {
            lock (_timerLock)
            {
                _isDisposed = true;
                _isActive = false;

                if (_timer != null)
                {
                    _timer.Dispose();
                    _timer = null;
                }
            }
        }

        /// <summary>
        /// Reads the processes and updates the list (on the UI thread). Safe to call from any thread; never throws.
        /// </summary>
        internal void Refresh()
        {
            // A refresh that is still running (slow machine) is not stacked
            if (Interlocked.CompareExchange(ref _refreshing, 1, 0) != 0)
                return;

            var rerun = false;

            try
            {
                Interlocked.Exchange(ref _dirty, 0);

                var groups = AppGrouper.Group(_snapshot(), _filter, AppGrouper.DefaultTop, _ownName);
                var application = WpfApplication.Current;

                if (application == null || application.Dispatcher.HasShutdownStarted)
                    return;

                application.Dispatcher.BeginInvoke((Action)(() =>
                {
                    try
                    {
                        // The tab may have been hidden while this was running
                        // The exclusion list is read here, not before: a stale read would flip a switch back
                        if (_isActive)
                            Apply(groups, _protectedNames());
                    }
                    catch (Exception e)
                    {
                        Logger.Debug(e);
                    }
                }));
            }
            catch (Exception e)
            {
                Logger.Debug(e);
            }
            finally
            {
                Interlocked.Exchange(ref _refreshing, 0);
                rerun = Volatile.Read(ref _dirty) == 1;
            }

            if (rerun && _isActive)
                ThreadPool.QueueUserWorkItem(_ => Refresh());
        }

        /// <summary>
        /// Brings the list to the given apps in place: the rows keep their identity (and the scroll position) when the order changes.
        /// </summary>
        internal void Apply(IList<AppGroup> groups, ISet<string> protectedNames)
        {
            // Remove what is gone
            var wanted = new HashSet<string>(groups.Select(group => group.Name), StringComparer.OrdinalIgnoreCase);

            for (var i = Items.Count - 1; i >= 0; i--)
            {
                if (!wanted.Contains(Items[i].Name))
                    Items.RemoveAt(i);
            }

            // Add and move what is new or in another place
            for (var index = 0; index < groups.Count; index++)
            {
                var group = groups[index];
                var existing = -1;

                for (var i = index; i < Items.Count; i++)
                {
                    if (string.Equals(Items[i].Name, group.Name, StringComparison.OrdinalIgnoreCase))
                    {
                        existing = i;
                        break;
                    }
                }

                if (existing < 0)
                {
                    Items.Insert(index, new AppItem(this, group, protectedNames.Contains(group.Name)));
                    continue;
                }

                if (existing != index)
                    Items.Move(existing, index);

                Items[index].Update(group);
                Items[index].SetProtectedSilently(protectedNames.Contains(group.Name));
            }

            RaisePropertyChanged(nameof(IsEmpty));
        }

        internal void RequestFree(AppItem item)
        {
            _free(item);
        }

        internal void RequestProtect(AppItem item, bool value)
        {
            _setProtected(item.Name, value);
        }
    }
}
