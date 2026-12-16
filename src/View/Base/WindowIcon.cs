using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace RamSweep
{
    /// <summary>
    /// Gives each window's class the app icon. WPF only sets the window icon (WM_SETICON), which the taskbar asks the window for;
    /// the app runs as administrator, so Windows blocks that request from the (non elevated) taskbar and the button had no icon.
    /// The class icon is read without asking the window.
    /// </summary>
    internal static class WindowIcon
    {
        private const int ClassIconBig = -14; // GCLP_HICON
        private const int ClassIconSmall = -34; // GCLP_HICONSM

        private static readonly object Lock = new object();
        private static IntPtr _big;
        private static bool _loaded;
        private static IntPtr _small;

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern uint ExtractIconEx(string lpszFile, int nIconIndex, IntPtr[] phiconLarge, IntPtr[] phiconSmall, uint nIcons);

        [DllImport("user32.dll", EntryPoint = "GetClassLongPtrW")]
        private static extern IntPtr GetClassLongPtr64(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", EntryPoint = "GetClassLongW")]
        private static extern uint GetClassLong32(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", EntryPoint = "SetClassLongPtrW")]
        private static extern IntPtr SetClassLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

        [DllImport("user32.dll", EntryPoint = "SetClassLongW")]
        private static extern uint SetClassLong32(IntPtr hWnd, int nIndex, uint dwNewLong);

        /// <summary>
        /// Sets the class icon once the window has a handle.
        /// </summary>
        internal static void Attach(Window window)
        {
            window.SourceInitialized += (sender, e) => Apply(window);
        }

        /// <summary>
        /// Gets the big class icon of the window (for tests).
        /// </summary>
        internal static IntPtr GetClassIcon(Window window)
        {
            var handle = new WindowInteropHelper(window).Handle;

            return IntPtr.Size == 8 ? GetClassLongPtr64(handle, ClassIconBig) : new IntPtr(GetClassLong32(handle, ClassIconBig));
        }

        private static void Apply(Window window)
        {
            try
            {
                var handle = new WindowInteropHelper(window).Handle;

                if (handle == IntPtr.Zero)
                    return;

                LoadIcons();

                SetClassIcon(handle, ClassIconBig, _big);
                SetClassIcon(handle, ClassIconSmall, _small);
            }
            catch (Exception e)
            {
                Logger.Debug(e);
            }
        }

        /// <summary>
        /// Loads the app icon from the running executable once; the icons live as long as the app.
        /// </summary>
        private static void LoadIcons()
        {
            lock (Lock)
            {
                if (_loaded)
                    return;

                _loaded = true;

                string path;

                using (var process = Process.GetCurrentProcess())
                    path = process.MainModule.FileName;

                var big = new IntPtr[1];
                var small = new IntPtr[1];

                if (ExtractIconEx(path, 0, big, small, 1) == 0)
                    return;

                _big = big[0];
                _small = small[0];
            }
        }

        private static void SetClassIcon(IntPtr handle, int index, IntPtr icon)
        {
            if (icon == IntPtr.Zero)
                return;

            if (IntPtr.Size == 8)
                SetClassLongPtr64(handle, index, icon);
            else
                SetClassLong32(handle, index, unchecked((uint)icon.ToInt32()));
        }
    }
}
