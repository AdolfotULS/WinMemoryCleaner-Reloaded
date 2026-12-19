using System;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Automation.Peers;
using System.Windows.Input;
using System.Windows.Threading;

namespace RamSweep
{
    /// <summary>
    /// Main Window
    /// </summary>
    /// <seealso cref="Window" />
    /// <seealso cref="System.Windows.Markup.IComponentConnector" />
    public partial class MainWindow : View
    {
        private INotificationService _notificationService;
        private NotificationEventArgs _pendingToast;
        private NotificationEventArgs _toast;

        /// <summary>
        /// Gets a value indicating whether the hidden window can be closed to free its memory: not while it owns a dialog
        /// or holds a question the user has not answered (closing it would lose the question).
        /// </summary>
internal bool CanBeReleased => OwnedWindows.Count == 0;

        /// <summary>
        /// Gets the question the user has not answered yet (on screen or waiting for the window), if any.
        /// </summary>
        /// <param name="toast">The in-app notification on screen, if any.</param>
        /// <param name="pendingToast">The in-app notification waiting for the window to be shown, if any.</param>
        /// <returns>The question, or <c>null</c>.</returns>
        internal static NotificationEventArgs GetUnansweredQuestion(NotificationEventArgs toast, NotificationEventArgs pendingToast)
        {
            if (pendingToast != null && pendingToast.IsQuestion)
                return pendingToast;

            return toast != null && toast.IsQuestion ? toast : null;
        }
        private readonly DispatcherTimer _toastTimer = new DispatcherTimer();
        private Uri _toastLink;
        private readonly MainViewModel _viewModel;

        /// <summary>
        /// Initializes a new instance of the <see cref="MainWindow" /> class.
        /// </summary>
        public MainWindow()
        {
            // Check if application is shutting down
            if (Application.Current != null && Application.Current.Dispatcher != null && Application.Current.Dispatcher.HasShutdownStarted)
                return;

            InitializeComponent();

            RestorePosition();

            // Set initial focus once on load
            Loaded += (s, e) =>
            {
                SetFocusTo(Optimize);
                UpdateTabActivity();
            };

            IsVisibleChanged += OnWindowVisibleChanged;
            StateChanged += (s, e) =>
            {
                ShowPendingToast();
                UpdateTabActivity();
            };
            ContentRendered += (s, e) => LimitContentHeight();
            LocationChanged += (s, e) => LimitContentHeight();
            SizeChanged += (s, e) => LimitContentHeight();

            _viewModel = DataContext as MainViewModel;

            if (_viewModel != null)
            {
                _viewModel.OnAddProcessToExclusionListCommandCompleted += OnAddProcessToExclusionListCommandCompleted;
                _viewModel.OnLanguageChangeCompleted += Refresh;
                _viewModel.OnNavigateUriCommandCompleted += OnNavigateUriCommandCompleted;
                _viewModel.OnOptimizeCommandCompleted += OnOptimizeCommandCompleted;
                _viewModel.OnRemoveProcessFromExclusionListCommandCompleted += OnRemoveProcessFromExclusionListCommandCompleted;

                // The view model outlives this window (it is replaced when it breaks), so stop listening once closed
                Closed += (s, e) => DetachViewModel();
            }

            // In-app notifications
            _toastTimer.Tick += (s, e) => HideToast();

            try
            {
                _notificationService = DependencyInjection.Container.Resolve<INotificationService>();
                _notificationService.Notified += OnNotified;

                Closed += (s, e) =>
                {
                    _notificationService.Notified -= OnNotified;
                    _toastTimer.Stop();

                    // Closed while hidden to free memory: the next window asks it again
                    if (_notificationService is NotificationService service)
                        service.Requeue(GetUnansweredQuestion(_toast, _pendingToast));
                };
            }
            catch (InvalidOperationException)
            {
                // No notification service (design time): no in-app notifications
            }

            // Slider
            var sliderPreviewMouseLeftButtonDownEvent = new MouseButtonEventHandler((sender, e) =>
                {
                    var slider = (Slider)sender;
                    var track = slider.Template.FindName("PART_Track", slider) as Track;

                    if (!slider.IsMoveToPointEnabled || track == null || track.Thumb == null || track.Thumb.IsMouseOver)
                        return;

                    track.Thumb.UpdateLayout();
                    track.Thumb.RaiseEvent(new MouseButtonEventArgs(e.MouseDevice, e.Timestamp, MouseButton.Left)
                    {
                        RoutedEvent = MouseLeftButtonDownEvent,
                        Source = track.Thumb
                    });
                });

            AutoOptimizationIdleMinutesSlider.AddHandler(PreviewMouseLeftButtonDownEvent, sliderPreviewMouseLeftButtonDownEvent, true);
            AutoOptimizationIntervalSlider.AddHandler(PreviewMouseLeftButtonDownEvent, sliderPreviewMouseLeftButtonDownEvent, true);
            AutoOptimizationMemoryUsageSlider.AddHandler(PreviewMouseLeftButtonDownEvent, sliderPreviewMouseLeftButtonDownEvent, true);
            AwayMaintenanceMinutesSlider.AddHandler(PreviewMouseLeftButtonDownEvent, sliderPreviewMouseLeftButtonDownEvent, true);
            FontSizeSlider.AddHandler(PreviewMouseLeftButtonDownEvent, sliderPreviewMouseLeftButtonDownEvent, true);
            StandbyListThresholdSlider.AddHandler(PreviewMouseLeftButtonDownEvent, sliderPreviewMouseLeftButtonDownEvent, true);
        }

        /// <summary>
        /// Closes the window to the notification area.
        /// </summary>
        private void CloseToTheNotificationArea()
        {
            if (Visibility == Visibility.Visible)
            {
                Hide();
                ShowInTaskbar = false;
            }
        }

        /// <summary>
        /// Keeps the window inside the work area of its monitor: the tab content gets at most the height left by the title bar, tabs, presets and footer, and scrolls beyond it (large font sizes).
        /// </summary>
        private void LimitContentHeight()
        {
            if (!ContentScrollViewer.IsVisible)
                return;

            var workAreaHeight = SystemParameters.WorkArea.Height;
            var source = PresentationSource.FromVisual(this);
            var handle = new System.Windows.Interop.WindowInteropHelper(this).Handle;

            if (handle != IntPtr.Zero && source?.CompositionTarget != null)
                workAreaHeight = System.Windows.Forms.Screen.FromHandle(handle).WorkingArea.Height * source.CompositionTarget.TransformFromDevice.M22;

            var available = workAreaHeight - (ActualHeight - ContentScrollViewer.ActualHeight);

            if (available > 0 && !ContentScrollViewer.MaxHeight.Equals(available))
                ContentScrollViewer.MaxHeight = available;
        }

        /// <summary>
        /// Called when another tab is selected: plays the enter animation on its panel.
        /// </summary>
        /// <param name="sender">The sender.</param>
        /// <param name="e">The <see cref="SelectionChangedEventArgs"/> instance containing the event data.</param>
        private void OnTabsSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!ReferenceEquals(e.OriginalSource, Tabs) || !IsLoaded)
                return;

            UIElement[] panels = [MemoryPanel, AutomationPanel, TrayIconPanel, SettingsPanel, AppsPanel];
            var index = Tabs.SelectedIndex;

            if (index >= 0 && index < panels.Length)
                Motion.PlayTabEnter(panels[index], Motion.TabEnter);
        }

        /// <summary>
        /// Tells the view model whether the window is on screen, so the Apps tab and the system status only refresh while they are seen.
        /// </summary>
        private void UpdateTabActivity()
        {
            if (_viewModel != null)
                _viewModel.UpdateTabActivity(IsLoaded && IsVisible && WindowState != WindowState.Minimized);
        }

        /// <summary>
        /// Exports the diagnostics to a text file the user picks.
        /// </summary>
        private async void OnExportDiagnosticsClick(object sender, RoutedEventArgs e)
        {
            if (_viewModel == null)
                return;

            var button = sender as System.Windows.Controls.Button;

            if (button != null)
                button.IsEnabled = false;

            try
            {
                // Reads the system (processes, services, dry run): off the UI thread
                var report = await System.Threading.Tasks.Task.Run(() => _viewModel.BuildDiagnostics());

                var dialog = new Microsoft.Win32.SaveFileDialog
                {
                    DefaultExt = ".txt",
                    FileName = DiagnosticsReport.GetDefaultFileName(DateTime.Now),
                    Filter = "*.txt|*.txt",
                    InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                    OverwritePrompt = true
                };

                if (dialog.ShowDialog(this) != true)
                    return;

                System.IO.File.WriteAllText(dialog.FileName, report, new System.Text.UTF8Encoding(true));

                if (_notificationService != null)
                    _notificationService.Notify(string.Format(Localizer.Culture, Localizer.String.DiagnosticsSaved, dialog.FileName), Localizer.String.ExportDiagnostics, windowOnly: true);
            }
            catch (Exception exception)
            {
                Logger.Debug(exception);

                if (_notificationService != null)
                    _notificationService.Notify(string.Format(Localizer.Culture, Localizer.String.DiagnosticsFailed, exception.GetMessage()), Localizer.String.ExportDiagnostics, windowOnly: true);
            }
            finally
            {
                if (button != null)
                    button.IsEnabled = true;
            }
        }

        /// <summary>
        /// Stops listening to the view model events.
        /// </summary>
        private void DetachViewModel()
        {
            _viewModel.UpdateTabActivity(false);
            _viewModel.OnAddProcessToExclusionListCommandCompleted -= OnAddProcessToExclusionListCommandCompleted;
            _viewModel.OnLanguageChangeCompleted -= Refresh;
            _viewModel.OnNavigateUriCommandCompleted -= OnNavigateUriCommandCompleted;
            _viewModel.OnOptimizeCommandCompleted -= OnOptimizeCommandCompleted;
            _viewModel.OnRemoveProcessFromExclusionListCommandCompleted -= OnRemoveProcessFromExclusionListCommandCompleted;
        }

        /// <summary>
        /// Called when the add process to exclusion list command is completed.
        /// </summary>
        private void OnAddProcessToExclusionListCommandCompleted()
        {
            ProcessExclusionScrollViewer.ScrollToEnd();
        }

        /// <summary>
        /// Called when the remove process from exclusion list command is completed.
        /// </summary>
        private void OnRemoveProcessFromExclusionListCommandCompleted()
        {
            SetFocusTo(ProcessExclusionList);
        }

        /// <summary>
        /// Called when the close button is clicked.
        /// </summary>
        /// <param name="sender">The sender.</param>
        /// <param name="e">The <see cref="RoutedEventArgs"/> instance containing the event data.</param>
        private void OnCloseButtonClick(object sender, RoutedEventArgs e)
        {
            // Window mode: the tray stays, so closing ends this process and gives all its memory back
            if (Settings.CloseToTheNotificationArea && !App.IsWindowMode)
            {
                SetFocusTo(Optimize);

                CloseToTheNotificationArea();

                App.ReleaseMemory();
            }
            else
                Exit();
        }

        /// <summary>
        /// Ends RamSweep. In window mode the tray ends too, unless the window closes to the notification area.
        /// </summary>
        private static void Exit()
        {
            if (App.IsWindowMode && !Settings.CloseToTheNotificationArea)
                EngineClient.ExitTray();

            App.Shutdown();
        }

        /// <summary>
        /// Called when the browse button of the process exclusion list is clicked: adds the .exe file the user selects.
        /// </summary>
        /// <param name="sender">The sender.</param>
        /// <param name="e">The <see cref="RoutedEventArgs"/> instance containing the event data.</param>
        private void OnBrowseProcessClick(object sender, RoutedEventArgs e)
        {
            var file = BrowseExecutable();

            if (file != null)
                _viewModel.AddProcessToExclusionListCommand.Execute(file);
        }

        /// <summary>
        /// Called when the browse button of the list of processes that start an optimization is clicked: adds the .exe file the user selects.
        /// </summary>
        /// <param name="sender">The sender.</param>
        /// <param name="e">The <see cref="RoutedEventArgs"/> instance containing the event data.</param>
        private void OnBrowseProcessStartClick(object sender, RoutedEventArgs e)
        {
            var file = BrowseExecutable();

            if (file != null)
                _viewModel.AddProcessToStartListCommand.Execute(file);
        }

        /// <summary>
        /// Asks the user for an .exe file.
        /// </summary>
        /// <returns>The file name with its extension; <c>null</c> if the user cancelled or there is no view model.</returns>
        private string BrowseExecutable()
        {
            if (_viewModel == null)
                return null;

            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                CheckFileExists = true,
                Filter = "*.exe|*.exe",
                Multiselect = false
            };

            return dialog.ShowDialog(this) == true ? System.IO.Path.GetFileName(dialog.FileName) : null;
        }

        /// <summary>
        /// Checks that a saved window position is still on a monitor, so the window is never restored off screen (for example after a monitor is unplugged).
        /// </summary>
        /// <param name="left">The saved left position.</param>
        /// <param name="top">The saved top position.</param>
        /// <param name="screen">The virtual screen (all monitors).</param>
        /// <returns><c>true</c> if the window title bar would be on screen; otherwise, <c>false</c>.</returns>
        internal static bool IsPositionOnScreen(double left, double top, Rect screen)
        {
            if (double.IsNaN(left) || double.IsNaN(top) || double.IsInfinity(left) || double.IsInfinity(top))
                return false;

            return screen.Contains(new Point(left + 40, top + 15));
        }

        /// <summary>
        /// Opens the window where it was last hidden or closed, or centered when that position is not on a monitor.
        /// </summary>
        private void RestorePosition()
        {
            var screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);

            if (!IsPositionOnScreen(Settings.WindowLeft, Settings.WindowTop, screen))
                return;

            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = Settings.WindowLeft;
            Top = Settings.WindowTop;
        }

        /// <summary>
        /// Saves the window position, unless the window is minimized or was never placed.
        /// </summary>
        private void SavePosition()
        {
            try
            {
                if (WindowState != WindowState.Normal || double.IsNaN(Left) || double.IsNaN(Top))
                    return;

                if (Settings.WindowLeft.Equals(Left) && Settings.WindowTop.Equals(Top))
                    return;

                Settings.WindowLeft = Left;
                Settings.WindowTop = Top;
                Settings.Save();
            }
            catch (Exception e)
            {
                Logger.Error(e);
            }
        }

        /// <summary>
        /// Called when a combo box is right-clicked.
        /// </summary>
        /// <param name="sender">The sender.</param>
        /// <param name="e">The <see cref="MouseButtonEventArgs"/> instance containing the event data.</param>
        private void OnComboBoxMouseRightButtonUp(object sender, MouseButtonEventArgs e)
        {
            SetFocusTo(Optimize);
        }

        /// <summary>
        /// Called when the compact mode button is clicked.
        /// </summary>
        /// <param name="sender">The sender.</param>
        /// <param name="e">The <see cref="RoutedEventArgs"/> instance containing the event data.</param>
        private void OnCompactModeButtonClick(object sender, RoutedEventArgs e)
        {
            SetFocusTo(Optimize);
        }

        /// <summary>
        /// Called when the help button is clicked.
        /// </summary>
        /// <param name="sender">The sender.</param>
        /// <param name="e">The <see cref="RoutedEventArgs"/> instance containing the event data.</param>
        private void OnHelpButtonClick(object sender, RoutedEventArgs e)
        {
            var button = (Button)sender;
            if (button.Resources["HelpContextMenu"] is ContextMenu contextMenu)
            {
                contextMenu.IsOpen = true;
                contextMenu.Placement = PlacementMode.Bottom;
                contextMenu.PlacementTarget = button;
            }
        }

        /// <summary>
        /// Called when the help button receives a right mouse button down event.
        /// </summary>
        /// <param name="sender">The sender.</param>
        /// <param name="e">The <see cref="MouseButtonEventArgs"/> instance containing the event data.</param>
        private void OnHelpButtonPreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            SetFocusTo(Optimize);
            e.Handled = true;
        }

        /// <summary>
        /// Called when the minimize button is clicked.
        /// </summary>
        /// <param name="sender">The sender.</param>
        /// <param name="e">The <see cref="RoutedEventArgs"/> instance containing the event data.</param>
        private void OnMinimizeButtonClick(object sender, RoutedEventArgs e)
        {
            SetFocusTo(Optimize);

            WindowState = WindowState.Minimized;
        }

        /// <inheritdoc/>
        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);

            DragMove();
        }

        /// <summary>
        /// Called when the navigate URI command is completed.
        /// </summary>
        private void OnNavigateUriCommandCompleted()
        {
            SetFocusTo(Optimize);
        }

        /// <summary>
        /// Called when the optimize command is completed.
        /// </summary>
        private void OnOptimizeCommandCompleted()
        {
            if (Settings.CloseAfterOptimization)
            {
                if (Settings.CloseToTheNotificationArea && !App.IsWindowMode)
                {
                    SetFocusTo(Optimize, force: true);
                    CloseToTheNotificationArea();
                }
                else
                {
                    // Short delay before exiting without blocking the UI thread (Thread.Sleep would freeze the window)
                    var shutdownTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };

                    shutdownTimer.Tick += (sender, args) =>
                    {
                        shutdownTimer.Stop();
                        Exit();
                    };

                    shutdownTimer.Start();
                }
            }
            else
            {
             // Wait for the button to be enabled before trying to refocus it
           // The button is disabled while IsOptimizationRunning = true
                Dispatcher.BeginInvoke(new Action(() =>
             {
              SetFocusTo(Optimize, force: true);
           }), System.Windows.Threading.DispatcherPriority.Loaded);
 }
        }

        /// <summary>
        /// Called when the processes dropdown is opened.
        /// </summary>
        /// <param name="sender">The sender.</param>
        /// <param name="e">The <see cref="EventArgs"/> instance containing the event data.</param>
        private void OnProcessesDropDownOpened(object sender, EventArgs e)
        {
            _viewModel.RaisePropertyChanged(() => _viewModel.Processes);
        }

        /// <summary>
        /// Called when the reset settings to default configuration menu item is clicked.
        /// </summary>
        /// <param name="sender">The sender.</param>
        /// <param name="e">The <see cref="RoutedEventArgs"/> instance containing the event data.</param>
        private void OnResetSettingsToDefaultConfigurationClick(object sender, RoutedEventArgs e)
        {
            var window = new MessageDialog(this, Localizer.String.ResetConfirmation, Enums.Dialog.Button.No, Enums.Dialog.Button.Yes);

            var result = window.ShowDialog();

            if (result == true && _viewModel.ResetSettingsToDefaultConfigurationCommand.CanExecute(null))
                _viewModel.ResetSettingsToDefaultConfigurationCommand.Execute(null);

            SetFocusTo(Optimize);
        }

        /// <summary>
        /// Called when a tray icon checkbox is checked.
        /// </summary>
        /// <param name="sender">The sender.</param>
        /// <param name="e">The <see cref="RoutedEventArgs"/> instance containing the event data.</param>
        private void OnTrayIconItemCheckBoxChecked(object sender, RoutedEventArgs e)
        {
            if (sender is not CheckBox checkBox)
                return;

            SetFocusTo(checkBox);
        }

        /// <summary>
        /// Called when a tray icon checkbox is unchecked.
        /// </summary>
        /// <param name="sender">The sender.</param>
        /// <param name="e">The <see cref="RoutedEventArgs"/> instance containing the event data.</param>
        private void OnTrayIconItemCheckBoxUnchecked(object sender, RoutedEventArgs e)
        {
            if (sender is not CheckBox checkBox)
                return;

            SetFocusTo(checkBox);
        }

        /// <summary>
        /// Called when the window is clicked.
        /// </summary>
        /// <param name="sender">The sender.</param>
        /// <param name="e">The <see cref="MouseButtonEventArgs"/> instance containing the event data.</param>
        private void OnWindowMouseDown(object sender, MouseButtonEventArgs e)
        {
            SetFocusTo(Optimize);
        }

        /// <summary>
        /// Called when the window visibility changes.
        /// </summary>
        /// <param name="sender">The sender.</param>
        /// <param name="e">The <see cref="DependencyPropertyChangedEventArgs"/> instance containing the event data.</param>
        private void OnWindowVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (!IsVisible)
                SavePosition();
            else
                ShowPendingToast();

            UpdateTabActivity();

            foreach (var window in OwnedWindows.Cast<View>().Where(window => window != null && !window.IsDialog))
            {
                if (window.IsLoaded)
                {
                    if (IsVisible)
                        window.Visibility = Visibility.Visible;
                    else
                        window.Visibility = Visibility.Hidden;
                }
            }
        }

        /// <summary>
        /// Sets the focus to the specified element.
        /// </summary>
        /// <param name="element">The element to focus.</param>
        /// <param name="force">If set to <c>true</c>, forces focus even if already focused.</param>
        private void SetFocusTo(object element, bool force = false)
        {
            var uiElement = element as UIElement;
            var inputElement = element as IInputElement;

            if (uiElement == null || inputElement == null)
                return;

            if (!uiElement.IsEnabled || !uiElement.IsVisible || !uiElement.Focusable)
                return;

            if (!force && uiElement.IsFocused)
                return;

            if (force && uiElement.IsFocused)
            {
                // Move focus to the window itself to ensure button loses focus
                Focus();

                // Then re-focus the element after a brief delay to allow animation state to reset
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    Keyboard.Focus(uiElement);
                    FocusManager.SetFocusedElement(this, inputElement);
                }), System.Windows.Threading.DispatcherPriority.Input);
            }
            else
            {
                // Normal focus - immediate
                Keyboard.ClearFocus();
                Keyboard.Focus(uiElement);
                FocusManager.SetFocusedElement(this, inputElement);
            }
        }
    

        #region In-app notification

        /// <summary>
        /// Hides the in-app notification.
        /// </summary>
        private void HideToast()
        {
            _toastTimer.Stop();
            _toast = null;
            _toastLink = null;
            Toast.Visibility = Visibility.Collapsed;
        }

        /// <summary>
        /// Shows a notification inside the window too, since Windows notifications may be turned off.
        /// A notification that arrives while the window is hidden or minimized is shown when it opens.
        /// </summary>
        private void OnNotified(object sender, NotificationEventArgs e)
        {
            if (!IsVisible || WindowState == WindowState.Minimized)
            {
                // Only meant for an open window
                if (e.WindowOnly)
                    return;

                // A question waiting for an answer is not replaced by a plain notification
                if (_pendingToast == null || !_pendingToast.IsQuestion || e.IsQuestion)
                    _pendingToast = e;

                return;
            }

            // Same for the question on screen: the plain notification goes to Windows only
            if (_toast != null && _toast.IsQuestion && !e.IsQuestion)
                return;

            ShowToast(e);

            // The user is looking at the window: the Windows notification would repeat it
            if (IsActive)
                e.Handled = true;
        }

        private void OnToastAcceptButtonClick(object sender, RoutedEventArgs e)
        {
            var accept = _toast != null ? _toast.Accept : null;

            HideToast();

            if (accept != null)
                accept();
        }

        /// <summary>
        /// Closing a question turns it down ("Later").
        /// </summary>
        private void OnToastCloseButtonClick(object sender, RoutedEventArgs e)
        {
            OnToastDeclineButtonClick(sender, e);
        }

        private void OnToastDeclineButtonClick(object sender, RoutedEventArgs e)
        {
            var decline = _toast != null ? _toast.Decline : null;

            HideToast();

            if (decline != null)
                decline();
        }

        private void OnToastMouseEnter(object sender, MouseEventArgs e)
        {
            // Keep it while the user reads it
            _toastTimer.Stop();
        }

        private void OnToastMouseLeave(object sender, MouseEventArgs e)
        {
            if (Toast.Visibility == Visibility.Visible && _toast != null && !_toast.IsQuestion)
                _toastTimer.Start();
        }

        private void OnToastMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            var link = _toastLink;

            if (link == null)
                return;

            HideToast();
            App.Navigate(link);
        }

        /// <summary>
        /// Shows the notification that arrived while the window was hidden or minimized.
        /// </summary>
        private void ShowPendingToast()
        {
            var pending = _pendingToast;

            if (pending == null || !IsVisible || WindowState == WindowState.Minimized)
                return;

            _pendingToast = null;
            ShowToast(pending);
        }

        /// <summary>
        /// Shows the in-app notification.
        /// </summary>
        private void ShowToast(NotificationEventArgs notification)
        {
            _toast = notification;
            _toastLink = notification.Link;

            ToastTitle.Text = string.IsNullOrWhiteSpace(notification.Title) ? Constants.App.Title : notification.Title;
            ToastMessage.Text = notification.Message;
            ToastStripe.SetResourceReference(Border.BackgroundProperty, notification.Icon == Enums.Icon.Notification.Error ? "Danger" : notification.Icon == Enums.Icon.Notification.Warning ? "Warning" : "Accent");
            Toast.Cursor = notification.Link != null ? Cursors.Hand : null;
            ToastAccept.Content = notification.AcceptText;
            ToastDecline.Content = notification.DeclineText;
            ToastActions.Visibility = notification.IsQuestion ? Visibility.Visible : Visibility.Collapsed;
            Toast.Visibility = Visibility.Visible;

            _toastTimer.Stop();
            _toastTimer.Interval = TimeSpan.FromSeconds(Math.Max(notification.Timeout, 6));

            // A question waits for an answer
            if (!notification.IsQuestion && !Toast.IsMouseOver)
                _toastTimer.Start();

            // Screen readers announce it (AutomationProperties.LiveSetting)
            var peer = UIElementAutomationPeer.FromElement(Toast) ?? UIElementAutomationPeer.CreatePeerForElement(Toast);

            if (peer != null)
                peer.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }

        #endregion
    }
}
