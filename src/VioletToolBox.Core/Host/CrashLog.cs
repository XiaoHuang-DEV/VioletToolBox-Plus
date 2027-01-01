using System;
using System.IO;

namespace VioletToolBox.Core.Host;

/// <summary>
/// Crash and start-up failure log. Kept out of the shells so both hosts write to the same file
/// under the user's local application data folder.
/// </summary>
public static class CrashLog
{
    private const string FolderName = "VioletToolBox";
    private const string FileName = "crash.log";

    /// <summary>Appends one entry. A write failure must never block the caller.</summary>
    public static void Write(string source, Exception ex)
    {
        ArgumentNullException.ThrowIfNull(ex);

        try
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                FolderName);
            Directory.CreateDirectory(dir);
            File.AppendAllText(
                Path.Combine(dir, FileName),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{source}] {ex}\n");
        }
        catch
        {
            // Logging must stay best-effort.
        }
    }
}