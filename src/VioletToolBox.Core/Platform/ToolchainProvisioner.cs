using System.Net;
using System.Net.Http;
using System.Security.Cryptography;

namespace VioletToolBox.Core.Platform
{
    /// <summary>
    /// Fetches, verifies, unpacks and caches runtime toolchain artifacts. All state
    /// lives under the per-user local data directory; a satisfied cache hit never
    /// touches the network, and every failed attempt removes its partial work so no
    /// half-downloaded archive or half-unpacked directory survives on disk.
    /// </summary>
    public sealed class ToolchainProvisioner
    {
        private readonly string _cacheRoot;
        private readonly IToolchainRequester _requester;
        private readonly IToolchainArchiveExtractor _extractor;
        private readonly IToolchainFileSystem _fs;

        /// <summary>
        /// Creates a provisioner. Default implementations talk to HttpClient and
        /// System.IO; tests inject fakes for the requester and the working area.
        /// </summary>
        public ToolchainProvisioner(
            string? cacheRoot = null,
            IToolchainRequester? requester = null,
            IToolchainArchiveExtractor? extractor = null,
            IToolchainFileSystem? fileSystem = null)
        {
            _cacheRoot = string.IsNullOrWhiteSpace(cacheRoot)
                ? DefaultCacheRoot()
                : Path.GetFullPath(cacheRoot);
            _requester = requester ?? new DefaultToolchainRequester();
            _extractor = extractor ?? new SharpCompressToolchainExtractor();
            _fs = fileSystem ?? new DefaultToolchainFileSystem();
        }

        /// <summary>Per-user root for provisioned runtime tools, shared by every provisioner.</summary>
        public static string DefaultCacheRoot() =>
            Path.Combine(PlatformInfo.LocalDataDirectory, "VioletToolBox", "toolchain");

        /// <summary>
        /// Ensures the artifact is installed locally. Returns the cached result
        /// when the installed copy still satisfies the catalog; otherwise fetches
        /// and publishes a fresh copy.
        /// </summary>
        public async Task<ToolchainProvisionResult> EnsureAsync(
            ToolchainArtifact artifact,
            IProgress<ToolchainProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(artifact);

            var installDir = Path.Combine(_cacheRoot, artifact.Id);
            if (IsSatisfied(artifact, installDir))
            {
                return new ToolchainProvisionResult(installDir, ResolveInstalled(artifact, installDir), FromCache: true);
            }

            var source = artifact.SourceForCurrentArch;
            if (source is null)
            {
                throw new ToolchainProvisionException(
                    $"上游未提供 {artifact.DisplayName} 的 MacOS 主机二进制，需从源码编译或等待官方发布");
            }

            if (source.DownloadUri.Scheme != Uri.UriSchemeHttps)
            {
                throw new ToolchainProvisionException("下载地址必须为 HTTPS，已拒绝");
            }

            var workDir = Path.Combine(_cacheRoot, artifact.Id + ".work");
            _fs.DeleteDirectory(workDir);
            _fs.EnsureDirectory(workDir);
            try
            {
                var archivePath = Path.Combine(workDir, "download.bin");
                await DownloadAsync(source.DownloadUri, archivePath, progress, cancellationToken);
                VerifyDigest(source, _fs.ReadAllBytes(archivePath));

                var stageDir = Path.Combine(workDir, "stage");
                _fs.EnsureDirectory(stageDir);
                if (artifact.Format == ToolchainArchiveFormat.Raw)
                {
                    await StageRawBinaryAsync(artifact, archivePath, stageDir, cancellationToken);
                }
                else
                {
                    _extractor.Extract(archivePath, stageDir, artifact.Format);
                }

                RestoreExecutableBits(artifact, stageDir);
                Publish(artifact, installDir, stageDir);

                return new ToolchainProvisionResult(installDir, ResolveInstalled(artifact, installDir), FromCache: false);
            }
            catch (ToolchainProvisionException)
            {
                Cleanup(workDir);
                throw;
            }
            catch (InvalidOperationException)
            {
                Cleanup(workDir);
                throw;
            }
            catch (OperationCanceledException)
            {
                Cleanup(workDir);
                throw;
            }
            catch (Exception ex)
            {
                Cleanup(workDir);
                throw Translate(artifact, ex);
            }
        }

        /// <summary>Locates an already cached tool by logical name; null when absent or incomplete.</summary>
        public string? TryResolveCached(string logicalName)
        {
            var artifact = ToolchainCatalog.FindByLogicalName(logicalName);
            if (artifact is null)
            {
                return null;
            }

            var installDir = Path.Combine(_cacheRoot, artifact.Id);
            return ResolveInstalled(artifact, installDir).TryGetValue(logicalName, out var path) ? path : null;
        }

        private async Task DownloadAsync(
            Uri original,
            string archivePath,
            IProgress<ToolchainProgress>? progress,
            CancellationToken cancellationToken)
        {
            var current = original;
            ToolchainResponse? response = null;
            try
            {
                for (var hop = 0; ; hop++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    response = await _requester.GetAsync(current, cancellationToken);
                    if (IsRedirect(response.StatusCode))
                    {
                        response.Content?.Dispose();
                        if (!ToolchainRedirectPolicy.IsRedirectHopAllowed(hop))
                        {
                            throw new ToolchainProvisionException(
                                $"下载重定向链超过 {ToolchainRedirectPolicy.MaxRedirectHops} 跳，已拒绝");
                        }

                        current = ToolchainRedirectPolicy.ResolveAndValidate(original, current, response.RedirectLocation);
                        continue;
                    }

                    if (!response.IsSuccess)
                    {
                        throw new ToolchainProvisionException(
                            $"下载失败，服务器返回状态码 {(int)response.StatusCode}");
                    }

                    break;
                }

                await _fs.CopyToFileAsync(archivePath, response.Content!, progress, cancellationToken);
                response.Content?.Dispose();
            }
            catch (ToolchainProvisionException)
            {
                throw;
            }
            catch (Exception ex) when (ex is HttpRequestException or System.Net.Sockets.SocketException)
            {
                throw new ToolchainProvisionException("当前网络不可用，无法下载所需工具，请检查网络连接后重试", ex);
            }
        }

        private static void VerifyDigest(ToolchainArtifactSource source, byte[] archiveBytes)
        {
            if (!source.HasDigest)
            {
                return;
            }

            var actual = Convert.ToHexString(SHA256.HashData(archiveBytes));
            if (!string.Equals(actual, source.Sha256!.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                throw new ToolchainProvisionException("下载文件校验和不匹配，已丢弃本次下载");
            }
        }

        private async Task StageRawBinaryAsync(
            ToolchainArtifact artifact,
            string archivePath,
            string stageDir,
            CancellationToken cancellationToken)
        {
            foreach (var entry in artifact.EntryByLogicalName.Values)
            {
                var target = Path.Combine(stageDir, entry);
                if (_fs.FileExists(target))
                {
                    continue;
                }

                await using var input = File.OpenRead(archivePath);
                await _fs.CopyToFileAsync(target, input, null, cancellationToken);
            }
        }

        private void RestoreExecutableBits(ToolchainArtifact artifact, string stageDir)
        {
            foreach (var entry in artifact.EntryByLogicalName.Values)
            {
                var path = Path.Combine(stageDir, entry);
                if (_fs.FileExists(path))
                {
                    _fs.SetExecutableBit(path);
                }
            }
        }

        private void Publish(ToolchainArtifact artifact, string installDir, string stageDir)
        {
            string? backupDir = null;
            if (_fs.DirectoryExists(installDir))
            {
                backupDir = installDir + ".old";
                _fs.DeleteDirectory(backupDir);
                _fs.Move(installDir, backupDir);
            }

            try
            {
                _fs.Move(stageDir, installDir);
            }
            catch
            {
                if (backupDir is not null)
                {
                    _fs.Move(backupDir, installDir);
                }
                throw;
            }

            if (backupDir is not null)
            {
                _fs.DeleteDirectory(backupDir);
            }
        }

        private bool IsSatisfied(ToolchainArtifact artifact, string installDir) =>
            ResolveInstalled(artifact, installDir).Count == artifact.LogicalNames.Count;

        private Dictionary<string, string> ResolveInstalled(ToolchainArtifact artifact, string installDir)
        {
            var resolved = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var logicalName in artifact.LogicalNames)
            {
                if (!artifact.EntryByLogicalName.TryGetValue(logicalName, out var entry))
                {
                    continue;
                }

                var candidate = Path.Combine(installDir, entry);
                if (_fs.FileExists(candidate))
                {
                    resolved[logicalName] = Path.GetFullPath(candidate);
                }
            }

            return resolved;
        }

        private void Cleanup(string workDir)
        {
            _fs.DeleteDirectory(workDir);
        }

        private static bool IsRedirect(HttpStatusCode status) =>
            status is HttpStatusCode.MovedPermanently
                or HttpStatusCode.Found
                or HttpStatusCode.SeeOther
                or HttpStatusCode.TemporaryRedirect
                or HttpStatusCode.PermanentRedirect;

        private static ToolchainProvisionException Translate(ToolchainArtifact artifact, Exception ex)
        {
            if (ex is HttpRequestException or System.Net.Sockets.SocketException)
            {
                return new ToolchainProvisionException(
                    "当前网络不可用，无法下载所需工具，请检查网络连接后重试", ex);
            }

            return new ToolchainProvisionException($"下载或解压 {artifact.DisplayName} 失败，请稍后重试", ex);
        }
    }
}
