#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace WinMemoryCleaner
{
    /// <summary>
    /// Detects when a process of <see cref="Settings.ProcessStartList" /> starts, to run an automatic optimization for it.
    /// The first check only records what is already running, so the apps open when the app or the service starts do not trigger it.
    /// </summary>
    internal sealed class ProcessStartMonitor
    {
        private HashSet<string>? _running;

        /// <summary>
        /// Checks the running process names and returns the watched process that started since the last check.
        /// </summary>
        /// <param name="watched">The watched process names (normalized, see <see cref="Settings.NormalizeProcessName" />).</param>
        /// <param name="running">The running process names.</param>
        /// <returns>The name of a watched process that started; <c>null</c> if none did (and always on the first check).</returns>
        public string? Check(ICollection<string>? watched, IEnumerable<string> running)
        {
            var current = new HashSet<string>(running.Select(Settings.NormalizeProcessName).OfType<string>().Where(name => name.Length > 0), StringComparer.OrdinalIgnoreCase);
            var previous = _running;

            _running = current;

            if (previous == null || watched == null || watched.Count == 0)
                return null;

            return watched.FirstOrDefault(name => current.Contains(name) && !previous.Contains(name));
        }

        /// <summary>
        /// Checks the processes running now. See <see cref="Check(ICollection{string}, IEnumerable{string})" />.
        /// </summary>
        /// <returns>The name of a watched process that started; otherwise, <c>null</c>.</returns>
        public string? Check()
        {
            var watched = Settings.ProcessStartList;

            if (watched.Count == 0)
            {
                _running = null;
                return null;
            }

            var names = new List<string>();

            foreach (var process in Process.GetProcesses())
            {
                using (process)
                {
                    try
                    {
                        names.Add(process.ProcessName);
                    }
                    catch (InvalidOperationException)
                    {
                    }
                }
            }

            return Check(watched, names);
        }
    }
}
