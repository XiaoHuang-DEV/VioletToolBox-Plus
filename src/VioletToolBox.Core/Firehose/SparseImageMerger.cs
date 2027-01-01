using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace VioletToolBox.Core.Firehose
{
    /// <summary>Summary of an input image inspected before it is expanded.</summary>
    public sealed record SparseImageSummary(
        bool IsSparse,
        long ExpandedSize,
        uint BlockSize,
        uint TotalBlocks,
        uint TotalChunks);

    /// <summary>
    /// Streaming expansion of Android sparse images and the managed replacement for the
    /// external <c>simg2img</c> tool. Chunks are decoded one at a time into a fixed buffer,
    /// so expanded images larger than memory (and larger than 2 GiB) stream without
    /// allocation pressure. Several inputs are concatenated in order, matching
    /// <c>simg2img part0.img part1.img out.img</c>.
    /// </summary>
    public static class SparseImageMerger
    {
        /// <summary>Sparse image file magic (<c>0xed26ff3a</c>).</summary>
        public const uint SparseMagic = 0xed26ff3a;

        private const int FileHeaderSize = 28;
        private const int ChunkHeaderSize = 12;
        private const int CopyBufferSize = 1024 * 1024;
        private const ushort RawChunk = 0xCAC1;
        private const ushort FillChunk = 0xCAC2;
        private const ushort DontCareChunk = 0xCAC3;
        private const ushort Crc32Chunk = 0xCAC4;

        private static readonly byte[] ZeroBuffer = new byte[CopyBufferSize];

        private sealed record SparseHeader(
            ushort FileHeaderSize,
            ushort ChunkHeaderSize,
            uint BlockSize,
            uint TotalBlocks,
            uint TotalChunks);

        /// <summary>
        /// Reads the sparse header (or the raw file length) and validates the chunk list
        /// without expanding or loading payload data.
        /// </summary>
        public static SparseImageSummary Inspect(string inputPath)
        {
            string fullPath = RequireExistingFile(inputPath);
            var info = new FileInfo(fullPath);
            using var stream = new FileStream(
                fullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.SequentialScan);

            long length = stream.Length;
            if (!HasSparseMagic(stream, length))
            {
                return new SparseImageSummary(false, length, 0, 0, 0);
            }

            SparseHeader header = ReadHeader(stream, length);
            long parsedOutputBytes = 0;
            long position = header.FileHeaderSize;
            Span<byte> chunkHeader = stackalloc byte[ChunkHeaderSize];
            for (uint index = 0; index < header.TotalChunks; index++)
            {
                if (position + header.ChunkHeaderSize > length)
                    throw new InvalidDataException($"sparse 镜像块列表被截断：第 {index} 个块头超出文件范围");

                stream.Position = position;
                stream.ReadExactly(chunkHeader);
                ushort type = BinaryPrimitives.ReadUInt16LittleEndian(chunkHeader);
                uint blockCount = BinaryPrimitives.ReadUInt32LittleEndian(chunkHeader.Slice(4));
                uint totalSize = BinaryPrimitives.ReadUInt32LittleEndian(chunkHeader.Slice(8));
                if (totalSize < header.ChunkHeaderSize || position + totalSize > length)
                    throw new InvalidDataException($"sparse 块 #{index} 大小超出镜像范围");

                long dataSize = totalSize - header.ChunkHeaderSize;
                long outputBytes = ValidateChunk(type, blockCount, dataSize, header.BlockSize);
                parsedOutputBytes = checked(parsedOutputBytes + outputBytes);
                position += totalSize;
            }

            long expandedSize = checked((long)header.TotalBlocks * header.BlockSize);
            if (parsedOutputBytes != expandedSize)
                throw new InvalidDataException(
                    $"sparse 块展开总量 {parsedOutputBytes} 与头部声明 {expandedSize} 不一致");

            return new SparseImageSummary(
                true, expandedSize, header.BlockSize, header.TotalBlocks, header.TotalChunks);
        }

        /// <summary>Returns the expanded byte length of a raw or sparse image.</summary>
        public static long GetExpandedSize(string inputPath) => Inspect(inputPath).ExpandedSize;

        /// <summary>Returns whether the file starts with the Android sparse image magic.</summary>
        public static bool IsSparseFile(string inputPath)
        {
            string fullPath = RequireExistingFile(inputPath);
            using var stream = new FileStream(
                fullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.SequentialScan);
            return HasSparseMagic(stream, stream.Length);
        }

        /// <summary>
        /// Streams the expanded raw content of one image into <paramref name="output"/> at
        /// its current position. Raw inputs are copied verbatim. Dont-care regions and zero
        /// fill chunks are materialized as zeros; CRC32 chunks are skipped.
        /// </summary>
        public static void ExpandToStream(
            string inputPath,
            Stream output,
            Action<long>? onBytesWritten = null,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(output);
            string fullPath = RequireExistingFile(inputPath);
            using var input = new FileStream(
                fullPath, FileMode.Open, FileAccess.Read, FileShare.Read, CopyBufferSize, FileOptions.SequentialScan);
            long length = input.Length;

            if (!HasSparseMagic(input, length))
            {
                input.Position = 0;
                CopyRaw(input, output, length, onBytesWritten, cancellationToken);
                return;
            }

            SparseHeader header = ReadHeader(input, length);
            byte[]? fillBuffer = null;
            long totalOutput = 0;
            Span<byte> chunkHeader = stackalloc byte[ChunkHeaderSize];
            for (uint index = 0; index < header.TotalChunks; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (input.Position + header.ChunkHeaderSize > length)
                    throw new InvalidDataException($"sparse 镜像块列表被截断：第 {index} 个块头超出文件范围");

                input.ReadExactly(chunkHeader);
                ushort type = BinaryPrimitives.ReadUInt16LittleEndian(chunkHeader);
                uint blockCount = BinaryPrimitives.ReadUInt32LittleEndian(chunkHeader.Slice(4));
                uint totalSize = BinaryPrimitives.ReadUInt32LittleEndian(chunkHeader.Slice(8));
                long chunkStart = input.Position - ChunkHeaderSize;
                if (totalSize < header.ChunkHeaderSize || chunkStart + totalSize > length)
                    throw new InvalidDataException($"sparse 块 #{index} 大小超出镜像范围");

                int extraHeaderBytes = header.ChunkHeaderSize - ChunkHeaderSize;
                if (extraHeaderBytes > 0)
                {
                    input.Position += extraHeaderBytes;
                }

                long dataSize = totalSize - header.ChunkHeaderSize;
                long outputBytes = ValidateChunk(type, blockCount, dataSize, header.BlockSize);

                switch (type)
                {
                    case RawChunk:
                        CopyRaw(input, output, dataSize, onBytesWritten, cancellationToken);
                        break;

                    case FillChunk:
                    {
                        byte[] pattern = new byte[4];
                        input.ReadExactly(pattern);
                        if (pattern.All(value => value == 0))
                        {
                            WriteZeros(output, outputBytes, onBytesWritten, cancellationToken);
                        }
                        else
                        {
                            fillBuffer ??= new byte[CopyBufferSize];
                            FillPattern(fillBuffer, pattern);
                            WritePattern(output, fillBuffer, outputBytes, onBytesWritten, cancellationToken);
                        }
                        break;
                    }

                    case DontCareChunk:
                        WriteZeros(output, outputBytes, onBytesWritten, cancellationToken);
                        break;

                    case Crc32Chunk:
                    {
                        Span<byte> checksum = stackalloc byte[4];
                        input.ReadExactly(checksum);
                        break;
                    }
                }

                totalOutput = checked(totalOutput + outputBytes);
            }

            long expected = checked((long)header.TotalBlocks * header.BlockSize);
            if (totalOutput != expected)
                throw new InvalidDataException($"sparse 展开长度 {totalOutput} 与头部声明 {expected} 不一致");
        }

        /// <summary>
        /// Concatenates the expanded content of several inputs into one raw output file.
        /// The output is written to a sibling <c>.partial</c> file and moved into place on
        /// success, so a failed or cancelled merge never leaves a truncated image behind.
        /// </summary>
        public static long MergeToRaw(
            IReadOnlyList<string> inputPaths,
            string outputPath,
            Action<long, long>? onProgress = null,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(inputPaths);
            if (inputPaths.Count == 0)
                throw new ArgumentException("至少需要一个输入镜像", nameof(inputPaths));
            if (string.IsNullOrWhiteSpace(outputPath))
                throw new ArgumentException("缺少输出路径", nameof(outputPath));

            string fullOutput = Path.GetFullPath(outputPath);
            var inputs = new List<(string FullPath, SparseImageSummary Summary)>(inputPaths.Count);
            long totalBytes = 0;
            foreach (string input in inputPaths)
            {
                if (string.IsNullOrWhiteSpace(input))
                    throw new ArgumentException("输入镜像路径为空", nameof(inputPaths));
                string fullInput = RequireExistingFile(input);
                if (string.Equals(fullInput, fullOutput, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("输出文件不能与输入镜像相同");
                SparseImageSummary summary = Inspect(fullInput);
                inputs.Add((fullInput, summary));
                totalBytes = checked(totalBytes + summary.ExpandedSize);
            }

            string directory = Path.GetDirectoryName(fullOutput)
                ?? throw new InvalidOperationException("无法确定输出目录");
            Directory.CreateDirectory(directory);
            string partialPath = fullOutput + ".partial";
            TryDelete(partialPath);

            try
            {
                long completedBytes = 0;
                using (var output = new FileStream(
                           partialPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                           CopyBufferSize, FileOptions.SequentialScan))
                {
                    foreach ((string input, SparseImageSummary summary) in inputs)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        long before = completedBytes;
                        ExpandToStream(
                            input,
                            output,
                            written =>
                            {
                                completedBytes += written;
                                onProgress?.Invoke(completedBytes, totalBytes);
                            },
                            cancellationToken);
                        if (completedBytes - before != summary.ExpandedSize)
                            throw new InvalidDataException($"输入镜像在读取过程中发生变化：{Path.GetFileName(input)}");
                    }

                    output.SetLength(totalBytes);
                    output.Flush(true);
                }

                File.Move(partialPath, fullOutput, true);
                onProgress?.Invoke(totalBytes, totalBytes);
                return totalBytes;
            }
            catch
            {
                TryDelete(partialPath);
                throw;
            }
        }

        /// <summary>Asynchronous wrapper for <see cref="MergeToRaw"/>.</summary>
        public static Task<long> MergeToRawAsync(
            IReadOnlyList<string> inputPaths,
            string outputPath,
            Action<long, long>? onProgress = null,
            CancellationToken cancellationToken = default)
            => Task.Run(() => MergeToRaw(inputPaths, outputPath, onProgress, cancellationToken), cancellationToken);

        private static string RequireExistingFile(string inputPath)
        {
            if (string.IsNullOrWhiteSpace(inputPath))
                throw new ArgumentException("镜像路径为空", nameof(inputPath));
            string fullPath = Path.GetFullPath(inputPath);
            if (!File.Exists(fullPath))
                throw new FileNotFoundException("未找到镜像文件", fullPath);
            return fullPath;
        }

        private static bool HasSparseMagic(FileStream stream, long length)
        {
            if (length < 4)
                return false;
            Span<byte> magic = stackalloc byte[4];
            stream.Position = 0;
            stream.ReadExactly(magic);
            stream.Position = 0;
            return BinaryPrimitives.ReadUInt32LittleEndian(magic) == SparseMagic;
        }

        private static SparseHeader ReadHeader(FileStream stream, long length)
        {
            if (length < FileHeaderSize)
                throw new InvalidDataException("镜像文件长度不足以容纳 sparse 头部");

            Span<byte> header = stackalloc byte[FileHeaderSize];
            stream.Position = 0;
            stream.ReadExactly(header);
            uint magic = BinaryPrimitives.ReadUInt32LittleEndian(header);
            if (magic != SparseMagic)
                throw new InvalidDataException($"sparse 镜像魔数不匹配：0x{magic:X8}");
            ushort major = BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(4));
            ushort fileHeaderSize = BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(8));
            ushort chunkHeaderSize = BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(10));
            uint blockSize = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(12));
            uint totalBlocks = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(16));
            uint totalChunks = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(20));

            if (major != 1)
                throw new InvalidDataException($"不支持的 sparse 镜像主版本：{major}");
            if (fileHeaderSize < FileHeaderSize || fileHeaderSize > length)
                throw new InvalidDataException($"sparse 文件头长度无效：{fileHeaderSize}");
            if (chunkHeaderSize < ChunkHeaderSize)
                throw new InvalidDataException($"sparse 块头长度无效：{chunkHeaderSize}");
            if (blockSize == 0 || blockSize % 4 != 0)
                throw new InvalidDataException($"sparse 块大小无效：{blockSize}");

            try
            {
                _ = checked((long)totalBlocks * blockSize);
            }
            catch (OverflowException)
            {
                throw new InvalidDataException("sparse 镜像展开大小溢出");
            }

            stream.Position = fileHeaderSize;
            return new SparseHeader(fileHeaderSize, chunkHeaderSize, blockSize, totalBlocks, totalChunks);
        }

        private static long ValidateChunk(ushort type, uint blockCount, long dataSize, uint blockSize)
        {
            switch (type)
            {
                case RawChunk:
                {
                    long outputBytes = checked((long)blockCount * blockSize);
                    if (dataSize != outputBytes)
                        throw new InvalidDataException($"sparse 原始数据块载荷长度 {dataSize} 与块数声明 {outputBytes} 不一致");
                    return outputBytes;
                }
                case FillChunk:
                    if (dataSize != 4)
                        throw new InvalidDataException($"sparse 填充块载荷长度无效：{dataSize}");
                    return checked((long)blockCount * blockSize);
                case DontCareChunk:
                    if (dataSize != 0)
                        throw new InvalidDataException($"sparse 空块载荷长度无效：{dataSize}");
                    return checked((long)blockCount * blockSize);
                case Crc32Chunk:
                    if (dataSize != 4)
                        throw new InvalidDataException($"sparse 校验块载荷长度无效：{dataSize}");
                    return 0;
                default:
                    throw new InvalidDataException($"未知的 sparse 块类型：0x{type:X4}");
            }
        }

        private static void CopyRaw(
            Stream input,
            Stream output,
            long length,
            Action<long>? onBytesWritten,
            CancellationToken cancellationToken)
        {
            byte[] buffer = new byte[CopyBufferSize];
            long remaining = length;
            while (remaining > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int requested = (int)Math.Min(remaining, buffer.Length);
                int read = input.Read(buffer, 0, requested);
                if (read <= 0)
                    throw new InvalidDataException("镜像数据提前结束");
                output.Write(buffer, 0, read);
                remaining -= read;
                onBytesWritten?.Invoke(read);
            }
        }

        private static void FillPattern(byte[] buffer, byte[] pattern)
        {
            for (int offset = 0; offset + 4 <= buffer.Length; offset += 4)
            {
                buffer[offset] = pattern[0];
                buffer[offset + 1] = pattern[1];
                buffer[offset + 2] = pattern[2];
                buffer[offset + 3] = pattern[3];
            }
        }

        private static void WritePattern(
            Stream output,
            byte[] patternBuffer,
            long length,
            Action<long>? onBytesWritten,
            CancellationToken cancellationToken)
        {
            long remaining = length;
            while (remaining > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int chunk = (int)Math.Min(remaining, patternBuffer.Length);
                output.Write(patternBuffer, 0, chunk);
                remaining -= chunk;
                onBytesWritten?.Invoke(chunk);
            }
        }

        private static void WriteZeros(
            Stream output,
            long length,
            Action<long>? onBytesWritten,
            CancellationToken cancellationToken)
        {
            long remaining = length;
            while (remaining > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int chunk = (int)Math.Min(remaining, ZeroBuffer.Length);
                output.Write(ZeroBuffer, 0, chunk);
                remaining -= chunk;
                onBytesWritten?.Invoke(chunk);
            }
        }

        private static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch
            {
            }
        }
    }
}
