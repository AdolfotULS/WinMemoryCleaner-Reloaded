#nullable enable
using System;
using System.Diagnostics;
using System.IO;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
#if NETFRAMEWORK
using System.Web.Script.Serialization;
#else
using System.Text.Json;
#endif

namespace RamSweep
{
    /// <summary>
    /// Helper
    /// </summary>
    public static class Helper
    {
        /// <summary>
        /// Deletes a file at the specified path if it exists.
        /// </summary>
        /// <param name="path">The full path to the file to delete.</param>
        /// <param name="throwOnException">If true, throws exceptions; otherwise, returns false on failure.</param>
        /// <returns>True if the file was successfully deleted; false if deletion failed or did not exist.</returns>
        public static bool DeleteFile(string path, bool throwOnException = false)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                    return true;
                }
            }
            catch
            {
                Logger.Debug("Failed to delete file: " + path);

                if (throwOnException)
                    throw;
            }

            return false;
        }

        /// <summary>
        /// Converts the specified JSON string to an object of type T
        /// </summary>
        /// <typeparam name="T"></typeparam>
        /// <param name="obj">The object.</param>
        /// <returns></returns>
        public static T Deserialize<T>(string obj)
        {
#if NETFRAMEWORK
            return new JavaScriptSerializer().Deserialize<T>(obj);
#else
            return JsonSerializer.Deserialize<T>(obj, JsonOptions)!;
#endif
        }

#if !NETFRAMEWORK
        // Like JavaScriptSerializer: case-insensitive names, and non-ASCII text (accents, other scripts) kept readable in the event log
        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.Create(System.Text.Unicode.UnicodeRanges.All),
            PropertyNameCaseInsensitive = true
        };
#endif

        /// <summary>
        /// Formats a minified JSON string into a pretty-printed format with proper indentation and line breaks.
        /// </summary>
        /// <param name="json">The minified JSON string to format.</param>
        /// <returns>A formatted JSON string with indentation and line breaks.</returns>
        public static string FormatJson(string json)
        {
            if (string.IsNullOrEmpty(json))
                return string.Empty;

            var sb = new StringBuilder(json.Length * 2);
            var indent = "  ";
            var level = 0;
            var inString = false;
            var escapeNext = false;

            for (var i = 0; i < json.Length; i++)
            {
                var c = json[i];

                if (escapeNext)
                {
                    sb.Append(c);
                    escapeNext = false;
                    continue;
                }

                if (c == '\\')
                {
                    sb.Append(c);
                    escapeNext = true;
                    continue;
                }

                if (c == '"')
                {
                    sb.Append(c);
                    inString = !inString;
                    continue;
                }

                if (inString)
                {
                    sb.Append(c);
                    continue;
                }

                switch (c)
                {
                    case '{':
                    case '[':
                        sb.Append(c);
                        sb.Append(Environment.NewLine);
                        level++;

                        for (var j = 0; j < level; j++)
                            sb.Append(indent);
                        break;

                    case '}':
                    case ']':
                        sb.Append(Environment.NewLine);
                        level--;
                        
                        for (var j = 0; j < level; j++)
                            sb.Append(indent);

                        sb.Append(c);
                        break;

                    case ',':
                        sb.Append(c);
                        sb.Append(Environment.NewLine);
                        
                        for (var j = 0; j < level; j++)
                            sb.Append(indent);
                        break;

                    case ':':
                        sb.Append(c);
                        sb.Append(' ');
                        break;

                    case ' ':
                    case '\t':
                    case '\r':
                    case '\n':
                        // Skip whitespace outside strings
                        break;

                    default:
                        sb.Append(c);
                        break;
                }
            }

            return sb.ToString();
        }

        /// <summary>
        /// Disposes every process in the collection. Each <see cref="Process" /> returned by
        /// GetProcesses/GetProcessesByName holds an OS handle until it is disposed.
        /// </summary>
        /// <param name="processes">The processes</param>
        public static void DisposeProcesses(System.Collections.Generic.IEnumerable<Process> processes)
        {
            if (processes == null)
                return;

            foreach (var process in processes)
            {
                if (process == null)
                    continue;

                try
                {
                    process.Dispose();
                }
                catch
                {
                    // ignored
                }
            }
        }

        /// <summary>
        /// Returns the executable application's path
        /// </summary>
        public static string GetExecutablePath()
        {
            try
            {
                string path;

                using (var process = Process.GetCurrentProcess())
                using (var module = process.MainModule)
                    path = module.FileName;

                if (!string.IsNullOrEmpty(path) && File.Exists(path))
                    return path;
            }
            catch 
            {
                // ignored
            }

            try
            {
                var entry = Assembly.GetEntryAssembly();

                if (entry != null && !string.IsNullOrEmpty(entry.Location))
                    return entry.Location;
            }
            catch
            {
                // ignored
            }

            return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, AppDomain.CurrentDomain.FriendlyName);
        }

        /// <summary>
        /// Gets the absolute path of an executable in the Windows system directory, so the elevated app never resolves it from its own folder.
        /// </summary>
        /// <param name="fileName">The executable file name (e.g. "cmd.exe").</param>
        /// <returns>The absolute path.</returns>
        internal static string GetSystemExecutablePath(string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName))
                throw new ArgumentNullException("fileName");

            if (!string.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal))
                throw new ArgumentException("Expected a file name without a directory.", "fileName");

            return Path.Combine(Environment.SystemDirectory, fileName);
        }

        /// <summary>
        /// Gets the application's assembly version
        /// </summary>
        public static Version GetVersion()
        {
            try
            {
                return (Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly()).GetName().Version ?? new Version(0, 0, 0, 0);
            }
            catch
            {
                return new Version(0, 0, 0, 0);
            }
        }

        /// <summary>
        /// Determines if the current Windows version supports updates via GitHub TLS/SNI.
        /// Returns false for legacy Windows versions (XP/2003) that cannot reach GitHub.
        /// </summary>
        /// <returns>True if updates are supported; otherwise, false.</returns>
        public static bool IsAutoUpdateSupported
        {
            get
            {
                try
                {
                    var os = Environment.OSVersion;

                    if (os.Version != null && os.Version.Major < 6)
                        return false; // Windows XP/2003 and earlier
                }
                catch
                {
                }

                return true;
            }
        }

        /// <summary>
        /// Gets the string name of a property or field.
        /// </summary>
        /// <typeparam name="T">The type of the member.</typeparam>
        /// <param name="expression">A lambda expression that accesses the member.</param>
        /// <returns>The string name of the member.</returns>
        public static string NameOf<T>(Expression<Func<T>> expression)
        {
            if (expression == null)
                throw new ArgumentNullException("expression");

            if (expression.Body is not MemberExpression memberExpression)
                throw new ArgumentException("Expression must be a simple member access (e.g., () => myObject.MyProperty).");

            return memberExpression.Member.Name;
        }

        /// <summary>
        /// Reads the embedded resource.
        /// </summary>
        /// <param name="name">Name of the resource.</param>
        /// <returns></returns>
        public static T ReadEmbeddedResource<T>(string name)
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name);
            using var reader = new StreamReader(stream);
            return Deserialize<T>(reader.ReadToEnd());
        }

        /// <summary>
        /// Converts the specified object to a JSON string
        /// </summary>
        /// <param name="obj">The object to serialize.</param>
        /// <param name="minified">If true, produces compact JSON without formatting; otherwise, formats with indentation for readability. Default is false.</param>
        /// <returns>A JSON string representation of the object.</returns>
        public static string Serialize(IJsonSerializable obj, bool minified = false)
        {
            if (obj == null)
                throw new ArgumentNullException("obj");

#if NETFRAMEWORK
            var json = new JavaScriptSerializer().Serialize(obj.ToJson());
#else
            var json = JsonSerializer.Serialize(obj.ToJson(), JsonOptions);
#endif

            return minified ? json : FormatJson(json);
        }

        /// <summary>
        /// Enables or disables the Windows efficiency mode (EcoQoS power throttling) for the current process.
        /// No-op on Windows versions without SetProcessInformation (before Windows 8) or power throttling (before Windows 10 1709).
        /// </summary>
        /// <param name="enabled">If true, the process runs on EcoQoS; if false, it explicitly opts out of execution speed throttling.</param>
        /// <returns>True if the setting was applied; otherwise, false.</returns>
        public static bool SetEfficiencyMode(bool enabled)
        {
            // Never re-enable it while an optimization is running (SetPriority runs periodically on other threads)
            if (enabled && System.Threading.Volatile.Read(ref _efficiencyModeSuspensions) > 0)
                return false;

            try
            {
                var state = new NativeMethods.ProcessPowerThrottlingState
                {
                    Version = Constants.Windows.PowerThrottling.CurrentVersion,
                    ControlMask = Constants.Windows.PowerThrottling.ExecutionSpeed,
                    StateMask = enabled ? Constants.Windows.PowerThrottling.ExecutionSpeed : 0
                };

                using (var process = Process.GetCurrentProcess())
                    return NativeMethods.SetProcessInformation(process.Handle, Constants.Windows.PowerThrottling.ProcessPowerThrottling, ref state, System.Runtime.InteropServices.Marshal.SizeOf(typeof(NativeMethods.ProcessPowerThrottlingState)));
            }
            catch (EntryPointNotFoundException)
            {
                // Windows 7 and earlier
            }
            catch (DllNotFoundException)
            {
                // ignored
            }
            catch (Exception e)
            {
                Logger.Debug("Failed to set efficiency mode: " + e.GetMessage());
            }

            return false;
        }

        private static int _efficiencyModeSuspensions;

        /// <summary>
        /// Disables the efficiency mode (EcoQoS) until the returned object is disposed, so an optimization is not throttled.
        /// While suspended, <see cref="SetEfficiencyMode" /> ignores requests to enable it.
        /// </summary>
        /// <returns>An object that ends the suspension when disposed. It does not re-enable the efficiency mode by itself.</returns>
        public static IDisposable SuspendEfficiencyMode()
        {
            System.Threading.Interlocked.Increment(ref _efficiencyModeSuspensions);

            SetEfficiencyMode(false);

            return new EfficiencyModeSuspension();
        }

        private sealed class EfficiencyModeSuspension : IDisposable
        {
            private int _disposed;

            public void Dispose()
            {
                if (System.Threading.Interlocked.Exchange(ref _disposed, 1) == 0)
                    System.Threading.Interlocked.Decrement(ref _efficiencyModeSuspensions);
            }
        }

        /// <summary>
        /// Creates or deletes the Start Menu shortcut based on the specified flag.
        /// </summary>
        /// <param name="create">If true, creates the shortcut; if false, deletes it.</param>
        public static void StartMenuShortcut(bool create)
        {
            try
            {
                var shortcutPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), Constants.App.Shortcut);

                if (create)
                {
                    var link = (ShellInterop.IShellLink)new ShellInterop.ShellLink();

                    try
                    {
                        link.SetDescription(Constants.App.Title);
                        link.SetPath(App.Path);
                        link.SetWorkingDirectory(Path.GetDirectoryName(App.Path));

                        ((IPersistFile)link).Save(shortcutPath, false);
                    }
                    finally
                    {
                        System.Runtime.InteropServices.Marshal.ReleaseComObject(link);
                    }
                }
                else
                    DeleteFile(shortcutPath);
            }
            catch (Exception e)
            {
                Logger.Debug("Failed to " + (create ? "create" : "delete") + " Start Menu shortcut: " + e.GetMessage());
            }
        }

        /// <summary>
        /// Converts to hexcode.
        /// </summary>
        /// <param name="red">The red.</param>
        /// <param name="green">The green.</param>
        /// <param name="blue">The blue.</param>
        /// <param name="alpha">The alpha.</param>
        /// <returns></returns>
        public static string ToHexCode(byte red, byte green, byte blue, byte? alpha = null)
        {
            if (alpha != null)
                return string.Format(Localizer.Culture, "#{0:X2}{1:X2}{2:X2}{3:X2}", alpha, red, green, blue);

            return string.Format(Localizer.Culture, "#{0:X2}{1:X2}{2:X2}", red, green, blue);
        }
    }
}