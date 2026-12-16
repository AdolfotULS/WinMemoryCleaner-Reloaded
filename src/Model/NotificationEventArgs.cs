#nullable enable
using System;

namespace RamSweep
{
    /// <summary>
    /// A notification about to be shown, so the app window can show it too.
    /// </summary>
    public class NotificationEventArgs : EventArgs
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="NotificationEventArgs" /> class.
        /// </summary>
        public NotificationEventArgs(string message, string? title, int timeout, Enums.Icon.Notification icon, Uri? link)
        {
            Icon = icon;
            Link = link;
            Message = message;
            Timeout = timeout;
            Title = title;
        }

        /// <summary>
        /// The choice offered by a question (for example "Update now"); null for a plain notification.
        /// </summary>
        public Action? Accept { get; set; }

        /// <summary>
        /// The text of the button that accepts the question.
        /// </summary>
        public string? AcceptText { get; set; }

        /// <summary>
        /// Called when the question is turned down (for example "Later").
        /// </summary>
        public Action? Decline { get; set; }

        /// <summary>
        /// The text of the button that turns the question down.
        /// </summary>
        public string? DeclineText { get; set; }

        /// <summary>
        /// A question waits for an answer: it does not hide by itself.
        /// </summary>
        public bool IsQuestion
        {
            get { return Accept != null; }
        }

        /// <summary>
        /// Shown only in the app window, if it is open: never as a Windows notification, and not kept for later.
        /// </summary>
        public bool WindowOnly { get; set; }

        /// <summary>
        /// Set when the notification was already shown in the app window, so the tray notification is skipped.
        /// </summary>
        public bool Handled { get; set; }

        /// <summary>
        /// The icon.
        /// </summary>
        public Enums.Icon.Notification Icon { get; private set; }

        /// <summary>
        /// The page opened when the notification is clicked.
        /// </summary>
        public Uri? Link { get; private set; }

        /// <summary>
        /// The text.
        /// </summary>
        public string Message { get; private set; }

        /// <summary>
        /// The time period, in seconds.
        /// </summary>
        public int Timeout { get; private set; }

        /// <summary>
        /// The title.
        /// </summary>
        public string? Title { get; private set; }
    }
}
