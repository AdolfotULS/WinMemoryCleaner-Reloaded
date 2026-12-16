namespace RamSweep
{
    /// <summary>
    /// What "Free memory" did to an app.
    /// </summary>
    public sealed class AppTrimResult
    {
        /// <summary>
        /// Gets or sets how many processes could not be trimmed (they exited, or Windows denied access).
        /// </summary>
        public int Failed { get; set; }

        /// <summary>
        /// Gets or sets how many processes were left alone because they are in use (foreground, visible or playing audio).
        /// </summary>
        public int InUse { get; set; }

        /// <summary>
        /// Gets or sets how many processes were trimmed.
        /// </summary>
        public int Trimmed { get; set; }
    }
}
