#nullable enable
using System;
using System.Runtime.InteropServices;

#pragma warning disable CS1591 // Missing XML comment for publicly visible type or member

namespace RamSweep
{
    /// <summary>  
    /// Structs  
    /// </summary>  
    public static class Structs
    {
        public static class Windows
        {
            /// <summary>  
            /// Memory Combine Information Ex  
            /// </summary>
            [StructLayout(LayoutKind.Sequential)]
            public struct MemoryCombineInformationEx
            {
                public IntPtr Handle;          // HANDLE
                public IntPtr PagesCombined;   // ULONG_PTR
                public uint Flags;             // ULONG (default packing pads the struct to the native size)
            }

            /// <summary>  
            /// Memory Status EX structure contains information about the current state of both physical and virtual memory, including extended memory  
            /// </summary>
            [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
            public class MemoryStatusEx
            {
                public readonly int Length;          // The size of the structure, in bytes.  
                public int MemoryLoad;               // A number between 0 and 100 that specifies the approximate percentage of physical memory that is in use.  
                public long TotalPhys;               // The amount of actual physical memory, in bytes.  
                public long AvailPhys;               // The amount of physical memory currently available, in bytes.  
                public long TotalPageFile;           // The current committed memory limit for the system or the current process, whichever is smaller, in bytes.  
                public long AvailPageFile;           // The maximum amount of memory the current process can commit, in bytes.  
                public long TotalVirtual;            // The size of the user-mode portion of the virtual address space of the calling process, in bytes.  
                public long AvailVirtual;            // The amount of unreserved and uncommitted memory currently in the user-mode portion of the virtual address space of the calling process, in bytes.  
                public long AvailExtendedVirtual;    // Reserved. This value is always 0.  

                /// <summary>  
                /// Initializes a new instance of the <see cref="MemoryStatusEx" /> class.  
                /// </summary>  
                public MemoryStatusEx()
                {
                    Length = Marshal.SizeOf(typeof(MemoryStatusEx));
                    MemoryLoad = 0;
                    TotalPhys = 0;
                    AvailPhys = 0;
                    TotalPageFile = 0;
                    AvailPageFile = 0;
                    TotalVirtual = 0;
                    AvailVirtual = 0;
                    AvailExtendedVirtual = 0;
                }
            }

            /// <summary>
            /// OS Version Info EX structure (RTL_OSVERSIONINFOEXW), filled by RtlGetVersion
            /// </summary>
            [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
            public struct OsVersionInfoEx
            {
                public int OsVersionInfoSize;
                public int MajorVersion;
                public int MinorVersion;
                public int BuildNumber;
                public int PlatformId;
                [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
                public string CsdVersion;
                public ushort ServicePackMajor;
                public ushort ServicePackMinor;
                public ushort SuiteMask;
                public byte ProductType;
                public byte Reserved;
            }

            /// <summary>
            /// System File Cache Information structure for x86 working set
            /// </summary>
            [StructLayout(LayoutKind.Sequential, Pack = 1)]
            public struct SystemFileCacheInformation32
            {
                public int CurrentSize;
                public int PeakSize;
                public int PageFaultCount;
                public int MinimumWorkingSet;
                public int MaximumWorkingSet;
                public int CurrentSizeIncludingTransitionInPages;
                public int PeakSizeIncludingTransitionInPages;
                public int TransitionRePurposeCount;
                public int Flags;
            }

            /// <summary>  
            /// System File Cache Information structure for x64 working set  
            /// </summary>  
            [StructLayout(LayoutKind.Sequential, Pack = 1)]
            public struct SystemFileCacheInformation64
            {
                public long CurrentSize;
                public long PeakSize;
                public long PageFaultCount;
                public long MinimumWorkingSet;
                public long MaximumWorkingSet;
                public long CurrentSizeIncludingTransitionInPages;
                public long PeakSizeIncludingTransitionInPages;
                public long TransitionRePurposeCount;
                public long Flags;
            }

            /// <summary>
            /// SYSTEM_PROCESS_INFORMATION (NtQuerySystemInformation class 5): one entry per process, chained by NextEntryOffset.
            /// Only the fixed part is declared (the thread entries follow it). Natural alignment matches the native layout
            /// on both 32-bit (WorkingSetSize at 104) and 64-bit (WorkingSetSize at 144) processes.
            /// </summary>
            [StructLayout(LayoutKind.Sequential)]
            public struct SystemProcessInformation
            {
                public uint NextEntryOffset;
                public uint NumberOfThreads;
                public long WorkingSetPrivateSize;
                public uint HardFaultCount;
                public uint NumberOfThreadsHighWatermark;
                public ulong CycleTime;
                public long CreateTime;                     // FILETIME ticks (100 ns)
                public long UserTime;                       // 100 ns
                public long KernelTime;                     // 100 ns
                public ushort ImageNameLength;              // UNICODE_STRING.Length, in bytes
                public ushort ImageNameMaximumLength;       // UNICODE_STRING.MaximumLength
                public IntPtr ImageNameBuffer;              // UNICODE_STRING.Buffer
                public int BasePriority;
                public IntPtr UniqueProcessId;
                public IntPtr InheritedFromUniqueProcessId;
                public uint HandleCount;
                public uint SessionId;
                public UIntPtr UniqueProcessKey;
                public UIntPtr PeakVirtualSize;
                public UIntPtr VirtualSize;
                public uint PageFaultCount;
                public UIntPtr PeakWorkingSetSize;
                public UIntPtr WorkingSetSize;
            }

            /// <summary>
            /// PERFORMANCE_INFORMATION (GetPerformanceInfo): the system-wide counters, in pages
            /// </summary>
            [StructLayout(LayoutKind.Sequential)]
            public struct PerformanceInformation
            {
                public int Size;
                public UIntPtr CommitTotal;
                public UIntPtr CommitLimit;
                public UIntPtr CommitPeak;
                public UIntPtr PhysicalTotal;
                public UIntPtr PhysicalAvailable;
                public UIntPtr SystemCache;
                public UIntPtr KernelTotal;
                public UIntPtr KernelPaged;
                public UIntPtr KernelNonPaged;
                public UIntPtr PageSize;
                public int HandleCount;
                public int ProcessCount;
                public int ThreadCount;
            }

            /// <summary>  
            /// Token Privileges structure, used for adjusting token privileges  
            /// </summary>  
            [StructLayout(LayoutKind.Sequential, Pack = 1)]
            public struct TokenPrivileges
            {
                public int Count;
                public long Luid;
                public int Attr;
            }
        }
    }
}

#pragma warning restore CS1591 // Missing XML comment for publicly visible type or member