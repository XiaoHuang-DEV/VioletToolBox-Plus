using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using OplusEdlTool.Services;
using SmartTool;
using VioletToolBox.Core;
using VioletToolBox.Core.Platform;
using WpfApp1.Ouga;

namespace VioletToolBox.Bridge
{
    /// <summary>
    /// Ouga standalone tools and device-side repair entries: FastbootD repair, ARB fuse
    /// check, automatic brick recovery orchestration, scattered Super merge, OFP/OPS
    /// extraction, segmented Super merge, and flash.bat generation.
    /// </summary>
    public partial class WebUIBridge
    {
        private CancellationTokenSource? _ougaToolCts;

        // ── OUGA-05: independent FastbootD bootloader repair entry ──

        private object OugaFixFastbootDImpl(JsonElement args)
        {
            // Device write: confirm word OUGA-FBD-FIX, re-checked here after the frontend gate.
            RequireConfirm(args, OugaConfirmWords.FixFastbootD);

            var dir = Str(args, "dir");
            var expectedProduct = Str(args, "expectedProduct").Trim();
            if (string.IsNullOrWhiteSpace(expectedProduct))
                throw new InvalidOperationException("修复 FastbootD 会写入引导分区，必须提供机型代号，已拒绝执行");
            var explicitImages = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (args.TryGetProperty("images", out var im) && im.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in im.EnumerateArray())
                {
                    var name = item.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                    var file = item.TryGetProperty("file", out var f) ? f.GetString() ?? "" : "";
                    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(file))
                        throw new InvalidOperationException("修复 FBD 镜像条目缺少 name 或 file");
                    explicitImages[name] = BridgePathPolicy.EnsureRegularFile(file, $"images.{name}");
                }
            }

            if (string.IsNullOrWhiteSpace(dir) && explicitImages.Count == 0)
                throw new InvalidOperationException("请提供同版本全量包目录，或直接选择关键分区镜像");

            string? packageRoot = null;
            if (!string.IsNullOrWhiteSpace(dir))
            {
                packageRoot = Path.GetFullPath(dir);
                if (!Directory.Exists(packageRoot))
                    throw new InvalidOperationException($"全量包目录不存在: {packageRoot}");
            }

            var resolution = FixFastbootDImageResolver.Resolve(packageRoot ?? string.Empty, explicitImages);
            var missingCore = resolution.Missing
                .Where(name => FixFastbootDImageResolver.CorePartitions.Contains(name, StringComparer.OrdinalIgnoreCase))
                .ToList();
            if (missingCore.Count > 0)
            {
                throw new InvalidOperationException(
                    $"修复 FastbootD 缺少核心分区镜像：{string.Join(", ", missingCore)}；" +
                    "请使用与设备同版本的全量包，不得跨版本混用");
            }

            var cts = RegisterLongTaskCts(ref _ougaToolCts, rejectIfActive: true);
            var ct = cts.Token;
            var operationId = NextLongOperationId();
            var tail = DoneEventContract.Tail(DoneEventContract.OperationOuga);

            _ = LongTaskCancelHelper.RunDetachedBodyAsync(async ct =>
            {
                var gateAcquired = false;
                try
                {
                    ct.ThrowIfCancellationRequested();
                    await DeviceOperationGate.WaitAsync(ct);
                    gateAcquired = true;
                    if (!File.Exists(FastbootExe)) throw new InvalidOperationException($"未找到 platform-tools\\{PlatformInfo.ToolFileName(ToolNames.Fastboot)}");

                    LogEvent("ouga", "info",
                        $"修复 FastbootD：平台判定 {resolution.Platform}，可用关键分区 {resolution.Resolved.Count} 个");
                    var missingOptional = resolution.Missing
                        .Where(name => !FixFastbootDImageResolver.CorePartitions.Contains(name, StringComparer.OrdinalIgnoreCase))
                        .ToList();
                    if (missingOptional.Count > 0)
                        LogEvent("ouga", "warn",
                            $"修复包缺少可选分区，按上游规则跳过: {string.Join(", ", missingOptional)}");

                    var (dcode, dout, _) = await RunProcessAsync(FastbootExe, "devices", timeoutSeconds: 20, cancellationToken: ct);
                    var serials = AdbInvocation.ParseFastbootSerials(dout);
                    if (serials.Count == 0) throw new InvalidOperationException("未检测到 Fastboot（bootloader）设备，请先让设备进入 bootloader");
                    var picked = AdbInvocation.Pick(_selectedFastbootSerial, serials);
                    if (picked is null) throw new InvalidOperationException("检测到多台 Fastboot 设备，请在设备列表中选择要操作的一台");
                    var serial = picked;
                    LogEvent("ouga", "success", $"已连接设备: {serial}");

                    // Fail-closed model binding: the repair writes boot-chain partitions, so
                    // the declared model code must match `fastboot getvar product` before any write.
                    var (pcode, pout, perr) = await RunProcessAsync(
                        FastbootExe, $"-s {serial} getvar product", timeoutSeconds: 20, cancellationToken: ct);
                    VerifyOugaProductBinding(
                        FixFastbootDImageResolver.CorePartitions, expectedProduct, pcode == 0, pout + "\n" + perr);
                    var (ulCode, ulOut, ulErr) = await RunProcessAsync(
                        FastbootExe, $"-s {serial} getvar unlocked", timeoutSeconds: 20, cancellationToken: ct);
                    VerifyFastbootUnlocked(ulCode == 0, (ulOut + "\n" + ulErr).Trim());
                    LogEvent("ouga", "info", $"机型核对通过: {expectedProduct}");

                    // Resolve every target against the live partition table before the first
                    // write. A slotless partition is written once; a slotted partition must
                    // expose both slots, otherwise the repair stops without touching the device.
                    var (gcode, gout, gerr) = await RunProcessAsync(
                        FastbootExe, $"-s {serial} getvar all", timeoutSeconds: 30, cancellationToken: ct);
                    var available = OugaPartitionResolver.ParsePartitionNames((gout + "\n" + gerr).Trim());
                    if (available.Count == 0)
                        throw new InvalidOperationException("无法读取设备分区表（getvar all 为空），已拒绝盲刷");

                    var flashTargets = new List<(string Target, FixFastbootDImage Image)>();
                    foreach (var image in resolution.Resolved)
                    {
                        var first = OugaPartitionResolver.Resolve(image.Partition, "a", available);
                        if (first.IsSlotless)
                        {
                            flashTargets.Add((first.TargetName, image));
                            continue;
                        }

                        var second = OugaPartitionResolver.Resolve(image.Partition, "b", available);
                        flashTargets.Add((first.TargetName, image));
                        flashTargets.Add((second.TargetName, image));
                    }

                    if (flashTargets.Count == 0)
                        throw new InvalidOperationException("没有可写入的修复目标分区，已拒绝执行");
                    LogEvent("ouga", "info",
                        $"写入目标（{flashTargets.Count} 个）: {string.Join(", ", flashTargets.Select(t => t.Target))}");

                    foreach (var (target, image) in flashTargets)
                    {
                        ct.ThrowIfCancellationRequested();
                        await EnsureFastbootTargetAsync(serial, ct);
                        var file = BridgePathPolicy.EnsureRegularFile(image.FilePath, image.Partition);
                        var imageSize = (ulong)new FileInfo(file).Length;
                        if (imageSize == 0)
                            throw new InvalidOperationException($"修复镜像为空文件，已拒绝刷写: {Path.GetFileName(file)}");
                        var partitionSizeText = await VfFastbootGetvarAsync(serial, $"partition-size:{target}");
                        if (!TryParseFastbootSize(partitionSizeText, out var partitionSize) || partitionSize == 0)
                            throw new InvalidOperationException($"无法读取分区 {target} 的容量，已拒绝写入");
                        if (imageSize > partitionSize)
                            throw new InvalidOperationException(
                                $"镜像大小 {imageSize} 字节超过分区 {target} 容量 {partitionSize} 字节，已拒绝写入");
                        LogEvent("ouga", "info", $"flash {target} <- {Path.GetFileName(file)}");
                        await RunFastbootCheckedAsync(serial, $"flash {target} \"{file}\"", $"刷写 {target}", ct: ct);
                    }

                    LogEvent("ouga", "info", "关键分区已写入设备，正在重启到 fastbootd");
                    await RunFastbootCheckedAsync(serial, "reboot fastboot", "重启到 fastbootd", optional: true, ct: ct);

                    PushEventSafe("ouga.done", new { ok = true, operationId, operation = tail.Operation, epoch = tail.Epoch, platform = resolution.Platform.ToString() });
                }
                catch (OperationCanceledException)
                {
                    LogEvent("ouga", "warn", "修复 FastbootD 已取消");
                    PushEventSafe("ouga.done", new { ok = false, error = "已取消", operationId, operation = tail.Operation, epoch = tail.Epoch });
                }
                catch (Exception ex)
                {
                    LogEvent("ouga", "error", "修复 FastbootD 失败:" + ex);
                    PushEventSafe("ouga.done", new { ok = false, error = BridgeErrorText.Sanitize(ex.Message), operationId, operation = tail.Operation, epoch = tail.Epoch });
                }
                finally
                {
                    if (gateAcquired) DeviceOperationGate.Release();
                    ReleaseLongTaskCts(ref _ougaToolCts, cts);
                }
            }, ct);
            return new { ok = true, operationId, platform = resolution.Platform.ToString(), resolved = resolution.Resolved.Select(r => r.Partition).ToArray() };
        }

        /// <summary>
        /// Re-reads `fastboot devices` before every write and stops when the bound serial
        /// disappeared or a second device appeared, so a cable/device swap cannot redirect
        /// the repair to another machine mid-run.
        /// </summary>
        private async Task EnsureFastbootTargetAsync(string serial, CancellationToken ct)
        {
            var (_, out_, _) = await RunProcessAsync(FastbootExe, "devices", timeoutSeconds: 20, cancellationToken: ct);
            var serials = AdbInvocation.ParseFastbootSerials(out_);
            if (serials.Count > 1)
                throw new InvalidOperationException("检测到多台 Fastboot 设备，已停止写入");
            if (!serials.Contains(serial, StringComparer.OrdinalIgnoreCase))
                throw new InvalidOperationException("目标设备已断开或串号已变化，已停止写入");
        }

        // ── OUGA-06: read-only ARB fuse detection (device read-back / local image parse) ──

        private async Task<object> OugaArbCheckImpl(JsonElement args)
        {
            var mode = Str(args, "mode", "device");
            int deviceArb = ArbRiskConclusion.Unknown;
            int firmwareArb = ArbRiskConclusion.Unknown;
            string? deviceNote = null;

            if (mode.Equals("device", StringComparison.OrdinalIgnoreCase))
            {
                deviceArb = await ReadDeviceArbIndexAsync(args, ct: CancellationToken.None);
                deviceNote = deviceArb == ArbRiskConclusion.Unknown ? "设备 ARB 未读取到" : $"设备 ARB={deviceArb}";
            }

            var imagePath = Str(args, "image");
            if (!string.IsNullOrWhiteSpace(imagePath))
            {
                imagePath = BridgePathPolicy.EnsureRegularFile(imagePath, "image");
                var parsed = XblConfigArbParser.ParseFile(imagePath);
                firmwareArb = parsed.ArbIndex;
            }

            var conclusion = ArbRiskEvaluator.Evaluate(deviceArb, firmwareArb);
            var lines = new[]
            {
                deviceArb == ArbRiskConclusion.Unknown ? "当前设备 ARB：未知（未读取到）" : $"当前设备 ARB：{deviceArb}",
                firmwareArb == ArbRiskConclusion.Unknown ? "固件 ARB：未知（未解析到）" : $"固件 ARB：{firmwareArb}",
                conclusion.Risk ? $"是否熔断风险：是 — {conclusion.Reason}" : $"是否熔断风险：否 — {conclusion.Reason}"
            };

            return new
            {
                ok = true,
                deviceArb,
                firmwareArb,
                risk = conclusion.Risk,
                reason = conclusion.Reason,
                lines,
                deviceNote
            };
        }

        /// <summary>
        /// Reads xbl_config through adb root/dd into a temp file and parses the ARB index.
        /// Read-only on the device; the pulled temp file is removed afterwards.
        /// </summary>
        private async Task<int> ReadDeviceArbIndexAsync(JsonElement args, CancellationToken ct)
        {
            if (!File.Exists(_adbExe)) throw new InvalidOperationException($"未找到 platform-tools\\{PlatformInfo.ToolFileName(ToolNames.Adb)}");

            var rootCheck = await RunProcessAsync(_adbExe, "shell \"su -c 'echo root_check'\"", timeoutSeconds: 15, cancellationToken: ct);
            if (!rootCheck.Out.Contains("root_check"))
                throw new InvalidOperationException("ROOT 权限未授予（请在手机上确认 su 授权请求），无法回读 xbl_config");

            var candidates = new[] { "xbl_config", "xbl_config_a", "xbl_config_b", "xbl_a", "xbl_b" };
            var tempRemote = "/data/local/tmp/violet_arb_xbl_config.bin";
            string? pulled = null;
            try
            {
                foreach (var node in candidates)
                {
                    ct.ThrowIfCancellationRequested();
                    var dd = await RunProcessAsync(
                        _adbExe,
                        $"shell \"su -c 'dd if=/dev/block/by-name/{node} of={tempRemote} bs=4096 2>/dev/null && echo dd_ok'\"",
                        timeoutSeconds: 30, cancellationToken: ct);
                    if (!dd.Out.Contains("dd_ok")) continue;

                    pulled = Path.Combine(Path.GetTempPath(), $"violet_arb_{Guid.NewGuid():N}.bin");
                    var pull = await RunProcessAsync(_adbExe, $"pull \"{tempRemote}\" \"{pulled}\"", timeoutSeconds: 30, cancellationToken: ct);
                    if (pull.Code != 0 || !File.Exists(pulled)) continue;

                    try
                    {
                        var parsed = XblConfigArbParser.ParseFile(pulled);
                        return parsed.ArbIndex;
                    }
                    catch (InvalidDataException)
                    {
                        // Wrong node for this platform; try the next candidate.
                    }
                }
                return ArbRiskConclusion.Unknown;
            }
            finally
            {
                try { await RunProcessAsync(_adbExe, $"shell \"su -c 'rm -f {tempRemote}'\"", timeoutSeconds: 10, cancellationToken: ct); } catch { }
                if (pulled != null) { try { File.Delete(pulled); } catch { } }
            }
        }

        // ── OUGA-12: automatic brick recovery orchestration (catalog -> version -> link -> download -> extract -> flash) ──

        private object OugaAutoBrickImpl(JsonElement args)
        {
            // Device write: confirm word OUGA-BRICK, re-checked after the frontend gate.
            RequireConfirm(args, OugaConfirmWords.AutoBrick);

            var brand = Str(args, "brand");
            var series = Str(args, "series");
            var device = Str(args, "device");
            if (string.IsNullOrWhiteSpace(brand) || string.IsNullOrWhiteSpace(series) || string.IsNullOrWhiteSpace(device))
                throw new InvalidOperationException("自动恢复需要 brand / series / device 机型参数");

            var cts = RegisterLongTaskCts(ref _ougaToolCts, rejectIfActive: true);
            var ct = cts.Token;
            var operationId = NextLongOperationId();
            var tail = DoneEventContract.Tail(DoneEventContract.OperationOuga);

            _ = LongTaskCancelHelper.RunDetachedBodyAsync(async ct =>
            {
                var gateAcquired = false;
                string? workDir = null;
                try
                {
                    await DeviceOperationGate.WaitAsync(ct);
                    gateAcquired = true;

                    // 1) Cloud after-sales version list; semver + track preference pick (reuses OUGA-20 selector).
                    LogEvent("ouga", "info", $"[{brand}/{series}/{device}] 查询云端售后包版本");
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
                    var latestVersion = RomVersionSelector.SelectLatest(versions);
                    LogEvent("ouga", "success", $"选定售后包版本: {latestVersion}");

                    // 2) Download link (existing rom-api endpoint; no new external service).
                    var req = new { packageType = "afterSales", brand, series, device, version = latestVersion };
                    using var content = new StringContent(JsonSerializer.Serialize(req), Encoding.UTF8, "application/json");
                    using var resp = await BridgeHttp.PostAsync(RomApiBase + "/download-link", content, CancellationToken.None);
                    var body = await ReadBoundedStringAsync(resp);
                    if (!resp.IsSuccessStatusCode)
                        throw new InvalidOperationException($"下载链接请求失败 HTTP {(int)resp.StatusCode}: {TruncateBridge(body, 200)}");
                    using var d = JsonDocument.Parse(body);
                    var links = new List<string>();
                    var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    if (d.RootElement.TryGetProperty("links", out var la) && la.ValueKind == JsonValueKind.Array)
                        foreach (var l in la.EnumerateArray()) links.Add(l.GetString() ?? "");
                    if (d.RootElement.TryGetProperty("requestHeaders", out var ha) && ha.ValueKind == JsonValueKind.Object)
                        foreach (var p in ha.EnumerateObject()) headers[p.Name] = p.Value.GetString() ?? "";
                    if (links.Count == 0) throw new InvalidOperationException("云端未返回售后包下载链接");
                    var url = links[0];

                    // 3) Download through the platform engine into a staged work directory.
                    workDir = Path.Combine(WorkspaceRoot, "OugaAutoBrick", $"{device}_{DateTimeOffset.Now:yyyyMMdd_HHmmss}");
                    Directory.CreateDirectory(workDir);
                    var packagePath = Path.Combine(workDir, Path.GetFileName(new Uri(url).LocalPath) ?? "aftersales.pkg");
                    LogEvent("ouga", "info", $"开始下载售后包: {Path.GetFileName(packagePath)}");
                    bool downloadSucceeded;
                    string downloadError;
                    if (PlatformInfo.IsWindows)
                    {
                        var download = await Aria2DownloadService.DownloadAsync(
                            url, packagePath, 16,
                            progress => PushEventSafe("progress", new { percent = progress.Percentage, operationId }),
                            ct, headers: headers.Values);
                        downloadSucceeded = download.Succeeded;
                        downloadError = download.ErrorMessage;
                    }
                    else
                    {
                        var download = await BuiltinDownloadService.DownloadAsync(
                            url, packagePath, 16,
                            progress => PushEventSafe("progress", new { percent = progress.Percentage, operationId }),
                            ct, headers: headers.Values);
                        downloadSucceeded = download.Succeeded;
                        downloadError = download.ErrorMessage;
                    }
                    if (!downloadSucceeded)
                        throw new InvalidOperationException($"售后包下载失败: {downloadError}");
                    LogEvent("ouga", "success", $"售后包下载完成: {packagePath}");

                    // 4) Extract (reuses OFP/OPS decryptors; plain archives fall through to the catalog).
                    var extractDir = Path.Combine(workDir, "extracted");
                    Directory.CreateDirectory(extractDir);
                    var ext = Path.GetExtension(packagePath).ToLowerInvariant();
                    if (ext == ".ofp")
                    {
                        var result = await Task.Run(() => new OfpDecryptor(
                            m => LogEvent("ouga", "info", m),
                            p => PushEventSafe("progress", new { percent = p, operationId })).DecryptDetailed(packagePath, extractDir), ct);
                        LogEvent("ouga", "success", $"OFP 解包完成: {result.OutputDir}（{result.Files.Count} 个产物，档位 {result.KeyTier}）");
                        extractDir = result.OutputDir;
                    }
                    else if (ext == ".ops")
                    {
                        var result = await Task.Run(() => new OpsDecryptor(
                            m => LogEvent("ouga", "info", m),
                            p => PushEventSafe("progress", new { percent = p, operationId })).DecryptDetailed(packagePath, extractDir), ct);
                        LogEvent("ouga", "success", $"OPS 解包完成: {result.OutputDir}（{result.Files.Count} 个产物，{result.MboxVersion}）");
                        extractDir = result.OutputDir;
                    }

                    // 5) Resolve partition images from the hierarchy, then hand off to the existing FBD flash body.
                    var files = Directory.EnumerateFiles(extractDir, "*.*", SearchOption.AllDirectories);
                    var catalog = AfterSalesImageCatalog.Collect(extractDir, files);
                    if (catalog.Count == 0)
                        throw new InvalidOperationException("解包目录中未找到可刷分区镜像");

                    var partitions = catalog.Select(e => new Dictionary<string, object>
                    {
                        ["name"] = e.Partition,
                        ["file"] = e.FilePath
                    }).ToList();

                    LogEvent("ouga", "info", $"解包完成，共 {catalog.Count} 个分区，进入 FastbootD 刷写流程");
                    var flashArgs = BuildFlashArgs(brand, series, device, latestVersion, extractDir, partitions, fbdMode: true, autoReboot: true);
                    // Hand the flash our own operation id: the page is already waiting on it,
                    // and only the flash body knows the real outcome. Reporting a done event
                    // here would announce success before a single partition was written.
                    OugaFlashStartImpl(flashArgs, operationId);
                }
                catch (OperationCanceledException)
                {
                    LogEvent("ouga", "warn", "自动恢复已取消");
                    PushEventSafe("ouga.done", new { ok = false, error = "已取消", operationId, operation = tail.Operation, epoch = tail.Epoch });
                }
                catch (Exception ex)
                {
                    LogEvent("ouga", "error", "自动恢复失败：" + ex);
                    PushEventSafe("ouga.done", new { ok = false, error = BridgeErrorText.Sanitize(ex.Message), operationId, operation = tail.Operation, epoch = tail.Epoch });
                }
                finally
                {
                    if (gateAcquired) DeviceOperationGate.Release();
                    ReleaseLongTaskCts(ref _ougaToolCts, cts);
                }
            }, ct);
            return new { ok = true, operationId };
        }

        private static JsonElement BuildFlashArgs(
            string brand, string series, string device, string version,
            string dir, IReadOnlyList<Dictionary<string, object>> partitions,
            bool fbdMode, bool autoReboot)
        {
            var payload = new Dictionary<string, object>
            {
                ["mode"] = "PureFastbootd",
                ["dir"] = dir,
                ["fbdMode"] = fbdMode,
                ["autoReboot"] = autoReboot,
                ["expectedProduct"] = device,
                ["confirm"] = OugaConfirmWords.Flash,
                ["aftersalesMode"] = "brick",
                ["partitions"] = partitions
            };
            return JsonSerializer.SerializeToElement(payload, BridgeJson);
        }

        // ── OUGA-15/21: standalone scattered Super pack (wires existing SuperMergeService; TEMP/TMP/TMPDIR already redirected) ──

        private async Task<object> ToolsSuperMergeImpl(JsonElement args)
        {
            var imagesDir = Str(args, "imagesDir");
            if (string.IsNullOrWhiteSpace(imagesDir) || !Directory.Exists(imagesDir))
                throw new InvalidOperationException("散包目录不存在");
            imagesDir = Path.GetFullPath(imagesDir);

            var superDef = Str(args, "superDef");
            if (string.IsNullOrWhiteSpace(superDef))
                superDef = AfterSalesSuperMarker.FindSuperDef(imagesDir)
                    ?? throw new InvalidOperationException("未找到 super_def*.json，请显式传入 superDef 路径");
            superDef = BridgePathPolicy.EnsureRegularFile(superDef, "superDef");

            var outputDir = Str(args, "outputDir", imagesDir);
            outputDir = SafePath.ValidateUserOutputDirectory(outputDir, "outputDir");
            Directory.CreateDirectory(outputDir);

            var svc = new SuperMergeService(
                msg => LogEvent("tools", "info", msg),
                p => PushEventSafe("progress", new { percent = p }));
            var config = svc.ParseSuperDefJson(superDef)
                ?? throw new InvalidOperationException("super_def.json 解析失败");

            var merged = await Task.Run(
                () => svc.MergeSuperAsync(imagesDir, config, Path.GetDirectoryName(superDef)),
                CancellationToken.None);
            if (!merged)
                throw new InvalidOperationException("Super 合并失败，已拒绝返回产物");

            var sourceOutput = Path.Combine(imagesDir, "super.img");
            if (!File.Exists(sourceOutput) || new FileInfo(sourceOutput).Length == 0)
                throw new InvalidOperationException("合并流程未产出 super.img，已拒绝返回结果");

            // The merger always writes into the images dir; a caller-supplied outputDir
            // different from imagesDir is honored by copying the verified artifact there
            // instead of being discarded after validation.
            var output = sourceOutput;
            if (!string.Equals(Path.GetFullPath(outputDir), Path.GetFullPath(imagesDir), StringComparison.OrdinalIgnoreCase))
            {
                output = Path.Combine(outputDir, "super.img");
                File.Copy(sourceOutput, output, true);
                if (!File.Exists(output) || new FileInfo(output).Length == 0 ||
                    new FileInfo(output).Length != new FileInfo(sourceOutput).Length)
                    throw new InvalidOperationException("super.img 复制到输出目录失败或大小不一致，合并失败");
            }

            return new
            {
                ok = true,
                output,
                size = new FileInfo(output).Length,
                partitions = config.Partitions.Count
            };
        }

        // ── OUGA-16/23: standalone OFP extractor (progress + manifest; unknown tier rejected) ──

        private async Task<object> ToolsOfpExtractImpl(JsonElement args)
        {
            var file = Str(args, "file");
            file = BridgePathPolicy.EnsureRegularFile(file, "file");
            var outputDir = Str(args, "outputDir");
            if (!string.IsNullOrWhiteSpace(outputDir))
                outputDir = SafePath.ValidateUserOutputDirectory(outputDir, "outputDir");

            var result = await Task.Run(() => new OfpDecryptor(
                m => LogEvent("tools", "info", m),
                p => PushEventSafe("progress", new { percent = p })).DecryptDetailed(file, outputDir), CancellationToken.None);

            return new
            {
                ok = true,
                outputDir = result.OutputDir,
                keyTier = result.KeyTier,
                files = result.Files.ToArray(),
                count = result.Files.Count
            };
        }

        // ── OUGA-17/24: standalone OPS extractor (progress + manifest + MBox version) ──

        private async Task<object> ToolsOpsExtractImpl(JsonElement args)
        {
            var file = Str(args, "file");
            file = BridgePathPolicy.EnsureRegularFile(file, "file");
            var outputDir = Str(args, "outputDir");
            if (!string.IsNullOrWhiteSpace(outputDir))
                outputDir = SafePath.ValidateUserOutputDirectory(outputDir, "outputDir");

            var result = await Task.Run(() => new OpsDecryptor(
                m => LogEvent("tools", "info", m),
                p => PushEventSafe("progress", new { percent = p })).DecryptDetailed(file, outputDir), CancellationToken.None);

            return new
            {
                ok = true,
                outputDir = result.OutputDir,
                mbox = result.MboxVersion,
                files = result.Files.ToArray(),
                count = result.Files.Count
            };
        }

        // ── OUGA-18: OFP segmented Super merge standalone (OUGA-25 failure cleanup handled inside the merger) ──

        private async Task<object> ToolsOfpSuperMergeImpl(JsonElement args)
        {
            var directory = Str(args, "directory");
            var output = Str(args, "output");
            if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
                throw new InvalidOperationException("分段目录不存在");
            directory = Path.GetFullPath(directory);

            List<string> segments;
            if (args.TryGetProperty("segments", out var sg) && sg.ValueKind == JsonValueKind.Array)
            {
                var picked = sg.EnumerateArray().Select(s => s.GetString() ?? "")
                    .Where(p => !string.IsNullOrWhiteSpace(p))
                    .Select(p => BridgePathPolicy.EnsureRegularFile(p, "segments"))
                    .ToList();
                segments = picked;
            }
            else
            {
                segments = OfpSegmentedSuperMerger.FindSegments(directory).ToList();
            }

            var progress = new Progress<OfpSuperMergeProgress>(t =>
                PushEventSafe("progress", new { percent = t.Percent, message = t.Message }));
            var result = await OfpSegmentedSuperMerger.MergeAsync(segments, output, progress, CancellationToken.None);

            return new
            {
                ok = true,
                output = result.OutputPath,
                segmentCount = result.SegmentCount,
                size = result.OutputLength,
                sourceIsSparse = result.SourceIsSparse,
                ntfsSparse = result.OutputUsesNtfsSparse
            };
        }

        // ── OUGA-19: flash.bat generator (pure local file; no device write) ──

        private static object ToolsFlashScriptImpl(JsonElement args)
        {
            var outputDir = Str(args, "outputDir");
            outputDir = SafePath.ValidateUserOutputDirectory(outputDir, "outputDir");
            var setActiveSlot = Str(args, "setActiveSlot");

            var entries = new List<FlashScriptEntry>();
            if (args.TryGetProperty("partitions", out var pa) && pa.ValueKind == JsonValueKind.Array)
            {
                foreach (var p in pa.EnumerateArray())
                {
                    var name = p.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                    var file = p.TryGetProperty("file", out var f) ? f.GetString() ?? "" : "";
                    var slot = p.TryGetProperty("slot", out var s) ? s.GetString() ?? "" : "";
                    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(file))
                        throw new InvalidOperationException("分区条目缺少 name 或 file");
                    BridgePathPolicy.EnsureRegularFile(file, $"partitions.{name}");
                    entries.Add(new FlashScriptEntry(name, file, slot));
                }
            }
            if (entries.Count == 0) throw new InvalidOperationException("分区列表为空，未生成脚本");

            var content = FlashScriptGenerator.Generate(entries, string.IsNullOrWhiteSpace(setActiveSlot) ? null : setActiveSlot);
            var scriptPath = FlashScriptGenerator.Write(outputDir, "flash.bat", content);

            return new { ok = true, scriptPath, partitions = entries.Count };
        }
    }
}
