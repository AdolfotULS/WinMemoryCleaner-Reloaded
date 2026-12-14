using Microsoft.Win32.SafeHandles;
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;

namespace WinMemoryCleaner
{
    /// <summary>
    /// Logger
    /// </summary>
    public static class Logger
    {
        #region Fields

        private static SafeFileHandle _consoleHandle;
        private static FileStream _consoleStream;
        private static StreamWriter _consoleWriter;
        private static Enums.Log.Levels _level = Enums.Log.Levels.Debug | Enums.Log.Levels.Information | Enums.Log.Levels.Warning | Enums.Log.Levels.Error;

        #endregion Fields

        #region Constructor

        /// <summary>
        /// Initializes the <see cref="Logger" /> class.
        /// </summary>
        static Logger()
        {
            try
            {
                Trace.AutoFlush = true;

                Trace.Listeners.Clear();
                Trace.Listeners.AddRange(new TraceListener[]
                {
                    new ConsoleTraceListener(false) { Name = Constants.App.Title },
                    new EventLogTraceListener(Constants.App.Title)
                });
            }
            catch
            {
                try
                {
                    if (Trace.Listeners.Count == 0)
                        Trace.Listeners.Add(new DefaultTraceListener() { Name = Constants.App.Title });
                }
                catch (Exception e)
                {
                    Event(e.GetMessage(), EventLogEntryType.Error);
                }
            }
        }

        /// <summary>
        /// Releases resources.
        /// Should be called during application shutdown if EnableConsoleOutput was called.
        /// </summary>
        internal static void Dispose()
        {
            if (_consoleWriter != null)
            {
                try
                {
                    _consoleWriter.Flush();
                }
                catch
                {
                    // ignored
                }

                try
                {
                    _consoleWriter.Close();
                }
                catch
                {
                    // ignored
                }

                _consoleWriter = null;
            }

            if (_consoleStream != null)
            {
                try
                {
                    _consoleStream.Close();
                }
                catch
                {
                    // ignored
                }

                _consoleStream = null;
            }

            if (_consoleHandle != null)
            {
                try
                {
                    _consoleHandle.Close();
                }
                catch
                {
                    // ignored
                }

                _consoleHandle = null;
            }
        }

        #endregion

        #region Properties

        /// <summary>
        /// Gets a value indicating whether console output is enabled.
        /// </summary>
        /// <value>
        ///   <c>true</c> if console output is enabled; otherwise, <c>false</c>.
        /// </value>
        private static bool IsConsoleEnabled { get { return _consoleWriter != null; } }

        private static bool IsDebugEnabled { get { return (_level & Enums.Log.Levels.Debug) != 0; } }

        private static bool IsErrorEnabled { get { return (_level & Enums.Log.Levels.Error) != 0; } }

        private static bool IsInformationEnabled { get { return (_level & Enums.Log.Levels.Information) != 0; } }

        private static bool IsWarningEnabled { get { return (_level & Enums.Log.Levels.Warning) != 0; } }

        /// <summary>
        /// Sets the log level.
        /// </summary>
        /// <value>
        /// The log level.
        /// </value>
        public static Enums.Log.Levels Level
        {
            get { return _level; }
            set
            {
                switch (value)
                {
                    case Enums.Log.Levels.Debug:
                        _level = Enums.Log.Levels.Debug | Enums.Log.Levels.Information | Enums.Log.Levels.Warning | Enums.Log.Levels.Error;
                        break;

                    case Enums.Log.Levels.Information:
                        _level = Enums.Log.Levels.Information | Enums.Log.Levels.Warning | Enums.Log.Levels.Error;
                        break;

                    case Enums.Log.Levels.Warning:
                        _level = Enums.Log.Levels.Warning | Enums.Log.Levels.Error;
                        break;

                    case Enums.Log.Levels.Error:
                        _level = Enums.Log.Levels.Error;
                        break;
                }
            }
        }

        #endregion Properties

        #region Methods

        /// <summary>
        /// Debug
        /// </summary>
        /// <param name="exception">Exception</param>
        /// <param name="message">Custom message about the Exception</param>
        /// <param name="method">Method</param>
        public static void Debug(Exception exception, string message = null, [CallerMemberName] string method = null)
        {
            Exception(Enums.Log.Levels.Debug, exception, message, method);
        }

        /// <summary>
        /// Debug
        /// </summary>
        /// <param name="message">Message</param>
        /// <param name="method">Method</param>
        public static void Debug(string message, [CallerMemberName] string method = null)
        {
            Log(new Log(Enums.Log.Levels.Debug, message, null, method));
        }

        /// <summary>
        /// Enables console output by attaching to the parent console process and redirecting standard output.
        /// This allows Console.WriteLine output to appear in the calling terminal (PowerShell/cmd).
        /// Typically called when the application is invoked with command-line arguments.
        /// This method is idempotent - calling it multiple times has no additional effect.
        /// </summary>
        public static void EnableConsoleOutput()
        {
            try
            {
                if (IsConsoleEnabled)
                    return;

                if (NativeMethods.AttachConsole(Constants.Windows.Console.AttachParentProcess))
                {
                    var stdHandle = NativeMethods.GetStdHandle(Constants.Windows.Console.StdOutputHandle);

                    if (stdHandle != IntPtr.Zero && stdHandle != new IntPtr(-1))
                    {
                        _consoleHandle = new SafeFileHandle(stdHandle, false);
                        _consoleStream = new FileStream(_consoleHandle, FileAccess.Write);
                        _consoleWriter = new StreamWriter(_consoleStream, Encoding.Default) { AutoFlush = true };

                        Console.SetOut(_consoleWriter);

                        Trace.Listeners.Clear();
                    }
                }
            }
            catch
            {
                // ignored
            }
        }

        /// <summary>
        /// Error
        /// </summary>
        /// <param name="exception">Exception</param>
        /// <param name="message">Custom message about the Exception</param>
        /// <param name="method">Method</param>
        public static void Error(Exception exception, string message = null, [CallerMemberName] string method = null)
        {
            Exception(Enums.Log.Levels.Error, exception, message, method);
        }

        /// <summary>
        /// Error
        /// </summary>
        /// <param name="message">Message</param>
        /// <param name="method">Method</param>
        public static void Error(string message, [CallerMemberName] string method = null)
        {
            Log(new Log(Enums.Log.Levels.Error, message, null, method));
        }

        /// <summary>
        /// Windows Event
        /// </summary>
        /// <param name="message">Message</param>
        /// <param name="type">Type</param>
        private static void Event(string message, EventLogEntryType type = EventLogEntryType.Information)
        {
            try
            {
                EventLog.WriteEntry(Constants.App.Title, message, type, type == EventLogEntryType.Error ? Constants.App.EventId.Error : type == EventLogEntryType.Warning ? Constants.App.EventId.Warning : Constants.App.EventId.Information);
            }
            catch
            {
                // ignored
            }
        }

        /// <summary>
        /// Exception
        /// </summary>
        /// <param name="level">The level.</param>
        /// <param name="exception">The exception.</param>
        /// <param name="message">The message.</param>
        /// <param name="method">The method.</param>
        private static void Exception(Enums.Log.Levels level, Exception exception, string message = null, [CallerMemberName] string method = null)
        {
            if (IsDebugEnabled)
            {
                try
                {
                    var stackTrace = new StackTrace(exception, true);
                    if (stackTrace != null && stackTrace.FrameCount > 0)
                    {
                        // Frame 0 is the throw site; the last frame is the outermost caller that caught it
                        var frame = stackTrace.GetFrame(0);

                        if (frame != null)
                        {
                            var methodBase = frame.GetMethod();

                            if (methodBase != null && methodBase.DeclaringType != null)
                                method = string.Format(Localizer.Culture, "{0}.{1}", methodBase.DeclaringType.Name, methodBase.Name);
                        }
                    }
                }
                catch
                {
                    // ignored
                }
            }

            if (string.IsNullOrWhiteSpace(message) && exception != null)
                message = exception.GetMessage();

            Log(new Log(level, message, null, method));
        }

        /// <summary>
        /// Determines whether the log level is enabled.
        /// </summary>
        /// <param name="level">The log level.</param>
        /// <returns><c>true</c> if messages of this level are written; otherwise, <c>false</c>.</returns>
        internal static bool IsEnabled(Enums.Log.Levels level)
        {
            switch (level)
            {
                case Enums.Log.Levels.Debug:
                    return IsDebugEnabled;

                case Enums.Log.Levels.Information:
                    return IsInformationEnabled;

                case Enums.Log.Levels.Warning:
                    return IsWarningEnabled;

                case Enums.Log.Levels.Error:
                    return IsErrorEnabled;

                default:
                    return false;
            }
        }

        /// <summary>
        /// Information
        /// </summary>
        /// <param name="message">Message</param>
        /// <param name="method">Method</param>
        public static void Information(string message, [CallerMemberName] string method = null)
        {
            Log(new Log(Enums.Log.Levels.Information, message, null, method));
        }

        /// <summary>
        /// Log
        /// </summary>
        /// <param name="log">The log.</param>
        public static void Log(Log log)
        {
            try
            {
                if (log == null)
                    throw new ArgumentNullException("log");

                if (!IsEnabled(log.Level))
                    return;

                var message = log.Message;

                if (IsConsoleEnabled && !string.IsNullOrEmpty(message))
                {
                    try
                    {
                        Console.WriteLine(message);
                    }
                    catch
                    {
                    }
                }

                message = Helper.Serialize(log, true);

                switch (log.Level)
                {
                    case Enums.Log.Levels.Debug:
                        Trace.WriteLine(message);
                        break;

                    case Enums.Log.Levels.Information:
                        TraceEvent(TraceEventType.Information, log.EventId, message);
                        break;

                    case Enums.Log.Levels.Warning:
                        TraceEvent(TraceEventType.Warning, log.EventId, message);
                        break;

                    case Enums.Log.Levels.Error:
                        TraceEvent(TraceEventType.Error, log.EventId, message);
                        break;
                }
            }
            catch (Exception e)
            {
                Event(string.Format(Localizer.Culture, Localizer.String.ErrorCanNotSaveLog, log != null ? log.Message : "NULL", e.GetMessage()), EventLogEntryType.Error);
            }
        }

        /// <summary>
        /// Writes an event with its ID to every trace listener, as Trace.TraceInformation does with ID 0.
        /// </summary>
        /// <param name="type">The event type.</param>
        /// <param name="id">The event ID.</param>
        /// <param name="message">The message.</param>
        private static void TraceEvent(TraceEventType type, int id, string message)
        {
            var cache = new TraceEventCache();

            lock (Trace.Listeners)
            {
                foreach (TraceListener listener in Trace.Listeners)
                {
                    listener.TraceEvent(cache, Constants.App.Title, type, id, message);

                    if (Trace.AutoFlush)
                        listener.Flush();
                }
            }
        }

        /// <summary>
        /// Warning
        /// </summary>
        /// <param name="message">Message</param>
        /// <param name="method">Method</param>
        public static void Warning(string message, [CallerMemberName] string method = null)
        {
            Log(new Log(Enums.Log.Levels.Warning, message, null, method));
        }
    }

    #endregion Methods
}
