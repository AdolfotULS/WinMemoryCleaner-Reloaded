namespace WinMemoryCleaner
{
    /// <summary>
    /// Log Optimization Data Memory Area
    /// </summary>
    public class LogOptimizationDataMemoryArea
    {
        /// <summary>
        /// Gets the duration.
        /// </summary>
        /// <value>
        /// The duration.
        /// </value>
        public required string Duration { get; init; }

        /// <summary>
        /// Gets the error.
        /// </summary>
        /// <value>
        /// The error; <c>null</c> when the area was optimized.
        /// </value>
        public string Error { get; init; }

        /// <summary>
        /// Gets the area.
        /// </summary>
        /// <value>
        /// The area.
        /// </value>
        public required string Name { get; init; }
    }
}
