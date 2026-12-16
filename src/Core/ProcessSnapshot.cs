#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace RamSweep
{
    /// <summary>
    /// Identifies a process across samples: the process ID plus its start time, so a reused ID is never taken for the same process.
    /// </summary>
    internal readonly struct ProcessKey : IEquatable<ProcessKey>
    {
        public ProcessKey(int id, long createTime)
        {
            Id = id;
            CreateTime = createTime;
        }

        public long CreateTime { get; }

        public int Id { get; }

        public bool Equals(ProcessKey other)
        {
            return Id == other.Id && CreateTime == other.CreateTime;
        }

        public override bool Equals(object? obj)
        {
            return obj is ProcessKey other && Equals(other);
        }

        public override int GetHashCode()
        {
            return unchecked((Id * 397) ^ CreateTime.GetHashCode());
        }

        public override string ToString()
        {
            return string.Format(CultureInfo.InvariantCulture, "{0}@{1}", Id, CreateTime);
        }
    }

    /// <summary>
    /// A process as seen in one snapshot.
    /// </summary>
    internal sealed class ProcessEntry
    {
        public ProcessEntry(int id, int parentId, string name, int sessionId, long createTime, long cpuTime, long workingSet, long privateWorkingSet = -1)
        {
            Id = id;
            ParentId = parentId;
            Name = name ?? string.Empty;
            SessionId = sessionId;
            CreateTime = createTime;
            CpuTime = cpuTime;
            WorkingSet = workingSet;
            PrivateWorkingSet = privateWorkingSet;
        }

        /// <summary>Gets the user plus kernel CPU time, in 100 ns units (0 when unknown).</summary>
        public long CpuTime { get; }

        /// <summary>Gets the start time, in FILETIME ticks (0 when unknown).</summary>
        public long CreateTime { get; }

        public int Id { get; }

        public ProcessKey Key
        {
            get { return new ProcessKey(Id, CreateTime); }
        }

        /// <summary>Gets the process name without ".exe", as <see cref="Process.ProcessName" /> reports it.</summary>
        public string Name { get; }

        /// <summary>Gets the parent process ID (0 when unknown).</summary>
        public int ParentId { get; }

        /// <summary>Gets the private working set (what the process alone uses, without the shared pages), in bytes; -1 when unknown.</summary>
        public long PrivateWorkingSet { get; }

        /// <summary>Gets the session ID (-1 when unknown).</summary>
        public int SessionId { get; }

        /// <summary>Gets the working set, in bytes.</summary>
        public long WorkingSet { get; }

        public override string ToString()
        {
            return string.Format(CultureInfo.InvariantCulture, "{0} ({1})", Name, Id);
        }
    }

    /// <summary>
    /// Reads every process (ID, parent, session, start time, CPU time and working set) in one NtQuerySystemInformation call,
    /// without opening a handle to any of them.
    /// </summary>
    internal static class ProcessSnapshot
    {
        private const int MaxBufferSize = 64 * 1024 * 1024;

        /// <summary>
        /// Takes a snapshot of the running processes. Never throws: on failure it falls back to <see cref="Process.GetProcesses()" />
        /// (no parent, start or CPU time), and returns an empty list if that fails too.
        /// </summary>
        /// <returns>The processes.</returns>
        public static IList<ProcessEntry> Take()
        {
            try
            {
                var processes = Query();

                if (processes != null)
                    return processes;
            }
            catch (Exception e)
            {
                Logger.Debug(e);
            }

            return Fallback();
        }

        /// <summary>
        /// Removes the ".exe" extension, the way <see cref="Process.ProcessName" /> reports names.
        /// </summary>
        /// <param name="imageName">The image name.</param>
        /// <returns>The process name.</returns>
        internal static string ToProcessName(string? imageName)
        {
            if (string.IsNullOrEmpty(imageName))
                return string.Empty;

            return imageName!.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? imageName.Substring(0, imageName.Length - 4) : imageName;
        }

        private static IList<ProcessEntry> Fallback()
        {
            var processes = new List<ProcessEntry>();

            try
            {
                foreach (var process in Process.GetProcesses())
                {
                    using (process)
                    {
                        try
                        {
                            processes.Add(new ProcessEntry(process.Id, 0, process.ProcessName, process.SessionId, 0, 0, process.WorkingSet64));
                        }
                        catch (Exception e)
                        {
                            // The process exited or is protected
                            Logger.Debug(e);
                        }
                    }
                }
            }
            catch (Exception e)
            {
                Logger.Debug(e);
            }

            return processes;
        }

        private static IList<ProcessEntry>? Query()
        {
            var size = 512 * 1024;

            while (size <= MaxBufferSize)
            {
                var buffer = Marshal.AllocHGlobal(size);

                try
                {
                    uint returnLength;
                    var status = NativeMethods.NtQuerySystemInformation(Constants.Windows.SystemInformationClass.SystemProcessInformation, buffer, (uint)size, out returnLength);

                    if (status == Constants.Windows.NtStatus.InfoLengthMismatch)
                    {
                        // Processes can start between the calls: leave some room
                        size = Math.Max(size * 2, (int)Math.Min(MaxBufferSize, returnLength + 64L * 1024));
                        continue;
                    }

                    if (status < 0)
                    {
                        Logger.Debug(ComputerService.CreateNtStatusException(status), "SystemProcessInformation is not available");
                        return null;
                    }

                    return Parse(buffer, returnLength > 0 ? (int)Math.Min(returnLength, (uint)size) : size);
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }

            return null;
        }

        private static IList<ProcessEntry> Parse(IntPtr buffer, int length)
        {
            var processes = new List<ProcessEntry>();
            var entrySize = Marshal.SizeOf(typeof(Structs.Windows.SystemProcessInformation));
            var offset = 0L;

            while (offset + entrySize <= length)
            {
                var address = new IntPtr(buffer.ToInt64() + offset);
                var information = (Structs.Windows.SystemProcessInformation)Marshal.PtrToStructure(address, typeof(Structs.Windows.SystemProcessInformation))!;

                var name = information.ImageNameBuffer != IntPtr.Zero && information.ImageNameLength > 0
                    ? Marshal.PtrToStringUni(information.ImageNameBuffer, information.ImageNameLength / 2)
                    : string.Empty;

                processes.Add(new ProcessEntry
                (
                    information.UniqueProcessId.ToInt32(),
                    information.InheritedFromUniqueProcessId.ToInt32(),
                    ToProcessName(name),
                    unchecked((int)information.SessionId),
                    information.CreateTime,
                    information.UserTime + information.KernelTime,
                    unchecked((long)information.WorkingSetSize.ToUInt64()),
                    information.WorkingSetPrivateSize > 0 ? information.WorkingSetPrivateSize : -1
                ));

                if (information.NextEntryOffset == 0)
                    break;

                offset += information.NextEntryOffset;
            }

            return processes;
        }
    }
}
