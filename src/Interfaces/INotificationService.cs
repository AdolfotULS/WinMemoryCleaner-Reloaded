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
        void Notify(string message, string title = null, int timeout = 5, Enums.Icon.Notification icon = Enums.Icon.Notification.None, Uri link = null);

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
