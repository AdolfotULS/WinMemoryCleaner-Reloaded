#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization.Json;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

namespace RamSweep
{
    /// <summary>
    /// The text file the "Export diagnostics" button writes: app and system info, settings, memory stats, the system status,
    /// what an automatic run would do and the biggest apps. Only the app's own data and OS info: nothing leaves the machine and no
    /// user file or environment variable is read.
    /// </summary>
    internal static class DiagnosticsReport
    {
        // Settings that are never written (none holds a secret today; this keeps it that way)
        private static readonly string[] _secretNames = { "key", "password", "secret", "token" };

        /// <summary>
        /// Gets the default file name, e.g. "RamSweep-diagnostics-20261216-1530.txt".
        /// </summary>
        internal static string GetDefaultFileName(DateTime now)
        {
            return string.Format(CultureInfo.InvariantCulture, "RamSweep-diagnostics-{0:yyyyMMdd-HHmm}.txt", now);
        }

        /// <summary>
        /// Builds the report.
        /// </summary>
        /// <param name="now">The local time of the report.</param>
        /// <param name="version">The app version.</param>
        /// <param name="osVersion">The OS name and build.</param>
        /// <param name="runtime">The .NET runtime.</param>
        /// <param name="isElevated">Whether the app runs as administrator.</param>
        /// <param name="settings">The settings, as name and text.</param>
        /// <param name="memory">The memory stats.</param>
        /// <param name="status">The system status lines.</param>
        /// <param name="dryRun">The report of an automatic run that changes nothing.</param>
        /// <param name="apps">The biggest apps.</param>
        internal static string Build(DateTime now, string version, string osVersion, string runtime, bool isElevated, IEnumerable<KeyValuePair<string, string>> settings, Memory memory, IEnumerable<StatusLine> status, string dryRun, IEnumerable<AppGroup> apps)
        {
            var culture = CultureInfo.InvariantCulture;
            var report = new StringBuilder();

            report.AppendLine("RamSweep diagnostics");
            report.AppendLine(string.Format(culture, "Created: {0:yyyy-MM-dd HH:mm:ss}", now));
            report.AppendLine();

            report.AppendLine("[App]");
            report.AppendLine("Version: " + version);
            report.AppendLine("Elevated (administrator): " + (isElevated ? "yes" : "no"));
            report.AppendLine("Runtime: " + runtime);
            report.AppendLine("OS: " + osVersion);
            report.AppendLine();

            report.AppendLine("[Settings]");

            foreach (var setting in settings)
                report.AppendLine(setting.Key + ": " + setting.Value);

            report.AppendLine();

            report.AppendLine("[Memory]");
            report.AppendLine("Physical: " + FormatStats(memory.Physical, culture));
            report.AppendLine("Virtual (commit): " + FormatStats(memory.Virtual, culture));
            report.AppendLine("Standby list: " + ReclaimableEstimate.FormatSize(memory.StandbyList.Bytes, culture));
            report.AppendLine("Modified list: " + ReclaimableEstimate.FormatSize(memory.ModifiedList.Bytes, culture));
            report.AppendLine("Compressed: " + ReclaimableEstimate.FormatSize(memory.Compressed.Bytes, culture));
            report.AppendLine();

            report.AppendLine("[System status]");

            foreach (var line in status)
                report.AppendLine(line.Label + ": " + line.Value + (line.Warning != null ? " (warning: " + line.Warning + ")" : string.Empty));

            report.AppendLine();

            report.AppendLine("[Dry run: automatic optimization]");
            report.AppendLine(dryRun.TrimEnd());
            report.AppendLine();

            report.AppendLine("[Top apps]");

            foreach (var app in apps)
                report.AppendLine(string.Format(culture, "{0,9:0.0} MB {1}  x{2}  {3}", app.Bytes / 1048576.0, app.IsPrivate ? "private" : "working set", app.Count, app.DisplayName));

            return report.ToString();
        }

        /// <summary>
        /// Lists every setting of the app (name and text), except the ones that look like a secret.
        /// </summary>
        internal static IList<KeyValuePair<string, string>> DescribeSettings()
        {
            var list = new List<KeyValuePair<string, string>>();

            foreach (var property in typeof(Settings).GetProperties(BindingFlags.Public | BindingFlags.Static).OrderBy(property => property.Name, StringComparer.Ordinal))
            {
                if (property.GetIndexParameters().Length > 0 || _secretNames.Any(secret => property.Name.IndexOf(secret, StringComparison.OrdinalIgnoreCase) >= 0))
                    continue;

                try
                {
                    list.Add(new KeyValuePair<string, string>(property.Name, DescribeValue(property.GetValue(null, null))));
                }
                catch (Exception e)
                {
                    Logger.Debug(e);
                }
            }

            return list;
        }

        /// <summary>
        /// Loads the English texts (the report is in English whatever the app language is).
        /// </summary>
        /// <returns>The texts; <c>null</c> when they cannot be read.</returns>
        internal static Localization? LoadEnglish()
        {
            try
            {
                var resource = Constants.App.LocalizationResourcePath + "English" + Constants.App.EmbeddedResourcePathExtension;

                using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resource))
                {
                    if (stream == null)
                        return null;

                    return (Localization?)new DataContractJsonSerializer(typeof(Localization)).ReadObject(stream);
                }
            }
            catch (Exception e)
            {
                Logger.Debug(e);

                return null;
            }
        }

        /// <summary>
        /// Gets the .NET runtime description.
        /// </summary>
        internal static string GetRuntime()
        {
            try
            {
                return RuntimeInformation.FrameworkDescription;
            }
            catch (Exception e)
            {
                Logger.Debug(e);

                return "unknown";
            }
        }

        /// <summary>
        /// Determines whether the app runs as administrator.
        /// </summary>
        internal static bool IsElevated()
        {
            try
            {
                using (var identity = WindowsIdentity.GetCurrent())
                    return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch (Exception e)
            {
                Logger.Debug(e);

                return false;
            }
        }

        /// <summary>
        /// Formats a color as #RRGGBB (#AARRGGBB when it is not opaque).
        /// </summary>
        internal static string FormatColor(System.Windows.Media.Color color)
        {
            return color.A == 255 ? string.Format(CultureInfo.InvariantCulture, "#{0:X2}{1:X2}{2:X2}", color.R, color.G, color.B) : string.Format(CultureInfo.InvariantCulture, "#{0:X2}{1:X2}{2:X2}{3:X2}", color.A, color.R, color.G, color.B);
        }

        private static string FormatColor(System.Drawing.Color color)
        {
            return FormatColor(System.Windows.Media.Color.FromArgb(color.A, color.R, color.G, color.B));
        }

        private static string DescribeValue(object? value)
        {
            if (value == null)
                return string.Empty;

            if (value is string text)
                return text;

            if (value is System.Windows.Media.SolidColorBrush brush)
                return FormatColor(brush.Color);

            if (value is System.Drawing.SolidBrush drawingBrush)
                return FormatColor(drawingBrush.Color);

            if (value is System.Collections.IEnumerable list)
                return string.Join(", ", list.Cast<object?>().Select(item => Convert.ToString(item, CultureInfo.InvariantCulture)));

            return Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
        }

        private static string FormatStats(MemoryStats stats, CultureInfo culture)
        {
            return string.Format(culture, "used {0} ({1}%), free {2}, total {3}", ReclaimableEstimate.FormatSize(stats.Used.Bytes, culture), stats.Used.Percentage, ReclaimableEstimate.FormatSize(stats.Free.Bytes, culture), ReclaimableEstimate.FormatSize(stats.Total.Bytes, culture));
        }
    }
}
