using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security;
using System.Text.Json.Serialization;
using OplusEdlTool.Services;
using VioletToolBox.Core;
using VioletToolBox.Edl;

namespace VioletToolBox.Bridge
{
    /// <summary>
    /// Read-only static checks for the EDL selected-partition flash entry. No device access,
    /// no file writes, and no side effects: callers can run this before asking for the
    /// destructive confirm word.
    /// </summary>
    public static class FlashPreflight
    {
        public sealed record PartitionResult(
            [property: JsonPropertyName("name")] string Name,
            [property: JsonPropertyName("ok")] bool Ok,
            [property: JsonPropertyName("reason")] string Reason);

        public sealed record Result(
            [property: JsonPropertyName("ok")] bool Ok,
            [property: JsonPropertyName("ready")] bool Ready,
            [property: JsonPropertyName("errors")] IReadOnlyList<string> Errors,
            [property: JsonPropertyName("warnings")] IReadOnlyList<string> Warnings,
            [property: JsonPropertyName("partitions")] IReadOnlyList<PartitionResult> Partitions);

        /// <summary>
        /// Builds a structured failure when the bridge cannot even parse the supplied arguments.
        /// </summary>
        public static Result ArgumentError(string message) =>
            new(false, false, new[] { message }, Array.Empty<string>(), Array.Empty<PartitionResult>());

        /// <summary>
        /// Runs every static flash readiness check and collects all blocking errors and
        /// non-blocking warnings instead of stopping at the first failure.
        /// </summary>
        public static Result Check(
            IReadOnlyList<PartitionEntry>? partitions,
            IReadOnlyDictionary<string, string>? files,
            string? imagesPath,
            bool protectLun5,
            bool formatDataAfter,
            string? confirm,
            string? storage)
        {
            var errors = new List<string>();
            var warnings = new List<string>();
            var partitionResults = new List<PartitionResult>();

            var storageType = string.IsNullOrWhiteSpace(storage) ? "ufs" : storage.Trim().ToLowerInvariant();
            if (storageType is not ("ufs" or "emmc"))
            {
                errors.Add("storage 仅支持 ufs 或 emmc");
                storageType = "ufs";
            }
            var sectorSize = storageType == "emmc" ? 512 : 4096;
            var maxLun = storageType == "emmc" ? EdlPartitionRules.MaxEmmcLun : EdlPartitionRules.MaxUfsLun;

            var parts = partitions ?? Array.Empty<PartitionEntry>();
            var fileMap = files ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            var duplicateNames = parts
                .GroupBy(p => p.Name ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Count() > 1)
                .Select(g => g.Key)
                .ToList();
            foreach (var duplicate in duplicateNames)
            {
                errors.Add($"分区列表中包含重复项: {duplicate}");
            }

            var eligible = 0;
            var skipped = 0;
            foreach (var part in parts)
            {
                var name = part.Name ?? string.Empty;
                if (protectLun5 && name.Equals("userdata", StringComparison.OrdinalIgnoreCase))
                {
                    var reason = $"保护 LUN5 已开启，跳过 {name}";
                    warnings.Add(reason);
                    partitionResults.Add(new PartitionResult(name, true, reason));
                    skipped++;
                    continue;
                }

                try
                {
                    WebUIBridge.GuardPartitionWrite(name);
                }
                catch (Exception ex)
                {
                    errors.Add(ex.Message);
                    partitionResults.Add(new PartitionResult(name, false, ex.Message));
                    continue;
                }

                var failure = ValidatePartitionImage(part, fileMap, imagesPath, sectorSize, maxLun);
                if (failure is not null)
                {
                    errors.Add(failure);
                    partitionResults.Add(new PartitionResult(name, false, failure));
                    continue;
                }

                eligible++;
                partitionResults.Add(new PartitionResult(name, true, string.Empty));
            }

            if (parts.Count == 0)
            {
                errors.Add("没有选择任何分区");
            }
            else if (skipped == parts.Count && skipped > 0)
            {
                errors.Add("所有选定分区都被保护规则跳过，未执行刷写");
            }

            try
            {
                VfConfirmGrammar.ValidateFlashSelected(confirm, formatDataAfter);
            }
            catch (Exception ex)
            {
                errors.Add(ex.Message);
            }

            CheckPackageIntegrity(imagesPath, fileMap, errors, warnings);

            return new Result(
                true,
                errors.Count == 0 && eligible > 0,
                errors,
                warnings,
                partitionResults);
        }

        private static string? ValidatePartitionImage(
            PartitionEntry part,
            IReadOnlyDictionary<string, string> files,
            string? imagesPath,
            int sectorSize,
            int maxLun)
        {
            var name = part.Name ?? string.Empty;

            try
            {
                EdlPartitionRules.ValidateLun(part.Lun, maxLun, name);
            }
            catch (InvalidOperationException ex)
            {
                return ex.Message;
            }

            if (part.FirstLBA == 0)
                return $"分区 {name} 的起始 LBA 为 0，拒绝覆盖 GPT";
            if (part.LastLBA < part.FirstLBA)
                return $"分区 {name} 的结束 LBA 小于起始 LBA（{part.FirstLBA}-{part.LastLBA}）";
            if (part.SizeBytes == 0)
                return $"分区 {name} 的 size 为 0，拒绝生成刷写参数";

            var partitionSectors = EdlBounds.TrySectorCount(part.FirstLBA, part.LastLBA);
            if (partitionSectors is null)
                return $"分区 {name} 的 LBA 范围无效";

            ulong rangeBytes;
            try
            {
                rangeBytes = EdlPartitionRules.MaxSizeBytes(part.FirstLBA, part.LastLBA, sectorSize, name);
            }
            catch (InvalidOperationException ex)
            {
                return ex.Message;
            }

            if (part.SizeBytes > rangeBytes)
            {
                return $"分区 {name} 的 size {part.SizeBytes:N0} bytes 超出 LBA 范围容量 {rangeBytes:N0} bytes";
            }

            var file = FindFile(files, name);
            if (string.IsNullOrWhiteSpace(file))
                return $"分区 {name} 缺少镜像文件，无法刷写";

            string? resolved;
            try
            {
                resolved = ResolveImageFilePath(file, imagesPath);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException
                or SecurityException or IOException or UnauthorizedAccessException)
            {
                return $"分区 {name} 的镜像文件路径非法：{file}";
            }

            if (resolved is null)
                return $"分区 {name} 的镜像文件不存在：{file}";

            long length;
            try
            {
                length = new FileInfo(resolved).Length;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return $"分区 {name} 的镜像文件读取失败：{file}";
            }

            if (length <= 0)
                return $"分区 {name} 的镜像为空：{resolved}";
            if ((ulong)length > part.SizeBytes)
            {
                return $"镜像超出分区容量：{name} 分区 {part.SizeBytes:N0} bytes，镜像 {length:N0} bytes；已阻止写入";
            }
            if ((ulong)length % (ulong)sectorSize != 0)
            {
                return $"镜像未按 {sectorSize} 字节扇区对齐：{name} 镜像 {length:N0} bytes；已阻止写入";
            }

            var actualNumSectors = ((ulong)length + (ulong)sectorSize - 1) / (ulong)sectorSize;
            if (actualNumSectors > partitionSectors.Value)
            {
                return $"镜像扇区数超出分区边界：{name} 可用 {partitionSectors.Value} sectors，镜像需要 {actualNumSectors} sectors；已阻止写入";
            }

            return null;
        }

        private static string? FindFile(IReadOnlyDictionary<string, string> files, string name)
        {
            if (files.TryGetValue(name, out var file)) return file;
            foreach (var entry in files)
            {
                if (string.Equals(entry.Key, name, StringComparison.OrdinalIgnoreCase))
                    return entry.Value;
            }
            return null;
        }

        private static string? ResolveImageFilePath(string file, string? imagesPath)
        {
            if (string.IsNullOrWhiteSpace(file)) return null;

            if (Path.IsPathRooted(file))
            {
                var absolute = Path.GetFullPath(file);
                return BridgePathPolicy.IsRegularFile(absolute) ? absolute : null;
            }

            if (string.IsNullOrWhiteSpace(imagesPath)) return null;

            var root = Path.GetFullPath(imagesPath);
            var candidate = Path.GetFullPath(Path.Combine(root, file));
            var rootWithSeparator = root.EndsWith(Path.DirectorySeparatorChar)
                ? root
                : root + Path.DirectorySeparatorChar;
            if (!candidate.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase))
                return null;
            return BridgePathPolicy.IsRegularFile(candidate) ? candidate : null;
        }

        private static void CheckPackageIntegrity(
            string? imagesPath,
            IReadOnlyDictionary<string, string> files,
            List<string> errors,
            List<string> warnings)
        {
            var packageRoot = imagesPath;
            if (string.IsNullOrWhiteSpace(packageRoot))
            {
                var firstFile = files.Values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
                if (!string.IsNullOrWhiteSpace(firstFile) && Path.IsPathRooted(firstFile))
                    packageRoot = Path.GetDirectoryName(firstFile) ?? string.Empty;
            }
            if (string.IsNullOrWhiteSpace(packageRoot)) return;

            try
            {
                if (!FirmwareIntegrityVerifier.HasManifest(packageRoot))
                {
                    var fingerprint = FirmwareIntegrityVerifier.ComputeFingerprint(packageRoot);
                    warnings.Add(
                        $"未找到 {FirmwareIntegrityVerifier.ManifestName}，跳过整包 MD5；已计算内容指纹 {fingerprint} 用于审计追踪");
                    return;
                }
                var integrity = FirmwareIntegrityVerifier.Verify(packageRoot);
                if (integrity.Ok) return;

                var detail = string.Join("；", integrity.Errors.Take(10));
                errors.Add($"固件清单校验失败：{integrity.Errors.Count} 项错误（共 {integrity.Entries} 条）；{detail}");
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException
                or SecurityException or IOException or UnauthorizedAccessException)
            {
                errors.Add($"固件清单校验失败：{ex.Message}");
            }
        }
    }
}