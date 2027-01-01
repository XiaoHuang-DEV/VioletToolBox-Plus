using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using Payload_Dumper_C_.Core;

namespace VioletToolBox.Core.Firehose
{
    /// <summary>Android sparse image chunk type identifier.</summary>
    public enum SparseChunkType : ushort
    {
        /// <summary>0xCAC1: raw block payload follows the chunk header.</summary>
        Raw = 0xCAC1,
        /// <summary>0xCAC2: four-byte repeated fill value follows the chunk header.</summary>
        Fill = 0xCAC2,
        /// <summary>0xCAC3: output region is left uninitialized (zero-filled on expand).</summary>
        DontCare = 0xCAC3,
        /// <summary>0xCAC4: four-byte CRC32 checksum of the covered region.</summary>
        Crc32 = 0xCAC4,
    }

    /// <summary>One decoded chunk from an Android sparse image.</summary>
    public sealed record SparseChunk(
        SparseChunkType Type,
        uint BlockCount,
        uint TotalSizeBytes,
        ReadOnlyMemory<byte> Payload);

    /// <summary>Decoded sparse image header and chunk list.</summary>
    public sealed class SparseImageInfo
    {
        public ushort MajorVersion { get; init; }
        public ushort MinorVersion { get; init; }
        public ushort FileHeaderSize { get; init; }
        public ushort ChunkHeaderSize { get; init; }
        public uint BlockSize { get; init; }
        public uint TotalBlocks { get; init; }
        public uint DeclaredChunkCount { get; init; }
        public uint ImageChecksum { get; init; }
        public IReadOnlyList<SparseChunk> Chunks { get; init; } = Array.Empty<SparseChunk>();

        /// <summary>Expanded raw-image size in bytes (header <c>total_blks * blk_sz</c>).</summary>
        public ulong ExpandedSizeBytes => checked((ulong)TotalBlocks * BlockSize);
    }

    /// <summary>
    /// Reader for the Android sparse image format (magic <c>0xed26ff3a</c>). Layout follows
    /// the public AOSP <c>sparse_header_t</c> / <c>chunk_header_t</c> definitions: little-endian
    /// 28-byte file header, 12-byte chunk headers, raw / fill / dont-care / CRC32 chunks.
    /// </summary>
    public static class SparseImageReader
    {
        public const uint Magic = 0xed26ff3a;
        private const int FileHeaderSize = 28;
        private const int ChunkHeaderSize = 12;
        private const ulong MaxExpandedBytes = 2UL * 1024UL * 1024UL * 1024UL;

        /// <summary>Parses and validates the sparse header and every chunk, without expanding.</summary>
        /// <exception cref="EdlTransportException">The image is truncated, malformed or uses an unsupported version.</exception>
        public static SparseImageInfo Parse(ReadOnlySpan<byte> sparse)
        {
            if (sparse.Length < FileHeaderSize)
                throw new EdlTransportException("sparse 镜像头部长度不足");

            var magic = BinaryPrimitives.ReadUInt32LittleEndian(sparse.Slice(0));
            if (magic != Magic)
                throw new EdlTransportException($"sparse 镜像魔数不匹配：0x{magic:X}");

            var major = BinaryPrimitives.ReadUInt16LittleEndian(sparse.Slice(4));
            var minor = BinaryPrimitives.ReadUInt16LittleEndian(sparse.Slice(6));
            var fileHdrSize = BinaryPrimitives.ReadUInt16LittleEndian(sparse.Slice(8));
            var chunkHdrSize = BinaryPrimitives.ReadUInt16LittleEndian(sparse.Slice(10));
            var blockSize = BinaryPrimitives.ReadUInt32LittleEndian(sparse.Slice(12));
            var totalBlocks = BinaryPrimitives.ReadUInt32LittleEndian(sparse.Slice(16));
            var totalChunks = BinaryPrimitives.ReadUInt32LittleEndian(sparse.Slice(20));
            var checksum = BinaryPrimitives.ReadUInt32LittleEndian(sparse.Slice(24));

            if (major > 1)
                throw new EdlTransportException($"sparse 镜像主版本不支持：{major}.{minor}");
            if (fileHdrSize != FileHeaderSize)
                throw new EdlTransportException($"sparse 文件头长度异常：{fileHdrSize}");
            if (chunkHdrSize != ChunkHeaderSize)
                throw new EdlTransportException($"sparse 块头长度异常：{chunkHdrSize}");
            if (blockSize == 0 || blockSize % 4 != 0)
                throw new EdlTransportException($"sparse 块大小非法：{blockSize}");
            if (checked((ulong)totalBlocks * blockSize) > MaxExpandedBytes)
                throw new EdlTransportException("sparse 镜像展开后体积超出允许上限");

            var chunks = new List<SparseChunk>((int)totalChunks);
            var offset = FileHeaderSize;
            for (var index = 0; index < totalChunks; index++)
            {
                if (offset + ChunkHeaderSize > sparse.Length)
                    throw new EdlTransportException("sparse 块列表截断，头部超出镜像范围");

                var chunkType = (SparseChunkType)BinaryPrimitives.ReadUInt16LittleEndian(sparse.Slice(offset));
                var blockCount = BinaryPrimitives.ReadUInt32LittleEndian(sparse.Slice(offset + 4));
                var totalSize = BinaryPrimitives.ReadUInt32LittleEndian(sparse.Slice(offset + 8));

                if (totalSize < ChunkHeaderSize || offset + totalSize > sparse.Length)
                    throw new EdlTransportException($"sparse 块 #{index} 大小超出镜像范围");

                var payloadStart = offset + ChunkHeaderSize;
                var payloadSize = totalSize - ChunkHeaderSize;
                var expectedPayloadSize = ExpectedPayloadSize(chunkType, blockCount, blockSize);
                if (payloadSize != expectedPayloadSize)
                    throw new EdlTransportException(
                        $"sparse 块 #{index} 载荷长度异常：{payloadSize}，期望 {expectedPayloadSize}");

                var payload = sparse.Slice(payloadStart, (int)payloadSize).ToArray();
                chunks.Add(new SparseChunk(chunkType, blockCount, totalSize, payload));
                offset += (int)totalSize;
            }

            if (offset != sparse.Length)
                throw new EdlTransportException("sparse 镜像尾部存在未被块列表覆盖的字节");

            return new SparseImageInfo
            {
                MajorVersion = major,
                MinorVersion = minor,
                FileHeaderSize = fileHdrSize,
                ChunkHeaderSize = chunkHdrSize,
                BlockSize = blockSize,
                TotalBlocks = totalBlocks,
                DeclaredChunkCount = totalChunks,
                ImageChecksum = checksum,
                Chunks = chunks,
            };
        }

        /// <summary>
        /// Expands the sparse image into a raw block image. Dont-care regions are zero-filled;
        /// the optional header checksum is compared when non-zero.
        /// </summary>
        /// <exception cref="EdlTransportException">The image fails header or chunk validation, or the checksum mismatches.</exception>
        public static byte[] Expand(ReadOnlySpan<byte> sparse)
        {
            var info = Parse(sparse);
            if (info.ExpandedSizeBytes > int.MaxValue)
                throw new EdlTransportException("sparse 镜像展开后体积超出内存允许上限");
            var expanded = new byte[(int)info.ExpandedSizeBytes];
            var writeOffset = 0UL;

            foreach (var chunk in info.Chunks)
            {
                var regionBytes = checked((ulong)chunk.BlockCount * info.BlockSize);
                switch (chunk.Type)
                {
                    case SparseChunkType.Raw:
                        chunk.Payload.Span.CopyTo(expanded.AsSpan((int)writeOffset, (int)regionBytes));
                        break;

                    case SparseChunkType.Fill:
                    {
                        var fill = chunk.Payload.Span;
                        var fillValue = BinaryPrimitives.ReadUInt32LittleEndian(fill);
                        var fillBytes = BitConverter.GetBytes(fillValue);
                        for (var i = 0UL; i < regionBytes; i += 4)
                            fillBytes.CopyTo(expanded.AsSpan((int)writeOffset + (int)i, 4));
                        break;
                    }

                    case SparseChunkType.DontCare:
                        break;

                    case SparseChunkType.Crc32:
                        break;

                    default:
                        throw new EdlTransportException($"未知 sparse 块类型：0x{(ushort)chunk.Type:X}");
                }
                writeOffset += regionBytes;
            }

            if (info.ImageChecksum != 0)
            {
                var actual = Crc32.Compute(expanded);
                if (actual != info.ImageChecksum)
                    throw new EdlTransportException(
                        $"sparse 镜像 CRC32 校验失败：0x{actual:X}，期望 0x{info.ImageChecksum:X}");
            }
            return expanded;
        }

        private static uint ExpectedPayloadSize(SparseChunkType type, uint blockCount, uint blockSize) => type switch
        {
            SparseChunkType.Raw => checked(blockCount * blockSize),
            SparseChunkType.Fill => 4U,
            SparseChunkType.DontCare => 0U,
            SparseChunkType.Crc32 => 4U,
            _ => throw new EdlTransportException($"未知 sparse 块类型：0x{(ushort)type:X}"),
        };
    }
}
