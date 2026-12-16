#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.ServiceProcess;

namespace RamSweep
{
    /// <summary>
    /// What the SysMain (Superfetch) service is doing.
    /// </summary>
    public enum SysMainState
    {
        /// <summary>It could not be read (or the service does not exist).</summary>
        Unknown,

        /// <summary>It is running.</summary>
        Running,

        /// <summary>It is stopped.</summary>
        Stopped,

        /// <summary>It is turned off (start type disabled).</summary>
        Disabled
    }

    /// <summary>
    /// A line of the system status: a label, its value and, when something is wrong, why.
    /// </summary>
    public sealed class StatusLine
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="StatusLine" /> class.
        /// </summary>
        public StatusLine(string label, string value, string? warning = null, bool isCritical = false)
        {
            Label = label;
            Value = value;
            Warning = warning;
            IsCritical = isCritical;
        }

        /// <summary>Gets the label.</summary>
        public string Label { get; }

        /// <summary>Gets the value.</summary>
        public string Value { get; }

        /// <summary>Gets why the value is a problem; <c>null</c> when it is fine.</summary>
        public string? Warning { get; }

        /// <summary>Gets a value indicating whether the warning is serious (shown with the danger color instead of the warning one).</summary>
        public bool IsCritical { get; }

        /// <summary>Gets a value indicating whether the line has a warning.</summary>
        public bool HasWarning
        {
            get { return Warning != null; }
        }
    }

    /// <summary>
    /// A reading of the system-wide memory state: compression, commit charge, page file, kernel pools and the SysMain service.
    /// </summary>
    public sealed class SystemStatus
    {
        /// <summary>Gets or sets whether memory compression is on; <c>null</c> when the system has none (before Windows 10) or it is unknown.</summary>
        public bool? CompressionEnabled { get; set; }

        /// <summary>Gets or sets the size of the compressed memory, in bytes.</summary>
        public long CompressedBytes { get; set; }

        /// <summary>Gets or sets the committed memory, in bytes (-1 when unknown).</summary>
        public long CommitUsedBytes { get; set; } = -1;

        /// <summary>Gets or sets the commit limit (physical memory plus page files), in bytes (-1 when unknown).</summary>
        public long CommitLimitBytes { get; set; } = -1;

        /// <summary>Gets or sets the kernel non-paged pool, in bytes (-1 when unknown).</summary>
        public long NonPagedPoolBytes { get; set; } = -1;

        /// <summary>Gets or sets the kernel paged pool, in bytes (-1 when unknown).</summary>
        public long PagedPoolBytes { get; set; } = -1;

        /// <summary>Gets or sets the size of the page files, in bytes (0 when there is none, -1 when unknown).</summary>
        public long PageFileBytes { get; set; } = -1;

        /// <summary>Gets or sets the page file in use, in bytes (-1 when unknown).</summary>
        public long PageFileUsedBytes { get; set; } = -1;

        /// <summary>Gets or sets the state of the SysMain service.</summary>
        public SysMainState SysMain { get; set; }

        /// <summary>Gets the commit charge as a percentage of the limit; -1 when unknown.</summary>
        public int CommitPercent
        {
            get { return SystemStatusEvaluator.GetPercent(CommitUsedBytes, CommitLimitBytes); }
        }
    }

    /// <summary>
    /// The thresholds of the system status warnings, and the text of the status lines.
    /// </summary>
    internal static class SystemStatusEvaluator
    {
        /// <summary>
        /// A commit charge above this share of the limit is a warning: allocations start to fail near the limit.
        /// </summary>
        internal const int CommitWarningPercent = 85;

        /// <summary>
        /// The first Windows 10 build: it has memory compression, so a missing one is worth a warning.
        /// </summary>
        internal const int Windows10Build = 10240;

        /// <summary>
        /// Gets <paramref name="part" /> as a percentage of <paramref name="whole" /> (0 to 100); -1 when either is unknown.
        /// </summary>
        internal static int GetPercent(long part, long whole)
        {
            if (part < 0 || whole <= 0)
                return -1;

            return (int)Math.Min(100, Math.Round(part * 100.0 / whole));
        }

        internal static bool IsCommitHigh(int percent)
        {
            return percent > CommitWarningPercent;
        }

        /// <summary>
        /// Determines whether a missing memory compression is a warning: Windows 10 and later have it on by default.
        /// </summary>
        internal static bool IsCompressionMissing(bool? compressionEnabled, int osBuild)
        {
            return compressionEnabled == false && osBuild >= Windows10Build;
        }

        /// <summary>
        /// Builds the status lines in the app language.
        /// </summary>
        /// <param name="status">The reading.</param>
        /// <param name="osBuild">The Windows build number.</param>
        /// <param name="text">The texts.</param>
        /// <param name="culture">The culture.</param>
        internal static IList<StatusLine> CreateLines(SystemStatus status, int osBuild, Localization text, CultureInfo culture)
        {
            var lines = new List<StatusLine>();
            var none = "-";

            // Memory compression
            if (status.CompressionEnabled.HasValue)
            {
                var value = status.CompressionEnabled.Value
                    ? string.Format(culture, "{0} ({1})", text.Enabled, ReclaimableEstimate.FormatSize(status.CompressedBytes, culture))
                    : text.Disabled;

                lines.Add(new StatusLine(text.MemoryCompression, value, IsCompressionMissing(status.CompressionEnabled, osBuild) ? text.WarningCompressionOff : null));
            }

            // Commit charge
            var percent = status.CommitPercent;

            lines.Add(new StatusLine
            (
                text.CommitCharge,
                percent < 0 ? none : string.Format(culture, "{0} / {1} ({2}%)", ReclaimableEstimate.FormatSize(status.CommitUsedBytes, culture), ReclaimableEstimate.FormatSize(status.CommitLimitBytes, culture), percent),
                IsCommitHigh(percent) ? text.WarningCommitHigh : null,
                IsCommitHigh(percent)
            ));

            // Page file
            if (status.PageFileBytes < 0)
                lines.Add(new StatusLine(text.PageFile, none));
            else if (status.PageFileBytes == 0)
                lines.Add(new StatusLine(text.PageFile, text.Disabled, text.WarningNoPageFile));
            else
                lines.Add(new StatusLine(text.PageFile, string.Format(culture, "{0} / {1}", ReclaimableEstimate.FormatSize(Math.Max(0, status.PageFileUsedBytes), culture), ReclaimableEstimate.FormatSize(status.PageFileBytes, culture))));

            // Kernel pools
            lines.Add(new StatusLine
            (
                text.KernelPools,
                status.PagedPoolBytes < 0 || status.NonPagedPoolBytes < 0 ? none : string.Format(culture, "{0} / {1}", ReclaimableEstimate.FormatSize(status.PagedPoolBytes, culture), ReclaimableEstimate.FormatSize(status.NonPagedPoolBytes, culture))
            ));

            // SysMain
            string sysMain;

            switch (status.SysMain)
            {
                case SysMainState.Running:
                    sysMain = text.Running;
                    break;

                case SysMainState.Stopped:
                    sysMain = text.Stopped;
                    break;

                case SysMainState.Disabled:
                    sysMain = text.Disabled;
                    break;

                default:
                    sysMain = none;
                    break;
            }

            lines.Add(new StatusLine("SysMain", sysMain));

            return lines;
        }
    }

    /// <summary>
    /// Reads the system status. Every call fails safe: what cannot be read stays unknown.
    /// </summary>
    internal static class SystemStatusReader
    {
        private static readonly string[] _sysMainServiceNames = { "SysMain", "SuperFetch" };

        /// <summary>
        /// Reads the status (on a background thread: the service query can take a moment).
        /// </summary>
        /// <param name="osBuild">The Windows build number.</param>
        /// <param name="processes">A process snapshot (tells whether memory compression runs); <c>null</c> takes one.</param>
        /// <param name="compressedBytes">The size of the compressed memory, in bytes.</param>
        internal static SystemStatus Read(int osBuild, IList<ProcessEntry>? processes, long compressedBytes)
        {
            var status = new SystemStatus { CompressedBytes = compressedBytes };

            try
            {
                if (osBuild >= SystemStatusEvaluator.Windows10Build)
                    status.CompressionEnabled = IsCompressionRunning(processes ?? ProcessSnapshot.Take());
            }
            catch (Exception e)
            {
                Logger.Debug(e);
            }

            ReadPerformanceInfo(status);
            ReadPageFiles(status);
            status.SysMain = ReadSysMain();

            return status;
        }

        /// <summary>
        /// Determines whether the Memory Compression process exists: it is there while compression is on.
        /// </summary>
        internal static bool IsCompressionRunning(IEnumerable<ProcessEntry> processes)
        {
            foreach (var process in processes)
            {
                if (string.Equals(process.Name, "Memory Compression", StringComparison.OrdinalIgnoreCase) || string.Equals(process.Name, "MemCompression", StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }

        private static void ReadPerformanceInfo(SystemStatus status)
        {
            try
            {
                var size = Marshal.SizeOf(typeof(Structs.Windows.PerformanceInformation));
                var information = new Structs.Windows.PerformanceInformation { Size = size };

                if (!NativeMethods.GetPerformanceInfo(ref information, size))
                {
                    Logger.Debug(new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()), "GetPerformanceInfo failed");
                    return;
                }

                var page = (long)information.PageSize.ToUInt64();

                if (page <= 0)
                    return;

                status.CommitUsedBytes = (long)information.CommitTotal.ToUInt64() * page;
                status.CommitLimitBytes = (long)information.CommitLimit.ToUInt64() * page;
                status.PagedPoolBytes = (long)information.KernelPaged.ToUInt64() * page;
                status.NonPagedPoolBytes = (long)information.KernelNonPaged.ToUInt64() * page;
            }
            catch (Exception e)
            {
                Logger.Debug(e);
            }
        }

        // SYSTEM_PAGEFILE_INFORMATION: a chain of { ULONG NextEntryOffset; ULONG TotalSize; ULONG TotalInUse; ULONG PeakUsage; UNICODE_STRING Name } (sizes in pages)
        private static void ReadPageFiles(SystemStatus status)
        {
            try
            {
                var size = 4096;

                while (size <= 1024 * 1024)
                {
                    var buffer = Marshal.AllocHGlobal(size);

                    try
                    {
                        uint returnLength;
                        var statusCode = NativeMethods.NtQuerySystemInformation(Constants.Windows.SystemInformationClass.SystemPageFileInformation, buffer, (uint)size, out returnLength);

                        if (statusCode == Constants.Windows.NtStatus.InfoLengthMismatch)
                        {
                            size = Math.Max(size * 2, (int)Math.Min(1024 * 1024, returnLength + 1024L));
                            continue;
                        }

                        if (statusCode < 0)
                        {
                            Logger.Debug(ComputerService.CreateNtStatusException(statusCode), "SystemPageFileInformation is not available");
                            return;
                        }

                        var pageSize = (long)Environment.SystemPageSize;
                        var total = 0L;
                        var used = 0L;

                        // No page file: the call succeeds without returning an entry
                        if (returnLength >= 16)
                        {
                            var offset = 0L;

                            while (offset + 16 <= size)
                            {
                                var next = unchecked((uint)Marshal.ReadInt32(buffer, (int)offset));

                                total += (uint)Marshal.ReadInt32(buffer, (int)offset + 4) * pageSize;
                                used += (uint)Marshal.ReadInt32(buffer, (int)offset + 8) * pageSize;

                                if (next == 0)
                                    break;

                                offset += next;
                            }
                        }

                        status.PageFileBytes = total;
                        status.PageFileUsedBytes = used;
                        return;
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(buffer);
                    }
                }
            }
            catch (Exception e)
            {
                Logger.Debug(e);
            }
        }

        private static SysMainState ReadSysMain()
        {
            foreach (var name in _sysMainServiceNames)
            {
                try
                {
                    using (var service = new ServiceController(name))
                    {
                        // Throws when the service does not exist
                        var current = service.Status;

                        if (service.StartType == ServiceStartMode.Disabled)
                            return SysMainState.Disabled;

                        return current == ServiceControllerStatus.Running ? SysMainState.Running : SysMainState.Stopped;
                    }
                }
                catch (Exception e)
                {
                    Logger.Debug(e);
                }
            }

            return SysMainState.Unknown;
        }
    }
}
