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

namespace WpfApp1
{
    /// <summary>
    /// Generic EDL operations that mirror the legacy desktop EDL page:
    /// GPT repair, A/B slot management, and build.prop version inspection.
    /// </summary>
    public partial class WebUIWindow
    {
        private async Task<object> EdlWriteGpt(JsonElement args)
        {
            var port = await ResolveEdlPortAsync(Str(args, "port"));
            RequireConfirm(args, "WRITE-GPT");
            var xmls = ReadXmlPaths(args);
            var imagesPath = Str(args, "imagesPath", "");
            if (xmls.Count == 0)
                throw new InvalidOperationException("请先加载 rawprogram XML 文件。");
            if (string.IsNullOrWhiteSpace(imagesPath) || !Directory.Exists(imagesPath))
                throw new InvalidOperationException("缺少有效的镜像目录，无法写入 GPT。");

            var storage = StorageArg(args);
            var operationId = EdlLongTaskAsync(port, async (svc, rwmode, ct) =>
            {
                var sectorSize = svc.StorageType == "emmc" ? 512 : 4096;
                var deviceTable = await svc.ReadPartitionTableAsync(port, rwmode, ct);
                if (deviceTable == null || deviceTable.Count == 0)
                    throw new InvalidOperationException("无法读取设备 GPT，已拒绝写入 GPT。");

                var candidates = CollectGptPrograms(xmls);
                if (candidates.Count == 0)
                    throw new InvalidOperationException("rawprogram XML 中未找到 GPT 条目，已拒绝写入。");
                if (!GptTableValidator.ValidateProgramSet(candidates, out var setError))
                    throw new InvalidOperationException(setError);

                // Fail-closed gate: every candidate pair is parsed and matched against the live
                // device table before any write reaches the firehose loader. A mismatch aborts
                // here; the confirm word cannot replace these checks.
                foreach (var group in candidates.GroupBy(c => c.Lun))
                {
                    var lun = group.Key;
                    var programs = group.ToList();
                    ctCheck();
                    var primaryProgram = programs.FirstOrDefault(p => p.IsPrimary);
                    var backupProgram = programs.FirstOrDefault(p => !p.IsPrimary);
                    if (primaryProgram == null || backupProgram == null)
                        throw new InvalidOperationException($"LUN{lun} 缺少主或备 GPT 候选镜像，已拒绝写入。");

                    var primaryBytes = await ReadCandidateImageAsync(imagesPath, primaryProgram, lun, true);
                    var backupBytes = await ReadCandidateImageAsync(imagesPath, backupProgram, lun, false);

                    if (!GptTableValidator.TryParseImage(primaryBytes, sectorSize, out var primary, out var primaryError))
                        throw new InvalidOperationException($"LUN{lun} 主 GPT 校验失败：{primaryError}");
                    if (!GptTableValidator.TryParseImage(backupBytes, sectorSize, out var backup, out var backupError))
                        throw new InvalidOperationException($"LUN{lun} 备 GPT 校验失败：{backupError}");

                    var deviceGuid = await TryReadDeviceDiskGuidAsync(svc, port, rwmode, lun, sectorSize, ct);
                    if (!GptTableValidator.ValidatePair(lun, primary!, backup!, deviceTable, deviceGuid, out var pairError))
                        throw new InvalidOperationException($"LUN{lun} 候选 GPT 与设备分区表不一致：{pairError}");

                    if (!GptTableValidator.ValidateProgramRange(primary!, true, lun, primaryProgram.StartSector, primaryProgram.NumSectors, out var primaryRangeError))
                        throw new InvalidOperationException($"LUN{lun} 主 GPT 程序范围校验失败：{primaryRangeError}");
                    if (!GptTableValidator.ValidateProgramRange(backup!, false, lun, backupProgram.StartSector, backupProgram.NumSectors, out var backupRangeError))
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
                        var output = BuildGptOnlyXml(xml, tempDir);
                        if (output != null)
                            filtered.Add(output);
                    }
                    if (filtered.Count == 0)
                        throw new InvalidOperationException(
                            "所选 rawprogram XML 中没有 GPT 条目（PrimaryGPT/BackupGPT）。");

                    foreach (var xml in filtered)
                    {
                        ctCheck();
                        LogEvent("edl", "info", $"写入 GPT：{Path.GetFileName(xml)}");
                        var ok = await svc.WritePatchXmlAsync(port, xml, rwmode, imagesPath, ct);
                        if (!ok)
                            throw new InvalidOperationException($"GPT 写入失败：{Path.GetFileName(xml)}");
                    }
                    LogEvent("edl", "success", $"GPT 写入完成（{filtered.Count} 个 XML）。");
                }
                finally
                {
                    try { Directory.Delete(tempDir, true); } catch { }
                }
            }, storage);
            return new { ok = true, operationId };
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
                    throw new InvalidOperationException($"rawprogram XML 解析失败：{Path.GetFileName(xmlPath)}：{ex.Message}");
                }

                foreach (var program in doc.Descendants("program"))
                {
                    var label = (string?)program.Attribute("label") ?? "";
                    var fileName = (string?)program.Attribute("filename") ?? "";
                    var isGpt = label.Contains("GPT", StringComparison.OrdinalIgnoreCase) ||
                                Regex.IsMatch(fileName, @"gpt_(main|backup)|^gptmain", RegexOptions.IgnoreCase);
                    if (!isGpt) continue;

                    if (!int.TryParse((string?)program.Attribute("physical_partition_number"), out var lun)) lun = 0;
                    if (!ulong.TryParse((string?)program.Attribute("start_sector"), out var startSector)) startSector = 0;
                    if (!ulong.TryParse((string?)program.Attribute("num_partition_sectors"), out var numSectors)) numSectors = 0;
                    var isPrimary = label.Equals("PrimaryGPT", StringComparison.OrdinalIgnoreCase) ||
                                    fileName.StartsWith("gpt_main", StringComparison.OrdinalIgnoreCase) ||
                                    fileName.StartsWith("gptmain", StringComparison.OrdinalIgnoreCase);

                    programs.Add(new GptTableValidator.GptProgramDescriptor(lun, isPrimary, fileName, startSector, numSectors));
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
                throw new InvalidOperationException($"未找到 LUN{lun} {(primary ? "主" : "备")} GPT 候选镜像。");
            return await File.ReadAllBytesAsync(resolved);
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
                throw new InvalidOperationException("目标槽位只能是 A 或 B。");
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

        private static string? BuildGptOnlyXml(string sourcePath, string outputDirectory)
        {
            var document = XDocument.Load(sourcePath);
            var programs = document
                .Descendants("program")
                .Where(program =>
                {
                    var label = (string?)program.Attribute("label") ?? "";
                    var fileName = (string?)program.Attribute("filename") ?? "";
                    return label.Contains("GPT", StringComparison.OrdinalIgnoreCase) ||
                           Regex.IsMatch(
                               fileName,
                               @"gpt_(main|backup)",
                               RegexOptions.IgnoreCase);
                })
                .Select(program => new XElement(program))
                .ToList();

            if (programs.Count == 0)
                return null;

            var output = new XDocument(
                new XDeclaration("1.0", "utf-8", null),
                new XElement("data", programs));
            var name = Path.GetFileNameWithoutExtension(sourcePath) + "_gpt.xml";
            var path = Path.Combine(outputDirectory, name);
            output.Save(path);
            return path;
        }
    }
}
