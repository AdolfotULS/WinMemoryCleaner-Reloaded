#nullable enable

using System;
using System.Collections;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace WinMemoryCleaner
{
    /// <summary>
    /// A color chip (swatch and hex) that opens a picker: a saturation and brightness square, a hue bar, quick swatches, a hex box and a reset button.
    /// Changes in the open picker are pending: Enter or a click outside confirms them into <see cref="SelectedColor" />, Escape discards them.
    /// The look lives in the implicit style in App.xaml; every template part is optional.
    /// </summary>
    [TemplatePart(Name = PartHexBox, Type = typeof(TextBox))]
    [TemplatePart(Name = PartHueSlider, Type = typeof(RangeBase))]
    [TemplatePart(Name = PartPopup, Type = typeof(Popup))]
    [TemplatePart(Name = PartReset, Type = typeof(ButtonBase))]
    [TemplatePart(Name = PartSpectrum, Type = typeof(FrameworkElement))]
    [TemplatePart(Name = PartSpectrumThumb, Type = typeof(FrameworkElement))]
    [TemplatePart(Name = PartSwatches, Type = typeof(ItemsControl))]
    [TemplatePart(Name = PartToggle, Type = typeof(UIElement))]
    public sealed class ColorPicker : Control
    {
        /// <summary>
        /// The text box with the hex code of the pending color.
        /// </summary>
        public const string PartHexBox = "PART_HexBox";

        /// <summary>
        /// The hue bar, from 0 to 360 degrees.
        /// </summary>
        public const string PartHueSlider = "PART_HueSlider";

        /// <summary>
        /// The popup with the picker.
        /// </summary>
        public const string PartPopup = "PART_Popup";

        /// <summary>
        /// The button that sets the pending color back to <see cref="DefaultColor" />.
        /// </summary>
        public const string PartReset = "PART_Reset";

        /// <summary>
        /// The saturation (left to right) and brightness (bottom to top) square.
        /// </summary>
        public const string PartSpectrum = "PART_Spectrum";

        /// <summary>
        /// The marker of the pending color on the square.
        /// </summary>
        public const string PartSpectrumThumb = "PART_SpectrumThumb";

        /// <summary>
        /// The quick swatches: each item is a <see cref="Color" />, and a click on a button inside an item picks it.
        /// </summary>
        public const string PartSwatches = "PART_Swatches";

        /// <summary>
        /// The chip that opens the picker; it gets the keyboard focus back when the picker closes.
        /// </summary>
        public const string PartToggle = "PART_Toggle";

        /// <summary>
        /// The step of the arrow keys on the square (1 %); Shift makes it ten times larger.
        /// </summary>
        internal const double SpectrumStep = 0.01;

        /// <summary>
        /// The confirmed color.
        /// </summary>
        public static readonly DependencyProperty SelectedColorProperty = DependencyProperty.Register(
            nameof(SelectedColor), typeof(Color), typeof(ColorPicker),
            new FrameworkPropertyMetadata(Colors.Black, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnSelectedColorChanged));

        /// <summary>
        /// The color the reset button goes back to.
        /// </summary>
        public static readonly DependencyProperty DefaultColorProperty = DependencyProperty.Register(
            nameof(DefaultColor), typeof(Color), typeof(ColorPicker), new FrameworkPropertyMetadata(Colors.Black));

        /// <summary>
        /// Whether the picker is open.
        /// </summary>
        public static readonly DependencyProperty IsOpenProperty = DependencyProperty.Register(
            nameof(IsOpen), typeof(bool), typeof(ColorPicker),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnIsOpenChanged));

        /// <summary>
        /// The quick swatches (a list of <see cref="Color" />).
        /// </summary>
        public static readonly DependencyProperty SwatchesProperty = DependencyProperty.Register(
            nameof(Swatches), typeof(IEnumerable), typeof(ColorPicker), new FrameworkPropertyMetadata(null));

        private static readonly DependencyPropertyKey HueColorPropertyKey = DependencyProperty.RegisterReadOnly(
            nameof(HueColor), typeof(Color), typeof(ColorPicker), new FrameworkPropertyMetadata(Colors.Red));

        private static readonly DependencyPropertyKey IsHexValidPropertyKey = DependencyProperty.RegisterReadOnly(
            nameof(IsHexValid), typeof(bool), typeof(ColorPicker), new FrameworkPropertyMetadata(true));

        private static readonly DependencyPropertyKey PendingColorPropertyKey = DependencyProperty.RegisterReadOnly(
            nameof(PendingColor), typeof(Color), typeof(ColorPicker), new FrameworkPropertyMetadata(Colors.Black));

        private static readonly DependencyPropertyKey SelectedHexPropertyKey = DependencyProperty.RegisterReadOnly(
            nameof(SelectedHex), typeof(string), typeof(ColorPicker), new FrameworkPropertyMetadata("#000000"));

        /// <summary>
        /// The fully saturated, fully bright color of the current hue (the base of the square).
        /// </summary>
        public static readonly DependencyProperty HueColorProperty = HueColorPropertyKey.DependencyProperty;

        /// <summary>
        /// Whether the text in the hex box is a valid #RRGGBB color.
        /// </summary>
        public static readonly DependencyProperty IsHexValidProperty = IsHexValidPropertyKey.DependencyProperty;

        /// <summary>
        /// The color being edited in the open picker.
        /// </summary>
        public static readonly DependencyProperty PendingColorProperty = PendingColorPropertyKey.DependencyProperty;

        /// <summary>
        /// The hex code of <see cref="SelectedColor" />, as #RRGGBB.
        /// </summary>
        public static readonly DependencyProperty SelectedHexProperty = SelectedHexPropertyKey.DependencyProperty;

        private bool _cancelled;
        private bool _closedByKeyboard;
        private Color _editBase;
        private TextBox? _hexBox;
        private double _hue;
        private RangeBase? _hueSlider;
        private Popup? _popup;
        private ButtonBase? _reset;
        private double _saturation;
        private FrameworkElement? _spectrum;
        private FrameworkElement? _spectrumThumb;
        private ItemsControl? _swatches;
        private UIElement? _toggle;
        private bool _updating;
        private double _value;

        /// <summary>
        /// Gets or sets the confirmed color.
        /// </summary>
        public Color SelectedColor
        {
            get { return (Color)GetValue(SelectedColorProperty); }
            set { SetValue(SelectedColorProperty, value); }
        }

        /// <summary>
        /// Gets or sets the color the reset button goes back to.
        /// </summary>
        public Color DefaultColor
        {
            get { return (Color)GetValue(DefaultColorProperty); }
            set { SetValue(DefaultColorProperty, value); }
        }

        /// <summary>
        /// Gets or sets whether the picker is open.
        /// </summary>
        public bool IsOpen
        {
            get { return (bool)GetValue(IsOpenProperty); }
            set { SetValue(IsOpenProperty, value); }
        }

        /// <summary>
        /// Gets or sets the quick swatches (a list of <see cref="Color" />).
        /// </summary>
        public IEnumerable? Swatches
        {
            get { return (IEnumerable?)GetValue(SwatchesProperty); }
            set { SetValue(SwatchesProperty, value); }
        }

        /// <summary>
        /// Gets the fully saturated, fully bright color of the current hue.
        /// </summary>
        public Color HueColor
        {
            get { return (Color)GetValue(HueColorProperty); }
        }

        /// <summary>
        /// Gets whether the text in the hex box is a valid color.
        /// </summary>
        public bool IsHexValid
        {
            get { return (bool)GetValue(IsHexValidProperty); }
        }

        /// <summary>
        /// Gets the color being edited in the open picker.
        /// </summary>
        public Color PendingColor
        {
            get { return (Color)GetValue(PendingColorProperty); }
        }

        /// <summary>
        /// Gets the hex code of <see cref="SelectedColor" />.
        /// </summary>
        public string SelectedHex
        {
            get { return (string)GetValue(SelectedHexProperty); }
        }

        /// <summary>
        /// Gets the brightness of the pending color, from 0 to 1.
        /// </summary>
        internal double Brightness
        {
            get { return _value; }
        }

        /// <summary>
        /// Gets the hue of the pending color, in degrees (kept for grays, so the hue bar does not jump).
        /// </summary>
        internal double Hue
        {
            get { return _hue; }
        }

        /// <summary>
        /// Gets the saturation of the pending color, from 0 to 1.
        /// </summary>
        internal double Saturation
        {
            get { return _saturation; }
        }

        /// <summary>
        /// Connects the template parts.
        /// </summary>
        public override void OnApplyTemplate()
        {
            DetachParts();
            base.OnApplyTemplate();

            _hexBox = GetTemplateChild(PartHexBox) as TextBox;
            _hueSlider = GetTemplateChild(PartHueSlider) as RangeBase;
            _popup = GetTemplateChild(PartPopup) as Popup;
            _reset = GetTemplateChild(PartReset) as ButtonBase;
            _spectrum = GetTemplateChild(PartSpectrum) as FrameworkElement;
            _spectrumThumb = GetTemplateChild(PartSpectrumThumb) as FrameworkElement;
            _swatches = GetTemplateChild(PartSwatches) as ItemsControl;
            _toggle = GetTemplateChild(PartToggle) as UIElement;

            if (_spectrum != null)
            {
                _spectrum.MouseLeftButtonDown += OnSpectrumMouseLeftButtonDown;
                _spectrum.MouseMove += OnSpectrumMouseMove;
                _spectrum.MouseLeftButtonUp += OnSpectrumMouseLeftButtonUp;
                _spectrum.KeyDown += OnSpectrumKeyDown;
                _spectrum.SizeChanged += OnSpectrumSizeChanged;
            }

            if (_hueSlider != null)
                _hueSlider.ValueChanged += OnHueSliderValueChanged;

            if (_hexBox != null)
                _hexBox.TextChanged += OnHexBoxTextChanged;

            if (_reset != null)
                _reset.Click += OnResetClick;

            _swatches?.AddHandler(ButtonBase.ClickEvent, (RoutedEventHandler)OnSwatchClick);

            if (_popup?.Child != null)
                _popup.Child.PreviewKeyDown += OnPopupPreviewKeyDown;

            LoadPending(IsOpen ? PendingColor : SelectedColor);
        }

        /// <summary>
        /// Starts editing: the pending color starts from the confirmed one.
        /// </summary>
        internal void BeginEdit()
        {
            _cancelled = false;
            LoadPending(SelectedColor);
            _editBase = PendingColor;
        }

        /// <summary>
        /// Ends editing: confirms the pending color, or discards it.
        /// </summary>
        /// <param name="confirm">True to confirm the pending color into <see cref="SelectedColor" />.</param>
        internal void EndEdit(bool confirm)
        {
            if (confirm && PendingColor != _editBase)
                SelectedColor = PendingColor;

            LoadPending(SelectedColor);
        }

        /// <summary>
        /// Handles the keys of the open picker: Enter confirms, Escape cancels, and the arrows, Home and End move the marker on the square.
        /// </summary>
        /// <param name="key">The key.</param>
        /// <param name="modifiers">The modifier keys held.</param>
        /// <param name="onSpectrum">Whether the square has the keyboard focus.</param>
        /// <returns>True when the key was used.</returns>
        internal bool HandleKey(Key key, ModifierKeys modifiers, bool onSpectrum)
        {
            switch (key)
            {
                case Key.Enter:
                    Close(confirm: true);
                    return true;

                case Key.Escape:
                    Close(confirm: false);
                    return true;
            }

            if (!onSpectrum)
                return false;

            var step = (modifiers & ModifierKeys.Shift) == ModifierKeys.Shift ? SpectrumStep * 10 : SpectrumStep;

            switch (key)
            {
                case Key.Left:
                    SetSaturationAndBrightness(_saturation - step, _value);
                    return true;

                case Key.Right:
                    SetSaturationAndBrightness(_saturation + step, _value);
                    return true;

                case Key.Up:
                    SetSaturationAndBrightness(_saturation, _value + step);
                    return true;

                case Key.Down:
                    SetSaturationAndBrightness(_saturation, _value - step);
                    return true;

                case Key.Home:
                    SetSaturationAndBrightness(0, _value);
                    return true;

                case Key.End:
                    SetSaturationAndBrightness(1, _value);
                    return true;

                default:
                    return false;
            }
        }

        /// <summary>
        /// Handles Enter in the open picker: on a button (a swatch or reset) it runs the button first, then it confirms and closes.
        /// </summary>
        /// <param name="button">The focused button, if any.</param>
        /// <returns>True, as Enter is always used.</returns>
        internal bool HandleEnter(ButtonBase? button)
        {
            button?.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, button));

            return HandleKey(Key.Enter, ModifierKeys.None, onSpectrum: false);
        }

        /// <summary>
        /// Makes a color the pending one, as a swatch does.
        /// </summary>
        /// <param name="color">The color.</param>
        internal void PickPending(Color color)
        {
            LoadPending(color);
        }

        /// <summary>
        /// Sets the pending color back to <see cref="DefaultColor" />.
        /// </summary>
        internal void ResetPending()
        {
            LoadPending(DefaultColor);
        }

        /// <summary>
        /// Applies text typed in the hex box: a valid code becomes the pending color, an invalid one only marks the box as invalid.
        /// </summary>
        /// <param name="text">The text.</param>
        internal void SetHexText(string? text)
        {
            if (!ColorMath.TryParseHex(text, out var r, out var g, out var b))
            {
                SetValue(IsHexValidPropertyKey, false);
                return;
            }

            SetValue(IsHexValidPropertyKey, true);

            var color = Color.FromRgb(r, g, b);

            if (color != PendingColor)
                LoadPending(color, updateHexBox: false);
        }

        /// <summary>
        /// Sets the hue of the pending color, keeping its saturation and brightness.
        /// </summary>
        /// <param name="hue">The hue, in degrees (clamped to 0 to 360).</param>
        internal void SetHue(double hue)
        {
            _hue = double.IsNaN(hue) ? 0 : Math.Max(0, Math.Min(360, hue));
            SetPending(FromHsv(_hue, _saturation, _value), updateHexBox: true, updateHueSlider: false);
        }

        /// <summary>
        /// Sets the saturation and brightness of the pending color, keeping its hue.
        /// </summary>
        /// <param name="saturation">The saturation (clamped to 0 to 1).</param>
        /// <param name="brightness">The brightness (clamped to 0 to 1).</param>
        internal void SetSaturationAndBrightness(double saturation, double brightness)
        {
            _saturation = Math.Max(0, Math.Min(1, saturation));
            _value = Math.Max(0, Math.Min(1, brightness));
            SetPending(FromHsv(_hue, _saturation, _value), updateHexBox: true, updateHueSlider: false);
        }

        private static Color FromHsv(double hue, double saturation, double value)
        {
            var (r, g, b) = ColorMath.HsvToRgb(hue, saturation, value);

            return Color.FromRgb(r, g, b);
        }

        private static void OnIsOpenChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var picker = (ColorPicker)d;

            if ((bool)e.NewValue)
            {
                picker.BeginEdit();
                picker.Dispatcher.BeginInvoke(new Action(() => picker._spectrum?.Focus()), DispatcherPriority.Input);
                return;
            }

            var closedByKeyboard = picker._closedByKeyboard;

            picker.EndEdit(!picker._cancelled);
            picker._cancelled = false;
            picker._closedByKeyboard = false;

            if (closedByKeyboard)
                (picker._toggle ?? picker).Focus();
        }

        private static void OnSelectedColorChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var picker = (ColorPicker)d;
            var color = (Color)e.NewValue;

            picker.SetValue(SelectedHexPropertyKey, ColorMath.ToHex(color.R, color.G, color.B));

            if (!picker.IsOpen)
            {
                picker.LoadPending(color);
                return;
            }

            if (Color.FromRgb(color.R, color.G, color.B) != picker._editBase)
                picker.BeginEdit();
        }

        private void Close(bool confirm)
        {
            if (!IsOpen)
            {
                EndEdit(confirm);
                return;
            }

            _cancelled = !confirm;
            _closedByKeyboard = true;
            IsOpen = false;
        }

        private void DetachParts()
        {
            if (_spectrum != null)
            {
                _spectrum.MouseLeftButtonDown -= OnSpectrumMouseLeftButtonDown;
                _spectrum.MouseMove -= OnSpectrumMouseMove;
                _spectrum.MouseLeftButtonUp -= OnSpectrumMouseLeftButtonUp;
                _spectrum.KeyDown -= OnSpectrumKeyDown;
                _spectrum.SizeChanged -= OnSpectrumSizeChanged;
            }

            if (_hueSlider != null)
                _hueSlider.ValueChanged -= OnHueSliderValueChanged;

            if (_hexBox != null)
                _hexBox.TextChanged -= OnHexBoxTextChanged;

            if (_reset != null)
                _reset.Click -= OnResetClick;

            _swatches?.RemoveHandler(ButtonBase.ClickEvent, (RoutedEventHandler)OnSwatchClick);

            if (_popup?.Child != null)
                _popup.Child.PreviewKeyDown -= OnPopupPreviewKeyDown;
        }

        private void LoadPending(Color color, bool updateHexBox = true)
        {
            var (hue, saturation, value) = ColorMath.RgbToHsv(color.R, color.G, color.B);

            if (saturation > 0 && value > 0)
                _hue = hue;

            _saturation = saturation;
            _value = value;

            SetPending(Color.FromRgb(color.R, color.G, color.B), updateHexBox, updateHueSlider: true);
        }

        private void OnHexBoxTextChanged(object sender, TextChangedEventArgs e)
        {
            if (!_updating)
                SetHexText(_hexBox?.Text);
        }

        private void OnHueSliderValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (!_updating)
                SetHue(e.NewValue);
        }

        private void OnPopupPreviewKeyDown(object sender, KeyEventArgs e)
        {
            var key = e.Key == Key.System ? e.SystemKey : e.Key;

            if (key == Key.Enter && ReferenceEquals(e.OriginalSource, _hexBox) && !IsHexValid)
            {
                e.Handled = true;
                return;
            }

            if (key == Key.Enter)
                e.Handled = HandleEnter(e.OriginalSource as ButtonBase);
            else if (key == Key.Escape)
                e.Handled = HandleKey(key, Keyboard.Modifiers, onSpectrum: false);
        }

        private void OnResetClick(object sender, RoutedEventArgs e)
        {
            ResetPending();
        }

        private void OnSpectrumKeyDown(object sender, KeyEventArgs e)
        {
            if (!e.Handled)
                e.Handled = HandleKey(e.Key, Keyboard.Modifiers, onSpectrum: true);
        }

        private void OnSpectrumMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (_spectrum == null)
                return;

            _spectrum.Focus();
            _spectrum.CaptureMouse();
            PickFromPoint(e.GetPosition(_spectrum));
            e.Handled = true;
        }

        private void OnSpectrumMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            _spectrum?.ReleaseMouseCapture();
        }

        private void OnSpectrumMouseMove(object sender, MouseEventArgs e)
        {
            if (_spectrum != null && _spectrum.IsMouseCaptured)
                PickFromPoint(e.GetPosition(_spectrum));
        }

        private void OnSpectrumSizeChanged(object sender, SizeChangedEventArgs e)
        {
            UpdateThumb();
        }

        private void OnSwatchClick(object sender, RoutedEventArgs e)
        {
            if (e.OriginalSource is FrameworkElement { DataContext: Color color })
            {
                PickPending(color);
                e.Handled = true;
            }
        }

        private void PickFromPoint(Point point)
        {
            if (_spectrum == null || _spectrum.ActualWidth <= 0 || _spectrum.ActualHeight <= 0)
                return;

            SetSaturationAndBrightness(point.X / _spectrum.ActualWidth, 1 - point.Y / _spectrum.ActualHeight);
        }

        private void SetPending(Color color, bool updateHexBox, bool updateHueSlider)
        {
            _updating = true;

            try
            {
                SetValue(PendingColorPropertyKey, color);
                SetValue(HueColorPropertyKey, FromHsv(_hue, 1, 1));

                if (updateHueSlider && _hueSlider != null)
                    _hueSlider.Value = _hue;

                if (updateHexBox)
                {
                    SetValue(IsHexValidPropertyKey, true);

                    if (_hexBox != null)
                        _hexBox.Text = ColorMath.ToHex(color.R, color.G, color.B);
                }

                if (_spectrum != null)
                    AutomationProperties.SetHelpText(_spectrum, string.Format(CultureInfo.CurrentCulture, "{0:0}% · {1:0}%", _saturation * 100, _value * 100));

                UpdateThumb();
            }
            finally
            {
                _updating = false;
            }
        }

        private void UpdateThumb()
        {
            if (_spectrum == null || _spectrumThumb == null)
                return;

            Canvas.SetLeft(_spectrumThumb, _saturation * _spectrum.ActualWidth - _spectrumThumb.Width / 2);
            Canvas.SetTop(_spectrumThumb, (1 - _value) * _spectrum.ActualHeight - _spectrumThumb.Height / 2);
        }
    }
}
