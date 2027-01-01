using System;
using System.IO;

namespace VioletToolBox.Core.Platform
{
    /// <summary>
    /// Single source for OS-agnostic platform facts: running OS, executable suffix,
    /// application root and the per-user local data root. Business code must not
    /// branch on OS itself; read the flags here instead.
    /// </summary>
    public static class PlatformInfo
    {
        static PlatformInfo()
        {
            IsWindows = OperatingSystem.IsWindows();
            IsMacOS = OperatingSystem.IsMacOS();
            IsLinux = OperatingSystem.IsLinux();
        }

        /// <summary>True when the process runs on Windows.</summary>
        public static bool IsWindows { get; }

        /// <summary>True when the process runs on macOS.</summary>
        public static bool IsMacOS { get; }

        /// <summary>True when the process runs on Linux.</summary>
        public static bool IsLinux { get; }

        /// <summary>
        /// True when EDL runs through the built-in libusb/Sahara/Firehose transport
        /// instead of the proprietary Windows tools (fh_loader, QSaharaServer).
        /// </summary>
        public static bool UseNativeEdlTransport => !IsWindows;

        /// <summary>Executable file name suffix: ".exe" on Windows, empty elsewhere.</summary>
        public static string ExecutableSuffix => IsWindows ? ".exe" : string.Empty;

        /// <summary>Current process architecture: "x64" or "arm64"; other runtimes report "arm64".</summary>
        public static string RuntimeArchitecture =>
        System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture ==
        System.Runtime.InteropServices.Architecture.X64
            ? "x64"
            : "arm64";

        /// <summary>Directory the application executable was loaded from, without a trailing separator.</summary>
        public static string ApplicationRootDirectory =>
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppContext.BaseDirectory));

        /// <summary>
        /// Per-user local data root. Windows uses LocalApplicationData; macOS uses
        /// ~/Library/Application Support; Linux follows XDG_DATA_HOME and falls back
        /// to ~/.local/share.
        /// </summary>
        public static string LocalDataDirectory
        {
            get
            {
                if (IsWindows)
                {
                    return Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                }

                if (IsMacOS)
                {
                    return Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                        "Library", "Application Support");
                }

                var xdgDataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
                if (!string.IsNullOrWhiteSpace(xdgDataHome))
                {
                    return xdgDataHome;
                }

                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    ".local", "share");
            }
        }

        /// <summary>Combines the application root with one or more relative segments.</summary>
        public static string CombineRoot(params string[] segments)
        {
            var parts = new string[segments.Length + 1];
            parts[0] = ApplicationRootDirectory;
            Array.Copy(segments, 0, parts, 1, segments.Length);
            return Path.Combine(parts);
        }

        /// <summary>Applies the platform executable suffix to a bare tool name.</summary>
        public static string ToolFileName(string logicalName) => logicalName + ExecutableSuffix;
    }
}
