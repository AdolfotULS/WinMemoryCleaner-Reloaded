#nullable enable
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.Reflection;
using System.Windows.Forms;
using System.Windows.Threading;
using WpfApplication = System.Windows.Application;

namespace RamSweep
{
    /// <summary>
    /// Notification Service
    /// </summary>
    public class NotificationService : INotificationService
    {
        /// <summary>
        /// Occurs when the user asks to optimize from the notification area menu.
        /// </summary>
        public event EventHandler? OptimizeRequested;

        /// <summary>
        /// Occurs on the UI thread before a notification is shown, so the app window can show it too.
        /// </summary>
        public event EventHandler<NotificationEventArgs>? Notified
        {
            add
            {
                _notified += value;

                // A question asked before the app window existed: deliver it to the window now
                var question = _unclaimedQuestion;

                if (question == null || value == null)
                    return;

                _unclaimedQuestion = null;
                RunOnUiThread(() => value(this, question));
            }
            remove { _notified -= value; }
        }

        private EventHandler<NotificationEventArgs>? _notified;

        /// <summary>
        /// Keeps a question the closed app window did not get answered, so the next window asks it again.
        /// </summary>
        /// <param name="question">The question, or <c>null</c>.</param>
        internal void Requeue(NotificationEventArgs? question)
        {
            if (question != null && question.IsQuestion && _unclaimedQuestion == null)
                _unclaimedQuestion = question;
        }
        private NotificationEventArgs? _unclaimedQuestion;
        private bool _notificationOpensApp;

        #region Fields

        // Approximate taskbar colors (Windows 10/11), used to keep the transparent tray icon text readable
        private static readonly Color DarkTaskbarBackground = Color.FromArgb(0x1C, 0x1C, 0x1C);
        private static readonly Color LightTaskbarBackground = Color.FromArgb(0xEE, 0xEE, 0xEE);

        private int _currentRotationAngle;
        private Icon? _currentIcon;
        private bool _disposed;
        private readonly Icon _imageIcon;
        private readonly NotifyIcon _notifyIcon;
        private ToolStripMenuItem? _pauseMenuItem;
        private ToolStripMenuItem? _resumeMenuItem;
        private Uri? _notificationLink;
        // Guards the tray icon state. It is only taken for short, non-blocking work and is never
        // held while waiting on the UI dispatcher, so it cannot take part in a lock-ordering deadlock.
        private readonly object _disposeLock = new object();
        private DispatcherTimer? _rotationTimer;

        // Latest pending tray update. Background threads only record the newest state and queue
        // a single UI callback, so updates are coalesced instead of piling up on the dispatcher.
        private readonly object _pendingUpdateLock = new object();
        private Memory? _pendingMemory;
        private bool _pendingIsOptimizing;
        private bool _isUpdateQueued;

        private Dispatcher? _uiDispatcher;

        #endregion

        #region Properties

        /// <summary>
        /// Gets or sets the UI dispatcher. Defaults to the WPF application dispatcher; tests can set a dedicated one.
        /// </summary>
        internal Dispatcher? UiDispatcher
        {
            get
            {
                if (_uiDispatcher != null)
                    return _uiDispatcher;

                return WpfApplication.Current != null ? WpfApplication.Current.Dispatcher : null;
            }
            set
            {
                _uiDispatcher = value;
            }
        }

        #endregion

        #region Constructor

        /// <summary>
        /// Initializes a new instance of the <see cref="NotificationService" /> class.
        /// </summary>
        /// <param name="notifyIcon">Notify Icon</param>
        public NotificationService(NotifyIcon notifyIcon)
        {
            _currentRotationAngle = 0;
            _imageIcon = Icon.ExtractAssociatedIcon(Helper.GetExecutablePath());
            _notifyIcon = notifyIcon;

            _notifyIcon.BalloonTipClicked += OnBalloonTipClicked;
            _notifyIcon.BalloonTipClosed += OnBalloonTipClosed;

            Initialize();
        }

        /// <summary>
        /// Initializes the notification service
        /// </summary>
        public void Initialize()
        {
            if (_notifyIcon == null)
                return;

            // Notification Areas (Menu)
            // Initialize runs again on language change / reset: dispose the previous menu so its window handle is not leaked
            var previousContextMenuStrip = _notifyIcon.ContextMenuStrip;

            _notifyIcon.ContextMenuStrip = new TrayIconContextMenuControl();

            if (previousContextMenuStrip != null)
            {
                try
                {
                    previousContextMenuStrip.Dispose();
                }
                catch (Exception ex)
                {
                    Logger.Debug(ex);
                }
            }

            // Optimize
            _notifyIcon.ContextMenuStrip.Items.Add(Localizer.String.Optimize, null, (sender, args) =>
            {
                var optimizeRequested = OptimizeRequested;

                if (optimizeRequested != null)
                    optimizeRequested(this, EventArgs.Empty);
            });

            // Pause / resume the automatic optimization (only the one that applies is shown, see OnContextMenuOpening)
            _pauseMenuItem = (ToolStripMenuItem)_notifyIcon.ContextMenuStrip.Items.Add(Localizer.String.PauseForOneHour, null, (sender, args) => AutoOptimizationPause.Pause(AutoOptimizationPause.DefaultMinutes));
            _resumeMenuItem = (ToolStripMenuItem)_notifyIcon.ContextMenuStrip.Items.Add(Localizer.String.ResumeAutoOptimization, null, (sender, args) => AutoOptimizationPause.Resume());
            _resumeMenuItem.Visible = false;
            _notifyIcon.ContextMenuStrip.Opening += OnContextMenuOpening;

            _notifyIcon.ContextMenuStrip.Items.Add(new ToolStripSeparator());

            // Exit
            _notifyIcon.ContextMenuStrip.Items.Add(Localizer.String.Exit, null, (sender, args) =>
            {
                App.Shutdown();
            });

            Update(new Memory());

            // Queued after the first update (FIFO), so the icon is never shown before it is set
            RunOnUiThread(() =>
            {
                lock (_disposeLock)
                {
                    // Window mode: the tray process shows the icon
                    if (!_disposed && !App.IsWindowMode)
                        _notifyIcon.Visible = true;
                }
            });
        }

        #endregion

        #region IDisposable

        /// <summary>
        /// Performs application-defined tasks associated with freeing, releasing, or resetting unmanaged resources.
        /// </summary>
        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        /// <summary>
        /// Releases unmanaged and - optionally - managed resources.
        /// </summary>
        /// <param name="disposing"><c>true</c> to release both managed and unmanaged resources; <c>false</c> to release only unmanaged resources.</param>
        protected virtual void Dispose(bool disposing)
        {
            if (disposing)
            {
                DispatcherTimer? rotationTimer;
                Icon? currentIcon;

                // Mark as disposed and detach the mutable state while holding the lock. Every UI callback
                // checks _disposed under the same lock, so once this block exits no callback touches the icons.
                lock (_disposeLock)
                {
                    if (_disposed)
                        return;

                    _disposed = true;

                    rotationTimer = _rotationTimer;
                    _rotationTimer = null;

                    currentIcon = _currentIcon;
                    _currentIcon = null;
                }

                try
                {
                    // DispatcherTimer.Stop is safe to call from any thread
                    if (rotationTimer != null)
                    {
                        rotationTimer.Stop();
                        rotationTimer.Tick -= OnRotationTimerTick;
                    }
                }
                catch (Exception ex)
                {
                    Logger.Debug(ex);
                }

                try
                {
                    if (_notifyIcon != null)
                    {
                        _notifyIcon.Visible = false;
                        _notifyIcon.Icon = null;
                    }
                }
                catch (Exception ex)
                {
                    Logger.Debug(ex);
                }

                try
                {
                    if (currentIcon != null && currentIcon != _imageIcon)
                        currentIcon.Dispose();
                }
                catch (Exception ex)
                {
                    Logger.Debug(ex);
                }

                try
                {
                    if (_imageIcon != null)
                        _imageIcon.Dispose();
                }
                catch (Exception ex)
                {
                    Logger.Debug(ex);
                }

                try
                {
                    // NotifyIcon.Dispose does not dispose its ContextMenuStrip
                    if (_notifyIcon != null && _notifyIcon.ContextMenuStrip != null)
                    {
                        var contextMenuStrip = _notifyIcon.ContextMenuStrip;

                        _notifyIcon.ContextMenuStrip = null;
                        contextMenuStrip.Dispose();
                    }
                }
                catch (Exception ex)
                {
                    Logger.Debug(ex);
                }

                try
                {
                    if (_notifyIcon != null)
                        _notifyIcon.Dispose();
                }
                catch (Exception ex)
                {
                    Logger.Debug(ex);
                }
            }
        }

        #endregion

        #region Methods

        /// <summary>
        /// Cleans up the rotation timer resources and resets the rotation angle
        /// </summary>
        private void CleanupRotationTimer()
        {
            try
            {
                _currentRotationAngle = 0;

                if (_rotationTimer != null)
                {
                    _rotationTimer.Stop();
                    _rotationTimer.Tick -= OnRotationTimerTick;
                    _rotationTimer = null;
                }
            }
            catch (Exception ex)
            {
                Logger.Debug(ex);
            }
        }

        /// <summary>
        /// Creates an icon from a bitmap. The returned icon owns its own handle; the temporary HICON is always destroyed.
        /// </summary>
        /// <param name="image">The image</param>
        /// <returns>A new icon the caller must dispose</returns>
        private static Icon CreateIcon(Bitmap image)
        {
            var handle = image.GetHicon();

            try
            {
                using var icon = Icon.FromHandle(handle);
                // Clone copies the HICON, so the clone stays valid after the temporary handle is destroyed
                return (Icon)icon.Clone();
            }
            finally
            {
                NativeMethods.DestroyIcon(handle);
            }
        }

        /// <summary>
        /// Gets the background brush color based on memory usage and optimization state
        /// </summary>
        /// <param name="memory">The memory information</param>
        /// <param name="isOptimizing">if set to <c>true</c> the system is optimizing</param>
        /// <returns>A solid brush with the appropriate background color</returns>
        private Brush GetBackgroundBrush(Memory memory, bool isOptimizing)
        {
            try
            {
                if (Settings.TrayIconUseTransparentBackground)
                    return new SolidBrush(Color.Transparent);

                if (isOptimizing)
                {
                    var solidBrush = (SolidBrush)Settings.TrayIconOptimizingColor;
                    return new SolidBrush(solidBrush.Color);
                }

                if (memory.Physical.Used.Percentage >= Settings.TrayIconDangerLevel)
                {
                    var solidBrush = (SolidBrush)Settings.TrayIconDangerColor;
                    return new SolidBrush(solidBrush.Color);
                }

                if (memory.Physical.Used.Percentage >= Settings.TrayIconWarningLevel)
                {
                    var solidBrush = (SolidBrush)Settings.TrayIconWarningColor;
                    return new SolidBrush(solidBrush.Color);
                }

                var backgroundBrush = (SolidBrush)Settings.TrayIconBackgroundColor;
                return new SolidBrush(backgroundBrush.Color);
            }
            catch (Exception)
            {
                return new SolidBrush(Color.Black);
            }
        }

        /// <summary>
        /// Gets the appropriate tray icon based on settings and current state
        /// </summary>
        /// <param name="memory">The memory information</param>
        /// <param name="isOptimizing">if set to <c>true</c> the system is optimizing</param>
        /// <returns>The tray icon to display</returns>
        private Icon GetIcon(Memory memory, bool isOptimizing)
        {
            try
            {
                return Settings.TrayIconShowMemoryUsage ? GetMemoryUsageIcon(memory, isOptimizing) : GetImageIcon(isOptimizing);
            }
            catch
            {
                return _imageIcon;
            }
        }

        /// <summary>
        /// Gets the static application icon with optional rotation animation during optimization
        /// </summary>
        /// <param name="isOptimizing">if set to <c>true</c> the system is optimizing</param>
        /// <returns>The application icon, optionally rotated</returns>
        private Icon GetImageIcon(bool isOptimizing)
        {
            try
            {
                if (isOptimizing)
                {
                    StartRotationAnimation();

                    if (_currentRotationAngle > 0)
                        return GetRotatedIcon(_imageIcon, _currentRotationAngle);
                }
                else
                {
                    StopRotationAnimation();
                }

                return _imageIcon;
            }
            catch
            {
                return _imageIcon;
            }
        }

        /// <summary>
        /// Gets a custom icon displaying the current memory usage percentage
        /// </summary>
        /// <param name="memory">The memory information</param>
        /// <param name="isOptimizing">if set to <c>true</c> the system is optimizing</param>
        /// <returns>An icon with rendered memory percentage text</returns>
        private Icon GetMemoryUsageIcon(Memory memory, bool isOptimizing)
        {
            try
            {
                // Sized to the system small icon (16 px at 100% DPI, 20/24/32 px at 125/150/200%) so it stays crisp when scaled
                var iconSize = SystemInformation.SmallIconSize;

                if (iconSize.Width < 16 || iconSize.Height < 16)
                    iconSize = new Size(16, 16);

                // Every coordinate below was designed for a 16x16 icon
                var scale = iconSize.Height / 16F;

                using var image = new Bitmap(iconSize.Width, iconSize.Height);
                using var graphics = Graphics.FromImage(image);
                using var font = new Font("Consolas", 14F * scale, FontStyle.Regular, GraphicsUnit.Pixel);
                using var format = new StringFormat();
                using var backgroundBrush = GetBackgroundBrush(memory, isOptimizing);
                using var textBrush = GetTextBrush(memory, isOptimizing);
                // Configure format
                format.Alignment = StringAlignment.Center;
                format.LineAlignment = StringAlignment.Center;

                // Configure graphics quality
                graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                graphics.TextRenderingHint = scale > 1 ? TextRenderingHint.AntiAliasGridFit : TextRenderingHint.SingleBitPerPixelGridFit;

                // Draw background
                if (!Settings.TrayIconUseTransparentBackground)
                {
                    using (var path = new GraphicsPath())
                    {
                        var diameter = 10F * scale;
                        var offset = 5F * scale;

                        path.AddArc(0, 0, diameter, diameter, 180, 90);
                        path.AddArc(offset, 0, diameter, diameter, 270, 90);
                        path.AddArc(offset, offset, diameter, diameter, 0, 90);
                        path.AddArc(0, offset, diameter, diameter, 90, 90);
                        path.CloseFigure();

                        graphics.FillPath(backgroundBrush, path);
                    }
                }

                // Draw text
                graphics.DrawString(string.Format(CultureInfo.InvariantCulture, "{0:00}", memory.Physical.Used.Percentage == 100 ? 99 : memory.Physical.Used.Percentage), font, textBrush, 8F * scale, 9F * scale, format);

                return CreateIcon(image);
            }
            catch
            {
                return _imageIcon;
            }
        }

        /// <summary>
        /// Gets a rotated version of the specified icon
        /// </summary>
        /// <param name="icon">The icon to rotate</param>
        /// <param name="angle">The rotation angle in degrees</param>
        /// <returns>A new icon rotated by the specified angle</returns>
        private Icon GetRotatedIcon(Icon icon, float angle)
        {
            if (angle == 0)
                return icon;

            try
            {
                using var image = icon.ToBitmap();
                using var rotatedImage = new Bitmap(image.Width, image.Height);
                using var graphics = Graphics.FromImage(rotatedImage);
                // Configure graphics quality
                graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
                graphics.SmoothingMode = SmoothingMode.HighQuality;

                // Rotate around center point
                var centerX = image.Width / 2f;
                var centerY = image.Height / 2f;

                graphics.TranslateTransform(centerX, centerY);
                graphics.RotateTransform(angle);
                graphics.TranslateTransform(-centerX, -centerY);

                graphics.DrawImage(image, new Point(0, 0));

                return CreateIcon(rotatedImage);
            }
            catch
            {
                return icon;
            }
        }

        /// <summary>
        /// Gets the tray icon tooltip text based on memory usage and optimization state
        /// </summary>
        /// <param name="memory">The memory information</param>
        /// <param name="isOptimizing">if set to <c>true</c> the system is optimizing</param>
        /// <returns>The formatted tooltip text</returns>
        private string GetText(Memory memory, bool isOptimizing)
        {
            try
            {
                string text;

                if (isOptimizing)
                    text = Localizer.String.Optimizing.ToUpper(Localizer.Culture);
                else
                {
                    text = Settings.ShowVirtualMemory
                        ? string.Format(Localizer.Culture, "{0}: {1}%{2}{3}: {4}%", Localizer.String.PhysicalMemory, memory.Physical.Used.Percentage, Environment.NewLine, Localizer.String.VirtualMemory, memory.Virtual.Used.Percentage)
                        : string.Format(Localizer.Culture, "{0}: {1}%", Localizer.String.PhysicalMemory, memory.Physical.Used.Percentage);
                }
                
                // Paused: say until when (the tooltip is limited to 63 characters, so the memory line comes first)
                var pausedUntil = AutoOptimizationPause.GetPausedUntilUtc();

                if (!isOptimizing && pausedUntil.HasValue)
                    text = text.Split('\n')[0].TrimEnd('\r') + Environment.NewLine + GetPausedText(pausedUntil.Value);

                // Truncate to 63 characters
                if (text.Length > 63)
                    text = text.Substring(0, 63);

                return text;
            }
            catch
            {
                return Constants.App.Title;
            }
        }

        /// <summary>
        /// Gets the text brush color based on memory usage and optimization state
        /// </summary>
        /// <param name="memory">The memory information</param>
        /// <param name="isOptimizing">if set to <c>true</c> the system is optimizing</param>
        /// <returns>A solid brush with the appropriate text color</returns>
        private Brush GetTextBrush(Memory memory, bool isOptimizing)
        {
            try
            {
                if (!Settings.TrayIconUseTransparentBackground)
                {
                    var solidBrush = (SolidBrush)Settings.TrayIconTextColor;
                    return new SolidBrush(solidBrush.Color);
                }

                // Transparent background: the text is drawn on the taskbar, which has its own light/dark theme
                var taskbarBackground = ThemeManager.GetTaskbarTheme() == Enums.Theme.Light ? LightTaskbarBackground : DarkTaskbarBackground;
                SolidBrush stateBrush;

                if (isOptimizing)
                    stateBrush = (SolidBrush)Settings.TrayIconOptimizingColor;
                else if (memory.Physical.Used.Percentage >= Settings.TrayIconDangerLevel)
                    stateBrush = (SolidBrush)Settings.TrayIconDangerColor;
                else if (memory.Physical.Used.Percentage >= Settings.TrayIconWarningLevel)
                    stateBrush = (SolidBrush)Settings.TrayIconWarningColor;
                else
                    stateBrush = (SolidBrush)Settings.TrayIconTextColor;

                return new SolidBrush(GetReadableColor(stateBrush.Color, taskbarBackground));
            }
            catch (Exception)
            {
                return new SolidBrush(Color.White);
            }
        }

        /// <summary>
        /// Gets the color, darkened or lightened just enough (keeping its hue) to reach a 4.5:1 contrast ratio against the background
        /// </summary>
        /// <param name="color">The color</param>
        /// <param name="background">The background color</param>
        /// <returns>The readable color</returns>
        private static Color GetReadableColor(Color color, Color background)
        {
            const double minimumContrastRatio = 4.5;

            var target = GetRelativeLuminance(background) > 0.5 ? Color.Black : Color.White;

            for (var step = 0; step <= 20; step++)
            {
                var amount = step / 20d;
                var mixed = Color.FromArgb(
                    color.A,
                    (int)Math.Round(color.R + ((target.R - color.R) * amount)),
                    (int)Math.Round(color.G + ((target.G - color.G) * amount)),
                    (int)Math.Round(color.B + ((target.B - color.B) * amount)));

                if (GetContrastRatio(mixed, background) >= minimumContrastRatio)
                    return mixed;
            }

            return target;
        }

        /// <summary>
        /// Gets the WCAG contrast ratio between two colors
        /// </summary>
        private static double GetContrastRatio(Color first, Color second)
        {
            var firstLuminance = GetRelativeLuminance(first);
            var secondLuminance = GetRelativeLuminance(second);

            return (Math.Max(firstLuminance, secondLuminance) + 0.05) / (Math.Min(firstLuminance, secondLuminance) + 0.05);
        }

        /// <summary>
        /// Gets the WCAG relative luminance of a color
        /// </summary>
        private static double GetRelativeLuminance(Color color)
        {
            Func<int, double> linearize = channel =>
            {
                var value = channel / 255d;
                return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
            };

            return (0.2126 * linearize(color.R)) + (0.7152 * linearize(color.G)) + (0.0722 * linearize(color.B));
        }

        /// <summary>
        /// Enables/disables the context menu while the app is busy.
        /// No wait cursor: the Windows one ignores the app theme, and the Optimize button already shows the progress.
        /// </summary>
        /// <param name="running">if set to <c>true</c> disables the menu</param>
        public void Loading(bool running)
        {
            if (UiDispatcher == null)
                return;

            // Asynchronous on purpose: callers may hold their own locks (e.g. while setting IsBusy),
            // and a blocking Dispatcher.Invoke from there can deadlock with the UI thread.
            RunOnUiThread(() =>
            {
                lock (_disposeLock)
                {
                    if (!_disposed && _notifyIcon != null && _notifyIcon.ContextMenuStrip != null)
                        _notifyIcon.ContextMenuStrip.Enabled = !running;
                }
            });
        }

        /// <summary>
        /// Displays a balloon tip notification from the system tray
        /// /// </summary>
        /// <param name="message">The notification message text</param>
        /// <param name="title">The notification title</param>
        /// <param name="timeout">The time period in seconds to display the notification</param>
        /// <param name="icon">The notification icon type</param>
        /// <param name="link">The page opened when the notification is clicked</param>
        /// <param name="windowOnly">Shown only in the app window, if it is open (never as a Windows notification)</param>
        public void Notify(string message, string? title = null, int timeout = 5, Enums.Icon.Notification icon = Enums.Icon.Notification.None, Uri? link = null, bool windowOnly = false)
        {
            if (_notifyIcon == null)
                return;

            Show(new NotificationEventArgs(message, title, timeout, icon, link) { WindowOnly = windowOnly });
        }

        /// <summary>
        /// Asks the user a question in the app window (two buttons). The Windows notification only says it and opens the window when clicked.
        /// A question asked before the window exists waits for it.
        /// </summary>
        public void Ask(string message, string acceptText, Action accept, string declineText, Action decline)
        {
            if (_notifyIcon == null)
                return;

            Show(new NotificationEventArgs(message, null, 0, Enums.Icon.Notification.Information, null)
            {
                Accept = accept,
                AcceptText = acceptText,
                Decline = decline,
                DeclineText = declineText
            });
        }

        /// <summary>
        /// Shows a notification in the app window and, unless the user is looking at it, in Windows.
        /// </summary>
        private void Show(NotificationEventArgs args)
        {
            var icon = args.Icon;

            RunOnUiThread(() =>
            {
                // The app window shows it too: Windows notifications may be turned off
                var notified = _notified;

                if (notified == null && args.IsQuestion)
                    _unclaimedQuestion = args;

                if (notified != null)
                {
                    try
                    {
                        notified(this, args);
                    }
                    catch (Exception ex)
                    {
                        Logger.Error(ex);
                    }
                }

                // Already shown in the window the user is looking at, or only meant for it.
                // Window mode: the toast needs an icon of its own, which would be a second one next to the tray's
                if (args.Handled || args.WindowOnly || App.IsWindowMode)
                    return;

                // Respect Focus Assist / full screen apps / presentations / away: only warnings and errors get through (and not when away)
                if (!QuietNotifications.ShouldShow(QuietNotifications.GetState(), icon == Enums.Icon.Notification.Warning || icon == Enums.Icon.Notification.Error))
                    return;

                lock (_disposeLock)
                {
                    if (_disposed)
                        return;

                    // Toggling Visible off/on deletes and re-adds the tray icon (flicker) and dismisses the previous toast,
                    // so the icon is only made visible when it is not already
                    if (!_notifyIcon.Visible)
                        _notifyIcon.Visible = true;

                    // A question is answered in the app window, so clicking it opens the window
                    _notificationLink = args.Link;
                    _notificationOpensApp = args.IsQuestion;
                    _notifyIcon.ShowBalloonTip((args.IsQuestion ? 10 : args.Timeout) * 1000, args.Title, args.Message, (ToolTipIcon)icon);
                }
            });
        }

        /// <summary>
        /// Shows "Pause" or "Resume" in the menu, whichever applies (the pause may have changed since the menu was built)
        /// </summary>
        private void OnContextMenuOpening(object? sender, System.ComponentModel.CancelEventArgs e)
        {
            try
            {
                var pausedUntil = AutoOptimizationPause.GetPausedUntilUtc();

                if (_pauseMenuItem != null)
                    _pauseMenuItem.Visible = !pausedUntil.HasValue;

                if (_resumeMenuItem != null)
                {
                    _resumeMenuItem.Visible = pausedUntil.HasValue;

                    if (pausedUntil.HasValue)
                        _resumeMenuItem.ToolTipText = GetPausedText(pausedUntil.Value);
                }
            }
            catch (Exception ex)
            {
                Logger.Debug(ex);
            }
        }

        private static string GetPausedText(DateTime pausedUntilUtc)
        {
            return string.Format(Localizer.Culture, Localizer.String.AutoOptimizationPausedUntil, AutoOptimizationPause.FormatUntil(pausedUntilUtc.ToLocalTime(), DateTime.Now, Localizer.Culture));
        }

        /// <summary>
        /// Opens the link of the clicked notification, if it has one
        /// </summary>
        private void OnBalloonTipClicked(object sender, EventArgs e)
        {
            var link = _notificationLink;
            var opensApp = _notificationOpensApp;

            _notificationLink = null;
            _notificationOpensApp = false;

            try
            {
                if (link != null)
                    App.Navigate(link);
                else if (opensApp)
                    App.ShowMainWindowFromNotification();
            }
            catch (Exception ex)
            {
                Logger.Error(ex);
            }
        }

        /// <summary>
        /// A closed notification no longer has a link to open
        /// </summary>
        private void OnBalloonTipClosed(object sender, EventArgs e)
        {
            _notificationLink = null;
            _notificationOpensApp = false;
        }

        /// <summary>
        /// Handles the rotation timer tick event to animate the icon rotation
        /// </summary>
        /// <param name="sender">The event sender</param>
        /// <param name="e">The event arguments</param>
        private void OnRotationTimerTick(object sender, EventArgs e)
        {
            lock (_disposeLock)
            {
                if (_disposed)
                    return;

                try
                {
                    _currentRotationAngle = (_currentRotationAngle + 90) % 360;

                    var newIcon = GetRotatedIcon(_imageIcon, _currentRotationAngle);
                    var oldIcon = _currentIcon;

                    _notifyIcon.Icon = newIcon;
                    _currentIcon = newIcon;

                    if (oldIcon != null && oldIcon != _imageIcon && oldIcon != newIcon)
                    {
                        try
                        {
                            oldIcon.Dispose();
                        }
                        catch
                        {
                            // ignored
                        }
                    }
                }
                catch (ObjectDisposedException)
                {
                    // Already disposed, ignore
                }
                catch (Exception ex)
                {
                    Logger.Debug(ex);
                }
            }
        }

        /// <summary>
        /// Re-applies the current theme colors to the tray icon context menu. Safe to call from any thread.
        /// </summary>
        public void RefreshTheme()
        {
            if (_notifyIcon == null)
                return;

            RunOnUiThread(() =>
            {
                lock (_disposeLock)
                {
                    if (_disposed)
                        return;

                    if (_notifyIcon.ContextMenuStrip is TrayIconContextMenuControl contextMenu)
                        contextMenu.ApplyTheme();
                }
            });
        }

        /// <summary>
        /// Starts the icon rotation animation for the optimization state
        /// </summary>
        /// <remarks>Runs on the UI thread with <see cref="_disposeLock"/> held (see <see cref="ApplyPendingUpdate"/>).</remarks>
        private void StartRotationAnimation()
        {
            if (_rotationTimer != null)
                return;

            // The timer needs a dispatcher; without one (e.g. unit tests) the icon simply does not rotate
            var dispatcher = UiDispatcher;

            if (dispatcher == null)
                return;

            try
            {
                _currentRotationAngle = 0;

                _rotationTimer = new DispatcherTimer(DispatcherPriority.Normal, dispatcher) { Interval = TimeSpan.FromMilliseconds(200) };
                _rotationTimer.Tick += OnRotationTimerTick;
                _rotationTimer.Start();
            }
            catch (Exception ex)
            {
                Logger.Debug(ex);
            }
        }

        /// <summary>
        /// Stops the icon rotation animation
        /// </summary>
        /// <remarks>Runs on the UI thread with <see cref="_disposeLock"/> held (see <see cref="ApplyPendingUpdate"/>).</remarks>
        private void StopRotationAnimation()
        {
            CleanupRotationTimer();
        }

        /// <summary>
        /// Runs an action on the UI thread without blocking the caller.
        /// Runs it inline when already on the UI thread or when there is no WPF dispatcher (e.g. unit tests).
        /// Drops it when the dispatcher is shutting down.
        /// </summary>
        /// <param name="action">The action</param>
        /// <returns><c>true</c> if the action ran or was queued; <c>false</c> if it was dropped.</returns>
        private bool RunOnUiThread(Action action)
        {
            var dispatcher = UiDispatcher;

            if (dispatcher == null || dispatcher.CheckAccess())
            {
                RunSafely(action);
                return true;
            }

            if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
                return false;

            try
            {
                dispatcher.BeginInvoke(DispatcherPriority.Normal, (Action)(() => RunSafely(action)));
                return true;
            }
            catch (Exception ex)
            {
                Logger.Debug(ex);
                return false;
            }
        }

        /// <summary>
        /// Runs an action and logs any exception, so UI callbacks never crash the dispatcher.
        /// </summary>
        /// <param name="action">The action</param>
        private static void RunSafely(Action action)
        {
            try
            {
                action();
            }
            catch (ObjectDisposedException)
            {
                // Already disposed, ignore
            }
            catch (Exception ex)
            {
                Logger.Debug(ex);
            }
        }

        /// <summary>
        /// Updates the tray icon and tooltip text based on current memory usage and optimization state
        /// </summary>
        /// <param name="memory">The memory information</param>
        /// <param name="isOptimizing">if set to <c>true</c> the system is optimizing</param>
        /// <exception cref="ArgumentNullException">memory</exception>
        public void Update(Memory memory, bool isOptimizing = false)
        {
            if (memory == null)
                throw new ArgumentNullException("memory");

            // Record the newest state; queue a UI callback only if none is pending
            lock (_pendingUpdateLock)
            {
                _pendingMemory = memory;
                _pendingIsOptimizing = isOptimizing;

                if (_isUpdateQueued)
                    return;

                _isUpdateQueued = true;
            }

            // If the callback could not be queued, clear the flag so later updates are not blocked forever
            if (!RunOnUiThread(ApplyPendingUpdate))
            {
                lock (_pendingUpdateLock)
                {
                    _isUpdateQueued = false;
                }
            }
        }

        /// <summary>
        /// Applies the newest pending tray update. Runs on the UI thread.
        /// </summary>
        private void ApplyPendingUpdate()
        {
            Memory? memory;
            bool isOptimizing;

            lock (_pendingUpdateLock)
            {
                memory = _pendingMemory;
                isOptimizing = _pendingIsOptimizing;

                _pendingMemory = null;
                _isUpdateQueued = false;
            }

            if (memory == null)
                return;

            lock (_disposeLock)
            {
                if (_disposed || _notifyIcon == null)
                    return;

                try
                {
                    _notifyIcon.Text = GetText(memory, isOptimizing);

                    var newIcon = GetIcon(memory, isOptimizing);
                    var oldIcon = _currentIcon;

                    _notifyIcon.Icon = newIcon;
                    _currentIcon = newIcon;

                    if (oldIcon != null && oldIcon != _imageIcon && oldIcon != newIcon)
                    {
                        try
                        {
                            oldIcon.Dispose();
                        }
                        catch
                        {
                            // ignored
                        }
                    }
                }
                catch (ObjectDisposedException)
                {
                    // Already disposed, ignore
                }
                catch (Exception ex)
                {
                    Logger.Debug(ex);
                }
            }
        }

        #endregion
    }
}