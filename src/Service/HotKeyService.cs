#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;

namespace WinMemoryCleaner
{
    /// <summary>
    /// Hotkey Service
    /// </summary>
    /// <seealso cref="IDisposable" />
    public class HotkeyService : IHotkeyService
    {
        #region Fields

        // MOD_NOREPEAT: holding the keys down does not fire the hotkey repeatedly (Windows 7+; not supported on Vista)
        private const uint ModNoRepeat = 0x4000;

        // Max time a background caller waits for the UI thread to (un)register a hotkey, so a busy UI thread cannot hang it forever
        private static readonly TimeSpan OwnerThreadTimeout = TimeSpan.FromSeconds(5);

        private readonly bool _isSupported = Environment.OSVersion.Version.Major >= 6; // Minimum supported Windows Vista / Server 2003
        private readonly bool _isNoRepeatSupported = Environment.OSVersion.Version >= new Version(6, 1); // Windows 7
        private readonly Dictionary<Hotkey, Action> _registered = new Dictionary<Hotkey, Action>();

        // Hotkeys are bound to a message-only window owned by the UI thread. RegisterHotKey must be called on the
        // thread that owns the window, so every (un)registration is marshalled to that thread through its dispatcher.
        // This keeps WM_HOTKEY delivery working when Register is called from a background thread (e.g. after hibernation).
        private readonly Dispatcher? _dispatcher;
        private HotkeyWindow? _window;
        private bool _disposed;

        #endregion

        #region Constructors

        /// <summary>
        /// Initializes a new instance of the <see cref="HotkeyService" /> class.
        /// </summary>
        public HotkeyService()
        {
            if (!_isSupported)
                return;

            Keys = new List<Key>
            (
                Enum.GetValues(typeof(Key))
                    .Cast<Key>()
                    .Where(key => new Regex("^([A-Z]|F([1-9]|1[0-2]))$", RegexOptions.IgnoreCase) // (A-Z) (F1-F12)
                    .Match(key.ToString().ToUpper(Localizer.Culture)).Success)
            );

            Modifiers = new Dictionary<ModifierKeys, string>
            {
                { ModifierKeys.Control | ModifierKeys.Alt, "CTRL + ALT" },
                { ModifierKeys.Control | ModifierKeys.Shift, "CTRL + SHIFT" },
                { ModifierKeys.Alt | ModifierKeys.Shift, "SHIFT + ALT" }
            };

            _dispatcher = System.Windows.Application.Current != null ? System.Windows.Application.Current.Dispatcher : Dispatcher.CurrentDispatcher;

            RunOnOwnerThread(() =>
            {
                try
                {
                    _window = new HotkeyWindow(OnHotkeyMessage);
                }
                catch (Exception e)
                {
                    Logger.Debug(e);

                    // Fallback: thread-bound hotkeys delivered through the WPF message pump
                    _window = null;
                    ComponentDispatcher.ThreadPreprocessMessage += OnThreadPreprocessMessage;
                }

                return true;
            }, false);
        }

        #endregion

        #region IDisposable

        /// <summary>
        /// Performs application-defined tasks associated with freeing, releasing, or resetting unmanaged resources.
        /// </summary>
        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        /// <summary>
        /// Releases unmanaged and - optionally - managed resources.
        /// </summary>
        /// <param name="disposing"><c>true</c> to release both managed and unmanaged resources; <c>false</c> to release only unmanaged resources.</param>
        protected virtual void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_disposed)
                    return;

                _disposed = true;

                RunOnOwnerThread(() =>
                {
                    DisposeOnOwnerThread();
                    return true;
                }, false);
            }
        }

        /// <summary>
        /// Unregisters all hotkeys and releases the hotkey window. Runs on the thread that owns the window.
        /// </summary>
        private void DisposeOnOwnerThread()
        {
            try
            {
                var hotKeys = _registered.Keys.ToList();

                foreach (var hotKey in hotKeys)
                {
                    try
                    {
                        UnregisterOnOwnerThread(hotKey);
                    }
                    catch
                    {
                        // ignored
                    }
                }
            }
            catch
            {
                // ignored
            }

            try
            {
                ComponentDispatcher.ThreadPreprocessMessage -= OnThreadPreprocessMessage;
            }
            catch
            {
                // ignored
            }

            try
            {
                if (_window != null)
                {
                    _window.DestroyHandle();
                    _window = null;
                }
            }
            catch
            {
                // ignored
            }
        }

        #endregion

        #region Properties

        /// <summary>
        /// Gets the keys.
        /// </summary>
        /// <value>
        /// The keys.
        /// </value>
        public List<Key>? Keys { get; private set; }

        /// <summary>
        /// Gets the modifiers.
        /// </summary>
        /// <value>
        /// The modifiers.
        /// </value>
        public Dictionary<ModifierKeys, string>? Modifiers { get; private set; }

        #endregion

        #region Methods

        /// <summary>
        /// Called when the message pump receives a keyboard message.
        /// </summary>
        /// <param name="msg">The MSG.</param>
        /// <param name="handled">if set to <c>true</c> [handled].</param>
        private void OnThreadPreprocessMessage(ref MSG msg, ref bool handled)
        {
            if (msg.message != Constants.Windows.Keyboard.WmHotkey || msg.hwnd != IntPtr.Zero)
                return;

            OnHotkeyMessage(msg.lParam);
        }

        /// <summary>
        /// Handles a WM_HOTKEY message. Runs on the thread that owns the hotkey window.
        /// </summary>
        /// <param name="lParam">The message lParam (low word: modifiers, high word: virtual key).</param>
        private void OnHotkeyMessage(IntPtr lParam)
        {
            Action action;
            Hotkey? hotKey = null;

            try
            {
                var value = lParam.ToInt64();

                hotKey = new Hotkey
                (
                    key: KeyInterop.KeyFromVirtualKey((int)((value >> 16) & 0xFFFF)),
                    modifiers: (ModifierKeys)(value & 0xFFFF)
                );
            }
            catch (Exception e)
            {
                Logger.Debug(e);
            }

            if (hotKey != null && _registered.TryGetValue(hotKey, out action))
                action();
        }

        /// <summary>
        /// Runs a function on the thread that owns the hotkey window, waiting at most <see cref="OwnerThreadTimeout"/>.
        /// </summary>
        /// <param name="function">The function.</param>
        /// <param name="fallback">The value returned when the function could not run.</param>
        /// <returns>The function result, or <paramref name="fallback"/> if it could not run in time.</returns>
        private bool RunOnOwnerThread(Func<bool> function, bool fallback)
        {
            try
            {
                if (_dispatcher == null || _dispatcher.CheckAccess())
                    return function();

                if (_dispatcher.HasShutdownStarted || _dispatcher.HasShutdownFinished)
                    return fallback;

                var result = _dispatcher.Invoke(DispatcherPriority.Send, OwnerThreadTimeout, function);

                return result is bool ? (bool)result : fallback;
            }
            catch (Exception e)
            {
                Logger.Debug(e);
                return fallback;
            }
        }

        /// <summary>
        /// Registers the specified hotkey.
        /// </summary>
        /// <param name="hotkey">The hotkey.</param>
        /// <param name="action">The action.</param>
        /// <returns></returns>
        /// <remarks>Safe to call from any thread; the registration runs on the UI thread that owns the hotkey window.</remarks>
        public bool Register(Hotkey hotkey, Action action)
        {
            if (!_isSupported || _disposed || hotkey == null || action == null)
                return false;

            return RunOnOwnerThread(() =>
            {
                var result = false;

                try
                {
                    UnregisterOnOwnerThread(hotkey);

                    var modifiers = (uint)hotkey.Modifiers;

                    if (_isNoRepeatSupported)
                        modifiers |= ModNoRepeat;

                    result = NativeMethods.RegisterHotKey(GetWindowHandle(), hotkey.GetHashCode(), modifiers, (uint)KeyInterop.VirtualKeyFromKey(hotkey.Key));

                    // Only track hotkeys the OS accepted, so a failed registration is not reported as active
                    if (result)
                        _registered[hotkey] = action;
                }
                catch
                {
                    // ignored
                }

                return result;
            }, false);
        }

        /// <summary>
        /// Unregisters the specified hotkey.
        /// </summary>
        /// <param name="hotkey">The hotkey.</param>
        /// <returns></returns>
        /// <remarks>Safe to call from any thread; the unregistration runs on the UI thread that owns the hotkey window.</remarks>
        public bool Unregister(Hotkey hotkey)
        {
            if (!_isSupported || hotkey == null)
                return false;

            return RunOnOwnerThread(() => UnregisterOnOwnerThread(hotkey), false);
        }

        /// <summary>
        /// Unregisters the specified hotkey. Runs on the thread that owns the hotkey window.
        /// </summary>
        /// <param name="hotkey">The hotkey.</param>
        /// <returns></returns>
        private bool UnregisterOnOwnerThread(Hotkey hotkey)
        {
            var result = false;

            try
            {
                if (!_isSupported || hotkey == null)
                    return false;

                result = NativeMethods.UnregisterHotKey(GetWindowHandle(), hotkey.GetHashCode());

                _registered.Remove(hotkey);
            }
            catch
            {
                // ignored
            }

            return result;
        }

        /// <summary>
        /// Gets the hotkey window handle, or <see cref="IntPtr.Zero"/> (thread-bound hotkeys) when there is no window.
        /// </summary>
        private IntPtr GetWindowHandle()
        {
            return _window != null ? _window.Handle : IntPtr.Zero;
        }

        #endregion

        #region Classes

        /// <summary>
        /// Message-only window that receives WM_HOTKEY messages
        /// </summary>
        private sealed class HotkeyWindow : System.Windows.Forms.NativeWindow
        {
            private const int HwndMessage = -3; // HWND_MESSAGE

            private readonly Action<IntPtr> _onHotkey;

            /// <summary>
            /// Initializes a new instance of the <see cref="HotkeyWindow" /> class.
            /// </summary>
            /// <param name="onHotkey">Called with the message lParam when a hotkey is pressed.</param>
            public HotkeyWindow(Action<IntPtr> onHotkey)
            {
                _onHotkey = onHotkey;

                CreateHandle(new System.Windows.Forms.CreateParams { Parent = new IntPtr(HwndMessage) });
            }

            /// <summary>
            /// Invokes the default window procedure associated with this window.
            /// </summary>
            /// <param name="m">The message.</param>
            protected override void WndProc(ref System.Windows.Forms.Message m)
            {
                if (m.Msg == Constants.Windows.Keyboard.WmHotkey && _onHotkey != null)
                {
                    try
                    {
                        _onHotkey(m.LParam);
                    }
                    catch (Exception e)
                    {
                        Logger.Debug(e);
                    }

                    return;
                }

                base.WndProc(ref m);
            }
        }

        #endregion
    }
}