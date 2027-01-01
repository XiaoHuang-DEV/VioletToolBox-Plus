using System;

namespace VioletToolBox.Core.Firehose
{
    /// <summary>
    /// Abstraction over the USB bulk/control channel used by the Sahara and Firehose
    /// protocols. The real implementation talks to libusb; tests inject an in-memory fake
    /// so the state machines can be exercised without a physical device.
    /// </summary>
    public interface IUsbTransport : IDisposable
    {
        /// <summary>True when a device is currently open.</summary>
        bool IsOpen { get; }

        /// <summary>
        /// Opens the device matching the given VID/PID and optional serial number.
        /// </summary>
        /// <exception cref="EdlTransportException">The device is missing or cannot be claimed.</exception>
        void Open(ushort vendorId, ushort productId, string? serial, int timeoutMs);

        /// <summary>Closes the device and releases the claimed interface.</summary>
        void Close();

        /// <summary>
        /// Issues a libusb control transfer. Returns the number of bytes transferred.
        /// </summary>
        int ControlTransfer(byte requestType, byte request, ushort value, ushort index,
            byte[]? buffer, ushort length, int timeoutMs);

        /// <summary>Writes <paramref name="buffer"/> to the given bulk OUT endpoint.</summary>
        /// <returns>Number of bytes written.</returns>
        int BulkWrite(byte endpoint, byte[] buffer, int length, int timeoutMs);

        /// <summary>Reads up to <paramref name="length"/> bytes from the given bulk IN endpoint.</summary>
        /// <returns>Number of bytes read.</returns>
        int BulkRead(byte endpoint, byte[] buffer, int length, int timeoutMs);
    }
}
