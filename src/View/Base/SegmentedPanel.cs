#nullable enable

using System;
using System.Windows;
using System.Windows.Controls;

namespace WinMemoryCleaner
{
    /// <summary>
    /// Lays out the segments of the tab strip in one row that fills the width, so that long translations still fit:
    /// equal segments when every header fits; otherwise each segment gets its header width plus an equal share of the space left;
    /// when even that is too wide the headers go compact (<see cref="IsCompactProperty" />, the tab template hides the icons),
    /// and as a last resort the segments shrink in proportion and the headers trim.
    /// </summary>
    public sealed class SegmentedPanel : Panel
    {
        /// <summary>
        /// Set by the panel on each segment: true when the headers do not fit with their icons.
        /// (Set on the segments themselves: a tab item inherits from its tab control, not from the panel that hosts it.)
        /// </summary>
        public static readonly DependencyProperty IsCompactProperty = DependencyProperty.RegisterAttached(
            "IsCompact", typeof(bool), typeof(SegmentedPanel), new FrameworkPropertyMetadata(false));

        private double[] _desiredWidths = [];

        /// <summary>
        /// Gets whether the segment shows a compact header.
        /// </summary>
        /// <param name="element">The element.</param>
        /// <returns>True when the headers hide their icons.</returns>
        public static bool GetIsCompact(DependencyObject element)
        {
            if (element == null)
                throw new ArgumentNullException(nameof(element));

            return (bool)element.GetValue(IsCompactProperty);
        }

        /// <summary>
        /// Sets whether the segment shows a compact header.
        /// </summary>
        /// <param name="element">The element.</param>
        /// <param name="value">True to hide the header icons.</param>
        public static void SetIsCompact(DependencyObject element, bool value)
        {
            if (element == null)
                throw new ArgumentNullException(nameof(element));

            element.SetValue(IsCompactProperty, value);
        }

        /// <summary>
        /// Gives each segment its width: equal when all fit, by header width otherwise, shrunk in proportion when they do not fit at all.
        /// A segment that is not shown (desired width 0, for example collapsed) gets no width.
        /// </summary>
        /// <param name="desired">The width each header needs.</param>
        /// <param name="available">The width of the row.</param>
        /// <returns>The width of each segment.</returns>
        internal static double[] GetSegmentWidths(double[] desired, double available)
        {
            var widths = new double[desired.Length];
            double sum = 0, max = 0;
            var count = 0;

            foreach (var width in desired)
            {
                if (width <= 0)
                    continue;

                sum += width;
                max = Math.Max(max, width);
                count++;
            }

            if (count == 0)
                return widths;

            var equal = available / count;

            for (var i = 0; i < desired.Length; i++)
            {
                if (desired[i] <= 0)
                    widths[i] = 0;
                else if (max <= equal)
                    widths[i] = equal;
                else if (sum <= available)
                    widths[i] = desired[i] + (available - sum) / count;
                else
                    widths[i] = desired[i] * available / sum;
            }

            return widths;
        }

        /// <summary>
        /// Measures the segments: first with their icons, then compact when the row is too narrow, then at their final widths.
        /// </summary>
        /// <param name="availableSize">The available size.</param>
        /// <returns>The size the row needs.</returns>
        protected override Size MeasureOverride(Size availableSize)
        {
            var children = InternalChildren;

            if (children.Count == 0)
                return new Size();

            _desiredWidths = MeasureDesiredWidths(false);

            if (!double.IsInfinity(availableSize.Width) && Sum(_desiredWidths) > availableSize.Width)
                _desiredWidths = MeasureDesiredWidths(true);

            var height = 0d;

            if (double.IsInfinity(availableSize.Width))
            {
                for (var i = 0; i < children.Count; i++)
                    height = Math.Max(height, children[i].DesiredSize.Height);

                return new Size(Sum(_desiredWidths), height);
            }

            var widths = GetSegmentWidths(_desiredWidths, availableSize.Width);

            for (var i = 0; i < children.Count; i++)
            {
                children[i].Measure(new Size(widths[i], availableSize.Height));
                height = Math.Max(height, children[i].DesiredSize.Height);
            }

            return new Size(availableSize.Width, height);
        }

        /// <summary>
        /// Places the segments side by side, in reading order (WPF mirrors the row for right-to-left languages).
        /// </summary>
        /// <param name="finalSize">The final size.</param>
        /// <returns>The size used.</returns>
        protected override Size ArrangeOverride(Size finalSize)
        {
            var children = InternalChildren;
            var desired = _desiredWidths.Length == children.Count ? _desiredWidths : new double[children.Count];
            var widths = GetSegmentWidths(desired, finalSize.Width);
            var x = 0d;

            for (var i = 0; i < children.Count; i++)
            {
                children[i].Arrange(new Rect(x, 0, widths[i], finalSize.Height));
                x += widths[i];
            }

            return finalSize;
        }

        private static double Sum(double[] values)
        {
            var sum = 0d;

            foreach (var value in values)
                sum += value;

            return sum;
        }

        private double[] MeasureDesiredWidths(bool compact)
        {
            var children = InternalChildren;
            var widths = new double[children.Count];

            for (var i = 0; i < children.Count; i++)
            {
                if (GetIsCompact(children[i]) != compact)
                    SetIsCompact(children[i], compact);

                children[i].Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                widths[i] = children[i].DesiredSize.Width;
            }

            return widths;
        }
    }
}
