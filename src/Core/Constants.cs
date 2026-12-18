#nullable enable
using System;

#pragma warning disable CS1591 // Missing XML comment for publicly visible type or member

namespace RamSweep
{
    /// <summary>
    /// Constants
    /// </summary>
    public static class Constants
    {
        public static class App
        {
            public const int AutoOptimizationMemoryUsageInterval = 5; // Minute
            public const int AutoUpdateInterval = 24; // Hour
            public const string EmbeddedResourcePath = "RamSweep.Resources.";
            public const string EmbeddedResourcePathExtension = ".json";
            public const string Id = "C7F29A45-8B3E-4D2F-9A1C-5E7B2D4F8C6A";
            public const string KeyFile = "RamSweep.snk";
            public const string License = "GPL-3.0";
            public const string LocalizationResourcePath = EmbeddedResourcePath + "Localization.";
            public const string Name = "RamSweep";
            public const string Shortcut = "RamSweep.lnk";
            public const string Title = "RamSweep";
            public const string TrayExecutable = "ramsweep-tray.exe"; // rust/tray, next to the app
            public const string VersionFormat = "{0}.{1}.{2}";

            /// <summary>
            /// Names used up to 3.0.28, when the app was called Windows Memory Cleaner (WinMemoryCleaner-Reloaded). The migrator moves them to the current names.
            /// </summary>
            public static class Legacy
            {
                public const string Name = "WinMemoryCleaner-Reloaded";
                public const string RegistryKey = @"SOFTWARE\WinMemoryCleaner";
                public const string Shortcut = "Windows Memory Cleaner.lnk";
                public const string Title = "Windows Memory Cleaner";
            }

            public static class Author
            {
                public const string Name = "Igor Mundstein";
            }

            public static class Certificate
            {
                public static class Release
                {
                    public const string Thumbprint = "9D201FB199626ABE7DA32FBE47013FC023670F9B";
                }

                public static class Test
                {
                    public const string Thumbprint = "2187092935C12F90727B29AD6913A7F89817B942";
                }
            }

            /// <summary>
            /// Windows Event Log IDs. They never change once released, so log collectors can filter on them.
            /// </summary>
            public static class EventId
            {
                /// <summary>
                /// Any other information event.
                /// </summary>
                public const int Information = 1000;

                /// <summary>
                /// A memory optimization completed.
                /// </summary>
                public const int OptimizationCompleted = 1101;

                /// <summary>
                /// One or more memory areas failed to optimize.
                /// </summary>
                public const int OptimizationFailed = 1102;

                /// <summary>
                /// Any other warning event.
                /// </summary>
                public const int Warning = 2000;

                /// <summary>
                /// Any other error event.
                /// </summary>
                public const int Error = 3000;
            }

            public static class CommandLineArgument
            {
                public const string Install = "Install";
                public const string DryRun = "DryRun";
                public const string DryRunManual = "Manual"; // /DryRun:Manual simulates a manual run instead of an automatic one
                public const string Optimize = "Optimize";
                public const char OptimizeAreasSeparator = ','; // /Optimize:StandbyList,WorkingSet
                public const char OptimizeValueSeparator = ':';
                public const string Pause = "Pause"; // /Pause[:minutes]
                public const string Reset = "Reset";
                public const string RestorePreset = "RestorePreset"; // Run by the tray when it starts: applies the chosen preset again
                public const string Resume = "Resume";
                public const string Service = "Service";
                public const string Silent = "Silent";
                public const string Uninstall = "Uninstall";
                public const string Window = "Window"; // Started by the tray (rust/tray): only the window, no notification area icon
            }

            public static class Defaults
            {
                public static readonly string Path = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            }

            /// <summary>
            /// Windows versions that support each memory area, shown under its translated description.
            /// </summary>
            public static class MemoryAreaSupport
            {
                /// <summary>
                /// The Windows versions that support the combined page list.
                /// </summary>
                public const string CombinedPageList = "Windows: 8+ | Server: 2012+";

                /// <summary>
                /// The Windows versions that support the modified file cache.
                /// </summary>
                public const string ModifiedFileCache = "Windows: XP+ | Server: 2003+";

                /// <summary>
                /// The Windows versions that support the modified page list.
                /// </summary>
                public const string ModifiedPageList = "Windows: Vista+ | Server: 2008+";

                /// <summary>
                /// The Windows versions that support the registry cache.
                /// </summary>
                public const string RegistryCache = "Windows: 8.1+ | Server: 2012+";

                /// <summary>
                /// The Windows versions that support the standby list.
                /// </summary>
                public const string StandbyList = "Windows: Vista+ | Server: 2008+";

                /// <summary>
                /// The Windows versions that support the standby list (low priority).
                /// </summary>
                public const string StandbyListLowPriority = "Windows: Vista+ | Server: 2008+";

                /// <summary>
                /// The Windows versions that support the system file cache.
                /// </summary>
                public const string SystemFileCache = "Windows: XP+ | Server: 2003+";

                /// <summary>
                /// The Windows versions that support the working set.
                /// </summary>
                public const string WorkingSet = "Windows: XP+ | Server: 2003+";
            }

            public static class Registry
            {
                public static class Key
                {
                    public const string Presets = @"SOFTWARE\RamSweep\Presets";
                    public const string ProcessExclusionList = @"SOFTWARE\RamSweep\ProcessExclusionList";
                    public const string ProcessStartList = @"SOFTWARE\RamSweep\ProcessStartList";
                    public const string Settings = @"SOFTWARE\RamSweep";
                }
            }

            public static class Repository
            {
                // Each build updates from its own release asset: the .NET 10 one is self-contained (no runtime needed)
#if NETFRAMEWORK
                private const string ExeAssetName = "RamSweep.exe";
#else
                private const string ExeAssetName = "RamSweep-SelfContained.exe";
#endif
                private const string GitHub = "https://github.com/AdolfotULS/ram-sweep";
                private const string GitHubRaw = "https://raw.githubusercontent.com/AdolfotULS/ram-sweep/main";

                public static readonly Uri AboutUri = new Uri(GitHub + "?tab=readme-ov-file#ramsweep");
                public static readonly Uri AssemblyInfoUri = new Uri(GitHubRaw + "/src/Properties/AssemblyInfo.cs");
                public static readonly Uri DownloadUri = new Uri(GitHub + "?tab=readme-ov-file#get-the-app");
                public static readonly Uri LatestReleaseUri = new Uri(GitHub + "/releases/latest");
                public static readonly Uri LatestExeUri = new Uri(GitHub + "/releases/latest/download/" + ExeAssetName);
                public static readonly Uri LatestSha256Uri = new Uri(GitHub + "/releases/latest/download/" + ExeAssetName + ".sha256");
                public static readonly Uri LatestTrayUri = new Uri(GitHub + "/releases/latest/download/" + TrayExecutable);
                public static readonly Uri LatestTraySha256Uri = new Uri(GitHub + "/releases/latest/download/" + TrayExecutable + ".sha256");
                public static readonly Uri Uri = new Uri(GitHub);

                /// <summary>
                /// The tray (or its SHA256 checksum) published with this exact version.
                /// </summary>
                public static Uri TrayUri(Version version, bool sha256) =>
                    new Uri(GitHub + "/releases/download/" + version.ToString(3) + "/" + TrayExecutable + (sha256 ? ".sha256" : string.Empty));
            }
        }

        public static class Windows
        {
            public static class Console
            {
                public const int AttachParentProcess = -1; // ATTACH_PARENT_PROCESS
                public const int StdOutputHandle = -11; // STD_OUTPUT_HANDLE
            }

            public static class DesktopWindowManager
            {
                public static class Attribute
                {
                    public const int BorderColor = 34;
                    public const int WindowCornerPreference = 33;
                }

                public static class Value
                {
                    public const int WindowCornerPreferenceRound = 2;
                }
            }

            public static class Drive
            {
                // CTL_CODE(FILE_DEVICE_FILE_SYSTEM = 9, function, METHOD_BUFFERED = 0, FILE_ANY_ACCESS = 0) = (9 << 16) | (function << 2)
                public const int FsctlDiscardVolumeCache = 590484; // 0x00090294 - FSCTL_DISCARD_VOLUME_CACHE (function 165)
                public const int IoControlResetWriteOrder = 590816; // 0x000903E0 - FSCTL_RESET_WRITE_ORDER (function 248)
            }

            public static class File
            {
                public const int FlagsNoBuffering = 536870912; // 0x20000000 - FILE_FLAG_NO_BUFFERING
                public const uint GenericReadWrite = 3221225472; // 0xC0000000 - GENERIC_READ (0x80000000) | GENERIC_WRITE (0x40000000)
            }

            public static class Keyboard
            {
                public const int WmHotkey = 786; // 0x312
            }

            public static class Locale
            {
                public static class Name
                {
                    public const string English = "en";
                    public const string PortugueseBrazil = "pt-BR";
                    public const string PortuguesePortugal = "pt-PT";
                    public const string SimplifiedChinese = "zh-Hans";
                    public const string TraditionalChinese = "zh-Hant";
                }
            }

            public static class Privilege
            {
                public const string SeDebugName = "SeDebugPrivilege"; // Required to debug and adjust the memory of a process owned by another account. User Right: Debug programs.
                public const string SeIncreaseQuotaName = "SeIncreaseQuotaPrivilege"; // Required to increase the quota assigned to a process. User Right: Adjust memory quotas for a process.
                public const string SeProfSingleProcessName = "SeProfileSingleProcessPrivilege"; // Required to gather profiling information for a single process. User Right: Profile single process.
            }

            public static class NtStatus
            {
                public const int InfoLengthMismatch = unchecked((int)0xC0000004); // STATUS_INFO_LENGTH_MISMATCH
                public const int InvalidInfoClass = unchecked((int)0xC0000003); // STATUS_INVALID_INFO_CLASS
                public const int NotSupported = unchecked((int)0xC00000BB); // STATUS_NOT_SUPPORTED
            }

            public static class PowerThrottling
            {
                public const uint CurrentVersion = 1; // PROCESS_POWER_THROTTLING_CURRENT_VERSION
                public const uint ExecutionSpeed = 1; // 0x1 - PROCESS_POWER_THROTTLING_EXECUTION_SPEED
                public const uint IgnoreTimerResolution = 4; // 0x4 - PROCESS_POWER_THROTTLING_IGNORE_TIMER_RESOLUTION (Windows 11)
                public const int ProcessMemoryPriority = 0; // PROCESS_INFORMATION_CLASS.ProcessMemoryPriority
                public const int ProcessPowerThrottling = 4; // PROCESS_INFORMATION_CLASS.ProcessPowerThrottling
            }

            public static class PrivilegeAttribute
            {
                public const int Enabled = 2;
            }

            public static class ProcessAccess
            {
                public const int QueryInformation = 1024; // 0x0400 - PROCESS_QUERY_INFORMATION
                public const int QueryLimitedInformation = 4096; // 0x1000 - PROCESS_QUERY_LIMITED_INFORMATION
                public const int SetQuota = 256; // 0x0100 - PROCESS_SET_QUOTA
                public const int SetInformation = 512; // 0x0200 - PROCESS_SET_INFORMATION
            }

            public static class Shell
            {
                public const uint MessageFilterAdd = 1; // MSGFLT_ADD
                public const string TaskbarCreatedMessage = "TaskbarCreated";
            }

            public static class ShowWindow
            {
                public const int AllowSetForegroundWindowAny = -1; // ASFW_ANY
                public const int Restore = 9; // SW_RESTORE
            }

            public static class SystemErrorCode
            {
                public const int ErrorAccessDenied = 5; // (ERROR_ACCESS_DENIED) Access is denied
                public const int ErrorInvalidFunction = 1; // (ERROR_INVALID_FUNCTION) Incorrect function
                public const int ErrorNotSupported = 50; // (ERROR_NOT_SUPPORTED) The request is not supported
                public const int ErrorNotAllAssigned = 1300; // (ERROR_NOT_ALL_ASSIGNED) Not all privileges or groups referenced are assigned to the caller
                public const int ErrorSuccess = 0; // (ERROR_SUCCESS) The operation completed successfully
            }

            public static class SystemInformationClass
            {
                public const int SystemCombinePhysicalMemoryInformation = 130; // 0x82
                public const int SystemFileCacheInformation = 21; // 0x15
                public const int SystemMemoryListInformation = 80; // 0x50
                public const int SystemPageFileInformation = 18; // 0x12
                public const int SystemPerformanceInformation = 2; // 0x02
                public const int SystemProcessInformation = 5; // 0x05
                public const int SystemRegistryReconciliationInformation = 155; // 0x9B
            }

            public static class SystemMemoryListCommand
            {
                public const int MemoryEmptyWorkingSets = 2;
                public const int MemoryFlushModifiedList = 3;
                public const int MemoryPurgeLowPriorityStandbyList = 5;
                public const int MemoryPurgeStandbyList = 4;
            }
        }
    }
}

#pragma warning restore CS1591 // Missing XML comment for publicly visible type or member
