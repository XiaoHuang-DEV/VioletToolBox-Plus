using System;
using System.IO;

namespace VioletToolBox.Core
{
    /// <summary>
    /// Single root for large generated files (firmware, backups, logs).
    /// Override with VIOLET_WORKSPACE to keep data off the system drive.
    /// </summary>
    internal static class WorkspacePaths
    {
        public static string Root
        {
            get
            {
                var configured = Environment.GetEnvironmentVariable("VIOLET_WORKSPACE");
                var root = string.IsNullOrWhiteSpace(configured)
                    ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "VioletToolBox", "Workspace")
                    : Path.GetFullPath(configured);
                Directory.CreateDirectory(root);
                return root;
            }
        }

        public static string Combine(string child)
        {
            var path = Path.Combine(Root, child);
            Directory.CreateDirectory(path);
            return path;
        }
    }
}
