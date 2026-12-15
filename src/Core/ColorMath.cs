#nullable enable

using System;
using System.Globalization;

namespace WinMemoryCleaner
{
    /// <summary>
    /// Pure HSV, RGB and hex color math. It has no WPF or System.Drawing dependency.
    /// </summary>
    public static class ColorMath
    {
        /// <summary>
        /// Converts HSV to RGB. The hue wraps into [0, 360) (NaN is 0); saturation and value are clamped to [0, 1].
        /// </summary>
        /// <param name="hue">The hue in degrees.</param>
        /// <param name="saturation">The saturation, from 0 to 1.</param>
        /// <param name="value">The value (brightness), from 0 to 1.</param>
        /// <returns>The color as bytes, rounded to the nearest (away from zero).</returns>
        public static (byte R, byte G, byte B) HsvToRgb(double hue, double saturation, double value)
        {
            hue = NormalizeHue(hue);
            saturation = Clamp01(saturation);
            value = Clamp01(value);

            var chroma = value * saturation;
            var sector = hue / 60.0;
            var x = chroma * (1 - Math.Abs(sector % 2 - 1));
            var m = value - chroma;

            double r, g, b;

            switch ((int)sector)
            {
                case 0: r = chroma; g = x; b = 0; break;
                case 1: r = x; g = chroma; b = 0; break;
                case 2: r = 0; g = chroma; b = x; break;
                case 3: r = 0; g = x; b = chroma; break;
                case 4: r = x; g = 0; b = chroma; break;
                default: r = chroma; g = 0; b = x; break;
            }

            return (ToByte(r + m), ToByte(g + m), ToByte(b + m));
        }

        /// <summary>
        /// Converts RGB to HSV. Grays return hue 0 and saturation 0; black returns value 0.
        /// </summary>
        /// <param name="r">The red channel.</param>
        /// <param name="g">The green channel.</param>
        /// <param name="b">The blue channel.</param>
        /// <returns>The hue in degrees [0, 360), and the saturation and value in [0, 1].</returns>
        public static (double Hue, double Saturation, double Value) RgbToHsv(byte r, byte g, byte b)
        {
            double rf = r / 255.0, gf = g / 255.0, bf = b / 255.0;
            var max = Math.Max(rf, Math.Max(gf, bf));
            var min = Math.Min(rf, Math.Min(gf, bf));
            var delta = max - min;

            if (delta <= 0)
                return (0, 0, max);

            double hue;

            if (max == rf)
                hue = 60 * (((gf - bf) / delta) % 6);
            else if (max == gf)
                hue = 60 * ((bf - rf) / delta + 2);
            else
                hue = 60 * ((rf - gf) / delta + 4);

            return (NormalizeHue(hue), delta / max, max);
        }

        /// <summary>
        /// Formats a color as upper case "#RRGGBB".
        /// </summary>
        /// <param name="r">The red channel.</param>
        /// <param name="g">The green channel.</param>
        /// <param name="b">The blue channel.</param>
        /// <returns>The hex text.</returns>
        public static string ToHex(byte r, byte g, byte b)
        {
            return string.Format(CultureInfo.InvariantCulture, "#{0:X2}{1:X2}{2:X2}", r, g, b);
        }

        /// <summary>
        /// Parses "#RRGGBB" or "RRGGBB" in any case, ignoring surrounding whitespace.
        /// </summary>
        /// <param name="text">The text to parse.</param>
        /// <param name="r">The red channel, or 0 on failure.</param>
        /// <param name="g">The green channel, or 0 on failure.</param>
        /// <param name="b">The blue channel, or 0 on failure.</param>
        /// <returns><c>true</c> if the text is a valid 6-digit hex color; otherwise <c>false</c>.</returns>
        public static bool TryParseHex(string? text, out byte r, out byte g, out byte b)
        {
            r = g = b = 0;

            if (text == null)
                return false;

            var hex = text.Trim();

            if (hex.StartsWith("#", StringComparison.Ordinal))
                hex = hex.Substring(1);

            if (hex.Length != 6)
                return false;

            foreach (var c in hex)
                if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F')))
                    return false;

            r = byte.Parse(hex.Substring(0, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
            g = byte.Parse(hex.Substring(2, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
            b = byte.Parse(hex.Substring(4, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);

            return true;
        }

        /// <summary>
        /// Clamps a value to [0, 1]; NaN becomes 0.
        /// </summary>
        private static double Clamp01(double value)
        {
            if (double.IsNaN(value) || value < 0)
                return 0;

            return value > 1 ? 1 : value;
        }

        /// <summary>
        /// Wraps a hue into [0, 360); NaN and infinity become 0.
        /// </summary>
        private static double NormalizeHue(double hue)
        {
            if (double.IsNaN(hue) || double.IsInfinity(hue))
                return 0;

            hue %= 360;

            if (hue < 0)
                hue += 360;

            return hue >= 360 ? 0 : hue;
        }

        /// <summary>
        /// Converts a 0 to 1 channel to the nearest byte.
        /// </summary>
        private static byte ToByte(double channel)
        {
            return (byte)Math.Round(Clamp01(channel) * 255, MidpointRounding.AwayFromZero);
        }
    }
}
