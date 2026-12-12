using System;
using System.Globalization;

namespace VioletToolBox.Core
{
    /// <summary>
    /// Names the on-device capture and the local copy. Both derive from one timestamp
    /// so a screenshot on the phone can be matched to the file on disk, and the fixed
    /// prefixes keep clean-up limited to files this app created.
    /// </summary>
    internal static class ScreenshotPath
    {
        public const string DeviceDirectory = "/sdcard";
        public const string RemotePrefix = "VioletToolBox-shot-";
        public const string LocalPrefix = "screenshot-";
        public const string Extension = ".png";

        public static string Remote(DateTime now)
        {
            return DeviceDirectory + "/" + RemotePrefix + Stamp(now) + Extension;
        }

        public static string LocalFileName(DateTime now)
        {
            return LocalPrefix + Stamp(now) + Extension;
        }

        private static string Stamp(DateTime now)
        {
            return now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        }
    }
}
