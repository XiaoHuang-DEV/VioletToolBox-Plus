using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using OplusEdlTool.Services;
using VioletToolBox.Core.Firehose;

namespace VioletToolBox.Bridge
{
    /// <summary>
    /// Generic EDL operations that mirror the legacy desktop EDL page:
    /// GPT repair, A/B slot management, and build.prop version inspection.
    /// </summary>
    public partial class WebUIBridge
    {
        private async Task<object> EdlWriteGpt(JsonElement args)
        {
            var port = await ResolveEdlPortAsync(Str(args, "port"));
            RequireConfirm(args, "WRITE-GPT");
            var xmls = ReadXmlPaths(args);
            var imagesPath = Str(args, "imagesPath", "");
            if (xmls.Count == 0)
                throw new InvalidOperationException("请先加载 rawprogram XML 文件");
            if (string.IsNullOrWhiteSpace(imagesPath) || !Directory.Exists(imagesPath))
                throw new InvalidOperationException("缺少有效的镜像目录，无法写入 GPT");

            var storage = StorageArg(args);
            var operationId = EdlLongTaskAsync(port, async (svc, rwmode, ct) =>
            {
                var sectorSize = svc.StorageType == "emmc" ? 512 : 4096;
                var deviceTable = await svc.ReadPartitionTableAsync(port, rwmode, ct);
                if (deviceTable == null || deviceTable.Count == 0)
                    throw new InvalidOperationException("无法读取设备 GPT，已拒绝写入 GPT");

                var candidates = CollectGptPrograms(xmls);
                if (candidates.Count == 0)
                    throw new InvalidOperationException("rawprogram XML 中未找到 GPT 条目，已拒绝写入");
                if (!GptTableValidator.ValidateProgramSet(candidates, out var setError))
                    throw new InvalidOperationException(setError);

                // Fail-closed gate: every candidate pair is parsed and matched against the live
                // device table before any write reaches the firehose loader. A mismatch aborts
                // here; the confirm word cannot replace these checks.
                var resolvedStarts = new Dictionary<string, ulong>(StringComparer.Ordinal);
                foreach (var group in candidates.GroupBy(c => c.Lun))
                {
                    var lun = group.Key;
                    var programs = group.ToList();
                    ctCheck();
                    var primaryProgram = programs.FirstOrDefault(p => p.IsPrimary);
                    var backupProgram = programs.FirstOrDefault(p => !p.IsPrimary);
                    if (primaryProgram == null || backupProgram == null)
                        throw new InvalidOperationException($"LUN{lun} 缺少主或备 GPT 候选镜像，已拒绝写入");

                    var primaryBytes = await ReadCandidateImageAsync(imagesPath, primaryProgram, lun, true);
                    var backupBytes = await ReadCandidateImageAsync(imagesPath, backupProgram, lun, false);

                    if (!GptTableValidator.TryParseImage(primaryBytes, sectorSize, out var primary, out var primaryError))
                        throw new InvalidOperationException($"LUN{lun} 主 GPT 校验失败：{primaryError}");
                    if (!GptTableValidator.TryParseImage(backupBytes, sectorSize, out var backup, out var backupError))
                        throw new InvalidOperationException($"LUN{lun} 备 GPT 校验失败：{backupError}");

                    var deviceGuid = await TryReadDeviceDiskGuidAsync(svc, port, rwmode, lun, sectorSize, ct);
                    if (!GptTableValidator.ValidatePair(lun, primary!, backup!, deviceTable, deviceGuid, out var pairError))
                        throw new InvalidOperationException($"LUN{lun} 候选 GPT 与设备分区表不一致：{pairError}");

                    ulong diskSectors = checked(primary!.AlternateLba + 1);
                    if (!GptTableValidator.TryResolveProgramStart(primaryProgram, diskSectors, out var primaryStart, out var primaryStartError))
                        throw new InvalidOperationException($"LUN{lun} 主 GPT start_sector 解析失败：{primaryStartError}");
                    if (!GptTableValidator.TryResolveProgramStart(backupProgram, diskSectors, out var backupStart, out var backupStartError))
                        throw new InvalidOperationException($"LUN{lun} 备 GPT start_sector 解析失败：{backupStartError}");
                    resolvedStarts[GptPackageXml.GptProgramKey(lun, primaryProgram.FileName, primaryProgram.IsPrimary)] = primaryStart;
                    resolvedStarts[GptPackageXml.GptProgramKey(lun, backupProgram.FileName, backupProgram.IsPrimary)] = backupStart;

                    if (!GptTableValidator.ValidateProgramRange(primary!, true, lun, primaryStart, primaryProgram.NumSectors, out var primaryRangeError))
                        throw new InvalidOperationException($"LUN{lun} 主 GPT 程序范围校验失败：{primaryRangeError}");
                    if (!GptTableValidator.ValidateProgramRange(backup!, false, lun, backupStart, backupProgram.NumSectors, out var backupRangeError))
                        throw new InvalidOperationException($"LUN{lun} 备 GPT 程序范围校验失败：{backupRangeError}");
                }

                var tempDir = Path.Combine(Path.GetTempPath(), "vtb_gpt_" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(tempDir);
                try
                {
                    var filtered = new List<string>();
                    foreach (var xml in xmls)
                    {
                        ctCheck();
                        var output = GptPackageXml.BuildGptOnlyXml(xml, tempDir, resolvedStarts);
                        if (output != null)
                            filtered.Add(output);
                    }
                    if (filtered.Count == 0)
                        throw new InvalidOperationException(
                            "所选 rawprogram XML 中没有 GPT 条目（PrimaryGPT/BackupGPT）");

                    foreach (var xml in filtered)
                    {
                        ctCheck();
                        LogEvent("edl", "info", $"写入 GPT：{Path.GetFileName(xml)}");
                        var ok = await svc.WritePatchXmlAsync(port, xml, rwmode, imagesPath, ct);
                        if (!ok)
                            throw new InvalidOperationException($"GPT 写入失败：{Path.GetFileName(xml)}");
                    }
                    LogEvent("edl", "success", $"GPT 写入完成（{filtered.Count} 个 XML）");
                }
                finally
                {
                    try { Directory.Delete(tempDir, true); } catch { }
                }
            }, storage);
            return new { ok = true, operationId };
        }

        private static int CountDiskPatches(IEnumerable<string> patchPaths)
        {
            var count = 0;
            foreach (var patchPath in patchPaths)
            {
                if (!File.Exists(patchPath)) continue;
                try
                {
                    var entries = FirehosePatchCommand.Parse(File.ReadAllText(patchPath));
                    count += entries.Count(entry => entry.IsDiskPatch);
                }
                catch (Exception ex) when (ex is EdlTransportException or System.Xml.XmlException or IOException)
                {
                    throw new InvalidDataException($"patch XML 解析失败：{Path.GetFileName(patchPath)}：{BridgeErrorText.Sanitize(ex.Message)}");
                }
            }
            return count;
        }

        private static List<GptTableValidator.GptProgramDescriptor> CollectGptPrograms(List<string> xmlPaths)
        {
            var programs = new List<GptTableValidator.GptProgramDescriptor>();
            foreach (var xmlPath in xmlPaths)
            {
                XDocument doc;
                try { doc = XDocument.Load(xmlPath); }
                catch (Exception ex)
                {
                    throw new InvalidOperationException($"rawprogram XML 解析失败：{Path.GetFileName(xmlPath)}：{BridgeErrorText.Sanitize(ex.Message)}");
                }

                foreach (var program in doc.Descendants("program"))
                {
                    var label = (string?)program.Attribute("label") ?? "";
                    var fileName = (string?)program.Attribute("filename") ?? "";
                    var isGpt = label.Contains("GPT", StringComparison.OrdinalIgnoreCase) ||
                                Regex.IsMatch(fileName, @"gpt_(main|backup)|^gptmain", RegexOptions.IgnoreCase);
                    if (!isGpt) continue;

                    var ppnText = (string?)program.Attribute("physical_partition_number");
                    var startText = (string?)program.Attribute("start_sector");
                    var countText = (string?)program.Attribute("num_partition_sectors");
                    if (string.IsNullOrWhiteSpace(ppnText) || !int.TryParse(ppnText, out var lun))
                    {
                        if (!string.IsNullOrWhiteSpace(ppnText))
                            throw new InvalidOperationException(
                                $"GPT 条目 {label} 的 physical_partition_number 非法：{ppnText}");
                        lun = 0;
                    }
                    ulong startSector = 0;
                    string? startExpression = null;
                    if (!string.IsNullOrWhiteSpace(startText) && !ulong.TryParse(startText.Trim(), out startSector))
                    {
                        startSector = 0;
                        startExpression = startText.Trim();
                    }
                    if (string.IsNullOrWhiteSpace(countText) || !ulong.TryParse(countText, out var numSectors) || numSectors == 0)
                        throw new InvalidOperationException(
                            $"GPT 条目 {label} 缺少有效的 num_partition_sectors：{countText}");
                    var isPrimary = label.Equals("PrimaryGPT", StringComparison.OrdinalIgnoreCase) ||
                                    label.StartsWith("gpt_main", StringComparison.OrdinalIgnoreCase) ||
                                    fileName.StartsWith("gpt_main", StringComparison.OrdinalIgnoreCase) ||
                                    fileName.StartsWith("gptmain", StringComparison.OrdinalIgnoreCase);

                    programs.Add(new GptTableValidator.GptProgramDescriptor(lun, isPrimary, fileName, startSector, numSectors, startExpression));
                }
            }
            return programs;
        }

        private static async Task<byte[]> ReadCandidateImageAsync(string imagesPath, GptTableValidator.GptProgramDescriptor program, int lun, bool primary)
        {
            string? resolved = null;
            if (!string.IsNullOrWhiteSpace(program.FileName))
                resolved = ResolvePartitionFilePath(program.FileName, imagesPath);

            if (resolved == null)
            {
                var probes = primary
                    ? new[] { $"gpt_main{lun}.bin", $"gptmain{lun}.bin" }
                    : new[] { $"gpt_backup{lun}.bin" };
                foreach (var probe in probes)
                {
                    var candidate = ResolvePartitionFilePath(probe, imagesPath);
                    if (candidate != null) { resolved = candidate; break; }
                }
            }

            if (resolved == null)
                throw new InvalidOperationException($"未找到 LUN{lun} {(primary ?"主" : "备")} GPT 候选镜像");

            // A GPT table is a few megabytes at most. Bound the read before allocating so
            // a mis-pointed multi-gigabyte image cannot exhaust memory in the validator.
            const long maxGptImageBytes = 64L * 1024 * 1024;
            var length = new FileInfo(resolved).Length;
            if (length <= 0 || length > maxGptImageBytes)
                throw new InvalidOperationException(
                    $"GPT 候选镜像大小异常：{Path.GetFileName(resolved)}（{length:N0} bytes，上限 {maxGptImageBytes:N0}）");
            return await File.ReadAllBytesAsync(resolved);
        }

        /// <summary>
        /// Writes the package's primary/backup GPT pair through the same validated GPT-only
        /// XML path used by the explicit GPT repair page. The candidate pair is checked for
        /// CRC, internal primary/backup consistency, and rawprogram range agreement; it is not
        /// compared against the old live table because a full package may intentionally change
        /// the partition layout. The caller re-reads the live table afterwards and validates
        /// every normal partition against the new table.
        /// </summary>
        private async Task WritePackageGptAsync(
            EdlService svc,
            string port,
            string rwmode,
            List<string> xmlPaths,
            IReadOnlyList<PartitionEntry> xmlParts,
            string imagesPath,
            int sectorSize,
            CancellationToken ct)
        {
            var candidates = CollectGptPrograms(xmlPaths);
            if (candidates.Count == 0) return;

            if (!GptTableValidator.ValidateProgramSet(candidates, out var setError))
                throw new InvalidOperationException(setError);

            if (string.IsNullOrWhiteSpace(imagesPath) || !Directory.Exists(imagesPath))
                throw new InvalidOperationException("固件包含 GPT 条目，但缺少有效的镜像目录，已拒绝写入 GPT");

            var candidateTables = new List<(int Lun, GptCandidateTable Table)>();
            var resolvedStarts = new Dictionary<string, ulong>(StringComparer.Ordinal);
            foreach (var group in candidates.GroupBy(c => c.Lun))
            {
                ct.ThrowIfCancellationRequested();
                var lun = group.Key;
                var programs = group.ToList();
                var primaryProgram = programs.FirstOrDefault(p => p.IsPrimary);
                var backupProgram = programs.FirstOrDefault(p => !p.IsPrimary);
                if (primaryProgram == null || backupProgram == null)
                    throw new InvalidOperationException($"LUN{lun} 缺少主或备 GPT 候选镜像，已拒绝写入");

                var primaryBytes = await ReadCandidateImageAsync(imagesPath, primaryProgram, lun, true);
                var backupBytes = await ReadCandidateImageAsync(imagesPath, backupProgram, lun, false);

                if (!GptTableValidator.TryParseImage(primaryBytes, sectorSize, out var primary, out var primaryError))
                    throw new InvalidOperationException($"LUN{lun} 主 GPT 校验失败：{primaryError}");
                if (!GptTableValidator.TryParseImage(backupBytes, sectorSize, out var backup, out var backupError))
                    throw new InvalidOperationException($"LUN{lun} 备 GPT 校验失败：{backupError}");
                if (!GptTableValidator.ValidateCandidatePair(lun, primary!, backup!, out var pairError))
                    throw new InvalidOperationException($"LUN{lun} 候选 GPT 主备不一致：{pairError}");
                ulong diskSectors = checked(primary!.AlternateLba + 1);
                if (!GptTableValidator.TryResolveProgramStart(primaryProgram, diskSectors, out var primaryStart, out var primaryStartError))
                    throw new InvalidOperationException($"LUN{lun} 主 GPT start_sector 解析失败：{primaryStartError}");
                if (!GptTableValidator.TryResolveProgramStart(backupProgram, diskSectors, out var backupStart, out var backupStartError))
                    throw new InvalidOperationException($"LUN{lun} 备 GPT start_sector 解析失败：{backupStartError}");
                resolvedStarts[GptPackageXml.GptProgramKey(lun, primaryProgram.FileName, primaryProgram.IsPrimary)] = primaryStart;
                resolvedStarts[GptPackageXml.GptProgramKey(lun, backupProgram.FileName, backupProgram.IsPrimary)] = backupStart;
                if (!GptTableValidator.ValidateProgramRange(primary!, true, lun, primaryStart, primaryProgram.NumSectors, out var primaryRangeError))
                    throw new InvalidOperationException($"LUN{lun} 主 GPT 程序范围校验失败：{primaryRangeError}");
                if (!GptTableValidator.ValidateProgramRange(backup!, false, lun, backupStart, backupProgram.NumSectors, out var backupRangeError))
                    throw new InvalidOperationException($"LUN{lun} 备 GPT 程序范围校验失败：{backupRangeError}");
                candidateTables.Add((lun, primary!));
            }

            // Validate every rawprogram partition against the candidate table before the
            // first GPT sector is written. Otherwise a package whose GPT and rawprogram
            // disagree would only fail after the old table was already overwritten.
            ValidateXmlPartsAgainstCandidateGpt(xmlParts, candidateTables);

            var tempDir = Path.Combine(Path.GetTempPath(), "vtb_flash_gpt_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var written = 0;
                foreach (var xml in xmlPaths)
                {
                    ct.ThrowIfCancellationRequested();
                    var output = GptPackageXml.BuildGptOnlyXml(xml, tempDir, resolvedStarts);
                    if (output == null) continue;
                    var ok = await svc.WritePatchXmlAsync(port, output, rwmode, imagesPath, ct);
                    if (!ok)
                        throw new InvalidOperationException($"GPT 写入失败：{Path.GetFileName(xml)}");
                    written++;
                }
                if (written == 0)
                    throw new InvalidOperationException("固件包含 GPT 条目，但没有生成可写入的 GPT XML");
                LogEvent("edl", "success", $"GPT 写入完成（{written} 个 XML）");
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        private static void ValidateXmlPartsAgainstCandidateGpt(
            IReadOnlyList<PartitionEntry> xmlParts,
            IReadOnlyList<(int Lun, GptCandidateTable Table)> candidateTables)
        {
            var candidateLuns = candidateTables.Select(pair => pair.Lun).ToHashSet();
            var entries = new Dictionary<string, GptCandidateEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var (lun, table) in candidateTables)
            {
                foreach (var entry in table.Entries)
                    entries[$"{lun}:{entry.Label}"] = entry;
            }

            foreach (var part in xmlParts)
            {
                // A package may update only one LUN's table; partitions on other LUNs
                // remain governed by the existing table and must not be rejected here.
                if (!candidateLuns.Contains(part.Lun)) continue;
                if (!entries.TryGetValue($"{part.Lun}:{part.Name}", out var candidate))
                    throw new InvalidOperationException(
                        $"rawprogram 分区 {part.Lun}:{part.Name} 不在包内新 GPT 中，已在写入 GPT 前拒绝");
                if (part.FirstLBA != candidate.FirstLba)
                    throw new InvalidOperationException(
                        $"rawprogram 分区 {part.Name} 起始 LBA {part.FirstLBA} 与新 GPT {candidate.FirstLba} 不一致，已拒绝");
                if (part.LastLBA > candidate.LastLba)
                    throw new InvalidOperationException(
                        $"rawprogram 分区 {part.Name} 结束 LBA {part.LastLBA} 超出新 GPT 容量 {candidate.LastLba}，已拒绝");
            }
        }

        private static async Task<Guid?> TryReadDeviceDiskGuidAsync(
            EdlService svc, string port, string rwmode, int lun, int sectorSize, CancellationToken ct)
        {
            try
            {
                // The standard layout places the header at LBA1 after the protective MBR, so read
                // the first three sectors and scan the whole buffer for the GPT signature instead
                // of assuming it lives in sector 0.
                var header = await svc.ReadSectorRangeAsync(port, lun, 0, 3, rwmode, ct);
                if (header == null || header.Length < sectorSize) return null;

                int signatureOffset = -1;
                for (int i = 0; i <= header.Length - 8; i++)
                {
                    if (Encoding.ASCII.GetString(header, i, 8) == "EFI PART") { signatureOffset = i; break; }
                }
                if (signatureOffset < 0 || header.Length < signatureOffset + 72) return null;

                var guidBytes = header.AsSpan(signatureOffset + 56, 16).ToArray();
                return guidBytes.Any(b => b != 0) ? new Guid(guidBytes) : (Guid?)null;
            }
            catch
            {
                return null;
            }
        }

        private async Task<object> EdlSlotRead(JsonElement args)
        {
            var port = await ResolveEdlPortAsync(Str(args, "port"));
            var storage = StorageArg(args);
            var operationId = EdlLongTaskAsync(port, async (svc, rwmode, ct) =>
            {
                var service = new EdlGptSlotService(
                    svc,
                    port,
                    rwmode,
                    (level, message) => LogEvent("edl", level, message));
                var slot = await service.ReadCurrentSlotAsync(ct);
                LogEvent("edl", "info", $"__EDL_SLOT__|{slot}");
            }, storage);
            return new { ok = true, operationId };
        }

        private async Task<object> EdlSlotSwitch(JsonElement args)
        {
            var port = await ResolveEdlPortAsync(Str(args, "port"));
            RequireConfirm(args, "SWITCH-SLOT");
            var target = Str(args, "target", "").Trim().ToLowerInvariant();
            if (target != "a" && target != "b")
                throw new InvalidOperationException("目标槽位只能是 A 或 B");
            var storage = StorageArg(args);
            var operationId = EdlLongTaskAsync(port, async (svc, rwmode, ct) =>
            {
                var service = new EdlGptSlotService(
                    svc,
                    port,
                    rwmode,
                    (level, message) => LogEvent("edl", level, message));
                var slot = await service.SwitchSlotAsync(target, ct);
                LogEvent("edl", "info", $"__EDL_SLOT__|{slot}");
            }, storage);
            return new { ok = true, operationId };
        }

        private async Task<object> EdlReadVersionInfo(JsonElement args)
        {
            var port = await ResolveEdlPortAsync(Str(args, "port"));
            var storage = StorageArg(args);
            var operationId = EdlLongTaskAsync(port, async (svc, rwmode, ct) =>
            {
                var service = new EdlVersionInfoService(
                    svc,
                    port,
                    rwmode,
                    (level, message) => LogEvent("edl", level, message));
                await service.ReadAsync(ct);
            }, storage);
            return new { ok = true, operationId };
        }

        private static List<string> ReadXmlPaths(JsonElement args)
        {
            var result = new List<string>();
            if (!args.TryGetProperty("xmls", out var array) || array.ValueKind != JsonValueKind.Array)
                return result;

            foreach (var item in array.EnumerateArray())
            {
                string? path = item.ValueKind == JsonValueKind.String
                    ? item.GetString()
                    : item.ValueKind == JsonValueKind.Object &&
                      item.TryGetProperty("path", out var pathProperty) &&
                      pathProperty.ValueKind == JsonValueKind.String
                        ? pathProperty.GetString()
                        : null;

                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                    throw new InvalidOperationException($"rawprogram XML 不存在：{path}");
                result.Add(path);
            }
            return result;
        }
    }
}
