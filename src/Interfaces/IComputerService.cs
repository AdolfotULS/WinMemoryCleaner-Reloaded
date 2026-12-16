using System;

namespace RamSweep
{
    /// <summary>
    /// IComputerService
    /// </summary>
    /// <seealso cref="IMemoryService" />
    /// <seealso cref="IOperatingSystem" />
    public interface IComputerService : IMemoryService, IOperatingSystem
    {
        /// <summary>
        /// Occurs when [optimize progress is update].
        /// </summary>
        event Action<byte, string> OnOptimizeProgressUpdate;

        /// <summary>
        /// Estimates how much memory a manual optimization with these areas could free.
        /// </summary>
        /// <param name="areas">The selected memory areas.</param>
        /// <param name="standbyBytes">The size of the standby list, in bytes.</param>
        /// <returns>The estimate, in bytes.</returns>
        long GetReclaimableBytes(Enums.Memory.Areas areas, long standbyBytes);

        /// <summary>
        /// Reads the system status (memory compression, commit charge, page file, kernel pools, SysMain service).
        /// </summary>
        /// <param name="compressedBytes">The size of the compressed memory, in bytes.</param>
        /// <returns>The status.</returns>
        SystemStatus GetSystemStatus(long compressedBytes);

        /// <summary>
        /// Trims every instance of an app except the ones in use.
        /// </summary>
        /// <param name="processName">The app name (with or without ".exe").</param>
        /// <returns>What was done.</returns>
        AppTrimResult TrimApp(string processName);
    }
}
