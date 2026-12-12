using System;
using System.IO;
using System.Linq;

namespace WpfApp1.Ouga;

/// <summary>
/// Tracks the per-package Super pre-merge marker for after-sales scattered packages
/// (OUGA-13). Without a `violet` marker the package has not been pre-merged yet; a
/// successful merge writes the marker so the flash path skips a redundant lpmake pass.
/// The marker only records that this directory was merged; it never replaces a
/// correctness check on the produced super.img.
/// </summary>
public static class AfterSalesSuperMarker
{
    public const string MarkerFileName = ".violet_super_merged";

    public static string MarkerPath(string packageDir)
        => Path.Combine(packageDir, MarkerFileName);

    public static bool IsMarked(string packageDir)
        => File.Exists(MarkerPath(packageDir));

    public static void MarkMerged(string packageDir)
    {
        Directory.CreateDirectory(packageDir);
        File.WriteAllText(MarkerPath(packageDir), DateTimeOffset.UtcNow.ToString("O"));
    }

    /// <summary>Locates the super_def*.json definition used as the lpmake input.</summary>
    public static string? FindSuperDef(string packageDir)
    {
        if (string.IsNullOrWhiteSpace(packageDir) || !Directory.Exists(packageDir))
            return null;

        return Directory.EnumerateFiles(packageDir, "super_def*.json", SearchOption.AllDirectories)
            .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
    }
}
