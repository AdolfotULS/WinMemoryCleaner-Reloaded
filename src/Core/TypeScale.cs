#nullable enable
using System;
using System.Collections.Generic;
using System.Windows;

namespace RamSweep
{
    /// <summary>
    /// Scales the Carbon &amp; Sky type ramp (Resources/Typography.xaml) with the font size slider.
    /// Body-md matches the font size; the other roles keep their design ratio to it (design sizes are relative to a 13 px body).
    /// </summary>
    public static class TypeScale
    {
        /// <summary>
        /// The body-md size of the design system, in pixels.
        /// </summary>
        public const double DesignBodySize = 13;

        /// <summary>
        /// The smallest font size (the font size slider minimum).
        /// </summary>
        public const double MinimumFontSize = 10;

        /// <summary>
        /// The largest font size (the font size slider maximum).
        /// </summary>
        public const double MaximumFontSize = 18;

        /// <summary>
        /// Rounds a Windows message font size to a whole slider step inside the slider range.
        /// The message font is 12 at 100 % and grows with Settings > Accessibility > Text size;
        /// WPF applies the display scaling on top, as for every other size.
        /// </summary>
        /// <param name="messageFontSize">The Windows message font size, in device-independent pixels.</param>
        /// <returns>The font size.</returns>
        public static double FromWindows(double messageFontSize)
        {
            if (double.IsNaN(messageFontSize) || double.IsInfinity(messageFontSize) || messageFontSize <= 0)
                return 12;

            return Math.Min(MaximumFontSize, Math.Max(MinimumFontSize, Math.Round(messageFontSize, MidpointRounding.AwayFromZero)));
        }

        /// <summary>
        /// Gets the font size in use: the Windows one when it is followed, otherwise the saved one.
        /// </summary>
        /// <param name="followWindows">Whether the font size follows the Windows text size.</param>
        /// <param name="savedFontSize">The font size chosen with the slider.</param>
        /// <param name="messageFontSize">The Windows message font size.</param>
        /// <returns>The font size.</returns>
        public static double Resolve(bool followWindows, double savedFontSize, double messageFontSize)
        {
            if (followWindows || double.IsNaN(savedFontSize) || double.IsInfinity(savedFontSize) || savedFontSize <= 0)
                return FromWindows(messageFontSize);

            return Math.Min(MaximumFontSize, Math.Max(MinimumFontSize, savedFontSize));
        }

        /// <summary>
        /// The type roles: resource suffix, design font size and design line height (pixels).
        /// </summary>
        public static readonly IReadOnlyList<Tuple<string, double, double>> Roles = Array.AsReadOnly(new[]
        {
            Tuple.Create("HeadlineLg", 20d, 28d),
            Tuple.Create("HeadlineSm", 16d, 22d),
            Tuple.Create("TitleMd", 14d, 20d),
            Tuple.Create("BodyMd", 13d, 19d),
            Tuple.Create("BodySm", 12d, 16d),
            Tuple.Create("LabelLg", 13d, 18d),
            Tuple.Create("LabelSm", 11d, 14d),
            Tuple.Create("MonoMd", 12d, 16d),
            Tuple.Create("MonoSm", 11d, 14d)
        });

        /// <summary>
        /// Writes the FontSize{Role} and LineHeight{Role} values for the given font size.
        /// </summary>
        /// <param name="resources">The resources to update (the application resources).</param>
        /// <param name="fontSize">The font size chosen with the slider.</param>
        /// <exception cref="ArgumentNullException"><paramref name="resources" /> is null.</exception>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="fontSize" /> is not a positive number.</exception>
        public static void Apply(ResourceDictionary resources, double fontSize)
        {
            if (resources == null)
                throw new ArgumentNullException(nameof(resources));

            if (double.IsNaN(fontSize) || double.IsInfinity(fontSize) || fontSize <= 0)
                throw new ArgumentOutOfRangeException(nameof(fontSize), fontSize, "The font size must be a positive number.");

            var scale = fontSize / DesignBodySize;

            foreach (var role in Roles)
            {
                resources["FontSize" + role.Item1] = role.Item2 * scale;
                resources["LineHeight" + role.Item1] = role.Item3 * scale;
            }
        }
    }
}
