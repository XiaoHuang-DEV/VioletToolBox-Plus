using System.Collections.Generic;
using System.Linq;
using VioletToolBox.Bridge;
using WpfApp1;
using Xunit;

namespace VioletToolBox.Tests;

public sealed class EdlProductBindingTests
{
    private static readonly string[] PackageIds = ["22039"];
    private static readonly string[] Xbl = ["xbl"];
    private static readonly string[] Abl = ["abl"];
    private static readonly string[] Tz = ["tz"];
    private static readonly string[] Hyp = ["hyp"];
    private static readonly string[] Keymaster = ["keymaster"];
    private static readonly string[] Devcfg = ["devcfg"];
    private static readonly IReadOnlyList<string> BootChain = new[] { "abl", "xbl", "tz", "hyp", "devcfg", "keymaster" };
    private static readonly IReadOnlyList<string> DataOnly = new[] { "userdata", "metadata", "cache" };

    private static void Verify(
        IReadOnlyList<string> partitions,
        IReadOnlyCollection<string> packageIds,
        bool deviceReadOk,
        string? deviceProject,
        string? expectedProduct,
        out bool humanResponsible)
    {
        WebUIBridge.VerifyEdlPackageProduct(partitions, packageIds, deviceReadOk, deviceProject, expectedProduct, out humanResponsible);
    }

    [Fact]
    public void DeviceReadFailureWithMatchingDeclarationPassesAsHumanResponsible()
    {
        Verify(Xbl, PackageIds, false, null, "22039", out var humanResponsible);

        Assert.True(humanResponsible);
    }

    [Fact]
    public void DeviceReadFailureWithoutDeclarationRejects()
    {
        var exception = Assert.Throws<InvalidOperationException>(() =>
            Verify(Abl, PackageIds, false, null, null, out _));

        Assert.Contains("无法确认机型", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void GenericPackageWithDeclarationPassesAsHumanResponsible()
    {
        // Generic Qualcomm package carries no Projectconfig; an explicit declaration anchors
        // the rescue flash when the device super is unreadable.
        Verify(Hyp, System.Array.Empty<string>(), false, null, "22039", out var humanResponsible);

        Assert.True(humanResponsible);
    }

    [Fact]
    public void GenericPackageWithoutDeclarationRejects()
    {
        var exception = Assert.Throws<InvalidOperationException>(() =>
            Verify(Tz, System.Array.Empty<string>(), false, null, null, out _));

        Assert.Contains("通用包缺少可核对项目号", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void PackageAndDeclarationMismatchRejects()
    {
        var exception = Assert.Throws<InvalidOperationException>(() =>
            Verify(Keymaster, PackageIds, false, null, "22040", out _));

        Assert.Contains("与包内项目号", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void PureDataPackageIsWaivedWithoutDeclaration()
    {
        Verify(DataOnly, System.Array.Empty<string>(), false, null, null, out var humanResponsible);

        Assert.False(humanResponsible);
    }

    [Fact]
    public void TierAMatchingPackageAndDevicePasses()
    {
        Verify(Xbl, PackageIds, true, "22039", null, out var humanResponsible);

        Assert.False(humanResponsible);
    }

    [Fact]
    public void TierAMismatchedPackageAndDeviceRejects()
    {
        Assert.Throws<InvalidOperationException>(() =>
            Verify(Abl, PackageIds, true, "22040", null, out _));
    }

    [Fact]
    public void DeclarationMismatchingDeviceRejects()
    {
        var exception = Assert.Throws<InvalidOperationException>(() =>
            Verify(Devcfg, System.Array.Empty<string>(), true, "22039", "22040", out _));

        Assert.Contains("与设备机型", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ReadableDeviceGenericPackageWithoutDeclarationRejects()
    {
        // Generic package carries no Projectconfig anchor: an explicit declaration is required
        // even when the device project code can be read.
        Assert.Throws<InvalidOperationException>(() =>
            Verify(Hyp, System.Array.Empty<string>(), true, "22039", null, out _));
    }

    [Fact]
    public void ReadableDeviceGenericPackageWithMatchingDeclarationPasses()
    {
        Verify(Keymaster, System.Array.Empty<string>(), true, "22039", "22039", out var humanResponsible);

        Assert.False(humanResponsible);
    }

    [Theory]
    [InlineData("abl")]
    [InlineData("xbl")]
    [InlineData("tz")]
    [InlineData("hyp")]
    [InlineData("devcfg")]
    [InlineData("keymaster")]
    public void EachBootChainPartitionRejectsOnMismatch(string partition)
    {
        var partitions = new List<string> { partition };
        Assert.Throws<InvalidOperationException>(() =>
            Verify(partitions, PackageIds, true, "22040", null, out _));
    }

    [Fact]
    public void BootChainDetectionCoversRequiredPartitions()
    {
        var targets = WebUIBridge.EdlBootChainTargets(BootChain).ToList();

        foreach (var partition in BootChain)
            Assert.Contains(partition, targets);
        Assert.True(WebUIBridge.EdlPackageRequiresProductBinding(BootChain));
        Assert.False(WebUIBridge.EdlPackageRequiresProductBinding(DataOnly));
    }

    [Fact]
    public void SlotSuffixDoesNotBypassBootChainDetection()
    {
        var partitions = new List<string> { "xbl_a", "abl_b" };
        Assert.True(WebUIBridge.EdlPackageRequiresProductBinding(partitions));
    }

    [Theory]
    [InlineData("boot")]
    [InlineData("init_boot")]
    [InlineData("vendor_boot")]
    [InlineData("dtbo")]
    [InlineData("vbmeta")]
    [InlineData("super")]
    public void SystemAndBootImagesRequireEdlProductBinding(string partition)
    {
        Assert.True(WebUIBridge.EdlPackageRequiresProductBinding(new[] { partition }));
        Assert.Throws<InvalidOperationException>(() =>
            Verify(new[] { partition }, System.Array.Empty<string>(), false, null, null, out _));
    }
}
