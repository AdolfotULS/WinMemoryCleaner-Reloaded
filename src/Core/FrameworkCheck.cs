#nullable enable
using Microsoft.Win32;
using System;
using System.Diagnostics;
using System.Globalization;
using System.Windows;

namespace WinMemoryCleaner
{
    /// <summary>
    /// Stops the app with a clear message when .NET Framework 4.8 is missing.
    /// The in-app updater replaces the exe of users who still run the .NET Framework 4.0 build,
    /// and Windows does not warn about the missing runtime because the release ships no .exe.config.
    /// This class only uses .NET Framework 4.0 APIs, so it still runs where the rest of the app cannot.
    /// </summary>
    internal static class FrameworkCheck
    {
        /// <summary>
        /// Exit code when the required runtime is missing (ERROR_OLD_WIN_VERSION).
        /// </summary>
        internal const int ExitCode = 1150;

        /// <summary>
        /// Smallest <c>Release</c> registry value of .NET Framework 4.8.
        /// https://learn.microsoft.com/dotnet/framework/install/how-to-determine-which-versions-are-installed
        /// </summary>
        internal const int MinimumRelease = 528040;

        /// <summary>
        /// Download page of .NET Framework 4.8.
        /// </summary>
        internal const string DownloadUrl = "https://dotnet.microsoft.com/download/dotnet-framework/net48";

        /// <summary>
        /// Last release built for .NET Framework 4.0.
        /// </summary>
        internal const string LegacyReleaseUrl = "https://github.com/AdolfotULS/WinMemoryCleaner-Reloaded/releases/tag/3.0.18";

        private const string ReleaseKey = @"SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full";
        private const string ReleaseValue = "Release";

        /// <summary>
        /// Gets the message shown or logged when the required runtime is missing.
        /// </summary>
        internal static string Message
        {
            get
            {
                return string.Format
                (
                    CultureInfo.InvariantCulture,
                    "{0} requires .NET Framework 4.8, which is not installed on this computer.{1}{1}Install it from:{1}{2}{1}{1}Or keep using version 3.0.18, the last one for .NET Framework 4.0:{1}{3}",
                    Constants.App.Title,
                    Environment.NewLine,
                    DownloadUrl,
                    LegacyReleaseUrl
                );
            }
        }

        /// <summary>
        /// Exits the process when .NET Framework 4.8 is missing. Interactive starts get a message box that offers the download page;
        /// service and headless starts only write the message to the Windows event log.
        /// </summary>
        internal static void Ensure()
        {
            if (IsSupported(GetInstalledRelease()))
                return;

            var commandLine = Environment.GetCommandLineArgs();
            var args = new string[Math.Max(commandLine.Length - 1, 0)];

            if (args.Length > 0)
                Array.Copy(commandLine, 1, args, 0, args.Length);

            if (IsInteractive(args))
                ShowMessage();
            else
                WriteEvent();

            Environment.Exit(ExitCode);
        }

        /// <summary>
        /// Reads the <c>Release</c> value of the installed .NET Framework 4.x.
        /// </summary>
        /// <returns>The value, or <c>null</c> when it is missing (.NET Framework 4.0) or cannot be read.</returns>
        internal static int? GetInstalledRelease()
        {
            try
            {
                using (var key = Registry.LocalMachine.OpenSubKey(ReleaseKey))
                {
                    if (key == null)
                        return null;

                    var value = key.GetValue(ReleaseValue);

                    if (value is int)
                        return (int)value;

                    return null;
                }
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// Determines whether a start shows windows, using the same rules as <see cref="CommandLine" />.
        /// </summary>
        /// <param name="args">The command line arguments.</param>
        /// <returns><c>true</c> for a normal app start in a user session, or a user session whose arguments cannot be parsed; otherwise, <c>false</c>.</returns>
        internal static bool IsInteractive(string[] args)
        {
            if (!Environment.UserInteractive)
                return false;

            try
            {
                return CommandLine.Parse(args, null).StartupType == Enums.StartupType.App;
            }
            catch (Exception)
            {
                return true;
            }
        }

        /// <summary>
        /// Determines whether a <c>Release</c> registry value is .NET Framework 4.8 or later.
        /// </summary>
        /// <param name="release">The value, or <c>null</c> when it is missing.</param>
        /// <returns><c>true</c> when .NET Framework 4.8 or later is installed; otherwise, <c>false</c>.</returns>
        internal static bool IsSupported(int? release)
        {
            return release.HasValue && release.Value >= MinimumRelease;
        }

        private static void ShowMessage()
        {
            try
            {
                var result = MessageBox.Show
                (
                    Message + Environment.NewLine + Environment.NewLine + "Open the .NET Framework 4.8 download page now?",
                    Constants.App.Title,
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Error
                );

                if (result == MessageBoxResult.Yes)
                    Process.Start(DownloadUrl);
            }
            catch (Exception)
            {
                WriteEvent();
            }
        }

        private static void WriteEvent()
        {
            try
            {
                EventLog.WriteEntry(Constants.App.Title, Message, EventLogEntryType.Error, Constants.App.EventId.Error);
            }
            catch (Exception)
            {
                return;
            }
        }
    }
}
