using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Xml.Linq;

namespace VioletToolBox.Core.Firehose
{
    /// <summary>A digest-table or signature blob checked on the host before the device session.</summary>
    public sealed record SignatureArtifact(
        string Path,
        bool Exists,
        long SizeBytes,
        byte[]? LocalSha256,
        string Issue);

    /// <summary>One stage of the oplus signed-digest handshake.</summary>
    public sealed record ChainStage(
        string Name,
        string Description,
        bool RequiresDevice,
        bool OfflineVerified);

    /// <summary>Result of the offline inspection of the oplus signature chain.</summary>
    public sealed record SignatureChainReport(
        IReadOnlyList<SignatureArtifact> Artifacts,
        IReadOnlyList<ChainStage> Stages,
        bool AllArtifactsPresent);

    /// <summary>One parsed <c>&lt;sig&gt;</c> auth node from a Firehose command document.</summary>
    public sealed record SignatureNode(string TargetName, int SizeBytes, bool Verbose);

    /// <summary>
    /// Offline inspection of the oplus two-stage signed-digest chain. The oplus flow sends a
    /// digest table, pings the device, then sends a second signed digest / signature blob that
    /// the device validates against its baked-in public key. Host-side checks (file presence,
    /// non-empty size, local SHA-256) are self-verifiable; every stage after the blob leaves
    /// the host depends on the device answering ACK/NACK and cannot be proved offline.
    /// </summary>
    public static class OplusSignatureChain
    {
        private const long MaxArtifactBytes = 16L * 1024 * 1024;

        /// <summary>Local inspection result for one digest/signature artifact.</summary>
        public static SignatureArtifact InspectArtifact(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return new SignatureArtifact(string.Empty, false, 0, null, "未提供摘要或签名文件");

            if (!System.IO.File.Exists(path))
                return new SignatureArtifact(path, false, 0, null, "文件不存在");

            var info = new System.IO.FileInfo(path);
            if (info.Length <= 0)
                return new SignatureArtifact(path, false, info.Length, null, "文件为空");
            if (info.Length > MaxArtifactBytes)
                return new SignatureArtifact(path, false, info.Length, null, "文件超出摘要/签名体积上限");

            byte[] hash;
            try
            {
                var bytes = System.IO.File.ReadAllBytes(path);
                hash = SHA256.HashData(bytes);
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
            {
                return new SignatureArtifact(path, false, info.Length, null, $"读取失败：{ex.Message}");
            }

            return new SignatureArtifact(path, true, info.Length, hash, string.Empty);
        }

        /// <summary>
        /// Inspects the digest table and signature blob and builds the ordered stage list.
        /// Stages that require a device answer are marked <see cref="ChainStage.RequiresDevice"/>
        /// and are never reported as offline-verified.
        /// </summary>
        public static SignatureChainReport Inspect(string? digestTablePath, string? signaturePath)
        {
            var artifacts = new List<SignatureArtifact>
            {
                InspectArtifact(digestTablePath),
                InspectArtifact(signaturePath),
            };
            var allPresent = artifacts.TrueForAll(a => a.Exists && string.IsNullOrEmpty(a.Issue));

            var stages = new List<ChainStage>
            {
                new("digest-table-local", "本地摘要表存在、非空并完成本地 SHA-256 计算", false, allPresent),
                new("digest-table-transfer", "摘要表经 Firehose 通道下发，结果取决于设备应答", true, false),
                new("device-verify-ping", "设备 verify ping 应答，确认编程器会话存活", true, false),
                new("signed-digest-transfer", "签名摘要/签名Blob 下发，结果取决于设备应答", true, false),
                new("signature-accepted-by-device", "设备用内置公钥验签通过并返回 ACK，主机无法离线自证", true, false),
            };
            return new SignatureChainReport(artifacts, stages, allPresent);
        }

        /// <summary>Parses every <c>&lt;sig&gt;</c> auth node from a Firehose XML document.</summary>
        public static IReadOnlyList<SignatureNode> ParseSignatureNodes(string xml)
        {
            if (string.IsNullOrWhiteSpace(xml)) return Array.Empty<SignatureNode>();

            XDocument doc;
            try
            {
                doc = XDocument.Parse(xml);
            }
            catch (System.Xml.XmlException)
            {
                return Array.Empty<SignatureNode>();
            }

            var nodes = new List<SignatureNode>();
            foreach (var sig in doc.Descendants("sig"))
            {
                var target = (string?)sig.Attribute("TargetName") ?? string.Empty;
                var size = int.TryParse((string?)sig.Attribute("size_in_bytes"), out var parsedSize)
                    ? parsedSize : 0;
                var verbose = string.Equals((string?)sig.Attribute("verbose") ?? "0", "1",
                    StringComparison.OrdinalIgnoreCase);
                nodes.Add(new SignatureNode(target, size, verbose));
            }
            return nodes;
        }
    }
}
