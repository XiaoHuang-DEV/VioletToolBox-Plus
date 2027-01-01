using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using VioletToolBox.Core.Firehose;
using Xunit;

namespace VioletToolBox.Tests
{
    public sealed class SparseImageMergerTests : IDisposable
    {
        private const uint BlockSize = 4096;

        private readonly string _root;

        public SparseImageMergerTests()
        {
            _root = Path.Combine(Path.GetTempPath(), "vtb-sparse-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
        }

        public void Dispose()
        {
            try { Directory.Delete(_root, true); } catch { }
        }

        [Fact]
        public void InspectReportsRawAndSparseSizes()
        {
            string rawPath = Write("raw.bin", Pattern(100, 3, 1));
            SparseImageSummary raw = SparseImageMerger.Inspect(rawPath);
            Assert.False(raw.IsSparse);
            Assert.Equal(100L, raw.ExpandedSize);
            Assert.False(SparseImageMerger.IsSparseFile(rawPath));

            byte[] payload = Pattern(4096, 7, 2);
            string sparsePath = Write("sparse.img", BuildSparse(3,
                RawChunkData(payload),
                FillChunk(0x11223344, 1),
                DontCareChunk(1),
                Crc32Chunk()));
            SparseImageSummary sparse = SparseImageMerger.Inspect(sparsePath);
            Assert.True(sparse.IsSparse);
            Assert.Equal(12288L, sparse.ExpandedSize);
            Assert.Equal(BlockSize, sparse.BlockSize);
            Assert.Equal(3u, sparse.TotalBlocks);
            Assert.Equal(4u, sparse.TotalChunks);
            Assert.True(SparseImageMerger.IsSparseFile(sparsePath));
            Assert.Equal(12288L, SparseImageMerger.GetExpandedSize(sparsePath));
        }

        [Fact]
        public void MergeToRawConcatenatesSparseAndRawInputsInOrder()
        {
            byte[] payloadA = Pattern(4096, 11, 3);
            byte[] payloadC = Pattern(4096, 13, 5);
            byte[] rawB = Pattern(700, 17, 7);
            string sparseA = Write("a.img", BuildSparse(2,
                RawChunkData(payloadA),
                FillChunk(0xAABBCCDD, 1)));
            string rawPath = Write("b.bin", rawB);
            string sparseC = Write("c.img", BuildSparse(2,
                DontCareChunk(1),
                RawChunkData(payloadC)));

            byte[] expected = Concat(
                payloadA,
                FillBytes(0xAABBCCDD, 4096),
                rawB,
                new byte[4096],
                payloadC);

            string outputPath = Path.Combine(_root, "out", "merged.raw");
            var progress = new List<(long Done, long Total)>();
            long written = SparseImageMerger.MergeToRaw(
                new[] { sparseA, rawPath, sparseC }, outputPath, (done, total) => progress.Add((done, total)));

            Assert.Equal(expected.LongLength, written);
            Assert.Equal(expected, File.ReadAllBytes(outputPath));
            Assert.False(File.Exists(outputPath + ".partial"));
            Assert.NotEmpty(progress);
            Assert.True(progress.Last().Done == expected.LongLength && progress.Last().Total == expected.LongLength);
            for (int i = 1; i < progress.Count; i++)
            {
                Assert.True(progress[i].Done >= progress[i - 1].Done, "progress must be monotonic");
                Assert.Equal(expected.LongLength, progress[i].Total);
            }
        }

        [Fact]
        public void FillChunkRepeatsTheRawFourBytePattern()
        {
            byte[] fillPayload = { 0x01, 0x02, 0x03, 0x04 };
            byte[] sparse = BuildSparseWithBlockSize(4, 3, Chunk(0xCAC2, 3, fillPayload));
            string path = Write("fill.img", sparse);
            using var output = new MemoryStream();
            SparseImageMerger.ExpandToStream(path, output);
            Assert.Equal(new byte[] { 1, 2, 3, 4, 1, 2, 3, 4, 1, 2, 3, 4 }, output.ToArray());
        }

        [Fact]
        public void ExpandToStreamAppendsAtCurrentPosition()
        {
            string rawPath = Write("raw.bin", new byte[] { 9, 8, 7 });
            using var output = new MemoryStream();
            output.Write(new byte[] { 1, 2 });
            SparseImageMerger.ExpandToStream(rawPath, output);
            Assert.Equal(new byte[] { 1, 2, 9, 8, 7 }, output.ToArray());
            Assert.Equal(5, output.Position);
        }

        [Fact]
        public void ExpandToStreamHandlesMoreThanTwoGigabytes()
        {
            const uint totalBlocks = 524288; // 524288 * 4096 = 2 GiB
            string path = Write("huge-sparse.img", BuildSparse(totalBlocks,
                FillChunk(0x11223344, totalBlocks)));

            SparseImageSummary summary = SparseImageMerger.Inspect(path);
            Assert.True(summary.IsSparse);
            Assert.Equal(2L * 1024 * 1024 * 1024, summary.ExpandedSize);

            long reported = 0;
            var sink = new CountingStream();
            SparseImageMerger.ExpandToStream(path, sink, written => reported += written);
            Assert.Equal(2L * 1024 * 1024 * 1024, sink.Written);
            Assert.Equal(2L * 1024 * 1024 * 1024, reported);
        }

        [Fact]
        public void InspectRejectsMalformedSparseImages()
        {
            // Unknown chunk type.
            AssertInvalid("unknown.img", BuildSparse(1, Chunk(0xCAF5, 1, new byte[4])));

            // Raw chunk payload does not match the declared block count.
            AssertInvalid("raw-short.img", BuildSparse(1, Chunk(0xCAC1, 1, new byte[16])));

            // Fill payload must be four bytes.
            AssertInvalid("fill-bad.img", BuildSparse(1, Chunk(0xCAC2, 1, new byte[8])));

            // Dont-care chunk must not carry payload.
            AssertInvalid("dontcare-bad.img", BuildSparse(1, Chunk(0xCAC3, 1, new byte[4])));

            // CRC chunk payload must be four bytes.
            AssertInvalid("crc-bad.img", BuildSparse(1, Chunk(0xCAC4, 0, new byte[2])));

            // Chunks expand to fewer blocks than the header declares.
            AssertInvalid("sum-mismatch.img", BuildSparse(3, DontCareChunk(2)));

            // Truncated chunk list.
            byte[] truncated = BuildSparse(1, RawChunkData(new byte[4096]));
            AssertInvalid("truncated.img", truncated.AsSpan(0, truncated.Length - 100).ToArray());

            // Unsupported major version.
            byte[] badVersion = BuildSparse(1, DontCareChunk(1));
            BinaryPrimitives.WriteUInt16LittleEndian(badVersion.AsSpan(4), 2);
            AssertInvalid("bad-version.img", badVersion);

            // Zero block size.
            byte[] zeroBlock = BuildSparse(1, DontCareChunk(1));
            BinaryPrimitives.WriteUInt32LittleEndian(zeroBlock.AsSpan(12), 0);
            AssertInvalid("zero-block.img", zeroBlock);
        }

        [Fact]
        public void MergeToRawRejectsInvalidArgumentsAndLeavesExistingFilesUntouched()
        {
            string rawPath = Write("ok.bin", Pattern(32, 5, 1));
            string outputPath = Path.Combine(_root, "out.raw");

            Assert.Throws<ArgumentException>(() =>
                SparseImageMerger.MergeToRaw(Array.Empty<string>(), outputPath));
            Assert.Throws<FileNotFoundException>(() =>
                SparseImageMerger.MergeToRaw(new[] { Path.Combine(_root, "missing.bin") }, outputPath));
            Assert.Throws<InvalidOperationException>(() =>
                SparseImageMerger.MergeToRaw(new[] { rawPath }, rawPath));

            // Inputs are validated before any output file is touched.
            string badPath = Write("bad.img", BuildSparse(1, Chunk(0xCAF5, 1, new byte[4])));
            File.WriteAllBytes(outputPath, new byte[] { 0x55, 0x66 });
            File.WriteAllBytes(outputPath + ".partial", new byte[] { 0x77 });
            Assert.Throws<InvalidDataException>(() =>
                SparseImageMerger.MergeToRaw(new[] { rawPath, badPath }, outputPath));
            Assert.Equal(new byte[] { 0x77 }, File.ReadAllBytes(outputPath + ".partial"));
            Assert.Equal(new byte[] { 0x55, 0x66 }, File.ReadAllBytes(outputPath));

            // A successful merge replaces the stale partial and promotes the new output.
            byte[] content = Pattern(64, 7, 3);
            string secondRaw = Write("second.bin", content);
            long written = SparseImageMerger.MergeToRaw(new[] { secondRaw }, outputPath);
            Assert.Equal(content.LongLength, written);
            Assert.Equal(content, File.ReadAllBytes(outputPath));
            Assert.False(File.Exists(outputPath + ".partial"));
        }

        [Fact]
        public void MergeToRawHonorsCancellationAndRemovesPartialOutput()
        {
            string largePath = Write("large.bin", new byte[3 * 1024 * 1024]);
            string outputPath = Path.Combine(_root, "cancel.raw");
            using var cts = new CancellationTokenSource();

            Assert.ThrowsAny<OperationCanceledException>(() =>
                SparseImageMerger.MergeToRaw(
                    new[] { largePath }, outputPath,
                    (_, _) => cts.Cancel(),
                    cts.Token));

            Assert.False(File.Exists(outputPath));
            Assert.False(File.Exists(outputPath + ".partial"));
        }

        private void AssertInvalid(string fileName, byte[] content)
        {
            string path = Write(fileName, content);
            Assert.Throws<InvalidDataException>(() => SparseImageMerger.Inspect(path));
            Assert.Throws<InvalidDataException>(() =>
            {
                using var sink = new MemoryStream();
                SparseImageMerger.ExpandToStream(path, sink);
            });
        }

        private string Write(string fileName, byte[] content)
        {
            string path = Path.Combine(_root, fileName);
            File.WriteAllBytes(path, content);
            return path;
        }

        private static byte[] Pattern(int length, int multiplier, int addend)
        {
            byte[] data = new byte[length];
            for (int i = 0; i < length; i++)
                data[i] = (byte)((i * multiplier + addend) & 0xFF);
            return data;
        }

        private static byte[] FillBytes(uint value, int length)
        {
            byte[] pattern = BitConverter.GetBytes(value);
            byte[] data = new byte[length];
            for (int i = 0; i < length; i++)
                data[i] = pattern[i % 4];
            return data;
        }

        private static byte[] Concat(params byte[][] parts)
        {
            using var stream = new MemoryStream();
            foreach (byte[] part in parts)
                stream.Write(part);
            return stream.ToArray();
        }

        private static byte[] BuildSparse(uint totalBlocks, params byte[][] chunks)
            => BuildSparseWithBlockSize(BlockSize, totalBlocks, chunks);

        private static byte[] BuildSparseWithBlockSize(uint blockSize, uint totalBlocks, params byte[][] chunks)
        {
            byte[] header = new byte[28];
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0), SparseImageMerger.SparseMagic);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4), 1);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(6), 0);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(8), 28);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(10), 12);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(12), blockSize);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(16), totalBlocks);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(20), (uint)chunks.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(24), 0);
            return Concat(new[] { header }.Concat(chunks).ToArray());
        }

        private static byte[] Chunk(ushort type, uint blockCount, byte[] payload)
        {
            byte[] header = new byte[12];
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(0), type);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(2), 0);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), blockCount);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(8), (uint)(12 + payload.Length));
            return Concat(header, payload);
        }

        private static byte[] RawChunkData(byte[] payload) => Chunk(0xCAC1, (uint)(payload.Length / BlockSize), payload);
        private static byte[] FillChunk(uint value, uint blocks) => Chunk(0xCAC2, blocks, BitConverter.GetBytes(value));
        private static byte[] DontCareChunk(uint blocks) => Chunk(0xCAC3, blocks, Array.Empty<byte>());
        private static byte[] Crc32Chunk() => Chunk(0xCAC4, 0, BitConverter.GetBytes(0x12345678u));

        private sealed class CountingStream : Stream
        {
            public long Written { get; private set; }

            public override bool CanRead => false;
            public override bool CanSeek => false;
            public override bool CanWrite => true;
            public override long Length => Written;
            public override long Position
            {
                get => Written;
                set => throw new NotSupportedException();
            }

            public override void Flush() { }
            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();

            public override void Write(byte[] buffer, int offset, int count)
            {
                Written += count;
            }
        }
    }
}
