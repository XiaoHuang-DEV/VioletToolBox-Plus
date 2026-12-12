using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace OplusEdlTool.Services
{
    /// <summary>
    /// Outcome of locating a programmer inside an extracted boot-loader package.
    /// A manifest path (existing or generated) takes precedence over a raw firehose image;
    /// OPlus packages additionally yield the paired digest/design and sign/sig files.
    /// </summary>
    public sealed record EdlProgrammerLocateResult(
        string? ManifestPath,
        string? RawFirehosePath,
        string? DigestPath,
        string? SignaturePath,
        bool GeneratedManifest)
    {
        /// <summary>Programmer path handed to QSaharaServer: manifest wins over raw firehose.</summary>
        public string ProgrammerPath => ManifestPath ?? RawFirehosePath ?? string.Empty;

        public bool Found => ManifestPath != null || RawFirehosePath != null;
    }

    /// <summary>
    /// Locates a programmer inside a directory / extracted boot-loader package when the
    /// caller did not pass an explicit programmer file. Ported strategy from the upstream
    /// FindEdlCloudProgrammerFile: Sahara manifest first (qsahara_device_programmer.xml
    /// preferred), then a generated multi-image manifest from the known image set, then a
    /// raw firehose fallback. OPlus packages skip the manifest branches and additionally
    /// pair digest/design with sign/sig. Explicit regular files are validated by the bridge
    /// before this locator runs, so it only consumes package directories.
    /// </summary>
    public static class EdlProgrammerLocator
    {
        private const int MaxPackageDepth = 3;

        /// <summary>
        /// Upstream multi-image imageMap: image_id -> expected file name. A directory holding
        /// every name in this set can synthesize a sahara_config manifest on the fly.
        /// </summary>
        private static readonly (int ImageId, string FileName)[] ImageMap =
        {
            (36, "multi_image_qti.mbn"),
            (37, "multi_image.mbn"),
            (21, "xbl_sc.elf"),
            (60, "signed_firmware_soc_view.elf"),
            (59, "sequencer_ram.elf"),
            (61, "tme_config.elf"),
            (13, "prog_firehose_ddr.elf"),
            (38, "xbl_config_devprg.elf")
        };

        /// <summary>Non-programmer noise skipped while scanning a package directory.</summary>
        private static readonly HashSet<string> IgnoredExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".txt", ".log", ".pdf", ".md", ".json", ".ini",
            ".zip", ".rar", ".7z", ".tar", ".gz", ".apk"
        };

        /// <summary>True when the input names an existing directory (a package to scan).</summary>
        public static bool IsPackageDirectory(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            try
            {
                return Directory.Exists(Path.GetFullPath(path.Trim()));
            }
            catch (ArgumentException) { return false; }
            catch (IOException) { return false; }
            catch (NotSupportedException) { return false; }
        }

        /// <summary>
        /// Expands the package directory and locates the programmer, throwing a readable
        /// Chinese error (no absolute path, no executable name) when nothing matches.
        /// </summary>
        public static EdlProgrammerLocateResult ResolvePackageDirectory(string? path, bool requiresOplusPackage)
        {
            if (string.IsNullOrWhiteSpace(path))
                throw new InvalidOperationException("未提供编程器文件或引导包目录。");

            string full;
            try
            {
                full = Path.GetFullPath(path.Trim());
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                throw new InvalidOperationException("编程器路径非法，请检查后重试。", ex);
            }

            if (!Directory.Exists(full))
                throw new InvalidOperationException("编程器路径不是存在的目录，且未指定有效文件。");

            var files = EnumeratePackageFiles(full, MaxPackageDepth).Where(File.Exists).ToArray();
            var result = Locate(files, requiresOplusPackage);
            if (!result.Found)
                throw new InvalidOperationException(
                    "在所选目录中未找到可用的 EDL 编程器（Sahara 清单、多镜像编程集或 firehose 镜像均缺失）。");

            if (requiresOplusPackage)
            {
                if (string.IsNullOrWhiteSpace(result.DigestPath))
                    throw new InvalidOperationException("目录中缺少欧加 Firehose 所需的摘要文件（digest/design）。");
                if (string.IsNullOrWhiteSpace(result.SignaturePath))
                    throw new InvalidOperationException("目录中缺少欧加 Firehose 所需的签名文件（sign/sig）。");
            }

            return result;
        }

        /// <summary>Pure locator over a candidate file list; writes a generated manifest when applicable.</summary>
        public static EdlProgrammerLocateResult Locate(IEnumerable<string> files, bool requiresOplusPackage)
        {
            var existing = files.Where(File.Exists).ToArray();

            string? manifestPath = null;
            bool generated = false;
            if (!requiresOplusPackage)
            {
                manifestPath = FindSaharaManifest(existing);
                if (manifestPath == null)
                {
                    manifestPath = TryCreateDefaultMultiImageManifest(existing);
                    generated = manifestPath != null;
                }
            }

            var rawFirehose = manifestPath == null ? FindFirehoseFile(existing) : null;
            var digest = requiresOplusPackage ? FindOplusDigest(existing) : null;
            var signature = requiresOplusPackage ? FindOplusSignature(existing) : null;

            return new EdlProgrammerLocateResult(manifestPath, rawFirehose, digest, signature, generated);
        }

        /// <summary>Existing Sahara XML manifest; qsahara_device_programmer.xml wins over other sahara_config files.</summary>
        private static string? FindSaharaManifest(string[] files)
        {
            return files
                .Where(file => file.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(file => Path.GetFileName(file).Equals(
                    "qsahara_device_programmer.xml", StringComparison.OrdinalIgnoreCase))
                .FirstOrDefault(SaharaProgrammerManifest.IsManifest);
        }

        /// <summary>
        /// Synthesizes qsahara_device_programmer.xml in a directory holding the complete
        /// upstream imageMap set. Absolute image paths keep QSaharaServer resolution
        /// independent of its working directory; the flat image layout matches our own
        /// manifest parser.
        /// </summary>
        private static string? TryCreateDefaultMultiImageManifest(string[] files)
        {
            foreach (var group in files
                         .Where(File.Exists)
                         .GroupBy(file => Path.GetDirectoryName(Path.GetFullPath(file)) ?? string.Empty,
                             StringComparer.OrdinalIgnoreCase))
            {
                var names = group
                    .GroupBy(file => Path.GetFileName(file), StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(item => item.Key, item => item.First(), StringComparer.OrdinalIgnoreCase);
                if (ImageMap.Any(image => !names.ContainsKey(image.FileName)))
                    continue;

                var manifestPath = Path.Combine(group.Key, "qsahara_device_programmer.xml");
                try
                {
                    var document = new XDocument(
                        new XDeclaration("1.0", "utf-8", null),
                        new XElement("sahara_config",
                            ImageMap.Select(image =>
                                new XElement("image",
                                    new XAttribute("image_id", image.ImageId.ToString(CultureInfo.InvariantCulture)),
                                    new XAttribute("image_path", names[image.FileName])))));
                    document.Save(manifestPath);
                    return manifestPath;
                }
                catch (IOException)
                {
                    // A read-only package directory must not block the firehose fallback.
                    return null;
                }
                catch (UnauthorizedAccessException)
                {
                    return null;
                }
            }

            return null;
        }

        /// <summary>
        /// Raw firehose fallback: auxiliary boot/digest files are excluded, then names with
        /// prog_firehose / firehose, .melf / .elf, and larger size win in that order.
        /// </summary>
        private static string? FindFirehoseFile(string[] files)
        {
            static bool IsAuxiliaryFile(string file)
            {
                var name = Path.GetFileNameWithoutExtension(file);
                return name.Contains("digest", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("design", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("sign", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("sig", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("multi_image", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("sequencer", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("xbl", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("tme_config", StringComparison.OrdinalIgnoreCase);
            }

            var candidates = files.Where(File.Exists).Where(file => !IsAuxiliaryFile(file)).ToList();
            return candidates
                .OrderByDescending(file => Path.GetFileName(file).Contains("prog_firehose", StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(file => Path.GetFileName(file).Contains("firehose", StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(file => Path.GetExtension(file).Equals(".melf", StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(file => Path.GetExtension(file).Equals(".elf", StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(file => new FileInfo(file).Length)
                .FirstOrDefault();
        }

        private static string? FindOplusDigest(string[] files)
        {
            return files.FirstOrDefault(file =>
            {
                var name = Path.GetFileNameWithoutExtension(file);
                return name.Contains("digest", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("design", StringComparison.OrdinalIgnoreCase);
            });
        }

        private static string? FindOplusSignature(string[] files)
        {
            return files.FirstOrDefault(file =>
            {
                var name = Path.GetFileNameWithoutExtension(file);
                return name.Contains("sign", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("sig", StringComparison.OrdinalIgnoreCase);
            });
        }

        /// <summary>
        /// Scans the package root one level first and recurses up to <paramref name="maxDepth"/>
        /// levels, skipping hidden entries, macOS metadata folders, and non-programmer noise.
        /// </summary>
        internal static List<string> EnumeratePackageFiles(string root, int maxDepth)
        {
            var results = new List<string>();
            var stack = new Stack<(string Dir, int Depth)>();
            stack.Push((root, 0));

            while (stack.Count > 0)
            {
                var (dir, depth) = stack.Pop();

                string[] files;
                try
                {
                    files = Directory.GetFiles(dir);
                }
                catch (UnauthorizedAccessException) { continue; }
                catch (IOException) { continue; }

                foreach (var file in files)
                {
                    var name = Path.GetFileName(file);
                    if (name.StartsWith('.')) continue;
                    if (IgnoredExtensions.Contains(Path.GetExtension(file))) continue;
                    results.Add(file);
                }

                if (depth >= maxDepth) continue;

                string[] subDirs;
                try
                {
                    subDirs = Directory.GetDirectories(dir);
                }
                catch (UnauthorizedAccessException) { continue; }
                catch (IOException) { continue; }

                foreach (var subDir in subDirs)
                {
                    var subName = Path.GetFileName(subDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                    if (subName.StartsWith('.') || subName.Equals("__MACOSX", StringComparison.OrdinalIgnoreCase)) continue;
                    stack.Push((subDir, depth + 1));
                }
            }

            return results;
        }
    }
}
