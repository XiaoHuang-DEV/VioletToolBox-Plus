using System.Buffers;
using System.Buffers.Binary;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using ChromeosUpdateEngine;
using Google.Protobuf;
using Google.Protobuf.Collections;
using Microsoft.Win32.SafeHandles;
using VioletToolBox.Core;

namespace Payload_Dumper_C_.Core;

public sealed record PayloadContext(
    IRandomAccessReader Reader,
    DeltaArchiveManifest Manifest,
    long BlockSize,
    long DataOffset,
    long PayloadSize);

public sealed record PartitionInfo(
    string Name,
    long SizeBytes,
    string SizeReadable);

public static class PayloadProcessing
{
    internal const long MaxPayloadBytes = 16L * 1024 * 1024 * 1024;
    internal const long MaxPartitionBytes = 16L * 1024 * 1024 * 1024;
    internal const long MaxTotalExtractBytes = 32L * 1024 * 1024 * 1024;
    internal const int MaxMetadataBytes = 64 * 1024 * 1024;
    internal const long MaxManifestBytes = 64L * 1024 * 1024;
    internal const long MaxMetadataSignatureBytes = 64L * 1024 * 1024;
    internal const long MaxOperationDataBytes = 4L * 1024 * 1024 * 1024;

    private static async ValueTask<bool> IsZipAsync(IRandomAccessReader reader, CancellationToken cancellationToken)
    {
        var sig = await reader.ReadExactlyAsync(0, 4, cancellationToken).ConfigureAwait(false);
        return sig.Length == 4 &&
               sig[0] == (byte)'P' &&
               sig[1] == (byte)'K' &&
               (sig[2] == 3 || sig[2] == 5 || sig[2] == 7);
    }

    internal static async Task<(string TempPath, long PayloadSize)> ExtractPayloadFromLocalZipAsync(
        string zipPath,
        Action<string>? log,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        return await Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();

            using var zipFs = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var zip = new ZipArchive(zipFs, ZipArchiveMode.Read, leaveOpen: false);

            ZipArchiveEntry? entry = zip.GetEntry("payload.bin");
            if (entry is null)
            {
                foreach (var e in zip.Entries)
                {
                    if (e.FullName.EndsWith("payload.bin", StringComparison.OrdinalIgnoreCase))
                    {
                        entry = e;
                        break;
                    }
                }
            }

            if (entry is null) throw new InvalidDataException("OTA ZIP 内没有 payload.bin");

            long totalSize = entry.Length;
            if (totalSize <= 0 || totalSize > MaxPayloadBytes)
                throw new InvalidDataException($"payload.bin 大小异常: {totalSize} 字节（上限 {MaxPayloadBytes}）");
            log?.Invoke($"正在从 ZIP 解压 payload.bin ({ToReadableSize(totalSize)})，可能需要几分钟...");
            progress?.Report(0);

            string tempPath = Path.Combine(System.IO.Path.GetTempPath(), $"payload_{Guid.NewGuid():N}.bin");
            var tempRoot = Path.GetPathRoot(tempPath);
            if (!string.IsNullOrWhiteSpace(tempRoot))
            {
                var available = new DriveInfo(tempRoot).AvailableFreeSpace;
                if (available < totalSize + (256L * 1024 * 1024))
                    throw new InvalidDataException($"临时磁盘剩余空间不足，无法解压 payload.bin：需要 {totalSize} 字节");
            }
            var buffer = ArrayPool<byte>.Shared.Rent(1 << 20);
            try
            {
                using var inStream = entry.Open();
                using var outFs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, FileOptions.SequentialScan);

                long readTotal = 0;
                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    int read = inStream.Read(buffer, 0, buffer.Length);
                    if (read == 0) break;
                    readTotal += read;
                    if (readTotal > MaxPayloadBytes)
                        throw new InvalidDataException($"payload.bin 实际解压大小超过上限 {MaxPayloadBytes} 字节，已中止");
                    outFs.Write(buffer, 0, read);
                    if (totalSize > 0)
                    {
                        double percent = Math.Min(100d, readTotal * 100d / totalSize);
                        progress?.Report(percent);
                    }
                }
                outFs.Flush();
            }
            catch
            {
                try { File.Delete(tempPath); } catch { }
                throw;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }

            progress?.Report(100);
            log?.Invoke("payload.bin 解压完成");
            return (tempPath, totalSize);
        }, cancellationToken).ConfigureAwait(false);
    }

    public static async ValueTask<IRandomAccessReader> OpenSourceAsync(
        string pathOrUrl,
        CancellationToken cancellationToken,
        IReadOnlyDictionary<string, string>? headers = null,
        string? expectedSha256 = null)
    {
        if (string.IsNullOrWhiteSpace(pathOrUrl))
        {
            throw new FileNotFoundException("找不到文件或不是有效 URL: ");
        }

        if (File.Exists(pathOrUrl))
        {
            var localReader = new LocalFileReader(pathOrUrl);
            if (!string.IsNullOrWhiteSpace(expectedSha256))
            {
                await VerifySha256Async(localReader, expectedSha256, cancellationToken).ConfigureAwait(false);
            }
            return localReader;
        }

        if (Uri.TryCreate(pathOrUrl, UriKind.Absolute, out var uri))
        {
            if (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            {
                var remoteReader = await HttpRangeReader.CreateAsync(pathOrUrl, headers, cancellationToken).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(expectedSha256))
                {
                    await VerifySha256Async(remoteReader, expectedSha256, cancellationToken).ConfigureAwait(false);
                }
                return remoteReader;
            }

            if (!string.Equals(uri.Scheme, Uri.UriSchemeFile, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"仅支持 http/https 下载源，当前协议: {uri.Scheme}");
            }
        }

        throw new FileNotFoundException($"找不到文件或不是有效 URL: {pathOrUrl}");
    }

    private static async Task VerifySha256Async(
        IRandomAccessReader reader,
        string expectedHex,
        CancellationToken cancellationToken)
    {
        var expected = expectedHex.Trim().Replace("-", string.Empty, StringComparison.Ordinal);
        bool validHex = expected.Length == 64 && expected.All(ch =>
            ch is >= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F');
        if (!validHex)
        {
            throw new InvalidDataException($"声明 SHA-256 格式无效: {expectedHex}");
        }

        long size = await reader.GetSizeAsync(cancellationToken).ConfigureAwait(false);
        if (size < 0) throw new InvalidDataException("源大小无效，无法校验哈希");

        using var sha = SHA256.Create();
        var buffer = new byte[1 << 20];
        long offset = 0;
        while (offset < size)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int toRead = (int)Math.Min(buffer.Length, size - offset);
            int read = await reader.ReadAsync(offset, buffer.AsMemory(0, toRead), cancellationToken).ConfigureAwait(false);
            if (read <= 0) throw new EndOfStreamException("哈希校验读取不完整");
            sha.TransformBlock(buffer, 0, read, null, 0);
            offset += read;
        }
        sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);

        var actual = Convert.ToHexString(sha.Hash!).ToLowerInvariant();
        if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("包级 SHA-256 校验失败");
        }
    }

    public static async ValueTask<(IRandomAccessReader PayloadReader, long PayloadSize)> OpenPayloadReaderAsync(
        IRandomAccessReader source,
        CancellationToken cancellationToken,
        Action<string>? log = null,
        IProgress<double>? extractProgress = null,
        bool eagerExtract = true)
    {
        bool isZip = await IsZipAsync(source, cancellationToken).ConfigureAwait(false);

        ZipStoredEntryLocator.ZipEntryInfo? exactInfo = null;
        try
        {
            exactInfo = await ZipStoredEntryLocator.LocateStoredEntryInfoAsync(source, "payload.bin", cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            exactInfo = null;
        }

        if (exactInfo is { } exact)
        {
            await ZipStoredEntryLocator.VerifyStoredEntryCrcAsync(source, exact, cancellationToken).ConfigureAwait(false);
            return (new SubrangeReader(source, exact.DataOffset, exact.UncompressedSize), exact.UncompressedSize);
        }

        if (isZip)
        {
            ZipStoredEntryLocator.ZipEntryInfo? suffixInfo = null;
            try
            {
                suffixInfo = await ZipStoredEntryLocator.LocateStoredEntryInfoBySuffixAsync(source, "payload.bin", cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                suffixInfo = null;
            }

            if (suffixInfo is { } suffix)
            {
                await ZipStoredEntryLocator.VerifyStoredEntryCrcAsync(source, suffix, cancellationToken).ConfigureAwait(false);
                return (new SubrangeReader(source, suffix.DataOffset, suffix.UncompressedSize), suffix.UncompressedSize);
            }

            if (source is LocalFileReader lf)
                {
                    if (!eagerExtract)
                    {
                        var lazy = new ZipPayloadLazyReader(lf.Path, log);
                        long lazyPayloadSize = await lazy.GetSizeAsync(cancellationToken).ConfigureAwait(false);
                        return (lazy, lazyPayloadSize);
                    }

                    var (tempPath, payloadSize) = await ExtractPayloadFromLocalZipAsync(lf.Path, log, extractProgress, cancellationToken).ConfigureAwait(false);
                    return (new TempFileReader(tempPath), payloadSize);
                }

                throw new InvalidDataException("检测到输入是 ZIP，但无法定位 payload.bin。请先下载并解压得到 payload.bin 再导入。");
            }

        long sz = await source.GetSizeAsync(cancellationToken).ConfigureAwait(false);
        return (source, sz);
    }

    public static async ValueTask<PayloadContext> ReadManifestAsync(IRandomAccessReader payloadReader, CancellationToken cancellationToken)
    {
        long payloadSize = await payloadReader.GetSizeAsync(cancellationToken).ConfigureAwait(false);
        var header = await payloadReader.ReadExactlyAsync(0, 24, cancellationToken).ConfigureAwait(false);

        if (!header.AsSpan(0, 4).SequenceEqual("CrAU"u8))
        {
            if (header[0] == (byte)'P' && header[1] == (byte)'K')
            {
                throw new InvalidDataException("检测到 ZIP 文件头(PK)。请确认选择的是 payload.bin，或选择包含 payload.bin 的 OTA ZIP。");
            }
            throw new InvalidDataException("payload.bin magic 不正确");
        }

        ulong fileFormatVersion = BinaryPrimitives.ReadUInt64BigEndian(header.AsSpan(4, 8));
        if (fileFormatVersion != 2)
        {
            throw new InvalidDataException($"不支持的 payload 版本: {fileFormatVersion}");
        }

        ulong manifestSize = BinaryPrimitives.ReadUInt64BigEndian(header.AsSpan(12, 8));
        uint metadataSignatureSize = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(20, 4));

        if (manifestSize > int.MaxValue || manifestSize > MaxManifestBytes)
        {
            throw new InvalidDataException($"manifest 过大: {manifestSize}");
        }
        if (metadataSignatureSize > int.MaxValue || metadataSignatureSize > MaxMetadataSignatureBytes)
        {
            throw new InvalidDataException($"metadata 签名区过大: {metadataSignatureSize}");
        }

        const long HeaderSize = 24;
        if (payloadSize < HeaderSize)
        {
            throw new InvalidDataException($"payload 文件过小: {payloadSize} 字节");
        }

        long manifestEnd = checked(HeaderSize + (long)manifestSize);
        if (manifestEnd > payloadSize)
        {
            throw new InvalidDataException($"manifest 偏移或长度超出 payload 文件: {manifestEnd}/{payloadSize}");
        }
        long signatureEnd = checked(manifestEnd + metadataSignatureSize);
        if (metadataSignatureSize > 0 && signatureEnd > payloadSize)
        {
            throw new InvalidDataException($"metadata 签名区超出 payload 文件: {signatureEnd}/{payloadSize}");
        }

        long fp = HeaderSize;
        var manifestBytes = await payloadReader.ReadExactlyAsync(fp, (int)manifestSize, cancellationToken).ConfigureAwait(false);
        fp = manifestEnd;

        if (metadataSignatureSize > 0)
        {
            var _ = await payloadReader.ReadExactlyAsync(fp, checked((int)metadataSignatureSize), cancellationToken).ConfigureAwait(false);
            fp = signatureEnd;
        }

        long dataOffset = fp;

        var manifest = new DeltaArchiveManifest();
        manifest.MergeFrom(manifestBytes);

        PayloadBounds.ValidateBlockSize(manifest.BlockSize, "manifest");

        return new PayloadContext(payloadReader, manifest, (long)manifest.BlockSize, dataOffset, payloadSize);
    }

    public static IReadOnlyList<PartitionInfo> GetPartitions(PayloadContext ctx)
    {
        var results = new List<PartitionInfo>(ctx.Manifest.Partitions.Count);
        foreach (var p in ctx.Manifest.Partitions)
        {
            long endBlock = 0;
            foreach (var op in p.Operations)
            {
                foreach (var ext in op.DstExtents)
                {
                    var (start, num, _) = PayloadBounds.ValidateExtent(
                        ext.StartBlock, ext.NumBlocks, ctx.BlockSize, "partition extent");
                    long e = checked(start + num);
                    if (e > endBlock) endBlock = e;
                }
            }

            long bytes = checked(endBlock * ctx.BlockSize);
            results.Add(new PartitionInfo(p.PartitionName, bytes, ToReadableSize(bytes)));
        }

        results.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        return results;
    }

    public static async Task<(string OutputPath, string Text)> ExtractAndroidMetadataAsync(
        IRandomAccessReader source,
        string outDir,
        CancellationToken cancellationToken)
    {
        byte[] data = await ReadAndroidMetadataBytesAsync(source, cancellationToken).ConfigureAwait(false);

        Directory.CreateDirectory(outDir);
        string outputPath = Path.Combine(outDir, "metadata");
        await File.WriteAllBytesAsync(outputPath, data, cancellationToken).ConfigureAwait(false);

        return (outputPath, DecodeAndroidMetadata(data));
    }

    public static async Task<string> ReadAndroidMetadataTextAsync(
        IRandomAccessReader source,
        CancellationToken cancellationToken)
    {
        byte[] data = await ReadAndroidMetadataBytesAsync(source, cancellationToken).ConfigureAwait(false);
        return DecodeAndroidMetadata(data);
    }

    private static async Task<byte[]> ReadAndroidMetadataBytesAsync(
        IRandomAccessReader source,
        CancellationToken cancellationToken)
    {
        try
        {
            var (off, size) = await ZipStoredEntryLocator.TryGetStoredEntryAsync(source, "META-INF/com/android/metadata", cancellationToken)
                .ConfigureAwait(false);

            if (size < 0 || size > MaxMetadataBytes) throw new InvalidDataException($"metadata 大小异常: {size}");
            return await source.ReadExactlyAsync(off, (int)size, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            bool isZip = await IsZipAsync(source, cancellationToken).ConfigureAwait(false);
            if (!isZip) throw;

            if (source is not LocalFileReader lf)
            {
                throw new InvalidDataException("远程 ZIP 的 metadata 可能被压缩，暂不支持直接提取。请先下载到本地再操作。");
            }

            return await Task.Run(() =>
            {
                using var zipFs = new FileStream(lf.Path, FileMode.Open, FileAccess.Read, FileShare.Read);
                using var zip = new ZipArchive(zipFs, ZipArchiveMode.Read, leaveOpen: false);
                var entry = zip.GetEntry("META-INF/com/android/metadata");
                if (entry is null) throw new InvalidDataException("OTA ZIP 内没有 META-INF/com/android/metadata");
                if (entry.Length < 0 || entry.Length > MaxMetadataBytes)
                    throw new InvalidDataException($"metadata 大小异常: {entry.Length}");

                using var s = entry.Open();
                using var ms = new MemoryStream(entry.Length > 0 ? (int)entry.Length : 0);
                var buffer = new byte[81920];
                long total = 0;
                while (true)
                {
                    int read = s.Read(buffer, 0, buffer.Length);
                    if (read == 0) break;
                    total += read;
                    if (total > MaxMetadataBytes)
                        throw new InvalidDataException($"metadata 实际大小超过上限 {MaxMetadataBytes} 字节");
                    ms.Write(buffer, 0, read);
                }
                return ms.ToArray();
            }, cancellationToken).ConfigureAwait(false);
        }
    }

    private static string DecodeAndroidMetadata(byte[] data)
    {
        try
        {
            return System.Text.Encoding.UTF8.GetString(data);
        }
        catch
        {
            return System.Text.Encoding.Latin1.GetString(data);
        }
    }

    public static async Task ExtractPartitionsAsync(
        PayloadContext ctx,
        IReadOnlySet<string> partitions,
        string outDir,
        int workers,
        Action<string> log,
        IProgress<(long DoneBytes, long TotalBytes)> progress,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(outDir);

        if (partitions.Count == 0)
            throw new InvalidOperationException("未选择任何要提取的分区。");
        var partitionUpdates = ctx.Manifest.Partitions.Where(p => partitions.Contains(p.PartitionName)).ToList();
        if (partitionUpdates.Count == 0)
            throw new InvalidDataException("所选分区在 payload manifest 中不存在，未生成任何镜像。");

        long totalBytes = PayloadBounds.CheckedSum(
            partitionUpdates.SelectMany(p => p.Operations)
                .Select(op => ComputeOperationOutputSizeBytes(ctx, op)));
        if (totalBytes > MaxTotalExtractBytes)
            throw new InvalidDataException($"所选分区总解压大小 {totalBytes} 超过上限 {MaxTotalExtractBytes} 字节");
        long doneBytes = 0;
        progress.Report((doneBytes, totalBytes));

        void ReportWrittenBytes(long bytes)
        {
            if (bytes <= 0) return;
            long value = Interlocked.Add(ref doneBytes, bytes);
            progress.Report((Math.Min(value, totalBytes), totalBytes));
        }

        foreach (var partition in partitionUpdates)
        {
            cancellationToken.ThrowIfCancellationRequested();

            string name = SafePath.ValidatePartitionName(partition.PartitionName);
            string outPath = SafePath.CombineUnderRoot(outDir, $"{name}.img");
            string partialPath = $"{outPath}.partial";

            long outputSize = ComputePartitionOutputSizeBytes(ctx, partition);
            if (outputSize <= 0 || outputSize > MaxPartitionBytes)
                throw new InvalidDataException($"分区 {name} 输出大小异常: {outputSize} 字节（上限 {MaxPartitionBytes}）");
            if (File.Exists(outPath))
                throw new InvalidOperationException($"目标镜像已存在，拒绝覆盖：{System.IO.Path.GetFileName(outPath)}");
            var root = Path.GetPathRoot(outDir);
            if (!string.IsNullOrWhiteSpace(root))
            {
                var available = new DriveInfo(root).AvailableFreeSpace;
                if (available < outputSize + (512L * 1024 * 1024))
                    throw new InvalidDataException($"磁盘剩余空间不足，无法导出 {name}: 需要 {outputSize} 字节");
            }
            log($"开始导出: {name} ({ToReadableSize(outputSize)})");

            TryDeleteFile(partialPath);
            try
            {
                await using (var outStream = new FileStream(partialPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read, 1 << 20, FileOptions.Asynchronous | FileOptions.RandomAccess))
                {
                    outStream.SetLength(outputSize);
                    var handle = outStream.SafeFileHandle;

                    using var sem = new SemaphoreSlim(Math.Max(1, workers), Math.Max(1, workers));
                    using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    var opTasks = new List<Task>(partition.Operations.Count);

                    try
                    {
                        foreach (var op in partition.Operations)
                        {
                            await sem.WaitAsync(linkedCts.Token).ConfigureAwait(false);
                            opTasks.Add(Task.Run(async () =>
                            {
                                try
                                {
                                    await ApplyOperationAsync(ctx, op, handle, ReportWrittenBytes, linkedCts.Token).ConfigureAwait(false);
                                }
                                catch
                                {
                                    linkedCts.Cancel();
                                    throw;
                                }
                                finally
                                {
                                    sem.Release();
                                }
                            }, CancellationToken.None));
                        }

                        await Task.WhenAll(opTasks).ConfigureAwait(false);
                    }
                    catch
                    {
                        linkedCts.Cancel();
                        try
                        {
                            await Task.WhenAll(opTasks).ConfigureAwait(false);
                        }
                        catch
                        {
                        }
                        throw;
                    }
                }

                File.Move(partialPath, outPath, false);
                log($"完成导出: {name}");
            }
            catch
            {
                TryDeleteFile(partialPath);
                throw;
            }
        }

        progress.Report((totalBytes, totalBytes));
    }

    private static long ComputeOperationOutputSizeBytes(PayloadContext ctx, InstallOperation op)
    {
        return PayloadBounds.CheckedSum(
            op.DstExtents.Select(ext =>
                PayloadBounds.ValidateExtent(ext.StartBlock, ext.NumBlocks, ctx.BlockSize, "operation extent").Bytes));
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
        }
    }

    private static long ComputePartitionOutputSizeBytes(PayloadContext ctx, PartitionUpdate p)
    {
        long endBlock = 0;
        foreach (var op in p.Operations)
        {
            foreach (var ext in op.DstExtents)
            {
                var (start, num, _) = PayloadBounds.ValidateExtent(
                    ext.StartBlock, ext.NumBlocks, ctx.BlockSize, "partition extent");
                long e = checked(start + num);
                if (e > endBlock) endBlock = e;
            }
        }
        return checked(endBlock * ctx.BlockSize);
    }

    private static async Task ApplyOperationAsync(
        PayloadContext ctx,
        InstallOperation op,
        SafeFileHandle outHandle,
        Action<long> reportWrittenBytes,
        CancellationToken cancellationToken)
    {
        if (op.DataOffset > (ulong)long.MaxValue)
            throw new InvalidDataException($"operation data offset exceeds the signed 64-bit range: {op.DataOffset}");
        if (op.DataLength > (ulong)long.MaxValue)
            throw new InvalidDataException($"operation data length exceeds the signed 64-bit range: {op.DataLength}");

        long dataOffset = checked(ctx.DataOffset + (long)op.DataOffset);
        long dataLengthLong = (long)op.DataLength;
        if (dataOffset < 0) throw new InvalidDataException($"operation data 偏移无效: {dataOffset}");
        if (dataLengthLong < 0 || dataLengthLong > MaxOperationDataBytes || dataLengthLong > int.MaxValue)
            throw new InvalidDataException($"data_length 过大: {dataLengthLong}");
        long dataEnd = checked(dataOffset + dataLengthLong);
        if (dataEnd > ctx.PayloadSize)
            throw new InvalidDataException($"operation 数据超出 payload 文件: {dataEnd}/{ctx.PayloadSize}");
        if (op.SrcSha256Hash is { Length: > 0 }) throw new NotSupportedException("暂不支持差分 OTA（包含 src_sha256_hash）");

        long expectedOutputBytes = ComputeOperationOutputSizeBytes(ctx, op);
        string? tempPath = null;

        try
        {
            if (dataLengthLong > 0)
            {
                tempPath = Path.Combine(Path.GetTempPath(), $"op_{Guid.NewGuid():N}.bin");
                await StoreOperationDataAsync(
                    ctx, dataOffset, dataLengthLong, op.DataSha256Hash, tempPath, cancellationToken)
                    .ConfigureAwait(false);
            }

            switch (op.Type)
            {
                case InstallOperation.Types.Type.Replace:
                    {
                        await using var raw = OpenOperationStream(tempPath, dataLengthLong);
                        await WriteStreamAcrossExtentsAsync(
                            outHandle, ctx.BlockSize, op.DstExtents, raw,
                            expectedOutputBytes, reportWrittenBytes, cancellationToken)
                            .ConfigureAwait(false);
                        break;
                    }
                case InstallOperation.Types.Type.ReplaceBz:
                    {
                        await using var compressed = OpenOperationStream(tempPath, dataLengthLong);
                        await using var decompressed = Decompression.CreateBZip2(compressed);
                        await WriteStreamAcrossExtentsAsync(
                            outHandle, ctx.BlockSize, op.DstExtents, decompressed,
                            expectedOutputBytes, reportWrittenBytes, cancellationToken)
                            .ConfigureAwait(false);
                        break;
                    }
                case InstallOperation.Types.Type.ReplaceXz:
                    {
                        await using var compressed = OpenOperationStream(tempPath, dataLengthLong);
                        await using var decompressed = Decompression.CreateXz(compressed);
                        await WriteStreamAcrossExtentsAsync(
                            outHandle, ctx.BlockSize, op.DstExtents, decompressed,
                            expectedOutputBytes, reportWrittenBytes, cancellationToken)
                            .ConfigureAwait(false);
                        break;
                    }
                case InstallOperation.Types.Type.Zero:
                    await WriteZeroAsync(outHandle, ctx.BlockSize, op.DstExtents, reportWrittenBytes, cancellationToken).ConfigureAwait(false);
                    break;
                case InstallOperation.Types.Type.Zstd:
                    {
                        await using var compressed = OpenOperationStream(tempPath, dataLengthLong);
                        await using var decompressed = Decompression.CreateZstd(compressed);
                        await WriteStreamAcrossExtentsAsync(
                            outHandle, ctx.BlockSize, op.DstExtents, decompressed,
                            expectedOutputBytes, reportWrittenBytes, cancellationToken)
                            .ConfigureAwait(false);
                        break;
                    }
                case InstallOperation.Types.Type.SourceCopy:
                case InstallOperation.Types.Type.SourceBsdiff:
                case InstallOperation.Types.Type.BrotliBsdiff:
                    throw new NotSupportedException("暂不支持差分 OTA（SOURCE_* 操作）");
                default:
                    throw new NotSupportedException($"暂不支持的 operation: {op.Type}");
            }
        }
        finally
        {
            if (tempPath != null) TryDeleteFile(tempPath);
        }
    }

    private static async Task StoreOperationDataAsync(
        PayloadContext ctx,
        long offset,
        long length,
        ByteString? expectedSha256,
        string tempPath,
        CancellationToken cancellationToken)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(1 << 20);
        try
        {
            using var fs = new FileStream(
                tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                1 << 20, FileOptions.SequentialScan);
            using var sha = SHA256.Create();
            long readTotal = 0;

            while (readTotal < length)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int toRead = (int)Math.Min(buffer.Length, length - readTotal);
                int read = await ctx.Reader.ReadAsync(offset + readTotal, buffer.AsMemory(0, toRead), cancellationToken)
                    .ConfigureAwait(false);
                if (read <= 0)
                {
                    throw new EndOfStreamException("operation data 读取不完整");
                }

                sha.TransformBlock(buffer, 0, read, null, 0);
                await fs.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                readTotal += read;
            }

            sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
            if (expectedSha256 is { Length: > 0 } &&
                !sha.Hash!.AsSpan().SequenceEqual(expectedSha256.Span))
            {
                throw new InvalidDataException("operation data sha256 校验失败");
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static Stream OpenOperationStream(string? tempPath, long length)
    {
        if (length == 0 || tempPath == null)
        {
            return Stream.Null;
        }

        return new FileStream(
            tempPath, FileMode.Open, FileAccess.Read, FileShare.Read,
            1 << 20, FileOptions.SequentialScan);
    }

    private static async Task WriteStreamAcrossExtentsAsync(
        SafeFileHandle outHandle,
        long blockSize,
        RepeatedField<Extent> dstExtents,
        Stream source,
        long expectedOutputBytes,
        Action<long> reportWrittenBytes,
        CancellationToken cancellationToken)
    {
        const int Chunk = 1 << 20;
        var buffer = ArrayPool<byte>.Shared.Rent(Chunk);
        long writtenTotal = 0;
        try
        {
            foreach (var ext in dstExtents)
            {
                var (start, _, bytes) = PayloadBounds.ValidateExtent(
                    ext.StartBlock, ext.NumBlocks, blockSize, "dst extent");
                long extentStart = checked(start * blockSize);
                long extentPos = 0;

                while (extentPos < bytes)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    int n = (int)Math.Min(Chunk, bytes - extentPos);
                    int read = await source.ReadAsync(buffer.AsMemory(0, n), cancellationToken).ConfigureAwait(false);
                    if (read <= 0)
                    {
                        throw new EndOfStreamException(
                            $"extent 数据不足: 期望 {expectedOutputBytes} 字节，已写入 {writtenTotal} 字节");
                    }

                    await RandomAccess.WriteAsync(
                        outHandle, buffer.AsMemory(0, read), extentStart + extentPos, cancellationToken)
                        .ConfigureAwait(false);
                    extentPos += read;
                    writtenTotal += read;
                    if (writtenTotal > expectedOutputBytes)
                    {
                        throw new InvalidDataException($"写入数据超过声明大小: {expectedOutputBytes} 字节");
                    }

                    reportWrittenBytes(read);
                }
            }

            int trailing = await source.ReadAsync(buffer.AsMemory(0, 1), cancellationToken).ConfigureAwait(false);
            if (trailing > 0)
            {
                throw new InvalidDataException($"extent 数据多于声明大小: {expectedOutputBytes} 字节");
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static async Task WriteZeroAsync(
        SafeFileHandle outHandle,
        long blockSize,
        RepeatedField<Extent> dstExtents,
        Action<long> reportWrittenBytes,
        CancellationToken cancellationToken)
    {
        const int Chunk = 1 << 20;
        byte[] zeros = ArrayPool<byte>.Shared.Rent(Chunk);
        Array.Clear(zeros, 0, zeros.Length);
        try
        {
            foreach (var ext in dstExtents)
            {
                var (start, _, bytes) = PayloadBounds.ValidateExtent(
                    ext.StartBlock, ext.NumBlocks, blockSize, "zero extent");
                long off = checked(start * blockSize);
                long wrote = 0;
                while (wrote < bytes)
                {
                    int n = (int)Math.Min(Chunk, bytes - wrote);
                    await RandomAccess.WriteAsync(outHandle, zeros.AsMemory(0, n), off + wrote, cancellationToken).ConfigureAwait(false);
                    wrote += n;
                    reportWrittenBytes(n);
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(zeros);
        }
    }

    private static string ToReadableSize(long bytes)
    {
        double b = bytes;
        if (b >= 1024d * 1024d * 1024d) return $"{b / (1024d * 1024d * 1024d):0.0}GB";
        if (b >= 1024d * 1024d) return $"{b / (1024d * 1024d):0.0}MB";
        return $"{b / 1024d:0.0}KB";
    }
}
