using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using OplusEdlTool.Services;
using Payload_Dumper_C_.Core;
using SharpCompress.Archives.SevenZip;
using SharpCompress.Readers;
using SuperFix.Core;
using SuperFix.Services;
using VioletToolBox.Core;
using WpfApp1.SuperRepair;

namespace WpfApp1
{
    /// <summary>
    /// Firmware, module, repair, transfer, and application workflows exposed to the WebUI.
    /// </summary>
    public partial class WebUIWindow
    {
        // ── Long-task cancellation handles ──
        private CancellationTokenSource? _payloadCts;
        private readonly OperationCtsSlot _moduleCts = new();
        private CancellationTokenSource? _ougaCts;
        private CancellationTokenSource? _transferCts;
        private CancellationTokenSource? _repairCts;

        // ── Pending confirmation: repair.confirm (requestId -> resume signal) ──
        private readonly object _confirmLock = new();
        private readonly Dictionary<int, TaskCompletionSource<bool>> _repairConfirmTcsMap = new();
        private int _repairConfirmSeq;

        private string FastbootExe =>
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "platform-tools", "fastboot.exe");

        private string OugaImagesDir =>
            Path.Combine(WorkspaceRoot, "OugaImages");

        private async Task<string> AdbShellAsync(string args)
        {
            var (_, out_, _) = await RunProcessAsync(_adbExe, args, timeoutSeconds: 15);
            return out_;
        }

        // ════════════════════════ 1. vf.loadRomFile ════════════════════════

        private async Task<object> VfLoadRomFileImpl(JsonElement args)
        {
            var file = Str(args, "file");
            if (string.IsNullOrEmpty(file) || !File.Exists(file))
                throw new InvalidOperationException("文件不存在");
            file = BridgePathPolicy.EnsureRegularFile(file, "file");

            var ext = Path.GetExtension(file).ToLowerInvariant();
            string? extractPath;
            LogEvent("edl", "info", $"已选择加密包: {Path.GetFileName(file)}，开始解密...");
            if (ext == ".ops")
            {
                extractPath = await Task.Run(() => new OpsDecryptor(m => LogEvent("edl", "info", m)).Decrypt(file));
            }
            else if (ext == ".ofp")
            {
                extractPath = await Task.Run(() => new OfpDecryptor(m => LogEvent("edl", "info", m)).Decrypt(file));
            }
            else
            {
                throw new InvalidOperationException("仅支持 .ofp / .ops 加密 ROM 文件");
            }

            if (string.IsNullOrEmpty(extractPath))
                throw new InvalidOperationException("解密失败（旧解密器返回空目录）");

            LogEvent("edl", "success", $"解密完成: {extractPath}");
            var imagesPath = FindEdlImagesFolderBridge(extractPath) ?? extractPath;
            await MergeEdlSuperImagesBridge(extractPath, imagesPath);

            var xmlFiles = new List<object>();
            foreach (var xml in Directory.EnumerateFiles(imagesPath, "*.xml", SearchOption.AllDirectories))
            {
                var name = Path.GetFileName(xml);
                if (name.Contains("rawprogram", StringComparison.OrdinalIgnoreCase))
                    xmlFiles.Add(new { name, path = xml });
            }

            var pkg = FirmwarePackageClassifier.ClassifyRomFolder(extractPath);
            return new
            {
                ok = true,
                romPath = extractPath,
                imagesPath,
                isThirdParty = pkg.IsThirdParty,
                xmlFiles = xmlFiles.ToArray()
            };
        }

        /// <summary>
        /// Merges segmented super images. A failed merge is fatal: the old super.img is
        /// removed first and a partial output is deleted, so a stale or truncated image
        /// can never be flashed as if the merge had succeeded.
        /// </summary>
        private async Task MergeEdlSuperImagesBridge(string extractPath, string? imagesPath = null)
        {
            try
            {
                var searchRoots = new[] { extractPath, imagesPath }
                    .Where(p => !string.IsNullOrWhiteSpace(p) && Directory.Exists(p))
                    .Select(p => Path.GetFullPath(p!))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                var superFiles = searchRoots
                    .SelectMany(root => Directory.GetFiles(root, "super*.img")
                        .Where(f => Regex.IsMatch(Path.GetFileName(f), @"^super\.?\d+(?:\.[a-fA-F0-9]+)?\.img$")))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(f =>
                    {
                        var m = Regex.Match(Path.GetFileName(f), @"^super\.?(\d+)");
                        if (!m.Success) return int.MaxValue;
                        return int.TryParse(m.Groups[1].Value, out var index) ? index : int.MaxValue;
                    })
                    .ToList();

                if (superFiles.Count == 0)
                {
                    LogEvent("edl", "info", "未找到 super 分段镜像，跳过合并");
                    return;
                }

                // Missing or duplicated segment numbers would be concatenated into a
                // plausible-looking but corrupt super image. Fail before touching output.
                var segmentIndexes = superFiles
                    .Select(f => Regex.Match(Path.GetFileName(f), @"^super\.?(\d+)"))
                    .Where(m => m.Success)
                    .Select(m => int.Parse(m.Groups[1].Value))
                    .OrderBy(i => i)
                    .ToList();
                if (segmentIndexes.Count != superFiles.Count ||
                    segmentIndexes[0] != 0 ||
                    segmentIndexes.Distinct().Count() != segmentIndexes.Count ||
                    segmentIndexes[segmentIndexes.Count - 1] != segmentIndexes.Count - 1)
                {
                    throw new InvalidOperationException(
                        "super 分段编号不连续或有重复，已拒绝合并：" + string.Join(", ", segmentIndexes));
                }

                var toolsDir = FindToolsDir();
                if (toolsDir == null)
                    throw new InvalidOperationException("未找到 Tools 目录，无法合并 super 分段镜像。");
                var simg2imgPath = Path.Combine(toolsDir, "simg2img.exe");
                if (!File.Exists(simg2imgPath))
                    throw new InvalidOperationException("simg2img.exe 不存在，无法合并 super 分段镜像。");

                var workDir = imagesPath ?? extractPath;
                LogEvent("edl", "info", $"找到 {superFiles.Count} 个 super 分段镜像");
                var renamedFiles = new List<string>();
                for (int i = 0; i < superFiles.Count; i++)
                {
                    var newName = Path.Combine(workDir, $"super{i}.img");
                    if (File.Exists(newName) && !string.Equals(newName, superFiles[i], StringComparison.OrdinalIgnoreCase))
                        File.Delete(newName);
                    if (!string.Equals(superFiles[i], newName, StringComparison.OrdinalIgnoreCase))
                    {
                        File.Move(superFiles[i], newName);
                        LogEvent("edl", "info", $"重命名 {Path.GetFileName(superFiles[i])} -> super{i}.img");
                    }
                    renamedFiles.Add(newName);
                }

                var superOutputPath = Path.Combine(workDir, "super.img");
                // A pre-existing super.img must never survive a failed re-merge.
                if (File.Exists(superOutputPath))
                {
                    File.Delete(superOutputPath);
                    LogEvent("edl", "info", "已删除旧的 super.img，准备重新合并");
                }

                var args = string.Join(" ", renamedFiles.Select(f => $"\"{f}\"")) + $" \"{superOutputPath}\"";
                LogEvent("edl", "info", "使用 simg2img 合并 super 镜像...");
                var (code, out_, err) = await RunProcessAsync(simg2imgPath, args, workDir);
                if (code != 0 || !File.Exists(superOutputPath) || new FileInfo(superOutputPath).Length == 0)
                {
                    try { if (File.Exists(superOutputPath)) File.Delete(superOutputPath); } catch { }
                    throw new InvalidOperationException(
                        $"super 合并失败（exit={code}）{TruncateBridge(err, 200)}");
                }
                LogEvent("edl", "success", "super.img 合并完成");
            }
            catch (Exception ex)
            {
                LogEvent("edl", "error", "super 合并失败: " + ex.Message);
                throw;
            }
        }

        /// <summary>Recursively find the image directory containing rawprogram*.xml; IMAGES takes priority.</summary>
        private static string? FindEdlImagesFolderBridge(string root)
        {
            if (!Directory.Exists(root)) return null;
            string? imagesNamed = null;
            foreach (var dir in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories))
            {
                if (Directory.EnumerateFiles(dir, "rawprogram*.xml").Any())
                {
                    if (dir.EndsWith("IMAGES", StringComparison.OrdinalIgnoreCase) ||
                        dir.EndsWith("images", StringComparison.OrdinalIgnoreCase))
                        return dir;
                    imagesNamed ??= dir;
                }
            }
            if (Directory.EnumerateFiles(root, "rawprogram*.xml").Any()) return root;
            return imagesNamed;
        }

        // ════════════════════════ 2. repair.run (cloud after-sales package -> empty super -> fastboot flash) ════════════════════════

        private object RepairRunImpl(JsonElement args)
        {
            var brand = Str(args, "brand");
            var series = Str(args, "series");
            var device = Str(args, "device");
            var confirmWord = Str(args, "confirm");
            if (string.IsNullOrWhiteSpace(brand)) throw new InvalidOperationException("缺少 brand");
            if (string.IsNullOrWhiteSpace(series)) throw new InvalidOperationException("缺少 series");
            if (string.IsNullOrWhiteSpace(device)) throw new InvalidOperationException("缺少 device");

            var cts = RegisterLongTaskCts(ref _repairCts);
            var ct = cts.Token;
            var repairTail = DoneEventContract.Tail(DoneEventContract.OperationRepair);
            _ = LongTaskCancelHelper.RunDetachedBodyAsync(async ct =>
            {
                var gateAcquired = false;
                string? cloudWorkDir = null;
                try
                {
                    await DeviceOperationGate.WaitAsync(ct);
                    gateAcquired = true;
                    bool startConfirmed = await WaitRepairConfirmAsync(
                        $"即将为 {brand} / {series} / {device} 生成并刷入空 Super。\n" +
                        "该操作会改写 super 分区，设备将暂时无法正常启动。\n" +
                        "请确认机型、售后包和电量后继续。", ct);
                    if (!startConfirmed)
                    {
                        LogEvent("repair", "warn", "用户取消，未写入设备");
                        PushEventSafe("repair.done", new { ok = false, error = "用户取消", operation = repairTail.Operation, epoch = repairTail.Epoch });
                        return;
                    }

                    LogEvent("repair", "info", $"[{brand} / {series} / {device}] 正在查询最新售后包...");

                    // 1) Fetch the version list (same rom-api as the legacy ResolveLatestSuperRepairPackageAsync)
                    var versionsJson = await GetBoundedStringAsync(
                        BridgeHttp, $"{RomApiBase}/versions?packageType=afterSales&brand={Esc(brand)}&series={Esc(series)}&device={Esc(device)}");
                    var versions = new List<string>();
                    using (var vdoc = JsonDocument.Parse(versionsJson))
                    {
                        if (vdoc.RootElement.TryGetProperty("items", out var va) && va.ValueKind == JsonValueKind.Array)
                            foreach (var it in va.EnumerateArray())
                                versions.Add(it.ValueKind == JsonValueKind.String ? it.GetString() ?? "" :
                                    it.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "");
                    }
                    versions.RemoveAll(string.IsNullOrWhiteSpace);
                    if (versions.Count == 0) throw new InvalidOperationException("云端没有该机型的售后包版本");
                    string latestVersion = versions[versions.Count - 1];
                    LogEvent("repair", "info", $"最新售后包版本: {latestVersion}");

                    // 2) Download link
                    var req = new { packageType = "afterSales", brand, series, device, version = latestVersion };
                    using (var content = new StringContent(JsonSerializer.Serialize(req), Encoding.UTF8, "application/json"))
                    using (var resp = await BridgeHttp.PostAsync(RomApiBase + "/download-link", content))
                    {
                        var body = await ReadBoundedStringAsync(resp);
                        if (!resp.IsSuccessStatusCode)
                            throw new InvalidOperationException($"下载链接请求失败 HTTP {(int)resp.StatusCode}: {TruncateBridge(body, 200)}");
                        using var d = JsonDocument.Parse(body);
                        var links = new List<string>();
                        if (d.RootElement.TryGetProperty("links", out var la) && la.ValueKind == JsonValueKind.Array)
                            foreach (var l in la.EnumerateArray()) links.Add(l.GetString() ?? "");
                        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        if (d.RootElement.TryGetProperty("requestHeaders", out var ha) && ha.ValueKind == JsonValueKind.Object)
                            foreach (var p in ha.EnumerateObject()) headers[p.Name] = p.Value.GetString() ?? "";

                        if (links.Count == 0) throw new InvalidOperationException("云端未返回售后包下载链接");
                        var package = new SuperRepairCloudPackage(brand, series, device, latestVersion, links, headers);

                        // 3) Extract the cloud after-sales package (version_info.txt + super_def*.json + super_meta*.raw)
                        var svc = new CloudSuperPackageService();
                        LogEvent("repair", "info", "正在读取云端售后包中的 Super 定义...");
                        var pkgContent = await svc.ExtractAsync(package,
                            msg => LogEvent("repair", "info", msg), ct);
                        cloudWorkDir = pkgContent.WorkingDirectory;

                        // 4) Select super_def by NV ID and parse the LP metadata
                        LogEvent("repair", "info", $"正在按 NV ID {pkgContent.VersionInfo.NvId} 解析原厂 LP metadata...");
                        var analysis = AnalyzeDefinitionForNvBridge(pkgContent.DefinitionPaths, pkgContent.VersionInfo.NvId);

                        // 5) Bootloader Fastboot preflight; if the Super size mismatches -> suspend on repair.confirm
                        var fastboot = new FastbootService();
                        var inspection = await fastboot.EnsureBootloaderAsync(
                            msg => LogEvent("repair", "info", msg), ct);
                        if (analysis.SuperBlockDevice.Size > long.MaxValue)
                            throw new InvalidOperationException($"云端定义的 Super 容量超出支持范围: {analysis.SuperBlockDevice.Size}");
                        if (inspection.SuperSize > long.MaxValue)
                            throw new InvalidOperationException($"设备报告的 Super 容量超出支持范围: {inspection.SuperSize}");
                        long cloudSuperSize = (long)analysis.SuperBlockDevice.Size;
                        long deviceSuperSize = (long)inspection.SuperSize;
                        SuperSizeExemption? exemption = null;
                        if (deviceSuperSize == 0 || deviceSuperSize != cloudSuperSize)
                        {
                            string reported = deviceSuperSize == 0 ? "未提供" : $"0x{deviceSuperSize:X}";
                            string message = $"设备 Super={reported}，云端定义=0x{cloudSuperSize:X}，容量不一致。请确认所选机型 {device} 无误后继续。";
                            LogEvent("repair", "warn", message);
                            exemption = new SuperSizeExemption(
                                confirmWord,
                                $"{brand}/{series}/{device}",
                                (ulong)cloudSuperSize,
                                (ulong)deviceSuperSize);
                            if (!exemption.IsValid)
                            {
                                LogEvent("repair", "warn", "Super 容量不一致且未提供有效的 SUPER-MISMATCH 强确认词，已阻止刷写。");
                                PushEventSafe("repair.done", new { ok = false, error = "Super 容量不一致，未通过强确认豁免，未写入设备", operation = repairTail.Operation, epoch = repairTail.Epoch });
                                return;
                            }
                            LogEvent("repair", "warn", $"Super 容量豁免已审计：机型 {exemption.Model}，镜像 0x{exemption.ImageSize:X}，设备 0x{exemption.DeviceSuperSize:X}，确认词 {SuperSizeExemption.RequiredConfirmWord}。");
                        }

                        // 6) Generate an empty super
                        var outputRoot = Str(args, "outDir", Path.Combine(WorkspaceRoot, "SuperFix"));
                        var explicitOutDir = args.TryGetProperty("outDir", out _);
                        if (explicitOutDir)
                            outputRoot = SafePath.ValidateUserOutputDirectory(outputRoot, "outDir");
                        Directory.CreateDirectory(outputRoot);
                        var nvId = Regex.Replace(pkgContent.VersionInfo.NvId, @"[^A-Za-z0-9._-]", "_");
                        if (string.IsNullOrWhiteSpace(nvId)) nvId = "unknown";
                        nvId = nvId[..Math.Min(nvId.Length, 64)];
                        string outputPath = Path.Combine(outputRoot, $"VioletFix_super.{nvId}.img");
                        if (explicitOutDir)
                            outputPath = SafePath.ValidateNewOutputFile(outputPath, "outputPath");
                        else if (File.Exists(outputPath))
                            throw new InvalidOperationException($"目标文件已存在，拒绝静默覆盖：{outputPath}");
                        LogEvent("repair", "info", "正在生成并回读校验空 Super...");
                        // Scheduler token stays None, mirroring RunDetachedBodyAsync: a
                        // cancelled slot token must not skip this delegate before it runs,
                        // and no callback is registered against a source that the finally
                        // block disposes. The body observes the slot token itself.
                        var verification = await Task.Run(
                            () =>
                            {
                                ct.ThrowIfCancellationRequested();
                                return EmptySuperImageBuilder.Generate(analysis, outputPath);
                            },
                            CancellationToken.None);
                        LogEvent("repair", "secondary", $"空 Super: {verification.ImageSize:N0} bytes · SHA-256 {verification.Sha256}");

                        // 7) Preflight + flash
                        var preflight = await fastboot.PreflightAsync(verification.SuperSize, ct, exemption);
                        LogEvent("repair", "info", "正在刷入 Super，请勿断开数据线...");
                        await fastboot.FlashSuperAsync(preflight, outputPath, ct, exemption);
                        LogEvent("repair", "success", "重置 Super 完成，您现在可以正常线刷了");
                        PushEventSafe("repair.done", new { ok = true, outputPath, operation = repairTail.Operation, epoch = repairTail.Epoch });
                    }
                }
                catch (OperationCanceledException)
                {
                    LogEvent("repair", "warn", "脱机修补已取消");
                    PushEventSafe("repair.done", new { ok = false, error = "已取消", operation = repairTail.Operation, epoch = repairTail.Epoch });
                }
                catch (Exception ex)
                {
                    LogEvent("repair", "error", "脱机修补失败: " + ex);
                    PushEventSafe("repair.done", new { ok = false, error = BridgeErrorText.Sanitize(ex.Message), operation = repairTail.Operation, epoch = repairTail.Epoch });
                }
                finally
                {
                    if (cloudWorkDir != null)
                    {
                        try { Directory.Delete(cloudWorkDir, true); } catch { }
                    }
                    if (gateAcquired) DeviceOperationGate.Release();
                    ReleaseLongTaskCts(ref _repairCts, cts);
                }
            }, ct);
            return new { ok = true };
        }

        /// <summary>Match a unique super_def by nv_id and analyze it.</summary>
        private static SuperPackageAnalysis AnalyzeDefinitionForNvBridge(IReadOnlyList<string> definitionPaths, string nvId)
        {
            var matches = new List<string>();
            var discovered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in definitionPaths)
            {
                var definition = SuperDefinitionParser.ParseFile(path);
                if (!string.IsNullOrWhiteSpace(definition.NvId))
                    discovered.Add(definition.NvId);
                if (definition.NvId.Equals(nvId, StringComparison.OrdinalIgnoreCase))
                    matches.Add(path);
            }
            if (matches.Count == 0)
            {
                string available = discovered.Count == 0 ? "未声明" : string.Join(", ", discovered.OrderBy(x => x, StringComparer.OrdinalIgnoreCase));
                throw new InvalidDataException($"version_info.txt 指定 nv_id={nvId}，但 META 中没有对应 super_def（可用：{available}）");
            }
            if (matches.Count > 1)
                throw new InvalidDataException($"META 中存在多份 nv_id={nvId} 的 super_def，已阻止模糊选择");
            return SuperPackageAnalyzer.Analyze(matches[0]);
        }

        private async Task<bool> WaitRepairConfirmAsync(string message, CancellationToken cancellationToken = default)
        {
            int requestId = System.Threading.Interlocked.Increment(ref _repairConfirmSeq);
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_confirmLock) _repairConfirmTcsMap[requestId] = tcs;
            PushEventSafe("repair.confirm", new { requestId, message });
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
                return await tcs.Task.WaitAsync(linked.Token);
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            finally
            {
                lock (_confirmLock) _repairConfirmTcsMap.Remove(requestId);
            }
        }

        private object RepairConfirmResolve(JsonElement args)
        {
            var requestId = args.TryGetProperty("requestId", out var rid) && rid.ValueKind == JsonValueKind.Number ? rid.GetInt32() : 0;
            var allow = Bool(args, "allow", false);
            TaskCompletionSource<bool>? tcs;
            lock (_confirmLock) _repairConfirmTcsMap.TryGetValue(requestId, out tcs);
            if (tcs == null)
                return new { ok = false, error = "确认请求已过期或不存在，请等待后端重新发起确认。" };
            if (!tcs.TrySetResult(allow))
                return new { ok = false, error = "确认请求已被处理。" };
            return new { ok = true };
        }

        private object RepairStop()
        {
            try { _repairCts?.Cancel(); } catch { }
            // Only the repair link's fastboot children are stopped here. A global
            // KillAll would also terminate EDL, payload, or transfer processes owned by
            // another operation that is still running.
            FastbootService.KillAllProcesses();
            return new { ok = true };
        }

        // ════════════════════════ 3. payload.parse / extract / cancel ════════════════════════

        private async Task<object> PayloadParseImpl(JsonElement args)
        {
            var input = Str(args, "input");
            if (string.IsNullOrWhiteSpace(input)) throw new InvalidOperationException("缺少 input");

            var cts = RegisterLongTaskCts(ref _payloadCts);
            var ct = cts.Token;

            try
            {
                await using IRandomAccessReader source = await PayloadProcessing.OpenSourceAsync(input, ct);
                var (reader, _) = await PayloadProcessing.OpenPayloadReaderAsync(source, ct,
                    log: null, extractProgress: null, eagerExtract: false);
                await using (reader)
                {
                    var ctx = await PayloadProcessing.ReadManifestAsync(reader, ct);
                    var parts = PayloadProcessing.GetPartitions(ctx);

                    var list = new List<object>();
                    foreach (var p in parts)
                        list.Add(new { name = p.Name, sizeReadable = p.SizeReadable });

                    // metadata text
                    object meta = new { model = "", productName = "", androidVersion = "", versionName = "", securityPatch = "" };
                    try
                    {
                        var text = await PayloadProcessing.ReadAndroidMetadataTextAsync(source, ct);
                        meta = ParseAndroidMetadataText(text);
                    }
                    catch { }

                    return new
                    {
                        ok = true,
                        isGenericZip = false,
                        partitions = list.ToArray(),
                        metadata = meta
                    };
                }
            }
            finally
            {
                ReleaseLongTaskCts(ref _payloadCts, cts);
            }
        }

        private static object ParseAndroidMetadataText(string text)
        {
            string Pick(params string[] keys)
            {
                foreach (var line in text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    var k = line.Substring(0, eq).Trim();
                    foreach (var want in keys)
                        if (k.Equals(want, StringComparison.OrdinalIgnoreCase))
                            return line.Substring(eq + 1).Trim();
                }
                return "";
            }
            return new
            {
                model = Pick("product", "ro.product.name", "product_model"),
                productName = Pick("product_name", "product", "ota_product"),
                androidVersion = Pick("pre-product", "post-product", "ro.build.version.release"),
                versionName = Pick("ota-version", "ota_version", "post-build", "build"),
                securityPatch = Pick("security_patch", "security-patch")
            };
        }

        private object PayloadExtractImpl(JsonElement args)
        {
            var input = Str(args, "input");
            var outDir = Str(args, "outDir");
            if (string.IsNullOrWhiteSpace(input)) throw new InvalidOperationException("缺少 input");
            input = BridgePathPolicy.EnsureRegularFile(input, "input");
            if (args.TryGetProperty("outDir", out _))
                outDir = SafePath.ValidateUserOutputDirectory(outDir, "outDir");
            if (string.IsNullOrWhiteSpace(outDir))
                outDir = WorkspacePaths.Combine("Payload");
            Directory.CreateDirectory(outDir);
            var names = new List<string>();
            if (args.TryGetProperty("names", out var na) && na.ValueKind == JsonValueKind.Array)
            {
                foreach (var n in na.EnumerateArray())
                {
                    var candidate = (n.GetString() ?? "").Trim();
                    if (string.IsNullOrEmpty(candidate))
                        throw new InvalidOperationException("分区名不能为空，已拒绝。");
                    names.Add(SafePath.ValidatePartitionName(candidate));
                }
            }

            var cts = RegisterLongTaskCts(ref _payloadCts);
            var ct = cts.Token;
            var operationId = NextLongOperationId();
            var payloadTail = DoneEventContract.Tail(DoneEventContract.OperationPayload);

            _ = LongTaskCancelHelper.RunDetachedBodyAsync(async ct =>
            {
                var outDirIsDefault = !args.TryGetProperty("outDir", out _);
                var preExistingFiles = Directory.Exists(outDir)
                    ? new HashSet<string>(Directory.EnumerateFiles(outDir), StringComparer.OrdinalIgnoreCase)
                    : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    ct.ThrowIfCancellationRequested();
                    await using IRandomAccessReader source = await PayloadProcessing.OpenSourceAsync(input, ct);
                    var (reader, _) = await PayloadProcessing.OpenPayloadReaderAsync(source, ct,
                        log: m => LogEvent("payload", "info", m), extractProgress: null, eagerExtract: true);
                    await using (reader)
                    {
                        var ctx = await PayloadProcessing.ReadManifestAsync(reader, ct);
                        var set = new HashSet<string>(names, StringComparer.Ordinal);
                        var progress = new Progress<(long done, long total)>(t =>
                            PushEventSafe("progress", new
                            {
                                percent = t.total > 0 ? Math.Min(100, t.done * 100.0 / t.total) : 0.0,
                                speed = "",
                                operationId
                            }));
                        await PayloadProcessing.ExtractPartitionsAsync(ctx, set, outDir, 4,
                            m => LogEvent("payload", "info", m), progress, ct);
                    }
                    LogEvent("payload", "success", $"导出完成 -> {outDir}");
                    PushEventSafe("payload.done", new { ok = true, outDir, operationId, operation = payloadTail.Operation, epoch = payloadTail.Epoch });
                }
                catch (OperationCanceledException)
                {
                    CleanupNewlyCreatedFiles(outDir, preExistingFiles, outDirIsDefault);
                    LogEvent("payload", "warn", "导出已取消");
                    PushEventSafe("payload.done", new { ok = false, error = "已取消", operationId, operation = payloadTail.Operation, epoch = payloadTail.Epoch });
                }
                catch (Exception ex)
                {
                    CleanupNewlyCreatedFiles(outDir, preExistingFiles, outDirIsDefault);
                    LogEvent("payload", "error", "导出失败: " + ex);
                    PushEventSafe("payload.done", new { ok = false, error = BridgeErrorText.Sanitize(ex.Message), operationId, operation = payloadTail.Operation, epoch = payloadTail.Epoch });
                }
                finally
                {
                    ReleaseLongTaskCts(ref _payloadCts, cts);
                }
            }, ct);
            return new { ok = true, operationId };
        }

        private object PayloadCancelImpl()
        {
            try { _payloadCts?.Cancel(); } catch { }
            return new { ok = true };
        }

        /// <summary>
        /// Removes files created during this run from the default tool-owned output directory.
        /// A user-chosen directory is left untouched; cleanup failures only log a warning.
        /// </summary>
        private void CleanupNewlyCreatedFiles(string outDir, HashSet<string> preExisting, bool allowCleanup)
        {
            if (!allowCleanup || !Directory.Exists(outDir)) return;
            try
            {
                foreach (var file in Directory.EnumerateFiles(outDir))
                {
                    if (preExisting.Contains(file)) continue;
                    try { File.Delete(file); } catch { }
                }
            }
            catch (Exception ex)
            {
                LogEvent("payload", "warn", "半成品清理失败: " + ex.Message);
            }
        }

        /// <summary>
        /// Removes the hidden-root staging directory on the device after a failed or cancelled
        /// run. Best-effort: cleanup failures are logged only and do not mask the original error.
        /// </summary>
        private async Task CleanupHiddenRootStaging(string? serial, bool stagingPrepared, string staging)
        {
            if (!stagingPrepared || string.IsNullOrEmpty(serial)) return;
            try
            {
                await RunProcessAsync(_adbExe,
                    $"-s {serial} shell su -c \"rm -rf {staging}\"", timeoutSeconds: 15);
            }
            catch (Exception ex)
            {
                LogEvent("module", "warn", $"设备资源目录清理失败: {ex.Message}");
            }
        }

        // ════════════════════════ 4. ouga.cancel: cancel the current Ouga long task ════════════════════════

        /// <summary>
        /// Cancels the active ouga long task (unpack / flash / cloud extract). A missing
        /// source is reported as a no-op instead of throwing; the completion event still
        /// arrives asynchronously once the background body observes the token.
        /// </summary>
        private object OugaCancel()
        {
            CancellationTokenSource? cts;
            lock (_longTaskCtsGate) cts = _ougaCts;

            var outcome = LongTaskCancelHelper.Cancel(cts);
            var cancelled = outcome.Cancelled;
            LogEvent("ouga", "warn", cancelled ? "已发送欧加任务取消信号" : "没有正在执行的欧加任务");
            return new
            {
                ok = outcome.Ok,
                cancelled,
                message = cancelled ? "已发送取消信号" : "没有正在执行的欧加任务"
            };
        }

        // ════════════════════════ 4. ouga.unpackPayload / ouga.flashStart ════════════════════════

        private object OugaUnpackPayloadImpl(JsonElement args)
        {
            var payload = Str(args, "payload");
            var scheme = Str(args, "scheme", "all");
            if (string.IsNullOrWhiteSpace(payload) || !File.Exists(payload))
                throw new InvalidOperationException("payload 文件不存在");
            payload = BridgePathPolicy.EnsureRegularFile(payload, "payload");

            var cts = RegisterLongTaskCts(ref _ougaCts);
            var ct = cts.Token;
            var outDir = OugaImagesDir;
            Directory.CreateDirectory(outDir);
            var preExisting = new HashSet<string>(
                Directory.EnumerateFiles(outDir), StringComparer.OrdinalIgnoreCase);
            var operationId = NextLongOperationId();
            var ougaTail = DoneEventContract.Tail(DoneEventContract.OperationOuga);

            _ = LongTaskCancelHelper.RunDetachedBodyAsync(async ct =>
            {
                try
                {
                    ct.ThrowIfCancellationRequested();
                    LogEvent("ouga", "info", $"正在解析 payload: {Path.GetFileName(payload)}");
                    await using IRandomAccessReader source = await PayloadProcessing.OpenSourceAsync(payload, ct);
                    var (reader, _) = await PayloadProcessing.OpenPayloadReaderAsync(source, ct,
                        log: m => LogEvent("ouga", "info", m), extractProgress: null, eagerExtract: false);
                    await using (reader)
                    {
                        var ctx = await PayloadProcessing.ReadManifestAsync(reader, ct);
                        var parts = PayloadProcessing.GetPartitions(ctx);
                        var set = ResolveOugaExtractSet(scheme, parts.Select(p => p.Name));
                        LogEvent("ouga", "info", $"共 {parts.Count} 个分区，按方案 '{scheme}' 提取 {set.Count} 个到 {outDir}");
                        var progress = new Progress<(long done, long total)>(t =>
                            PushEventSafe("progress", new
                            {
                                percent = t.total > 0 ? Math.Min(100, t.done * 100.0 / t.total) : 0.0,
                                speed = "",
                                operationId
                            }));
                        await PayloadProcessing.ExtractPartitionsAsync(ctx, set, outDir, 4,
                            m => LogEvent("ouga", "info", m), progress, ct);
                    }
                    LogEvent("ouga", "success", "payload 分区提取完成");
                    PushEventSafe("ouga.done", new { ok = true, imagesDir = outDir, operationId, operation = ougaTail.Operation, epoch = ougaTail.Epoch });
                }
                catch (OperationCanceledException)
                {
                    LogEvent("ouga", "warn", "解包已取消");
                    CleanupNewlyCreatedFiles(outDir, preExisting, true);
                    PushEventSafe("ouga.done", new { ok = false, error = "已取消", operationId, operation = ougaTail.Operation, epoch = ougaTail.Epoch });
                }
                catch (Exception ex)
                {
                    LogEvent("ouga", "error", "解包失败: " + ex);
                    CleanupNewlyCreatedFiles(outDir, preExisting, true);
                    PushEventSafe("ouga.done", new { ok = false, error = BridgeErrorText.Sanitize(ex.Message), operationId, operation = ougaTail.Operation, epoch = ougaTail.Epoch });
                }
                finally
                {
                    ReleaseLongTaskCts(ref _ougaCts, cts);
                }
            }, ct);
            return new { ok = true, operationId };
        }

        private object OugaFlashStartImpl(JsonElement args)
        {
            var mode = Str(args, "mode", "normal");
            var dir = Str(args, "dir");
            var clearData = Bool(args, "clearData", false);
            var autoReboot = Bool(args, "autoReboot", false);
            var fbdMode = Bool(args, "fbdMode", false);
            var validation = Bool(args, "partitionTableValidation", false);
            var autoBrickRecovery = Bool(args, "autoBrickRecovery", false);
            var expectedProduct = Str(args, "expectedProduct", "").Trim();

            var partitions = new List<(string Name, string File)>();
            if (args.TryGetProperty("partitions", out var pa) && pa.ValueKind == JsonValueKind.Array)
            {
                foreach (var p in pa.EnumerateArray())
                {
                    if (p.ValueKind != JsonValueKind.Object) continue;
                    var name = p.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                    var file = p.TryGetProperty("file", out var f) ? f.GetString() ?? "" : "";
                    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(file))
                        throw new InvalidOperationException("线刷分区条目缺少 name 或 file");
                    if (!File.Exists(file))
                        throw new InvalidOperationException($"线刷镜像不存在，已拒绝开始刷写: {name} -> {file}");
                    partitions.Add((NormalizePartition(name), file));
                }
            }
            if (partitions.Count == 0) throw new InvalidOperationException("没有有效的待刷分区");

            var packageRoot = Path.GetFullPath(string.IsNullOrWhiteSpace(dir) ? OugaImagesDir : dir);
            if (!Directory.Exists(packageRoot))
                throw new InvalidOperationException($"线刷包目录不存在: {packageRoot}");
            var packageRootWithSeparator = packageRoot.EndsWith(Path.DirectorySeparatorChar)
                ? packageRoot
                : packageRoot + Path.DirectorySeparatorChar;
            var validatedPartitions = new List<(string Name, string File)>();
            foreach (var (name, file) in partitions)
            {
                var fullFile = Path.GetFullPath(file);
                if (!fullFile.StartsWith(packageRootWithSeparator, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"镜像 {name} 不在所选线刷包目录内，已拒绝: {file}");
                fullFile = BridgePathPolicy.EnsureRegularFile(fullFile, name);
                validatedPartitions.Add((name, fullFile));
            }
            partitions = validatedPartitions;

            // Product binding pre-check: boot-chain packages must declare a valid product
            // before any fastboot call; data-only packages are waived here and re-checked
            // against the live device in the flash body.
            WebUIWindow.ValidateOugaExpectedProduct(partitions.Select(p => p.Name).ToList(), expectedProduct);

            // Partition-name format validation. The non-empty / regular-file check is enforced
            // for every image up front by EnsureRegularFile above, independent of this switch;
            // the switch still governs the optional partition-name pattern and existence re-check.
            if (validation)
            {
                foreach (var (name, file) in partitions)
                {
                    if (!Regex.IsMatch(name, @"^[a-zA-Z0-9_]+$"))
                        throw new InvalidOperationException($"分区表校验失败：分区名非法 [{name}]");
                    if (!File.Exists(file))
                        throw new InvalidOperationException($"分区表校验失败：镜像文件缺失 [{name}] -> {file}");
                }
                LogEvent("ouga", "success", $"分区表校验通过：{partitions.Count} 个分区镜像完整");
            }

            // Safety gate: Ouga full-device flash overwrites critical partitions; confirm word OUGA-FLASH is required.
            RequireConfirm(args, "OUGA-FLASH");

            var cts = RegisterLongTaskCts(ref _ougaCts);
            var ct = cts.Token;
            var operationId = NextLongOperationId();
            var ougaTail = DoneEventContract.Tail(DoneEventContract.OperationOuga);

            _ = LongTaskCancelHelper.RunDetachedBodyAsync(async ct =>
            {
                var gateAcquired = false;
                var optionalFailures = 0;
                IReadOnlyList<string> skippedRomPartitions = Array.Empty<string>();
                try
                {
                    ct.ThrowIfCancellationRequested();
                    await DeviceOperationGate.WaitAsync(ct);
                    gateAcquired = true;
                    if (!File.Exists(FastbootExe)) throw new InvalidOperationException("未找到 platform-tools\\fastboot.exe");

                    // Device detection
                    var (dcode, dout, _) = await RunProcessAsync(FastbootExe, "devices", timeoutSeconds: 20, cancellationToken: ct);
                    var serials = dout.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                        .Select(l => l.Trim())
                        .Where(l => l.EndsWith("fastboot", StringComparison.OrdinalIgnoreCase))
                        .Select(l => l.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries)[0])
                        .ToList();
                    if (serials.Count == 0) throw new InvalidOperationException("未检测到 Fastboot 设备");
                    if (serials.Count > 1) throw new InvalidOperationException("检测到多个 Fastboot 设备，请只连接一台");
                    var serial = serials[0];
                    LogEvent("ouga", "success", $"已连接设备: {serial}");

                    // Slot and unlock check
                    var slotOut = await ReadFastbootGetvarAsync(serial, "current-slot", ct);
                    var slotMatch = Regex.Match(slotOut, @"current-slot:\s*([ab])", RegexOptions.IgnoreCase);
                    var slot = slotMatch.Success ? slotMatch.Groups[1].Value : "";
                    LogEvent("ouga", "info", $"当前槽位: {(string.IsNullOrEmpty(slot) ? "a" : slot)}");

                    var unlockOut = await ReadFastbootGetvarAsync(serial, "unlocked", ct);
                    if (Regex.IsMatch(unlockOut, @"unlocked:\s*no", RegexOptions.IgnoreCase))
                        throw new InvalidOperationException("设备 Bootloader 未解锁（unlocked:no），无法刷写");

                    // Product binding gate: verify device product before any reboot/flash.
                    // Boot-chain packages must match the declared product; a failed getvar, an
                    // unknown/empty product, or a mismatch rejects the whole package here.
                    var ougaPartitions = partitions.Select(p => p.Name).ToList();
                    var (productCode, productOut, productErr) = await RunProcessAsync(
                        FastbootExe, $"-s {serial} getvar product", timeoutSeconds: 20, cancellationToken: ct);
                    var productCombined = (productOut + "\n" + productErr).Trim();
                    WebUIWindow.VerifyOugaProductBinding(ougaPartitions, expectedProduct, productCode == 0, productCombined);
                    if (WebUIWindow.OugaPackageRequiresProductBinding(ougaPartitions))
                        LogEvent("ouga", "success", $"机型绑定校验通过: {expectedProduct}");
                    else
                        LogEvent("ouga", "warn", "纯数据分区包（无引导类分区），按设计豁免机型绑定");

                    // Mode parsing
                    bool isForce = mode.Equals("Force", StringComparison.OrdinalIgnoreCase);
                    bool isPure = mode.Equals("PureFastbootd", StringComparison.OrdinalIgnoreCase);
                    bool isAb = mode.Equals("Ab", StringComparison.OrdinalIgnoreCase);
                    string modeLabel = isForce ? "强力线刷（修复Super）" :
                        isPure ? "纯FBD模式" :
                        isAb ? "A/B分区刷入" : "正常模式";
                    LogEvent("ouga", "info", $"线刷模式：{modeLabel}");

                    // Auto brick recovery: fully automatic after-sales flow (force fastbootd + auto reboot)
                    if (autoBrickRecovery)
                    {
                        fbdMode = true;
                        autoReboot = true;
                        LogEvent("ouga", "warn", "自动救砖模式：强制 FastbootD 流程，刷完自动重启");
                    }

                    // Pure FBD / force flash / FBD mode all require rebooting into fastbootd
                    if (fbdMode || isPure || isForce)
                    {
                        LogEvent("ouga", "info", "正在重启到 fastbootd...");
                        await RunFastbootCheckedAsync(serial, "reboot fastboot", "切换 fastbootd", ct: ct);
                        await Task.Delay(3000);
                    }

                    // Slotless partition set
                    var slotless = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                        { "userdata", "metadata", "misc", "frp", "bootloader", "cpu", "dsp", "abl", "aop", "xbl", "xbl_config", "tz", "hyp", "keymaster", "modem", "super" };

                    // Pure FBD: keep only FastbootD-flashable partitions
                    var targets = partitions.ToList();
                    if (isPure)
                    {
                        targets = targets.Where(t => IsFbdFlashablePartition(t.Name)).ToList();
                        if (targets.Count == 0)
                            throw new InvalidOperationException("纯FBD模式：所选分区均非 FastbootD 可刷分区");
                        LogEvent("ouga", "info", $"纯FBD模式：保留 {targets.Count} 个可刷分区");
                    }

                    // Whole-ROM policy: evaluate against reported device capacities. The
                    // protected skip list is applied in every branch, so never-write partitions
                    // are removed before any flash even when the device reports no sizes.
                    var capacities = await ReadFastbootCapacitiesAsync(serial, targets.Select(t => t.Name).ToList(), ct);
                    var packageImages = targets
                        .Select(t => (t.Name, (ulong)new FileInfo(t.File).Length))
                        .ToList();
                    var romPolicy = WholeRomPolicy.Evaluate(packageImages, capacities);

                    skippedRomPartitions = romPolicy.SkippedPartitions;
                    if (skippedRomPartitions.Count > 0)
                    {
                        LogEvent("ouga", "warn", $"整包策略跳过受保护分区: {string.Join(", ", skippedRomPartitions)}");
                        targets = targets
                            .Where(t => !skippedRomPartitions.Contains(t.Name, StringComparer.OrdinalIgnoreCase))
                            .ToList();
                        if (targets.Count == 0)
                            throw new InvalidOperationException("整包策略跳过全部分区，未执行刷写。");
                    }

                    if (capacities.Count == 0)
                    {
                        // Fail-closed: no reported sizes means image sizes cannot be verified.
                        // Re-check the remaining targets: boot-chain partitions are rejected, and
                        // any protected partition that leaked past the skip filter is rejected too.
                        // A data-only remainder proceeds only under an explicit waiver whose scope
                        // is logged below, never silently continued.
                        var remainingNames = targets.Select(t => t.Name).ToList();
                        WebUIWindow.ValidateOugaCapacityTable(remainingNames, capacities);
                        LogEvent("ouga", "warn",
                            $"设备未报告分区容量；以下纯数据分区按豁免放行（未做镜像大小校验）: {string.Join(", ", remainingNames)}");
                    }
                    else
                    {
                        if (romPolicy.Blocked)
                            throw new InvalidOperationException(romPolicy.RejectReason ?? "整包策略拒绝刷写。");
                    }

                    // Force flash (recover a truly dead Super): delete and immediately rebuild partitions one by one; abort immediately on any failure.
                    // Deleting all partitions before rebuilding them together would widen the failure scope to an unbootable super,
                    // so this runs them in pairs, and both steps must return an explicit OKAY.
                    if (isForce)
                    {
                        var logical = targets.Where(t => IsSuperLogicalPartition(t.Name)).ToList();
                        if (logical.Count > 0)
                        {
                            LogEvent("ouga", "warn", $"修复Super：逐分区删除并重建 {logical.Count} 个逻辑分区（super 内）...");
                            foreach (var (name, file) in logical)
                            {
                                ct.ThrowIfCancellationRequested();
                                var size = (new FileInfo(file).Length + 4095) / 4096 * 4096;
                                await RunFastbootCheckedAsync(serial, $"delete-logical-partition {name}", $"删除逻辑分区 {name}", ct: ct);
                                if (ct.IsCancellationRequested)
                                {
                                    throw new InvalidOperationException(
                                        $"修复Super 已中止：逻辑分区 {name} 已删除，但尚未重建。" +
                                        "设备可能处于半完成状态，请勿继续刷写；请重新进入 FastbootD 后重试。");
                                }
                                try
                                {
                                    await RunFastbootCheckedAsync(serial, $"create-logical-partition {name} {size}", $"重建逻辑分区 {name}", ct: ct);
                                }
                                catch (Exception ex) when (ex is not OperationCanceledException)
                                {
                                    throw new InvalidOperationException(
                                        $"修复Super 已中止：逻辑分区 {name} 已删除，但按 {size} 字节重建失败。" +
                                        $"设备可能处于半完成状态，请勿继续刷写；请重新进入 FastbootD 后重试。原因：{BridgeErrorText.Sanitize(ex.Message)}", ex);
                                }
                            }
                            LogEvent("ouga", "success", "修复Super：逻辑分区逐分区重建完成");
                        }
                        else
                        {
                            LogEvent("ouga", "warn", "强力线刷：所选分区不包含 super 逻辑分区，仅按正常流程刷写");
                        }
                    }

                    // Flash partition by partition
                    int total = targets.Count;
                    int idx = 0;
                    foreach (var (name, file) in targets)
                    {
                        ct.ThrowIfCancellationRequested();
                        idx++;
                        var imageSlotMatch = Regex.Match(name, @"_(?<slot>[ab])$", RegexOptions.IgnoreCase);
                        var slotSuffix = imageSlotMatch.Success ? imageSlotMatch.Groups["slot"].Value.ToLowerInvariant() : "";
                        var baseName = imageSlotMatch.Success ? name[..imageSlotMatch.Index] : name;
                        if (imageSlotMatch.Success && !slotless.Contains(baseName))
                        {
                            // The image name already carries _a/_b: flash only its own slot; do not write over the other slot as well.
                            var target = $"{baseName}_{slotSuffix}";
                            LogEvent("ouga", "info", $"[{idx}/{total}] flash {target} <- {Path.GetFileName(file)}");
                            PushEventSafe("progress", new { percent = idx * 100.0 / total, operationId });
                            await RunFastbootCheckedAsync(serial, $"flash {target} \"{file}\"", $"刷写 {target}", ct: ct);
                        }
                        else if (isAb && !slotless.Contains(baseName))
                        {
                            // A/B images without a slot suffix: flash each slot once to keep both slots consistent
                            LogEvent("ouga", "info", $"[{idx}/{total}] flash {baseName}_a 与 {baseName}_b <- {Path.GetFileName(file)}");
                            PushEventSafe("progress", new { percent = idx * 100.0 / total, operationId });
                            await RunFastbootCheckedAsync(serial, $"flash {baseName}_a \"{file}\"", $"刷写 {baseName}_a", ct: ct);
                            await RunFastbootCheckedAsync(serial, $"flash {baseName}_b \"{file}\"", $"刷写 {baseName}_b", ct: ct);
                        }
                        else
                        {
                            string target = slotless.Contains(baseName) ? baseName :
                                (string.IsNullOrEmpty(slot) ? baseName : $"{baseName}_{slot}");
                            LogEvent("ouga", "info", $"[{idx}/{total}] flash {target} <- {Path.GetFileName(file)}");
                            PushEventSafe("progress", new { percent = idx * 100.0 / total, operationId });
                            await RunFastbootCheckedAsync(serial, $"flash {target} \"{file}\"", $"刷写 {target}", ct: ct);
                        }
                    }

                    // Wipe data
                    if (clearData)
                    {
                        LogEvent("ouga", "warn", "正在清空用户数据（erase userdata/metadata）...");
                        if (!await RunFastbootCheckedAsync(serial, "erase userdata", "擦除 userdata", optional: true, ct: ct)) optionalFailures++;
                        if (!await RunFastbootCheckedAsync(serial, "erase metadata", "擦除 metadata", optional: true, ct: ct)) optionalFailures++;
                        if (!await RunFastbootCheckedAsync(serial, "erase frp", "擦除 frp", optional: true, ct: ct)) optionalFailures++;
                    }

                    if (autoReboot)
                    {
                        LogEvent("ouga", "info", "正在重启设备...");
                        if (!await RunFastbootCheckedAsync(serial, "reboot", "重启设备", optional: true, ct: ct)) optionalFailures++;
                    }
                    if (optionalFailures == 0)
                    {
                        LogEvent("ouga", "success", $"欧加线刷完成（mode={mode}）");
                        PushEventSafe("ouga.done", new { ok = true, operationId, operation = ougaTail.Operation, epoch = ougaTail.Epoch, skipped = skippedRomPartitions.ToArray() });
                    }
                    else
                    {
                        LogEvent("ouga", "warn", $"欧加线刷完成，但有 {optionalFailures} 个附加步骤失败");
                        PushEventSafe("ouga.done", new
                        {
                            ok = false,
                            error = $"有 {optionalFailures} 个附加步骤失败（清除数据/重启/逻辑分区操作未全部成功）",
                            operationId,
                            operation = ougaTail.Operation,
                            epoch = ougaTail.Epoch,
                            skipped = skippedRomPartitions.ToArray()
                        });
                    }
                }
                catch (OperationCanceledException)
                {
                    LogEvent("ouga", "warn", "线刷已取消");
                    PushEventSafe("ouga.done", new { ok = false, error = "已取消", operationId, operation = ougaTail.Operation, epoch = ougaTail.Epoch });
                }
                catch (Exception ex)
                {
                    LogEvent("ouga", "error", "线刷失败: " + ex);
                    PushEventSafe("ouga.done", new { ok = false, error = BridgeErrorText.Sanitize(ex.Message), operationId, operation = ougaTail.Operation, epoch = ougaTail.Epoch });
                }
                finally
                {
                    if (gateAcquired) DeviceOperationGate.Release();
                    ReleaseLongTaskCts(ref _ougaCts, cts);
                }
            }, ct);
            return new { ok = true, operationId };
        }

        /// <summary>FastbootD flashable check: exclude Bootloader physical partitions (xbl/abl/tz etc.); the rest count as FBD-flashable.</summary>
        private static bool IsFbdFlashablePartition(string name)
        {
            var baseName = Regex.Replace(name, @"_[ab]$", "", RegexOptions.IgnoreCase);
            if (baseName.Equals("modem", StringComparison.OrdinalIgnoreCase)) return false;
            var bootloaderOnly = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "bootloader", "xbl", "xbl_config", "abl", "aop", "tz", "hyp", "keymaster",
                "dsp", "cpu", "uefi", "logfs", "qupfw", "storsec", "devcfg", "cmnlib", "cmnlib64",
                "pmic", "rpm", "sbl1", "sbl2", "sbl3", "apdp", "msadp", "tzdrm", "mdtp",
                "modemst1", "modemst2", "fsg", "fsc", "ssd"
            };
            return !bootloaderOnly.Contains(baseName);
        }

        /// <summary>Logical partitions inside Super (manageable via fastboot delete/create-logical-partition).</summary>
        private static bool IsSuperLogicalPartition(string name)
        {
            var baseName = Regex.Replace(name, @"_[ab]$", "", RegexOptions.IgnoreCase);
            var logical = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "system", "system_ext", "vendor", "odm", "product", "system_dlkm", "vendor_dlkm",
                "odm_dlkm", "vendor_ramdisk", "apex", "my_carrier", "my_engineering", "my_heytap",
                "my_manifest", "my_preload", "my_product", "my_region", "my_stock", "oplus_engineering"
            };
            return logical.Contains(baseName);
        }

        /// <summary>
        /// Reads a fastboot variable from both stdout and stderr.
        /// fastboot writes many getvar values to stderr, so dropping stderr loses the answer.
        /// </summary>
        private async Task<string> ReadFastbootGetvarAsync(string serial, string variable, CancellationToken ct = default)
        {
            var (_, out_, err) = await RunProcessAsync(FastbootExe, $"-s {serial} getvar {variable}", timeoutSeconds: 20, cancellationToken: ct);
            return (out_ + "\n" + err).Trim();
        }

        /// <summary>
        /// Builds the device partition capacity table from `fastboot getvar all`, falling
        /// back to a per-partition `getvar partition-size:&lt;name&gt;` probe. Returns an
        /// empty table when the device does not report sizes; callers must then keep the
        /// original flow and only warn that the whole-ROM policy was not enforced.
        /// </summary>
        private async Task<Dictionary<string, ulong>> ReadFastbootCapacitiesAsync(
            string serial, IReadOnlyList<string> partitionNames, CancellationToken ct)
        {
            var capacities = new Dictionary<string, ulong>(StringComparer.OrdinalIgnoreCase);
            var all = await ReadFastbootGetvarAsync(serial, "all", ct);
            foreach (Match m in Regex.Matches(all, @"partition-size:(?<name>[A-Za-z0-9_.\-]+):\s*(?<size>\d+)"))
            {
                capacities[m.Groups["name"].Value] = ulong.Parse(m.Groups["size"].Value);
            }

            foreach (var name in partitionNames.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (capacities.ContainsKey(name)) continue;
                var text = await ReadFastbootGetvarAsync(serial, $"partition-size:{name}", ct);
                var m = Regex.Match(text, $@"partition-size:{Regex.Escape(name)}:\s*(?<size>\d+)", RegexOptions.IgnoreCase);
                if (!m.Success) m = Regex.Match(text, $@"{Regex.Escape(name)}:\s*(?<size>\d+)", RegexOptions.IgnoreCase);
                if (m.Success) capacities[name] = ulong.Parse(m.Groups["size"].Value);
            }

            return capacities;
        }

        private async Task<bool> RunFastbootCheckedAsync(string serial, string arguments, string label, bool optional = false, CancellationToken ct = default)
        {
            var (code, out_, err) = await RunProcessAsync(FastbootExe, $"-s {serial} {arguments}", timeoutSeconds: 60, cancellationToken: ct);
            var combined = (out_ + "\n" + err).Trim();
            var failed = Regex.IsMatch(combined, @"\b(FAILED|FAIL|error)\b", RegexOptions.IgnoreCase);
            bool ok = code == 0 && !failed && (optional || combined.Contains("OKAY", StringComparison.OrdinalIgnoreCase));
            if (!ok)
            {
                if (optional)
                {
                    LogEvent("ouga", "warn", $"{label} 未成功（exit={code}），跳过: {TruncateBridge(combined, 120)}");
                    return false;
                }
                throw new InvalidOperationException($"{label} 失败（exit={code}）: {TruncateBridge(combined, 300)}");
            }
            if (!string.IsNullOrWhiteSpace(combined))
                LogEvent("ouga", "info", $"  {label}: OKAY");
            return true;
        }

        // ════════════════════════ 5. module.* ════════════════════════

        private object ModuleInstallImpl(JsonElement args)
        {
            var files = new List<string>();
            if (args.TryGetProperty("files", out var fa) && fa.ValueKind == JsonValueKind.Array)
                foreach (var f in fa.EnumerateArray()) { var s = f.GetString(); if (!string.IsNullOrWhiteSpace(s)) files.Add(s!); }
            if (files.Count == 0) throw new InvalidOperationException("未选择任何模块文件。");
            RequireConfirm(args, "MODULE-INSTALL");

            var cts = new CancellationTokenSource();
            _moduleCts.Replace(cts);
            if (!_moduleCts.TryGetToken(out var ct))
                throw new InvalidOperationException("任务槽已关闭，请重试");
            var operationId = NextLongOperationId();
            var moduleTail = DoneEventContract.Tail(DoneEventContract.OperationModule);
            _ = LongTaskCancelHelper.RunDetachedBodyAsync(async ct =>
            {
                var gateAcquired = false;
                try
                {
                    await DeviceOperationGate.WaitAsync(ct);
                    gateAcquired = true;
                    var serial = await RequireSingleAdbSerialAsync();
                    if (string.IsNullOrEmpty(serial)) throw new InvalidOperationException("未检测到 ADB 设备");

                    foreach (var zip in files)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (!File.Exists(zip)) throw new InvalidOperationException($"模块文件不存在: {zip}");
                        var zipPath = BridgePathPolicy.EnsureRegularFile(zip, "zip");
                        var remoteName = $"module_{Guid.NewGuid():N}.zip";
                        var remotePath = $"/data/local/tmp/{remoteName}";
                        try
                        {
                            LogEvent("module", "info", $"推送模块 {Path.GetFileName(zipPath)} -> {remoteName} ...");
                            var (pc, _, pe) = await RunProcessAsync(_adbExe, $"-s {serial} push \"{zipPath}\" {remotePath}", cancellationToken: ct);
                            if (pc != 0) throw new InvalidOperationException($"adb push 失败: {TruncateBridge(pe, 200)}");

                            LogEvent("module", "info", "检查 ROOT 权限...");
                            var (rc, rout, _) = await RunProcessAsync(_adbExe, $"-s {serial} shell \"su -c 'echo root_check'\"", timeoutSeconds: 15, cancellationToken: ct);
                            if (!rout.Contains("root_check"))
                                throw new InvalidOperationException("ROOT 权限未授予（请在手机上允许 su 弹窗）");

                            LogEvent("module", "info", $"magisk --install-module {remoteName} ...");
                            var (ic, iout, ie) = await RunProcessAsync(_adbExe,
                                $"-s {serial} shell \"su -c 'magisk --install-module {remotePath}'\"", cancellationToken: ct);
                            var combined = iout + ie;
                            var ok = ic == 0 && !combined.Contains("Offline") &&
                                     (combined.Contains("done", StringComparison.OrdinalIgnoreCase) ||
                                      combined.Contains("Success", StringComparison.OrdinalIgnoreCase) ||
                                      combined.Contains("reboot", StringComparison.OrdinalIgnoreCase));
                            if (!ok)
                            {
                                LogEvent("module", "warn", $"magisk 安装返回: {TruncateBridge(combined, 200)}");
                                LogEvent("module", "warn", "回退：解压后推送 /data/adb/modules 目录方式");
                                await InstallModuleViaDirectPushAsync(serial, zipPath, ct);
                            }
                            else
                            {
                                LogEvent("module", "success", $"模块 {Path.GetFileName(zipPath)} 安装成功");
                            }
                        }
                        finally
                        {
                            try
                            {
                                await RunProcessAsync(_adbExe, $"-s {serial} shell rm -f {remotePath}", timeoutSeconds: 15);
                            }
                            catch (Exception cleanupEx)
                            {
                                LogEvent("module", "warn", $"设备临时模块文件清理失败: {remoteName}: {cleanupEx.Message}");
                            }
                        }
                    }
                    LogEvent("module", "success", "模块安装完成，建议重启设备生效");
                    PushEventSafe("module.done", new { ok = true, operationId, operation = moduleTail.Operation, subOperation = "install", epoch = moduleTail.Epoch });
                }
                catch (OperationCanceledException)
                {
                    LogEvent("module", "warn", "模块安装已取消");
                    PushEventSafe("module.done", new { ok = false, error = "已取消", operationId, operation = moduleTail.Operation, subOperation = "install", epoch = moduleTail.Epoch });
                }
                catch (Exception ex)
                {
                    LogEvent("module", "error", "模块安装失败: " + ex);
                    PushEventSafe("module.done", new { ok = false, error = BridgeErrorText.Sanitize(ex.Message), operationId, operation = moduleTail.Operation, subOperation = "install", epoch = moduleTail.Epoch });
                }
                finally
                {
                    if (gateAcquired) DeviceOperationGate.Release();
                    _moduleCts.Clear(cts);
                }
            }, ct);
            return new { ok = true, operationId };
        }

        private static string SafeRelativeModulePath(string relativePath)
        {
            var normalized = relativePath.Replace('\\', '/');
            var segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length == 0)
                throw new InvalidOperationException("模块文件路径为空");

            foreach (var segment in segments)
            {
                if (!Regex.IsMatch(segment, @"^[A-Za-z0-9._-]{1,128}$") ||
                    segment is "." or ".." || segment.Contains("..", StringComparison.Ordinal))
                    throw new InvalidOperationException($"非法模块文件路径: {relativePath}");
            }

            return string.Join("/", segments);
        }

        /// <summary>Fallback: after extracting the module zip, push it directly to /data/adb/modules/&lt;name&gt;.</summary>
        private async Task InstallModuleViaDirectPushAsync(string serial, string zipPath, CancellationToken ct)
        {
            const long maxFileBytes = 2L * 1024 * 1024 * 1024;
            const long maxTotalBytes = 8L * 1024 * 1024 * 1024;
            const int maxEntries = 100_000;
            var tmpDir = Path.Combine(Path.GetTempPath(), "violet_module_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmpDir);
            try
            {
                long totalBytes = 0;
                var entryCount = 0;
                using (var fs = new FileStream(zipPath, FileMode.Open, FileAccess.Read))
                using (var zip = new System.IO.Compression.ZipArchive(fs, System.IO.Compression.ZipArchiveMode.Read))
                {
                    foreach (var entry in zip.Entries)
                    {
                        if (++entryCount > maxEntries)
                            throw new InvalidOperationException($"模块 zip 条目数超过上限 {maxEntries}，已拒绝解压。");
                        var destination = SafePath.CombineUnderRoot(tmpDir, entry.FullName);
                        if (entry.Name.Length == 0)
                        {
                            Directory.CreateDirectory(destination);
                            continue;
                        }
                        if (entry.Length > maxFileBytes)
                            throw new InvalidOperationException($"模块 zip 单文件超过上限 {maxFileBytes} 字节，已拒绝解压。");
                        Directory.CreateDirectory(Path.GetDirectoryName(destination) ?? tmpDir);
                        using var input = entry.Open();
                        using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                        var buffer = new byte[81920];
                        long fileBytes = 0;
                        while (true)
                        {
                            var read = input.Read(buffer, 0, buffer.Length);
                            if (read <= 0) break;
                            fileBytes += read;
                            totalBytes += read;
                            if (fileBytes > maxFileBytes || totalBytes > maxTotalBytes)
                                throw new InvalidOperationException("模块 zip 解压体积超过预算，已拒绝解压。");
                            output.Write(buffer, 0, read);
                        }
                    }
                }
                var modName = $"module_{Guid.NewGuid():N}";
                var remoteDir = $"/data/adb/modules/{modName}";
                var (rmc, _, rme) = await RunProcessAsync(_adbExe, $"-s {serial} shell \"su -c 'rm -rf {remoteDir} && mkdir -p {remoteDir}'\"", timeoutSeconds: 15);
                if (rmc != 0) throw new InvalidOperationException($"创建模块目录失败: {TruncateBridge(rme, 150)}");
                foreach (var localFile in Directory.GetFiles(tmpDir, "*", SearchOption.AllDirectories).OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
                {
                    ct.ThrowIfCancellationRequested();
                    var rel = SafeRelativeModulePath(localFile.Substring(tmpDir.Length).TrimStart('\\', '/').Replace('\\', '/'));
                    var (pc, _, pe) = await RunProcessAsync(_adbExe, $"-s {serial} push \"{localFile}\" /data/local/tmp/_modfile");
                    if (pc != 0) throw new InvalidOperationException($"推送 {rel} 失败: {TruncateBridge(pe, 150)}");
                    var (cc, _, ce) = await RunProcessAsync(_adbExe,
                        $"-s {serial} shell \"su -c 'mkdir -p \\\"{remoteDir}/{Path.GetDirectoryName(rel).Replace('\\','/')}\\\" && cp /data/local/tmp/_modfile \\\"{remoteDir}/{rel}\\\" && rm -f /data/local/tmp/_modfile'\"",
                        timeoutSeconds: 30);
                    if (cc != 0) throw new InvalidOperationException($"复制 {rel} 到模块目录失败: {TruncateBridge(ce, 150)}");
                }
                var (chc, _, che) = await RunProcessAsync(_adbExe, $"-s {serial} shell \"su -c 'chmod -R 755 {remoteDir}'\"", timeoutSeconds: 15);
                if (chc != 0) throw new InvalidOperationException($"设置模块权限失败: {TruncateBridge(che, 150)}");
                LogEvent("module", "success", $"直接安装完成: {modName}（重启后生效）");
            }
            finally
            {
                try { Directory.Delete(tmpDir, true); } catch { }
                try
                {
                    await RunProcessAsync(_adbExe, $"-s {serial} shell \"su -c 'rm -f /data/local/tmp/_modfile'\"", timeoutSeconds: 15);
                }
                catch (Exception cleanupEx)
                {
                    LogEvent("module", "warn", "远端临时文件清理失败: " + BridgeErrorText.Sanitize(cleanupEx.Message));
                }
            }
        }

        private static void ExtractSevenZipWithSharpCompress(string archivePath, string destination)
        {
            const long maxFileBytes = 2L * 1024 * 1024 * 1024;
            const long maxTotalBytes = 8L * 1024 * 1024 * 1024;
            const int maxEntries = 100_000;
            long totalBytes = 0;
            var entryCount = 0;

            using var archive = SevenZipArchive.OpenArchive(archivePath, new ReaderOptions());
            if (archive.IsEncrypted)
                throw new InvalidOperationException("7z archive is encrypted and cannot be extracted automatically.");

            foreach (var entry in archive.Entries)
            {
                if (++entryCount > maxEntries)
                    throw new InvalidOperationException($"7z 条目数超过上限 {maxEntries}，已拒绝解压。");

                var target = SafePath.CombineUnderRoot(destination, entry.Key);
                if (entry.IsDirectory)
                {
                    Directory.CreateDirectory(target);
                    continue;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                using var input = entry.OpenEntryStream();
                using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                var buffer = new byte[81920];
                long fileBytes = 0;
                while (true)
                {
                    var read = input.Read(buffer, 0, buffer.Length);
                    if (read <= 0) break;
                    fileBytes += read;
                    totalBytes += read;
                    if (fileBytes > maxFileBytes)
                        throw new InvalidOperationException($"7z 单文件解压超过上限 {maxFileBytes} 字节，已拒绝。");
                    if (totalBytes > maxTotalBytes)
                        throw new InvalidOperationException($"7z 总解压体积超过上限 {maxTotalBytes} 字节，已拒绝。");
                    output.Write(buffer, 0, read);
                }
            }

            var rootWithSeparator = Path.GetFullPath(destination)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            foreach (var file in Directory.GetFiles(destination, "*", SearchOption.AllDirectories))
            {
                var full = Path.GetFullPath(file);
                if (!full.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"7z 解压结果越出临时目录：{file}");
            }
        }

        private object ModuleHiddenRootImpl(JsonElement args)
        {
            var zipPath = Str(args, "zipPath");
            var schemes = new List<string>();
            if (args.TryGetProperty("schemes", out var sa) && sa.ValueKind == JsonValueKind.Array)
                foreach (var s in sa.EnumerateArray()) { var v = s.GetString(); if (!string.IsNullOrWhiteSpace(v)) schemes.Add(v!.Trim().ToLowerInvariant()); }
            var extraLsp = Bool(args, "extraLsp", false);
            var rescueModule = Bool(args, "rescueModule", false);

            // Destructive operation: hidden root modifies system modules and reboots the device.
            RequireConfirm(args, "HIDDEN-ROOT");

            var cts = new CancellationTokenSource();
            _moduleCts.Replace(cts);
            if (!_moduleCts.TryGetToken(out var ct))
                throw new InvalidOperationException("任务槽已关闭，请重试");
            var operationId = NextLongOperationId();
            var moduleTail = DoneEventContract.Tail(DoneEventContract.OperationModule);
            _ = LongTaskCancelHelper.RunDetachedBodyAsync(async ct =>
            {
                var gateAcquired = false;
                string? extractPath = null;
                string? serial = null;
                var stagingPrepared = false;
                const string deviceStaging = "/storage/emulated/0/violet";
                try
                {
                    await DeviceOperationGate.WaitAsync(ct);
                    gateAcquired = true;
                    ct.ThrowIfCancellationRequested();

                    if (string.IsNullOrWhiteSpace(zipPath) || !File.Exists(zipPath) ||
                        !Path.GetExtension(zipPath).Equals(".7z", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("请先选择有效的隐藏环境资源包 7z 文件");
                    zipPath = BridgePathPolicy.EnsureRegularFile(zipPath, "zipPath");

                    // Extraction is handled by the bundled SharpCompress parser only.
                    // An external 7z.exe would add a mutable binary to the trust boundary.

                    // Scheme mapping used by hidden-environment extraction.
                    var schemeKeys = schemes
                        .Select(s => s.Replace("-", "").Replace("_", ""))
                        .ToHashSet(StringComparer.OrdinalIgnoreCase);
                    string suCommand, moduleInstallCommand;
                    if (schemeKeys.Overlaps(new[] { "sukisu", "sukisulkm", "sukisugki", "sukilkm", "sukigki" }))
                    {
                        suCommand = "shell su -c";
                        moduleInstallCommand = "ksud module install";
                    }
                    else
                    {
                        suCommand = "shell su -c";
                        moduleInstallCommand = "magisk --install-module";
                    }
                    LogEvent("module", "info", $"方案: {(string.IsNullOrEmpty(string.Join(",", schemes)) ? "magisk" : string.Join(",", schemes))}，命令前缀: {suCommand}");

                    serial = await RequireSingleAdbSerialAsync();

                    // Extract the 7z archive.
                    extractPath = Path.Combine(Path.GetTempPath(), "violet_hiddenroot_" + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(extractPath);
                    LogEvent("module", "info", "解压资源包（内置 SharpCompress）...");
                    await Task.Run(() => ExtractSevenZipWithSharpCompress(zipPath, extractPath));

                    LogEvent("module", "info", "检查 ROOT 权限（请在手机上允许 su 弹窗）...");
                    var (rc, rout, _) = await RunProcessAsync(_adbExe, $"-s {serial} shell \"su -c 'echo root_check'\"", timeoutSeconds: 15);
                    if (rc != 0 || !rout.Contains("root_check")) throw new InvalidOperationException("ROOT 权限未授予");

                    // Rebuild the fixed tool-owned staging directory; it never accepts external input.
                    var (rmc, _, rme) = await RunProcessAsync(_adbExe, $"-s {serial} {suCommand} \"rm -rf {deviceStaging}\"", timeoutSeconds: 15);
                    if (rmc != 0) throw new InvalidOperationException($"清理旧资源目录失败: {TruncateBridge(rme, 160)}");
                    var (mkc, _, mke) = await RunProcessAsync(_adbExe, $"-s {serial} {suCommand} \"mkdir -p {deviceStaging}\"", timeoutSeconds: 15);
                    if (mkc != 0) throw new InvalidOperationException($"创建资源目录失败: {TruncateBridge(mke, 160)}");
                    var (chc, _, che) = await RunProcessAsync(_adbExe, $"-s {serial} {suCommand} \"chmod 777 {deviceStaging}\"", timeoutSeconds: 15);
                    if (chc != 0) throw new InvalidOperationException($"设置资源目录权限失败: {TruncateBridge(che, 160)}");
                    stagingPrepared = true;

                    var files = Directory.GetFiles(extractPath, "*", SearchOption.AllDirectories)
                        .Where(f => !f.EndsWith(".apk", StringComparison.OrdinalIgnoreCase))
                        .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                        .ToList();
                    int total = files.Count + 4 + (extraLsp ? 1 : 0) + (rescueModule ? 1 : 0);
                    int done = 0;
                    LogEvent("module", "info", $"推送 {files.Count} 个文件到设备...");
                    foreach (var file in files)
                    {
                        ct.ThrowIfCancellationRequested();
                        var fileName = Path.GetFileName(file);
                        var (pc, _, pe) = await RunProcessAsync(_adbExe, $"-s {serial} push \"{file}\" {deviceStaging}/{fileName}");
                        if (pc != 0) throw new InvalidOperationException($"推送 {fileName} 失败: {TruncateBridge(pe, 160)}");
                        done++;
                        PushEventSafe("progress", new { percent = done * 100.0 / total });
                    }
                    var (pchc, _, pche) = await RunProcessAsync(_adbExe, $"-s {serial} {suCommand} \"chmod -R 777 {deviceStaging}/*\"", timeoutSeconds: 15);
                    if (pchc != 0) throw new InvalidOperationException($"设置资源文件权限失败: {TruncateBridge(pche, 160)}");

                    // Install the core modules (firstBatch: 1,2,3,5.zip).
                    var installList = new List<string> { "1.zip", "2.zip", "3.zip", "5.zip" };
                    if (extraLsp) installList.Add("6.zip");
                    if (rescueModule) installList.Add("9.zip");
                    foreach (var mod in installList)
                    {
                        LogEvent("module", "info", $"安装模块 {mod} ...");
                        var (ic, iout, ie) = await RunProcessAsync(_adbExe,
                            $"-s {serial} {suCommand} \"{moduleInstallCommand} {deviceStaging}/{mod}\"");
                        var combined = iout + ie;
                        var lower = combined.ToLowerInvariant();
                        var failed = ic != 0 ||
                                     lower.Contains("fail") || lower.Contains("error") ||
                                     lower.Contains("offline") || lower.Contains("not found");
                        if (failed)
                            throw new InvalidOperationException($"{mod} 安装失败（exit={ic}）: {TruncateBridge(combined, 200)}");
                        LogEvent("module", "success", $"{mod} 安装成功");
                        done++;
                        PushEventSafe("progress", new { percent = done * 100.0 / total });
                    }

                    LogEvent("module", "info", "重启设备...");
                    var (rebootCode, _, rebootErr) = await RunProcessAsync(_adbExe, $"-s {serial} reboot", timeoutSeconds: 15);
                    if (rebootCode != 0)
                        throw new InvalidOperationException($"重启设备失败: {TruncateBridge(rebootErr, 160)}");
                    LogEvent("module", "success", "隐藏 ROOT 环境刷写流程已完成");
                    PushEventSafe("progress", new { percent = 100.0 });
                    PushEventSafe("module.done", new { ok = true, operationId, operation = moduleTail.Operation, subOperation = "hidden-root", epoch = moduleTail.Epoch });
                }
                catch (OperationCanceledException)
                {
                    LogEvent("module", "warn", "隐藏 ROOT 刷写已取消");
                    PushEventSafe("module.done", new { ok = false, error = "已取消", operationId, operation = moduleTail.Operation, subOperation = "hidden-root", epoch = moduleTail.Epoch });
                    await CleanupHiddenRootStaging(serial, stagingPrepared, deviceStaging);
                }
                catch (Exception ex)
                {
                    LogEvent("module", "error", "隐藏 ROOT 刷写失败: " + ex);
                    PushEventSafe("module.done", new { ok = false, error = BridgeErrorText.Sanitize(ex.Message), operationId, operation = moduleTail.Operation, subOperation = "hidden-root", epoch = moduleTail.Epoch });
                    await CleanupHiddenRootStaging(serial, stagingPrepared, deviceStaging);
                }
                finally
                {
                    if (extractPath != null)
                    {
                        try { Directory.Delete(extractPath, true); } catch { }
                    }
                    if (gateAcquired) DeviceOperationGate.Release();
                    _moduleCts.Clear(cts);
                }
            }, ct);
            return new { ok = true, operationId };
        }

        private object ModuleDownloadPackageImpl(JsonElement args)
        {
            // Public Lanzou cloud share URL for manual browser download.
            var url = "https://wwauy.lanzouv.com/izhBC42c9y7e";
            return new
            {
                ok = true,
                url,
                note = "隐藏环境资源包 V6.0 为蓝奏云分享页，已获取真实地址，请在浏览器中打开手动下载"
            };
        }

        private static readonly Dictionary<string, string> DetectAppApkMap = new(StringComparer.OrdinalIgnoreCase)
        {
            ["momo"] = "1.apk", ["ruru"] = "2.apk", ["hunter"] = "3.apk", ["luna"] = "4.apk",
            ["紫色放大镜"] = "5.apk", ["密钥认证"] = "6.apk", ["应用列表检测器"] = "7.apk",
            ["应用检测"] = "7.apk", ["春秋检测3.8"] = "8.apk", ["春秋检测"] = "8.apk",
            ["mt管理器"] = "9.apk"
        };

        private object ModuleInstallDetectAppsImpl(JsonElement args)
        {
            RequireConfirm(args, "INSTALL-DETECT");
            var apps = new List<string>();
            if (args.TryGetProperty("apps", out var aa) && aa.ValueKind == JsonValueKind.Array)
                foreach (var a in aa.EnumerateArray()) { var s = a.GetString(); if (!string.IsNullOrWhiteSpace(s)) apps.Add(s!.Trim()); }

            var cts = new CancellationTokenSource();
            _moduleCts.Replace(cts);
            if (!_moduleCts.TryGetToken(out var ct))
                throw new InvalidOperationException("任务槽已关闭，请重试");
            var operationId = NextLongOperationId();
            var moduleTail = DoneEventContract.Tail(DoneEventContract.OperationModule);
            _ = LongTaskCancelHelper.RunDetachedBodyAsync(async ct =>
            {
                var gateAcquired = false;
                try
                {
                    await DeviceOperationGate.WaitAsync(ct);
                    gateAcquired = true;
                    ct.ThrowIfCancellationRequested();
                    var serial = await RequireSingleAdbSerialAsync();
                    if (string.IsNullOrEmpty(serial)) throw new InvalidOperationException("未检测到 ADB 设备");

                    // Look for the real APK in the program directory / temp extraction directory
                    var baseDir = AppDomain.CurrentDomain.BaseDirectory;
                    var candidates = new List<string> { baseDir, Path.Combine(baseDir, "Downloads"), Path.GetTempPath() };
                    var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var dir in candidates)
                    {
                        if (!Directory.Exists(dir)) continue;
                        foreach (var apk in Directory.EnumerateFiles(dir, "*.apk", SearchOption.AllDirectories))
                        {
                            var name = Path.GetFileName(apk);
                            if (!found.ContainsKey(name)) found[name] = apk;
                        }
                    }

                    var selected = new List<(string Display, string Apk)>();
                    var missing = new List<string>();
                    foreach (var app in apps)
                    {
                        var key = app.Trim().ToLowerInvariant();
                        var want = DetectAppApkMap.TryGetValue(key, out var apk) ? apk : app;
                        if (!want.EndsWith(".apk", StringComparison.OrdinalIgnoreCase)) want += ".apk";
                        if (found.TryGetValue(want, out var path))
                            selected.Add((app, path));
                        else
                            missing.Add(app);
                    }
                    if (selected.Count == 0)
                        throw new InvalidOperationException("未找到检测应用 APK（1.apk~9.apk 需先解压隐藏环境资源包）");
                    if (missing.Count > 0)
                        LogEvent("module", "warn", $"以下检测应用未找到 APK：{string.Join("、", missing)}");

                    int okCount = 0, failCount = 0;
                    foreach (var (display, apk) in selected)
                    {
                        ct.ThrowIfCancellationRequested();
                        LogEvent("module", "info", $"安装检测应用 {display} ({Path.GetFileName(apk)}) ...");
                        var (ic, iout, ie) = await RunProcessAsync(_adbExe, $"-s {serial} install -r \"{apk}\"", cancellationToken: ct);
                        var combined = iout + ie;
                        if (combined.Contains("Success"))
                        {
                            okCount++;
                            LogEvent("module", "success", $"{display} 安装成功");
                        }
                        else
                        {
                            failCount++;
                            LogEvent("module", "warn", $"{display} 安装失败: {TruncateBridge(combined, 150)}");
                        }
                    }
                    LogEvent("module", "info", $"检测软件安装完成：成功 {okCount}，失败 {failCount}，缺失 {missing.Count}");
                    PushEventSafe("module.done", new
                    {
                        ok = failCount == 0 && missing.Count == 0,
                        installed = okCount,
                        failed = failCount,
                        missing = missing.Count,
                        operationId,
                        operation = moduleTail.Operation,
                        subOperation = "detect-apps",
                        epoch = moduleTail.Epoch
                    });
                }
                catch (OperationCanceledException)
                {
                    LogEvent("module", "warn", "检测应用安装已取消");
                    PushEventSafe("module.done", new { ok = false, error = "已取消", operationId, operation = moduleTail.Operation, subOperation = "detect-apps", epoch = moduleTail.Epoch });
                }
                catch (Exception ex)
                {
                    LogEvent("module", "error", "检测应用安装失败: " + ex);
                    PushEventSafe("module.done", new { ok = false, error = BridgeErrorText.Sanitize(ex.Message), operationId, operation = moduleTail.Operation, subOperation = "detect-apps", epoch = moduleTail.Epoch });
                }
                finally
                {
                    if (gateAcquired) DeviceOperationGate.Release();
                    _moduleCts.Clear(cts);
                }
            }, ct);
            return new { ok = true, operationId };
        }

        private object ModuleCancel()
        {
            var outcome = LongTaskCancelHelper.Cancel(_moduleCts.Current);
            var cancelled = outcome.Cancelled;
            LogEvent("module", "warn", cancelled ? "已发送模块任务取消信号" : "没有正在执行的模块任务");
            return new { ok = outcome.Ok, cancelled, message = cancelled ? "已发送取消信号" : "没有正在执行的模块任务" };
        }

        // ════════════════════════ 6. upgrade.check ════════════════════════

        private object UpgradeCheckImpl()
        {
            // Legacy code has no online update endpoint: report local version info honestly
            return new { hasUpdate = false, version = "3.2.321", error = "在线检查通道未配置" };
        }

        // ════════════════════════ 8. contacts.exportVcf ════════════════════════

        private async Task<object> ContactsExportVcfImpl(JsonElement args)
        {
            var savePath = Str(args, "savePath");
            if (string.IsNullOrWhiteSpace(savePath)) throw new InvalidOperationException("缺少 savePath");
            savePath = SafePath.ValidateNewOutputFile(savePath, "savePath");
            RequireConfirm(args, "CONTACTS-EXPORT");

            var serial = await RequireSingleAdbSerialAsync();
            if (string.IsNullOrEmpty(serial)) throw new InvalidOperationException("未检测到 ADB 设备");

            LogEvent("backup", "info", "正在从设备读取联系人...");
            string? tempVcf = null;
            try
            {
                // Generate the VCF via a content query
                await RunProcessAsync(_adbExe, $"-s {serial} shell rm -f /sdcard/Download/contacts.vcf", timeoutSeconds: 15);
                var (qc, qout, _) = await RunProcessAsync(_adbExe,
                    $"-s {serial} shell content query --uri content://com.android.contacts/data/phones --projection display_name:data1",
                    timeoutSeconds: 15);
                if (string.IsNullOrWhiteSpace(qout)) throw new InvalidOperationException("设备联系人查询无结果");

                var vcf = new StringBuilder();
                int count = 0;
                foreach (var line in qout.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var (name, phone) = VCardFormatter.ParseContactsRow(line);
                    if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(phone)) continue;
                    vcf.Append(VCardFormatter.FormatContact(name, phone));
                    count++;
                }
                if (count == 0) throw new InvalidOperationException("未解析到联系人");

                tempVcf = Path.Combine(Path.GetTempPath(), $"contacts_export_{Guid.NewGuid():N}.vcf");
                File.WriteAllText(tempVcf, vcf.ToString(), new UTF8Encoding(false));
                Directory.CreateDirectory(Path.GetDirectoryName(savePath)!);
                var (pc, _, pe) = await RunProcessAsync(_adbExe, $"-s {serial} push \"{tempVcf}\" /sdcard/Download/contacts.vcf");
                if (pc != 0) throw new InvalidOperationException($"push vcf 失败: {TruncateBridge(pe, 200)}");
                var (rc, _, re) = await RunProcessAsync(_adbExe, $"-s {serial} pull /sdcard/Download/contacts.vcf \"{savePath}\"");
                if (!File.Exists(savePath))
                    throw new InvalidOperationException($"pull vcf 失败: {TruncateBridge(re, 200)}");
                LogEvent("backup", "success", $"联系人已导出 {count} 条 -> {savePath}");
                return new { ok = true, count };
            }
            finally
            {
                if (tempVcf != null)
                {
                    try { File.Delete(tempVcf); } catch { }
                }
                try
                {
                    await RunProcessAsync(_adbExe, $"-s {serial} shell rm -f /sdcard/Download/contacts.vcf", timeoutSeconds: 15);
                }
                catch (Exception cleanupEx)
                {
                    LogEvent("backup", "warn", "设备临时 VCF 清理失败: " + cleanupEx.Message);
                }
            }
        }

        // ════════════════════════ 9. transfer.push / pull ════════════════════════

        private static readonly Regex TransferPctRegex = new(@"\[\s*(?<p>\d{1,3}(?:\.\d+)?)\s*\]", RegexOptions.Compiled);
        private static readonly Regex TransferSpeedRegex = new(@"(?<s>\d+(?:\.\d+)?\s*(?:B/s|KB/s|MB/s|GB/s))", RegexOptions.Compiled);

        private object TransferPushImpl(JsonElement args) => TransferRunImpl(args, isPush: true);
        private object TransferPullImpl(JsonElement args) => TransferRunImpl(args, isPush: false);

        private object TransferRunImpl(JsonElement args, bool isPush)
        {
            var local = Str(args, "local");
            var remote = Str(args, "remote");
            var destDir = Str(args, "destDir");
            var cts = RegisterLongTaskCts(ref _transferCts);
            var ct = cts.Token;
            var transferTail = DoneEventContract.Tail(DoneEventContract.OperationTransfer);

            string localPullPath = "";
            if (isPush)
            {
                if (string.IsNullOrWhiteSpace(local) || !File.Exists(local)) throw new InvalidOperationException("本地文件不存在");
                if (string.IsNullOrWhiteSpace(remote)) throw new InvalidOperationException("缺少 remote 目标路径");
                local = BridgePathPolicy.EnsureRegularFile(local, "local");
                RequireConfirm(args, "ADB-TRANSFER");
            }
            else
            {
                if (string.IsNullOrWhiteSpace(remote)) throw new InvalidOperationException("缺少 remote 设备路径");
                if (string.IsNullOrWhiteSpace(destDir)) throw new InvalidOperationException("缺少 destDir");
                destDir = SafePath.ValidateUserOutputDirectory(destDir, "destDir");
                var fileName = SafePath.GetSafeFileName(Path.GetFileName(remote.TrimEnd('/', '\\')));
                Directory.CreateDirectory(destDir);
                localPullPath = SafePath.ValidateNewOutputFile(Path.Combine(destDir, fileName));
            }
            BridgePathPolicy.RequireSafeDevicePath(remote, "remote");

            _ = LongTaskCancelHelper.RunDetachedBodyAsync(async ct =>
            {
                var gateAcquired = false;
                Process? process = null;
                try
                {
                    await DeviceOperationGate.WaitAsync(ct);
                    gateAcquired = true;
                    var outSerial = await RequireSingleAdbSerialAsync();
                    if (string.IsNullOrEmpty(outSerial))
                        throw new InvalidOperationException("未检测到 ADB 设备");

                    var psi = new ProcessStartInfo
                    {
                        FileName = _adbExe,
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        CreateNoWindow = true,
                        StandardOutputEncoding = Encoding.UTF8,
                        StandardErrorEncoding = Encoding.UTF8
                    };
                    psi.ArgumentList.Add("-s");
                    psi.ArgumentList.Add(outSerial);
                    psi.ArgumentList.Add(isPush ? "push" : "pull");
                    if (isPush)
                    {
                        psi.ArgumentList.Add(local);
                        psi.ArgumentList.Add(remote);
                    }
                    else
                    {
                        psi.ArgumentList.Add(remote);
                        psi.ArgumentList.Add(localPullPath);
                    }
                    process = new Process { StartInfo = psi, EnableRaisingEvents = true };
                    void OnData(string? line)
                    {
                        if (string.IsNullOrWhiteSpace(line)) return;
                        var pm = TransferPctRegex.Match(line);
                        if (pm.Success)
                        {
                            double pct = double.Parse(pm.Groups["p"].Value);
                            var sm = TransferSpeedRegex.Match(line);
                            PushEventSafe("file.progress", new { percent = Math.Clamp(pct, 0, 100), speed = sm.Success ? sm.Groups["s"].Value : "" });
                        }
                        LogEvent("transfer", "info", line.Trim());
                    }
                    process.OutputDataReceived += (_, e) => OnData(e.Data);
                    process.ErrorDataReceived += (_, e) => OnData(e.Data);
                    process.Start();
                    process.BeginOutputReadLine();
                    process.BeginErrorReadLine();
                    await process.WaitForExitAsync(ct);
                    if (process.ExitCode == 0)
                    {
                        LogEvent("transfer", "success", "传输完成");
                        PushEventSafe("file.progress", new { percent = 100.0, speed = "" });
                        PushEventSafe("transfer.done", new { ok = true, operation = transferTail.Operation, epoch = transferTail.Epoch });
                    }
                    else
                    {
                        PushEventSafe("transfer.done", new { ok = false, error = $"adb 退出码 {process.ExitCode}", operation = transferTail.Operation, epoch = transferTail.Epoch });
                    }
                }
                catch (OperationCanceledException)
                {
                    PushEventSafe("transfer.done", new { ok = false, error = "已取消", operation = transferTail.Operation, epoch = transferTail.Epoch });
                }
                catch (Exception ex)
                {
                    LogEvent("transfer", "error", "传输失败: " + ex);
                    PushEventSafe("transfer.done", new { ok = false, error = BridgeErrorText.Sanitize(ex.Message), operation = transferTail.Operation, epoch = transferTail.Epoch });
                }
                finally
                {
                    if (process != null)
                    {
                        try
                        {
                            if (!process.HasExited)
                            {
                                process.Kill(entireProcessTree: true);
                                process.WaitForExit(3000);
                            }
                        }
                        catch { }
                        finally { process.Dispose(); }
                    }
                    if (gateAcquired) DeviceOperationGate.Release();
                    ReleaseLongTaskCts(ref _transferCts, cts);
                }
            }, ct);
            return new { ok = true };
        }

        // ════════════════════════ 10. app.resolveNames / app.rootInstall ════════════════════════

        private async Task<object> AppResolveNamesImpl(JsonElement args)
        {
            var packages = new List<string>();
            if (args.TryGetProperty("packages", out var pa) && pa.ValueKind == JsonValueKind.Array)
                foreach (var p in pa.EnumerateArray()) { var s = p.GetString(); if (!string.IsNullOrWhiteSpace(s)) packages.Add(ValidateAndroidPackageName(s!.Trim())); }

            var serial = await RequireSingleAdbSerialAsync();
            if (string.IsNullOrEmpty(serial)) throw new InvalidOperationException("未检测到 ADB 设备");

            // Candidate paths for the bundled aapt-arm-pie binary.
            var baseDir = AppDomain.CurrentDomain.BaseDirectory;
            var aaptCandidates = new[]
            {
                Path.Combine(baseDir, "aapt-arm-pie"),
                // Development fallback: src\bin\<Configuration>\net10.0-windows resolves to the repository root.
                Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "vendor", "runtime", "aapt-arm-pie"))
            };
            var aaptLocal = aaptCandidates.FirstOrDefault(File.Exists);
            var results = new List<object>();
            if (aaptLocal == null)
            {
                // Without aapt, return the package name as a placeholder honestly; do not report a fake name
                foreach (var pkg in packages)
                    results.Add(new { pkg, appName = pkg, version = "" });
                return results.ToArray();
            }

            const string deviceAapt = "/data/local/tmp/aapt-arm-pie";
            try
            {
                await RunProcessAsync(_adbExe, $"-s {serial} push \"{aaptLocal}\" {deviceAapt}");
                await RunProcessAsync(_adbExe, $"-s {serial} shell chmod 755 {deviceAapt}", timeoutSeconds: 15);

                foreach (var pkg in packages)
                {
                    string appName = pkg, version = "";
                    var pathOut = await AdbShellAsync($"-s {serial} pm path {pkg}");
                    string deviceApk = "";
                    foreach (var l in pathOut.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        var t = l.Trim();
                        if (t.StartsWith("package:")) { deviceApk = t.Substring("package:".Length); break; }
                    }
                    if (!string.IsNullOrWhiteSpace(deviceApk))
                    {
                        if (!IsSafeDeviceApkPath(deviceApk))
                            throw new InvalidOperationException("pm path 返回了非法 APK 路径，已拒绝调用 aapt。");
                        var badging = await AdbShellAsync($"-s {serial} shell {deviceAapt} d badging \"{deviceApk}\"");
                        var mCn = Regex.Match(badging, "application-label-zh-CN:'([^']+)'", RegexOptions.IgnoreCase);
                        var mZh = Regex.Match(badging, "application-label-zh:'([^']+)'", RegexOptions.IgnoreCase);
                        var mDef = Regex.Match(badging, "application-label:'([^']+)'", RegexOptions.IgnoreCase);
                        var mVer = Regex.Match(badging, "versionName='([^']+)'", RegexOptions.IgnoreCase);
                        if (mCn.Success) appName = mCn.Groups[1].Value;
                        else if (mZh.Success) appName = mZh.Groups[1].Value;
                        else if (mDef.Success) appName = mDef.Groups[1].Value;
                        if (mVer.Success) version = mVer.Groups[1].Value;
                    }
                    results.Add(new { pkg, appName, version });
                }
                return results.ToArray();
            }
            finally
            {
                try
                {
                    await RunProcessAsync(_adbExe, $"-s {serial} shell rm -f {deviceAapt}", timeoutSeconds: 15);
                }
                catch (Exception cleanupEx)
                {
                    LogEvent("app", "warn", $"设备临时 aapt 清理失败: {cleanupEx.Message}");
                }
            }
        }

        private static bool IsSafeDeviceApkPath(string path)
        {
            // pm path output is fed into a remote shell; reject whitespace and shell metacharacters
            // even though the caller quotes it, so a malformed package cannot break the command.
            return path.Length <= 4096 &&
                   path.StartsWith("/", StringComparison.Ordinal) &&
                   path.IndexOfAny(new[] { '"', '\'', '`', ';', '&', '|', '$', '>', '<', '\r', '\n', ' ', '\t' }) < 0;
        }

        private async Task<object> AppRootInstallImpl(JsonElement args)
        {
            RequireConfirm(args, "INSTALL-ROOT");
            var apk = Str(args, "apk");
            if (string.IsNullOrWhiteSpace(apk) || !File.Exists(apk)) throw new InvalidOperationException("APK 不存在");
            apk = BridgePathPolicy.EnsureRegularFile(apk, "apk");
            if (!Path.GetExtension(apk).Equals(".apk", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("仅允许安装 .apk 文件");
            var gateAcquired = false;
            await DeviceOperationGate.WaitAsync();
            gateAcquired = true;
            try
            {
                var serial = await RequireSingleAdbSerialAsync();
                if (string.IsNullOrEmpty(serial)) throw new InvalidOperationException("未检测到 ADB 设备");
                var remote = $"/data/local/tmp/app_install_{Guid.NewGuid():N}.apk";
                var localSize = (ulong)new FileInfo(apk).Length;
                if (localSize == 0) throw new InvalidOperationException("APK 文件为空");
                try
                {
                    var (pc, pout, perr) = await RunProcessAsync(_adbExe, $"-s {serial} push \"{apk}\" {remote}");
                    if (pc != 0) throw new InvalidOperationException($"APK 推送失败: {TruncateBridge(pout + perr, 200)}");
                    var (sc, sout, serr) = await RunProcessAsync(_adbExe, $"-s {serial} shell \"stat -c %s {remote}\"", timeoutSeconds: 15);
                    if (sc != 0 || !ulong.TryParse(sout.Trim(), out var remoteSize) || remoteSize != localSize)
                        throw new InvalidOperationException($"APK 推送后大小校验失败: {(sout + serr).Trim()}");
                    var (ic, iout, ie) = await RunProcessAsync(_adbExe,
                        $"-s {serial} shell \"su -c 'pm install -r {remote}'\"");
                    var combined = iout + ie;
                    if (ic != 0 || !combined.Contains("Success"))
                        throw new InvalidOperationException($"ROOT 静默安装失败: {TruncateBridge(combined, 200)}");
                    return new { ok = true };
                }
                finally
                {
                    try
                    {
                        await RunProcessAsync(_adbExe, $"-s {serial} shell rm -f {remote}", timeoutSeconds: 15);
                    }
                    catch (Exception cleanupEx)
                    {
                        LogEvent("module", "warn", $"设备临时 APK 清理失败: {cleanupEx.Message}");
                    }
                }
            }
            finally
            {
                if (gateAcquired) DeviceOperationGate.Release();
            }
        }

        // ════════════════════════ 12. rom.lenovoQuery / rom.launchDownloader ════════════════════════

        private const string LenovoMachineQueryUrl = "https://ptstpd.lenovo.com.cn/home/ConfigurationQuery/getMachineSequenceInfo";
        private const string LenovoPackageQueryUrl = "https://ptstpd.lenovo.com.cn/home/ConfigurationQuery/getPadFlashingMachine";

        private async Task<object> RomLenovoQueryImpl(JsonElement args)
        {
            var input = (Str(args, "sn") + Str(args, "mtm")).Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(input))
                return new { ok = false, items = Array.Empty<object>(), error = "请输入 8 位 SN 或 10 位 MTM" };

            try
            {
                string? mtm = null;
                string? machineName = null;
                if (input.Length == 8)
                {
                    var machineJson = await GetBoundedStringAsync(BridgeHttp, $"{LenovoMachineQueryUrl}?MachineNo={Uri.EscapeDataString(input)}");
                    using var mdoc = JsonDocument.Parse(machineJson);
                    if (TryGetInt(mdoc.RootElement, "StatusCode") != 200 ||
                        !mdoc.RootElement.TryGetProperty("data", out var mData) || mData.ValueKind != JsonValueKind.Object)
                        return new { ok = false, items = Array.Empty<object>(), error = "未找到机器信息" };
                    machineName = TryStr(mData, "MachineName");
                    mtm = TryStr(mData, "MTM");
                    if (string.IsNullOrWhiteSpace(mtm))
                        return new { ok = false, items = Array.Empty<object>(), error = "已找到机器信息，但未返回 MTM" };
                }
                else if (input.Length == 10)
                {
                    mtm = input;
                }
                else
                {
                    return new { ok = false, items = Array.Empty<object>(), error = "只支持 8 位 SN 或 10 位 MTM" };
                }

                using var content = new StringContent(JsonSerializer.Serialize(new { mtm }), Encoding.UTF8, "application/json");
                using var resp = await BridgeHttp.PostAsync(LenovoPackageQueryUrl, content);
                var body = await ReadBoundedStringAsync(resp);
                if (!resp.IsSuccessStatusCode)
                    return new { ok = false, items = Array.Empty<object>(), error = $"HTTP {(int)resp.StatusCode}" };
                using var pdoc = JsonDocument.Parse(body);
                if (TryGetInt(pdoc.RootElement, "code") != 200 ||
                    !pdoc.RootElement.TryGetProperty("data", out var pData))
                    return new { ok = false, items = Array.Empty<object>(), error = "未找到刷机包" };

                var items = new List<object>();
                if (pData.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in pData.EnumerateArray())
                    {
                        if (item.ValueKind != JsonValueKind.Object) continue;
                        var url = TryStr(item, "download_url", "downloadUrl");
                        var name = string.IsNullOrWhiteSpace(TryStr(item, "market_name", "marketName"))
                            ? TryStr(item, "product_name", "productName")
                            : TryStr(item, "market_name", "marketName");
                        var note = $"版本:{TryStr(item, "latest_version", "latestVersion")} 方式:{TryStr(item, "flashing_machine_method", "flashingMachineMethod")}";
                        items.Add(new { name, url, note });
                    }
                }
                if (items.Count == 0)
                    return new { ok = false, items = Array.Empty<object>(), error = "未找到刷机包" };
                return new { ok = true, items = items.ToArray(), machine = machineName ?? "" };
            }
            catch (Exception ex)
            {
                return new { ok = false, items = Array.Empty<object>(), error = BridgeErrorText.Sanitize(ex.Message) };
            }
        }

        private static int TryGetInt(JsonElement el, string name) =>
            el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : 0;

        private static string TryStr(JsonElement el, params string[] names)
        {
            foreach (var n in names)
                if (el.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String)
                    return v.GetString() ?? "";
            return "";
        }

        private object RomLaunchDownloaderImpl(JsonElement args)
        {
            var name = Str(args, "name", "ndm");
            return DownloadZoneLaunchExe(args);
        }

    }
}
