#nullable enable
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Windows;
using WinFormsColor = System.Drawing.Color;
using WpfApplication = System.Windows.Application;
using WpfBrush = System.Windows.Media.SolidColorBrush;
using WpfColor = System.Windows.Media.Color;

namespace WinMemoryCleaner
{
    /// <summary>
    /// Applies the app theme by swapping the Themes/Dark.xaml or Themes/Light.xaml resource dictionary
    /// in Application.Current.Resources.MergedDictionaries (views reference its brushes with DynamicResource).
    /// </summary>
    public static class ThemeManager
    {
        // Theme preference (System follows the Windows app theme; the taskbar has its own setting)
        private const string AppsUseLightThemeRegistryValue = "AppsUseLightTheme";
        private const string PersonalizeRegistryKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
        private const string SystemUsesLightThemeRegistryValue = "SystemUsesLightTheme";
        private const string ThemesFolder = "Themes/";

        private static readonly Lazy<List<WpfBrush>> _brushes = new Lazy<List<WpfBrush>>(CreateBrushes);
        private static readonly object _lock = new object();
        private static bool _isFollowingSystem;
        private static Enums.ThemeMode _mode = Enums.ThemeMode.Dark;
        private static Enums.Theme _theme = Enums.Theme.Dark; // App.xaml merges Themes/Dark.xaml by default

        /// <summary>
        /// Occurs after the applied theme changed (e.g. to refresh the tray icon menu colors). Raised on the UI thread.
        /// </summary>
        public static event EventHandler? ThemeChanged;

        /// <summary>
        /// Gets the accent color for Windows Forms controls.
        /// </summary>
        public static WinFormsColor AccentColor
        {
            get { return GetColor("Accent", WinFormsColor.FromArgb(0x00, 0xAE, 0xF7)); }
        }

        /// <summary>
        /// Gets the named colors (opaque, sorted by hue) offered for the tray icon.
        /// </summary>
        public static List<WpfBrush> Brushes
        {
            get { return new List<WpfBrush>(_brushes.Value); }
        }

        /// <summary>
        /// Gets the current theme preference.
        /// </summary>
        public static Enums.ThemeMode Mode
        {
            get
            {
                lock (_lock)
                {
                    return _mode;
                }
            }
        }

        /// <summary>
        /// Gets the primary background color for Windows Forms controls.
        /// </summary>
        public static WinFormsColor PrimaryBackgroundColor
        {
            get { return GetColor("PrimaryBackground", WinFormsColor.FromArgb(0x20, 0x20, 0x20)); }
        }

        /// <summary>
        /// Gets the secondary background color for Windows Forms controls.
        /// </summary>
        public static WinFormsColor SecondaryBackgroundColor
        {
            get { return GetColor("SecondaryBackground", WinFormsColor.FromArgb(0x2C, 0x2C, 0x2C)); }
        }

        /// <summary>
        /// Gets the secondary border color for Windows Forms controls.
        /// </summary>
        public static WinFormsColor SecondaryBorderColor
        {
            get { return GetColor("SecondaryBorder", WinFormsColor.FromArgb(0x70, 0x70, 0x70)); }
        }

        /// <summary>
        /// Gets the secondary foreground color for Windows Forms controls.
        /// </summary>
        public static WinFormsColor SecondaryForegroundColor
        {
            get { return GetColor("SecondaryForeground", WinFormsColor.White); }
        }

        /// <summary>
        /// Gets or sets the applied theme. Setting it swaps the theme resource dictionary.
        /// </summary>
        /// <exception cref="ArgumentException">The theme is not defined.</exception>
        public static Enums.Theme Theme
        {
            get
            {
                lock (_lock)
                {
                    return _theme;
                }
            }
            set
            {
                if (!Enum.IsDefined(typeof(Enums.Theme), value))
                    throw new ArgumentException("Invalid theme value: " + value, "value");

                lock (_lock)
                {
                    if (_theme == value)
                        return;

                    Load(value);
                    _theme = value;
                }
            }
        }

        /// <summary>
        /// Gets the available themes.
        /// </summary>
        public static List<Enums.Theme> Themes
        {
            get { return Enum.GetValues(typeof(Enums.Theme)).Cast<Enums.Theme>().ToList(); }
        }

        /// <summary>
        /// Applies a theme preference. System resolves the Windows app theme and keeps following it until another mode is applied.
        /// </summary>
        /// <param name="mode">The theme preference.</param>
        public static void Apply(Enums.ThemeMode mode)
        {
            if (!Enum.IsDefined(typeof(Enums.ThemeMode), mode))
                mode = Enums.ThemeMode.System;

            lock (_lock)
            {
                _mode = mode;

                if (mode == Enums.ThemeMode.System)
                    FollowSystem();
                else
                    StopFollowingSystem();
            }

            ApplyTheme(Resolve(mode));
        }

        /// <summary>
        /// Stops following the Windows theme (SystemEvents holds a static reference to the handler).
        /// </summary>
        public static void Cleanup()
        {
            lock (_lock)
            {
                StopFollowingSystem();
            }
        }

        /// <summary>
        /// Gets the Windows app theme (HKCU ... Themes\Personalize AppsUseLightTheme: 0 = dark). Dark when it cannot be read (e.g. before Windows 10).
        /// </summary>
        /// <returns>The Windows app theme.</returns>
        public static Enums.Theme GetSystemTheme()
        {
            return ReadPersonalizeTheme(AppsUseLightThemeRegistryValue);
        }

        /// <summary>
        /// Gets the Windows taskbar theme (HKCU ... Themes\Personalize SystemUsesLightTheme: 0 = dark), where the tray icon is drawn.
        /// Dark when it cannot be read (e.g. before Windows 10, whose taskbar is dark).
        /// </summary>
        /// <returns>The Windows taskbar theme.</returns>
        public static Enums.Theme GetTaskbarTheme()
        {
            return ReadPersonalizeTheme(SystemUsesLightThemeRegistryValue);
        }

        private static void ApplyTheme(Enums.Theme theme)
        {
            var app = WpfApplication.Current;

            // Application resources must be changed on the UI thread
            if (app != null && app.Dispatcher != null && !app.Dispatcher.CheckAccess())
            {
                if (!app.Dispatcher.HasShutdownStarted)
                    app.Dispatcher.BeginInvoke((Action)(() => ApplyTheme(theme)));

                return;
            }

            try
            {
                if (Theme == theme)
                    return;

                Theme = theme;
            }
            catch (Exception e)
            {
                Logger.Error("Failed to apply theme " + theme + ": " + e.Message);
                return;
            }

            // Release the previous theme dictionary
            App.ReleaseMemory();

            var handler = ThemeChanged;

            if (handler == null)
                return;

            try
            {
                handler(null, EventArgs.Empty);
            }
            catch (Exception e)
            {
                Logger.Error("Theme changed handler failed: " + e.Message);
            }
        }

        private static List<WpfBrush> CreateBrushes()
        {
            var brushes = new List<WpfBrush>();

            foreach (var property in typeof(WinFormsColor).GetProperties(BindingFlags.Public | BindingFlags.Static))
            {
                if (property.PropertyType != typeof(WinFormsColor))
                    continue;

                var color = (WinFormsColor)property.GetValue(null, null);

                if (color.A != 255)
                    continue;

                var brush = new WpfBrush(WpfColor.FromArgb(color.A, color.R, color.G, color.B));
                brush.Freeze();
                brushes.Add(brush);
            }

            return brushes
                .OrderBy(brush => ToWinFormsColor(brush.Color).GetHue())
                .ThenBy(brush => ToWinFormsColor(brush.Color).GetSaturation())
                .ThenBy(brush => ToWinFormsColor(brush.Color).GetBrightness())
                .ToList();
        }

        private static void FollowSystem()
        {
            if (_isFollowingSystem)
                return;

            // Only the real app follows Windows: hosts without a message loop (unit tests) would block SystemEvents
            if (!(WpfApplication.Current is App))
                return;

            try
            {
                SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
                _isFollowingSystem = true;
            }
            catch (Exception e)
            {
                Logger.Warning("Failed to listen to Windows theme changes: " + e.Message);
            }
        }

        private static WinFormsColor GetColor(string resourceKey, WinFormsColor fallback)
        {
            var app = WpfApplication.Current;

            if (app == null)
                return fallback;

            // The indexer also searches the merged theme dictionary; its brushes are frozen, so any thread can read them
            var brush = app.Resources[resourceKey] as WpfBrush;

            return brush != null ? ToWinFormsColor(brush.Color) : fallback;
        }

        private static bool IsThemeDictionary(ResourceDictionary dictionary)
        {
            return dictionary != null && dictionary.Source != null && dictionary.Source.OriginalString.IndexOf(ThemesFolder, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static void Load(Enums.Theme theme)
        {
            var app = WpfApplication.Current;

            // No application (e.g. unit tests): only the theme value changes
            if (app == null)
                return;

            var dictionary = new ResourceDictionary
            {
                Source = new Uri(string.Format(CultureInfo.InvariantCulture, "pack://application:,,,/{0};component/{1}{2}.xaml", typeof(ThemeManager).Assembly.GetName().Name, ThemesFolder, theme), UriKind.Absolute)
            };

            var dictionaries = app.Resources.MergedDictionaries;

            for (var i = 0; i < dictionaries.Count; i++)
            {
                if (!IsThemeDictionary(dictionaries[i]))
                    continue;

                // Replacing the dictionary in place notifies every DynamicResource reference
                dictionaries[i] = dictionary;
                return;
            }

            dictionaries.Add(dictionary);
        }

        private static void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
        {
            // Switching the Windows app theme raises General ("ImmersiveColorSet")
            if (e.Category != UserPreferenceCategory.General || Mode != Enums.ThemeMode.System)
                return;

            ApplyTheme(GetSystemTheme());
        }

        private static Enums.Theme ReadPersonalizeTheme(string valueName)
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(PersonalizeRegistryKey))
                {
                    var value = key != null ? key.GetValue(valueName, null) : null;

                    if (value == null)
                        return Enums.Theme.Dark;

                    return Convert.ToInt32(value, CultureInfo.InvariantCulture) == 0 ? Enums.Theme.Dark : Enums.Theme.Light;
                }
            }
            catch (Exception e)
            {
                Logger.Warning("Failed to read the Windows theme (" + valueName + "): " + e.Message);
                return Enums.Theme.Dark;
            }
        }

        private static Enums.Theme Resolve(Enums.ThemeMode mode)
        {
            switch (mode)
            {
                case Enums.ThemeMode.Dark:
                    return Enums.Theme.Dark;

                case Enums.ThemeMode.Light:
                    return Enums.Theme.Light;

                default:
                    return GetSystemTheme();
            }
        }

        private static void StopFollowingSystem()
        {
            if (!_isFollowingSystem)
                return;

            SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
            _isFollowingSystem = false;
        }

        private static WinFormsColor ToWinFormsColor(WpfColor color)
        {
            return WinFormsColor.FromArgb(color.A, color.R, color.G, color.B);
        }
    }
}
