using System;
using System.Buffers.Binary;
using System.Linq;
using VioletToolBox.Core.Firehose;
using Xunit;

namespace VioletToolBox.Tests.Firehose
{
    public sealed class EdlProtoSparseImageTests
    {
        private const uint BlockSize = 512;

        private static byte[] BuildSparse(params byte[][] chunks)
        {
            var header = new byte[28];
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0), SparseImageReader.Magic);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4), 1);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(6), 0);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(8), 28);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(10), 12);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(12), BlockSize);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(16), 4);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(20), (uint)chunks.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(24), 0);

            var body = new System.IO.MemoryStream();
            body.Write(header);
            foreach (var chunk in chunks) body.Write(chunk);
            return body.ToArray();
        }

        private static byte[] Chunk(SparseChunkType type, uint blockCount, byte[] payload)
        {
            var header = new byte[12];
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(0), (ushort)type);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), blockCount);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(8), 12 + (uint)payload.Length);
            var chunk = new byte[header.Length + payload.Length];
            header.CopyTo(chunk, 0);
            payload.CopyTo(chunk, header.Length);
            return chunk;
        }

        private static byte[] RawPayload(int blocks)
        {
            var payload = new byte[blocks * BlockSize];
            for (var i = 0; i < payload.Length; i++) payload[i] = (byte)(i % 251);
            return payload;
        }

        [Fact]
        public void ParseReadsHeaderAndChunkFields()
        {
            var fill = BitConverter.GetBytes(0x11223344U);
            var sparse = BuildSparse(
                Chunk(SparseChunkType.Raw, 2, RawPayload(2)),
                Chunk(SparseChunkType.Fill, 1, fill),
                Chunk(SparseChunkType.DontCare, 1, Array.Empty<byte>()));

            var info = SparseImageReader.Parse(sparse);

            Assert.Equal(BlockSize, info.BlockSize);
            Assert.Equal(4U, info.TotalBlocks);
            Assert.Equal(3U, info.DeclaredChunkCount);
            Assert.Equal(28, info.FileHeaderSize);
            Assert.Equal(12, info.ChunkHeaderSize);
            Assert.Equal(3, info.Chunks.Count);
            Assert.Equal(SparseChunkType.Raw, info.Chunks[0].Type);
            Assert.Equal(SparseChunkType.Fill, info.Chunks[1].Type);
            Assert.Equal(SparseChunkType.DontCare, info.Chunks[2].Type);
        }

        [Fact]
        public void ExpandReconstructsRawFillAndDontCareRegions()
        {
            var fill = BitConverter.GetBytes(0x11223344U);
            var raw = RawPayload(2);
            var sparse = BuildSparse(
                Chunk(SparseChunkType.Raw, 2, raw),
                Chunk(SparseChunkType.Fill, 1, fill),
                Chunk(SparseChunkType.DontCare, 1, Array.Empty<byte>()));

            var expanded = SparseImageReader.Expand(sparse);

            Assert.Equal((int)(4 * BlockSize), expanded.Length);
            Assert.Equal(raw, expanded.AsSpan(0, raw.Length).ToArray());

            var fillRegion = expanded.AsSpan(1024, 4).ToArray();
            Assert.Equal(new byte[] { 0x44, 0x33, 0x22, 0x11 }, fillRegion);
            Assert.All(expanded.AsSpan(1536, 512).ToArray(), b => Assert.Equal(0, b));
        }

        [Fact]
        public void RejectsBadMagic()
        {
            var sparse = BuildSparse(Chunk(SparseChunkType.Raw, 1, new byte[512]));
            sparse[0] = 0x00;

            Assert.Throws<EdlTransportException>(() => SparseImageReader.Parse(sparse));
        }

        [Fact]
        public void RejectsTruncatedChunkPayload()
        {
            var chunk = Chunk(SparseChunkType.Raw, 2, new byte[512]);
            var sparse = BuildSparse(chunk);

            Assert.Throws<EdlTransportException>(() => SparseImageReader.Parse(sparse));
        }

        [Fact]
        public void RejectsUnknownChunkType()
        {
            var sparse = BuildSparse(Chunk((SparseChunkType)0xCCCC, 1, new byte[512]));
            Assert.Throws<EdlTransportException>(() => SparseImageReader.Parse(sparse));
        }

        [Fact]
        public void RejectsFillChunkWithWrongPayloadSize()
        {
            var sparse = BuildSparse(Chunk(SparseChunkType.Fill, 1, new byte[8]));
            Assert.Throws<EdlTransportException>(() => SparseImageReader.Parse(sparse));
        }
    }
}
