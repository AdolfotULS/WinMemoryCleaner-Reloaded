using NUnit.Framework;
using System;
using System.Threading;
using System.Windows;

namespace RamSweep.Test
{
    [TestFixture, Apartment(ApartmentState.STA)]
    public class WindowIconTests
    {
        private sealed class TestView : View
        {
        }

        [Test]
        public void View_HasAClassIcon_SoTheTaskbarShowsItForAnElevatedApp()
        {
            var view = new TestView { ShowActivated = false, ShowInTaskbar = false, Width = 10, Height = 10, Left = -10000, Top = -10000, WindowStyle = WindowStyle.None };

            try
            {
                view.Show();

                Assert.AreNotEqual(IntPtr.Zero, WindowIcon.GetClassIcon(view));
            }
            finally
            {
                view.Close();
            }
        }
    }
}
