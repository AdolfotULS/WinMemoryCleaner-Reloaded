#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;

namespace RamSweep
{
    /// <summary>
    /// Processes an automatic optimization leaves untouched: the apps in use. Matched by ID (computed in the app) or by name
    /// (published by the app for the Windows service, which runs in session 0 and cannot see the user's windows).
    /// </summary>
    internal sealed class ProtectedProcesses
    {
        public static readonly ProtectedProcesses None = new ProtectedProcesses(new HashSet<int>(), new HashSet<string>(StringComparer.OrdinalIgnoreCase));

        public ProtectedProcesses(ISet<int> ids, ISet<string> names)
        {
            Ids = ids;
            Names = names;
        }

        public ISet<int> Ids { get; }

        public ISet<string> Names { get; }

        public bool Contains(ProcessEntry process)
        {
            return Ids.Contains(process.Id) || Names.Contains(process.Name);
        }
    }

    /// <summary>
    /// Finds the apps in use: the foreground app, apps with a visible window, apps playing audio, apps used in the last minutes,
    /// their parents and their same-name children (e.g. the tabs of a browser). Every Win32/COM call fails silently.
    /// </summary>
    internal static class ProcessProtection
    {
        /// <summary>
        /// How far up the parent chain of an app in use the protection goes.
        /// </summary>
        internal const int MaxParentLevels = 8;

        /// <summary>
        /// An app that was in the foreground within this time is still in use.
        /// </summary>
        internal static readonly TimeSpan RecentForegroundWindow = TimeSpan.FromMinutes(2);

        private const string ApplicationFrameWindowClass = "ApplicationFrameWindow";
        private const int DwmwaCloaked = 14; // DWMWA_CLOAKED (Windows 8+): hidden by the shell, e.g. on another virtual desktop

        /// <summary>
        /// Expands the processes in use with their parent chain (up to <see cref="MaxParentLevels" /> levels, same session only,
        /// stopping at a reused parent ID) and their same-name descendants.
        /// </summary>
        /// <param name="seeds">The IDs of the processes in use.</param>
        /// <param name="processes">The running processes.</param>
        /// <returns>The protected process IDs.</returns>
        internal static HashSet<int> Expand(IEnumerable<int> seeds, IList<ProcessEntry> processes)
        {
            var byId = new Dictionary<int, ProcessEntry>();

            foreach (var process in processes)
            {
                if (!byId.ContainsKey(process.Id))
                    byId.Add(process.Id, process);
            }

            var children = processes.Where(process => process.ParentId != process.Id).ToLookup(process => process.ParentId);
            var protectedIds = new HashSet<int>();

            foreach (var seed in seeds)
            {
                if (seed <= 0 || IsSystemProcessId(seed) || !protectedIds.Add(seed))
                    continue;

                ProcessEntry? current;

                if (!byId.TryGetValue(seed, out current))
                    continue;

                for (var level = 0; level < MaxParentLevels; level++)
                {
                    ProcessEntry? parent;

                    if (current.ParentId <= 0 || current.ParentId == current.Id || IsSystemProcessId(current.ParentId) || !byId.TryGetValue(current.ParentId, out parent))
                        break;

                    // Services and other sessions are not part of what the user is using
                    if (parent.SessionId != current.SessionId)
                        break;

                    // A parent that started after its child is a reused ID, not the real parent
                    if (current.CreateTime > 0 && parent.CreateTime > current.CreateTime)
                        break;

                    protectedIds.Add(parent.Id);
                    current = parent;
                }
            }

            // Same-name descendants (browser tabs, Electron helpers...)
            var queue = new Queue<int>(protectedIds);

            while (queue.Count > 0)
            {
                ProcessEntry? process;

                if (!byId.TryGetValue(queue.Dequeue(), out process))
                    continue;

                foreach (var child in children[process.Id])
                {
                    if (!string.Equals(child.Name, process.Name, StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (process.CreateTime > 0 && child.CreateTime > 0 && child.CreateTime < process.CreateTime)
                        continue;

                    if (protectedIds.Add(child.Id))
                        queue.Enqueue(child.Id);
                }
            }

            return protectedIds;
        }

        /// <summary>
        /// Gets the processes protected for an automatic optimization: the apps in use found here (none in the service) and the
        /// names the app published (<see cref="OptimizationPolicy.PublishUserBusy" />), used by the service.
        /// </summary>
        /// <param name="processes">The running processes.</param>
        /// <returns>The protected processes.</returns>
        public static ProtectedProcesses GetProtectedProcesses(IList<ProcessEntry> processes)
        {
            var ids = GetInUseProcessIds(processes, ProcessActivityTracker.Current, DateTime.UtcNow);
            var names = new HashSet<string>(OptimizationPolicy.GetPublishedProtectedProcessNames(), StringComparer.OrdinalIgnoreCase);

            return new ProtectedProcesses(ids, names);
        }

        /// <summary>
        /// Gets the IDs of the apps in use (see <see cref="Expand" />).
        /// </summary>
        /// <param name="processes">The running processes.</param>
        /// <param name="tracker">The tracker with the foreground history.</param>
        /// <param name="now">The current time (UTC).</param>
        public static HashSet<int> GetInUseProcessIds(IList<ProcessEntry> processes, ProcessActivityTracker tracker, DateTime now)
        {
            var seeds = new HashSet<int>();

            seeds.UnionWith(GetForegroundProcessIds());
            seeds.UnionWith(GetVisibleWindowProcessIds());
            seeds.UnionWith(AudioSessions.GetActiveProcessIds());

            // Recently in the foreground: matched by ID and start time, so a reused ID is not protected
            var recent = new HashSet<ProcessKey>(tracker.GetRecentForeground(now, RecentForegroundWindow));

            foreach (var process in processes)
            {
                if (recent.Contains(process.Key))
                    seeds.Add(process.Id);
            }

            return Expand(seeds, processes);
        }

        /// <summary>
        /// Gets the processes that own the foreground window. For a packaged (UWP) app the top-level window belongs to
        /// ApplicationFrameHost and the app owns a child window, so the owners of its child windows are included.
        /// </summary>
        /// <returns>The process IDs; empty when there is no foreground window (always in the service).</returns>
        public static HashSet<int> GetForegroundProcessIds()
        {
            try
            {
                var window = NativeMethods.GetForegroundWindow();

                if (window != IntPtr.Zero)
                    return GetWindowProcessIds(window);
            }
            catch (Exception e)
            {
                Logger.Debug(e);
            }

            return new HashSet<int>();
        }

        /// <summary>
        /// Determines whether a window class is the frame ApplicationFrameHost draws around packaged (UWP) apps.
        /// </summary>
        /// <param name="className">The window class name.</param>
        internal static bool IsApplicationFrameWindow(string? className)
        {
            return string.Equals(className, ApplicationFrameWindowClass, StringComparison.Ordinal);
        }

        /// <summary>
        /// Resolves the session whose processes automatic optimizations trim.
        /// </summary>
        /// <param name="currentSessionId">The session of this process (0 in the service).</param>
        /// <param name="publishedSessionId">The session the app published for the service; <c>null</c> when missing or expired.</param>
        /// <param name="consoleSessionId">The session at the physical console (0xFFFFFFFF when there is none).</param>
        /// <returns>The session ID; -1 when unknown (then every interactive session counts as another user's).</returns>
        internal static int ResolveOwnSessionId(int currentSessionId, int? publishedSessionId, uint consoleSessionId)
        {
            if (currentSessionId > 0)
                return currentSessionId;

            if (publishedSessionId.HasValue && publishedSessionId.Value > 0)
                return publishedSessionId.Value;

            return consoleSessionId == uint.MaxValue || consoleSessionId > int.MaxValue ? -1 : (int)consoleSessionId;
        }

        /// <summary>
        /// Gets the session whose processes automatic optimizations trim: the session of this process, or for the service
        /// (session 0) the session of the app (published with the apps in use), else the session at the physical console.
        /// </summary>
        /// <returns>The session ID; -1 when unknown (then every interactive session counts as another user's).</returns>
        public static int GetOwnSessionId()
        {
            try
            {
                int currentSessionId;

                using (var current = Process.GetCurrentProcess())
                    currentSessionId = current.SessionId;

                if (currentSessionId > 0)
                    return currentSessionId;

                return ResolveOwnSessionId(currentSessionId, OptimizationPolicy.GetPublishedSessionId(), NativeMethods.WTSGetActiveConsoleSessionId());
            }
            catch (Exception e)
            {
                Logger.Debug(e);
                return -1;
            }
        }

        /// <summary>
        /// Gets the process that owns a window and, for an ApplicationFrameWindow, the processes that own its child windows.
        /// </summary>
        /// <param name="window">The top-level window.</param>
        /// <returns>The process IDs (empty on error).</returns>
        private static HashSet<int> GetWindowProcessIds(IntPtr window)
        {
            var processIds = new HashSet<int>();

            try
            {
                int processId;

                NativeMethods.GetWindowThreadProcessId(window, out processId);

                if (processId > 0)
                    processIds.Add(processId);

                if (!IsApplicationFrameWindow(GetClassName(window)))
                    return processIds;

                NativeMethods.EnumWindowsProc callback = (child, parameter) =>
                {
                    try
                    {
                        int childProcessId;

                        NativeMethods.GetWindowThreadProcessId(child, out childProcessId);

                        if (childProcessId > 0)
                            processIds.Add(childProcessId);
                    }
                    catch (Exception e)
                    {
                        Logger.Debug(e);
                    }

                    return true;
                };

                NativeMethods.EnumChildWindows(window, callback, IntPtr.Zero);

                GC.KeepAlive(callback);
            }
            catch (Exception e)
            {
                Logger.Debug(e);
            }

            return processIds;
        }

        private static string? GetClassName(IntPtr window)
        {
            try
            {
                var className = new System.Text.StringBuilder(256);

                return NativeMethods.GetClassName(window, className, className.Capacity) > 0 ? className.ToString() : null;
            }
            catch (Exception e)
            {
                Logger.Debug(e);
                return null;
            }
        }

        /// <summary>
        /// Gets the processes that own a visible, not minimized and not cloaked top-level window.
        /// </summary>
        /// <returns>The process IDs (empty on error).</returns>
        public static HashSet<int> GetVisibleWindowProcessIds()
        {
            var processIds = new HashSet<int>();

            try
            {
                NativeMethods.EnumWindowsProc callback = (window, parameter) =>
                {
                    try
                    {
                        if (!NativeMethods.IsWindowVisible(window) || NativeMethods.IsIconic(window) || IsCloaked(window))
                            return true;

                        processIds.UnionWith(GetWindowProcessIds(window));
                    }
                    catch (Exception e)
                    {
                        Logger.Debug(e);
                    }

                    return true;
                };

                NativeMethods.EnumWindows(callback, IntPtr.Zero);

                GC.KeepAlive(callback);
            }
            catch (Exception e)
            {
                Logger.Debug(e);
            }

            return processIds;
        }

        private static bool IsCloaked(IntPtr window)
        {
            try
            {
                int cloaked;

                // Fails before Windows 8 (no cloaking) or without DWM: not cloaked
                return NativeMethods.DwmGetWindowAttribute(window, DwmwaCloaked, out cloaked, sizeof(int)) == 0 && cloaked != 0;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool IsSystemProcessId(int processId)
        {
            return processId == 0 || processId == 4;
        }

        /// <summary>
        /// Processes with an active audio session on any active playback device (Core Audio, Windows Vista+).
        /// </summary>
        private static class AudioSessions
        {
            private const int AudioSessionStateActive = 1;
            private const int ClsCtxAll = 0x17; // CLSCTX_ALL
            private const int DeviceStateActive = 1; // DEVICE_STATE_ACTIVE
            private const int ERender = 0; // EDataFlow.eRender

            private static readonly Guid AudioSessionManager2Id = new Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");

            /// <summary>
            /// Gets the processes with an active audio session.
            /// </summary>
            /// <returns>The process IDs; empty on any error.</returns>
            public static HashSet<int> GetActiveProcessIds()
            {
                var processIds = new HashSet<int>();
                var comObjects = new List<object>();

                try
                {
                    // Windows Vista or later
                    if (Environment.OSVersion.Version.Major < 6)
                        return processIds;

                    var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
                    comObjects.Add(enumerator);

                    IMMDeviceCollection devices;

                    if (enumerator.EnumAudioEndpoints(ERender, DeviceStateActive, out devices) != 0 || devices == null)
                        return processIds;

                    comObjects.Add(devices);

                    uint deviceCount;

                    if (devices.GetCount(out deviceCount) != 0)
                        return processIds;

                    for (uint d = 0; d < deviceCount; d++)
                    {
                        try
                        {
                            IMMDevice device;

                            if (devices.Item(d, out device) != 0 || device == null)
                                continue;

                            comObjects.Add(device);

                            var iid = AudioSessionManager2Id;
                            object managerObject;

                            if (device.Activate(ref iid, ClsCtxAll, IntPtr.Zero, out managerObject) != 0 || managerObject == null)
                                continue;

                            comObjects.Add(managerObject);

                            var manager = (IAudioSessionManager2)managerObject;
                            IAudioSessionEnumerator sessions;

                            if (manager.GetSessionEnumerator(out sessions) != 0 || sessions == null)
                                continue;

                            comObjects.Add(sessions);

                            int sessionCount;

                            if (sessions.GetCount(out sessionCount) != 0)
                                continue;

                            for (var s = 0; s < sessionCount; s++)
                            {
                                object sessionObject;

                                if (sessions.GetSession(s, out sessionObject) != 0 || sessionObject == null)
                                    continue;

                                comObjects.Add(sessionObject);

                                var session = sessionObject as IAudioSessionControl2;
                                int state;
                                uint processId;

                                if (session == null || session.GetState(out state) != 0 || state != AudioSessionStateActive)
                                    continue;

                                // 0 is the system sounds session
                                if (session.GetProcessId(out processId) >= 0 && processId > 0 && processId <= int.MaxValue)
                                    processIds.Add((int)processId);
                            }
                        }
                        catch (Exception e)
                        {
                            Logger.Debug(e);
                        }
                    }
                }
                catch (Exception e)
                {
                    Logger.Debug(e);
                    processIds.Clear();
                }
                finally
                {
                    foreach (var comObject in comObjects)
                    {
                        try
                        {
                            if (Marshal.IsComObject(comObject))
                                Marshal.ReleaseComObject(comObject);
                        }
                        catch (Exception)
                        {
                            // ignored
                        }
                    }
                }

                return processIds;
            }

            // The interfaces declare every method of their vtable in order; only the ones used here have real signatures

            [ComImport]
            [Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
            private class MMDeviceEnumeratorComObject
            {
            }

            [ComImport]
            [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
            [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
            private interface IMMDeviceEnumerator
            {
                [PreserveSig]
                int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
            }

            [ComImport]
            [Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E")]
            [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
            private interface IMMDeviceCollection
            {
                [PreserveSig]
                int GetCount(out uint count);

                [PreserveSig]
                int Item(uint index, out IMMDevice device);
            }

            [ComImport]
            [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
            [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
            private interface IMMDevice
            {
                [PreserveSig]
                int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
            }

            [ComImport]
            [Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F")]
            [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
            private interface IAudioSessionManager2
            {
                // IAudioSessionManager
                [PreserveSig]
                int GetAudioSessionControl(IntPtr audioSessionGuid, int streamFlags, out IntPtr sessionControl);

                [PreserveSig]
                int GetSimpleAudioVolume(IntPtr audioSessionGuid, int streamFlags, out IntPtr audioVolume);

                // IAudioSessionManager2
                [PreserveSig]
                int GetSessionEnumerator(out IAudioSessionEnumerator sessionEnumerator);
            }

            [ComImport]
            [Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8")]
            [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
            private interface IAudioSessionEnumerator
            {
                [PreserveSig]
                int GetCount(out int sessionCount);

                [PreserveSig]
                int GetSession(int sessionIndex, [MarshalAs(UnmanagedType.IUnknown)] out object session);
            }

            [ComImport]
            [Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D")]
            [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
            private interface IAudioSessionControl2
            {
                // IAudioSessionControl
                [PreserveSig]
                int GetState(out int state);

                [PreserveSig]
                int GetDisplayName(out IntPtr name);

                [PreserveSig]
                int SetDisplayName(IntPtr value, IntPtr eventContext);

                [PreserveSig]
                int GetIconPath(out IntPtr path);

                [PreserveSig]
                int SetIconPath(IntPtr value, IntPtr eventContext);

                [PreserveSig]
                int GetGroupingParam(out Guid groupingParam);

                [PreserveSig]
                int SetGroupingParam(ref Guid groupingParam, IntPtr eventContext);

                [PreserveSig]
                int RegisterAudioSessionNotification(IntPtr client);

                [PreserveSig]
                int UnregisterAudioSessionNotification(IntPtr client);

                // IAudioSessionControl2
                [PreserveSig]
                int GetSessionIdentifier(out IntPtr identifier);

                [PreserveSig]
                int GetSessionInstanceIdentifier(out IntPtr identifier);

                [PreserveSig]
                int GetProcessId(out uint processId);
            }
        }
    }
}
