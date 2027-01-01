namespace VioletToolBox.Core.Platform
{
    /// <summary>Compressed container format a runtime toolchain archive uses.</summary>
    public enum ToolchainArchiveFormat
    {
        /// <summary>Plain ZIP container (for example the Android platform-tools darwin archive).</summary>
        Zip,

        /// <summary>gzip-compressed tarball (for example the scrcpy macOS release archive).</summary>
        TarGz,

        /// <summary>Single raw executable with no wrapping archive.</summary>
        Raw,
    }

    /// <summary>
    /// One downloadable variant for a given runtime architecture: the HTTPS
    /// location, the optional pinned SHA-256 digest and where that digest came from.
    /// </summary>
    public sealed record ToolchainArtifactSource(
        Uri DownloadUri,
        string? Sha256,
        string? DigestSource)
    {
        /// <summary>True when a fixed SHA-256 digest is registered for verification.</summary>
        public bool HasDigest => !string.IsNullOrWhiteSpace(Sha256);
    }

    /// <summary>
    /// Declarative description of one provisioned runtime tool: the per-architecture
    /// download sources, how the archive is laid out, and the license obligations
    /// attached to redistributing it.
    /// </summary>
    public sealed record ToolchainArtifact(
        string Id,
        string DisplayName,
        ToolchainArtifactSource? Arm64,
        ToolchainArtifactSource? X64,
        ToolchainArchiveFormat Format,
        IReadOnlyList<string> LogicalNames,
        IReadOnlyDictionary<string, string> EntryByLogicalName,
        string License,
        string LicenseNote,
        string? SourceRepository)
    {
        /// <summary>The source registered for the current process architecture, or null.</summary>
        public ToolchainArtifactSource? SourceForCurrentArch =>
            PlatformInfo.RuntimeArchitecture == "x64" ? X64 : Arm64;

        /// <summary>True when a download address is registered for the current architecture.</summary>
        public bool HasDownloadSource => SourceForCurrentArch is not null;
    }
}
