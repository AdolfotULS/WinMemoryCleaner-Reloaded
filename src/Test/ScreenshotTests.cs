using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

#pragma warning disable CS1591 // Missing XML comment for publicly visible type or member

namespace RamSweep.Test
{
    /// <summary>
    /// Renders the documentation screenshots (docs/assets/images) with the default settings and the dark theme, and the light theme ones in the test work directory.
    /// WMC_SCREENSHOT_DIR, when set, is the output directory for both themes.
    /// The window is rendered in memory and never shown, the app does not start, no tray icon is created and settings live in an in-memory store.
    /// Run on demand: nunit3-console RamSweep.Tests.dll --where "cat == Screenshots"
    /// </summary>
    [TestFixture, Category("Screenshots"), Explicit("Writes the documentation screenshots."), Apartment(ApartmentState.STA)]
    public class ScreenshotTests
    {
        private static string SourceDirectory
        {
            get { return Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory, "..", "..", "..")); }
        }

        private static Application _application;

        [TestCase(Enums.ThemeMode.Dark)]
        [TestCase(Enums.ThemeMode.Light)]
        public void RenderDocumentationScreenshots(Enums.ThemeMode theme)
        {

            var previousStore = Settings.Store;
            Settings.Store = new MemorySettingsStore();

            try
            {
                Settings.Reset();
                Settings.ThemeMode = theme;
                Settings.Save();

                PrepareApplication(theme);

                var directory = Environment.GetEnvironmentVariable("WMC_SCREENSHOT_DIR");

                if (string.IsNullOrEmpty(directory))
                    directory = theme == Enums.ThemeMode.Dark ? Path.Combine(SourceDirectory, "..", "docs", "assets", "images") : TestContext.CurrentContext.WorkDirectory;

                var suffix = theme == Enums.ThemeMode.Dark ? string.Empty : "-" + theme.ToString().ToLowerInvariant();

                var window = new MainWindow();
                var viewModel = (MainViewModel)window.DataContext;

                try
                {
                    viewModel.SelectedProcess = "explorer";
                    viewModel.AddProcessToExclusionListCommand.Execute("explorer");
                    viewModel.SelectedProcess = string.Empty;

                    for (var tab = 0; tab < TabNames.Length; tab++)
                    {
                        viewModel.SelectedTab = tab;
                        ShowTabData(viewModel, TabNames[tab]);
                        Render(window, Path.Combine(directory, (tab == 0 ? "main-window" : "main-window-" + TabNames[tab]) + suffix + ".png"));
                    }

                    viewModel.SelectedTab = 0;
                    viewModel.ShowVirtualMemory = true;
                    viewModel.CompactMode = true;
                    Render(window, Path.Combine(directory, "main-window-compact" + suffix + ".png"));
                }
                finally
                {
                    viewModel.Dispose();
                    window.Close();
                }
            }
            finally
            {
                Settings.Store = previousStore;
                Settings.Load();
            }
        }

        /// <summary>
        /// Renders the Settings tab in long and short languages, to check that no text is cut or overlaps. The images go to WMC_SCREENSHOT_DIR or the work directory, not to the documentation.
        /// </summary>
        [TestCase("de")]
        [TestCase("ru")]
        [TestCase("pt-BR")]
        [TestCase("en")]
        [TestCase("es")]
        public void RenderSettingsTabInLanguage(string culture)
        {
            var previousStore = Settings.Store;
            Settings.Store = new MemorySettingsStore();

            try
            {
                Settings.Reset();
                Settings.ThemeMode = Enums.ThemeMode.Dark;
                Settings.Save();

                PrepareApplication(Enums.ThemeMode.Dark);

                var directory = Environment.GetEnvironmentVariable("WMC_SCREENSHOT_DIR");

                if (string.IsNullOrEmpty(directory))
                    directory = TestContext.CurrentContext.WorkDirectory;

                var window = new MainWindow();
                var viewModel = (MainViewModel)window.DataContext;

                try
                {
                    viewModel.Language = Localizer.Languages.First(language => language.Name.StartsWith(culture, StringComparison.OrdinalIgnoreCase));
                    viewModel.SelectedProcess = string.Empty;

                    for (var tab = 0; tab < TabNames.Length; tab++)
                    {
                        viewModel.SelectedTab = tab;
                        Render(window, Path.Combine(directory, "main-window-" + TabNames[tab] + "-" + culture + ".png"));
                    }
                }
                finally
                {
                    viewModel.Language = Localizer.Languages.First(language => language.Name.StartsWith("en", StringComparison.OrdinalIgnoreCase));
                    viewModel.Dispose();
                    window.Close();
                }
            }
            finally
            {
                Settings.Store = previousStore;
                Settings.Load();
            }
        }

        /// <summary>
        /// Renders the Tray icon tab with the background color picker open: the popup is drawn under its chip, as on screen. Dark goes to the documentation, light to the work directory.
        /// </summary>
        [TestCase(Enums.ThemeMode.Dark)]
        [TestCase(Enums.ThemeMode.Light)]
        public void RenderColorPickerOpen(Enums.ThemeMode theme)
        {
            var previousStore = Settings.Store;
            Settings.Store = new MemorySettingsStore();

            try
            {
                Settings.Reset();
                Settings.ThemeMode = theme;
                Settings.Save();

                PrepareApplication(theme);

                var directory = Environment.GetEnvironmentVariable("WMC_SCREENSHOT_DIR");

                if (string.IsNullOrEmpty(directory))
                    directory = theme == Enums.ThemeMode.Dark ? Path.Combine(SourceDirectory, "..", "docs", "assets", "images") : TestContext.CurrentContext.WorkDirectory;

                var suffix = theme == Enums.ThemeMode.Dark ? string.Empty : "-" + theme.ToString().ToLowerInvariant();
                var window = new MainWindow();
                var viewModel = (MainViewModel)window.DataContext;

                try
                {
                    viewModel.SelectedProcess = string.Empty;
                    viewModel.SelectedTab = 2;
                    viewModel.TrayIconShowMemoryUsage = true;

                    var content = (FrameworkElement)window.Content;
                    Layout(content);

                    var picker = Descendants((DependencyObject)window.FindName("TrayIconPanel")).OfType<ColorPicker>().First();
                    var popup = (System.Windows.Controls.Primitives.Popup)picker.Template.FindName(ColorPicker.PartPopup, picker);
                    var toggle = (FrameworkElement)picker.Template.FindName(ColorPicker.PartToggle, picker);

                    System.Windows.Data.BindingOperations.ClearBinding(popup, System.Windows.Controls.Primitives.Popup.IsOpenProperty);
                    picker.IsOpen = true;
                    Layout(content);

                    var panel = (FrameworkElement)popup.Child;
                    panel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    panel.Arrange(new Rect(panel.DesiredSize));
                    panel.UpdateLayout();

                    var origin = toggle.TranslatePoint(new Point(0, toggle.ActualHeight), content);
                    var width = Math.Max(content.ActualWidth, origin.X + panel.ActualWidth);
                    var height = Math.Max(content.ActualHeight, origin.Y + panel.ActualHeight);
                    var visual = new DrawingVisual();

                    using (var context = visual.RenderOpen())
                    {
                        context.DrawRectangle(new VisualBrush(content) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top }, null, new Rect(0, 0, content.ActualWidth, content.ActualHeight));
                        context.DrawRectangle(new VisualBrush(panel) { Stretch = Stretch.None }, null, new Rect(origin.X, origin.Y, panel.ActualWidth, panel.ActualHeight));
                    }

                    var bitmap = new RenderTargetBitmap((int)Math.Ceiling(width), (int)Math.Ceiling(height), 96, 96, PixelFormats.Pbgra32);
                    bitmap.Render(visual);

                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(bitmap));

                    using (var stream = File.Create(Path.GetFullPath(Path.Combine(directory, "color-picker" + suffix + ".png"))))
                        encoder.Save(stream);
                }
                finally
                {
                    viewModel.Dispose();
                    window.Close();
                }
            }
            finally
            {
                Settings.Store = previousStore;
                Settings.Load();
            }
        }

        private static System.Collections.Generic.IEnumerable<DependencyObject> Descendants(DependencyObject parent)
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);

                yield return child;

                foreach (var descendant in Descendants(child))
                    yield return descendant;
            }
        }

        private static void Layout(FrameworkElement content)
        {
            for (var i = 0; i < 40; i++)
            {
                DoEvents();
                content.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                content.Arrange(new Rect(content.DesiredSize));
                content.UpdateLayout();
            }
        }

        [TestCase(Enums.ThemeMode.Dark)]
        [TestCase(Enums.ThemeMode.Light)]
        public void RenderInAppNotification(Enums.ThemeMode theme)
        {
            var previousStore = Settings.Store;
            Settings.Store = new MemorySettingsStore();

            try
            {
                Settings.Reset();
                Settings.ThemeMode = theme;
                Settings.Save();

                PrepareApplication(theme);

                var window = new MainWindow();
                var viewModel = (MainViewModel)window.DataContext;

                try
                {
                    var showToast = typeof(MainWindow).GetMethod("ShowToast", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                    var details = string.Format(Localizer.Culture, "{1}: {2}{0}{3}: 1.4 GB", Environment.NewLine, Localizer.String.Reason, Enums.Memory.Optimization.Reason.Manual.GetString(), Localizer.String.PhysicalMemory);

                    showToast.Invoke(window, new object[] { new NotificationEventArgs(details, Localizer.String.MemoryOptimized, 5, Enums.Icon.Notification.None, null) });
                    Render(window, Path.Combine(TestContext.CurrentContext.WorkDirectory, "in-app-notification-" + theme.ToString().ToLowerInvariant() + ".png"));

                    showToast.Invoke(window, new object[] { new NotificationEventArgs(string.Format(Localizer.Culture, Localizer.String.UpdateFailed, "3.0.99").Capitalize(), null, 10, Enums.Icon.Notification.Warning, Constants.App.Repository.LatestReleaseUri) });
                    Render(window, Path.Combine(TestContext.CurrentContext.WorkDirectory, "in-app-notification-update-" + theme.ToString().ToLowerInvariant() + ".png"));

                    showToast.Invoke(window, new object[] { new NotificationEventArgs(string.Format(Localizer.Culture, Localizer.String.UpdateAvailable, "3.0.99"), null, 0, Enums.Icon.Notification.Information, null) { Accept = () => { }, AcceptText = Localizer.String.UpdateNow, Decline = () => { }, DeclineText = Localizer.String.Later } });
                    Render(window, Path.Combine(TestContext.CurrentContext.WorkDirectory, "in-app-notification-question-" + theme.ToString().ToLowerInvariant() + ".png"));
                }
                finally
                {
                    viewModel.Dispose();
                    window.Close();
                }
            }
            finally
            {
                Settings.Store = previousStore;
                Settings.Load();
            }
        }

        private static readonly string[] TabNames = ["memory", "automation", "tray", "settings", "apps"];

        private static void PrepareApplication(Enums.ThemeMode theme)
        {
            if (App.Version == null)
                typeof(App).GetProperty("Version").SetValue(null, typeof(App).Assembly.GetName().Version, null);

            if (_application == null)
            {
                DependencyInjection.Container.Register<IComputerService, ComputerService>();
                DependencyInjection.Container.Register<IHotkeyService, HotkeyService>();
                DependencyInjection.Container.Register<INotificationService>(new SilentNotificationService());

                _application = Application.Current ?? new Application();
                _application.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                _application.Resources = LoadAppResources();
            }

            ThemeManager.Apply(theme);

            // The documentation is in English, whatever the Windows display language of the machine that renders it
            Localizer.Language = new Language(new CultureInfo(Constants.Windows.Locale.Name.English));
        }

        internal static ResourceDictionary LoadAppResources(bool includeViewModelLocator = true)
        {
            var xaml = File.ReadAllText(Path.Combine(SourceDirectory, "App.xaml"));
            var resources = Regex.Match(xaml, @"<Application\.Resources>\s*(<ResourceDictionary>.*</ResourceDictionary>)\s*</Application\.Resources>", RegexOptions.Singleline).Groups[1].Value;
            var assembly = typeof(App).Assembly.GetName().Name;

            if (!includeViewModelLocator)
                resources = Regex.Replace(resources, @"\s*<local:ViewModelLocator [^>]*/>", string.Empty);

            resources = resources
                .Replace("<ResourceDictionary>", "<ResourceDictionary xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:System=\"clr-namespace:System;assembly=mscorlib\" xmlns:local=\"clr-namespace:RamSweep;assembly=" + assembly + "\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\">")
                .Replace("Source=\"Themes/", "Source=\"pack://application:,,,/" + assembly + ";component/Themes/")
                .Replace("Source=\"Resources/", "Source=\"pack://application:,,,/" + assembly + ";component/Resources/");

            var startTag = resources.IndexOf("<ResourceDictionary xmlns=", StringComparison.Ordinal);
            var firstEnd = resources.IndexOf('>', startTag) + 1;
            resources = resources.Substring(0, firstEnd) + resources.Substring(firstEnd).Replace("<ResourceDictionary xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:System=\"clr-namespace:System;assembly=mscorlib\" xmlns:local=\"clr-namespace:RamSweep;assembly=" + assembly + "\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\">", "<ResourceDictionary>");

            return (ResourceDictionary)XamlReader.Parse(resources);
        }

        /// <summary>
        /// Fills the tabs whose data is read only while the window is shown: the system status (real values) and the Apps list
        /// (sample apps, so the documentation does not show the processes of the machine that rendered it).
        /// </summary>
        private static void ShowTabData(MainViewModel viewModel, string tab)
        {
            if (tab == "settings")
            {
                viewModel.UpdateTabActivity(true);
                typeof(MainViewModel).GetMethod("RefreshSystemStatus", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(viewModel, [true]);
                viewModel.UpdateTabActivity(false);
            }
            else if (tab == "apps")
            {
                const long MB = 1024L * 1024L;
                var groups = new List<AppGroup>
                {
                    new AppGroup("chrome", "chrome", 24, 2150 * MB, true, false),
                    new AppGroup("code", "code", 11, 1320 * MB, true, false),
                    new AppGroup("explorer", "explorer", 1, 310 * MB, true, false),
                    new AppGroup("teams", "teams", 6, 640 * MB, true, false),
                    new AppGroup("spotify", "spotify", 5, 280 * MB, true, false),
                    new AppGroup("msmpeng", "MsMpEng", 1, 240 * MB, true, true),
                };
                groups.Sort((a, b) => b.Bytes.CompareTo(a.Bytes));
                viewModel.Apps.Apply(groups, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "explorer" });
            }
        }

        private static void Render(Window window, string path)
        {
            var content = (FrameworkElement)window.Content;

            for (var i = 0; i < 40; i++)
            {
                DoEvents();
                content.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                content.Arrange(new Rect(content.DesiredSize));
                content.UpdateLayout();
            }

            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(content.ActualWidth), (int)Math.Ceiling(content.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(content);

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));

            using (var stream = File.Create(Path.GetFullPath(path)))
                encoder.Save(stream);
        }

        private static void DoEvents()
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
            Thread.Sleep(50);
        }

        private sealed class SilentNotificationService : INotificationService
        {
            public event EventHandler<NotificationEventArgs> Notified
            {
                add { }
                remove { }
            }

            public void Ask(string message, string acceptText, Action accept, string declineText, Action decline)
            {
            }

            public event EventHandler OptimizeRequested
            {
                add { }
                remove { }
            }

            public void Dispose()
            {
            }

            public void Initialize()
            {
            }

            public void Loading(bool running)
            {
            }

            public void Notify(string message, string title = null, int timeout = 5, Enums.Icon.Notification icon = Enums.Icon.Notification.None, Uri link = null, bool windowOnly = false)
            {
            }

            public void RefreshTheme()
            {
            }

            public void Update(Memory memory, bool isOptimizing = false)
            {
            }
        }
    }
}

#pragma warning restore CS1591 // Missing XML comment for publicly visible type or member
