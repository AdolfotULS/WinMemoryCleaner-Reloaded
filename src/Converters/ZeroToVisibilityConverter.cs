#nullable enable

using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace WinMemoryCleaner
{
    /// <summary>
    /// Shows an element only when a count is zero, such as the empty state of a list.
    /// </summary>
    /// <seealso cref="IValueConverter" />
    public sealed class ZeroToVisibilityConverter : IValueConverter
    {
        /// <summary>
        /// Converts a count to <see cref="Visibility.Visible" /> when it is zero (or missing) and to <see cref="Visibility.Collapsed" /> otherwise.
        /// </summary>
        /// <param name="value">The count.</param>
        /// <param name="targetType">The type of the binding target property.</param>
        /// <param name="parameter">Not used.</param>
        /// <param name="culture">Not used.</param>
        /// <returns>The visibility.</returns>
        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            return value is int count && count != 0 ? Visibility.Collapsed : Visibility.Visible;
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
