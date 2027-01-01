using System;
using System.Collections.Generic;
using VioletToolBox.Core.Firehose;

namespace VioletToolBox.Tests.Firehose
{
    /// <summary>
    /// In-memory <see cref="IUsbTransport"/> for protocol tests: scripted device-to-host
    /// packets are dequeued on read, every host-to-device write is captured for assertion.
    /// </summary>
    internal sealed class FakeUsbTransport : IUsbTransport
    {
        public Queue<byte[]> Inbound { get; } = new();
        public List<byte[]> Outbound { get; } = new();
        public Func<byte[], byte[]?>? OnWrite { get; set; }
        public Exception? OpenException { get; set; }
        public ushort OpenedVendorId { get; private set; }
        public ushort OpenedProductId { get; private set; }
        public bool IsOpen { get; private set; }

        public void Open(ushort vendorId, ushort productId, string? serial, int timeoutMs)
        {
            if (OpenException != null) throw OpenException;
            OpenedVendorId = vendorId;
            OpenedProductId = productId;
            IsOpen = true;
        }

        public void Close() => IsOpen = false;

        public int ControlTransfer(byte requestType, byte request, ushort value, ushort index,
            byte[]? buffer, ushort length, int timeoutMs) => 0;

        public int BulkWrite(byte endpoint, byte[] buffer, int length, int timeoutMs)
        {
            var copy = buffer.AsSpan(0, length).ToArray();
            Outbound.Add(copy);
            var response = OnWrite?.Invoke(copy);
            if (response != null) Inbound.Enqueue(response);
            return length;
        }

        public int BulkRead(byte endpoint, byte[] buffer, int length, int timeoutMs)
        {
            if (Inbound.Count == 0) return 0;
            var next = Inbound.Dequeue();
            var count = Math.Min(length, next.Length);
            next.AsSpan(0, count).CopyTo(buffer);
            return count;
        }

        public void Dispose()
        {
        }
    }
}
