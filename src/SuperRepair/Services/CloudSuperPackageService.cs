using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Payload_Dumper_C_.Core;

namespace SuperFix.Services;

public sealed record CloudSuperPackageContent(
    string WorkingDirectory,
    IReadOnlyList<string> DefinitionPaths,
    CloudSuperVersionInfo VersionInfo,
    string SourceNode);

public sealed record CloudSuperVersionInfo(
    string NvId,
    string DownloadType,
    string ProductName,
    string ProductModel,
    string MarketName,
    string VersionName,
    string Platform);

public sealed class CloudSuperPackageService
{
    public async Task<CloudSuperPackageContent> ExtractAsync(
        WpfApp1.SuperRepair.SuperRepairCloudPackage package,
        Action<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(package);
        if (package.DownloadUrls.Count == 0)
            throw new InvalidOperationException("云端未返回售后包下载节点");

        progress?.Invoke("⚠ 云端售后包响应未提供包级 SHA-256，未做整包完整性校验；仅按条目大小与读取完整性校验。");

        var failures = new List<Exception>();
        for (int index = 0; index < package.DownloadUrls.Count; index++)
        {
            string url = package.DownloadUrls[index];
            if (string.IsNullOrWhiteSpace(url))
                continue;

            progress?.Invoke($"正在读取云端售后包目录（节点 {index + 1}/{package.DownloadUrls.Count}）...");
            try
            {
                return await ExtractFromNodeAsync(
                    url,
                    package.RequestHeaders,
                    progress,
                    cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                failures.Add(ex);
            }
        }

        string detail = failures.Count == 0
            ? "下载节点无效"
            : string.Join(" | ", failures.Select(ex => ex.Message).Distinct(StringComparer.OrdinalIgnoreCase).Take(3));
        throw new InvalidOperationException($"无法从云端售后包读取 Super 定义：{detail}");
    }

    private static async Task<CloudSuperPackageContent> ExtractFromNodeAsync(
        string url,
        IReadOnlyDictionary<string, string> requestHeaders,
        Action<string>? progress,
        CancellationToken cancellationToken)
    {
        await using IRandomAccessReader source = await PayloadProcessing.OpenSourceAsync(
            url,
            cancellationToken,
            requestHeaders).ConfigureAwait(false);
        IReadOnlyList<ZipStoredEntryLocator.ZipEntryInfo> entries =
            await ZipStoredEntryLocator.ListEntriesAsync(source, cancellationToken).ConfigureAwait(false);

        List<ZipStoredEntryLocator.ZipEntryInfo> definitions = await SelectUniqueEntriesAsync(
            source,
            entries.Where(entry => IsDefinitionEntry(entry.Name)),
            "super_def*.json",
            cancellationToken).ConfigureAwait(false);
        if (definitions.Count == 0)
            throw new InvalidDataException("售后包 META 目录中未找到 super_def*.json");

        ZipStoredEntryLocator.ZipEntryInfo[] versionInfoEntries = entries
            .Where(entry => Path.GetFileName(NormalizeEntryName(entry.Name)).Equals(
                "version_info.txt",
                StringComparison.OrdinalIgnoreCase))
            .OrderBy(entry => NormalizeEntryName(entry.Name).Count(ch => ch == '/'))
            .ToArray();
        if (versionInfoEntries.Length == 0)
            throw new InvalidDataException("售后包根目录中未找到 version_info.txt，无法精准确定 NV ID");
        ZipStoredEntryLocator.ZipEntryInfo versionInfoEntry = versionInfoEntries[0];

        string workingDirectory = Path.Combine(
            Path.GetTempPath(),
            "Violet_SuperFix",
            "cloud",
            Guid.NewGuid().ToString("N"));
        string metaDirectory = Path.Combine(workingDirectory, "META");
        string imagesDirectory = Path.Combine(workingDirectory, "IMAGES");
        Directory.CreateDirectory(metaDirectory);
        Directory.CreateDirectory(imagesDirectory);

        try
        {
            string versionInfoPath = Path.Combine(workingDirectory, "version_info.txt");
        progress?.Invoke("正在提取 version_info.txt...");
        await ExtractEntryAsync(source, versionInfoEntry, versionInfoPath, cancellationToken).ConfigureAwait(false);
        CloudSuperVersionInfo versionInfo = ReadVersionInfo(versionInfoPath);
        if (string.IsNullOrWhiteSpace(versionInfo.NvId))
            throw new InvalidDataException("version_info.txt 未提供 nv_id，已阻止自动选择 Super 定义");

        var definitionPaths = new List<string>();
        foreach (ZipStoredEntryLocator.ZipEntryInfo entry in definitions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string outputPath = Path.Combine(metaDirectory, Path.GetFileName(NormalizeEntryName(entry.Name)));
            progress?.Invoke($"正在提取 {Path.GetFileName(outputPath)}...");
            await ExtractEntryAsync(source, entry, outputPath, cancellationToken).ConfigureAwait(false);
            definitionPaths.Add(outputPath);
        }

        HashSet<string> referencedMetaNames = ReadReferencedMetaNames(definitionPaths);
        List<ZipStoredEntryLocator.ZipEntryInfo> metadataEntries = await SelectUniqueEntriesAsync(
            source,
            entries.Where(entry => IsMetadataEntry(entry.Name, referencedMetaNames)),
            "super_meta*.raw",
            cancellationToken).ConfigureAwait(false);
        if (metadataEntries.Count == 0)
            throw new InvalidDataException("售后包 IMAGES 目录中未找到 super_meta metadata");

        await CheckManifestCoverageAsync(
            source,
            entries,
            versionInfoEntry,
            definitions,
            metadataEntries,
            progress,
            cancellationToken).ConfigureAwait(false);

        foreach (ZipStoredEntryLocator.ZipEntryInfo entry in metadataEntries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string outputPath = Path.Combine(imagesDirectory, Path.GetFileName(NormalizeEntryName(entry.Name)));
            progress?.Invoke($"正在提取 {Path.GetFileName(outputPath)}...");
            await ExtractEntryAsync(source, entry, outputPath, cancellationToken).ConfigureAwait(false);
        }

        return new CloudSuperPackageContent(
            workingDirectory,
            definitionPaths.OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray(),
            versionInfo,
            GetSafeNodeLabel(url));
        }
        catch
        {
            try { Directory.Delete(workingDirectory, true); } catch { }
            throw;
        }
    }

    private const int MaxMetadataTextBytes = 8 * 1024 * 1024;

    private static CloudSuperVersionInfo ReadVersionInfo(string path)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(
                ReadBoundedText(path),
                new JsonDocumentOptions
                {
                    AllowTrailingCommas = true,
                    CommentHandling = JsonCommentHandling.Skip
                });
            JsonElement item = document.RootElement.ValueKind switch
            {
                JsonValueKind.Array when document.RootElement.GetArrayLength() > 0 =>
                    document.RootElement.EnumerateArray().First(),
                JsonValueKind.Object => document.RootElement,
                _ => throw new InvalidDataException("version_info.txt 必须是 JSON 对象或非空数组")
            };

            return new CloudSuperVersionInfo(
                ReadString(item, "nv_id"),
                ReadString(item, "download_type"),
                ReadString(item, "product_name"),
                ReadString(item, "product_model"),
                ReadString(item, "market_name"),
                ReadString(item, "version_name"),
                ReadString(item, "platform"));
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"version_info.txt JSON 格式无效：{ex.Message}", ex);
        }
    }

    private static string ReadBoundedText(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists) throw new FileNotFoundException("Metadata file not found.", path);
        if (info.Length > MaxMetadataTextBytes)
            throw new InvalidDataException($"Metadata text file exceeds {MaxMetadataTextBytes} bytes: {path}");
        return File.ReadAllText(path);
    }

    private static string ReadString(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out JsonElement value) || value.ValueKind == JsonValueKind.Null)
            return string.Empty;
        return value.ValueKind == JsonValueKind.String
            ? value.GetString()?.Trim() ?? string.Empty
            : value.ToString().Trim();
    }

    private static async Task ExtractEntryAsync(
        IRandomAccessReader source,
        ZipStoredEntryLocator.ZipEntryInfo entry,
        string outputPath,
        CancellationToken cancellationToken)
    {
        await using (var output = new FileStream(
            outputPath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.Read,
            64 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan))
        {
            await ZipStoredEntryLocator.ExtractEntryAsync(
                source,
                entry,
                output,
                cancellationToken).ConfigureAwait(false);
            await output.FlushAsync(cancellationToken).ConfigureAwait(false);
        }

        long actualLength = new FileInfo(outputPath).Length;
        if (entry.UncompressedSize >= 0 && actualLength != entry.UncompressedSize)
        {
            TryDeleteOutputFile(outputPath);
            throw new InvalidDataException(
                $"条目解压大小不符: {entry.Name}，声明 {entry.UncompressedSize}，实际 {actualLength}");
        }
    }

    private static void TryDeleteOutputFile(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
        }
    }

    private static HashSet<string> ReadReferencedMetaNames(IEnumerable<string> definitionPaths)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in definitionPaths)
        {
            try
            {
                using JsonDocument document = JsonDocument.Parse(ReadBoundedText(path));
                if (document.RootElement.TryGetProperty("super_meta", out JsonElement superMeta) &&
                    superMeta.TryGetProperty("path", out JsonElement pathElement))
                {
                    string? value = pathElement.GetString();
                    if (!string.IsNullOrWhiteSpace(value))
                        result.Add(Path.GetFileName(value.Replace('/', Path.DirectorySeparatorChar)));
                }
            }
            catch (JsonException ex)
            {
                throw new InvalidDataException($"{Path.GetFileName(path)} JSON 格式无效：{ex.Message}", ex);
            }
        }
        return result;
    }

    private static async Task<List<ZipStoredEntryLocator.ZipEntryInfo>> SelectUniqueEntriesAsync(
        IRandomAccessReader source,
        IEnumerable<ZipStoredEntryLocator.ZipEntryInfo> entries,
        string kind,
        CancellationToken cancellationToken)
    {
        var result = new List<ZipStoredEntryLocator.ZipEntryInfo>();
        foreach (IGrouping<string, ZipStoredEntryLocator.ZipEntryInfo> group in entries.GroupBy(
                     entry => Path.GetFileName(NormalizeEntryName(entry.Name)),
                     StringComparer.OrdinalIgnoreCase))
        {
            ZipStoredEntryLocator.ZipEntryInfo[] candidates = group
                .OrderBy(entry => NormalizeEntryName(entry.Name).Count(ch => ch == '/'))
                .ToArray();

            if (candidates.Length == 1)
            {
                result.Add(candidates[0]);
                continue;
            }

            var descriptors = new List<CloudEntryCandidate>(candidates.Length);
            foreach (ZipStoredEntryLocator.ZipEntryInfo entry in candidates)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string sha256 = await ComputeEntrySha256Async(source, entry, cancellationToken).ConfigureAwait(false);
                descriptors.Add(new CloudEntryCandidate(
                    entry.Name,
                    NormalizeEntryName(entry.Name).Count(ch => ch == '/'),
                    entry.UncompressedSize,
                    sha256));
            }

            int selected = CloudEntryIntegrity.ResolveUniqueCandidate(descriptors, group.Key, kind);
            result.Add(candidates[selected]);
        }

        return result;
    }

    private static async Task<string> ComputeEntrySha256Async(
        IRandomAccessReader source,
        ZipStoredEntryLocator.ZipEntryInfo entry,
        CancellationToken cancellationToken)
    {
        await using var sink = new HashingSinkStream();
        await ZipStoredEntryLocator.ExtractEntryAsync(
            source,
            entry,
            sink,
            cancellationToken).ConfigureAwait(false);
        return sink.GetHashHex();
    }

    private static async Task CheckManifestCoverageAsync(
        IRandomAccessReader source,
        IReadOnlyList<ZipStoredEntryLocator.ZipEntryInfo> entries,
        ZipStoredEntryLocator.ZipEntryInfo versionInfoEntry,
        IReadOnlyList<ZipStoredEntryLocator.ZipEntryInfo> definitions,
        IReadOnlyList<ZipStoredEntryLocator.ZipEntryInfo> metadataEntries,
        Action<string>? progress,
        CancellationToken cancellationToken)
    {
        ZipStoredEntryLocator.ZipEntryInfo[] manifests = entries
            .Where(entry => IsManifestEntry(entry.Name))
            .OrderBy(entry => NormalizeEntryName(entry.Name).Count(ch => ch == '/'))
            .ToArray();
        if (manifests.Length == 0)
        {
            // No manifest in this package: the existing missing-hash warning already
            // covers the absence of external integrity material, so no extra alert.
            return;
        }

        var consumedEntries = new List<ZipStoredEntryLocator.ZipEntryInfo> { versionInfoEntry };
        consumedEntries.AddRange(definitions);
        consumedEntries.AddRange(metadataEntries);
        var consumed = consumedEntries.Select(FileNameOf).ToList();

        var parsedEntries = new List<ManifestEntry>();
        string firstManifestName = manifests[0].Name;
        foreach (ZipStoredEntryLocator.ZipEntryInfo manifest in manifests)
        {
            IReadOnlyList<ManifestEntry> parsed;
            try
            {
                parsed = await ReadManifestEntriesAsync(source, manifest, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or EndOfStreamException)
            {
                progress?.Invoke($"⚠ 清单 {manifest.Name} 读取失败，未校验该清单覆盖率：{ex.Message}");
                continue;
            }

            parsedEntries.AddRange(parsed);
        }

        CoverageReport report = CloudEntryIntegrity.CheckCoverage(parsedEntries, consumed);
        if (!report.ManifestRecognized)
        {
            progress?.Invoke($"⚠ 清单 {firstManifestName} 格式未识别，未校验覆盖率");
            return;
        }

        if (report.MissingFiles.Count > 0)
        {
            progress?.Invoke($"⚠ 清单 {firstManifestName} 未覆盖本次消费的条目：{string.Join("、", report.MissingFiles)}");
        }

        var verified = new List<CloudEntryCandidate>(consumedEntries.Count);
        foreach (ZipStoredEntryLocator.ZipEntryInfo entry in consumedEntries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string sha256 = await ComputeEntrySha256Async(source, entry, cancellationToken).ConfigureAwait(false);
            verified.Add(new CloudEntryCandidate(entry.Name, 0, entry.UncompressedSize, sha256));
        }
        CloudEntryIntegrity.VerifyManifestHashes(parsedEntries, verified);
    }

    private static async Task<IReadOnlyList<ManifestEntry>> ReadManifestEntriesAsync(
        IRandomAccessReader source,
        ZipStoredEntryLocator.ZipEntryInfo manifest,
        CancellationToken cancellationToken)
    {
        if (manifest.UncompressedSize > MaxMetadataTextBytes)
        {
            throw new InvalidDataException($"清单超过 {MaxMetadataTextBytes} 字节");
        }

        using var buffer = new MemoryStream();
        await ZipStoredEntryLocator.ExtractEntryAsync(source, manifest, buffer, cancellationToken).ConfigureAwait(false);
        buffer.Position = 0;
        string text;
        using (var reader = new StreamReader(buffer, Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
        {
            text = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        }

        return CloudEntryIntegrity.ParseManifestLines(text.Split('\n'));
    }

    private static bool IsManifestEntry(string name)
    {
        string fileName = Path.GetFileName(NormalizeEntryName(name));
        return fileName.Equals("all_files_hash256.txt", StringComparison.OrdinalIgnoreCase) ||
               fileName.Equals("all_files_checksum.txt", StringComparison.OrdinalIgnoreCase);
    }

    private static string FileNameOf(ZipStoredEntryLocator.ZipEntryInfo entry) =>
        Path.GetFileName(NormalizeEntryName(entry.Name));

    private sealed class HashingSinkStream : Stream
    {
        private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        private bool _finalized;

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            ArgumentNullException.ThrowIfNull(buffer);
            if (offset < 0 || count < 0 || offset + count > buffer.Length)
                throw new ArgumentOutOfRangeException(nameof(count));
            _hash.AppendData(buffer.AsSpan(offset, count));
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            _hash.AppendData(buffer.Span);
            return ValueTask.CompletedTask;
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) =>
            throw new NotSupportedException();

        public override void SetLength(long value) =>
            throw new NotSupportedException();

        public string GetHashHex()
        {
            if (!_finalized)
            {
                _hash.AppendData(Array.Empty<byte>());
                _finalized = true;
            }

            return Convert.ToHexString(_hash.GetHashAndReset()).ToLowerInvariant();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _hash.Dispose();
            }

            base.Dispose(disposing);
        }
    }

    private static bool IsDefinitionEntry(string name)
    {
        string normalized = NormalizeEntryName(name);
        string[] parts = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || !parts[^2].Equals("META", StringComparison.OrdinalIgnoreCase))
            return false;
        string fileName = parts[^1];
        return fileName.StartsWith("super_def", StringComparison.OrdinalIgnoreCase) &&
               fileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsMetadataEntry(string name, IReadOnlySet<string> referencedMetaNames)
    {
        string normalized = NormalizeEntryName(name);
        string[] parts = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || !parts[^2].Equals("IMAGES", StringComparison.OrdinalIgnoreCase))
            return false;
        string fileName = parts[^1];
        return referencedMetaNames.Contains(fileName) ||
               (fileName.StartsWith("super_meta", StringComparison.OrdinalIgnoreCase) &&
                fileName.EndsWith(".raw", StringComparison.OrdinalIgnoreCase));
    }

    private static string NormalizeEntryName(string name) =>
        (name ?? string.Empty).Replace('\\', '/').Trim('/');

    private static string GetSafeNodeLabel(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri))
            return "cloud";
        return string.IsNullOrWhiteSpace(uri.Host) ? "cloud" : uri.Host;
    }
}
