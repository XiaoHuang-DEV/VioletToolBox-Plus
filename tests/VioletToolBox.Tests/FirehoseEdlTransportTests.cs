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
    public sealed class EdlTransportTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "violet_firehose_" + Guid.NewGuid().ToString("N"));

        private static byte[] MakeDevicePacket(uint command, byte[] payload)
        {
            var packet = new byte[SaharaProtocol.HeaderSize + payload.Length];
            BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(0), command);
            BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(4), (uint)packet.Length);
            payload.CopyTo(packet.AsSpan(SaharaProtocol.HeaderSize));
            return packet;
        }

        private static byte[] HelloPacket(uint mode = SaharaProtocol.ModeImageTxPending)
        {
            var payload = new byte[40];
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(0), 2);
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(4), 1);
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(8), 0x10000);
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(12), mode);
            return MakeDevicePacket(SaharaProtocol.CommandHello, payload);
        }

        private static byte[] ReadDataPacket(uint imageId, uint offset, uint length)
        {
            var payload = new byte[12];
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(0), imageId);
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(4), offset);
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(8), length);
            return MakeDevicePacket(SaharaProtocol.CommandReadData, payload);
        }

        private static byte[] ReadData64Packet(ulong imageId, ulong offset, ulong length)
        {
            var payload = new byte[24];
            BinaryPrimitives.WriteUInt64LittleEndian(payload.AsSpan(0), imageId);
            BinaryPrimitives.WriteUInt64LittleEndian(payload.AsSpan(8), offset);
            BinaryPrimitives.WriteUInt64LittleEndian(payload.AsSpan(16), length);
            return MakeDevicePacket(SaharaProtocol.CommandReadData64, payload);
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

        private static byte[] AckResponse() => Encoding.UTF8.GetBytes("<response value=\"ACK\" />");

        private static byte[] DataResponse(string body) =>
            Encoding.UTF8.GetBytes("<data>" + body + "</data>");

        private static byte[] NackResponse() =>
            DataResponse("<log value=\"rejected\"/><response value=\"NACK\" />");

        private static uint CommandOf(byte[] packet)
        {
            Assert.True(SaharaProtocol.TryReadHeader(packet, out var command, out _));
            return command;
        }

        private string WriteProgrammer(string name, int bytes)
        {
            Directory.CreateDirectory(_dir);
            var path = Path.Combine(_dir, name);
            File.WriteAllBytes(path, Pattern(bytes));
            return path;
        }

        private static byte[] Pattern(int length, int seed = 7)
        {
            var data = new byte[length];
            for (var i = 0; i < length; i++) data[i] = (byte)((i * 31 + seed) % 251);
            return data;
        }

        [Fact]
        public async Task EnterFirehoseServesDeviceDrivenHelloAndImageSlices()
        {
            var fake = new FakeUsbTransport();
            fake.Inbound.Enqueue(HelloPacket());
            fake.Inbound.Enqueue(ReadDataPacket(13, 0, 600));
            fake.Inbound.Enqueue(ReadDataPacket(13, 600, 400));
            fake.Inbound.Enqueue(EndOfImagePacket(13, SaharaProtocol.StatusSuccess));
            fake.Inbound.Enqueue(DoneResponsePacket(SaharaProtocol.DoneStatusComplete));
            var transport = new EdlTransport(fake);
            var programmer = WriteProgrammer("prog.bin", 1000);
            var expected = File.ReadAllBytes(programmer);

            await transport.EnterFirehoseAsync(programmer, CancellationToken.None);

            Assert.True(fake.IsOpen);
            Assert.Equal(EdlTransport.EdlVendorId, fake.OpenedVendorId);
            Assert.Equal(EdlTransport.EdlProductId, fake.OpenedProductId);
            Assert.True(transport.FirehoseEntered);

            Assert.Equal(4, fake.Outbound.Count);
            var helloResponse = fake.Outbound[0];
            Assert.Equal(SaharaProtocol.CommandHelloResponse, CommandOf(helloResponse));
            Assert.Equal(SaharaProtocol.HelloResponseLength, (uint)helloResponse.Length);
            Assert.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(helloResponse.AsSpan(8)));
            Assert.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(helloResponse.AsSpan(12)));
            Assert.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(helloResponse.AsSpan(16)));
            Assert.Equal(SaharaProtocol.ModeImageTxPending, BinaryPrimitives.ReadUInt32LittleEndian(helloResponse.AsSpan(20)));

            var sentImage = fake.Outbound[1].Concat(fake.Outbound[2]).ToArray();
            Assert.Equal(expected, sentImage);
            Assert.Equal(SaharaProtocol.CommandDone, CommandOf(fake.Outbound[3]));
            Assert.Equal(SaharaProtocol.DoneLength, (uint)fake.Outbound[3].Length);
        }

        [Fact]
        public async Task EnterFirehoseHandlesMultipleImagesWithPendingDoneResponse()
        {
            var fake = new FakeUsbTransport();
            fake.Inbound.Enqueue(HelloPacket());
            fake.Inbound.Enqueue(ReadDataPacket(13, 0, 300));
            fake.Inbound.Enqueue(EndOfImagePacket(13, SaharaProtocol.StatusSuccess));
            fake.Inbound.Enqueue(DoneResponsePacket(SaharaProtocol.DoneStatusPending));
            fake.Inbound.Enqueue(ReadDataPacket(14, 0, 200));
            fake.Inbound.Enqueue(EndOfImagePacket(14, SaharaProtocol.StatusSuccess));
            fake.Inbound.Enqueue(DoneResponsePacket(SaharaProtocol.DoneStatusComplete));
            var transport = new EdlTransport(fake);
            var firstPath = WriteProgrammer("first.bin", 300);
            var secondPath = WriteProgrammer("second.bin", 200);
            var manifest = new List<ProgrammerImage>
            {
                new(13, firstPath),
                new(14, secondPath),
            };

            await transport.EnterFirehoseAsync(manifest, CancellationToken.None);

            Assert.True(transport.FirehoseEntered);
            Assert.Equal(5, fake.Outbound.Count);
            Assert.Equal(SaharaProtocol.CommandHelloResponse, CommandOf(fake.Outbound[0]));
            Assert.Equal(File.ReadAllBytes(firstPath), fake.Outbound[1]);
            Assert.Equal(SaharaProtocol.CommandDone, CommandOf(fake.Outbound[2]));
            Assert.Equal(File.ReadAllBytes(secondPath), fake.Outbound[3]);
            Assert.Equal(SaharaProtocol.CommandDone, CommandOf(fake.Outbound[4]));
        }

        [Fact]
        public async Task EnterFirehoseSupportsReadData64Requests()
        {
            var fake = new FakeUsbTransport();
            fake.Inbound.Enqueue(HelloPacket());
            fake.Inbound.Enqueue(ReadData64Packet(13, 0, 64));
            fake.Inbound.Enqueue(EndOfImagePacket(13, SaharaProtocol.StatusSuccess));
            fake.Inbound.Enqueue(DoneResponsePacket(SaharaProtocol.DoneStatusComplete));
            var transport = new EdlTransport(fake);
            var programmer = WriteProgrammer("prog64.bin", 64);
            var expected = File.ReadAllBytes(programmer);

            await transport.EnterFirehoseAsync(programmer, CancellationToken.None);

            Assert.Equal(3, fake.Outbound.Count);
            Assert.Equal(SaharaProtocol.CommandHelloResponse, CommandOf(fake.Outbound[0]));
            Assert.Equal(expected, fake.Outbound[1]);
            Assert.Equal(SaharaProtocol.CommandDone, CommandOf(fake.Outbound[2]));
        }

        [Fact]
        public async Task EnterFirehoseAnswersRepeatedHello()
        {
            var fake = new FakeUsbTransport();
            fake.Inbound.Enqueue(HelloPacket());
            fake.Inbound.Enqueue(HelloPacket());
            fake.Inbound.Enqueue(EndOfImagePacket(13, SaharaProtocol.StatusSuccess));
            fake.Inbound.Enqueue(DoneResponsePacket(SaharaProtocol.DoneStatusComplete));
            var transport = new EdlTransport(fake);
            var programmer = WriteProgrammer("prog.bin", 64);

            await transport.EnterFirehoseAsync(programmer, CancellationToken.None);

            Assert.Equal(3, fake.Outbound.Count);
            Assert.Equal(SaharaProtocol.CommandHelloResponse, CommandOf(fake.Outbound[0]));
            Assert.Equal(SaharaProtocol.CommandHelloResponse, CommandOf(fake.Outbound[1]));
            Assert.Equal(SaharaProtocol.CommandDone, CommandOf(fake.Outbound[2]));
        }

        [Fact]
        public async Task EnterFirehoseAssemblesSplitSaharaPacketAcrossReads()
        {
            var fake = new FakeUsbTransport();
            var hello = HelloPacket();
            fake.Inbound.Enqueue(hello.AsSpan(0, 16).ToArray());
            fake.Inbound.Enqueue(hello.AsSpan(16).ToArray());
            fake.Inbound.Enqueue(Array.Empty<byte>());
            fake.Inbound.Enqueue(EndOfImagePacket(13, SaharaProtocol.StatusSuccess));
            fake.Inbound.Enqueue(DoneResponsePacket(SaharaProtocol.DoneStatusComplete));
            var transport = new EdlTransport(fake);
            var programmer = WriteProgrammer("prog.bin", 64);

            await transport.EnterFirehoseAsync(programmer, CancellationToken.None);

            Assert.True(transport.FirehoseEntered);
            Assert.Equal(SaharaProtocol.CommandHelloResponse, CommandOf(fake.Outbound[0]));
            Assert.Equal(SaharaProtocol.CommandDone, CommandOf(fake.Outbound.Last()));
        }

        [Fact]
        public async Task EnterFirehoseRejectsNonImageTransferMode()
        {
            var fake = new FakeUsbTransport();
            fake.Inbound.Enqueue(HelloPacket(SaharaProtocol.ModeMemoryDebug));
            var transport = new EdlTransport(fake);
            var programmer = WriteProgrammer("prog.bin", 64);

            var ex = await Assert.ThrowsAsync<EdlTransportException>(
                () => transport.EnterFirehoseAsync(programmer, CancellationToken.None));
            Assert.Contains("内存调试", ex.Message, StringComparison.Ordinal);
            Assert.Contains("无法加载编程器镜像", ex.Message, StringComparison.Ordinal);
            Assert.False(transport.FirehoseEntered);
            Assert.Contains(fake.Outbound, packet => CommandOf(packet) == SaharaProtocol.CommandReset);
        }

        [Fact]
        public async Task EnterFirehoseMapsEndOfImageFailureToChineseException()
        {
            var fake = new FakeUsbTransport();
            fake.Inbound.Enqueue(HelloPacket());
            fake.Inbound.Enqueue(ReadDataPacket(13, 0, 64));
            fake.Inbound.Enqueue(EndOfImagePacket(13, 0x0c));
            var transport = new EdlTransport(fake);
            var programmer = WriteProgrammer("prog.bin", 64);

            var ex = await Assert.ThrowsAsync<EdlTransportException>(
                () => transport.EnterFirehoseAsync(programmer, CancellationToken.None));
            Assert.Equal(0x0c, ex.Status);
            Assert.Contains("收发数据时发生错误", ex.Message, StringComparison.Ordinal);
            Assert.Contains("镜像 ID 13", ex.Message, StringComparison.Ordinal);
            Assert.False(transport.FirehoseEntered);
        }

        [Fact]
        public async Task EnterFirehoseRejectsUnknownImageId()
        {
            var fake = new FakeUsbTransport();
            fake.Inbound.Enqueue(HelloPacket());
            fake.Inbound.Enqueue(ReadDataPacket(99, 0, 16));
            var transport = new EdlTransport(fake);
            var programmer = WriteProgrammer("prog.bin", 64);

            var ex = await Assert.ThrowsAsync<EdlTransportException>(
                () => transport.EnterFirehoseAsync(programmer, CancellationToken.None));
            Assert.Contains("未提供的编程器镜像 ID：99", ex.Message, StringComparison.Ordinal);
            Assert.False(transport.FirehoseEntered);
            Assert.Contains(fake.Outbound, packet => CommandOf(packet) == SaharaProtocol.CommandReset);
        }

        [Fact]
        public async Task EnterFirehoseRejectsOutOfRangeRequest()
        {
            var fake = new FakeUsbTransport();
            fake.Inbound.Enqueue(HelloPacket());
            fake.Inbound.Enqueue(ReadDataPacket(13, 32, 64));
            var transport = new EdlTransport(fake);
            var programmer = WriteProgrammer("prog.bin", 64);

            var ex = await Assert.ThrowsAsync<EdlTransportException>(
                () => transport.EnterFirehoseAsync(programmer, CancellationToken.None));
            Assert.Contains("范围非法", ex.Message, StringComparison.Ordinal);
            Assert.Contains("偏移 32", ex.Message, StringComparison.Ordinal);
            Assert.Contains("长度 64", ex.Message, StringComparison.Ordinal);
            Assert.Contains(fake.Outbound, packet => CommandOf(packet) == SaharaProtocol.CommandReset);
        }

        [Fact]
        public async Task EnterFirehoseRejectsInvalidPacketLength()
        {
            var fake = new FakeUsbTransport();
            fake.Inbound.Enqueue(HelloPacket());
            var malformed = new byte[SaharaProtocol.HeaderSize];
            BinaryPrimitives.WriteUInt32LittleEndian(malformed.AsSpan(0), SaharaProtocol.CommandEndOfImage);
            BinaryPrimitives.WriteUInt32LittleEndian(malformed.AsSpan(4), SaharaProtocol.HeaderSize);
            fake.Inbound.Enqueue(malformed);
            var transport = new EdlTransport(fake);
            var programmer = WriteProgrammer("prog.bin", 64);

            var ex = await Assert.ThrowsAsync<EdlTransportException>(
                () => transport.EnterFirehoseAsync(programmer, CancellationToken.None));
            Assert.Contains("END_OF_IMAGE", ex.Message, StringComparison.Ordinal);
        }

        [Fact]
        public async Task EnterFirehoseRejectsOversizedSaharaPacketLength()
        {
            var fake = new FakeUsbTransport();
            var header = new byte[SaharaProtocol.HeaderSize];
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0), SaharaProtocol.CommandHello);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), 0x5000);
            fake.Inbound.Enqueue(header);
            var transport = new EdlTransport(fake);
            var programmer = WriteProgrammer("prog.bin", 64);

            var ex = await Assert.ThrowsAsync<EdlTransportException>(
                () => transport.EnterFirehoseAsync(programmer, CancellationToken.None));
            Assert.Contains("长度非法", ex.Message, StringComparison.Ordinal);
        }

        [Fact]
        public async Task EnterFirehoseRejectsInvalidDoneResponseStatus()
        {
            var fake = new FakeUsbTransport();
            fake.Inbound.Enqueue(HelloPacket());
            fake.Inbound.Enqueue(EndOfImagePacket(13, SaharaProtocol.StatusSuccess));
            fake.Inbound.Enqueue(DoneResponsePacket(2));
            var transport = new EdlTransport(fake);
            var programmer = WriteProgrammer("prog.bin", 64);

            var ex = await Assert.ThrowsAsync<EdlTransportException>(
                () => transport.EnterFirehoseAsync(programmer, CancellationToken.None));
            Assert.Equal(2, ex.Status);
            Assert.Contains("DONE_RESP 状态异常", ex.Message, StringComparison.Ordinal);
        }

        [Fact]
        public async Task EnterFirehoseTimesOutWhenDeviceNeverSendsHello()
        {
            var fake = new FakeUsbTransport();
            var transport = new EdlTransport(fake, null, new EdlTransportOptions(TimeoutMs: 60));
            var programmer = WriteProgrammer("prog.bin", 64);

            var ex = await Assert.ThrowsAsync<EdlTransportException>(
                () => transport.EnterFirehoseAsync(programmer, CancellationToken.None));
            Assert.Contains("Sahara", ex.Message, StringComparison.Ordinal);
            Assert.Contains("超时", ex.Message, StringComparison.Ordinal);
            Assert.False(transport.FirehoseEntered);
        }

        [Fact]
        public async Task EnterFirehoseContinuesPartialBulkWrites()
        {
            var fake = new FakeUsbTransport();
            fake.Inbound.Enqueue(HelloPacket());
            fake.Inbound.Enqueue(ReadDataPacket(13, 0, 64));
            fake.Inbound.Enqueue(EndOfImagePacket(13, SaharaProtocol.StatusSuccess));
            fake.Inbound.Enqueue(DoneResponsePacket(SaharaProtocol.DoneStatusComplete));
            var partial = new ChunkedWriteTransport(fake, maxWritePerCall: 7);
            var transport = new EdlTransport(partial);
            var programmer = WriteProgrammer("prog.bin", 64);
            var expected = File.ReadAllBytes(programmer);

            await transport.EnterFirehoseAsync(programmer, CancellationToken.None);

            Assert.True(transport.FirehoseEntered);
            Assert.All(partial.Writes, chunk => Assert.True(chunk.Length is >= 1 and <= 7));
            var stream = partial.Writes.SelectMany(chunk => chunk).ToArray();
            Assert.Equal((int)(SaharaProtocol.HelloResponseLength + 64 + SaharaProtocol.DoneLength), stream.Length);
            Assert.Equal(SaharaProtocol.CommandHelloResponse, CommandOf(stream.AsSpan(0, 48).ToArray()));
            Assert.Equal(expected, stream.AsSpan(48, 64).ToArray());
            Assert.Equal(SaharaProtocol.CommandDone, CommandOf(stream.AsSpan(112, 8).ToArray()));
        }

        [Fact]
        public async Task EnterFirehoseFailsWhenBulkWriteReturnsZero()
        {
            var fake = new FakeUsbTransport();
            fake.Inbound.Enqueue(HelloPacket());
            var broken = new ChunkedWriteTransport(fake, maxWritePerCall: 7, fixedWriteResult: 0);
            var transport = new EdlTransport(broken);
            var programmer = WriteProgrammer("prog.bin", 64);

            var ex = await Assert.ThrowsAsync<EdlTransportException>(
                () => transport.EnterFirehoseAsync(programmer, CancellationToken.None));
            Assert.Contains("写入失败", ex.Message, StringComparison.Ordinal);
            Assert.False(transport.FirehoseEntered);
        }

        [Fact]
        public async Task EnterFirehoseCancelsWhenTokenAlreadyCancelled()
        {
            var fake = new FakeUsbTransport();
            fake.Inbound.Enqueue(HelloPacket());
            var transport = new EdlTransport(fake);
            var programmer = WriteProgrammer("prog.bin", 64);
            using var cts = new CancellationTokenSource();
            cts.Cancel();

            await Assert.ThrowsAsync<OperationCanceledException>(
                () => transport.EnterFirehoseAsync(programmer, cts.Token));
            Assert.False(transport.FirehoseEntered);
        }

        [Fact]
        public async Task ReadSectorsReturnsScriptedDevicePayload()
        {
            var connected = StartConnectedTransport();
            connected.Fake.Inbound.Enqueue(AckResponse());
            var data = Pattern(1024);
            connected.Fake.Inbound.Enqueue(data);
            connected.Fake.Inbound.Enqueue(AckResponse());

            var result = await connected.Transport.ReadSectorsAsync(0, 10, 2, 512, CancellationToken.None);

            Assert.Equal(1024, result.Length);
            Assert.Equal(data, result);
            Assert.Contains(connected.Fake.Outbound, packet =>
            {
                var text = Encoding.UTF8.GetString(packet);
                return text.Contains("<read")
                    && text.Contains("start_sector=\"10\"")
                    && text.Contains("num_partition_sectors=\"2\"")
                    && text.Contains("SECTOR_SIZE_IN_BYTES=\"512\"")
                    && text.Contains("physical_partition_number=\"0\"");
            });
            Assert.DoesNotContain(connected.Fake.Outbound, packet =>
                Encoding.UTF8.GetString(packet).Contains("<program"));
        }

        [Fact]
        public async Task ReadSectorsWritesToDestinationStreamInOrder()
        {
            var connected = StartConnectedTransport();
            connected.Fake.Inbound.Enqueue(AckResponse());
            var data = Pattern(1024, 11);
            connected.Fake.Inbound.Enqueue(data.AsSpan(0, 300).ToArray());
            connected.Fake.Inbound.Enqueue(data.AsSpan(300).ToArray());
            connected.Fake.Inbound.Enqueue(AckResponse());
            using var destination = new MemoryStream();

            await connected.Transport.ReadSectorsToStreamAsync(0, 10, 2, 512, destination, CancellationToken.None);

            Assert.Equal(data, destination.ToArray());
        }

        [Fact]
        public async Task ReadSectorsKeepsBinaryLeftoverAfterRawModeAck()
        {
            var connected = StartConnectedTransport();
            var data = Pattern(1024, 3);
            var ack = Encoding.UTF8.GetBytes("<response value=\"ACK\" rawmode=\"true\" />");
            var combined = ack.Concat(data.AsSpan(0, 100).ToArray()).ToArray();
            connected.Fake.Inbound.Enqueue(combined);
            connected.Fake.Inbound.Enqueue(data.AsSpan(100).ToArray());
            connected.Fake.Inbound.Enqueue(AckResponse());

            var result = await connected.Transport.ReadSectorsAsync(0, 10, 2, 512, CancellationToken.None);

            Assert.Equal(data, result);
        }

        [Fact]
        public async Task ReadSectorsRejectsTrailingNackResponse()
        {
            var connected = StartConnectedTransport();
            connected.Fake.Inbound.Enqueue(AckResponse());
            var data = Pattern(1024);
            connected.Fake.Inbound.Enqueue(data);
            connected.Fake.Inbound.Enqueue(DataResponse("<log value=\"read failed\"/><response value=\"NACK\" />"));

            var ex = await Assert.ThrowsAsync<EdlTransportException>(
                () => connected.Transport.ReadSectorsAsync(0, 10, 2, 512, CancellationToken.None));
            Assert.Contains("NACK", ex.Message, StringComparison.Ordinal);
            Assert.Contains("read failed", ex.Message, StringComparison.Ordinal);
        }

        [Fact]
        public async Task ReadSectorsRejectsTruncatedTrailingResponse()
        {
            var connected = StartConnectedTransport(new EdlTransportOptions(ReadCompletionTimeoutMs: 60));
            connected.Fake.Inbound.Enqueue(AckResponse());
            connected.Fake.Inbound.Enqueue(Pattern(1024));
            connected.Fake.Inbound.Enqueue(Encoding.UTF8.GetBytes("<data><response value=\"AC"));

            var ex = await Assert.ThrowsAsync<EdlTransportException>(
                () => connected.Transport.ReadSectorsAsync(0, 10, 2, 512, CancellationToken.None));
            Assert.Contains("不完整", ex.Message, StringComparison.Ordinal);
        }

        [Fact]
        public async Task ReadSectorsRejectsZeroSectorCount()
        {
            var connected = StartConnectedTransport();
            await Assert.ThrowsAsync<EdlTransportException>(
                () => connected.Transport.ReadSectorsAsync(0, 0, 0, 512, CancellationToken.None));
        }

        [Fact]
        public async Task WriteSectorsStreamsImageAfterProgramAck()
        {
            var connected = StartConnectedTransport();
            connected.Fake.Inbound.Enqueue(AckResponse());
            connected.Fake.Inbound.Enqueue(AckResponse());
            var image = Pattern(1024, 5);

            await connected.Transport.WriteSectorsAsync(0, 100, image, 512, CancellationToken.None);

            Assert.Contains(connected.Fake.Outbound, packet => Encoding.UTF8.GetString(packet).Contains("<program"));
            Assert.Contains(connected.Fake.Outbound, packet => packet.SequenceEqual(image));
        }

        [Fact]
        public async Task WriteSectorsFromStreamSendsFileContent()
        {
            var connected = StartConnectedTransport();
            connected.Fake.Inbound.Enqueue(AckResponse());
            connected.Fake.Inbound.Enqueue(AckResponse());
            var image = Pattern(2048, 9);
            using var source = new MemoryStream(image);

            await connected.Transport.WriteSectorsFromStreamAsync(0, 200, source, image.Length, 512, CancellationToken.None);

            Assert.Contains(connected.Fake.Outbound, packet =>
            {
                var text = Encoding.UTF8.GetString(packet);
                return text.Contains("<program")
                    && text.Contains("start_sector=\"200\"")
                    && text.Contains("num_partition_sectors=\"4\"");
            });
            Assert.Contains(connected.Fake.Outbound, packet => packet.SequenceEqual(image));
        }

        [Fact]
        public async Task WriteSectorsFromStreamRejectsTruncatedSource()
        {
            var connected = StartConnectedTransport();
            connected.Fake.Inbound.Enqueue(AckResponse());
            using var source = new MemoryStream(Pattern(100));

            var ex = await Assert.ThrowsAsync<EdlTransportException>(
                () => connected.Transport.WriteSectorsFromStreamAsync(0, 100, source, 1024, 512, CancellationToken.None));
            Assert.Contains("读取本地镜像数据不足", ex.Message, StringComparison.Ordinal);
        }

        [Fact]
        public async Task WriteSectorsFromStreamRejectsUnalignedLength()
        {
            var connected = StartConnectedTransport();
            using var source = new MemoryStream(Pattern(1000));

            var ex = await Assert.ThrowsAsync<EdlTransportException>(
                () => connected.Transport.WriteSectorsFromStreamAsync(0, 100, source, 1000, 512, CancellationToken.None));
            Assert.Contains("对齐", ex.Message, StringComparison.Ordinal);
        }

        [Fact]
        public async Task WriteSectorsToleratesMissingTrailingResponseOnTimeout()
        {
            var connected = StartConnectedTransport(new EdlTransportOptions(ProgramCompletionTimeoutMs: 60));
            connected.Fake.Inbound.Enqueue(AckResponse());
            var image = Pattern(1024, 13);

            await connected.Transport.WriteSectorsAsync(0, 100, image, 512, CancellationToken.None);

            Assert.Contains(connected.Fake.Outbound, packet => packet.SequenceEqual(image));
        }

        [Fact]
        public async Task WriteSectorsRejectsTrailingNackResponse()
        {
            var connected = StartConnectedTransport();
            connected.Fake.Inbound.Enqueue(AckResponse());
            connected.Fake.Inbound.Enqueue(DataResponse("<log value=\"write failed\"/><response value=\"NACK\" />"));

            var ex = await Assert.ThrowsAsync<EdlTransportException>(
                () => connected.Transport.WriteSectorsAsync(0, 100, Pattern(1024), 512, CancellationToken.None));
            Assert.Contains("NACK", ex.Message, StringComparison.Ordinal);
            Assert.Contains("write failed", ex.Message, StringComparison.Ordinal);
        }

        [Fact]
        public async Task WriteSectorsRejectsTrailingGarbageOnTimeout()
        {
            var connected = StartConnectedTransport(new EdlTransportOptions(ProgramCompletionTimeoutMs: 60));
            connected.Fake.Inbound.Enqueue(AckResponse());
            connected.Fake.Inbound.Enqueue(Encoding.UTF8.GetBytes("not-xml-garbage"));

            var ex = await Assert.ThrowsAsync<EdlTransportException>(
                () => connected.Transport.WriteSectorsAsync(0, 100, Pattern(1024), 512, CancellationToken.None));
            Assert.Contains("不完整", ex.Message, StringComparison.Ordinal);
        }

        [Fact]
        public async Task EraseSectorsSendsEraseCommand()
        {
            var connected = StartConnectedTransport();
            connected.Fake.Inbound.Enqueue(AckResponse());

            await connected.Transport.EraseSectorsAsync(1, "userdata", 200, 300, 512, CancellationToken.None);

            var command = Encoding.UTF8.GetString(connected.Fake.Outbound.Last());
            Assert.Contains("<erase", command);
            Assert.Contains("start_sector=\"200\"", command);
        }

        [Fact]
        public async Task SendXmlAsyncRejectsNackResponseWithLogs()
        {
            var connected = StartConnectedTransport();
            connected.Fake.Inbound.Enqueue(NackResponse());

            var ex = await Assert.ThrowsAsync<EdlTransportException>(
                () => connected.Transport.SendXmlAsync("<data><verify value=\"ping\" /></data>", CancellationToken.None));
            Assert.Contains("Firehose 命令被设备拒绝", ex.Message, StringComparison.Ordinal);
            Assert.Contains("NACK", ex.Message, StringComparison.Ordinal);
            Assert.Contains("rejected", ex.Message, StringComparison.Ordinal);
        }

        [Fact]
        public async Task SendXmlAsyncRejectsNonAckValue()
        {
            var connected = StartConnectedTransport();
            connected.Fake.Inbound.Enqueue(DataResponse("<response value=\"BOGUS\" />"));

            var ex = await Assert.ThrowsAsync<EdlTransportException>(
                () => connected.Transport.SendXmlAsync("<data><verify value=\"ping\" /></data>", CancellationToken.None));
            Assert.Contains("BOGUS", ex.Message, StringComparison.Ordinal);
        }

        [Fact]
        public async Task SendXmlAsyncAccumulatesChunkedDataDocument()
        {
            var connected = StartConnectedTransport();
            connected.Fake.Inbound.Enqueue(Encoding.UTF8.GetBytes("<data><log value=\"stage 1\"/><response value=\"AC"));
            connected.Fake.Inbound.Enqueue(Encoding.UTF8.GetBytes("K\"/></data>"));

            var response = await connected.Transport.SendXmlAsync(
                "<data><verify value=\"ping\" /></data>", CancellationToken.None);

            Assert.True(response.IsAck);
            Assert.Contains("stage 1", response.Logs);
        }

        [Fact]
        public async Task SendXmlAsyncAcceptsUnwrappedLogThenResponse()
        {
            var connected = StartConnectedTransport();
            connected.Fake.Inbound.Enqueue(Encoding.UTF8.GetBytes("<log value=\"INFO: hello\"/>"));
            connected.Fake.Inbound.Enqueue(AckResponse());

            var response = await connected.Transport.SendXmlAsync(
                "<data><verify value=\"ping\" /></data>", CancellationToken.None);

            Assert.True(response.IsAck);
            Assert.Contains("INFO: hello", response.Logs);
        }

        [Fact]
        public async Task SendXmlAsyncReadsRawModeFlag()
        {
            var connected = StartConnectedTransport();
            connected.Fake.Inbound.Enqueue(Encoding.UTF8.GetBytes("<response value=\"ACK\" rawmode=\"true\" />"));

            var response = await connected.Transport.SendXmlAsync(
                "<data><verify value=\"ping\" /></data>", CancellationToken.None);

            Assert.True(response.IsAck);
            Assert.True(response.RawMode);
        }

        [Fact]
        public async Task SendXmlAsyncTimesOutWhenNoResponseArrives()
        {
            var connected = StartConnectedTransport(new EdlTransportOptions(TimeoutMs: 60));

            var ex = await Assert.ThrowsAsync<EdlTransportException>(
                () => connected.Transport.SendXmlAsync("<data><verify value=\"ping\" /></data>", CancellationToken.None));
            Assert.Contains("超时", ex.Message, StringComparison.Ordinal);
        }

        [Fact]
        public async Task ConfigureUsesConfiguredZlpFlag()
        {
            var disabled = StartConnectedTransport(new EdlTransportOptions(ZlpAwareHost: false));
            disabled.Fake.Inbound.Enqueue(AckResponse());
            await disabled.Transport.ConfigureAsync("ufs", CancellationToken.None);
            Assert.Contains(disabled.Fake.Outbound, packet =>
                Encoding.UTF8.GetString(packet).Contains("ZlpAwareHost=\"0\"", StringComparison.Ordinal));

            var enabled = StartConnectedTransport();
            enabled.Fake.Inbound.Enqueue(AckResponse());
            await enabled.Transport.ConfigureAsync("ufs", CancellationToken.None);
            Assert.Contains(enabled.Fake.Outbound, packet =>
                Encoding.UTF8.GetString(packet).Contains("ZlpAwareHost=\"1\"", StringComparison.Ordinal));
        }

        private ConnectedFake StartConnectedTransport(EdlTransportOptions? options = null)
        {
            var fake = new FakeUsbTransport();
            fake.Inbound.Enqueue(HelloPacket());
            fake.Inbound.Enqueue(EndOfImagePacket(13, SaharaProtocol.StatusSuccess));
            fake.Inbound.Enqueue(DoneResponsePacket(SaharaProtocol.DoneStatusComplete));
            var transport = new EdlTransport(fake, null, options);
            var programmer = WriteProgrammer("connected.bin", 64);
            transport.EnterFirehoseAsync(programmer, CancellationToken.None).GetAwaiter().GetResult();
            return new ConnectedFake(fake, transport);
        }

        private sealed record ConnectedFake(FakeUsbTransport Fake, EdlTransport Transport);

        private sealed class ChunkedWriteTransport : IUsbTransport
        {
            private readonly FakeUsbTransport _inner;
            private readonly int _maxWritePerCall;
            private readonly int _fixedWriteResult;

            public ChunkedWriteTransport(FakeUsbTransport inner, int maxWritePerCall, int fixedWriteResult = -1)
            {
                _inner = inner;
                _maxWritePerCall = maxWritePerCall;
                _fixedWriteResult = fixedWriteResult;
            }

            public List<byte[]> Writes { get; } = new();

            public bool IsOpen => _inner.IsOpen;

            public void Open(ushort vendorId, ushort productId, string? serial, int timeoutMs) =>
                _inner.Open(vendorId, productId, serial, timeoutMs);

            public void Close() => _inner.Close();

            public int ControlTransfer(byte requestType, byte request, ushort value, ushort index,
                byte[]? buffer, ushort length, int timeoutMs) =>
                _inner.ControlTransfer(requestType, request, value, index, buffer, length, timeoutMs);

            public int BulkWrite(byte endpoint, byte[] buffer, int length, int timeoutMs)
            {
                if (_fixedWriteResult >= 0)
                    return _fixedWriteResult;
                var count = Math.Min(_maxWritePerCall, length);
                if (count <= 0)
                    return 0;
                Writes.Add(buffer.AsSpan(0, count).ToArray());
                return count;
            }

            public int BulkRead(byte endpoint, byte[] buffer, int length, int timeoutMs) =>
                _inner.BulkRead(endpoint, buffer, length, timeoutMs);

            public void Dispose() => _inner.Dispose();
        }

        public void Dispose()
        {
            if (Directory.Exists(_dir))
                Directory.Delete(_dir, true);
        }
    }
}
