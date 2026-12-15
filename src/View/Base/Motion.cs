#nullable enable
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace WinMemoryCleaner
{
    /// <summary>
    /// Motion tokens of the Carbon &amp; Sky design system. When Windows turns off client area animations
    /// (<see cref="SystemParameters.ClientAreaAnimation" />), every duration is zero and nothing animates.
    /// </summary>
    public static class Motion
    {
        /// <summary>
        /// Animates the selected content of a <see cref="TabControl" /> (fade and slide up) when the selected tab changes.
        /// </summary>
        public static readonly DependencyProperty AnimateSelectionProperty = DependencyProperty.RegisterAttached("AnimateSelection", typeof(bool), typeof(Motion), new PropertyMetadata(false, OnAnimateSelectionChanged));

        /// <summary>
        /// The template part that hosts the selected content of a <see cref="TabControl" />.
        /// </summary>
        public const string SelectedContentHostPartName = "PART_SelectedContentHost";

        /// <summary>
        /// The distance, in pixels, the tab content slides up while it fades in.
        /// </summary>
        public const double TabEnterOffset = 8;


        /// <summary>
        /// Gets a value indicating whether animations are enabled (Windows client area animations are on).
        /// </summary>
        public static bool IsEnabled
        {
            get { return ReadIsEnabled(); }
        }

        /// <summary>
        /// Gets the duration of a state change (hover, press, focus, check): 120 ms, or zero without animations.
        /// </summary>
        public static Duration StateChange
        {
            get { return GetDuration(120); }
        }

        /// <summary>
        /// Gets the duration of a tab entering: 180 ms, or zero without animations.
        /// </summary>
        public static Duration TabEnter
        {
            get { return GetDuration(180); }
        }

        /// <summary>
        /// Gets whether the selected content of the tab control animates when the selection changes.
        /// </summary>
        /// <param name="element">The tab control.</param>
        /// <returns><c>true</c> if it animates.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="element" /> is null.</exception>
        public static bool GetAnimateSelection(DependencyObject element)
        {
            if (element == null)
                throw new ArgumentNullException(nameof(element));

            return (bool)element.GetValue(AnimateSelectionProperty);
        }

        /// <summary>
        /// Sets whether the selected content of the tab control animates when the selection changes.
        /// </summary>
        /// <param name="element">The tab control.</param>
        /// <param name="value"><c>true</c> to animate.</param>
        /// <exception cref="ArgumentNullException"><paramref name="element" /> is null.</exception>
        public static void SetAnimateSelection(DependencyObject element, bool value)
        {
            if (element == null)
                throw new ArgumentNullException(nameof(element));

            element.SetValue(AnimateSelectionProperty, value);
        }

        /// <summary>
        /// Plays the tab enter animation (opacity 0 to 1 and an upward slide) on the element, unless animations are off.
        /// </summary>
        /// <param name="element">The element that shows the new tab content.</param>
        /// <param name="duration">The duration.</param>
        /// <exception cref="ArgumentNullException"><paramref name="element" /> is null.</exception>
        public static void PlayTabEnter(UIElement element, Duration duration)
        {
            if (element == null)
                throw new ArgumentNullException(nameof(element));

            if (!duration.HasTimeSpan || duration.TimeSpan <= TimeSpan.Zero)
                return;

            var translate = element.RenderTransform as TranslateTransform;

            if (translate == null || translate.IsFrozen)
            {
                translate = new TranslateTransform();
                element.RenderTransform = translate;
            }

            var easing = new CubicEase { EasingMode = EasingMode.EaseOut };

            element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, duration) { EasingFunction = easing });
            translate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(TabEnterOffset, 0, duration) { EasingFunction = easing });
        }

        private static Duration GetDuration(int milliseconds)
        {
            return new Duration(ReadIsEnabled() ? TimeSpan.FromMilliseconds(milliseconds) : TimeSpan.Zero);
        }

        private static void OnAnimateSelectionChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var tabControl = d as TabControl;

            if (tabControl == null)
                return;

            tabControl.SelectionChanged -= OnTabControlSelectionChanged;

            if ((bool)e.NewValue)
                tabControl.SelectionChanged += OnTabControlSelectionChanged;
        }

        /// <summary>
        /// Plays the tab entering animation. SelectionChanged bubbles up from the selectors inside the tabs (combo boxes), so only the tab control's own change counts.
        /// </summary>
        private static void OnTabControlSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            var tabControl = sender as TabControl;

            if (tabControl == null || !ReferenceEquals(e.OriginalSource, tabControl) || tabControl.Template == null)
                return;

            var host = tabControl.Template.FindName(SelectedContentHostPartName, tabControl) as UIElement;

            if (host != null)
                PlayTabEnter(host, TabEnter);
        }

        private static bool ReadIsEnabled()
        {
            try
            {
                return SystemParameters.ClientAreaAnimation;
            }
            catch (Exception e) when (e is InvalidOperationException || e is System.ComponentModel.Win32Exception)
            {
                return false;
            }
        }
    }
}
