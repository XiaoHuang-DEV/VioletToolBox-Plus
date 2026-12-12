using System;
using System.Collections.Generic;
using OplusEdlTool.Services;
using Xunit;

namespace VioletToolBox.Tests;

public sealed class XiaomiFlashScriptParserTests
{
    private static readonly string[] NormalScript =
    {
        "fastboot flash boot %~dp0images/boot.img",
        "fastboot flash vendor_boot %~dp0images/vendor_boot.img",
    };

    private static readonly string[] CommentsAndBlanks =
    {
        "",
        ":: this is a comment",
        "@echo off",
        "echo Flashing boot...",
        "rem legacy remark line",
        "  ",
        "fastboot flash boot %~dp0images/boot.img",
        "echo done",
    };

    private static readonly string[] MissingImageScript =
    {
        "fastboot flash boot %~dp0images/boot.img",
        "fastboot flash init_boot %~dp0images/init_boot.img",
    };

    private static readonly string[] InvalidNameScript =
    {
        "fastboot flash bad;name %~dp0images/a.img",
        "fastboot flash ../../escape %~dp0images/b.img",
        "fastboot flash normal_part %~dp0images/c.img",
    };

    private static readonly string[] MixedOrderScript =
    {
        "fastboot erase metadata",
        "fastboot flash boot %~dp0images/boot.img",
        "fastboot set_active a",
        "fastboot erase userdata",
    };

    private static readonly string[] CaseSpaceScript =
    {
        "FASTBOOT   FLASH   BOOT   \"%~dp0images\\boot.img\"",
        "  fastboot  erase  USERDATA  ",
    };

    private static readonly string[] CrcListScript =
    {
        "fastboot flash crclist %~dp0images/crclist.img",
        "fastboot flash sparsecrclist %~dp0images/sparsecrclist.img",
        "fastboot flash boot %~dp0images/boot.img",
    };

    private static readonly string[] OemLockScript =
    {
        "fastboot oem lock",
        "fastboot set_active a",
    };

    private static readonly string[] UnsupportedVerbScript =
    {
        "fastboot reboot",
        "fastboot devices",
        "fastboot flash boot %~dp0images/boot.img",
    };

    private static XiaomiScriptParseResult Parse(string[] lines, bool slotA = false, HashSet<string>? existingImages = null)
    {
        Func<string, bool>? predicate = existingImages is null
            ? null
            : image => existingImages.Contains(image, StringComparer.OrdinalIgnoreCase);
        return XiaomiFlashScriptParser.Parse(lines, slotA, predicate);
    }

    [Fact]
    public void NormalScriptExtractsOrderedFlashStepsAndStripsImagesPrefix()
    {
        var result = Parse(NormalScript);

        Assert.Equal(2, result.Steps.Count);
        var boot = result.Steps[0];
        Assert.Equal(XiaomiScriptAction.Flash, boot.Action);
        Assert.Equal("boot", boot.Partition);
        Assert.Equal("boot.img", boot.ImageRelativePath);
        Assert.True(boot.Replayable);
        Assert.Equal(0, boot.Index);
        Assert.Equal(1, boot.LineNumber);
        var vendor = result.Steps[1];
        Assert.Equal("vendor_boot", vendor.Partition);
        Assert.Equal("vendor_boot.img", vendor.ImageRelativePath);
    }

    [Fact]
    public void CommentsAndBlankLinesAreIgnored()
    {
        var result = Parse(CommentsAndBlanks);

        Assert.Single(result.Steps);
        Assert.Equal("boot", result.Steps[0].Partition);
    }

    [Fact]
    public void MissingImageIsFlaggedAndNotReplayable()
    {
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "boot.img" };
        var result = Parse(MissingImageScript, existingImages: existing);

        Assert.Equal(2, result.Steps.Count);
        Assert.False(result.Steps[0].ImageMissing);
        Assert.True(result.Steps[0].Replayable);
        Assert.True(result.Steps[1].ImageMissing);
        Assert.False(result.Steps[1].Replayable);
    }

    [Fact]
    public void InvalidPartitionNameIsRejected()
    {
        var result = Parse(InvalidNameScript);

        Assert.Equal(3, result.Steps.Count);
        Assert.False(result.Steps[0].ValidPartitionName);
        Assert.False(result.Steps[0].Replayable);
        Assert.False(result.Steps[1].ValidPartitionName);
        Assert.False(result.Steps[1].Replayable);
        Assert.True(result.Steps[2].ValidPartitionName);
    }

    private static readonly string[] SlotAScript = { "fastboot flash boot_ab %~dp0images/boot.img" };

    [Fact]
    public void SlotAMappingRewritesAbSuffixWhenEnabled()
    {
        var result = Parse(SlotAScript, slotA: true);

        Assert.Single(result.Steps);
        Assert.Equal("boot_a", result.Steps[0].Partition);
    }

    [Fact]
    public void SlotAMappingLeavesAbSuffixWhenDisabled()
    {
        var result = Parse(SlotAScript, slotA: false);

        Assert.Single(result.Steps);
        Assert.Equal("boot_ab", result.Steps[0].Partition);
    }

    [Fact]
    public void EraseAndSetActiveMixedOrderIsPreserved()
    {
        var result = Parse(MixedOrderScript);

        Assert.Equal(4, result.Steps.Count);
        Assert.Equal(XiaomiScriptAction.Erase, result.Steps[0].Action);
        Assert.Equal("metadata", result.Steps[0].Partition);
        Assert.Equal(XiaomiScriptAction.Flash, result.Steps[1].Action);
        Assert.Equal(XiaomiScriptAction.SetActive, result.Steps[2].Action);
        Assert.Equal("a", result.Steps[2].Partition);
        Assert.True(result.HasSetActiveA);
        Assert.Equal(XiaomiScriptAction.Erase, result.Steps[3].Action);
        Assert.Equal("userdata", result.Steps[3].Partition);
    }

    [Fact]
    public void CaseAndSpaceTolerance()
    {
        var result = Parse(CaseSpaceScript);

        Assert.Equal(2, result.Steps.Count);
        Assert.Equal("BOOT", result.Steps[0].Partition);
        Assert.Equal("boot.img", result.Steps[0].ImageRelativePath);
        Assert.True(result.Steps[0].ValidPartitionName);
        Assert.Equal("USERDATA", result.Steps[1].Partition);
    }

    [Fact]
    public void CrcListPartitionsAreMarked()
    {
        var result = Parse(CrcListScript);

        Assert.True(result.Steps[0].IsCrcList);
        Assert.True(result.Steps[1].IsCrcList);
        Assert.False(result.Steps[2].IsCrcList);
    }

    [Fact]
    public void OemLockAndSetActiveAScriptWideSignals()
    {
        var result = Parse(OemLockScript);

        Assert.True(result.HasOemLock);
        Assert.True(result.HasSetActiveA);
        Assert.Equal(XiaomiScriptAction.Oem, result.Steps[0].Action);
    }

    [Fact]
    public void UnsupportedVerbIsNotReplayable()
    {
        var result = Parse(UnsupportedVerbScript);

        Assert.Equal(3, result.Steps.Count);
        Assert.Equal(XiaomiScriptAction.Unsupported, result.Steps[0].Action);
        Assert.Equal(XiaomiScriptAction.Unsupported, result.Steps[1].Action);
        Assert.False(result.Steps[0].Replayable);
        Assert.True(result.Steps[2].Replayable);
    }
}
