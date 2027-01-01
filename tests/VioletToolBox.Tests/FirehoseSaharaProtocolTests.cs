using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using VioletToolBox.Core.Firehose;
using Xunit;

namespace VioletToolBox.Tests.Firehose
{
    public sealed class SaharaProtocolTests
    {
        private static byte[] MakeDevicePacket(uint command, byte[] payload)
        {
            var packet = new byte[SaharaProtocol.HeaderSize + payload.Length];
            BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(0), command);
            BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(4), (uint)packet.Length);
            payload.CopyTo(packet.AsSpan(SaharaProtocol.HeaderSize));
            return packet;
        }

        private static byte[] HelloPacket(uint version, uint compatible, uint maxLength, uint mode)
        {
            var payload = new byte[40];
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(0), version);
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(4), compatible);
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(8), maxLength);
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(12), mode);
            return MakeDevicePacket(SaharaProtocol.CommandHello, payload);
        }

        [Fact]
        public void ParseHelloReadsDeviceRequestFields()
        {
            var packet = HelloPacket(2, 1, 0x10000, SaharaProtocol.ModeImageTxPending);

            var hello = SaharaProtocol.ParseHello(packet);

            Assert.Equal(2u, hello.Version);
            Assert.Equal(1u, hello.CompatibleVersion);
            Assert.Equal(0x10000u, hello.MaxLength);
            Assert.Equal(SaharaProtocol.ModeImageTxPending, hello.Mode);
        }

        [Fact]
        public void HelloResponseCarriesHostVersionStatusAndDeviceMode()
        {
            var response = SaharaProtocol.BuildHelloResponse(SaharaProtocol.ModeImageTxPending);

            Assert.Equal(SaharaProtocol.HelloResponseLength, (uint)response.Length);
            Assert.Equal(SaharaProtocol.CommandHelloResponse, BinaryPrimitives.ReadUInt32LittleEndian(response.AsSpan(0)));
            Assert.Equal(SaharaProtocol.HelloResponseLength, BinaryPrimitives.ReadUInt32LittleEndian(response.AsSpan(4)));
            Assert.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(response.AsSpan(8)));
            Assert.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(response.AsSpan(12)));
            Assert.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(response.AsSpan(16)));
            Assert.Equal(SaharaProtocol.ModeImageTxPending, BinaryPrimitives.ReadUInt32LittleEndian(response.AsSpan(20)));
            for (var i = 24; i < response.Length; i++)
                Assert.Equal(0, response[i]);
        }

        [Fact]
        public void ParseReadDataCarriesImageOffsetAndLength()
        {
            var payload = new byte[12];
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(0), 13);
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(4), 4096);
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(8), 1024);
            var packet = MakeDevicePacket(SaharaProtocol.CommandReadData, payload);

            var request = SaharaProtocol.ParseReadData(packet);

            Assert.Equal(SaharaProtocol.ReadDataLength, (uint)packet.Length);
            Assert.Equal(13u, request.ImageId);
            Assert.Equal(4096u, request.Offset);
            Assert.Equal(1024u, request.Length);
        }

        [Fact]
        public void ParseReadData64CarriesLargeImageOffsetAndLength()
        {
            var payload = new byte[24];
            BinaryPrimitives.WriteUInt64LittleEndian(payload.AsSpan(0), 0x1_0000_0001UL);
            BinaryPrimitives.WriteUInt64LittleEndian(payload.AsSpan(8), 0x2_0000_0000UL);
            BinaryPrimitives.WriteUInt64LittleEndian(payload.AsSpan(16), 0x3_0000_0000UL);
            var packet = MakeDevicePacket(SaharaProtocol.CommandReadData64, payload);

            var request = SaharaProtocol.ParseReadData64(packet);

            Assert.Equal(SaharaProtocol.ReadData64Length, (uint)packet.Length);
            Assert.Equal(0x1_0000_0001UL, request.ImageId);
            Assert.Equal(0x2_0000_0000UL, request.Offset);
            Assert.Equal(0x3_0000_0000UL, request.Length);
        }

        [Fact]
        public void ParseEndOfImageCarriesImageAndStatus()
        {
            var payload = new byte[8];
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(0), 13);
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(4), SaharaProtocol.StatusSuccess);
            var packet = MakeDevicePacket(SaharaProtocol.CommandEndOfImage, payload);

            var result = SaharaProtocol.ParseEndOfImage(packet);

            Assert.Equal(SaharaProtocol.EndOfImageLength, (uint)packet.Length);
            Assert.Equal(13u, result.ImageId);
            Assert.Equal(SaharaProtocol.StatusSuccess, result.Status);
        }

        [Fact]
        public void ParseDoneResponseReadsStatus()
        {
            var payload = new byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(0), SaharaProtocol.DoneStatusComplete);
            var packet = MakeDevicePacket(SaharaProtocol.CommandDoneResponse, payload);

            var result = SaharaProtocol.ParseDoneResponse(packet);

            Assert.Equal(SaharaProtocol.DoneResponseLength, (uint)packet.Length);
            Assert.Equal(SaharaProtocol.DoneStatusComplete, result.Status);
        }

        [Fact]
        public void DoneAndResetPacketsHaveHeaderOnly()
        {
            var done = SaharaProtocol.BuildDone();
            var reset = SaharaProtocol.BuildReset();

            Assert.Equal(SaharaProtocol.DoneLength, (uint)done.Length);
            Assert.Equal(SaharaProtocol.CommandDone, BinaryPrimitives.ReadUInt32LittleEndian(done.AsSpan(0)));
            Assert.Equal((uint)done.Length, BinaryPrimitives.ReadUInt32LittleEndian(done.AsSpan(4)));
            Assert.Equal(SaharaProtocol.ResetLength, (uint)reset.Length);
            Assert.Equal(SaharaProtocol.CommandReset, BinaryPrimitives.ReadUInt32LittleEndian(reset.AsSpan(0)));
            Assert.Equal((uint)reset.Length, BinaryPrimitives.ReadUInt32LittleEndian(reset.AsSpan(4)));
        }

        [Fact]
        public void TryReadHeaderReadsUint32CommandAndLength()
        {
            var packet = SaharaProtocol.BuildHelloResponse(SaharaProtocol.ModeImageTxPending);

            Assert.True(SaharaProtocol.TryReadHeader(packet, out var command, out var length));
            Assert.Equal(SaharaProtocol.CommandHelloResponse, command);
            Assert.Equal(SaharaProtocol.HelloResponseLength, length);
            Assert.False(SaharaProtocol.TryReadHeader(new byte[4], out _, out _));
        }

        [Fact]
        public void ParseHelloRejectsWrongCommand()
        {
            var done = SaharaProtocol.BuildDone();
            Assert.Throws<EdlTransportException>(() => SaharaProtocol.ParseHello(done));
        }

        [Fact]
        public void ParseHelloRejectsWrongDeclaredLength()
        {
            var packet = HelloPacket(2, 1, 0x10000, 0);
            BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(4), 0x2c);
            Assert.Throws<EdlTransportException>(() => SaharaProtocol.ParseHello(packet));
        }

        [Fact]
        public void ParseHelloRejectsMismatchedLengthField()
        {
            var packet = HelloPacket(2, 1, 0x10000, 0);
            BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(4), 0x20);
            Assert.Throws<EdlTransportException>(() => SaharaProtocol.ParseHello(packet));
        }

        [Fact]
        public void ParseHelloRejectsTruncatedPacket()
        {
            var packet = HelloPacket(2, 1, 0x10000, 0);
            var truncated = packet.AsSpan(0, packet.Length - 4).ToArray();
            Assert.Throws<EdlTransportException>(() => SaharaProtocol.ParseHello(truncated));
        }

        [Fact]
        public void ParseReadDataRejectsShortPayload()
        {
            var payload = new byte[8];
            var packet = MakeDevicePacket(SaharaProtocol.CommandReadData, payload);
            Assert.Throws<EdlTransportException>(() => SaharaProtocol.ParseReadData(packet));
        }

        [Fact]
        public void ParseEndOfImageRejectsWrongCommand()
        {
            var payload = new byte[8];
            var packet = MakeDevicePacket(SaharaProtocol.CommandDone, payload);
            Assert.Throws<EdlTransportException>(() => SaharaProtocol.ParseEndOfImage(packet));
        }

        [Fact]
        public void ParseDoneResponseRejectsHeaderOnlyPacket()
        {
            var packet = new byte[SaharaProtocol.HeaderSize];
            BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(0), SaharaProtocol.CommandDoneResponse);
            BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(4), (uint)packet.Length);
            Assert.Throws<EdlTransportException>(() => SaharaProtocol.ParseDoneResponse(packet));
        }

        [Fact]
        public void StatusToTextCoversKnownCodes()
        {
            Assert.Equal("成功", SaharaProtocol.StatusToText(0x00));
            var texts = new HashSet<string>(StringComparer.Ordinal);
            for (uint status = 0; status <= 0x30; status++)
            {
                var text = SaharaProtocol.StatusToText(status);
                Assert.False(string.IsNullOrWhiteSpace(text));
                Assert.DoesNotContain("未知 Sahara 状态码", text, StringComparison.Ordinal);
                Assert.True(texts.Add(text), $"status 0x{status:x} text is duplicated: {text}");
            }
        }

        [Fact]
        public void StatusToTextMarksUnknownCodes()
        {
            var text = SaharaProtocol.StatusToText(0x99);
            Assert.False(string.IsNullOrWhiteSpace(text));
            Assert.Contains("0x99", text, StringComparison.Ordinal);
        }

        [Fact]
        public void ModeToTextCoversKnownModes()
        {
            Assert.Equal("镜像传输", SaharaProtocol.ModeToText(SaharaProtocol.ModeImageTxPending));
            Assert.Equal("镜像传输完成", SaharaProtocol.ModeToText(SaharaProtocol.ModeImageTxComplete));
            Assert.Equal("内存调试", SaharaProtocol.ModeToText(SaharaProtocol.ModeMemoryDebug));
            Assert.Equal("命令", SaharaProtocol.ModeToText(SaharaProtocol.ModeCommand));
            Assert.Contains("0x9", SaharaProtocol.ModeToText(9), StringComparison.Ordinal);
        }
    }
}
