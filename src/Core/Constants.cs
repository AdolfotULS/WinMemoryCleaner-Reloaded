using System;

#pragma warning disable CS1591 // Missing XML comment for publicly visible type or member

namespace WinMemoryCleaner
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
            public const string EmbeddedResourcePath = "WinMemoryCleaner.Resources.";
            public const string EmbeddedResourcePathExtension = ".json";
            public const string Id = "C7F29A45-8B3E-4D2F-9A1C-5E7B2D4F8C6A";
            public const string KeyFile = "WinMemoryCleaner.snk";
            public const string License = "GPL-3.0";
            public const string LocalizationResourcePath = EmbeddedResourcePath + "Localization.";
            public const string Name = "WinMemoryCleaner-Reloaded";
            public const string Shortcut = "Windows Memory Cleaner.lnk";
            public const string Title = "Windows Memory Cleaner";
            public const string VersionFormat = "{0}.{1}.{2}";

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
                public const string Optimize = "Optimize";
                public const char OptimizeAreasSeparator = ','; // /Optimize:StandbyList,WorkingSet
                public const char OptimizeValueSeparator = ':';
                public const string Reset = "Reset";
                public const string Service = "Service";
                public const string Silent = "Silent";
                public const string Uninstall = "Uninstall";
            }

            public static class Defaults
            {
                public static readonly string Path = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            }

            /// <summary>
            /// Memory Area Descriptions
            /// </summary>
            public static class MemoryAreaDescription
            {
                /// <summary>
                /// The combined page list description.
                /// </summary>
                public const string CombinedPageList = "Flushes memory blocks from the page-combining list, a memory-saving feature in modern Windows that merges identical pages of memory.\n\nWindows: 8+ | Server: 2012+";

                /// <summary>
                /// The modified file cache description.
                /// </summary>
                public const string ModifiedFileCache = "Flushes the volume file cache to disk for all fixed drives, ensuring all pending writes are committed.\n\nWindows: XP+ | Server: 2003+";

                /// <summary>
                /// The modified page list description.
                /// </summary>
                public const string ModifiedPageList = "Writes unsaved pages from RAM to disk and moves the now-saved pages to the standby list.\n\nWindows: Vista+ | Server: 2008+";

                /// <summary>
                /// The registry cache description.
                /// </summary>
                public const string RegistryCache = "Flushes registry hives from memory. Hives are logical groups of keys and values that are loaded into memory when the OS starts or a user logs in.\n\nWindows: 8.1+ | Server: 2012+";

                /// <summary>
                /// The standby list description.
                /// </summary>
                public const string StandbyList = "Clears the entire Standby List, which contains cached data from closed applications. This aggressive method frees the maximum amount of cached RAM for demanding tasks.\n\nWindows: Vista+ | Server: 2008+";

                /// <summary>
                /// The standby list (low priority) description.
                /// </summary>
                public const string StandbyListLowPriority = "Clears only the lowest-priority pages from the Standby List. This gentle method frees some cached RAM without removing data that Windows considers more important.\n\nWindows: Vista+ | Server: 2008+";

                /// <summary>
                /// The system file cache description.
                /// </summary>
                public const string SystemFileCache = "Flushes the cache Windows uses for its system files, trimming it to release memory. Useful for refreshing the system's state before launching a memory-intensive application.\n\nWindows: XP+ | Server: 2003+";

                /// <summary>
                /// The working set description.
                /// </summary>
                public const string WorkingSet = "Removes memory from all user-mode and system working sets, forcing processes (like games or browsers that hoard memory) to release non-essential RAM. This can reduce stutter and improve responsiveness.\n\nWindows: XP+ | Server: 2003+";
            }

            public static class Registry
            {
                public static class Key
                {
                    public const string ProcessExclusionList = @"SOFTWARE\WinMemoryCleaner\ProcessExclusionList";
                    public const string ProcessStartList = @"SOFTWARE\WinMemoryCleaner\ProcessStartList";
                    public const string Settings = @"SOFTWARE\WinMemoryCleaner";
                }
            }

            public static class Repository
            {
                private const string GitHub = "https://github.com/AdolfotULS/WinMemoryCleaner-Reloaded";
                private const string GitHubRaw = "https://raw.githubusercontent.com/AdolfotULS/WinMemoryCleaner-Reloaded/main";

                public static readonly Uri AboutUri = new Uri(GitHub + "?tab=readme-ov-file#windows-memory-cleaner-fork");
                public static readonly Uri AssemblyInfoUri = new Uri(GitHubRaw + "/src/Properties/AssemblyInfo.cs");
                public static readonly Uri DownloadUri = new Uri(GitHub + "?tab=readme-ov-file#get-the-app");
                public static readonly Uri LatestExeUri = new Uri(GitHub + "/releases/latest/download/WinMemoryCleaner-Reloaded.exe");
                public static readonly Uri LatestSha256Uri = new Uri(GitHub + "/releases/latest/download/WinMemoryCleaner-Reloaded.exe.sha256");
                public static readonly Uri Uri = new Uri(GitHub);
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
                public const int InvalidInfoClass = unchecked((int)0xC0000003); // STATUS_INVALID_INFO_CLASS
                public const int NotSupported = unchecked((int)0xC00000BB); // STATUS_NOT_SUPPORTED
            }

            public static class PowerThrottling
            {
                public const uint CurrentVersion = 1; // PROCESS_POWER_THROTTLING_CURRENT_VERSION
                public const uint ExecutionSpeed = 1; // 0x1 - PROCESS_POWER_THROTTLING_EXECUTION_SPEED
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
