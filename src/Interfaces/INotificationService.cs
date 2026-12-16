using System;

namespace RamSweep
{
    /// <summary>
    /// INotificationService
    /// </summary>
    public interface INotificationService : IDisposable
    {
        /// <summary>
        /// Occurs when the user asks to optimize from the notification area menu.
        /// </summary>
        event EventHandler OptimizeRequested;

        /// <summary>
        /// Occurs on the UI thread before a notification is shown, so the app window can show it too.
        /// </summary>
        event EventHandler<NotificationEventArgs> Notified;

        /// <summary>
        /// Initializes
        /// </summary>
        void Initialize();

        /// <summary>
        /// Show/Hide Loading
        /// </summary>
        /// <param name="running">True (ON) / False (OFF)</param>
        void Loading(bool running);

        /// <summary>
        /// Displays a Notification
        /// </summary>
        /// <param name="message">The text</param>
        /// <param name="title">The title</param>
        /// <param name="timeout">The time period, in seconds</param>
        /// <param name="icon">The icon</param>
        /// <param name="link">The page opened when the notification is clicked</param>
        /// <param name="windowOnly">Shown only in the app window, if it is open (never as a Windows notification)</param>
        void Notify(string message, string title = null, int timeout = 5, Enums.Icon.Notification icon = Enums.Icon.Notification.None, Uri link = null, bool windowOnly = false);

        /// <summary>
        /// Asks the user a question in the app window (two buttons). The Windows notification only says it and opens the window when clicked.
        /// A question asked before the window exists waits for it.
        /// </summary>
        /// <param name="message">The text</param>
        /// <param name="acceptText">The text of the button that accepts</param>
        /// <param name="accept">Called when the user accepts</param>
        /// <param name="declineText">The text of the button that turns it down</param>
        /// <param name="decline">Called when the user turns it down or closes it</param>
        void Ask(string message, string acceptText, Action accept, string declineText, Action decline);

        /// <summary>
        /// Re-applies the current theme colors to the tray icon menu (call after the theme changes)
        /// </summary>
        void RefreshTheme();

        /// <summary>
        /// Update Info
        /// </summary>
        /// <param name="memory">The memory.</param>
        /// <param name="isOptimizing">if set to <c>true</c> [is optimizing].</param>
        void Update(Memory memory, bool isOptimizing = false);
    }
}
