using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace WpfApp1.Ouga;

/// <summary>
/// Result of resolving FastbootD repair key partitions from a same-version full
/// package directory or an explicit image map (OUGA-05).
/// </summary>
public sealed record FixFastbootDResolution(
    OugaPlatform Platform,
    IReadOnlyList<FixFastbootDImage> Resolved,
    IReadOnlyList<string> Missing);

public sealed record FixFastbootDImage(string Partition, string FilePath);

/// <summary>
/// Pure resolver for the independent "repair FastbootD bootloader" entry. The device
/// side (wait for bootloader, flash the model's real slot layout, reboot fastboot) lives
/// in the bridge; this type only matches the repair images and reports what is missing,
/// so the gate can be tested without hardware.
///
/// The list mirrors upstream `oujiaflash.cs`: super is intentionally absent because it
/// is slotless and belongs to the separate super repair path, not the FBD boot repair.
/// Qualcomm key partitions: boot, dtbo, init_boot, modem, recovery, vbmeta,
/// vbmeta_system, vbmeta_vendor, vendor_boot.
/// MediaTek key partitions: boot, dtbo, init_boot, lk, vbmeta, vbmeta_system,
/// vbmeta_vendor, vendor_boot.
/// Platform is inferred from the presence of an lk image rather than guessed.
/// </summary>
public static class FixFastbootDImageResolver
{
    private static readonly string[] QualcommRequired =
        { "boot", "dtbo", "init_boot", "modem", "recovery", "vbmeta", "vbmeta_system", "vbmeta_vendor", "vendor_boot" };

    private static readonly string[] MediaTekRequired =
        { "boot", "dtbo", "init_boot", "lk", "vbmeta", "vbmeta_system", "vbmeta_vendor", "vendor_boot" };

    private static readonly string[] CoreRequired = { "boot", "vbmeta" };

    public static IReadOnlyList<string> RequiredPartitions(OugaPlatform platform)
        => platform == OugaPlatform.MediaTek ? MediaTekRequired : QualcommRequired;

    /// <summary>
    /// Partitions without which the repair must not start. Other entries in the platform
    /// list are optional in upstream packages and are skipped with a warning when absent.
    /// </summary>
    public static IReadOnlyList<string> CorePartitions => CoreRequired;

    /// <summary>
    /// Resolves repair images from a directory scan. An explicit image map (partition
    /// -> absolute path) overrides the scan for the listed partitions.
    /// </summary>
    public static FixFastbootDResolution Resolve(
        string packageDir,
        IReadOnlyDictionary<string, string>? explicitImages = null)
    {
        var candidates = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(packageDir) && Directory.Exists(packageDir))
        {
            foreach (var file in Directory.EnumerateFiles(packageDir, "*.*", SearchOption.AllDirectories))
            {
                if (!AfterSalesImageCatalog.IsImageFile(file)) continue;
                var stem = Path.GetFileNameWithoutExtension(file);
                candidates.TryAdd(stem, file);
            }
        }

        if (explicitImages != null)
        {
            foreach (var (partition, path) in explicitImages)
            {
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                    throw new InvalidOperationException($"修复 FastbootD 镜像不存在: {partition} -> {path}");
                candidates[partition] = Path.GetFullPath(path);
            }
        }

        var platform = candidates.Keys.Any(k => k.Equals("lk", StringComparison.OrdinalIgnoreCase))
            ? OugaPlatform.MediaTek
            : OugaPlatform.Qualcomm;

        var required = RequiredPartitions(platform);
        var resolved = new List<FixFastbootDImage>();
        var missing = new List<string>();

        foreach (var partition in required)
        {
            if (candidates.TryGetValue(partition, out var file))
                resolved.Add(new FixFastbootDImage(partition, file));
            else
                missing.Add(partition);
        }

        return new FixFastbootDResolution(platform, resolved, missing);
    }
}
