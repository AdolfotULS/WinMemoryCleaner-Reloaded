#nullable enable
using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;

namespace RamSweep
{
    /// <summary>
    /// Sends the optimizations of the window started by the tray (/Window) to the tray's engine (rust/tray), so there is one
    /// optimization at a time and one trim history. Without a tray to answer, the window optimizes by itself as before.
    /// </summary>
    /// <remarks>
    /// One request per connection, as UTF-8 lines. Requests: "optimize &lt;reason&gt; &lt;areas&gt;", "trim &lt;name&gt;",
    /// "dryrun &lt;reason&gt; &lt;areas&gt;". Answers: "progress &lt;value&gt; &lt;text&gt;", "line &lt;text&gt;",
    /// "trimmed &lt;trimmed&gt; &lt;in use&gt; &lt;failed&gt;", then "done". Closing the pipe cancels the run between steps.
    /// </remarks>
    internal static class EngineClient
    {
        private const int ConnectTimeout = 500; // ms: the tray answers at once, or it is not running

        /// <summary>
        /// The engine's pipe name in this Windows session (each session has its own tray).
        /// </summary>
        internal static string PipeName
        {
            get
            {
                using var process = Process.GetCurrentProcess();
                return "RamSweep.Engine." + process.SessionId.ToString(CultureInfo.InvariantCulture);
            }
        }

        internal static string? GetDryRunReport(Enums.Memory.Optimization.Reason reason, Enums.Memory.Areas areas)
        {
            var report = new StringBuilder();

            return Send(string.Format(CultureInfo.InvariantCulture, "dryrun {0} {1}", (int)reason, (int)areas), CancellationToken.None, line =>
            {
                if (line.StartsWith("line ", StringComparison.Ordinal))
                    report.AppendLine(line.Substring(5));
            }) ? report.ToString() : null;
        }

        /// <summary>
        /// Ends the tray, as its menu's Exit does: the user closed the window with "close to the notification area" off.
        /// </summary>
        internal static void ExitTray()
        {
            Send("exit", CancellationToken.None, _ => { });
        }

        /// <returns><c>true</c> if the tray ran it; <c>false</c> to run it here.</returns>
        internal static bool Optimize(Enums.Memory.Optimization.Reason reason, Enums.Memory.Areas areas, CancellationToken cancellationToken, Action<byte, string>? progress)
        {
            return Send(string.Format(CultureInfo.InvariantCulture, "optimize {0} {1}", (int)reason, (int)areas), cancellationToken, line =>
            {
                var parts = line.Split(new[] { ' ' }, 3);
                byte value;

                if (parts.Length == 3 && parts[0] == "progress" && byte.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out value))
                    progress?.Invoke(value, parts[2]);
            });
        }

        /// <summary>
        /// The last optimization the tray ran by itself (automatic, hotkey or its menu), for the window to show.
        /// </summary>
        /// <returns>Its number (from 1, it grows with each run), when it ended and its details; <c>null</c> if there is none or no tray.</returns>
        internal static (long Number, DateTime Time, string Details)? GetLastResult()
        {
            (long Number, DateTime Time, string Details)? result = null;
            var details = new StringBuilder();

            Send("last", CancellationToken.None, line =>
            {
                var parts = line.Split(' ');
                long number, ticks;

                if (parts.Length == 3 && parts[0] == "result"
                    && long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out number)
                    && long.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out ticks)
                    && ticks >= DateTime.MinValue.Ticks && ticks <= DateTime.MaxValue.Ticks)
                    result = (number, new DateTime(ticks, DateTimeKind.Utc).ToLocalTime(), string.Empty);
                else if (line.StartsWith("line ", StringComparison.Ordinal))
                {
                    if (details.Length > 0)
                        details.Append(Environment.NewLine);

                    details.Append(line.Substring(5));
                }
            });

            return result.HasValue ? (result.Value.Number, result.Value.Time, details.ToString()) : null;
        }

        internal static AppTrimResult? TrimApp(string processName)
        {
            AppTrimResult? result = null;

            // A name is one line: the request must not carry another one
            if (processName.IndexOfAny(new[] { '\r', '\n' }) >= 0)
                return null;

            return Send("trim " + processName, CancellationToken.None, line =>
            {
                var parts = line.Split(' ');
                int trimmed, inUse, failed;

                if (parts.Length == 4 && parts[0] == "trimmed"
                    && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out trimmed)
                    && int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out inUse)
                    && int.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out failed))
                    result = new AppTrimResult { Trimmed = trimmed, InUse = inUse, Failed = failed };
            }) ? result : null;
        }

        /// <summary>
        /// Sends a request to the tray and reads its answer until "done".
        /// </summary>
        /// <returns><c>true</c> if the tray took the request; <c>false</c> if there is no tray (window mode off, not running, or not ours).</returns>
        private static bool Send(string request, CancellationToken cancellationToken, Action<string> onLine)
        {
            if (!App.IsWindowMode)
                return false;

            using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut);

            try
            {
                pipe.Connect(ConnectTimeout);

                // Only the tray next to this app: another process could have taken the name first
                uint serverProcessId;

                if (!NativeMethods.GetNamedPipeServerProcessId(pipe.SafePipeHandle, out serverProcessId) || !IsTray(serverProcessId))
                {
                    Logger.Warning("The engine pipe is not served by the tray: optimizing here");
                    return false;
                }

                var writer = new StreamWriter(pipe, new UTF8Encoding(false)) { NewLine = "\n" };
                writer.WriteLine(request);
                writer.Flush();
            }
            catch (Exception e) when (e is TimeoutException || e is IOException || e is UnauthorizedAccessException)
            {
                return false;
            }

            // From here the tray has the request: never run it here too, even if the pipe breaks
            using (cancellationToken.Register(pipe.Dispose))
            {
                try
                {
                    var reader = new StreamReader(pipe, new UTF8Encoding(false));
                    string? line;

                    while ((line = reader.ReadLine()) != null && line != "done")
                        onLine(line);
                }
                catch (Exception e) when (e is IOException || e is ObjectDisposedException)
                {
                    Logger.Debug(e);
                }
            }

            return true;
        }

        private static bool IsTray(uint processId)
        {
            try
            {
                using var process = Process.GetProcessById((int)processId);
                var tray = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(App.Path) ?? string.Empty, Constants.App.TrayExecutable);

                return string.Equals(process.MainModule?.FileName, tray, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception e)
            {
                Logger.Debug(e);
                return false;
            }
        }
    }
}
