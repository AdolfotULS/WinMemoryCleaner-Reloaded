using NUnit.Framework;
using System.ComponentModel;
using System.Threading;
using System.Windows;
using System.Windows.Data;

#pragma warning disable CS1591 // Missing XML comment for publicly visible type or member

namespace WinMemoryCleaner.Test
{
    [TestFixture, Apartment(ApartmentState.STA)]
    public class TopmostBindingTests
    {
        private sealed class Source : INotifyPropertyChanged
        {
            private bool _alwaysOnTop;

            public event PropertyChangedEventHandler PropertyChanged;

            public bool AlwaysOnTop
            {
                get { return _alwaysOnTop; }
                set
                {
                    _alwaysOnTop = value;

                    if (PropertyChanged != null)
                        PropertyChanged(this, new PropertyChangedEventArgs("AlwaysOnTop"));
                }
            }
        }

        [Test]
        public void SetCurrentValue_KeepsTheAlwaysOnTopBinding()
        {
            var source = new Source();
            var window = new Window { DataContext = source };

            window.SetBinding(Window.TopmostProperty, new Binding("AlwaysOnTop"));

            window.SetCurrentValue(Window.TopmostProperty, true);
            window.SetCurrentValue(Window.TopmostProperty, source.AlwaysOnTop);

            source.AlwaysOnTop = true;

            Assert.IsTrue(window.Topmost);
            Assert.IsNotNull(BindingOperations.GetBindingExpression(window, Window.TopmostProperty));

            source.AlwaysOnTop = false;

            Assert.IsFalse(window.Topmost);
        }
    }
}

#pragma warning restore CS1591 // Missing XML comment for publicly visible type or member
