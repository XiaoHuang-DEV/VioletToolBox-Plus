using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using VioletToolBox.Core.Firehose;
using Xunit;

namespace VioletToolBox.Tests.Firehose
{
    public sealed class EdlProtoTransportOptionsTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "violet_opts_" + Guid.NewGuid().ToString("N"));

        public EdlProtoTransportOptionsTests() => Directory.CreateDirectory(_dir);

        private sealed class RecordingFake : IUsbTransport
        {
            public Queue<byte[]> Inbound { get; } = new();
            public List<(byte Endpoint, byte[] Data)> Outbound { get; } = new();
            public bool IsOpen { get; private set; }

            public void Open(ushort vendorId, ushort productId, string? serial, int timeoutMs) => IsOpen = true;
            public void Close() => IsOpen = false;
            public int ControlTransfer(byte requestType, byte request, ushort value, ushort index,
                byte[]? buffer, ushort length, int timeoutMs) => 0;

            public int BulkWrite(byte endpoint, byte[] buffer, int length, int timeoutMs)
            {
                Outbound.Add((endpoint, buffer.AsSpan(0, length).ToArray()));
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

        private static byte[] MakeDevicePacket(uint command, byte[] payload)
        {
            var packet = new byte[SaharaProtocol.HeaderSize + payload.Length];
            BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(0), command);
            BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(4), (uint)packet.Length);
            payload.CopyTo(packet.AsSpan(SaharaProtocol.HeaderSize));
            return packet;
        }

        private static byte[] HelloPacket()
        {
            var payload = new byte[40];
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(0), 2);
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(4), 1);
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(8), 0x10000);
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(12), SaharaProtocol.ModeImageTxPending);
            return MakeDevicePacket(SaharaProtocol.CommandHello, payload);
        }

        private static byte[] EndOfImagePacket(uint imageId, uint status)
        {
            var payload = new byte[8];
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(0), imageId);
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(4), status);
            return MakeDevicePacket(SaharaProtocol.CommandEndOfImage, payload);
        }

        private static byte[] DoneResponsePacket(uint status)
        {
            var payload = new byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(0), status);
            return MakeDevicePacket(SaharaProtocol.CommandDoneResponse, payload);
        }

        private RecordingFake Connect(EdlTransport transport, RecordingFake fake)
        {
            fake.Inbound.Enqueue(HelloPacket());
            fake.Inbound.Enqueue(EndOfImagePacket(13, SaharaProtocol.StatusSuccess));
            fake.Inbound.Enqueue(DoneResponsePacket(SaharaProtocol.DoneStatusComplete));
            var programmer = Path.Combine(_dir, "programmer.bin");
            File.WriteAllBytes(programmer, new byte[64]);
            transport.EnterFirehoseAsync(programmer, CancellationToken.None).GetAwaiter().GetResult();
            return fake;
        }

        [Fact]
        public void DefaultEndpointsMatchOriginal9008Layout()
        {
            var options = new EdlTransportOptions();
            Assert.Equal(EdlTransport.DefaultBulkInEndpoint, options.BulkInEndpoint);
            Assert.Equal(EdlTransport.DefaultBulkOutEndpoint, options.BulkOutEndpoint);
            Assert.Equal(0x81, options.BulkInEndpoint);
            Assert.Equal(0x01, options.BulkOutEndpoint);
        }

        [Fact]
        public async Task CustomEndpointsAreUsedOnBulkWrite()
        {
            var fake = new RecordingFake();
            var transport = new EdlTransport(fake, null,
                new EdlTransportOptions(BulkInEndpoint: 0x82, BulkOutEndpoint: 0x02));
            Connect(transport, fake);
            fake.Inbound.Enqueue(Encoding.UTF8.GetBytes("<response value=\"ACK\" />"));

            await transport.SendXmlAsync("<data><verify value=\"ping\" /></data>", CancellationToken.None);

            Assert.Contains(fake.Outbound, entry => entry.Endpoint == 0x02);
            Assert.DoesNotContain(fake.Outbound, entry => entry.Endpoint == 0x01);
        }

        [Fact]
        public async Task ZlpAwareHostSendsEmptyPacketOnPacketBoundary()
        {
            var fake = new RecordingFake();
            var transport = new EdlTransport(fake, null, new EdlTransportOptions());
            Connect(transport, fake);
            fake.Inbound.Enqueue(Encoding.UTF8.GetBytes("<response value=\"ACK\" />"));
            fake.Inbound.Enqueue(Encoding.UTF8.GetBytes("<response value=\"ACK\" />"));

            var image = new byte[65536];
            await transport.WriteSectorsAsync(0, 100, image, 512, CancellationToken.None);

            var programXml = fake.Outbound.First(o => Encoding.UTF8.GetString(o.Data).Contains("<program"));
            Assert.Equal(EdlTransport.DefaultBulkOutEndpoint, programXml.Endpoint);

            var imageChunk = fake.Outbound.First(o => o.Data.Length == 65536);
            var zlp = fake.Outbound.FirstOrDefault(o => o.Data.Length == 0);
            Assert.Equal(65536, imageChunk.Data.Length);
            Assert.Equal(EdlTransport.DefaultBulkOutEndpoint, zlp.Endpoint);
        }

        [Fact]
        public void ZlpBoundaryRuleIsBoundarySensitive()
        {
            Assert.True(FirehoseTiming.RequiresZeroLengthPacket(65536, 65536));
            Assert.False(FirehoseTiming.RequiresZeroLengthPacket(65535, 65536));
            Assert.False(FirehoseTiming.RequiresZeroLengthPacket(0, 65536));
            Assert.False(FirehoseTiming.RequiresZeroLengthPacket(10, 0));
        }

        [Fact]
        public void ZlpTimeoutReusesBulkTimeout()
        {
            Assert.Equal(30000, FirehoseTiming.ZeroLengthPacketTimeoutMs(30000));
            Assert.Equal(FirehoseTiming.DefaultTimeoutMs, FirehoseTiming.ZeroLengthPacketTimeoutMs(0));
        }

        public void Dispose()
        {
            if (Directory.Exists(_dir))
                Directory.Delete(_dir, true);
        }
    }
}
