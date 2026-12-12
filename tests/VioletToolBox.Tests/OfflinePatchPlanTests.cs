using System;
using VioletToolBox.Patch;
using Xunit;

namespace VioletToolBox.Tests;

public sealed class OfflinePatchPlanTests
{
    [Fact]
    public void EightMegabyteImageIsInitBootOtherwiseBoot()
    {
        Assert.Equal("init_boot", OfflinePatchPlan.ResolvePartition("Alpha", OfflinePatchPlan.InitBootSizeBytes));
        Assert.Equal("boot", OfflinePatchPlan.ResolvePartition("Alpha", OfflinePatchPlan.InitBootSizeBytes + 1));
        Assert.Equal("init_boot", OfflinePatchPlan.ResolvePartition("KernelSU LKM", OfflinePatchPlan.InitBootSizeBytes));
    }

    [Theory]
    [InlineData("APatch")]
    [InlineData("FolkPatch")]
    public void KernelPatchAlwaysTargetsBoot(string scheme)
    {
        Assert.Equal("boot", OfflinePatchPlan.ResolvePartition(scheme, OfflinePatchPlan.InitBootSizeBytes));
    }

    [Fact]
    public void OutputImageNameCarriesPartition()
    {
        Assert.Equal("boot_patched.img", OfflinePatchPlan.OutputImageName("boot"));
        Assert.Equal("init_boot_patched.img", OfflinePatchPlan.OutputImageName("init_boot"));
    }

    [Fact]
    public void KptoolsPatchArgsDifferForFolkPatchSuperKey()
    {
        var apatch = OfflinePatchPlan.KptoolsPatchArgs("APatch");
        var folk = OfflinePatchPlan.KptoolsPatchArgs("FolkPatch");
        Assert.DoesNotContain("-S", apatch);
        Assert.Contains("-S \"su\"", folk);
        Assert.Contains("-p", folk);
    }

    [Fact]
    public void KsudArgsEmbedKmiAndPaths()
    {
        var args = OfflinePatchPlan.KsudBootPatchArgs("C:/boot.img", "C:/mod.ko", "android14-6.1", "C:/out", "boot_patched.img");
        Assert.Contains("boot-patch", args);
        Assert.Contains("--kmi \"android14-6.1\"", args);
        Assert.Contains("--out-name \"boot_patched.img\"", args);
    }

    [Fact]
    public void KsudArgsRejectInvalidKmi()
    {
        Assert.Throws<InvalidOperationException>(
            () => OfflinePatchPlan.KsudBootPatchArgs("b.img", "m.ko", "android14", "o", "out.img"));
    }

    [Fact]
    public void ArtifactMissingThrows()
    {
        Assert.Throws<FileNotFoundException>(
            () => OfflinePatchPlan.ValidateArtifact("C:/out/boot_patched.img", _ => false, _ => 1L));
    }

    [Fact]
    public void ArtifactEmptyThrows()
    {
        Assert.Throws<FileNotFoundException>(
            () => OfflinePatchPlan.ValidateArtifact("C:/out/boot_patched.img", _ => true, _ => 0L));
    }

    [Fact]
    public void ArtifactPresentAndNonEmptyPasses()
    {
        OfflinePatchPlan.ValidateArtifact("C:/out/boot_patched.img", _ => true, _ => 4096L);
    }
}
