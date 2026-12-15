using System;

namespace RamSweep
{
    /// <summary>
    /// Memory (RAM)
    /// </summary>
    public class Memory
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="Memory" /> class.
        /// </summary>
        public Memory()
        {
            Physical = new MemoryStats(0, 0, 0);
            Virtual = new MemoryStats(0, 0, 0);
            Compressed = new MemorySize(0);
            ModifiedList = new MemorySize(0);
            StandbyList = new MemorySize(0);
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="Memory" /> class.
        /// </summary>
        /// <param name="memoryStatusEx">The memory status ex.</param>
        public Memory(Structs.Windows.MemoryStatusEx memoryStatusEx)
        {
            if (memoryStatusEx == null)
                throw new ArgumentNullException("memoryStatusEx");

            Physical = new MemoryStats(memoryStatusEx.AvailPhys, memoryStatusEx.TotalPhys, memoryStatusEx.MemoryLoad);
            Virtual = new MemoryStats(memoryStatusEx.AvailPageFile, memoryStatusEx.TotalPageFile);
            Compressed = new MemorySize(0);
            ModifiedList = new MemorySize(0);
            StandbyList = new MemorySize(0);
        }

        /// <summary>
        /// Compressed memory: working set of the "Memory Compression" process (Windows 10+). Zero when not available.
        /// </summary>
        public MemorySize Compressed { get; set; }

        /// <summary>
        /// Modified page list size (ModifiedPageCount, as shown by Task Manager). Zero when not available (e.g. privilege not held).
        /// </summary>
        public MemorySize ModifiedList { get; set; }

        /// <summary>
        /// Physical
        /// </summary>
        public MemoryStats Physical { get; private set; }

        /// <summary>
        /// Standby list size (sum of the standby pages of all priorities). Zero when not available (e.g. privilege not held).
        /// </summary>
        public MemorySize StandbyList { get; set; }

        /// <summary>
        /// Virtual
        /// </summary>
        /// <remarks>
        /// It is actually the system commit charge: Total is the commit limit (MEMORYSTATUSEX.ullTotalPageFile, RAM + page files)
        /// and Free is the commit still available (MEMORYSTATUSEX.ullAvailPageFile). The property name is kept for compatibility.
        /// </remarks>
        public MemoryStats Virtual { get; private set; }
    }
}
