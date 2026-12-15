using System;
using System.Threading;
using System.Windows.Input;

namespace RamSweep
{
    /// <summary>
    /// View Model
    /// </summary>
    public abstract class ViewModel : ObservableObject
    {
        #region Fields

        // Written by command/optimization threads and polled by the background monitor loops without a lock
        // Counter instead of a flag: a settings setter finishing while an optimization runs must not clear the optimization's busy state
        private int _busyCount;

        #endregion

        #region Constructors

        /// <summary>
        /// Initializes a new instance of the <see cref="ViewModel" /> class.
        /// </summary>
        /// <param name="notificationService">Notification service</param>
        protected ViewModel(INotificationService notificationService)
        {
            // Services
            NotificationService = notificationService;

            // Commands
            NavigateUriCommand = new RelayCommand<Uri>(Navigate);
        }

        #endregion

        #region Properties

        /// <summary>
        /// Gets or sets a value indicating whether this instance is busy.
        /// </summary>
        /// <value>
        ///   <c>true</c> if this instance is busy; otherwise, <c>false</c>.
        /// </value>
        public bool IsBusy
        {
            get
            {
                return Thread.VolatileRead(ref _busyCount) > 0;
            }
            set
            {
                // true = enter a busy scope, false = leave it (callers pair them in try/finally)
                if (value)
                {
                    Interlocked.Increment(ref _busyCount);
                }
                else
                {
                    int current;

                    do
                    {
                        current = Thread.VolatileRead(ref _busyCount);

                        if (current <= 0)
                            break;
                    }
                    while (Interlocked.CompareExchange(ref _busyCount, current - 1, current) != current);
                }

                var isBusy = IsBusy;

                try
                {
                    NotificationService.Loading(isBusy);
                }
                catch
                {
                    // ignored
                }

                RaisePropertyChanged();
            }
        }

        /// <summary>
        /// Gets the notification service.
        /// </summary>
        /// <value>
        /// The notification service.
        /// </value>
        protected INotificationService NotificationService { get; private set; }

        #endregion

        #region Commands

        /// <summary>
        /// Gets the navigate URI command.
        /// </summary>
        /// <value>
        /// The navigate URI command.
        /// </value>
        public ICommand NavigateUriCommand { get; private set; }

        #endregion

        #region Actions

        /// <summary>
        /// Occurs when [on navigate URI command completed].
        /// </summary>
        public event Action OnNavigateUriCommandCompleted;

        #endregion

        #region Methods

        /// <summary>  
        /// Navigates the specified URI.  
        /// </summary>  
        /// <param name="uri">The URI.</param>  
        protected void Navigate(Uri uri)
        {
            App.Navigate(uri);

            if (OnNavigateUriCommandCompleted != null)
            {
                System.Windows.Application.Current.Dispatcher.Invoke((Action)delegate
                {
                    OnNavigateUriCommandCompleted();
                });
            }
        }

        /// <summary>
        /// Displays a Notification
        /// </summary>
        /// <param name="message">The text</param>
        /// <param name="title">The title</param>
        /// <param name="timeout">The time period, in seconds</param>
        /// <param name="icon">The icon</param>
        protected void Notify(string message, string title = null, int timeout = 5, Enums.Icon.Notification icon = Enums.Icon.Notification.None)
        {
            NotificationService.Notify(message, title, timeout, icon);
        }

        #endregion
    }
}