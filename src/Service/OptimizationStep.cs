using System;

namespace WinMemoryCleaner
{
    /// <summary>
    /// A memory area optimization: its display name and the action that optimizes it.
    /// </summary>
    internal sealed class OptimizationStep
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="OptimizationStep" /> class.
        /// </summary>
        /// <param name="name">The memory area display name.</param>
        /// <param name="optimize">The action that optimizes the memory area.</param>
        public OptimizationStep(string name, Action optimize)
        {
            if (optimize == null)
                throw new ArgumentNullException("optimize");

            Name = name;
            Optimize = optimize;
        }

        /// <summary>
        /// Gets the memory area display name.
        /// </summary>
        public string Name { get; private set; }

        /// <summary>
        /// Gets the action that optimizes the memory area.
        /// </summary>
        public Action Optimize { get; private set; }
    }
}
