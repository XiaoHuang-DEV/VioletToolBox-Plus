using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace WpfApp1.Ouga;

/// <summary>
/// One resolved partition image inside an after-sales scattered package.
/// </summary>
public sealed record AfterSalesImageEntry(string Partition, string FilePath, long Size, string RelativeDir);

/// <summary>
/// Pure directory-hierarchy parser for OPPO/OnePlus after-sales scattered packages
/// (OUGA-14). The bridge performs the disk enumeration and hands absolute paths in;
/// this type only filters, ranks and deduplicates so the rules are unit-testable
/// without touching the filesystem.
///
/// Preferred scan roots: IMAGES/, RADIO/, then the special my_* / oplus_engineering
/// carrier subdirectories; everything falls back to the package root. Config files
/// (super_def*.json, *.xml, *.txt, ProFile.xml) and the merge marker are auxiliary and
/// never reported as partitions.
/// </summary>
public static class AfterSalesImageCatalog
{
    private static readonly string[] PreferredSubDirectories =
    {
        "IMAGES",
        "RADIO",
        "my_bigball",
        "my_carrier",
        "my_engineering",
        "my_heytap",
        "my_manifest",
        "my_preload",
        "my_product",
        "my_region",
        "my_stock",
        "oplus_engineering",
        "META"
    };

    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".img", ".bin", ".raw"
    };

    public static bool IsImageFile(string fileName)
    {
        var ext = Path.GetExtension(fileName);
        return !string.IsNullOrEmpty(ext) && ImageExtensions.Contains(ext);
    }

    /// <summary>
    /// Config / metadata entries that must not be selected as flashable partitions.
    /// </summary>
    public static bool IsNonImageAuxiliary(string fileName)
    {
        if (fileName.StartsWith("super_def", StringComparison.OrdinalIgnoreCase)) return true;
        var ext = Path.GetExtension(fileName);
        return ext.Equals(".xml", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".txt", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".json", StringComparison.OrdinalIgnoreCase)
            || fileName.Equals(".violet_super_merged", StringComparison.OrdinalIgnoreCase)
            || fileName.Equals("ProFile.xml", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Lower rank wins when the same partition appears in several directories.</summary>
    public static int PreferenceRank(string relativeDir)
    {
        var segments = (relativeDir ?? string.Empty)
            .Replace('\\', '/')
            .Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < segments.Length; i++)
        {
            var index = Array.FindIndex(PreferredSubDirectories,
                d => d.Equals(segments[i], StringComparison.OrdinalIgnoreCase));
            if (index >= 0) return index;
        }
        return int.MaxValue;
    }

    /// <summary>
    /// Collects partition images under <paramref name="rootDir"/> from the supplied
    /// absolute file list. The same partition stem keeps the best-preferred copy;
    /// ties keep the first encountered candidate.
    /// </summary>
    public static IReadOnlyList<AfterSalesImageEntry> Collect(string rootDir, IEnumerable<string> absoluteFiles)
    {
        ArgumentNullException.ThrowIfNull(absoluteFiles);
        var root = string.IsNullOrWhiteSpace(rootDir) ? string.Empty : Path.GetFullPath(rootDir);

        var best = new Dictionary<string, AfterSalesImageEntry>(StringComparer.OrdinalIgnoreCase);
        var rank = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var file in absoluteFiles)
        {
            if (string.IsNullOrWhiteSpace(file)) continue;
            if (!IsImageFile(file) || IsNonImageAuxiliary(Path.GetFileName(file))) continue;

            var fileName = Path.GetFileName(file);
            var partition = Path.GetFileNameWithoutExtension(file);
            if (string.IsNullOrWhiteSpace(partition)) continue;

            var normalizedRoot = root.TrimEnd('\\', '/');
            var relative = normalizedRoot.Length > 0 &&
                           file.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase)
                ? file[(normalizedRoot.Length + 1)..]
                : file;
            var relativeDir = Path.GetDirectoryName(relative) ?? string.Empty;

            var entry = new AfterSalesImageEntry(partition, file, SafeLength(file), relativeDir);
            var entryRank = PreferenceRank(relativeDir);
            if (!best.TryGetValue(partition, out var existing) || entryRank < rank[partition])
            {
                best[partition] = entry;
                rank[partition] = entryRank;
            }
        }

        return best.Values.OrderBy(e => e.Partition, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static long SafeLength(string path)
    {
        try { return new FileInfo(path).Length; } catch { return 0; }
    }
}
