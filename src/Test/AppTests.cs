#nullable enable

using NUnit.Framework;
using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

#pragma warning disable CS1591

namespace WinMemoryCleaner.Test
{
    /// <summary>
    /// Tests for the app memory release and the main window recovery.
    /// </summary>
    [TestFixture]
    public class AppTests
    {
        /// <summary>
        /// An object whose finalizer blocks until the test releases it, like a finalizer stuck on a native call.
        /// </summary>
        private sealed class BlockingFinalizer
        {
            internal static readonly ManualResetEventSlim Entered = new(false);
            internal static readonly ManualResetEventSlim Release = new(false);

            ~BlockingFinalizer()
            {
                Entered.Set();
                Release.Wait();
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void CreateBlockingFinalizerGarbage()
        {
            _ = new BlockingFinalizer();
        }

        [Test]
        public void ReleaseMemory_DoesNotWaitForABlockedFinalizer()
        {
            try
            {
                CreateBlockingFinalizerGarbage();
                GC.Collect();

                Assert.IsTrue(BlockingFinalizer.Entered.Wait(TimeSpan.FromSeconds(10)), "The finalizer did not start.");

                // The finalizer thread is now blocked: waiting for pending finalizers would never return
                var release = Task.Run(App.ReleaseMemory);

                Assert.IsTrue(release.Wait(TimeSpan.FromSeconds(10)), "ReleaseMemory waited for a blocked finalizer.");
            }
            finally
            {
                BlockingFinalizer.Release.Set();
            }
        }

        [Test]
        public void IsBrokenWindowException_IsTrueForWindowErrors()
        {
            Assert.IsTrue(App.IsBrokenWindowException(new ArgumentException("Invalid window handle")));
            Assert.IsTrue(App.IsBrokenWindowException(new ArgumentOutOfRangeException("placement")));
            Assert.IsTrue(App.IsBrokenWindowException(new InvalidOperationException("Cannot call Show after the window has closed")));
            Assert.IsTrue(App.IsBrokenWindowException(new Win32Exception(1400)));
        }

        [Test]
        public void IsBrokenWindowException_IsFalseForOtherErrors()
        {
            Assert.IsFalse(App.IsBrokenWindowException(new NullReferenceException()));
            Assert.IsFalse(App.IsBrokenWindowException(new OutOfMemoryException()));
            Assert.IsFalse(App.IsBrokenWindowException(new UnauthorizedAccessException()));
        }
    }
}
