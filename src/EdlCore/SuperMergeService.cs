using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using VioletToolBox.Core.Firehose;
using VioletToolBox.Core.Platform;

namespace OplusEdlTool.Services
{
    public class SuperMergeService
    {
        private readonly Action<string>? _onLog;
        private readonly Action<int>? _onProgress;
        private bool _isCancelled;
        private CancellationTokenSource? _cts;

        public SuperMergeService(Action<string>? onLog = null, Action<int>? onProgress = null)
        {
            _onLog = onLog;
            _onProgress = onProgress;
        }

        public class SuperConfig
        {
            public SuperMeta? SuperMeta { get; set; }
            public List<BlockDevice> BlockDevices { get; set; } = new();
            public List<Group> Groups { get; set; } = new();
            public List<Partition> Partitions { get; set; } = new();
        }

        public class SuperMeta
        {
            public string Path { get; set; } = "";
            public string Size { get; set; } = "65536";
        }

        public class BlockDevice
        {
            public string Name { get; set; } = "super";
            public string Size { get; set; } = "";
            public string BlockSize { get; set; } = "4096";
            public string Alignment { get; set; } = "1048576";
        }

        public class Group
        {
            public string Name { get; set; } = "";
            public string? MaximumSize { get; set; }
        }

        public class Partition
        {
            public string Name { get; set; } = "";
            public string? Path { get; set; }
            public string? Size { get; set; }
            public string GroupName { get; set; } = "";
            public bool IsDynamic { get; set; } = true;
        }

        public void Cancel()
        {
            _isCancelled = true;
            _cts?.Cancel();
        }

        public SuperConfig? ParseSuperDefJson(string jsonPath)
        {
            try
            {
                if (!File.Exists(jsonPath))
                {
                    _onLog?.Invoke($"Error: JSON file not found - {jsonPath}");
                    return null;
                }

                var jsonText = File.ReadAllText(jsonPath);
                using var doc = JsonDocument.Parse(jsonText);
                var root = doc.RootElement;

                var config = new SuperConfig();

                if (root.TryGetProperty("super_meta", out var superMeta))
                {
                    config.SuperMeta = new SuperMeta
                    {
                        Path = superMeta.TryGetProperty("path", out var p) ? p.GetString() ?? "" : "",
                        Size = superMeta.TryGetProperty("size", out var s) ? s.GetString() ?? "65536" : "65536"
                    };
                }

                if (root.TryGetProperty("block_devices", out var blockDevices))
                {
                    foreach (var dev in blockDevices.EnumerateArray())
                    {
                        config.BlockDevices.Add(new BlockDevice
                        {
                            Name = dev.TryGetProperty("name", out var n) ? n.GetString() ?? "super" : "super",
                            Size = dev.TryGetProperty("size", out var sz) ? sz.GetString() ?? "" : "",
                            BlockSize = dev.TryGetProperty("block_size", out var bs) ? bs.GetString() ?? "4096" : "4096",
                            Alignment = dev.TryGetProperty("alignment", out var al) ? al.GetString() ?? "1048576" : "1048576"
                        });
                    }
                }

                if (root.TryGetProperty("groups", out var groups))
                {
                    foreach (var grp in groups.EnumerateArray())
                    {
                        config.Groups.Add(new Group
                        {
                            Name = grp.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "",
                            MaximumSize = grp.TryGetProperty("maximum_size", out var ms) ? ms.GetString() : null
                        });
                    }
                }

                if (root.TryGetProperty("partitions", out var partitions))
                {
                    foreach (var part in partitions.EnumerateArray())
                    {
                        config.Partitions.Add(new Partition
                        {
                            Name = part.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "",
                            Path = part.TryGetProperty("path", out var p) ? p.GetString() : null,
                            Size = part.TryGetProperty("size", out var s) ? s.GetString() : null,
                            GroupName = part.TryGetProperty("group_name", out var g) ? g.GetString() ?? "" : "",
                            IsDynamic = part.TryGetProperty("is_dynamic", out var d) && d.GetBoolean()
                        });
                    }
                }

                _onLog?.Invoke($"Parsed config: {config.Partitions.Count} partitions");
                return config;
            }
            catch (Exception ex)
            {
                _onLog?.Invoke($"Error parsing JSON: {ex.Message}");
                return null;
            }
        }


        public async Task<bool> MergeSuperAsync(string imagesDir, SuperConfig config, string? romBaseDir = null)
        {
            _isCancelled = false;
            _cts?.Dispose();
            _cts = new CancellationTokenSource();

            romBaseDir ??= Directory.GetParent(imagesDir)?.FullName ?? imagesDir;

            if (UseManagedMergeEngine(PlatformInfo.IsWindows))
            {
                return await MergeSuperManagedAsync(imagesDir, config, romBaseDir);
            }

            var toolsDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Tools");
            var simg2imgPath = Path.Combine(toolsDir, "simg2img.exe");
            var lpmakePath = Path.Combine(toolsDir, "lpmake.exe");

            if (!File.Exists(simg2imgPath))
            {
                _onLog?.Invoke("simg2img.exe not found in Tools folder");
                return false;
            }
            if (!File.Exists(lpmakePath))
            {
                _onLog?.Invoke("lpmake.exe not found in Tools folder");
                return false;
            }

            var localSimg2img = Path.Combine(imagesDir, "simg2img.exe");
            var localLpmake = Path.Combine(imagesDir, "lpmake.exe");
            
            try
            {
                File.Copy(simg2imgPath, localSimg2img, true);
                File.Copy(lpmakePath, localLpmake, true);
                _onLog?.Invoke("Tools copied to IMAGES folder");
            }
            catch (Exception ex)
            {
                _onLog?.Invoke($"Failed to copy tools: {ex.Message}");
                return false;
            }

            if (!ValidateConfig(config, out var validationError))
            {
                _onLog?.Invoke($"Invalid super config: {validationError}");
                return false;
            }

            var rawByName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var rawDir = Path.Combine(imagesDir, "violet_super_raw_" + Guid.NewGuid().ToString("N"));
            var outputPath = Path.Combine(imagesDir, "super.img");
            var completed = false;
            Directory.CreateDirectory(rawDir);

            // Keep child tool scratch on the firmware drive: redirect the child's TEMP/TMP/TMPDIR
            // to the per-run raw directory instead of inheriting the system temp folder.
            var tempEnv = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["TEMP"] = rawDir,
                ["TMP"] = rawDir,
                ["TMPDIR"] = rawDir
            };
            var partitionsWithPath = config.Partitions.Where(p => !string.IsNullOrEmpty(p.Path)).ToList();
            int totalPartitions = partitionsWithPath.Count;
            int currentIndex = 0;

            try
            {
                _onLog?.Invoke("Stage 1: Converting img to raw...");
                
                foreach (var partition in partitionsWithPath)
                {
                    if (_isCancelled)
                    {
                        _onLog?.Invoke("Operation cancelled");
                        return false;
                    }

                    if (!TryResolveUnderRoot(romBaseDir, partition.Path, out var imgPath))
                    {
                        _onLog?.Invoke($"Error: unsafe image path for partition {partition.Name}: {partition.Path}");
                        return false;
                    }

                    if (!File.Exists(imgPath))
                    {
                        _onLog?.Invoke($"Error: {partition.Path} not found, aborting merge");
                        return false;
                    }

                    var imgFileName = Path.GetFileName(imgPath);
                    var rawFileName = $"{currentIndex:D3}_{Path.GetFileNameWithoutExtension(imgFileName)}.raw";
                    var rawPath = Path.Combine(rawDir, rawFileName);

                    _onLog?.Invoke($"Converting {imgFileName}...");
                    _onProgress?.Invoke((currentIndex * 50) / totalPartitions);

                    var success = await RunProcessAsync(localSimg2img, new[] { imgPath, rawPath }, rawDir, tempEnv, _cts.Token);
                    
                    if (success && File.Exists(rawPath) && new FileInfo(rawPath).Length > 0)
                    {
                        rawByName[partition.Name] = rawPath;
                        _onLog?.Invoke($"Converted: {imgFileName} -> {rawFileName}");
                    }
                    else
                    {
                        try { if (File.Exists(rawPath)) File.Delete(rawPath); } catch { }
                        _onLog?.Invoke($"Failed to convert: {imgFileName}, aborting merge");
                        return false;
                    }

                    currentIndex++;
                }

                if (rawByName.Count == 0)
                {
                    _onLog?.Invoke("No raw files generated, aborting merge");
                    return false;
                }

                _onLog?.Invoke("Stage 2: Merging raw files to super.img...");
                _onProgress?.Invoke(50);

                // Never let a stale output be mistaken for the result of this merge.
                try { if (File.Exists(outputPath)) File.Delete(outputPath); }
                catch (Exception ex)
                {
                    _onLog?.Invoke($"Failed to remove stale super.img: {ex.Message}");
                    return false;
                }

                var lpmakeArgs = BuildLpmakeArgs(config, rawByName, outputPath);

                _onLog?.Invoke($"Running lpmake with {rawByName.Count} partitions...");
                var mergeSuccess = await RunProcessAsync(localLpmake, lpmakeArgs, imagesDir, tempEnv, _cts.Token);

                if (mergeSuccess && File.Exists(outputPath) && new FileInfo(outputPath).Length > 0)
                {
                    var fileInfo = new FileInfo(outputPath);
                    var sizeGB = fileInfo.Length / (1024.0 * 1024.0 * 1024.0);
                    _onLog?.Invoke($"Super merge completed! Size: {sizeGB:F2} GB");
                    _onLog?.Invoke($"Output: {outputPath}");
                    _onProgress?.Invoke(100);
                    completed = true;
                    return true;
                }
                else
                {
                    try { if (File.Exists(outputPath)) File.Delete(outputPath); } catch { }
                    _onLog?.Invoke("lpmake failed to create super.img");
                    return false;
                }
            }
            finally
            {
                try
                {
                    if (!completed && File.Exists(outputPath)) File.Delete(outputPath);
                    if (Directory.Exists(rawDir)) Directory.Delete(rawDir, true);
                    if (File.Exists(localSimg2img)) File.Delete(localSimg2img);
                    if (File.Exists(localLpmake)) File.Delete(localLpmake);
                    _onLog?.Invoke("Tools cleaned up");
                }
                catch { }
                _cts?.Dispose();
                _cts = null;
            }
        }

        /// <summary>
        /// Windows keeps the bundled simg2img.exe/lpmake.exe toolchain. Every other
        /// platform (and any package without those executables) uses the managed engine.
        /// </summary>
        internal static bool UseManagedMergeEngine(bool isWindows) => !isWindows;

        private async Task<bool> MergeSuperManagedAsync(string imagesDir, SuperConfig config, string romBaseDir)
        {
            var outputPath = Path.Combine(imagesDir, "super.img");
            var token = _cts?.Token ?? CancellationToken.None;
            try
            {
                if (!ValidateConfig(config, out var validationError))
                {
                    _onLog?.Invoke($"Invalid super config: {validationError}");
                    TryDeleteMergeArtifacts(outputPath);
                    return false;
                }

                var partitionsWithPath = config.Partitions.Where(p => !string.IsNullOrEmpty(p.Path)).ToList();
                if (partitionsWithPath.Count == 0)
                {
                    _onLog?.Invoke("No partitions with image paths, aborting merge");
                    TryDeleteMergeArtifacts(outputPath);
                    return false;
                }

                var sources = new List<ManagedPartitionSource>();
                foreach (var partition in partitionsWithPath)
                {
                    if (_isCancelled || token.IsCancellationRequested)
                    {
                        _onLog?.Invoke("Operation cancelled");
                        TryDeleteMergeArtifacts(outputPath);
                        return false;
                    }

                    if (!TryResolveUnderRoot(romBaseDir, partition.Path, out var imgPath))
                    {
                        _onLog?.Invoke($"Error: unsafe image path for partition {partition.Name}: {partition.Path}");
                        TryDeleteMergeArtifacts(outputPath);
                        return false;
                    }

                    if (!File.Exists(imgPath))
                    {
                        _onLog?.Invoke($"Error: {partition.Path} not found, aborting merge");
                        TryDeleteMergeArtifacts(outputPath);
                        return false;
                    }

                    long expandedSize = SparseImageMerger.Inspect(imgPath).ExpandedSize;
                    sources.Add(new ManagedPartitionSource(partition.Name, imgPath, expandedSize));
                }

                _onLog?.Invoke($"使用内置合并引擎处理 {sources.Count} 个分区镜像");
                TryDeleteMergeArtifacts(outputPath);
                await Task.Run(
                    () => ManagedSuperImageBuilder.WriteImage(config, sources, outputPath, _onLog, _onProgress, token),
                    token);

                var fileInfo = new FileInfo(outputPath);
                if (!fileInfo.Exists || fileInfo.Length == 0)
                {
                    _onLog?.Invoke("内置合并未产出 super.img，已中止");
                    TryDeleteMergeArtifacts(outputPath);
                    return false;
                }

                var sizeGB = fileInfo.Length / (1024.0 * 1024.0 * 1024.0);
                _onLog?.Invoke($"super.img 合并完成，大小 {sizeGB:F2} GB");
                _onLog?.Invoke($"输出：{outputPath}");
                return true;
            }
            catch (OperationCanceledException)
            {
                _onLog?.Invoke("Operation cancelled");
                TryDeleteMergeArtifacts(outputPath);
                return false;
            }
            catch (Exception ex)
            {
                _onLog?.Invoke($"内置合并失败：{ex.Message}");
                TryDeleteMergeArtifacts(outputPath);
                return false;
            }
            finally
            {
                _cts?.Dispose();
                _cts = null;
            }
        }

        private static void TryDeleteMergeArtifacts(string outputPath)
        {
            try
            {
                if (File.Exists(outputPath)) File.Delete(outputPath);
            }
            catch { }
            try
            {
                var partialPath = outputPath + ".partial";
                if (File.Exists(partialPath)) File.Delete(partialPath);
            }
            catch { }
        }

        private static readonly Regex SafeNamePattern = new(
            "^[A-Za-z0-9_.-]{1,64}$", RegexOptions.Compiled);

        private static bool IsSafeName(string? name)
        {
            if (string.IsNullOrWhiteSpace(name) || name.StartsWith('-'))
                return false;
            return SafeNamePattern.IsMatch(name);
        }

        private static bool IsValidDecimalSize(string? size)
        {
            if (string.IsNullOrWhiteSpace(size))
                return false;
            return ulong.TryParse(size, NumberStyles.None, CultureInfo.InvariantCulture, out _);
        }

        private bool ValidateConfig(SuperConfig config, out string error)
        {
            error = string.Empty;

            if (config.SuperMeta != null && !IsValidDecimalSize(config.SuperMeta.Size))
            {
                error = $"invalid metadata size: {config.SuperMeta.Size}";
                return false;
            }

            foreach (var dev in config.BlockDevices)
            {
                if (!IsSafeName(dev.Name))
                {
                    error = $"invalid block device name: {dev.Name}";
                    return false;
                }
                if (!IsValidDecimalSize(dev.Size))
                {
                    error = $"invalid block device size: {dev.Size}";
                    return false;
                }
            }

            foreach (var grp in config.Groups)
            {
                if (!IsSafeName(grp.Name))
                {
                    error = $"invalid group name: {grp.Name}";
                    return false;
                }
                if (!string.IsNullOrEmpty(grp.MaximumSize) && !IsValidDecimalSize(grp.MaximumSize))
                {
                    error = $"invalid group size: {grp.MaximumSize}";
                    return false;
                }
            }

            foreach (var part in config.Partitions)
            {
                if (!IsSafeName(part.Name))
                {
                    error = $"invalid partition name: {part.Name}";
                    return false;
                }
                if (!IsSafeName(part.GroupName))
                {
                    error = $"invalid group name for partition {part.Name}: {part.GroupName}";
                    return false;
                }
                if (!string.IsNullOrEmpty(part.Size) && !IsValidDecimalSize(part.Size))
                {
                    error = $"invalid partition size: {part.Size}";
                    return false;
                }
            }

            return true;
        }

        private bool TryResolveUnderRoot(string rootDir, string? relative, out string resolved)
        {
            resolved = string.Empty;
            if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative))
                return false;

            var segments = relative.Replace('/', Path.DirectorySeparatorChar)
                .Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
            foreach (var segment in segments)
            {
                if (segment == "..")
                    return false;
            }

            var rootFull = Path.GetFullPath(rootDir);
            var candidate = Path.GetFullPath(Path.Combine(segments.Prepend(rootFull).ToArray()));
            var rootPrefix = rootFull.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!candidate.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                return false;

            resolved = candidate;
            return true;
        }

        internal List<string> BuildLpmakeArgs(
            SuperConfig config,
            IReadOnlyDictionary<string, string> rawByName,
            string outputPath)
        {
            var args = new List<string>();
            if (config.SuperMeta != null)
            {
                args.Add("--metadata-size");
                args.Add(config.SuperMeta.Size);
            }
            args.Add("--metadata-slots");
            args.Add("2");

            foreach (var dev in config.BlockDevices)
            {
                args.Add("--device");
                args.Add($"{dev.Name}:{dev.Size}");
            }
            foreach (var grp in config.Groups)
            {
                if (!string.IsNullOrEmpty(grp.MaximumSize))
                {
                    args.Add("--group");
                    args.Add($"{grp.Name}:{grp.MaximumSize}");
                }
            }

            var partitionsWithPath = config.Partitions.Where(p => !string.IsNullOrEmpty(p.Path)).ToList();
            foreach (var part in partitionsWithPath)
            {
                if (!rawByName.TryGetValue(part.Name, out var rawFile))
                    throw new InvalidOperationException($"Missing raw image for partition {part.Name}");

                args.Add("--partition");
                args.Add($"{part.Name}:readonly:{part.Size ?? string.Empty}:{part.GroupName}");
                args.Add("--image");
                args.Add($"{part.Name}={rawFile}");
            }

            args.Add("--output");
            args.Add(outputPath);
            return args;
        }

        private async Task<bool> RunProcessAsync(string fileName, IReadOnlyList<string> arguments, string workingDir,
            IReadOnlyDictionary<string, string>? envOverrides = null,
            CancellationToken cancellationToken = default)
        {
            try
            {
                var (exitCode, _) = await ProcessRunner.RunAsync(
                    fileName, arguments, workingDir,
                    line =>
                    {
                        if (ProcessRunner.VerboseLogging)
                            _onLog?.Invoke($"[tool] {line}");
                    },
                    envOverrides: envOverrides,
                    cancellationToken: cancellationToken);
                return exitCode == 0;
            }
            catch (OperationCanceledException)
            {
                _onLog?.Invoke("Tool operation cancelled");
                return false;
            }
            catch (Exception ex)
            {
                _onLog?.Invoke($"Process error: {ex.Message}");
                return false;
            }
        }
    }
}
