using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Payload_Dumper_C_.Core;
using VioletToolBox.Core;
using WpfApp1.Rom;

namespace VioletToolBox.Bridge
{
    /// <summary>
    /// ROM zone long-task entries: remote full-package partition extraction (ROM-12),
    /// the Lenovo preset MTM table (ROM-17) and the extract cancel slot. Network
    /// reads reuse <see cref="PayloadProcessing.OpenSourceAsync"/> (http/https scheme
    /// gate, bounded range reads); writes are confined by <see cref="SafePath"/>.
    /// </summary>
    public partial class WebUIBridge
    {
        private CancellationTokenSource? _romExtractCts;

        private static readonly HashSet<string> RomExtractPartitions =
            new(StringComparer.OrdinalIgnoreCase)
            {
                "boot", "init_boot", "dtbo", "recovery", "vendor_boot"
            };

        /// <summary>Read-only Lenovo preset model -> MTM table (ROM-17, upstream :59-66).</summary>
        private static object RomLenovoPresetsImpl()
        {
            var presets = LenovoPackageMatcher.PresetMtmMap
                .Select(kv => new { label = kv.Key, mtm = kv.Value })
                .ToArray();
            return new { ok = true, presets };
        }

        /// <summary>
        /// Resolves the catalog selection to a remote package URL and extracts one
        /// partition image (boot/init_boot/dtbo/recovery/vendor_boot) into the
        /// user-chosen directory, mirroring upstream RomDownloadStartButton_Click
        /// (:4338-4571): remote ZIP listing first, payload.bin manifest fallback.
        /// </summary>
        private async Task<object> RomExtractPartitionImpl(JsonElement args)
        {
            var packageType = Str(args, "packageType", "full");
            var brand = Str(args, "brand");
            var series = Str(args, "series");
            var device = Str(args, "device");
            var version = Str(args, "version");
            var partition = Str(args, "partition").Trim();
            var saveDir = Str(args, "saveDir");

            if (string.IsNullOrWhiteSpace(brand) || string.IsNullOrWhiteSpace(series) ||
                string.IsNullOrWhiteSpace(device) || string.IsNullOrWhiteSpace(version))
                throw new InvalidOperationException("请先完整选择 品牌 / 系列 / 机型 / 版本");
            if (!RomExtractPartitions.Contains(partition))
                throw new InvalidOperationException(
                    $"分区仅支持 {string.Join(" / ", RomExtractPartitions)}，收到: {partition}");
            if (string.IsNullOrWhiteSpace(saveDir))
                throw new InvalidOperationException("缺少保存目录");

            saveDir = SafePath.ValidateUserOutputDirectory(saveDir, "saveDir");
            Directory.CreateDirectory(saveDir);

            var cts = RegisterLongTaskCts(ref _romExtractCts, rejectIfActive: true);
            var ct = cts.Token;
            var operationId = NextLongOperationId();
            var tail = DoneEventContract.Tail(DoneEventContract.OperationRom);

            _ = LongTaskCancelHelper.RunDetachedBodyAsync(async token =>
            {
                string? extractedImage = null;
                try
                {
                    token.ThrowIfCancellationRequested();
                    LogEvent("romExtract", "info", $"正在请求下载链接：{brand} · {series} · {device} · {version}");

                    var (links, headers, _, _) = await FetchRomLinkCandidatesAsync(
                        packageType, brand, series, device, version, token);

                    var preferred = RomLinkClassifier.PreferMeizuDirectLink(links);
                    var url = !string.IsNullOrWhiteSpace(preferred) ? preferred : links.FirstOrDefault();
                    if (string.IsNullOrWhiteSpace(url))
                        throw new InvalidOperationException("当前版本没有可用下载链接");

                    url = await ResolveRomDownloadLinkBridgeAsync(url, headers);
                    if (string.IsNullOrWhiteSpace(url))
                        throw new InvalidOperationException("下载链接未通过来源校验，已停止提取");
                    LogEvent("romExtract", "info", $"开始提取分区 {partition}");

                    await using IRandomAccessReader source =
                        await PayloadProcessing.OpenSourceAsync(url, token, headers);

                    // Remote ZIP: list entries first; a plain partition-image ZIP is
                    // extracted directly, a payload.bin ZIP falls through to the payload flow.
                    if (source is HttpRangeReader)
                    {
                        try
                        {
                            var entries = await ZipStoredEntryLocator.ListEntriesAsync(source, token);
                            var hasPayload = entries.Any(e =>
                                !string.IsNullOrEmpty(e.Name) &&
                                e.Name.EndsWith("payload.bin", StringComparison.OrdinalIgnoreCase));

                            if (!hasPayload)
                            {
                                var imgName = partition.EndsWith(".img", StringComparison.OrdinalIgnoreCase)
                                    ? partition : partition + ".img";
                                var match = entries.FirstOrDefault(e =>
                                    string.Equals(Path.GetFileName(e.Name), imgName, StringComparison.OrdinalIgnoreCase) ||
                                    e.Name.EndsWith("/" + imgName, StringComparison.OrdinalIgnoreCase) ||
                                    e.Name.EndsWith("\\" + imgName, StringComparison.OrdinalIgnoreCase));

                                if (match.Name.Length > 0)
                                {
                                    extractedImage = SafePath.CombineUnderRoot(saveDir, $"{partition}.img");
                                    var zipProgress = new Progress<long>(doneBytes =>
                                    {
                                        var total = Math.Max(1L, match.UncompressedSize);
                                        var percent = Math.Min(100d, doneBytes * 100d / total);
                                        PushEventSafe("romExtract.progress", new
                                        {
                                            percent,
                                            operationId
                                        });
                                    });
                                    using var outFs = new FileStream(extractedImage, FileMode.Create,
                                        FileAccess.Write, FileShare.Read, 1 << 20, FileOptions.SequentialScan);
                                    await ZipStoredEntryLocator.ExtractEntryAsync(source, match, outFs, token, zipProgress);
                                    PushEventSafe("romExtract.progress", new { percent = 100.0, operationId });
                                }
                            }
                        }
                        catch (OperationCanceledException)
                        {
                            throw;
                        }
                        catch
                        {
                            // Not a listable ZIP or the generic match failed: continue to payload flow.
                        }
                    }

                    if (extractedImage == null)
                    {
                        var (payloadReader, _) = await PayloadProcessing.OpenPayloadReaderAsync(
                            source, token,
                            log: m => LogEvent("romExtract", "info", m),
                            extractProgress: null,
                            eagerExtract: false);
                        await using (payloadReader)
                        {
                            var ctx = await PayloadProcessing.ReadManifestAsync(payloadReader, token);
                            if (ctx.Reader is ZipPayloadLazyReader lazy && !lazy.IsExtracted)
                            {
                                await lazy.EnsureExtractedAsync(null, token);
                            }

                            var progress = new Progress<(long done, long total)>(t =>
                            {
                                var percent = t.total > 0
                                    ? Math.Min(100d, t.done * 100d / t.total)
                                    : 0d;
                                PushEventSafe("romExtract.progress", new { percent, operationId });
                            });
                            await PayloadProcessing.ExtractPartitionsAsync(
                                ctx,
                                new HashSet<string>(StringComparer.OrdinalIgnoreCase) { partition },
                                saveDir,
                                4,
                                m => LogEvent("romExtract", "info", m),
                                progress,
                                token);
                            extractedImage = SafePath.CombineUnderRoot(saveDir, $"{partition}.img");
                        }
                    }

                    if (string.IsNullOrEmpty(extractedImage) ||
                        !File.Exists(extractedImage) ||
                        new FileInfo(extractedImage).Length == 0)
                        throw new InvalidOperationException($"分区镜像未产出或为空: {partition}");

                    LogEvent("romExtract", "success", $"下载完成：{extractedImage}");
                    PushEventSafe("romExtract.done", new
                    {
                        ok = true,
                        outDir = saveDir,
                        imagePath = extractedImage,
                        operationId,
                        operation = tail.Operation,
                        epoch = tail.Epoch
                    });
                }
                catch (OperationCanceledException)
                {
                    LogEvent("romExtract", "warn", "分区提取已取消");
                    PushEventSafe("romExtract.done", new
                    {
                        ok = false,
                        error = "已取消",
                        operationId,
                        operation = tail.Operation,
                        epoch = tail.Epoch
                    });
                }
                catch (Exception ex)
                {
                    LogEvent("romExtract", "error", "提取异常:" + ex.Message);
                    PushEventSafe("romExtract.done", new
                    {
                        ok = false,
                        error = BridgeErrorText.Sanitize(ex.Message),
                        operationId,
                        operation = tail.Operation,
                        epoch = tail.Epoch
                    });
                }
                finally
                {
                    ReleaseLongTaskCts(ref _romExtractCts, cts);
                }
            }, ct);

            return new { ok = true, operationId };
        }

        private object RomExtractCancelImpl()
        {
            LongTaskCancelHelper.Cancel(_romExtractCts);
            return new { ok = true };
        }
    }
}
