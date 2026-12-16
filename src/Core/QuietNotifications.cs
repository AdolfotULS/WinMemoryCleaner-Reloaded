#nullable enable
using System;

namespace RamSweep
{
    /// <summary>
    /// Decides whether a Windows notification (balloon or toast) may be shown, from the user's notification state
    /// (SHQueryUserNotificationState): not while a fullscreen app or game runs, in presentation mode, in Focus Assist
    /// (quiet time) or when the user is not at the computer.
    /// </summary>
    internal static class QuietNotifications
    {
        /// <summary>
        /// The value returned when the state cannot be queried.
        /// </summary>
        public const int Unknown = -1;

        private const int NotPresent = 1;         // QUNS_NOT_PRESENT
        private const int Busy = 2;               // QUNS_BUSY
        private const int RunningD3DFullScreen = 3; // QUNS_RUNNING_D3D_FULL_SCREEN
        private const int PresentationMode = 4;   // QUNS_PRESENTATION_MODE
        private const int QuietTime = 6;          // QUNS_QUIET_TIME

        /// <summary>
        /// Determines whether a Windows notification may be shown.
        /// </summary>
        /// <param name="state">The user notification state (or <see cref="Unknown" />).</param>
        /// <param name="isImportant"><c>true</c> for warnings and errors, which get through fullscreen apps, presentations and Focus Assist.</param>
        /// <returns><c>true</c> to show it; otherwise, <c>false</c>.</returns>
        public static bool ShouldShow(int state, bool isImportant)
        {
            switch (state)
            {
                case NotPresent:
                    return false;

                case Busy:
                case RunningD3DFullScreen:
                case PresentationMode:
                case QuietTime:
                    return isImportant;

                default:
                    return true;
            }
        }

        /// <summary>
        /// Queries the user notification state.
        /// </summary>
        /// <returns>The state; <see cref="Unknown" /> when it cannot be queried (the notification is then shown).</returns>
        public static int GetState()
        {
            try
            {
                // SHQueryUserNotificationState requires Windows Vista or later
                if (Environment.OSVersion.Version.Major < 6)
                    return Unknown;

                int state;

                return NativeMethods.SHQueryUserNotificationState(out state) == 0 ? state : Unknown;
            }
            catch (Exception e)
            {
                Logger.Debug(e);
                return Unknown;
            }
        }
    }
}
