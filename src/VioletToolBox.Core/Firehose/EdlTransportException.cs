using System;

namespace VioletToolBox.Core.Firehose
{
    /// <summary>
    /// Unified exception for the native EDL transport layer. Messages are Chinese and
    /// actionable; the optional <see cref="Status"/> carries a protocol status code.
    /// </summary>
    public sealed class EdlTransportException : Exception
    {
        /// <summary>Protocol status code when the failure originates from a device response.</summary>
        public int? Status { get; }

        public EdlTransportException(string message)
            : base(message)
        {
        }

        public EdlTransportException(string message, Exception innerException)
            : base(message, innerException)
        {
        }

        public EdlTransportException(string message, int status)
            : base(message)
        {
            Status = status;
        }
    }
}
