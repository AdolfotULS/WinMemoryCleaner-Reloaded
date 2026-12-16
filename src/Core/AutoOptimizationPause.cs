#nullable enable
using System;
using System.Globalization;
using System.Threading;

namespace RamSweep
{
    /// <summary>
    /// Pause of the automatic optimizations (interval, memory usage and process start). The end of the pause is stored in the registry
    /// next to the settings, so the app, the command line (/Pause, /Resume) and the Windows service all see the same state.
    /// Manual optimizations are never affected. An expired pause clears itself.
    /// </summary>
    internal static class AutoOptimizationPause
    {
        /// <summary>
        /// The pause length used when /Pause has no value, and by the "Pause for 1 hour" menu item.
        /// </summary>
        public const int DefaultMinutes = 60;

        /// <summary>
        /// The longest pause (one week).
        /// </summary>
        public const int MaxMinutes = 7 * 24 * 60;

        /// <summary>
        /// The name of the event a command line run signals so the running instance refreshes its pause state.
        /// </summary>
        public const string ChangedEventName = @"Local\RamSweep.PauseChanged";

        private const string ValueName = "AutoOptimizationPausedUntil";

        /// <summary>
        /// Occurs when the pause was started or ended, in this process or (signaled) by a command line run.
        /// </summary>
        public static event Action? Changed;

        /// <summary>
        /// Gets the end of the pause, if it is still active.
        /// </summary>
        /// <param name="storedTicks">The stored UTC ticks; <c>null</c> or not positive when there is no pause.</param>
        /// <param name="nowUtc">The current UTC time.</param>
        /// <returns>The UTC end of the pause; <c>null</c> when there is no pause or it has expired.</returns>
        public static DateTime? GetActiveUntil(long? storedTicks, DateTime nowUtc)
        {
            if (!storedTicks.HasValue || storedTicks.Value <= 0 || storedTicks.Value > DateTime.MaxValue.Ticks)
                return null;

            var until = new DateTime(storedTicks.Value, DateTimeKind.Utc);

            return until > nowUtc ? until : (DateTime?)null;
        }

        /// <summary>
        /// Parses the minutes of /Pause:minutes.
        /// </summary>
        /// <param name="value">The text.</param>
        /// <param name="minutes">The minutes, limited to <see cref="MaxMinutes" />.</param>
        /// <returns><c>true</c> if the text is a positive whole number; otherwise, <c>false</c>.</returns>
        public static bool TryParseMinutes(string? value, out int minutes)
        {
            minutes = DefaultMinutes;

            long parsed;

            if (!long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out parsed) || parsed <= 0)
                return false;

            minutes = (int)Math.Min(parsed, MaxMinutes);

            return true;
        }

        /// <summary>
        /// Formats the end of the pause: the time when it ends today; the date and time otherwise.
        /// </summary>
        /// <param name="untilLocal">The end of the pause, in local time.</param>
        /// <param name="nowLocal">The current local time.</param>
        /// <param name="culture">The culture.</param>
        /// <returns>The text.</returns>
        public static string FormatUntil(DateTime untilLocal, DateTime nowLocal, CultureInfo culture)
        {
            return untilLocal.Date == nowLocal.Date
                ? untilLocal.ToString("t", culture)
                : untilLocal.ToString("g", culture);
        }

        /// <summary>
        /// Gets the end of the pause, if the automatic optimizations are paused. Clears a pause that has expired.
        /// </summary>
        /// <returns>The UTC end of the pause; <c>null</c> when not paused (also when the state cannot be read).</returns>
        public static DateTime? GetPausedUntilUtc()
        {
            try
            {
                long? stored = null;

                using (var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(Constants.App.Registry.Key.Settings))
                {
                    if (key == null)
                        return null;

                    var value = key.GetValue(ValueName);

                    if (value is long)
                        stored = (long)value;
                }

                if (!stored.HasValue)
                    return null;

                var until = GetActiveUntil(stored, DateTime.UtcNow);

                if (until == null)
                    Clear();

                return until;
            }
            catch (Exception e)
            {
                Logger.Debug(e);
                return null;
            }
        }

        /// <summary>
        /// Determines whether the automatic optimizations are paused.
        /// </summary>
        /// <returns><c>true</c> if paused; otherwise, <c>false</c>.</returns>
        public static bool IsPaused()
        {
            return GetPausedUntilUtc().HasValue;
        }

        /// <summary>
        /// Pauses the automatic optimizations.
        /// </summary>
        /// <param name="minutes">The minutes (1 to <see cref="MaxMinutes" />).</param>
        /// <returns>The UTC end of the pause; <c>null</c> when it could not be saved.</returns>
        public static DateTime? Pause(int minutes)
        {
            try
            {
                minutes = Math.Max(1, Math.Min(minutes, MaxMinutes));

                var until = DateTime.UtcNow.AddMinutes(minutes);

                using (var key = Microsoft.Win32.Registry.LocalMachine.CreateSubKey(Constants.App.Registry.Key.Settings))
                {
                    if (key == null)
                        return null;

                    key.SetValue(ValueName, until.Ticks, Microsoft.Win32.RegistryValueKind.QWord);
                }

                OnChanged();

                return until;
            }
            catch (Exception e)
            {
                Logger.Debug(e);
                return null;
            }
        }

        /// <summary>
        /// Ends the pause.
        /// </summary>
        public static void Resume()
        {
            Clear();
            OnChanged();
        }

        /// <summary>
        /// Raises <see cref="Changed" />, e.g. when a command line run signaled that it changed the pause.
        /// </summary>
        public static void OnChanged()
        {
            try
            {
                Changed?.Invoke();
            }
            catch (Exception e)
            {
                Logger.Debug(e);
            }
        }

        /// <summary>
        /// Tells the running instance (if any) that the pause changed.
        /// </summary>
        public static void SignalRunningInstance()
        {
            try
            {
                using (var changed = EventWaitHandle.OpenExisting(ChangedEventName))
                    changed.Set();
            }
            catch (Exception e)
            {
                // No running instance
                Logger.Debug(e);
            }
        }

        private static void Clear()
        {
            try
            {
                using (var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(Constants.App.Registry.Key.Settings, true))
                {
                    if (key != null)
                        key.DeleteValue(ValueName, false);
                }
            }
            catch (Exception e)
            {
                Logger.Debug(e);
            }
        }
    }
}
