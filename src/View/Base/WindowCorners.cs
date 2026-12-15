#nullable enable
using System;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace WinMemoryCleaner
{
    /// <summary>
    /// Rounds the corners of a borderless window that uses <see cref="System.Windows.Shell.WindowChrome" /> (no AllowsTransparency).
    /// Windows 11 rounds it with DWM (antialiased, with the system border and shadow; DWM fixes the radius at 8 px).
    /// Windows 7 and 10 have no rounded windows, so the window gets a 12 px region (its corners are not antialiased).
    /// </summary>
    public static class WindowCorners
    {
        /// <summary>
        /// The corner radius of the window on Windows 7 and 10, in device independent pixels.
        /// </summary>
        public const double RegionRadius = 12;

        /// <summary>
        /// The corner radius DWM gives a rounded window on Windows 11, in device independent pixels.
        /// </summary>
        public const double SystemRadius = 8;

        private const int DwmWindowCornerPreference = 33;
        private const int DwmWindowCornerRound = 2;
        private const int Windows11Build = 22000;

        private static readonly bool _useSystemCorners = Environment.OSVersion.Version.Major >= 10 && Environment.OSVersion.Version.Build >= Windows11Build;

        /// <summary>
        /// Gets the border the window content draws: none on Windows 11 (DWM draws it), 1 px elsewhere.
        /// </summary>
        public static Thickness BorderThickness
        {
            get { return new Thickness(_useSystemCorners ? 0 : 1); }
        }

        /// <summary>
        /// Gets the corner radius the window content uses, matching the window corners.
        /// </summary>
        public static CornerRadius CornerRadius
        {
            get { return new CornerRadius(_useSystemCorners ? SystemRadius : RegionRadius); }
        }

        /// <summary>
        /// Gets a value indicating whether DWM rounds the corners (Windows 11 or later).
        /// </summary>
        public static bool UseSystemCorners
        {
            get { return _useSystemCorners; }
        }

        /// <summary>
        /// Rounds the window corners now and whenever its size changes.
        /// </summary>
        /// <param name="window">The window.</param>
        /// <exception cref="ArgumentNullException"><paramref name="window" /> is null.</exception>
        public static void Attach(Window window)
        {
            if (window == null)
                throw new ArgumentNullException(nameof(window));

            window.SourceInitialized += (sender, e) => Apply(window);

            if (!_useSystemCorners)
                window.SizeChanged += (sender, e) => Apply(window);
        }

        /// <summary>
        /// Gets the size, in device pixels, of the elliptical corner region for a radius in device independent pixels.
        /// </summary>
        /// <param name="radius">The radius, in device independent pixels.</param>
        /// <param name="dpiScale">The device pixels per device independent pixel.</param>
        /// <returns>The ellipse diameter in device pixels (at least 1).</returns>
        public static int GetRegionEllipse(double radius, double dpiScale)
        {
            return Math.Max(1, (int)Math.Round(radius * 2 * dpiScale));
        }

        private static void Apply(Window window)
        {
            var handle = new WindowInteropHelper(window).Handle;

            if (handle == IntPtr.Zero)
                return;

            if (_useSystemCorners)
            {
                var preference = DwmWindowCornerRound;

                NativeMethods.DwmSetWindowAttribute(handle, DwmWindowCornerPreference, ref preference, sizeof(int));
                return;
            }

            var source = PresentationSource.FromVisual(window);
            var scale = source != null && source.CompositionTarget != null ? source.CompositionTarget.TransformToDevice.M11 : 1d;
            var width = (int)Math.Ceiling(window.ActualWidth * scale);
            var height = (int)Math.Ceiling(window.ActualHeight * scale);

            if (width <= 0 || height <= 0)
                return;

            var ellipse = GetRegionEllipse(RegionRadius, scale);
            var region = NativeMethods.CreateRoundRectRgn(0, 0, width + 1, height + 1, ellipse, ellipse);

            if (region == IntPtr.Zero)
                return;

            if (NativeMethods.SetWindowRgn(handle, region, true) == 0)
                NativeMethods.DeleteObject(region);
        }
    }
}
