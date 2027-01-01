using System.Collections.Generic;
using VioletToolBox.Bridge;
using WpfApp1;
using Xunit;

namespace VioletToolBox.Tests;

/// <summary>
/// Fail-closed product binding gate for Ouga whole-ROM flash. The seam takes the parsed
/// getvar result rather than spawning a process; device behavior is not fabricated here.
/// A rejection from these guards means the handler must stop before reaching any flash
/// command (the call site invokes them ahead of the flash loop).
/// </summary>
public sealed class OugaProductBindingTests
{
    private static readonly List<string> BootloaderPackage = new() { "abl", "xbl", "tz", "bootloader" };
    private static readonly List<string> BootChainPackage = new() { "boot", "init_boot", "vendor_boot", "dtbo", "vbmeta", "super" };
    private static readonly List<string> DataOnlyPackage = new() { "userdata", "metadata", "cache" };

    [Fact]
    public void BootloaderPackage_MismatchedProduct_Rejected()
    {
        Assert.Throws<InvalidOperationException>(() =>
            WebUIBridge.VerifyOugaProductBinding(BootloaderPackage, "Casablanca", true, "product: other-device"));
    }

    [Fact]
    public void BootloaderPackage_EmptyExpectedProduct_Rejected()
    {
        Assert.Throws<InvalidOperationException>(() =>
            WebUIBridge.VerifyOugaProductBinding(BootloaderPackage, "", true, "product: Casablanca"));
        Assert.Throws<InvalidOperationException>(() =>
            WebUIBridge.ValidateOugaExpectedProduct(BootloaderPackage, null));
    }

    [Theory]
    [InlineData("bad product!")]
    [InlineData("has space")]
    [InlineData("x@y")]
    public void BootloaderPackage_InvalidExpectedProduct_Rejected(string invalid)
    {
        Assert.Throws<InvalidOperationException>(() =>
            WebUIBridge.ValidateOugaExpectedProduct(BootloaderPackage, invalid));
        Assert.Throws<InvalidOperationException>(() =>
            WebUIBridge.VerifyOugaProductBinding(BootloaderPackage, invalid, true, "product: Casablanca"));
    }

    [Fact]
    public void GetvarCommandFailed_Rejected()
    {
        Assert.Throws<InvalidOperationException>(() =>
            WebUIBridge.VerifyOugaProductBinding(BootloaderPackage, "Casablanca", false, ""));
    }

    [Fact]
    public void UnknownDeviceProduct_Rejected()
    {
        Assert.Throws<InvalidOperationException>(() =>
            WebUIBridge.VerifyOugaProductBinding(BootloaderPackage, "Casablanca", true, "(product: )"));
        Assert.Throws<InvalidOperationException>(() =>
            WebUIBridge.VerifyOugaProductBinding(BootloaderPackage, "Casablanca", true, "getvar:product not found"));
    }

    [Fact]
    public void MatchingProduct_Passes()
    {
        WebUIBridge.VerifyOugaProductBinding(BootloaderPackage, "Casablanca", true, "product: Casablanca");
    }

    [Fact]
    public void BootloaderPackage_MissingField_RejectedAtPreDeviceCheck()
    {
        Assert.Throws<InvalidOperationException>(() =>
            WebUIBridge.ValidateOugaExpectedProduct(BootloaderPackage, ""));
    }

    [Theory]
    [InlineData("Casablanca", "casablanca")]
    [InlineData("casablanca", "Casablanca")]
    [InlineData("CPH2651", "cph2651")]
    public void CaseInsensitiveVariant_Passes(string expected, string device)
    {
        var raw = $"product: {device}";
        WebUIBridge.VerifyOugaProductBinding(BootloaderPackage, expected, true, raw);
    }

    [Fact]
    public void DataOnlyPackage_IsExemptWithoutExpectedProduct()
    {
        // No boot-chain partition: product binding is waived by design; an absent field must
        // not reject the data-only package.
        WebUIBridge.ValidateOugaExpectedProduct(DataOnlyPackage, null);
        WebUIBridge.VerifyOugaProductBinding(DataOnlyPackage, null, true, "product: whatever");
    }

    [Theory]
    [InlineData("boot")]
    [InlineData("init_boot")]
    [InlineData("vendor_boot")]
    [InlineData("dtbo")]
    [InlineData("vbmeta")]
    [InlineData("vbmeta_system")]
    [InlineData("vbmeta_vendor")]
    [InlineData("super")]
    [InlineData("modem")]
    [InlineData("recovery")]
    public void BootChainAndSystemImages_RequireProductBinding(string partition)
    {
        var package = new List<string> { partition };
        Assert.True(WebUIBridge.OugaPackageRequiresProductBinding(package));
        Assert.Throws<InvalidOperationException>(() =>
            WebUIBridge.ValidateOugaExpectedProduct(package, null));
        Assert.Throws<InvalidOperationException>(() =>
            WebUIBridge.VerifyOugaProductBinding(package, null, true, "product: whatever"));
    }

    [Fact]
    public void BootChainPackage_WithoutExpectedProduct_RejectedAtPreDeviceCheck()
    {
        Assert.Throws<InvalidOperationException>(() =>
            WebUIBridge.ValidateOugaExpectedProduct(BootChainPackage, ""));
    }

    [Fact]
    public void SlotSuffix_BootloaderPartition_StillRequiresBinding()
    {
        var slotSuffixed = new List<string> { "abl_a", "xbl_b" };
        Assert.True(WebUIBridge.OugaPackageRequiresProductBinding(slotSuffixed));
        Assert.Throws<InvalidOperationException>(() =>
            WebUIBridge.ValidateOugaExpectedProduct(slotSuffixed, null));
    }

    private static readonly Dictionary<string, ulong> EmptyCapacities = new();
    private static readonly Dictionary<string, ulong> WithCapacities = new()
    {
        ["super"] = 2UL * 1024 * 1024 * 1024,
        ["abl"] = 64UL * 1024 * 1024,
    };

    [Fact]
    public void EmptyCapacityTable_BootTarget_Rejected()
    {
        Assert.Throws<InvalidOperationException>(() =>
            WebUIBridge.ValidateOugaCapacityTable(BootloaderPackage, EmptyCapacities));
    }

    [Fact]
    public void EmptyCapacityTable_DataOnlyTarget_IsWaivedExplicitly()
    {
        // Data-only package: the gate must not reject; the caller logs the waived scope.
        WebUIBridge.ValidateOugaCapacityTable(DataOnlyPackage, EmptyCapacities);
    }

    [Fact]
    public void PopulatedCapacityTable_DoesNotReject()
    {
        WebUIBridge.ValidateOugaCapacityTable(BootloaderPackage, WithCapacities);
    }

    [Fact]
    public void EmptyCapacityTable_Persist_IsSkipped_NotInFlashTargets()
    {
        var package = new List<(string Name, ulong ImageSize)>
        {
            ("persist", 4096UL),
            ("userdata", 2UL * 1024 * 1024 * 1024),
        };
        var evaluation = WholeRomPolicy.Evaluate(package, EmptyCapacities);
        Assert.Contains("persist", evaluation.SkippedPartitions, StringComparer.OrdinalIgnoreCase);

        // The skip list is applied before the remaining targets reach the capacity gate,
        // so persist must not survive into the flash list that the bridge iterates over.
        var remaining = package.Select(p => p.Name)
            .Where(n => !evaluation.SkippedPartitions.Contains(n, StringComparer.OrdinalIgnoreCase))
            .ToList();
        Assert.DoesNotContain("persist", remaining, StringComparer.OrdinalIgnoreCase);
        WebUIBridge.ValidateOugaCapacityTable(remaining, EmptyCapacities);
    }

    [Fact]
    public void EmptyCapacityTable_SuperTarget_IsRejected()
    {
        Assert.Throws<InvalidOperationException>(() =>
            WebUIBridge.ValidateOugaCapacityTable(new List<string> { "super" }, EmptyCapacities));
    }

    [Fact]
    public void EmptyCapacityTable_PersistOnly_LeavesNoFlashTarget()
    {
        var package = new List<(string Name, ulong ImageSize)> { ("persist", 4096UL) };
        var evaluation = WholeRomPolicy.Evaluate(package, EmptyCapacities);
        Assert.Contains("persist", evaluation.SkippedPartitions, StringComparer.OrdinalIgnoreCase);

        var remaining = package.Select(p => p.Name)
            .Where(n => !evaluation.SkippedPartitions.Contains(n, StringComparer.OrdinalIgnoreCase))
            .ToList();
        Assert.Empty(remaining);
    }

    [Fact]
    public void EmptyCapacityTable_ProtectedPartitionLeak_IsRejected()
    {
        // Defense-in-depth: if a protected partition somehow survives the skip filter,
        // the empty-table gate rejects it instead of flashing it.
        Assert.Throws<InvalidOperationException>(() =>
            WebUIBridge.ValidateOugaCapacityTable(new List<string> { "persist" }, EmptyCapacities));
    }
}
