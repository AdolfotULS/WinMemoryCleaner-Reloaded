#nullable enable
using System;
using System.Linq;

namespace RamSweep
{
    /// <summary>
    /// Parsed command line arguments.
    /// </summary>
    internal sealed class CommandLine
    {
        private CommandLine()
        {
            DryRunReason = Enums.Memory.Optimization.Reason.Schedule;
            StartupType = Enums.StartupType.App;
        }

        /// <summary>
        /// Gets the arguments with "-" replaced by "/" and trimmed, or <c>null</c> when there are none.
        /// </summary>
        public string[]? Arguments { get; private set; }

        /// <summary>
        /// Gets a value indicating whether /DryRun was passed: report what an optimization would do, without changing anything.
        /// </summary>
        public bool IsDryRun { get; private set; }

        /// <summary>
        /// Gets the reason the dry run simulates: an automatic run (/DryRun) or a manual one (/DryRun:Manual).
        /// </summary>
        public Enums.Memory.Optimization.Reason DryRunReason { get; private set; }

        /// <summary>
        /// Gets a value indicating whether an /Optimize value has an invalid memory area.
        /// </summary>
        public bool HasInvalidMemoryArea { get; private set; }

        /// <summary>
        /// Gets a value indicating whether /Optimize was passed.
        /// </summary>
        public bool IsOptimize { get; private set; }

        /// <summary>
        /// Gets a value indicating whether /Pause was passed with a value that is not a positive number of minutes.
        /// </summary>
        public bool HasInvalidPauseMinutes { get; private set; }

        /// <summary>
        /// Gets the number of minutes to pause the automatic optimization (/Pause[:minutes]).
        /// </summary>
        public int PauseMinutes { get; private set; } = AutoOptimizationPause.DefaultMinutes;

        /// <summary>
        /// Gets a value indicating whether /Silent was passed.
        /// </summary>
        public bool IsSilent { get; private set; }

        /// <summary>
        /// Gets a value indicating whether the app was started by the updater with its new version.
        /// </summary>
        public bool IsVersionUpdate { get; private set; }

        /// <summary>
        /// Gets a value indicating whether /Window was passed: the tray process shows the icon, so the app shows only its window and ends when it closes.
        /// </summary>
        public bool IsWindow { get; private set; }

        /// <summary>
        /// Gets the memory areas to optimize.
        /// </summary>
        public Enums.Memory.Areas MemoryAreas { get; private set; }

        /// <summary>
        /// Gets the startup type. When several apply, the last argument wins.
        /// </summary>
        public Enums.StartupType StartupType { get; private set; }

        /// <summary>
        /// Parses the command line arguments.
        /// </summary>
        /// <param name="args">The arguments.</param>
        /// <param name="version">The app version, passed as an argument by the updater.</param>
        /// <returns>The parsed command line.</returns>
        public static CommandLine Parse(string[]? args, Version? version)
        {
            var commandLine = new CommandLine();

            if (args == null)
                return commandLine;

            commandLine.Arguments = args.Select(arg => arg.Replace("-", "/").Trim()).ToArray();

            foreach (var argument in commandLine.Arguments.Select(arg => arg.Replace("/", string.Empty)))
            {
                Enums.Memory.Areas area;

                if (TryParseMemoryAreas(argument, out area))
                    commandLine.MemoryAreas |= area;

                if (argument.Equals(Constants.App.CommandLineArgument.Optimize, StringComparison.OrdinalIgnoreCase))
                    commandLine.IsOptimize = true;

                if (argument.StartsWith(Constants.App.CommandLineArgument.Optimize + Constants.App.CommandLineArgument.OptimizeValueSeparator, StringComparison.OrdinalIgnoreCase))
                {
                    commandLine.IsOptimize = true;

                    foreach (var name in argument.Substring(Constants.App.CommandLineArgument.Optimize.Length + 1).Split(Constants.App.CommandLineArgument.OptimizeAreasSeparator))
                    {
                        if (TryParseMemoryAreas(name, out area))
                            commandLine.MemoryAreas |= area;
                        else
                            commandLine.HasInvalidMemoryArea = true;
                    }
                }

                if (argument.Equals(Constants.App.CommandLineArgument.Silent, StringComparison.OrdinalIgnoreCase))
                    commandLine.IsSilent = true;

                if (argument.Equals(Constants.App.CommandLineArgument.Window, StringComparison.OrdinalIgnoreCase))
                    commandLine.IsWindow = true;

                if (argument.Equals(Constants.App.CommandLineArgument.DryRun, StringComparison.OrdinalIgnoreCase))
                    commandLine.IsDryRun = true;

                if (argument.Equals(Constants.App.CommandLineArgument.DryRun + Constants.App.CommandLineArgument.OptimizeValueSeparator + Constants.App.CommandLineArgument.DryRunManual, StringComparison.OrdinalIgnoreCase))
                {
                    commandLine.IsDryRun = true;
                    commandLine.DryRunReason = Enums.Memory.Optimization.Reason.Manual;
                }

                if (commandLine.MemoryAreas != Enums.Memory.Areas.None || commandLine.IsOptimize || commandLine.IsSilent || commandLine.IsDryRun)
                    commandLine.StartupType = Enums.StartupType.Silent;

                if (argument.Equals(Constants.App.CommandLineArgument.Install, StringComparison.OrdinalIgnoreCase))
                    commandLine.StartupType = Enums.StartupType.Installation;

                if (argument.Equals(Constants.App.CommandLineArgument.Pause, StringComparison.OrdinalIgnoreCase))
                    commandLine.StartupType = Enums.StartupType.Pause;

                if (argument.Equals(Constants.App.CommandLineArgument.RestorePreset, StringComparison.OrdinalIgnoreCase))
                    commandLine.StartupType = Enums.StartupType.RestorePreset;

                if (argument.StartsWith(Constants.App.CommandLineArgument.Pause + Constants.App.CommandLineArgument.OptimizeValueSeparator, StringComparison.OrdinalIgnoreCase))
                {
                    commandLine.StartupType = Enums.StartupType.Pause;

                    int minutes;

                    if (AutoOptimizationPause.TryParseMinutes(argument.Substring(Constants.App.CommandLineArgument.Pause.Length + 1), out minutes))
                        commandLine.PauseMinutes = minutes;
                    else
                        commandLine.HasInvalidPauseMinutes = true;
                }

                if (argument.Equals(Constants.App.CommandLineArgument.Reset, StringComparison.OrdinalIgnoreCase))
                    commandLine.StartupType = Enums.StartupType.Reset;

                if (argument.Equals(Constants.App.CommandLineArgument.Resume, StringComparison.OrdinalIgnoreCase))
                    commandLine.StartupType = Enums.StartupType.Resume;

                if (argument.Equals(Constants.App.CommandLineArgument.Service, StringComparison.OrdinalIgnoreCase))
                    commandLine.StartupType = Enums.StartupType.Service;

                if (argument.Equals(Constants.App.CommandLineArgument.Uninstall, StringComparison.OrdinalIgnoreCase))
                    commandLine.StartupType = Enums.StartupType.Uninstallation;

                if (version != null && argument.Equals(version.ToString()))
                    commandLine.IsVersionUpdate = true;
            }

            return commandLine;
        }

        /// <summary>
        /// Parses memory area names. Numeric values (e.g. /255), which Enum.TryParse also accepts, are rejected.
        /// </summary>
        /// <param name="value">The value.</param>
        /// <param name="areas">The memory areas.</param>
        /// <returns><c>true</c> if the value contains only valid memory area names; otherwise, <c>false</c>.</returns>
        public static bool TryParseMemoryAreas(string value, out Enums.Memory.Areas areas)
        {
            areas = Enums.Memory.Areas.None;

            if (string.IsNullOrEmpty(value))
                return false;

            value = value.Trim();

            if (value.Length == 0 || value.Any(c => char.IsDigit(c) || c == '-' || c == '+'))
                return false;

            return Enum.TryParse(value, true, out areas) && areas != Enums.Memory.Areas.None && areas.IsValid();
        }
    }
}
