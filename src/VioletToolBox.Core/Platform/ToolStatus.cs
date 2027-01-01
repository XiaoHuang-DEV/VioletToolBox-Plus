using System;

namespace VioletToolBox.Core.Platform
{
    /// <summary>
    /// Availability snapshot of one logical tool for the bridge status endpoint:
    /// whether the binary resolves, where it came from, the structured missing
    /// reason and the repair guidance shown to the caller.
    /// </summary>
    public sealed record ToolStatus(
        string Name,
        bool Available,
        string? ResolvedPath,
        string? Source,
        string? MissingReason,
        string Hint,
        bool Provisionable);

    /// <summary>Builds the ordered status snapshot across the full tool catalog.</summary>
    public static class ToolStatusCatalog
    {
        /// <summary>
        /// Resolves every registered tool; <paramref name="baseDirectory"/> overrides the app
        /// root and <paramref name="localToolsDirectory"/> overrides the user drop-in folder
        /// for tests; <paramref name="cacheRoot"/> overrides the provisioner cache folder so tests
        /// never depend on the per-user cache installed on the machine. <c>Provisionable</c> is
        /// false on Windows, where the installer ships the tools, and for entries without an
        /// upstream macOS download source.
        /// </summary>
        /// <param name="resolver">
        /// Optional resolution hook. The bridge supplies a short-TTL cached resolver so a burst
        /// of status calls does not re-probe the filesystem for every tool; when null the
        /// resolver runs directly, preserving the original stat-on-each-call behavior used by
        /// the tests.
        /// </param>
        public static IReadOnlyList<ToolStatus> Build(
            string? baseDirectory = null,
            string? localToolsDirectory = null,
            string? cacheRoot = null,
            Func<string, ToolResolution>? resolver = null)
        {
            var local = string.IsNullOrWhiteSpace(localToolsDirectory)
                ? ToolchainPaths.LocalToolsDirectory
                : localToolsDirectory!;
            var list = new List<ToolStatus>(ToolNames.All.Count);
            foreach (var name in ToolNames.All)
            {
                var resolution = resolver is not null
                    ? resolver(name)
                    : ToolResolver.Resolve(name, baseDirectory, local, cacheRoot);
                var artifact = ToolchainCatalog.FindByLogicalName(name);
                list.Add(new ToolStatus(
                    name,
                    resolution.Found,
                    resolution.FullPath,
                    resolution.Source,
                    resolution.MissingReason,
                    ToolchainCatalog.MissingToolHint(name, local),
                    !PlatformInfo.IsWindows && artifact is not null && artifact.HasDownloadSource));
            }

            return list;
        }
    }
}
