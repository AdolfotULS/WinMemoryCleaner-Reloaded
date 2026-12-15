#nullable enable

using System;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;

namespace WinMemoryCleaner
{
    /// <summary>
    /// Shows a <see cref="Color" /> as its #RRGGBB code, such as the name and tooltip of a color swatch.
    /// </summary>
    /// <seealso cref="IValueConverter" />
    public sealed class ColorToHexConverter : IValueConverter
    {
        /// <summary>
        /// Converts a <see cref="Color" /> to its #RRGGBB code (the alpha channel is ignored).
        /// </summary>
        /// <param name="value">The color.</param>
        /// <param name="targetType">The type of the binding target property.</param>
        /// <param name="parameter">Not used.</param>
        /// <param name="culture">Not used.</param>
        /// <returns>The #RRGGBB code, or <c>null</c> when the value is not a color.</returns>
        public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            return value is Color color ? ColorMath.ToHex(color.R, color.G, color.B) : null;
        }

        /// <summary>
        /// Not supported: the conversion is one way.
        /// </summary>
        /// <param name="value">The value that is produced by the binding target.</param>
        /// <param name="targetType">The type to convert to.</param>
        /// <param name="parameter">The converter parameter to use.</param>
        /// <param name="culture">The culture to use in the converter.</param>
        /// <returns><see cref="Binding.DoNothing" />.</returns>
        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            return Binding.DoNothing;
        }
    }
}
