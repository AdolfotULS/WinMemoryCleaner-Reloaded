#nullable enable
using System;
using System.Globalization;

namespace RamSweep
{
    /// <summary>
    /// What an optimization really gained. Purging the standby list moves memory from standby to free but leaves the available memory
    /// (free + standby) unchanged, so both numbers are reported: the free memory gained and the available memory gained.
    /// </summary>
    internal sealed class OptimizationResult
    {
        /// <summary>
        /// Changes smaller than this (1 MB) are noise from other processes, not a result.
        /// </summary>
        public const long NoiseBytes = 1024 * 1024;

        /// <summary>
        /// How the result is described.
        /// </summary>
        public enum Kind
        {
            /// <summary>Nothing changed.</summary>
            Unchanged,

            /// <summary>Only the available memory changed.</summary>
            AvailableOnly,

            /// <summary>Free memory was gained (and the available memory is shown next to it).</summary>
            FreedAndAvailable
        }

        private OptimizationResult(long freeBytes, long availableBytes)
        {
            FreeBytes = freeBytes;
            AvailableBytes = availableBytes;
        }

        /// <summary>
        /// Gets the change of the free memory (truly free and zeroed pages), in bytes. Negative when it shrank.
        /// </summary>
        public long FreeBytes { get; }

        /// <summary>
        /// Gets the change of the available memory (free + standby), in bytes. Negative when it shrank.
        /// </summary>
        public long AvailableBytes { get; }

        /// <summary>
        /// Gets how the result is described.
        /// </summary>
        public Kind Description
        {
            get
            {
                if (FreeBytes >= NoiseBytes)
                    return Kind.FreedAndAvailable;

                return Math.Abs(AvailableBytes) >= NoiseBytes ? Kind.AvailableOnly : Kind.Unchanged;
            }
        }

        /// <summary>
        /// Measures the change between two snapshots of the physical memory.
        /// The free memory is the available memory without the standby list (all zero when the standby list is not available).
        /// </summary>
        /// <param name="before">The memory before.</param>
        /// <param name="after">The memory after.</param>
        /// <returns>The result.</returns>
        public static OptimizationResult Measure(Memory before, Memory after)
        {
            if (before == null)
                throw new ArgumentNullException(nameof(before));

            if (after == null)
                throw new ArgumentNullException(nameof(after));

            var availableBefore = before.Physical.Free.Bytes;
            var availableAfter = after.Physical.Free.Bytes;

            return new OptimizationResult(GetFreeBytes(after) - GetFreeBytes(before), availableAfter - availableBefore);
        }

        /// <summary>
        /// Gets the truly free memory: available minus the standby list.
        /// </summary>
        private static long GetFreeBytes(Memory memory)
        {
            var standby = memory.StandbyList != null ? memory.StandbyList.Bytes : 0;

            return Math.Max(0, memory.Physical.Free.Bytes - Math.Max(0, standby));
        }

        /// <summary>
        /// Gets the share of the total memory of the number the result is about (the free memory gained, or the available memory change).
        /// </summary>
        /// <param name="totalBytes">The installed memory.</param>
        /// <returns>The percentage; 0 when nothing changed.</returns>
        public double GetPercentage(long totalBytes)
        {
            switch (Description)
            {
                case Kind.FreedAndAvailable:
                    return OptimizationPolicy.GetPercentage(FreeBytes, totalBytes);

                case Kind.AvailableOnly:
                    return OptimizationPolicy.GetPercentage(Math.Abs(AvailableBytes), totalBytes);

                default:
                    return 0;
            }
        }

        /// <summary>
        /// Describes the result.
        /// </summary>
        /// <param name="freedWithAvailable">The text with {0} = free memory gained and {1} = available memory change, e.g. "freed {0} (available {1})".</param>
        /// <param name="availableChange">The text with {0} = available memory change, e.g. "available {0}".</param>
        /// <param name="unchanged">The text for no change, e.g. "unchanged".</param>
        /// <param name="culture">The culture.</param>
        /// <returns>The text; never says that 0 was freed.</returns>
        public string Format(string freedWithAvailable, string availableChange, string unchanged, CultureInfo culture)
        {
            switch (Description)
            {
                case Kind.FreedAndAvailable:
                    return string.Format(culture, freedWithAvailable, FormatSize(FreeBytes, false, culture), FormatAvailable(unchanged, culture));

                case Kind.AvailableOnly:
                    return string.Format(culture, availableChange, FormatSize(AvailableBytes, true, culture));

                default:
                    return unchanged;
            }
        }

        private string FormatAvailable(string unchanged, CultureInfo culture)
        {
            return Math.Abs(AvailableBytes) < NoiseBytes ? unchanged : FormatSize(AvailableBytes, true, culture);
        }

        private static string FormatSize(long bytes, bool signed, CultureInfo culture)
        {
            var size = Math.Abs(bytes).ToMemoryUnit();
            var sign = signed ? (bytes < 0 ? "-" : "+") : string.Empty;

            return string.Format(culture, "{0}{1:0.#} {2}", sign, size.Key, size.Value);
        }
    }
}
