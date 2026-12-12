using System.Collections.Generic;
using System.Linq;
using WpfApp1;
using Xunit;

namespace VioletToolBox.Tests;

/// <summary>
/// Fail-closed guards for the Xiaomi fastboot whole-ROM path: bootloader state, anti-rollback
/// index comparison, and the empty capacity table fallback. The seams take the parsed getvar
/// result rather than spawning a process; device behavior is not fabricated here. A rejection
/// means the handler must stop before reaching any flash command (the call site invokes these
/// guards ahead of the flash loop).
/// </summary>
public sealed class XiaomiFlashGuardTests
{
    private static readonly List<string> BootloaderPackage = new() { "abl", "xbl", "tz", "bootloader" };
    private static readonly List<string> DataOnlyPackage = new() { "userdata", "metadata" };
    private static readonly Dictionary<string, ulong> EmptyCapacities = new();

    // ── 9-7 bootloader state ──────────────────────────────────────────────

    [Fact]
    public void UnlockedNo_Rejected()
    {
        Assert.Throws<InvalidOperationException>(() =>
            WebUIWindow.VerifyFastbootUnlocked(true, "unlocked: no"));
    }

    [Fact]
    public void UnlockedUnknown_Rejected()
    {
        Assert.Throws<InvalidOperationException>(() =>
            WebUIWindow.VerifyFastbootUnlocked(true, "unlocked: unknown"));
    }

    [Fact]
    public void UnlockedEmptyResponse_Rejected()
    {
        Assert.Throws<InvalidOperationException>(() =>
            WebUIWindow.VerifyFastbootUnlocked(true, ""));
    }

    [Fact]
    public void UnlockedGetvarFailed_Rejected()
    {
        Assert.Throws<InvalidOperationException>(() =>
            WebUIWindow.VerifyFastbootUnlocked(false, ""));
    }

    [Fact]
    public void UnlockedYes_Passes()
    {
        WebUIWindow.VerifyFastbootUnlocked(true, "unlocked: yes");
    }

    // ── 9-7 combined confirm word grammar ──────────────────────────────────

    [Fact]
    public void ConfirmBasicCombo_Passes()
    {
        WebUIWindow.ValidateXiaomiFlashConfirm("XIAOMI-FLASH", false, false, out var skipArb);
        Assert.False(skipArb);
    }

    [Fact]
    public void ConfirmBlLockCombo_Passes()
    {
        WebUIWindow.ValidateXiaomiFlashConfirm("XIAOMI-FLASH+WIPE-DATA+BL-LOCK", true, true, out var skipArb);
        Assert.False(skipArb);
    }

    [Fact]
    public void ConfirmSkipArbCombo_PassesWithOverrideFlag()
    {
        WebUIWindow.ValidateXiaomiFlashConfirm("XIAOMI-FLASH+SKIP-ARB-CHECK", false, false, out var skipArb);
        Assert.True(skipArb);
    }

    [Fact]
    public void ConfirmMissingBaseToken_Rejected()
    {
        Assert.Throws<InvalidOperationException>(() =>
            WebUIWindow.ValidateXiaomiFlashConfirm("BL-LOCK", true, true, out _));
    }

    [Fact]
    public void ConfirmRelockFlagWithoutBlLockToken_Rejected()
    {
        Assert.Throws<InvalidOperationException>(() =>
            WebUIWindow.ValidateXiaomiFlashConfirm("XIAOMI-FLASH", false, true, out _));
    }

    [Fact]
    public void ConfirmBlLockTokenWithoutRelockFlag_Rejected()
    {
        Assert.Throws<InvalidOperationException>(() =>
            WebUIWindow.ValidateXiaomiFlashConfirm("XIAOMI-FLASH+BL-LOCK", false, false, out _));
    }

    [Fact]
    public void ConfirmWipeCombo_Passes()
    {
        WebUIWindow.ValidateXiaomiFlashConfirm("XIAOMI-FLASH+WIPE-DATA", true, false, out var skipArb);
        Assert.False(skipArb);
    }

    [Fact]
    public void ConfirmWipePlusRelockCombo_Passes()
    {
        WebUIWindow.ValidateXiaomiFlashConfirm("XIAOMI-FLASH+WIPE-DATA+BL-LOCK", true, true, out var skipArb);
        Assert.False(skipArb);
    }

    [Fact]
    public void ConfirmClearDataWithoutWipeToken_Rejected()
    {
        Assert.Throws<InvalidOperationException>(() =>
            WebUIWindow.ValidateXiaomiFlashConfirm("XIAOMI-FLASH", true, false, out _));
    }

    [Fact]
    public void ConfirmWipeTokenWithoutClearData_Rejected()
    {
        Assert.Throws<InvalidOperationException>(() =>
            WebUIWindow.ValidateXiaomiFlashConfirm("XIAOMI-FLASH+WIPE-DATA", false, false, out _));
    }

    [Fact]
    public void ConfirmUnknownToken_Rejected()
    {
        Assert.Throws<InvalidOperationException>(() =>
            WebUIWindow.ValidateXiaomiFlashConfirm("XIAOMI-FLASH+FOO", false, false, out _));
    }

    // ── 9-4 anti-rollback metadata parsing ─────────────────────────────────

    [Fact]
    public void ParseAntiIndex_FromFlashAllBat_ParsesEqualsForm()
    {
        Assert.Equal(3, WebUIWindow.ParseXiaomiPackageAntiIndex("set CURRENT_ANTI_VER=3"));
    }

    [Fact]
    public void ParseAntiIndex_FromAndroidInfo_ParsesColonForm()
    {
        Assert.Equal(2, WebUIWindow.ParseXiaomiPackageAntiIndex("CURRENT_ANTI_VER: 2"));
    }

    [Fact]
    public void ParseAntiIndex_MissingMetadata_ReturnsNull()
    {
        Assert.Null(WebUIWindow.ParseXiaomiPackageAntiIndex(null, ""));
    }

    // ── 9-4 anti-rollback comparison ──────────────────────────────────────

    [Fact]
    public void AntiLowerThanDevice_Rejected()
    {
        Assert.Throws<InvalidOperationException>(() =>
            WebUIWindow.VerifyXiaomiAntiRollback(BootloaderPackage, true, 3, 2, false, out _));
    }

    [Fact]
    public void AntiEqual_Passes()
    {
        WebUIWindow.VerifyXiaomiAntiRollback(BootloaderPackage, true, 3, 3, false, out var applied);
        Assert.False(applied);
    }

    [Fact]
    public void AntiHigher_Passes()
    {
        WebUIWindow.VerifyXiaomiAntiRollback(BootloaderPackage, true, 3, 4, false, out _);
    }

    [Fact]
    public void NoMetadata_BootPackage_DefaultRejected()
    {
        bool applied = false;
        Assert.Throws<InvalidOperationException>(() =>
            WebUIWindow.VerifyXiaomiAntiRollback(BootloaderPackage, true, 3, null, false, out applied));
        Assert.False(applied);
    }

    [Fact]
    public void NoMetadata_BootPackage_SkipOverride_PassesWithAuditFlag()
    {
        WebUIWindow.VerifyXiaomiAntiRollback(BootloaderPackage, true, 3, null, true, out var applied);
        Assert.True(applied);
    }

    [Fact]
    public void NoMetadata_DataOnlyPackage_IsExempt()
    {
        WebUIWindow.VerifyXiaomiAntiRollback(DataOnlyPackage, true, 3, null, false, out var applied);
        Assert.False(applied);
    }

    [Fact]
    public void SuperPackage_IsExemptFromAntiRollbackMetadataGate()
    {
        // super has no anti-rollback index; product binding, not this gate, covers it.
        WebUIWindow.VerifyXiaomiAntiRollback(new List<string> { "super" }, true, 3, null, false, out var applied);
        Assert.False(applied);
    }

    [Fact]
    public void PackageIndex_DeviceUnknown_BootPackage_Rejected()
    {
        // The comparison cannot be completed; the missing device field must not be guessed.
        Assert.Throws<InvalidOperationException>(() =>
            WebUIWindow.VerifyXiaomiAntiRollback(BootloaderPackage, false, null, 2, false, out _));
    }

    [Fact]
    public void PackageIndex_DeviceUnknown_DataOnlyPackage_Passes()
    {
        WebUIWindow.VerifyXiaomiAntiRollback(DataOnlyPackage, false, null, 2, false, out _);
    }

    [Fact]
    public void PackageIndex_DeviceUnknown_SuperPackage_IsExemptFromAntiRollbackComparison()
    {
        WebUIWindow.VerifyXiaomiAntiRollback(new List<string> { "super" }, false, null, 2, false, out _);
    }

    // ── 9-3 empty capacity table (Xiaomi side, same gate as Ouga) ──────────

    [Fact]
    public void EmptyCapacityTable_BootTarget_Rejected()
    {
        Assert.Throws<InvalidOperationException>(() =>
            WebUIWindow.ValidateOugaCapacityTable(BootloaderPackage, EmptyCapacities));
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

        var remaining = package.Select(p => p.Name)
            .Where(n => !evaluation.SkippedPartitions.Contains(n, StringComparer.OrdinalIgnoreCase))
            .ToList();
        Assert.DoesNotContain("persist", remaining, StringComparer.OrdinalIgnoreCase);
        WebUIWindow.ValidateOugaCapacityTable(remaining, EmptyCapacities);
    }
}
