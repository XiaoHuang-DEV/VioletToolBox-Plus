using System.IO;

namespace VioletToolBox.Core.Platform
{
    /// <summary>Progress reported while one toolchain artifact is being fetched or unpacked.</summary>
    public sealed record ToolchainProgress(long DownloadedBytes, long? TotalBytes, string Stage)
    {
        /// <summary>Completed fraction in 0..1 when a total size is known, otherwise null.</summary>
        public double? Fraction => TotalBytes is > 0 ? DownloadedBytes * 1.0 / TotalBytes : null;
    }

    /// <summary>Outcome of a successful provisioning run.</summary>
    public sealed record ToolchainProvisionResult(
        string InstallDirectory,
        IReadOnlyDictionary<string, string> ResolvedPaths,
        bool FromCache);

    /// <summary>One HTTP hop returned by the requester; redirects stay opaque to the provisioner loop.</summary>
    public sealed record ToolchainResponse(System.Net.HttpStatusCode StatusCode, Uri? RedirectLocation, Stream? Content)
    {
        /// <summary>True for any 2xx status code.</summary>
        public bool IsSuccess => (int)StatusCode is >= 200 and < 300;
    }

    /// <summary>
    /// HTTP boundary injected into the provisioner. The default implementation talks
    /// to HttpClient with automatic redirects disabled; tests substitute a scripted
    /// fake so the suite stays fully offline.
    /// </summary>
    public interface IToolchainRequester
    {
        /// <summary>Sends one GET request and returns the response body stream for that hop.</summary>
        Task<ToolchainResponse> GetAsync(Uri uri, CancellationToken cancellationToken);
    }

    /// <summary>
    /// Filesystem boundary injected into the provisioner. The default implementation
    /// wraps System.IO; tests redirect the working area to a temp directory and can
    /// count or stub individual operations.
    /// </summary>
    public interface IToolchainFileSystem
    {
        bool FileExists(string path);

        bool DirectoryExists(string path);

        void EnsureDirectory(string path);

        /// <summary>Streams <paramref name="source"/> to <paramref name="path"/> on disk, reporting bytes written.</summary>
        Task CopyToFileAsync(string path, Stream source, IProgress<ToolchainProgress>? progress, CancellationToken cancellationToken);

        byte[] ReadAllBytes(string path);

        void Move(string source, string target);

        void DeleteFile(string path);

        /// <summary>Recursively removes a directory; a missing target is treated as already gone.</summary>
        void DeleteDirectory(string path);

        /// <summary>Grants the execute bit on non-Windows targets; no-op on Windows.</summary>
        void SetExecutableBit(string path);
    }

    /// <summary>Archive extraction boundary injected into the provisioner.</summary>
    public interface IToolchainArchiveExtractor
    {
        /// <summary>Extracts <paramref name="archivePath"/> under <paramref name="destinationRoot"/>.</summary>
        void Extract(string archivePath, string destinationRoot, ToolchainArchiveFormat format);
    }
}
