using System;
using System.Collections.Generic;

namespace UnityRift.Tests
{
    // Routes UnityRift.Logger into a list for the duration of a using block.
    internal sealed class CapturingLogger : ILogger, IDisposable
    {
        private readonly ILogger _previous;
        public List<(LoggerEvent Level, string Message)> Messages { get; } = new List<(LoggerEvent, string)>();

        public CapturingLogger()
        {
            _previous = Logger.Default;
            Logger.Default = this;
        }

        public void Log(LoggerEvent loggerEvent, string message, bool ignoreLevel = false) => Messages.Add((loggerEvent, message));

        public void Dispose() => Logger.Default = _previous;
    }
}
