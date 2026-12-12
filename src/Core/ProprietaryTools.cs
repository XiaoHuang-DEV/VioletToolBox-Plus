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

        /// <summary>
        /// User-facing hint when the EDL pipeline components are absent. File names and
        /// folders stay out of the text; the packaging docs carry the placement guide.
        /// </summary>
        public static string EdlMissingMessage() =>
            "缺少刷写组件，请按提示放置后重试。";

        /// <summary>User-facing hint when a download-zone launcher is absent.</summary>
        public static string DownloaderMissingMessage() =>
            "缺少下载组件，请按提示放置后重试。";
    }
}
