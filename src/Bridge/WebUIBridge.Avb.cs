using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using VioletToolBox.Core;
using WpfApp1.Avb;

namespace VioletToolBox.Bridge
{
    /// <summary>
    /// AVB bridge: read-only vbmeta analysis (also exposed as the MCP
    /// <c>avb_analyze</c> tool) and the destructive offline re-sign entry. The
    /// re-sign path is intentionally NOT registered in MCP: it requires the
    /// AVB-SIGN confirm word, the AVB local-rewrite allow-list gate, key
    /// validation, a pre-write backup of the source bytes, and a post-write
    /// read-back verification. It rewrites local image copies only; it never
    /// flashes a partition to the device.
    /// </summary>
    public partial class WebUIBridge
    {
        private CancellationTokenSource? _avbCts;

        private static readonly string[] AvbGatePartitions = { "vbmeta", "vbmeta_system", "boot", "init_boot" };

        // ── avb.analyze: read-only vbmeta public-key analysis (PATCH-10) ──────
        private object AvbAnalyzeImpl(JsonElement args)
        {
            var input = BridgePathPolicy.EnsureRegularFile(
                Str(args, "input", Str(args, "file", Str(args, "vbmetaPath"))), "input");

            var profile = NativeAvbRebuilder.AnalyzePublicKeys(input);
            var info = NativeAvbRebuilder.TryParseImage(input);

            LogEvent("avb", "info", $"AVB 分析：{Path.GetFileName(input)}，算法 {info?.AlgorithmName ??"未知"}，主密钥 {profile.MainKey.KeyBits} 位");
            LogEvent("avb", "info", $"主公钥 SHA-256：{profile.MainKey.Sha256}");
            foreach (var chain in profile.ChainKeys)
            {
                LogEvent("avb", "info", $"链式分区 {chain.Key} 公钥 {chain.Value.KeyBits} 位：{chain.Value.Sha256}");
            }
            LogEvent("avb", profile.SchemeHint == "unknown" ? "warn" : "info", $"方案判定：{profile.SchemeMessage}");

            return new
            {
                ok = true,
                path = input,
                algorithm = info?.AlgorithmName,
                rollbackIndex = info?.RollbackIndex,
                flags = info?.Flags,
                mainKey = new { keyBits = profile.MainKey.KeyBits, sha256 = profile.MainKey.Sha256 },
                chainKeys = profile.ChainKeys.ToDictionary(
                    kv => kv.Key,
                    kv => new { keyBits = kv.Value.KeyBits, sha256 = kv.Value.Sha256 }),
                schemeHint = profile.SchemeHint,
                schemeMessage = profile.SchemeMessage,
            };
        }

        // ── avb.sign: destructive offline re-sign (AVB-SIGN; not in MCP) ─────
        private object AvbSignImpl(JsonElement args)
        {
            RequireConfirm(args, "AVB-SIGN");

            var mode = Str(args, "mode", "nonChained").Trim().ToLowerInvariant();
            if (mode is not ("nonchained" or "chained" or "aosp"))
                throw new InvalidOperationException("mode 仅支持 nonChained / chained / aosp");
            mode = mode == "nonchained" ? "nonChained" : mode;

            var images = ParseAvbImageMap(args);
            if (images.Count == 0)
                throw new InvalidOperationException("请至少选择一个待重签镜像（boot / init_boot / vbmeta / vbmeta_system）");

            foreach (var (partition, path) in images)
            {
                GuardAvbLocalRewrite(partition);
                images[partition] = BridgePathPolicy.EnsureRegularFile(path, $"images.{partition}");
            }

            var vbmetaPath = images.TryGetValue("vbmeta", out var vbmeta) ? vbmeta : null;
            if (mode == "nonChained" && string.IsNullOrWhiteSpace(vbmetaPath))
                throw new InvalidOperationException("非链式模式必须提供 vbmeta.img");
            if (mode == "aosp" && string.IsNullOrWhiteSpace(vbmetaPath))
                throw new InvalidOperationException("AOSP 链式模式必须提供主 vbmeta.img");

            var useOriginalSalt = Bool(args, "useOriginalSalt");
            var keySelection = Int(args, "keySelection");
            if (keySelection is not (0 or 1 or 2))
                throw new InvalidOperationException("keySelection 仅支持 0（按算法自动）/ 1（RSA4096）/ 2（RSA2048）");

            // Optional caller-supplied signing key (.pem/.pk8). When provided the
            // bundled testkey resolution is skipped; the release package ships no
            // private key, so without either the sign call fails fast below.
            var keyFile = Str(args, "keyFile");
            string? pemRoot = null;
            if (string.IsNullOrWhiteSpace(keyFile))
            {
                pemRoot = AvbKeyStore.ResolvePemRoot(AppContext.BaseDirectory);
                PrevalidateAvbKeys(pemRoot, mode, keySelection, images);
            }
            else
            {
                keyFile = BridgePathPolicy.EnsureRegularFile(keyFile, "keyFile");
                using var _ = AvbKeyStore.LoadPrivateKey(keyFile, 0);
            }

            var outputDir = Str(args, "outputDir", Str(args, "destDir"));
            if (string.IsNullOrWhiteSpace(outputDir))
            {
                var fallbackDir = Path.GetDirectoryName(images.Values.First()) ?? WorkspaceRoot;
                outputDir = Path.Combine(fallbackDir, $"VioletAVB_{DateTime.UtcNow:yyyyMMdd_HHmmss}");
            }
            else
            {
                outputDir = SafePath.ValidateUserOutputDirectory(outputDir, "outputDir");
                outputDir = Path.Combine(outputDir, $"VioletAVB_{DateTime.UtcNow:yyyyMMdd_HHmmss}");
            }

            var cts = RegisterLongTaskCts(ref _avbCts);
            var ct = cts.Token;
            var operationId = NextLongOperationId();
            var tail = DoneEventContract.Tail(DoneEventContract.OperationAvb);

            _ = LongTaskCancelHelper.RunDetachedBodyAsync(async token =>
            {
                var gateAcquired = false;
                try
                {
                    await DeviceOperationGate.WaitAsync(token);
                    gateAcquired = true;
                    token.ThrowIfCancellationRequested();

                    Directory.CreateDirectory(outputDir);
                    var backupDir = Path.Combine(outputDir, "backup");
                    Directory.CreateDirectory(backupDir);

                    // Pre-write backup: preserve the original source bytes before the
                    // engine touches any working copy; originals themselves are never
                    // modified.
                    var working = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    var manifest = new List<string>();
                    foreach (var (partition, source) in images)
                    {
                        var backupPath = Path.Combine(backupDir, $"{partition}.img");
                        File.Copy(source, backupPath, overwrite: true);
                        var workingPath = Path.Combine(outputDir, $"{partition}.img");
                        File.Copy(source, workingPath, overwrite: true);
                        working[partition] = workingPath;
                        manifest.Add($"{partition}\t{source}\t{Sha256OfFile(source)}");
                        LogEvent("avb", "info", $"备份 {partition} 原镜像：{backupPath}");
                    }
                    File.WriteAllLines(Path.Combine(outputDir, "MANIFEST.sha256"), manifest);

                    var vbmetaWorking = working.TryGetValue("vbmeta", out var v) ? v : null;
                    var rebuilder = new NativeAvbRebuilder(AvbLog);

                    switch (mode)
                    {
                        case "chained":
                            rebuilder.Rebuild(working, null, pemRoot, useOriginalSalt, true, keySelection, keyFile);
                            break;
                        case "aosp":
                            var requested = working.Keys
                                .Where(p => p is "boot" or "vbmeta_system")
                                .ToList();
                            rebuilder.RebuildAospChain(working, vbmetaWorking!, pemRoot, requested, keyFile);
                            break;
                        default:
                            rebuilder.Rebuild(working, vbmetaWorking!, pemRoot, useOriginalSalt, false, keySelection, keyFile);
                            break;
                    }

                    // Post-write read-back verification on every produced copy.
                    var artifacts = new List<object>();
                    var failed = new List<string>();
                    foreach (var (partition, produced) in working)
                    {
                        var check = AvbArtifactVerifier.Verify(produced);
                        if (!check.Ok)
                        {
                            failed.Add($"{partition}: {check.Message}");
                            LogEvent("avb", "error", $"{partition} 回读校验失败：{check.Message}");
                            continue;
                        }

                        artifacts.Add(new
                        {
                            partition,
                            path = produced,
                            sha256 = Sha256OfFile(produced),
                            readback = check.Message,
                        });
                        LogEvent("avb", "success", $"{partition} 回读通过：{check.Message}");
                    }

                    if (failed.Count > 0)
                    {
                        throw new InvalidOperationException("回读校验未通过：" + string.Join("；", failed));
                    }

                    LogEvent("avb", "success", $"AVB 重签完成，产物目录：{outputDir}");
                    PushEventSafe("avb.done", new
                    {
                        ok = true,
                        operationId,
                        operation = tail.Operation,
                        subOperation = $"sign-{mode}",
                        epoch = tail.Epoch,
                        mode,
                        outputDir,
                        artifacts,
                        note = "签名产物已生成，刷写结果请自行验证",
                    });
                }
                catch (OperationCanceledException)
                {
                    LogEvent("avb", "warn", "AVB 重签已取消");
                    PushEventSafe("avb.done", new
                    {
                        ok = false, error = "已取消", operationId,
                        operation = tail.Operation, subOperation = $"sign-{mode}", epoch = tail.Epoch,
                    });
                }
                catch (Exception ex)
                {
                    LogEvent("avb", "error", "AVB 重签失败:" + ex);
                    PushEventSafe("avb.done", new
                    {
                        ok = false, error = BridgeErrorText.Sanitize(ex.Message), operationId,
                        operation = tail.Operation, subOperation = $"sign-{mode}", epoch = tail.Epoch,
                    });
                }
                finally
                {
                    if (gateAcquired) DeviceOperationGate.Release();
                    ReleaseLongTaskCts(ref _avbCts, cts);
                }
            }, ct);

            return new { ok = true, operationId, outputDir };
        }

        private static Dictionary<string, string> ParseAvbImageMap(JsonElement args)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (args.TryGetProperty("images", out var images) && images.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in images.EnumerateObject())
                {
                    var value = prop.Value.ValueKind == JsonValueKind.String ? prop.Value.GetString() : null;
                    if (!string.IsNullOrWhiteSpace(value)) map[prop.Name] = value;
                }
            }

            foreach (var partition in AvbGatePartitions)
            {
                var value = Str(args, partition);
                if (!string.IsNullOrWhiteSpace(value)) map[partition] = value;
            }

            return map;
        }

        private static void PrevalidateAvbKeys(string pemRoot, string mode, int keySelection, IReadOnlyDictionary<string, string> images)
        {
            // Fail fast before any copy: missing or bit-mismatched keys are rejected,
            // never silently substituted.
            if (mode == "aosp")
            {
                using var _ = AvbKeyStore.LoadTestKey(pemRoot, AvbKeyStore.Rsa4096FileName, AvbKeyStore.Rsa4096Bits);
                return;
            }

            var need4096 = keySelection == 1 ||
                           (keySelection == 0 && images.Values.Any(p => AlgorithmUses4096(p)));
            if (need4096)
            {
                using var _ = AvbKeyStore.LoadTestKey(pemRoot, AvbKeyStore.Rsa4096FileName, AvbKeyStore.Rsa4096Bits);
            }

            var need2048 = keySelection == 2 ||
                           (keySelection == 0 && images.Values.Any(p => !AlgorithmUses4096(p)));
            if (need2048)
            {
                using var _ = AvbKeyStore.LoadTestKey(pemRoot, AvbKeyStore.Rsa2048FileName, AvbKeyStore.Rsa2048Bits);
            }
        }

        private static bool AlgorithmUses4096(string imagePath)
        {
            var info = NativeAvbRebuilder.TryParseImage(imagePath);
            return info?.AlgorithmName?.Contains("RSA4096", StringComparison.OrdinalIgnoreCase) == true;
        }

        private void AvbLog(string message, string color)
        {
            var level = color switch
            {
                "red" => "error",
                "yellow" => "warn",
                "green" => "success",
                _ => "info",
            };
            LogEvent("avb", level, message);
        }

        private static string Sha256OfFile(string path)
        {
            using var sha = SHA256.Create();
            using var stream = File.OpenRead(path);
            return Convert.ToHexString(sha.ComputeHash(stream)).ToLowerInvariant();
        }
    }
}
