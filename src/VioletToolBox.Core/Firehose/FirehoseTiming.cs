namespace VioletToolBox.Core.Firehose
{
    /// <summary>
    /// Zero-length packet (ZLP) and bulk-transfer timing helpers for the Firehose channel.
    /// <para>
    /// ZLP convention: when a payload transfer ends on a bulk max-packet-size boundary, the
    /// host sends an empty packet so the target can detect the transfer end. The timeout
    /// reuses the already configured bulk transfer timeout; no fresh inter-packet delay is
    /// introduced.
    /// </para>
    /// NOTE: ZLP timing has not been calibrated against real hardware (未上机校准); the
    /// boundary rule and the reused bulk timeout are the only timing inputs here.
    /// </summary>
    public static class FirehoseTiming
    {
        /// <summary>Default bulk transfer timeout, matching the original transport constant.</summary>
        public const int DefaultTimeoutMs = 30000;

        /// <summary>
        /// True when a zero-length packet must follow a payload of the given length.
        /// A non-positive payload never triggers a ZLP.
        /// </summary>
        public static bool RequiresZeroLengthPacket(int payloadLength, int maxPacketSize)
        {
            if (payloadLength <= 0 || maxPacketSize <= 0) return false;
            return payloadLength % maxPacketSize == 0;
        }

        /// <summary>
        /// Timeout applied to the ZLP write. Reuses the caller's bulk timeout; no separate
        /// timing constant is invented without hardware calibration.
        /// </summary>
        public static int ZeroLengthPacketTimeoutMs(int bulkTimeoutMs) =>
            bulkTimeoutMs <= 0 ? DefaultTimeoutMs : bulkTimeoutMs;
    }
}
