using System;
using System.Buffers.Binary;
using System.Linq;
using VioletToolBox.Core.Firehose;
using Xunit;

namespace VioletToolBox.Tests.Firehose
{
    public sealed class EdlProtoSaharaMemoryTests
    {
        [Fact]
        public void ReadMemoryPacketCarriesAddressAndLength()
        {
            var packet = SaharaMemoryProtocol.BuildReadMemory(0x100000000UL, 1024);

            Assert.Equal(SaharaMemoryProtocol.CommandReadMemory,
                BitConverter.ToUInt16(packet, 0));
            Assert.Equal(12U, BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(4)));
            Assert.Equal(0x100000000UL,
                BinaryPrimitives.ReadUInt64LittleEndian(packet.AsSpan(8)));
            Assert.Equal(1024U, BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(16)));
        }

        [Fact]
        public void WriteMemoryPacketCarriesAddressLengthAndPayload()
        {
            var payload = new byte[] { 1, 2, 3, 4 };
            var packet = SaharaMemoryProtocol.BuildWriteMemory(0x2000UL, 4, payload);

            Assert.Equal(SaharaMemoryProtocol.CommandWriteMemory,
                BitConverter.ToUInt16(packet, 0));
            Assert.Equal(12U + 4U, BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(4)));
            Assert.Equal(0x2000UL, BinaryPrimitives.ReadUInt64LittleEndian(packet.AsSpan(8)));
            Assert.Equal(4U, BinaryPrimitives.ReadUInt32LittleEndian(packet.AsSpan(16)));
            Assert.Equal(payload, packet.AsSpan(20).ToArray());
        }

        [Fact]
        public void WriteMemoryRejectsLengthPayloadMismatch()
        {
            Assert.Throws<ArgumentException>(() =>
                SaharaMemoryProtocol.BuildWriteMemory(0x2000UL, 8, new byte[4]));
        }

        [Fact]
        public void ParseReadMemoryResponseValidatesReturnedLength()
        {
            var data = new byte[] { 9, 8, 7 };
            var packet = new byte[8 + data.Length];
            BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(0),
                SaharaMemoryProtocol.CommandMemoryDebug);
            data.CopyTo(packet, 8);

            var parsed = SaharaMemoryProtocol.ParseReadMemoryResponse(packet, 3);
            Assert.Equal(data, parsed);

            Assert.Throws<EdlTransportException>(() =>
                SaharaMemoryProtocol.ParseReadMemoryResponse(packet, 4));
        }

        [Fact]
        public void ChunkRangeSplitsByMaxChunkWithoutAddressWrap()
        {
            var chunks = SaharaMemoryProtocol.ChunkRange(0x1000UL, 1000, 300);

            Assert.Equal(4, chunks.Count);
            Assert.Equal(0x1000UL, chunks[0].Address);
            Assert.Equal(300U, chunks[0].Length);
            Assert.Equal(0x112CUL, chunks[1].Address);
            Assert.Equal(300U, chunks[1].Length);
            Assert.Equal(0x1258UL, chunks[2].Address);
            Assert.Equal(300U, chunks[2].Length);
            Assert.Equal(0x1384UL, chunks[3].Address);
            Assert.Equal(100U, chunks[3].Length);
        }

        [Fact]
        public void ChunkRangeRejectsZeroLength()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                SaharaMemoryProtocol.ChunkRange(0x1000UL, 0, 300));
        }
    }
}
