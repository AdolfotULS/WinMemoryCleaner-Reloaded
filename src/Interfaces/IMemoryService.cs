namespace RamSweep
{
    /// <summary>
    /// IMemoryService
    /// </summary>
    public interface IMemoryService
    {
        /// <summary>
        /// Gets the memory info (RAM)
        /// </summary>
        Memory Memory { get; }

        /// <summary>
        /// Optimize the computer
        /// </summary>
        /// <param name="reason">Optimization reason</param>
        /// <param name="areas">Memory areas</param>
        void Optimize(Enums.Memory.Optimization.Reason reason, Enums.Memory.Areas areas);

        /// <summary>
        /// Optimize the computer, stopping between steps once cancellation is requested
        /// </summary>
        /// <param name="reason">Optimization reason</param>
        /// <param name="areas">Memory areas</param>
        /// <param name="cancellationToken">Cancellation token</param>
        void Optimize(Enums.Memory.Optimization.Reason reason, Enums.Memory.Areas areas, System.Threading.CancellationToken cancellationToken);

        /// <summary>
        /// Describes what an optimization would do, without changing anything (/DryRun)
        /// </summary>
        /// <param name="reason">Optimization reason the run simulates</param>
        /// <param name="areas">Memory areas</param>
        /// <returns>The report</returns>
        string GetDryRunReport(Enums.Memory.Optimization.Reason reason, Enums.Memory.Areas areas);
    }
}
