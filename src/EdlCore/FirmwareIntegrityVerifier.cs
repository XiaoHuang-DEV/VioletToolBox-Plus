using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace OplusEdlTool.Services
{
    /// <summary>
    /// Verifies an official SFP package against all_files_checksum.txt. The manifest format
    /// is one entry per line: a 32-character MD5 followed by whitespace and a relative path
    /// (optionally prefixed with '*', as produced by md5sum). Comments start with '#'.
    /// Every listed file must exist and match; anything unlisted is not trusted implicitly.
    /// </summary>
    public static class FirmwareIntegrityVerifier
    {
        public const string ManifestName = "all_files_checksum.txt";
        private const long MaximumManifestBytes = 16L * 1024 * 1024;
        private const int MaximumEntries = 100000;

        public sealed record Result(bool ManifestFound, int Entries, int Verified, IReadOnlyList<string> Errors)
        {
            public bool Ok => ManifestFound && Entries > 0 && Errors.Count == 0;
        }

        public static Result Verify(string packageRoot)
        {
            var root = ResolvePackageRoot(packageRoot);
            var manifestPath = Path.Combine(root, ManifestName);
            if (!File.Exists(manifestPath))
                return new Result(false, 0, 0, new[] { $"未找到 {ManifestName}" });

            var info = new FileInfo(manifestPath);
            if (info.Length <= 0 || info.Length > MaximumManifestBytes)
                return new Result(true, 0, 0, new[] { $"{ManifestName} 大小异常：{info.Length} bytes" });

            var errors = new List<string>();
            var entries = new List<(string Expected, string Relative)>();
            using (var reader = new StreamReader(manifestPath, Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
            {
                string? line;
                var lineNumber = 0;
                while ((line = reader.ReadLine()) != null)
                {
                    lineNumber++;
                    var text = line.Trim();
                    if (text.Length == 0 || text.StartsWith('#') || text.StartsWith(';')) continue;

                    var match = System.Text.RegularExpressions.Regex.Match(
                        text, @"^([0-9a-fA-F]{32})\s+\*?(.+)$");
                    if (!match.Success)
                    {
                        errors.Add($"第 {lineNumber} 行格式非法");
                        continue;
                    }

                    var relative = match.Groups[2].Value.Trim().Replace('/', Path.DirectorySeparatorChar);
                    if (relative.Length == 0 || Path.IsPathRooted(relative) || relative.Split(Path.DirectorySeparatorChar).Any(s => s == ".."))
                    {
                        errors.Add($"第 {lineNumber} 行路径越界：{match.Groups[2].Value}");
                        continue;
                    }

                    entries.Add((match.Groups[1].Value.ToLowerInvariant(), relative));
                    if (entries.Count > MaximumEntries)
                    {
                        errors.Add($"清单条目超过上限 {MaximumEntries}");
                        break;
                    }
                }
            }

            if (entries.Count == 0 && errors.Count == 0)
                errors.Add("清单中没有有效条目");

            var verified = 0;
            foreach (var (expected, relative) in entries)
            {
                var fullPath = Path.GetFullPath(Path.Combine(root, relative));
                var rootPrefix = Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar;
                if (!fullPath.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    errors.Add($"路径越界：{relative}");
                    continue;
                }

                if (!File.Exists(fullPath))
                {
                    errors.Add($"文件缺失：{relative}");
                    continue;
                }

                try
                {
                    using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
#pragma warning disable CA5351 // The manifest format mandates MD5; this is integrity, not authentication.
                    using var md5 = MD5.Create();
#pragma warning restore CA5351
                    var actual = Convert.ToHexString(md5.ComputeHash(stream)).ToLowerInvariant();
                    if (!string.Equals(actual, expected, StringComparison.Ordinal))
                        errors.Add($"MD5 不匹配：{relative}");
                    else
                        verified++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    errors.Add($"读取失败：{relative}：{ex.Message}");
                }
            }

            return new Result(true, entries.Count, verified, errors);
        }


        /// <summary>
        /// Builds a deterministic SHA-256 fingerprint over every regular file in the package
        /// (relative path, length and content, ordered by path). Used as an audit trail when
        /// the official manifest is absent, so manifest-less packages are no longer silently
        /// skipped while retaining compatibility with existing packages.
        /// </summary>
        public static string ComputeFingerprint(string packageRoot)
        {
            var root = ResolvePackageRoot(packageRoot);
            if (!Directory.Exists(root)) return "sha256:missing-package";
            var files = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                .Where(path => !Path.GetFileName(path).Equals(ManifestName, StringComparison.OrdinalIgnoreCase))
                .Select(path => (Full: path, Relative: Path.GetRelativePath(root, path).Replace('\\', '/')))
                .OrderBy(item => item.Relative, StringComparer.Ordinal)
                .ToList();
            using var aggregate = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[1024 * 128];
            foreach (var (full, relative) in files)
            {
                var info = new FileInfo(full);
                var header = Encoding.UTF8.GetBytes($"{relative}\0{info.Length}\0");
                aggregate.AppendData(header);
                using var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read);
                int read;
                while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                    aggregate.AppendData(buffer, 0, read);
            }
            return "sha256:" + Convert.ToHexString(aggregate.GetHashAndReset()).ToLowerInvariant();
        }

        public static bool HasManifest(string packageRoot)
        {
            if (string.IsNullOrWhiteSpace(packageRoot)) return false;
            var root = ResolvePackageRoot(packageRoot);
            return File.Exists(Path.Combine(root, ManifestName));
        }

        private static string ResolvePackageRoot(string packageRoot)
        {
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(packageRoot));
            if (Path.GetFileName(root).Equals("IMAGES", StringComparison.OrdinalIgnoreCase))
            {
                var parent = Path.GetDirectoryName(root);
                if (!string.IsNullOrEmpty(parent)) root = parent;
            }
            return root;
        }
    }
}
