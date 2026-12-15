using System;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace WinMemoryCleaner
{
    /// <summary>
    /// Main Window
    /// </summary>
    /// <seealso cref="Window" />
    /// <seealso cref="System.Windows.Markup.IComponentConnector" />
    public partial class MainWindow : View
    {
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
            };

            IsVisibleChanged += OnWindowVisibleChanged;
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

            AutoOptimizationIntervalSlider.AddHandler(PreviewMouseLeftButtonDownEvent, sliderPreviewMouseLeftButtonDownEvent, true);
            AutoOptimizationMemoryUsageSlider.AddHandler(PreviewMouseLeftButtonDownEvent, sliderPreviewMouseLeftButtonDownEvent, true);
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

            UIElement[] panels = [MemoryPanel, AutomationPanel, TrayIconPanel, SettingsPanel];
            var index = Tabs.SelectedIndex;

            if (index >= 0 && index < panels.Length)
                Motion.PlayTabEnter(panels[index], Motion.TabEnter);
        }

        /// <summary>
        /// Stops listening to the view model events.
        /// </summary>
        private void DetachViewModel()
        {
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
            if (Settings.CloseToTheNotificationArea)
            {
                SetFocusTo(Optimize);

                CloseToTheNotificationArea();

                App.ReleaseMemory();
            }
            else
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
                if (Settings.CloseToTheNotificationArea)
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
                        App.Shutdown();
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
    }
}
