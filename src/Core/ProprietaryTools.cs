using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace VioletToolBox.Core
{
    /// <summary>
    /// Qualcomm tools the project has no redistribution grant for: fh_loader.exe and
    /// QSaharaServer.exe drive the EDL pipeline, Neko.exe and NDM.exe back the download
    /// zone. None of them ship with the repository or the installer, so the runtime
    /// probes for them and names the folder where a user-supplied copy belongs.
    /// </summary>
    internal static class ProprietaryTools
    {
        /// <summary>EDL pipeline binaries, expected under <c>Tools\</c>.</summary>
        public static readonly string[] Edl = { "fh_loader.exe", "QSaharaServer.exe" };

        /// <summary>Download-zone launchers, expected under <c>exe\</c> or the app root.</summary>
        public static readonly string[] Downloaders = { "Neko.exe", "NDM.exe" };

        /// <summary>Names from <paramref name="names"/> that are absent from <paramref name="directory"/>.</summary>
        public static string[] Missing(string directory, IEnumerable<string> names) =>
            names.Where(name => !File.Exists(Path.Combine(directory, name))).ToArray();

        /// <summary>Hint shown when EDL tools are missing from the resolved Tools folder.</summary>
        public static string EdlMissingMessage(string directory, IEnumerable<string> missing) =>
            $"本发布包不随附 {string.Join("、", missing)}（高通专有工具，未获再分发授权），请自行准备后放入 {directory}。";

        /// <summary>Hint shown when a download-zone launcher is not on disk.</summary>
        public static string DownloaderMissingMessage(string fileName, IEnumerable<string> candidates) =>
            $"未找到 {fileName}（高通专有下载器，本发布包不随附），请自行准备后放入程序目录的 exe\\ 子目录。已尝试：{string.Join("；", candidates)}";
    }
}
