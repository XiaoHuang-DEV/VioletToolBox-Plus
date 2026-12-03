using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Threading;
using System.Threading.Tasks;
using Payload_Dumper_C_.Core;
using Xunit;

namespace VioletToolBox.Tests;

/// <summary>
/// R3P2 deterministic fuzz, truncation and limit coverage for
/// <see cref="ZipStoredEntryLocator"/> central-directory parsing. Malformed archives
/// must fail with a documented data/end-of-stream/entry-not-found exception; the
/// parser must not allocate the declared central directory beyond its 64 MiB cap or
/// iterate past the one-million entry cap.
/// </summary>
[Trait("Category", "Fuzz")]
public sealed class R3P2ZipLocatorFuzzTests
{
    private const int Seed = 12345;

    private static readonly Type[] Allowed =
    {
        typeof(InvalidDataException),
        typeof(EndOfStreamException),
        typeof(FileNotFoundException),
    };

    private static readonly Type[] Forbidden =
    {
        typeof(NullReferenceException),
        typeof(IndexOutOfRangeException),
        typeof(OutOfMemoryException),
        typeof(AccessViolationException),
    };

    [Fact]
    public async Task RandomBlobs_ListEntries_DoNotCrash()
    {
        var random = new Random(Seed);
        for (var i = 0; i < 120; i++)
        {
            var length = random.Next(0, 4097);
            var bytes = new byte[length];
            random.NextBytes(bytes);
            var reader = new ByteArrayReader(bytes);

            try
            {
                await ZipStoredEntryLocator.ListEntriesAsync(reader, CancellationToken.None);
            }
            catch (Exception ex) when (IsAllowed(ex))
            {
                continue;
            }
            catch (Exception ex) when (IsForbidden(ex))
            {
                Assert.Fail($"Fuzz input {i} escaped with forbidden exception: {ex.GetType().Name}");
                return;
            }
        }
    }

    [Fact]
    public async Task RandomBlobs_FindStoredEntry_DoNotCrash()
    {
        var random = new Random(Seed);
        for (var i = 0; i < 100; i++)
        {
            var length = random.Next(0, 4097);
            var bytes = new byte[length];
            random.NextBytes(bytes);
            var reader = new ByteArrayReader(bytes);

            try
            {
                await ZipStoredEntryLocator.TryGetStoredEntryAsync(reader, "payload.bin", CancellationToken.None);
            }
            catch (Exception ex) when (IsAllowed(ex))
            {
                continue;
            }
            catch (Exception ex) when (IsForbidden(ex))
            {
                Assert.Fail($"Fuzz input {i} escaped with forbidden exception: {ex.GetType().Name}");
                return;
            }
        }
    }

    [Fact]
    public async Task TruncatedValidZip_FailsExplicitly_OrKeepsEntrySize()
    {
        var payload = new byte[64];
        new Random(Seed).NextBytes(payload);
        var baseline = BuildValidZip(payload);

        for (var length = 0; length <= baseline.Length; length++)
        {
            var truncated = new byte[length];
            Array.Copy(baseline, truncated, length);
            var reader = new ByteArrayReader(truncated);

            (long DataOffset, long UncompressedSize) entry;
            try
            {
                entry = await ZipStoredEntryLocator.TryGetStoredEntryAsync(
                    reader, "payload.bin", CancellationToken.None);
            }
            catch (Exception ex) when (IsAllowed(ex))
            {
                continue;
            }

            if (length < baseline.Length)
            {
                Assert.Equal(payload.Length, entry.UncompressedSize);
                Assert.True(entry.DataOffset >= 0 && entry.DataOffset <= length);
            }
            else
            {
                Assert.Equal(payload.Length, entry.UncompressedSize);
            }
        }
    }

    [Fact]
    public async Task CentralDirectoryAboveSizeCap_IsRejected()
    {
        var data = new byte[22];
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0, 4), 0x06054b50);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(10, 2), 0);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(12, 4), 64u * 1024 * 1024 + 1);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(16, 4), 0);

        var exception = await Assert.ThrowsAsync<InvalidDataException>(async () =>
            await ZipStoredEntryLocator.ListEntriesAsync(new ByteArrayReader(data), CancellationToken.None));

        Assert.Contains("中央目录过大", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EntryCountAboveOneMillion_IsRejected()
    {
        // Layout: zip64 EOCD @0, zip64 locator @56, classic EOCD @76.
        var data = new byte[76 + 22];

        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0, 4), 0x06064b50);
        BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(32, 8), 1_000_001UL);
        BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(40, 8), 0UL);
        BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(48, 8), 0UL);

        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(56, 4), 0x07064b50);
        BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(64, 8), 0UL);

        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(76, 4), 0x06054b50);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(86, 2), 0xFFFF);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(88, 4), 0xFFFFFFFF);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(92, 4), 0xFFFFFFFF);

        var exception = await Assert.ThrowsAsync<InvalidDataException>(async () =>
            await ZipStoredEntryLocator.ListEntriesAsync(new ByteArrayReader(data), CancellationToken.None));

        Assert.Contains("条目数异常", exception.Message, StringComparison.Ordinal);
    }

    private static byte[] BuildValidZip(byte[] payload)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = zip.CreateEntry("payload.bin", CompressionLevel.NoCompression);
            using var stream = entry.Open();
            stream.Write(payload, 0, payload.Length);
        }
        return ms.ToArray();
    }

    private static bool IsAllowed(Exception ex) => MatchesAny(ex, Allowed);

    private static bool IsForbidden(Exception ex) => MatchesAny(ex, Forbidden);

    private static bool MatchesAny(Exception ex, Type[] types)
    {
        for (var current = ex; current is not null; current = current.InnerException)
        {
            foreach (var type in types)
            {
                if (current.GetType() == type) return true;
            }
        }
        return false;
    }

    private sealed class ByteArrayReader : IRandomAccessReader
    {
        private readonly byte[] _data;

        public ByteArrayReader(byte[] data) => _data = data;

        public long BytesRead { get; private set; }

        public ValueTask<long> GetSizeAsync(CancellationToken cancellationToken)
            => ValueTask.FromResult((long)_data.Length);

        public ValueTask<int> ReadAsync(long offset, Memory<byte> buffer, CancellationToken cancellationToken)
        {
            if (offset < 0 || offset >= _data.Length || buffer.Length == 0)
            {
                return ValueTask.FromResult(0);
            }

            var available = (int)Math.Min(buffer.Length, _data.Length - offset);
            _data.AsSpan((int)offset, available).CopyTo(buffer.Span);
            BytesRead += available;
            return ValueTask.FromResult(available);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
