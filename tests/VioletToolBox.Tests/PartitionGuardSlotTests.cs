using System;
using System.IO;
using VioletToolBox.Bridge;
using WpfApp1;
using Xunit;

namespace VioletToolBox.Tests;

/// <summary>
/// Slot-suffix normalization for the partition write/erase guards, and the unconditional
/// zero-length image rejection in <see cref="BridgePathPolicy.EnsureRegularFile"/>. The guards
/// compare against base partition names only; critical/data rules are not relaxed by the
/// normalization.
/// </summary>
public sealed class PartitionGuardSlotTests
{
    // ── 7-11 write guard: slot suffix stripped before set lookup ────────────

    [Theory]
    [InlineData("boot_a")]
    [InlineData("recovery_b")]
    public void WriteSlotSuffixedBootPartition_PassesGuard(string partition)
    {
        // Boot/recovery are write-confirm group: the guard itself passes; the caller's
        // FLASH-BOOT confirmation is still required separately.
        WebUIBridge.GuardPartitionWrite(partition);
    }

    [Theory]
    [InlineData("super_a")]
    [InlineData("abl_b")]
    [InlineData("xbl_a")]
    public void WriteSlotSuffixedCriticalPartition_Rejected(string partition)
    {
        Assert.Throws<InvalidOperationException>(() => WebUIBridge.GuardPartitionWrite(partition));
    }

    [Fact]
    public void WriteSlotSuffixedDataStatePartition_Rejected()
    {
        // userdata is a confirm-required data/state partition: mirror overwrite is blocked.
        Assert.Throws<InvalidOperationException>(() => WebUIBridge.GuardPartitionWrite("userdata_a"));
    }

    // ── 7-11 erase guard: slot suffix stripped before set lookup ───────────

    [Theory]
    [InlineData("persist_b")]
    [InlineData("boot_a")]
    public void EraseSlotSuffixedProtectedPartition_Rejected(string partition)
    {
        Assert.Throws<InvalidOperationException>(() => WebUIBridge.GuardPartitionErase(partition));
    }

    [Fact]
    public void EraseSlotSuffixedDataPartition_PassesGuard()
    {
        WebUIBridge.GuardPartitionErase("userdata_b");
    }

    [Fact]
    public void EraseSlotSuffixedCriticalPartition_Rejected()
    {
        Assert.Throws<InvalidOperationException>(() => WebUIBridge.GuardPartitionErase("super_b"));
    }

    // ── 9-5 zero-length image rejection (independent of the validation switch) ──

    [Fact]
    public void EnsureRegularFile_ZeroLengthFile_Rejected()
    {
        var file = Path.Combine(Path.GetTempPath(), $"vtb_empty_{Guid.NewGuid():N}.bin");
        File.WriteAllBytes(file, Array.Empty<byte>());
        try
        {
            Assert.Throws<InvalidOperationException>(() => BridgePathPolicy.EnsureRegularFile(file));
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void EnsureRegularFile_NonEmptyRegularFile_Passes()
    {
        var file = Path.Combine(Path.GetTempPath(), $"vtb_nonempty_{Guid.NewGuid():N}.bin");
        File.WriteAllBytes(file, new byte[] { 1 });
        try
        {
            var full = BridgePathPolicy.EnsureRegularFile(file);
            Assert.Equal(Path.GetFullPath(file), full);
        }
        finally
        {
            File.Delete(file);
        }
    }
}
