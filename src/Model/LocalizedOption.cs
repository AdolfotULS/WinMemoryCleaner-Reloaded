namespace WinMemoryCleaner
{
    /// <summary>
    /// Option of a list bound to a selector, with a display name that can be translated in place
    /// (the list instance stays the same, so the selection survives a language change)
    /// </summary>
    /// <typeparam name="T">The value type.</typeparam>
    /// <seealso cref="ObservableObject" />
    public class LocalizedOption<T> : ObservableObject
    {
        private string _name;

        /// <summary>
        /// Initializes a new instance of the <see cref="LocalizedOption{T}" /> class.
        /// </summary>
        /// <param name="value">The value.</param>
        public LocalizedOption(T value)
        {
            Value = value;
        }

        /// <summary>
        /// Gets or sets the display name.
        /// </summary>
        /// <value>
        /// The display name.
        /// </value>
        public string Name
        {
            get { return _name; }
            set
            {
                if (_name != value)
                {
                    _name = value;
                    RaisePropertyChanged();
                }
            }
        }

        /// <summary>
        /// Gets the value.
        /// </summary>
        /// <value>
        /// The value.
        /// </value>
        public T Value { get; private set; }
    }
}
