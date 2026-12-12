using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using WpfApp1.Ouga;
using Xunit;

namespace VioletToolBox.Tests;

public sealed class FixFastbootDImageResolverTests
{
    private static readonly byte[] ImagePlaceholder = [1];

    private static string ScratchDir() => Path.Combine(Path.GetTempPath(), $"ouga_fbd_{Guid.NewGuid():N}");

    private static readonly string[] QualcommImages =
        { "boot.img", "dtbo.img", "init_boot.img", "modem.img", "recovery.img", "vbmeta.img", "vbmeta_system.img", "vbmeta_vendor.img", "vendor_boot.img" };

    private static readonly string[] MediaTekImages =
        { "boot.img", "dtbo.img", "init_boot.img", "lk.img", "vbmeta.img", "vbmeta_system.img", "vbmeta_vendor.img", "vendor_boot.img" };

    private static readonly string[] CorePartitions = { "boot", "vbmeta" };

    [Fact]
    public void QualcommPackageResolvesAllRequiredPartitions()
    {
        var dir = ScratchDir();
        Directory.CreateDirectory(dir);
        foreach (var name in QualcommImages)
            File.WriteAllBytes(Path.Combine(dir, name), ImagePlaceholder);

        var result = FixFastbootDImageResolver.Resolve(dir);
        Assert.Equal(OugaPlatform.Qualcomm, result.Platform);
        Assert.Empty(result.Missing);
        Assert.Equal(QualcommImages.Length, result.Resolved.Count);
        Directory.Delete(dir, true);
    }

    [Fact]
    public void PresenceOfLkDetectsMediaTekAndAddsLkRequirement()
    {
        var dir = ScratchDir();
        Directory.CreateDirectory(dir);
        foreach (var name in MediaTekImages)
            File.WriteAllBytes(Path.Combine(dir, name), ImagePlaceholder);

        var result = FixFastbootDImageResolver.Resolve(dir);
        Assert.Equal(OugaPlatform.MediaTek, result.Platform);
        Assert.Empty(result.Missing);
        Assert.Contains(result.Resolved, r => r.Partition == "lk");
        Directory.Delete(dir, true);
    }

    [Fact]
    public void SuperIsNotPartOfTheFbdRepairSet()
    {
        var dir = ScratchDir();
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "super.img"), ImagePlaceholder);

        var result = FixFastbootDImageResolver.Resolve(dir);
        Assert.DoesNotContain(result.Resolved, r => r.Partition == "super");
        Assert.DoesNotContain("super", result.Missing);
        Directory.Delete(dir, true);
    }

    [Fact]
    public void MissingRequiredPartitionIsReportedNotSilentlyResolved()
    {
        var dir = ScratchDir();
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "boot.img"), [1]);

        var result = FixFastbootDImageResolver.Resolve(dir);
        Assert.Contains("vendor_boot", result.Missing);
        Assert.Contains("dtbo", result.Missing);
        Assert.Contains("vbmeta", result.Missing);
        Assert.DoesNotContain("super", result.Missing);
        Directory.Delete(dir, true);
    }

    [Fact]
    public void CorePartitionsRequireBootAndVbmeta()
    {
        Assert.Equal(CorePartitions, FixFastbootDImageResolver.CorePartitions);
    }

    [Fact]
    public void ExplicitImageMapOverridesDirectoryScan()
    {
        var img = Path.Combine(ScratchDir(), "boot.img");
        Directory.CreateDirectory(Path.GetDirectoryName(img)!);
        File.WriteAllBytes(img, [1]);
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["boot"] = img };

        var result = FixFastbootDImageResolver.Resolve(string.Empty, map);
        Assert.Contains(result.Resolved, r => r.Partition == "boot");
        Assert.DoesNotContain(result.Resolved, r => r.Partition == "vendor_boot");
        File.Delete(img);
    }
}
