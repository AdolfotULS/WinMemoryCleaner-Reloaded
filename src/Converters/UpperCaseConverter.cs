#nullable enable
using System;
using System.Globalization;
using System.Windows.Data;

namespace WinMemoryCleaner
{
    /// <summary>
    /// Converts a text to upper case with the app language rules (for example the Turkish dotted I), for the card titles.
    /// </summary>
    /// <seealso cref="IValueConverter" />
    [ValueConversion(typeof(string), typeof(string))]
    public sealed class UpperCaseConverter : IValueConverter
    {
        /// <summary>
        /// Converts the text to upper case.
        /// </summary>
        /// <param name="value">The text.</param>
        /// <param name="targetType">The type of the target property. Not used.</param>
        /// <param name="parameter">Not used.</param>
        /// <param name="culture">The culture of the binding, used when the app language is not available.</param>
        /// <returns>The upper case text, or the value unchanged when it is not a text.</returns>
        public object? Convert(object? value, Type targetType, object? parameter, CultureInfo? culture)
        {
            var text = value as string;

            if (text == null)
                return value;

            return text.ToUpper(GetCulture(culture));
        }

        /// <summary>
        /// Not supported: upper case cannot be undone.
        /// </summary>
        /// <param name="value">Not used.</param>
        /// <param name="targetType">Not used.</param>
        /// <param name="parameter">Not used.</param>
        /// <param name="culture">Not used.</param>
        /// <returns><see cref="Binding.DoNothing" />.</returns>
        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo? culture)
        {
            return Binding.DoNothing;
        }

        private static CultureInfo GetCulture(CultureInfo? culture)
        {
            try
            {
                return Localizer.Culture ?? culture ?? CultureInfo.InvariantCulture;
            }
            catch (InvalidOperationException)
            {
                return culture ?? CultureInfo.InvariantCulture;
            }
        }
    }
}
