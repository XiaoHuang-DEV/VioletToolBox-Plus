using System.Linq;
using System.Net;
using System.Net.Http;
using SharpCompress.Archives;
using SharpCompress.Archives.Tar;
using SharpCompress.Archives.Zip;
using SharpCompress.Readers;

namespace VioletToolBox.Core.Platform
{
    /// <summary>
    /// Default HTTP requester: one manual hop with automatic redirects disabled, so
    /// the provisioner loop applies the fail-closed redirect policy itself.
    /// </summary>
    internal sealed class DefaultToolchainRequester : IToolchainRequester
    {
        private static readonly HttpClient SharedClient = CreateClient();

        private static HttpClient CreateClient()
        {
            var handler = new HttpClientHandler { AllowAutoRedirect = false };
            return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(60) };
        }

        /// <inheritdoc />
        public async Task<ToolchainResponse> GetAsync(Uri uri, CancellationToken cancellationToken)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            var response = await SharedClient.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

            if (IsRedirect(response.StatusCode))
            {
                var location = response.Headers.Location;
                response.Dispose();
                return new ToolchainResponse(response.StatusCode, location, null);
            }

            var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            return new ToolchainResponse(response.StatusCode, null, stream);
        }

        private static bool IsRedirect(HttpStatusCode status) =>
            status is HttpStatusCode.MovedPermanently
                or HttpStatusCode.Found
                or HttpStatusCode.SeeOther
                or HttpStatusCode.TemporaryRedirect
                or HttpStatusCode.PermanentRedirect;
    }

    /// <summary>Default filesystem implementation backed by System.IO.</summary>
    internal sealed class DefaultToolchainFileSystem : IToolchainFileSystem
    {
        /// <inheritdoc />
        public bool FileExists(string path) => File.Exists(path);

        /// <inheritdoc />
        public bool DirectoryExists(string path) => Directory.Exists(path);

        /// <inheritdoc />
        public void EnsureDirectory(string path) => Directory.CreateDirectory(path);

        /// <inheritdoc />
        public async Task CopyToFileAsync(string path, Stream source, IProgress<ToolchainProgress>? progress, CancellationToken cancellationToken)
        {
            using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
            var buffer = new byte[81920];
            long? total = source is FileStream sourceFile ? sourceFile.Length : null;
            long written = 0;
            int read;
            while ((read = await source.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await fs.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                written += read;
                progress?.Report(new ToolchainProgress(written, total, "下载"));
            }

            await fs.FlushAsync(cancellationToken);
        }

        /// <inheritdoc />
        public byte[] ReadAllBytes(string path) => File.ReadAllBytes(path);

        /// <inheritdoc />
        public void Move(string source, string target)
        {
            if (Directory.Exists(source))
            {
                Directory.Move(source, target);
                return;
            }

            File.Move(source, target, overwrite: true);
        }

        /// <inheritdoc />
        public void DeleteFile(string path)
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }

        /// <inheritdoc />
        public void DeleteDirectory(string path)
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }

        /// <inheritdoc />
        public void SetExecutableBit(string path)
        {
            if (PlatformInfo.IsWindows)
            {
                return;
            }

#pragma warning disable CA1416
            File.SetUnixFileMode(
                path,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
#pragma warning restore CA1416
        }
    }

    /// <summary>
    /// SharpCompress-backed archive extractor. A single common top-level directory
    /// (for example `platform-tools/` in the SDK zip) is flattened so the catalog
    /// entries can reference the executable by its bare file name.
    /// </summary>
    internal sealed class SharpCompressToolchainExtractor : IToolchainArchiveExtractor
    {
        private const int MaxEntries = 100_000;

        /// <inheritdoc />
        public void Extract(string archivePath, string destinationRoot, ToolchainArchiveFormat format)
        {
            if (format == ToolchainArchiveFormat.Raw)
            {
                return;
            }

            using var archive = OpenArchive(archivePath, format);
            var entries = archive.Entries.ToList();
            if (entries.Count > MaxEntries)
            {
                throw new ToolchainProvisionException("归档条目数超过上限，已拒绝解压");
            }

            var commonPrefix = ResolveCommonTopLevel(entries.Select(e => e.Key).ToArray());

            foreach (var entry in entries)
            {
                var relative = StripPrefix(entry.Key ?? string.Empty, commonPrefix);
                if (string.IsNullOrEmpty(relative))
                {
                    continue;
                }

                var target = VioletToolBox.Core.SafePath.CombineUnderRoot(destinationRoot, relative);
                if (entry.IsDirectory)
                {
                    Directory.CreateDirectory(target);
                    continue;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                using var input = entry.OpenEntryStream();
                using var output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None);
                input.CopyTo(output);
            }
        }

        private static IArchive OpenArchive(string archivePath, ToolchainArchiveFormat format) => format switch
        {
            ToolchainArchiveFormat.Zip => ZipArchive.OpenArchive(archivePath, new ReaderOptions()),
            ToolchainArchiveFormat.TarGz => TarArchive.OpenArchive(archivePath, new ReaderOptions()),
            _ => throw new ToolchainProvisionException("不支持的归档格式，已拒绝解压"),
        };

        private static string? ResolveCommonTopLevel(string?[] keys)
        {
            var nonEmpty = keys.Where(k => !string.IsNullOrEmpty(k)).ToArray();
            if (nonEmpty.Length == 0)
            {
                return null;
            }

            var firstSegments = nonEmpty
                .Select(k => k!.Replace(Path.AltDirectorySeparatorChar, '/').Split('/'))
                .Where(s => s.Length > 1)
                .ToArray();
            if (firstSegments.Length != nonEmpty.Length)
            {
                return null;
            }

            var top = firstSegments[0][0];
            return firstSegments.All(s => s[0] == top) ? top : null;
        }

        private static string StripPrefix(string key, string? commonPrefix)
        {
            if (string.IsNullOrEmpty(key))
            {
                return string.Empty;
            }

            var normalized = key.Replace(Path.AltDirectorySeparatorChar, '/');
            if (commonPrefix is null)
            {
                return normalized;
            }

            var prefix = commonPrefix + "/";
            return normalized.StartsWith(prefix, StringComparison.Ordinal) ? normalized.Substring(prefix.Length) : normalized;
        }
    }
}
