using System.IO;

namespace VioletToolBox.Core.Platform
{
    /// <summary>
    /// Per-user directories that hold runtime-supplied tools. The provisioner cache
    /// stores downloaded artifacts under <c>toolchain/&lt;artifactId&gt;</c>; the
    /// <c>local</c> drop-in folder sits next to them so users can supply self-built
    /// binaries (kptools, magiskboot) without touching the signed application bundle.
    /// </summary>
    public static class ToolchainPaths
    {
        /// <summary>Per-user root for provisioned runtime tools, shared by every provisioner.</summary>
        public static string CacheRoot => ToolchainProvisioner.DefaultCacheRoot();

        /// <summary>User drop-in folder probed for self-built tools right after the application folder.</summary>
        public static string LocalToolsDirectory => Path.Combine(CacheRoot, "local");
    }
}
