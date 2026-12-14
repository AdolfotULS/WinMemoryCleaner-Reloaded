#nullable enable
using System;
using System.Windows;
using System.Windows.Input;

namespace WinMemoryCleaner
{
    /// <summary>
    /// Tells keyboard focus apart from mouse focus. A control that opts in through <see cref="IsEnabledProperty" /> gets
    /// <see cref="IsVisibleProperty" /> set to true only while it holds focus that came from the keyboard (Tab or arrow keys),
    /// so templates can show a focus cue that does not stick after the mouse was used.
    /// </summary>
    public static class KeyboardFocusCue
    {
        private static readonly DependencyPropertyKey IsVisiblePropertyKey = DependencyProperty.RegisterAttachedReadOnly("IsVisible", typeof(bool), typeof(KeyboardFocusCue), new PropertyMetadata(false));

        /// <summary>
        /// Opts a <see cref="UIElement" /> in to the keyboard focus tracking.
        /// </summary>
        public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached("IsEnabled", typeof(bool), typeof(KeyboardFocusCue), new PropertyMetadata(false, OnIsEnabledChanged));

        /// <summary>
        /// True while the element holds focus that came from the keyboard. False after the mouse was used or the focus was lost.
        /// </summary>
        public static readonly DependencyProperty IsVisibleProperty = IsVisiblePropertyKey.DependencyProperty;

        /// <summary>
        /// Gets a value indicating whether the keyboard focus tracking is on for the element.
        /// </summary>
        /// <param name="element">The element to read.</param>
        /// <returns>True when the tracking is on.</returns>
        public static bool GetIsEnabled(UIElement element)
        {
            if (element == null)
                throw new ArgumentNullException(nameof(element));

            return (bool)element.GetValue(IsEnabledProperty);
        }

        /// <summary>
        /// Gets a value indicating whether the element holds focus that came from the keyboard.
        /// </summary>
        /// <param name="element">The element to read.</param>
        /// <returns>True while the keyboard focus cue should be shown.</returns>
        public static bool GetIsVisible(UIElement element)
        {
            if (element == null)
                throw new ArgumentNullException(nameof(element));

            return (bool)element.GetValue(IsVisibleProperty);
        }

        /// <summary>
        /// Turns the keyboard focus tracking on or off for the element.
        /// </summary>
        /// <param name="element">The element to change.</param>
        /// <param name="value">True to track the keyboard focus.</param>
        public static void SetIsEnabled(UIElement element, bool value)
        {
            if (element == null)
                throw new ArgumentNullException(nameof(element));

            element.SetValue(IsEnabledProperty, value);
        }

        private static void OnGotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (sender is UIElement element && ReferenceEquals(e.NewFocus, element) && InputManager.Current.MostRecentInputDevice is KeyboardDevice)
                element.SetValue(IsVisiblePropertyKey, true);
        }

        private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (!(d is UIElement element))
                return;

            element.GotKeyboardFocus -= OnGotKeyboardFocus;
            element.LostKeyboardFocus -= OnLostKeyboardFocus;
            element.PreviewMouseDown -= OnPreviewMouseDown;

            if ((bool)e.NewValue)
            {
                element.GotKeyboardFocus += OnGotKeyboardFocus;
                element.LostKeyboardFocus += OnLostKeyboardFocus;
                element.PreviewMouseDown += OnPreviewMouseDown;
            }
            else
            {
                element.ClearValue(IsVisiblePropertyKey);
            }
        }

        private static void OnLostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (sender is UIElement element && !ReferenceEquals(e.NewFocus, element))
                element.SetValue(IsVisiblePropertyKey, false);
        }

        private static void OnPreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is UIElement element)
                element.SetValue(IsVisiblePropertyKey, false);
        }
    }
}
