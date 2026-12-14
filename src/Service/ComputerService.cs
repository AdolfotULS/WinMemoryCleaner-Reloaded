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

namespace WinMemoryCleaner
{
    /// <summary>
    /// Computer Service
    /// </summary>
    public class ComputerService : IComputerService
    {
        #region Fields

        // "Memory Compression" is the name reported by Process.ProcessName (Windows 10+), "MemCompression" is kept as a fallback
        private static readonly string[] _memoryCompressionProcessNames = { "Memory Compression", "MemCompression" };

        private Memory _memory = new Memory(new Structs.Windows.MemoryStatusEx());
        private volatile int _memoryListInformationState; // 0 = unknown, 1 = available, -1 = unavailable (privilege not held or not supported)
        private OperatingSystem _operatingSystem;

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
        public event Action<byte, string> OnOptimizeProgressUpdate;

        #endregion

        #region Methods (Computer)

        private static SafeFileHandle OpenVolumeHandle(string driveLetter)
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
            using (var current = WindowsIdentity.GetCurrent(TokenAccessLevels.Query | TokenAccessLevels.AdjustPrivileges))
            {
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
        private static Version GetOperatingSystemVersion()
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
        private static HashSet<string> GetProcessExclusionListSnapshot()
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
        /// Determines whether the process is the protected "Memory Compression" process.
        /// </summary>
        /// <param name="processName">The process name</param>
        private static bool IsMemoryCompressionProcess(string processName)
        {
            return _memoryCompressionProcessNames.Contains(processName, StringComparer.OrdinalIgnoreCase);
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
            if (areas == Enums.Memory.Areas.None)
                return;

            var errorRuntime = new TimeSpan();
            var infoRuntime = new TimeSpan();
            var optimizationReason = reason.GetString();
            var stopwatch = new Stopwatch();
            var value = (byte)0;

            var error = new LogOptimizationData { Reason = optimizationReason };
            var info = new LogOptimizationData { Reason = optimizationReason };

            // Optimize Working Set
            if ((areas & Enums.Memory.Areas.WorkingSet) != 0)
            {
                try
                {
                    if (OnOptimizeProgressUpdate != null)
                    {
                        value++;
                        OnOptimizeProgressUpdate(value, Localizer.String.WorkingSet);
                    }

                    stopwatch.Restart();

                    OptimizeWorkingSet();

                    info.MemoryAreas.Add(new LogOptimizationDataMemoryArea
                    {
                        Name = Localizer.String.WorkingSet,
                        Duration = string.Format(Localizer.Culture, "{0:0.0} {1}", stopwatch.Elapsed.TotalSeconds, Localizer.String.Seconds.ToLower(Localizer.Culture))
                    });

                    infoRuntime = infoRuntime.Add(stopwatch.Elapsed);
                }
                catch (Exception e)
                {
                    error.MemoryAreas.Add(new LogOptimizationDataMemoryArea
                    {
                        Name = Localizer.String.WorkingSet,
                        Duration = string.Format(Localizer.Culture, "{0:0.0} {1}", stopwatch.Elapsed.TotalSeconds, Localizer.String.Seconds.ToLower(Localizer.Culture)),
                        Error = e.GetMessage()
                    });

                    errorRuntime = errorRuntime.Add(stopwatch.Elapsed);
                }
            }

            // Optimize System File Cache
            if ((areas & Enums.Memory.Areas.SystemFileCache) != 0)
            {
                try
                {
                    if (OnOptimizeProgressUpdate != null)
                    {
                        value++;
                        OnOptimizeProgressUpdate(value, Localizer.String.SystemFileCache);
                    }

                    stopwatch.Restart();

                    OptimizeSystemFileCache();

                    info.MemoryAreas.Add(new LogOptimizationDataMemoryArea
                    {
                        Name = Localizer.String.SystemFileCache,
                        Duration = string.Format(Localizer.Culture, "{0:0.0} {1}", stopwatch.Elapsed.TotalSeconds, Localizer.String.Seconds.ToLower(Localizer.Culture))
                    });

                    infoRuntime = infoRuntime.Add(stopwatch.Elapsed);
                }
                catch (Exception e)
                {
                    error.MemoryAreas.Add(new LogOptimizationDataMemoryArea
                    {
                        Name = Localizer.String.SystemFileCache,
                        Duration = string.Format(Localizer.Culture, "{0:0.0} {1}", stopwatch.Elapsed.TotalSeconds, Localizer.String.Seconds.ToLower(Localizer.Culture)),
                        Error = e.GetMessage()
                    });

                    errorRuntime = errorRuntime.Add(stopwatch.Elapsed);
                }
            }

            // Optimize Modified Page List
            if ((areas & Enums.Memory.Areas.ModifiedPageList) != 0)
            {
                try
                {
                    if (OnOptimizeProgressUpdate != null)
                    {
                        value++;
                        OnOptimizeProgressUpdate(value, Localizer.String.ModifiedPageList);
                    }

                    stopwatch.Restart();

                    OptimizeModifiedPageList();

                    info.MemoryAreas.Add(new LogOptimizationDataMemoryArea
                    {
                        Name = Localizer.String.ModifiedPageList,
                        Duration = string.Format(Localizer.Culture, "{0:0.0} {1}", stopwatch.Elapsed.TotalSeconds, Localizer.String.Seconds.ToLower(Localizer.Culture))
                    });

                    infoRuntime = infoRuntime.Add(stopwatch.Elapsed);
                }
                catch (Exception e)
                {
                    error.MemoryAreas.Add(new LogOptimizationDataMemoryArea
                    {
                        Name = Localizer.String.ModifiedPageList,
                        Duration = string.Format(Localizer.Culture, "{0:0.0} {1}", stopwatch.Elapsed.TotalSeconds, Localizer.String.Seconds.ToLower(Localizer.Culture)),
                        Error = e.GetMessage()
                    });

                    errorRuntime = errorRuntime.Add(stopwatch.Elapsed);
                }
            }

            // Optimize Standby List
            if ((areas & (Enums.Memory.Areas.StandbyList | Enums.Memory.Areas.StandbyListLowPriority)) != 0)
            {
                // When both are selected the full purge runs, because it already includes the low priority standby list
                var lowPriority = (areas & Enums.Memory.Areas.StandbyListLowPriority) != 0 && (areas & Enums.Memory.Areas.StandbyList) == 0;
                var standbyList = lowPriority ? Localizer.String.StandbyListLowPriority : Localizer.String.StandbyList;

                try
                {
                    if (OnOptimizeProgressUpdate != null)
                    {
                        value++;
                        OnOptimizeProgressUpdate(value, standbyList);
                    }

                    stopwatch.Restart();

                    OptimizeStandbyList(lowPriority);

                    info.MemoryAreas.Add(new LogOptimizationDataMemoryArea
                    {
                        Name = standbyList,
                        Duration = string.Format(Localizer.Culture, "{0:0.0} {1}", stopwatch.Elapsed.TotalSeconds, Localizer.String.Seconds.ToLower(Localizer.Culture))
                    });

                    infoRuntime = infoRuntime.Add(stopwatch.Elapsed);
                }
                catch (Exception e)
                {
                    error.MemoryAreas.Add(new LogOptimizationDataMemoryArea
                    {
                        Name = standbyList,
                        Duration = string.Format(Localizer.Culture, "{0:0.0} {1}", stopwatch.Elapsed.TotalSeconds, Localizer.String.Seconds.ToLower(Localizer.Culture)),
                        Error = e.GetMessage()
                    });

                    errorRuntime = errorRuntime.Add(stopwatch.Elapsed);
                }
            }

            // Optimize Combined Page List
            if ((areas & Enums.Memory.Areas.CombinedPageList) != 0)
            {
                try
                {
                    if (OnOptimizeProgressUpdate != null)
                    {
                        value++;
                        OnOptimizeProgressUpdate(value, Localizer.String.CombinedPageList);
                    }

                    stopwatch.Restart();

                    OptimizeCombinedPageList();

                    info.MemoryAreas.Add(new LogOptimizationDataMemoryArea
                    {
                        Name = Localizer.String.CombinedPageList,
                        Duration = string.Format(Localizer.Culture, "{0:0.0} {1}", stopwatch.Elapsed.TotalSeconds, Localizer.String.Seconds.ToLower(Localizer.Culture))
                    });

                    infoRuntime = infoRuntime.Add(stopwatch.Elapsed);
                }
                catch (Exception e)
                {
                    error.MemoryAreas.Add(new LogOptimizationDataMemoryArea
                    {
                        Name = Localizer.String.CombinedPageList,
                        Duration = string.Format(Localizer.Culture, "{0:0.0} {1}", stopwatch.Elapsed.TotalSeconds, Localizer.String.Seconds.ToLower(Localizer.Culture)),
                        Error = e.GetMessage()
                    });

                    errorRuntime = errorRuntime.Add(stopwatch.Elapsed);
                }
            }

            // Optimize Registry Cache
            if ((areas & Enums.Memory.Areas.RegistryCache) != 0)
            {
                try
                {
                    if (OnOptimizeProgressUpdate != null)
                    {
                        value++;
                        OnOptimizeProgressUpdate(value, Localizer.String.RegistryCache);
                    }

                    stopwatch.Restart();

                    OptimizeRegistryCache();

                    info.MemoryAreas.Add(new LogOptimizationDataMemoryArea
                    {
                        Name = Localizer.String.RegistryCache,
                        Duration = string.Format(Localizer.Culture, "{0:0.0} {1}", stopwatch.Elapsed.TotalSeconds, Localizer.String.Seconds.ToLower(Localizer.Culture))
                    });

                    infoRuntime = infoRuntime.Add(stopwatch.Elapsed);
                }
                catch (Exception e)
                {
                    error.MemoryAreas.Add(new LogOptimizationDataMemoryArea
                    {
                        Name = Localizer.String.RegistryCache,
                        Duration = string.Format(Localizer.Culture, "{0:0.0} {1}", stopwatch.Elapsed.TotalSeconds, Localizer.String.Seconds.ToLower(Localizer.Culture)),
                        Error = e.GetMessage()
                    });

                    errorRuntime = errorRuntime.Add(stopwatch.Elapsed);
                }
            }

            // Optimize Modified File Cache
            if ((areas & Enums.Memory.Areas.ModifiedFileCache) != 0)
            {
                try
                {
                    if (OnOptimizeProgressUpdate != null)
                    {
                        value++;
                        OnOptimizeProgressUpdate(value, Localizer.String.ModifiedFileCache);
                    }

                    stopwatch.Restart();

                    OptimizeModifiedFileCache();

                    info.MemoryAreas.Add(new LogOptimizationDataMemoryArea
                    {
                        Name = Localizer.String.ModifiedFileCache,
                        Duration = string.Format(Localizer.Culture, "{0:0.0} {1}", stopwatch.Elapsed.TotalSeconds, Localizer.String.Seconds.ToLower(Localizer.Culture))
                    });

                    infoRuntime = infoRuntime.Add(stopwatch.Elapsed);
                }
                catch (Exception e)
                {
                    error.MemoryAreas.Add(new LogOptimizationDataMemoryArea
                    {
                        Name = Localizer.String.ModifiedFileCache,
                        Duration = string.Format(Localizer.Culture, "{0:0.0} {1}", stopwatch.Elapsed.TotalSeconds, Localizer.String.Seconds.ToLower(Localizer.Culture)),
                        Error = e.GetMessage()
                    });

                    errorRuntime = errorRuntime.Add(stopwatch.Elapsed);
                }
            }

            // Garbage Collector
            try
            {
                if (OnOptimizeProgressUpdate != null)
                {
                    value++;
                    OnOptimizeProgressUpdate(value, Localizer.String.GarbageCollector);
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
                    info.Duration = string.Format(Localizer.Culture, "{0:0.0} {1}", infoRuntime.TotalSeconds, Localizer.String.Seconds.ToLower(Localizer.Culture));

                    Logger.Log(new Log(Enums.Log.Levels.Information, Localizer.String.MemoryOptimized, info));
                }
                // Error
                if (error.MemoryAreas.Any())
                {
                    error.Duration = string.Format(Localizer.Culture, "{0:0.0} {1}", errorRuntime.TotalSeconds, Localizer.String.Seconds.ToLower(Localizer.Culture));

                    Logger.Log(new Log(Enums.Log.Levels.Error, Localizer.String.Invalid, error));
                }
            }
            catch
            {
                // ignored
            }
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

                using (var handle = OpenVolumeHandle(drive.Name))
                {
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
        /// Optimize the working set.
        /// </summary>
        private void OptimizeWorkingSet()
        {
            // Windows minimum version
            if (!OperatingSystem.HasWorkingSet)
                throw new Exception(string.Format(Localizer.Culture, Localizer.String.ErrorMemoryAreaOptimizationNotSupported, Localizer.String.WorkingSet));

            var errors = new StringBuilder();
            var processExclusionList = GetProcessExclusionListSnapshot();

            if (processExclusionList.Count > 0)
            {
                // PROCESS_QUERY_LIMITED_INFORMATION does not exist before Windows Vista
                var processAccess = Constants.Windows.ProcessAccess.SetQuota | (OperatingSystem.IsWindowsVistaOrGreater ? Constants.Windows.ProcessAccess.QueryLimitedInformation : Constants.Windows.ProcessAccess.QueryInformation);

                // Check privilege
                if (!SetIncreasePrivilege(Constants.Windows.Privilege.SeDebugName))
                    throw new Exception(string.Format(Localizer.Culture, Localizer.String.ErrorAdminPrivilegeRequired, Constants.Windows.Privilege.SeDebugName));

                // Every Process returned by GetProcesses holds a handle, so all of them (excluded ones too) are disposed
                foreach (var process in Process.GetProcesses())
                {
                    if (process == null)
                        continue;

                    using (process)
                    {
                        var processName = string.Empty;

                        try
                        {
                            var processId = process.Id;
                            processName = process.ProcessName;

                            // System Idle Process (0), System (4) and Memory Compression are protected and must not be trimmed
                            if (processId == 0 || processId == 4 || IsMemoryCompressionProcess(processName))
                                continue;

                            if (processExclusionList.Contains(processName))
                                continue;

                            // process.Handle requests PROCESS_ALL_ACCESS, which fails on protected processes: request only what EmptyWorkingSet needs
                            var processHandle = NativeMethods.OpenProcess(processAccess, false, processId);

                            if (processHandle == IntPtr.Zero)
                                throw new Win32Exception(Marshal.GetLastWin32Error());

                            try
                            {
                                if (!NativeMethods.EmptyWorkingSet(processHandle))
                                    throw new Win32Exception(Marshal.GetLastWin32Error());
                            }
                            finally
                            {
                                NativeMethods.CloseHandle(processHandle);
                            }
                        }
                        catch (InvalidOperationException)
                        {
                            // ignored
                        }
                        catch (Win32Exception e)
                        {
                            if (e.NativeErrorCode != Constants.Windows.SystemErrorCode.ErrorAccessDenied)
                                errors.Append(string.Format(Localizer.Culture, "{0}: {1} | ", processName, e.GetMessage()));
                        }
                    }
                }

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
