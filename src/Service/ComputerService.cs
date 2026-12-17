#nullable enable
using Microsoft.Win32.SafeHandles;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;

namespace RamSweep
{
    /// <summary>
    /// Computer Service
    /// </summary>
    public class ComputerService : IComputerService
    {
        #region Fields

        // "Memory Compression" is the name reported by Process.ProcessName (Windows 10+), "MemCompression" is kept as a fallback
        private static readonly string[] _memoryCompressionProcessNames = { "Memory Compression", "MemCompression" };

        private const int ErrorInvalidParameter = 87; // ERROR_INVALID_PARAMETER: OpenProcess on a process that already exited

        // Processes trimmed recently (all instances, so the app's hotkey and schedule share it), see TrimPlanner.IsRecentlyTrimmed
        private static readonly Dictionary<ProcessKey, TrimRecord> _trimHistory = new Dictionary<ProcessKey, TrimRecord>();
        private static readonly object _trimHistoryLock = new object();

        private Memory _memory = new Memory(new Structs.Windows.MemoryStatusEx());
        private volatile int _memoryListInformationState; // 0 = unknown, 1 = available, -1 = unavailable (privilege not held or not supported)
        private long _lowPriorityStandbyBytes; // The lowest priority part of the standby list, read with it
        private OperatingSystem? _operatingSystem;

        #endregion

        #region Properties

        /// <summary>
        /// Gets the memory info (RAM)
        /// </summary>
        public Memory Memory
        {
            get
            {
                try
                {
                    var memoryStatusEx = new Structs.Windows.MemoryStatusEx();

                    if (!NativeMethods.GlobalMemoryStatusEx(memoryStatusEx))
                        Logger.Error(new Win32Exception(Marshal.GetLastWin32Error()));

                    var memory = new Memory(memoryStatusEx);

                    // Best-effort extra stats (standby list, modified list and compressed memory)
                    long modifiedList;
                    long standbyList;

                    if (TryGetMemoryListSizes(out standbyList, out modifiedList))
                    {
                        memory.ModifiedList = CreateMemorySize(modifiedList, memoryStatusEx.TotalPhys);
                        memory.StandbyList = CreateMemorySize(standbyList, memoryStatusEx.TotalPhys);
                    }

                    memory.Compressed = CreateMemorySize(GetCompressedMemorySize(), memoryStatusEx.TotalPhys);

                    _memory = memory;
                }
                catch (Exception e)
                {
                    Logger.Error(e);
                }

                return _memory;
            }
        }

        /// <summary>
        /// Gets the operating system info
        /// </summary>
        public OperatingSystem OperatingSystem
        {
            get
            {
                if (_operatingSystem == null)
                {
                    var version = GetOperatingSystemVersion();

                    _operatingSystem = new OperatingSystem
                    {
                        Build = Math.Max(version.Build, 0),
                        Is64Bit = IntPtr.Size == 8, // Struct layouts follow the pointer size of the current process
                        IsWindows11OrGreater = version.Major > 10 || (version.Major == 10 && version.Build >= 22000),
                        IsWindows7OrGreater = version >= new Version(6, 1),
                        IsWindows8OrGreater = version >= new Version(6, 2),
                        IsWindows81OrGreater = version >= new Version(6, 3),
                        IsWindowsVistaOrGreater = version >= new Version(6, 0),
                        IsWindowsXpOrGreater = version >= new Version(5, 1)
                    };
                }

                return _operatingSystem;
            }
        }

        #endregion

        #region Events

        /// <summary>
        /// Occurs when [optimize progress is update].
        /// </summary>
        public event Action<byte, string>? OnOptimizeProgressUpdate;

        #endregion

        #region Methods (Computer)

        private static SafeFileHandle? OpenVolumeHandle(string driveLetter)
        {
            if (string.IsNullOrWhiteSpace(driveLetter))
                return null;

            return NativeMethods.CreateFile
            (
                @"\\.\" + driveLetter.TrimEnd(':', '\\') + ":",
                Constants.Windows.File.GenericReadWrite,
                FileShare.Read | FileShare.Write,
                IntPtr.Zero,
                FileMode.Open,
                (int)FileAttributes.Normal | Constants.Windows.File.FlagsNoBuffering,
                IntPtr.Zero
            );
        }

        /// <summary>
        /// Increase the Privilege using a privilege name
        /// </summary>
        /// <param name="privilegeName">The name of the privilege that needs to be increased</param>
        /// <returns></returns>
        private bool SetIncreasePrivilege(string privilegeName)
        {
            using var current = WindowsIdentity.GetCurrent(TokenAccessLevels.Query | TokenAccessLevels.AdjustPrivileges);
            Structs.Windows.TokenPrivileges newState;
            newState.Count = 1;
            newState.Luid = 0L;
            newState.Attr = Constants.Windows.PrivilegeAttribute.Enabled;

            // Retrieves the uid used on a specified system to locally represent the specified privilege name
            if (!NativeMethods.LookupPrivilegeValue(null, privilegeName, ref newState.Luid))
            {
                Logger.Error(new Win32Exception(Marshal.GetLastWin32Error()));
                return false;
            }

            // Enables or disables privileges in a specified access token.
            // It returns TRUE even when the privilege is not held, reporting ERROR_NOT_ALL_ASSIGNED via GetLastError,
            // so the last error must be read immediately and checked in both cases.
            var adjusted = NativeMethods.AdjustTokenPrivileges(current.Token, false, ref newState, 0, IntPtr.Zero, IntPtr.Zero);
            var error = Marshal.GetLastWin32Error();

            if (!adjusted || error == Constants.Windows.SystemErrorCode.ErrorNotAllAssigned)
            {
                Logger.Error(new Win32Exception(error));
                return false;
            }

            return true;
        }

        /// <summary>
        /// Throws a <see cref="Win32Exception" /> when an NTSTATUS code (returned by Nt* functions) indicates failure.
        /// NTSTATUS values are not Win32 error codes and Nt* functions do not set the last Win32 error,
        /// so the status itself is converted instead of reading GetLastError.
        /// </summary>
        /// <param name="status">The NTSTATUS code</param>
        private static void ThrowIfNtStatusFailed(int status)
        {
            // NT_SUCCESS: success and informational codes are non-negative
            if (status >= 0)
                return;

            throw CreateNtStatusException(status);
        }

        /// <summary>
        /// Creates a <see cref="Win32Exception" /> from an NTSTATUS code.
        /// </summary>
        /// <param name="status">The NTSTATUS code</param>
        /// <returns>The exception with the equivalent Win32 error code</returns>
        internal static Win32Exception CreateNtStatusException(int status)
        {
            var error = unchecked((int)NativeMethods.RtlNtStatusToDosError(status));

            // ERROR_MR_MID_NOT_FOUND (317) means there is no Win32 equivalent: report the raw NTSTATUS instead of a misleading message
            if (error == 0 || error == 317)
                return new Win32Exception(error, string.Format(System.Globalization.CultureInfo.InvariantCulture, "NTSTATUS 0x{0:X8}", status));

            return new Win32Exception(error);
        }

        /// <summary>
        /// Creates a <see cref="MemorySize" /> with its percentage relative to the total physical memory.
        /// </summary>
        /// <param name="bytes">The size, in bytes</param>
        /// <param name="totalPhysical">The total physical memory, in bytes</param>
        private static MemorySize CreateMemorySize(long bytes, long totalPhysical)
        {
            var memorySize = new MemorySize(bytes);

            if (bytes > 0 && totalPhysical > 0)
                memorySize.Percentage = (int)Math.Min(100, bytes * 100.0 / totalPhysical);

            return memorySize;
        }

        /// <summary>
        /// Gets the compressed memory size: the working set of the "Memory Compression" process (Windows 10+).
        /// Its working set is read from the process snapshot, so no handle to the protected process is required.
        /// </summary>
        /// <returns>The size in bytes, or 0 when the process is not found</returns>
        private static long GetCompressedMemorySize()
        {
            try
            {
                foreach (var name in _memoryCompressionProcessNames)
                {
                    var processes = Process.GetProcessesByName(name);

                    try
                    {
                        if (processes.Length == 0)
                            continue;

                        var size = 0L;

                        foreach (var process in processes)
                            size += process.WorkingSet64;

                        return size;
                    }
                    finally
                    {
                        foreach (var process in processes)
                            process.Dispose();
                    }
                }
            }
            catch (Exception e)
            {
                Logger.Debug(e);
            }

            return 0;
        }

        /// <summary>
        /// Gets the real operating system version using RtlGetVersion, which is not affected by the manifest compatibility shims.
        /// Falls back to <see cref="Environment.OSVersion" /> on failure.
        /// </summary>
        /// <returns>The operating system version (major, minor, build)</returns>
        internal static Version GetOperatingSystemVersion()
        {
            try
            {
                var osVersionInfoEx = new Structs.Windows.OsVersionInfoEx();
                osVersionInfoEx.OsVersionInfoSize = Marshal.SizeOf(typeof(Structs.Windows.OsVersionInfoEx));

                if (NativeMethods.RtlGetVersion(ref osVersionInfoEx) >= 0 && osVersionInfoEx.MajorVersion > 0)
                    return new Version(osVersionInfoEx.MajorVersion, osVersionInfoEx.MinorVersion, Math.Max(osVersionInfoEx.BuildNumber, 0));
            }
            catch (Exception e)
            {
                Logger.Debug(e);
            }

            var version = Environment.OSVersion.Version;

            return new Version(version.Major, version.Minor, Math.Max(version.Build, 0));
        }

        /// <summary>
        /// Takes a case-insensitive snapshot of the process exclusion list, with and without the ".exe" extension.
        /// The UI thread can modify the list while an optimization runs on a background thread,
        /// so it is copied first and the copy is retried when a concurrent change invalidates the enumeration.
        /// </summary>
        /// <returns>The process names to exclude</returns>
        internal static HashSet<string> GetProcessExclusionListSnapshot()
        {
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    var snapshot = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                    foreach (var name in Settings.ProcessExclusionList)
                    {
                        if (string.IsNullOrWhiteSpace(name))
                            continue;

                        var processName = name.Trim();

                        snapshot.Add(processName);

                        if (processName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                            snapshot.Add(processName.Substring(0, processName.Length - 4));
                        else
                            snapshot.Add(processName + ".exe");
                    }

                    return snapshot;
                }
                catch (InvalidOperationException)
                {
                    if (attempt >= 3)
                        throw;
                }
            }
        }

        /// <summary>
        /// Determines whether an NTSTATUS code means the information class is not supported
        /// (e.g. Combined Page List with VBS/HVCI enabled).
        /// </summary>
        /// <param name="status">The NTSTATUS code</param>
        private static bool IsNtStatusNotSupported(int status)
        {
            return status == Constants.Windows.NtStatus.NotSupported || status == Constants.Windows.NtStatus.InvalidInfoClass;
        }

        /// <summary>
        /// Sends a file system control code (without input/output buffers) to a volume and logs the Win32 error on failure.
        /// ERROR_INVALID_FUNCTION and ERROR_NOT_SUPPORTED mean the control code is not supported on this volume (debug log only).
        /// </summary>
        /// <param name="handle">The volume handle</param>
        /// <param name="controlCode">The control code</param>
        /// <param name="controlCodeName">The control code name (for the log)</param>
        /// <param name="volume">The volume name (for the log)</param>
        private static void SendVolumeControlCode(SafeFileHandle handle, int controlCode, string controlCodeName, string volume)
        {
            int bytesReturned;

            if (NativeMethods.DeviceIoControl(handle, controlCode, IntPtr.Zero, 0, IntPtr.Zero, 0, out bytesReturned, IntPtr.Zero))
                return;

            var error = Marshal.GetLastWin32Error();

            if (error == Constants.Windows.SystemErrorCode.ErrorInvalidFunction || error == Constants.Windows.SystemErrorCode.ErrorNotSupported)
                Logger.Debug(string.Format(CultureInfo.InvariantCulture, "{0} is not supported on volume {1}", controlCodeName, volume));
            else
                Logger.Warning(string.Format(CultureInfo.InvariantCulture, "{0} failed on volume {1}: {2}", controlCodeName, volume, new Win32Exception(error).Message));
        }

        /// <summary>
        /// Gets the standby list and modified list sizes using NtQuerySystemInformation(SystemMemoryListInformation).
        /// Requires SeProfileSingleProcessPrivilege. Best-effort: once it fails, it is not queried again.
        /// </summary>
        /// <param name="standbyList">The standby list size (all priorities), in bytes</param>
        /// <param name="modifiedList">The modified list size, in bytes</param>
        /// <returns><c>true</c> if the sizes were read; otherwise, <c>false</c></returns>
        private bool TryGetMemoryListSizes(out long standbyList, out long modifiedList)
        {
            standbyList = 0;
            modifiedList = 0;

            if (_memoryListInformationState < 0)
                return false;

            try
            {
                if (!OperatingSystem.HasStandbyList)
                {
                    _memoryListInformationState = -1;
                    return false;
                }

                // The privilege is process-wide and stays enabled, so it is requested only once (avoids logging on every refresh)
                if (_memoryListInformationState == 0)
                {
                    if (!SetIncreasePrivilege(Constants.Windows.Privilege.SeProfSingleProcessName))
                    {
                        _memoryListInformationState = -1;
                        return false;
                    }

                    _memoryListInformationState = 1;
                }

                // SYSTEM_MEMORY_LIST_INFORMATION (all fields are ULONG_PTR):
                // [0] ZeroPageCount, [1] FreePageCount, [2] ModifiedPageCount, [3] ModifiedNoWritePageCount, [4] BadPageCount,
                // [5..12] PageCountByPriority (standby pages per priority), [13..20] RepurposedPagesByPriority, [21] ModifiedPageCountPageFile
                const int fields = 22;
                var length = fields * IntPtr.Size;
                var buffer = Marshal.AllocHGlobal(length);

                try
                {
                    uint returnLength;
                    var status = NativeMethods.NtQuerySystemInformation(Constants.Windows.SystemInformationClass.SystemMemoryListInformation, buffer, (uint)length, out returnLength);

                    if (status < 0)
                    {
                        _memoryListInformationState = -1;
                        Logger.Debug(CreateNtStatusException(status), "SystemMemoryListInformation is not available");
                        return false;
                    }

                    var pageSize = (long)Environment.SystemPageSize;

                    if (pageSize <= 0)
                        pageSize = 4096;

                    modifiedList = Marshal.ReadIntPtr(buffer, 2 * IntPtr.Size).ToInt64() * pageSize;

                    for (var i = 5; i <= 12; i++)
                        standbyList += Marshal.ReadIntPtr(buffer, i * IntPtr.Size).ToInt64() * pageSize;

                    // Priority 0 is what the low priority purge discards first (the estimate counts only this part)
                    Interlocked.Exchange(ref _lowPriorityStandbyBytes, Marshal.ReadIntPtr(buffer, 5 * IntPtr.Size).ToInt64() * pageSize);

                    return true;
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }
            catch (Exception e)
            {
                _memoryListInformationState = -1;
                Logger.Debug(e);
                return false;
            }
        }

        #endregion

        #region Methods (Memory)

        /// <summary>
        /// Optimize the computer
        /// </summary>
        /// <param name="reason">Optimization reason</param>
        /// <param name="areas">Memory areas</param>
        public void Optimize(Enums.Memory.Optimization.Reason reason, Enums.Memory.Areas areas)
        {
            Optimize(reason, areas, CancellationToken.None);
        }

        /// <summary>
        /// Optimize the computer, stopping between steps (and between processes in the working set step) once cancellation is requested.
        /// A step already running is not interrupted.
        /// </summary>
        /// <param name="reason">Optimization reason</param>
        /// <param name="areas">Memory areas</param>
        /// <param name="cancellationToken">Stops the run (e.g. the user is back during an away-time maintenance pass)</param>
        public void Optimize(Enums.Memory.Optimization.Reason reason, Enums.Memory.Areas areas, CancellationToken cancellationToken)
        {
            if (areas == Enums.Memory.Areas.None)
                return;

            // The window started by the tray (/Window) lets the tray's engine run it
            if (EngineClient.Optimize(reason, areas, cancellationToken, OnOptimizeProgressUpdate))
                return;

            var errorRuntime = new TimeSpan();
            var infoRuntime = new TimeSpan();
            var optimizationReason = reason.ToString();
            var stopwatch = new Stopwatch();
            var value = (byte)0;

            var error = new LogOptimizationData { Reason = optimizationReason };
            var info = new LogOptimizationData { Reason = optimizationReason };

            // Everything a run excludes or protects is computed inside its own step, so overlapping optimizations (schedule and hotkey) never share it
            foreach (var step in GetOptimizationSteps(areas, reason, cancellationToken))
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    Logger.Debug(string.Format(CultureInfo.InvariantCulture, "Optimization stopped before {0} (cancelled)", step.Area));
                    break;
                }

                try
                {
                    // Read the event once: an unsubscribe between the check and the call would otherwise throw
                    var progress = OnOptimizeProgressUpdate;

                    if (progress != null)
                    {
                        value++;
                        progress(value, step.Name);
                    }

                    stopwatch.Restart();

                    step.Optimize();

                    info.MemoryAreas.Add(new LogOptimizationDataMemoryArea
                    {
                        Name = step.Area.ToString(),
                        Duration = FormatDuration(stopwatch.Elapsed)
                    });

                    infoRuntime = infoRuntime.Add(stopwatch.Elapsed);
                }
                catch (Exception e)
                {
                    error.MemoryAreas.Add(new LogOptimizationDataMemoryArea
                    {
                        Name = step.Area.ToString(),
                        Duration = FormatDuration(stopwatch.Elapsed),
                        Error = e.GetMessage()
                    });

                    errorRuntime = errorRuntime.Add(stopwatch.Elapsed);
                }
            }

            // Garbage Collector
            try
            {
                var progress = OnOptimizeProgressUpdate;

                if (progress != null)
                {
                    value++;
                    progress(value, Localizer.String.GarbageCollector);
                }

                App.ReleaseMemory();
            }
            catch
            {
                // ignored
            }

            // Log
            try
            {
                // Info
                if (info.MemoryAreas.Any())
                {
                    info.Duration = FormatDuration(infoRuntime);

                    Logger.Log(new Log(Enums.Log.Levels.Information, Localizer.String.MemoryOptimized, info, eventId: Constants.App.EventId.OptimizationCompleted));
                }
                // Error
                if (error.MemoryAreas.Any())
                {
                    error.Duration = FormatDuration(errorRuntime);

                    Logger.Log(new Log(Enums.Log.Levels.Error, Localizer.String.Invalid, error, eventId: Constants.App.EventId.OptimizationFailed));
                }
            }
            catch
            {
                // ignored
            }
        }

        /// <summary>
        /// Formats an optimization duration for the log, in seconds with a dot as the decimal separator on every machine.
        /// </summary>
        /// <param name="duration">The duration.</param>
        /// <returns>The formatted duration.</returns>
        internal static string FormatDuration(TimeSpan duration)
        {
            return duration.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Gets the optimization steps of a manual run for the selected memory areas, in the order they run.
        /// </summary>
        /// <param name="areas">The memory areas.</param>
        /// <returns>The steps to run.</returns>
        internal IList<OptimizationStep> GetOptimizationSteps(Enums.Memory.Areas areas)
        {
            return GetOptimizationSteps(areas, Enums.Memory.Optimization.Reason.Manual);
        }

        /// <summary>
        /// Gets the optimization steps for the selected memory areas, in the order they run:
        /// <list type="number">
        /// <item>Modified page list: writes dirty pages to disk, which moves them to the standby list, so the purge below can free them too.</item>
        /// <item>Standby list: purged before anything is trimmed. Purging it after the working set step would discard the pages that step
        /// just moved there, and the apps would have to read them back from disk (hard faults: the stutter/freeze this order avoids).</item>
        /// <item>System file cache, then modified file cache: the cache trimmed first is flushed with the volumes.</item>
        /// <item>Combined page list and registry cache: independent of the lists above.</item>
        /// <item>Working set: last, so the trimmed pages stay on the standby list and an app that needs them back gets them from RAM (soft fault).</item>
        /// </list>
        /// </summary>
        /// <param name="areas">The memory areas.</param>
        /// <param name="reason">The optimization reason (automatic runs trim with <see cref="TrimPlanner" /> rules).</param>
        /// <returns>The steps to run.</returns>
        internal IList<OptimizationStep> GetOptimizationSteps(Enums.Memory.Areas areas, Enums.Memory.Optimization.Reason reason)
        {
            return GetOptimizationSteps(areas, reason, CancellationToken.None);
        }

        /// <summary>
        /// Gets the optimization steps (see <see cref="GetOptimizationSteps(Enums.Memory.Areas, Enums.Memory.Optimization.Reason)" />).
        /// An away-time maintenance pass flushes the combined page list last: it cannot be interrupted, so it runs only if the user is still away.
        /// </summary>
        /// <param name="areas">The memory areas.</param>
        /// <param name="reason">The optimization reason.</param>
        /// <param name="cancellationToken">Stops the working set step between processes.</param>
        /// <returns>The steps to run.</returns>
        internal IList<OptimizationStep> GetOptimizationSteps(Enums.Memory.Areas areas, Enums.Memory.Optimization.Reason reason, CancellationToken cancellationToken)
        {
            var steps = new List<OptimizationStep>();

            if ((areas & Enums.Memory.Areas.ModifiedPageList) != 0)
                steps.Add(new OptimizationStep(Enums.Memory.Areas.ModifiedPageList, Localizer.String.ModifiedPageList, OptimizeModifiedPageList));

            if ((areas & (Enums.Memory.Areas.StandbyList | Enums.Memory.Areas.StandbyListLowPriority)) != 0)
            {
                var lowPriority = (areas & Enums.Memory.Areas.StandbyListLowPriority) != 0 && (areas & Enums.Memory.Areas.StandbyList) == 0;

                steps.Add(new OptimizationStep(lowPriority ? Enums.Memory.Areas.StandbyListLowPriority : Enums.Memory.Areas.StandbyList, lowPriority ? Localizer.String.StandbyListLowPriority : Localizer.String.StandbyList, () => OptimizeStandbyList(lowPriority)));
            }

            if ((areas & Enums.Memory.Areas.SystemFileCache) != 0)
                steps.Add(new OptimizationStep(Enums.Memory.Areas.SystemFileCache, Localizer.String.SystemFileCache, OptimizeSystemFileCache));

            if ((areas & Enums.Memory.Areas.ModifiedFileCache) != 0)
                steps.Add(new OptimizationStep(Enums.Memory.Areas.ModifiedFileCache, Localizer.String.ModifiedFileCache, OptimizeModifiedFileCache));

            if ((areas & Enums.Memory.Areas.CombinedPageList) != 0)
                steps.Add(new OptimizationStep(Enums.Memory.Areas.CombinedPageList, Localizer.String.CombinedPageList, OptimizeCombinedPageList));

            if ((areas & Enums.Memory.Areas.RegistryCache) != 0)
                steps.Add(new OptimizationStep(Enums.Memory.Areas.RegistryCache, Localizer.String.RegistryCache, OptimizeRegistryCache));

            if ((areas & Enums.Memory.Areas.WorkingSet) != 0)
                steps.Add(new OptimizationStep(Enums.Memory.Areas.WorkingSet, Localizer.String.WorkingSet, () => OptimizeWorkingSet(reason, cancellationToken)));

            if (reason == Enums.Memory.Optimization.Reason.Away)
            {
                var combinedPageList = steps.FindIndex(step => step.Area == Enums.Memory.Areas.CombinedPageList);

                if (combinedPageList >= 0)
                {
                    var step = steps[combinedPageList];

                    steps.RemoveAt(combinedPageList);
                    steps.Add(step);
                }
            }

            return steps;
        }

        /// <summary>
        /// Optimize the combined page list.
        /// </summary>
        private void OptimizeCombinedPageList()
        {
            // Windows minimum version
            if (!OperatingSystem.HasCombinedPageList)
                throw new Exception(string.Format(Localizer.Culture, Localizer.String.ErrorMemoryAreaOptimizationNotSupported, Localizer.String.CombinedPageList));

            // Check privilege
            if (!SetIncreasePrivilege(Constants.Windows.Privilege.SeProfSingleProcessName))
                throw new Exception(string.Format(Localizer.Culture, Localizer.String.ErrorAdminPrivilegeRequired, Constants.Windows.Privilege.SeProfSingleProcessName));

            var handle = default(GCHandle);

            try
            {
                var memoryCombineInformationEx = new Structs.Windows.MemoryCombineInformationEx();

                handle = GCHandle.Alloc(memoryCombineInformationEx, GCHandleType.Pinned);

                var status = NativeMethods.NtSetSystemInformation(Constants.Windows.SystemInformationClass.SystemCombinePhysicalMemoryInformation, handle.AddrOfPinnedObject(), (uint)Marshal.SizeOf(memoryCombineInformationEx));

                // Memory combining can be unavailable (e.g. VBS/HVCI enabled): not an error
                if (IsNtStatusNotSupported(status))
                {
                    Logger.Debug(string.Format(CultureInfo.InvariantCulture, "Combined page list is not supported on this system (NTSTATUS 0x{0:X8})", status));
                    return;
                }

                ThrowIfNtStatusFailed(status);
            }
            finally
            {
                try
                {
                    if (handle.IsAllocated)
                        handle.Free();
                }
                catch (InvalidOperationException)
                {
                    // ignored
                }
            }
        }

        /// <summary>
        /// Optimize the modified file cache.
        /// </summary>
        private void OptimizeModifiedFileCache()
        {
            // Windows minimum version
            if (!OperatingSystem.HasModifiedFileCache)
                throw new Exception(string.Format(Localizer.Culture, Localizer.String.ErrorMemoryAreaOptimizationNotSupported, Localizer.String.ModifiedFileCache));

            var errors = new StringBuilder();

            foreach (var drive in DriveInfo.GetDrives())
            {
                if (drive == null || drive.DriveType != DriveType.Fixed || string.IsNullOrWhiteSpace(drive.Name))
                    continue;

                using var handle = OpenVolumeHandle(drive.Name);
                if (handle == null || handle.IsInvalid)
                    continue;

                // Failures are logged per volume (not supported on this volume = debug log only) and do not stop the flush
                if (OperatingSystem.IsWindows7OrGreater)
                {
                    SendVolumeControlCode(handle, Constants.Windows.Drive.IoControlResetWriteOrder, "FSCTL_RESET_WRITE_ORDER", drive.Name);

                    if (OperatingSystem.IsWindows8OrGreater)
                        SendVolumeControlCode(handle, Constants.Windows.Drive.FsctlDiscardVolumeCache, "FSCTL_DISCARD_VOLUME_CACHE", drive.Name);
                }

                if (!NativeMethods.FlushFileBuffers(handle))
                {
                    if (errors.Length > 0)
                        errors.Append(" | ");

                    errors.Append(string.Format(Localizer.Culture, "{0}: {1}", drive.Name, new Win32Exception(Marshal.GetLastWin32Error()).Message));
                }
            }

            if (errors.Length > 0)
                throw new Exception(errors.ToString());
        }

        /// <summary>
        /// Optimize the modified page list.
        /// </summary>
        private void OptimizeModifiedPageList()
        {
            // Windows minimum version
            if (!OperatingSystem.HasModifiedPageList)
                throw new Exception(string.Format(Localizer.Culture, Localizer.String.ErrorMemoryAreaOptimizationNotSupported, Localizer.String.ModifiedPageList));

            // Check privilege
            if (!SetIncreasePrivilege(Constants.Windows.Privilege.SeProfSingleProcessName))
                throw new Exception(string.Format(Localizer.Culture, Localizer.String.ErrorAdminPrivilegeRequired, Constants.Windows.Privilege.SeProfSingleProcessName));

            var handle = GCHandle.Alloc(Constants.Windows.SystemMemoryListCommand.MemoryFlushModifiedList, GCHandleType.Pinned);

            try
            {
                ThrowIfNtStatusFailed(NativeMethods.NtSetSystemInformation(Constants.Windows.SystemInformationClass.SystemMemoryListInformation, handle.AddrOfPinnedObject(), (uint)Marshal.SizeOf(Constants.Windows.SystemMemoryListCommand.MemoryFlushModifiedList)));
            }
            finally
            {
                try
                {
                    if (handle.IsAllocated)
                        handle.Free();
                }
                catch (InvalidOperationException)
                {
                    // ignored
                }
            }
        }

        /// <summary>
        /// Optimize the registry cache.
        /// </summary>
        private void OptimizeRegistryCache()
        {
            // Windows minimum version
            if (!OperatingSystem.HasRegistryHive)
                throw new Exception(string.Format(Localizer.Culture, Localizer.String.ErrorMemoryAreaOptimizationNotSupported, Localizer.String.RegistryCache));

            ThrowIfNtStatusFailed(NativeMethods.NtSetSystemInformation(Constants.Windows.SystemInformationClass.SystemRegistryReconciliationInformation, IntPtr.Zero, 0));
        }

        /// <summary>
        /// Optimize the standby list.
        /// </summary>
        /// <param name="lowPriority">if set to <c>true</c> [low priority].</param>
        private void OptimizeStandbyList(bool lowPriority = false)
        {
            // Windows minimum version
            if (!OperatingSystem.HasStandbyList)
                throw new Exception(string.Format(Localizer.Culture, Localizer.String.ErrorMemoryAreaOptimizationNotSupported, Localizer.String.StandbyList));

            // Check privilege
            if (!SetIncreasePrivilege(Constants.Windows.Privilege.SeProfSingleProcessName))
                throw new Exception(string.Format(Localizer.Culture, Localizer.String.ErrorAdminPrivilegeRequired, Constants.Windows.Privilege.SeProfSingleProcessName));

            object memoryPurgeStandbyList = lowPriority ? Constants.Windows.SystemMemoryListCommand.MemoryPurgeLowPriorityStandbyList : Constants.Windows.SystemMemoryListCommand.MemoryPurgeStandbyList;
            var handle = GCHandle.Alloc(memoryPurgeStandbyList, GCHandleType.Pinned);

            try
            {
                ThrowIfNtStatusFailed(NativeMethods.NtSetSystemInformation(Constants.Windows.SystemInformationClass.SystemMemoryListInformation, handle.AddrOfPinnedObject(), (uint)Marshal.SizeOf(memoryPurgeStandbyList)));
            }
            finally
            {
                try
                {
                    if (handle.IsAllocated)
                        handle.Free();
                }
                catch (InvalidOperationException)
                {
                    // ignored
                }
            }
        }

        /// <summary>
        /// Optimize the system file cache.
        /// </summary>
        private void OptimizeSystemFileCache()
        {
            // Windows minimum version
            if (!OperatingSystem.HasSystemFileCache)
                throw new Exception(string.Format(Localizer.Culture, Localizer.String.ErrorMemoryAreaOptimizationNotSupported, Localizer.String.SystemFileCache));

            // Check privilege
            if (!SetIncreasePrivilege(Constants.Windows.Privilege.SeIncreaseQuotaName))
                throw new Exception(string.Format(Localizer.Culture, Localizer.String.ErrorAdminPrivilegeRequired, Constants.Windows.Privilege.SeIncreaseQuotaName));

            var handle = default(GCHandle);
            int status;

            try
            {
                object systemFileCacheInformation;

                if (IntPtr.Size == 8) // Struct layout follows the pointer size of the current process
                    systemFileCacheInformation = new Structs.Windows.SystemFileCacheInformation64 { MinimumWorkingSet = -1L, MaximumWorkingSet = -1L };
                else
                    systemFileCacheInformation = new Structs.Windows.SystemFileCacheInformation32 { MinimumWorkingSet = int.MaxValue, MaximumWorkingSet = int.MaxValue };

                handle = GCHandle.Alloc(systemFileCacheInformation, GCHandleType.Pinned);

                status = NativeMethods.NtSetSystemInformation(Constants.Windows.SystemInformationClass.SystemFileCacheInformation, handle.AddrOfPinnedObject(), (uint)Marshal.SizeOf(systemFileCacheInformation));
            }
            finally
            {
                try
                {
                    if (handle.IsAllocated)
                        handle.Free();
                }
                catch (InvalidOperationException)
                {
                    // ignored
                }
            }

            // Primary path succeeded: the cache was already flushed, do not flush it twice
            if (status >= 0)
                return;

            // Fallback: SetSystemFileCacheSize with (SIZE_T)-1 also flushes the system file cache
            Logger.Debug(CreateNtStatusException(status), "SystemFileCacheInformation failed, falling back to SetSystemFileCacheSize");

            var fileCacheSize = IntPtr.Subtract(IntPtr.Zero, 1); // Flush

            if (!NativeMethods.SetSystemFileCacheSize(fileCacheSize, fileCacheSize, 0))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        /// <summary>
        /// Creates what the working set step of a run knows to pick the processes to trim (shared with <see cref="GetDryRunReport" />).
        /// Manual runs only honor the exclusion list. Automatic runs also skip other sessions, the apps in use
        /// (with <see cref="Settings.ExcludeForegroundApp" />), recently trimmed processes and, while the app samples them
        /// (not in the service or a one-shot run) and memory is not critically low, the processes that were not idle for
        /// <see cref="Settings.AutoOptimizationIdleMinutes" /> minutes.
        /// </summary>
        /// <param name="reason">The optimization reason.</param>
        /// <param name="processes">The running processes.</param>
        /// <param name="now">The current time (UTC).</param>
        /// <returns>The context.</returns>
        internal TrimContext CreateTrimContext(Enums.Memory.Optimization.Reason reason, IList<ProcessEntry> processes, DateTime now)
        {
            var isAutomatic = reason != Enums.Memory.Optimization.Reason.Manual;
            var context = new TrimContext(isAutomatic, now) { ExcludedNames = GetProcessExclusionListSnapshot() };

            if (!isAutomatic)
                return context;

            context.OwnSessionId = ProcessProtection.GetOwnSessionId();
            context.History = GetTrimHistory(now);

            if (Settings.ExcludeForegroundApp)
                context.Protected = ProcessProtection.GetProtectedProcesses(processes);

            var idleMinutes = Settings.AutoOptimizationIdleMinutes;
            var tracker = ProcessActivityTracker.Current;

            if (idleMinutes > 0 && tracker.IsActive(now) && !OptimizationPolicy.HasLowAvailableMemory(Memory))
            {
                var minimum = TimeSpan.FromMinutes(idleMinutes);

                context.IsIdle = key => tracker.IsIdle(key, now, minimum);
            }

            return context;
        }

        /// <summary>
        /// Describes what an optimization would do, without changing anything: the memory areas, in the order they would run,
        /// and what the working set step would do with every process (and why it would skip it).
        /// </summary>
        /// <param name="reason">The optimization reason the run simulates.</param>
        /// <param name="areas">The selected memory areas.</param>
        /// <returns>The report (English, for the log and the console).</returns>
        public string GetDryRunReport(Enums.Memory.Optimization.Reason reason, Enums.Memory.Areas areas)
        {
            var reportByTray = EngineClient.GetDryRunReport(reason, areas);

            if (reportByTray != null)
                return reportByTray;

            var report = new StringBuilder();
            var isAutomatic = reason != Enums.Memory.Optimization.Reason.Manual;
            var effectiveAreas = OptimizationPolicy.GetMemoryAreas(reason, areas, Memory);

            report.AppendLine(string.Format(CultureInfo.InvariantCulture, "Dry run ({0} optimization): nothing is changed.", isAutomatic ? "automatic" : "manual"));
            report.AppendLine(string.Format(CultureInfo.InvariantCulture, "Selected areas: {0}", areas));

            var steps = GetOptimizationSteps(effectiveAreas, reason);

            report.AppendLine(string.Format(CultureInfo.InvariantCulture, "Areas that would run, in order: {0}", steps.Count > 0 ? string.Join(", ", steps.Select(step => step.Area.ToString()).ToArray()) : "none"));

            if ((effectiveAreas & Enums.Memory.Areas.WorkingSet) == 0)
                return report.ToString();

            if (!isAutomatic && Settings.ProcessExclusionList.Count == 0)
            {
                report.AppendLine("Working set: every process at once (system-wide), there is no exclusion list.");
                return report.ToString();
            }

            var now = DateTime.UtcNow;
            var processes = ProcessSnapshot.Take();
            var context = CreateTrimContext(reason, processes, now);
            var candidates = TrimPlanner.Plan(processes, context);

            if (isAutomatic && context.IsIdle == null)
                report.AppendLine("Idle filter: not applied (off, memory critically low, or no activity history in this process).");

            report.AppendLine(string.Format(CultureInfo.InvariantCulture, "Working set: the trim stops after {0:0} s; processes still waiting then are skipped (budget).", TrimPlanner.GetBudget(isAutomatic).TotalSeconds));
            report.AppendLine(string.Format(CultureInfo.InvariantCulture, "{0,-16} {1,10}  {2}", "Decision", "Working set", "Process"));

            foreach (var candidate in candidates)
                report.AppendLine(string.Format(CultureInfo.InvariantCulture, "{0,-16} {1,7:0.0} MB  {2}", candidate.Decision, candidate.Process.WorkingSet / 1048576.0, candidate.Process));

            report.Append(FormatTrimSummary(candidates));

            return report.ToString();
        }

        /// <summary>
        /// Summarizes how many processes got each decision.
        /// </summary>
        /// <param name="candidates">The candidates.</param>
        /// <returns>The summary, e.g. "Trim: 12, Protected: 4".</returns>
        internal static string FormatTrimSummary(IEnumerable<TrimCandidate> candidates)
        {
            return string.Join(", ", candidates
                .GroupBy(candidate => candidate.Decision)
                .OrderBy(group => group.Key)
                .Select(group => string.Format(CultureInfo.InvariantCulture, "{0}: {1}", group.Key, group.Count()))
                .ToArray());
        }

        /// <summary>
        /// Gets a copy of the recent trims, forgetting the ones older than <see cref="TrimPlanner.RetrimWindow" />.
        /// </summary>
        /// <param name="now">The current time (UTC).</param>
        private static Dictionary<ProcessKey, TrimRecord> GetTrimHistory(DateTime now)
        {
            lock (_trimHistoryLock)
            {
                foreach (var old in _trimHistory.Where(pair => now - pair.Value.Time >= TrimPlanner.RetrimWindow || now < pair.Value.Time).Select(pair => pair.Key).ToList())
                    _trimHistory.Remove(old);

                return new Dictionary<ProcessKey, TrimRecord>(_trimHistory);
            }
        }

        /// <summary>
        /// Determines whether an opened process is the one in the snapshot (same start time), so a reused process ID is not trimmed.
        /// </summary>
        /// <param name="snapshotCreateTime">The start time in the snapshot (0 when unknown: nothing to compare).</param>
        /// <param name="actualCreateTime">The start time of the opened process; <c>null</c> when it could not be read.</param>
        internal static bool IsSameProcess(long snapshotCreateTime, long? actualCreateTime)
        {
            if (snapshotCreateTime == 0)
                return true;

            return actualCreateTime.HasValue && actualCreateTime.Value == snapshotCreateTime;
        }

        private static void RecordTrim(ProcessEntry process, DateTime now)
        {
            // Without a start time a reused ID could be taken for the same process
            if (process.CreateTime == 0)
                return;

            lock (_trimHistoryLock)
                _trimHistory[process.Key] = new TrimRecord(now, process.WorkingSet);
        }

        /// <summary>
        /// Gets the access a handle needs to trim a process.
        /// </summary>
        private int GetTrimProcessAccess()
        {
            // PROCESS_QUERY_LIMITED_INFORMATION does not exist before Windows Vista
            return Constants.Windows.ProcessAccess.SetQuota | (OperatingSystem.IsWindowsVistaOrGreater ? Constants.Windows.ProcessAccess.QueryLimitedInformation : Constants.Windows.ProcessAccess.QueryInformation);
        }

        /// <summary>
        /// Empties the working set of one process (only if it is still the one that was planned) and remembers it.
        /// </summary>
        /// <param name="process">The process in the snapshot.</param>
        /// <param name="processAccess">The access to request (see <see cref="GetTrimProcessAccess" />).</param>
        /// <param name="now">The current time (UTC).</param>
        /// <returns><c>true</c> if it was trimmed; <c>false</c> if its process ID was reused.</returns>
        /// <exception cref="Win32Exception">The process could not be opened or trimmed.</exception>
        private static bool TrimProcess(ProcessEntry process, int processAccess, DateTime now)
        {
            // process.Handle requests PROCESS_ALL_ACCESS, which fails on protected processes: request only what EmptyWorkingSet needs
            var processHandle = NativeMethods.OpenProcess(processAccess, false, process.Id);

            if (processHandle == IntPtr.Zero)
                throw new Win32Exception(Marshal.GetLastWin32Error());

            try
            {
                // The ID may have been reused since the snapshot: trim only the process that was planned
                long creationTime, exitTime, kernelTime, userTime;
                var actualCreateTime = NativeMethods.GetProcessTimes(processHandle, out creationTime, out exitTime, out kernelTime, out userTime) ? creationTime : (long?)null;

                if (!IsSameProcess(process.CreateTime, actualCreateTime))
                {
                    Logger.Debug(string.Format(CultureInfo.InvariantCulture, "Working set: {0} skipped, its process ID was reused", process));
                    return false;
                }

                if (!NativeMethods.EmptyWorkingSet(processHandle))
                    throw new Win32Exception(Marshal.GetLastWin32Error());

                RecordTrim(process, now);

                return true;
            }
            finally
            {
                NativeMethods.CloseHandle(processHandle);
            }
        }

        /// <summary>
        /// Trims every instance of an app (same process name) except the ones in use (foreground, visible window, audio, and their parents and
        /// same-name children). A manual action: it ignores the exclusion list, because the user asked for this app.
        /// </summary>
        /// <param name="processName">The app name (with or without ".exe").</param>
        /// <returns>How many processes were trimmed, left alone because they are in use, or could not be trimmed.</returns>
        public AppTrimResult TrimApp(string processName)
        {
            var trimmedByTray = EngineClient.TrimApp(processName);

            if (trimmedByTray != null)
                return trimmedByTray;

            var result = new AppTrimResult();

            // Windows minimum version
            if (!OperatingSystem.HasWorkingSet)
                throw new Exception(string.Format(Localizer.Culture, Localizer.String.ErrorMemoryAreaOptimizationNotSupported, Localizer.String.WorkingSet));

            // Check privilege
            if (!SetIncreasePrivilege(Constants.Windows.Privilege.SeDebugName))
                throw new Exception(string.Format(Localizer.Culture, Localizer.String.ErrorAdminPrivilegeRequired, Constants.Windows.Privilege.SeDebugName));

            var now = DateTime.UtcNow;
            var processes = ProcessSnapshot.Take();
            var inUseIds = ProcessProtection.GetInUseProcessIds(processes, ProcessActivityTracker.Current, now);

            // A protected app is never trimmed, whoever asks
            if (AppGrouper.IsExcluded(processName, Settings.ProcessExclusionList))
                return result;

            int inUse;
            var targets = AppGrouper.SelectInstancesToTrim(processes, processName, inUseIds, out inUse);
            var processAccess = GetTrimProcessAccess();

            result.InUse = inUse;

            foreach (var target in targets)
            {
                try
                {
                    if (TrimProcess(target, processAccess, now))
                        result.Trimmed++;
                }
                catch (Win32Exception e)
                {
                    // Access denied: protected process. Invalid parameter: it exited after the snapshot
                    result.Failed++;
                    Logger.Debug(e);
                }
            }

            return result;
        }

        /// <summary>
        /// Estimates how much memory a manual optimization with these areas could free (see <see cref="ReclaimableEstimate" />). Never throws.
        /// </summary>
        /// <param name="areas">The selected memory areas.</param>
        /// <param name="standbyBytes">The size of the standby list, in bytes.</param>
        /// <returns>The estimate, in bytes.</returns>
        public long GetReclaimableBytes(Enums.Memory.Areas areas, long standbyBytes)
        {
            try
            {
                IList<TrimCandidate>? candidates = null;

                if ((areas & Enums.Memory.Areas.WorkingSet) != 0)
                {
                    var processes = ProcessSnapshot.Take();

                    candidates = TrimPlanner.Plan(processes, CreateTrimContext(Enums.Memory.Optimization.Reason.Manual, processes, DateTime.UtcNow));
                }

                return ReclaimableEstimate.Compute(candidates, areas, standbyBytes, Interlocked.Read(ref _lowPriorityStandbyBytes));
            }
            catch (Exception e)
            {
                Logger.Debug(e);

                return 0;
            }
        }

        /// <summary>
        /// Reads the system status: memory compression, commit charge, page file, kernel pools and the SysMain service. Never throws.
        /// </summary>
        /// <param name="compressedBytes">The size of the compressed memory, in bytes.</param>
        public SystemStatus GetSystemStatus(long compressedBytes)
        {
            return SystemStatusReader.Read(OperatingSystem.Build, null, compressedBytes);
        }

        /// <summary>
        /// Optimize the working set.
        /// </summary>
        /// <param name="reason">The optimization reason (automatic runs pick the processes with <see cref="TrimPlanner" />).</param>
        /// <param name="cancellationToken">Stops the trim between processes.</param>
        private void OptimizeWorkingSet(Enums.Memory.Optimization.Reason reason, CancellationToken cancellationToken)
        {
            // Windows minimum version
            if (!OperatingSystem.HasWorkingSet)
                throw new Exception(string.Format(Localizer.Culture, Localizer.String.ErrorMemoryAreaOptimizationNotSupported, Localizer.String.WorkingSet));

            var errors = new StringBuilder();
            var isAutomatic = reason != Enums.Memory.Optimization.Reason.Manual;

            if (isAutomatic || Settings.ProcessExclusionList.Count > 0)
            {
                var processAccess = GetTrimProcessAccess();

                // Check privilege
                if (!SetIncreasePrivilege(Constants.Windows.Privilege.SeDebugName))
                    throw new Exception(string.Format(Localizer.Culture, Localizer.String.ErrorAdminPrivilegeRequired, Constants.Windows.Privilege.SeDebugName));

                var now = DateTime.UtcNow;
                var processes = ProcessSnapshot.Take();
                var candidates = TrimPlanner.Plan(processes, CreateTrimContext(reason, processes, now));
                var budget = TrimPlanner.GetBudget(isAutomatic);

                // The budget counts from here, not from the start of the optimization
                var stopwatch = Stopwatch.StartNew();

                for (var i = 0; i < candidates.Count; i++)
                {
                    var candidate = candidates[i];

                    if (candidate.Decision != Enums.Memory.Optimization.TrimDecision.Trim)
                        continue;

                    if (cancellationToken.IsCancellationRequested)
                    {
                        Logger.Debug("Working set: stopped (cancelled)");
                        break;
                    }

                    if (stopwatch.Elapsed >= budget)
                    {
                        var cut = TrimPlanner.CutByBudget(candidates, i);

                        Logger.Information(string.Format(CultureInfo.InvariantCulture, "Working set: stopped after {0:0.0} s (time budget), {1} processes left untrimmed", stopwatch.Elapsed.TotalSeconds, cut));
                        break;
                    }

                    try
                    {
                        TrimProcess(candidate.Process, processAccess, now);
                    }
                    catch (Win32Exception e)
                    {
                        // Access denied: protected process. Invalid parameter: it exited after the snapshot
                        if (e.NativeErrorCode != Constants.Windows.SystemErrorCode.ErrorAccessDenied && e.NativeErrorCode != ErrorInvalidParameter)
                            errors.Append(string.Format(Localizer.Culture, "{0}: {1} | ", candidate.Process.Name, e.GetMessage()));
                    }
                }

                if (isAutomatic)
                    Logger.Debug("Working set: " + FormatTrimSummary(candidates));

                if (errors.Length > 3)
                    errors.Remove(errors.Length - 3, 3);
            }
            else
            {
                // Check privilege
                if (!SetIncreasePrivilege(Constants.Windows.Privilege.SeProfSingleProcessName))
                    throw new Exception(string.Format(Localizer.Culture, Localizer.String.ErrorAdminPrivilegeRequired, Constants.Windows.Privilege.SeProfSingleProcessName));

                var handle = GCHandle.Alloc(Constants.Windows.SystemMemoryListCommand.MemoryEmptyWorkingSets, GCHandleType.Pinned);

                try
                {
                    var status = NativeMethods.NtSetSystemInformation(Constants.Windows.SystemInformationClass.SystemMemoryListInformation, handle.AddrOfPinnedObject(), (uint)Marshal.SizeOf(Constants.Windows.SystemMemoryListCommand.MemoryEmptyWorkingSets));

                    if (status < 0)
                    {
                        if (errors.Length > 0)
                            errors.Append(" | ");

                        errors.Append(CreateNtStatusException(status).GetMessage());
                    }
                }
                finally
                {
                    try
                    {
                        if (handle.IsAllocated)
                            handle.Free();
                    }
                    catch (InvalidOperationException)
                    {
                        // ignored
                    }
                }
            }

            if (errors.Length > 0)
                throw new Exception(errors.ToString());
        }

        #endregion
    }
}
