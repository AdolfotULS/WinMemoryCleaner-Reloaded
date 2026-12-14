using System;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace WinMemoryCleaner
{
    /// <summary>
    /// Log Item
    /// </summary>
    public class Log : IJsonSerializable
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="Log" /> class.
        /// </summary>
        /// <param name="level">The level.</param>
        /// <param name="method">The method.</param>
        /// <param name="message">The message.</param>
        /// <param name="data">The data.</param>
        /// <param name="timestamp">The timestamp.</param>
        /// <param name="eventId">The Windows Event Log ID; 0 uses the default ID of the level.</param>
        public Log(Enums.Log.Levels level, string message, ILogData data = null, [CallerMemberName] string method = null, DateTimeOffset? timestamp = null, int eventId = 0)
        {
            Data = data;
            EventId = eventId != 0 ? eventId : GetDefaultEventId(level);
            Level = level;
            Method = method;
            Message = message;
            Timestamp = timestamp ?? DateTimeOffset.Now;
        }

        /// <summary>
        /// Gets the data.
        /// </summary>
        /// <value>
        /// The data.
        /// </value>
        public ILogData Data { get; private set; }

        /// <summary>
        /// Gets the Windows Event Log ID.
        /// </summary>
        /// <value>
        /// The event ID.
        /// </value>
        public int EventId { get; private set; }

        /// <summary>
        /// Gets or sets the level.
        /// </summary>
        /// <value>
        /// The level.
        /// </value>
        public Enums.Log.Levels Level { get; private set; }

        /// <summary>
        /// Gets or sets the message.
        /// </summary>
        /// <value>
        /// The message.
        /// </value>
        public string Message { get; private set; }

        /// <summary>
        /// Gets or sets the method.
        /// </summary>
        /// <value>
        /// The method.
        /// </value>
        public string Method { get; private set; }

        /// <summary>
        /// Gets or sets the timestamp.
        /// </summary>
        /// <value>
        /// The timestamp.
        /// </value>
        public DateTimeOffset Timestamp { get; private set; }

        /// <summary>
        /// Gets the default Windows Event Log ID of a level.
        /// </summary>
        /// <param name="level">The level.</param>
        /// <returns>The event ID; 0 for debug messages, which are not written to the Event Log.</returns>
        internal static int GetDefaultEventId(Enums.Log.Levels level)
        {
            switch (level)
            {
                case Enums.Log.Levels.Information:
                    return Constants.App.EventId.Information;

                case Enums.Log.Levels.Warning:
                    return Constants.App.EventId.Warning;

                case Enums.Log.Levels.Error:
                    return Constants.App.EventId.Error;

                default:
                    return 0;
            }
        }

        /// <summary>
        /// Converts the log to a JSON-serializable object.
        /// </summary>
        /// <returns>An anonymous object ready for JSON serialization.</returns>
        public object ToJson()
        {
            var jsonSerializable = Data as IJsonSerializable;
            var data = jsonSerializable != null ? jsonSerializable.ToJson() : null;

            var level = Level.ToString();
            var timestamp = Timestamp.ToString("yyyy-MM-dd'T'HH:mm:ss.fffK", CultureInfo.InvariantCulture);

            return data == null
                ? new { timestamp, eventId = EventId, level, method = Method, message = Message, data = (object)null }
                : (object)new { timestamp, eventId = EventId, level, method = Method, message = Message, data };
        }

        /// <summary>
        /// Returns a human-readable string representation for debugging.
        /// </summary>
        /// <returns>A formatted string showing timestamp, level, and message.</returns>
        public override string ToString()
        {
            return string.Format(Localizer.Culture, "[{0}] {1}: {2}", Timestamp.ToString("HH:mm:ss", Localizer.Culture), Level, Message);
        }
    }
}
