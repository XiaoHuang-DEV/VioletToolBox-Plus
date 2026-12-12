using System;
using System.Linq;
using WpfApp1.Ouga;
using Xunit;

namespace VioletToolBox.Tests;

/// <summary>
/// Ouga fastboot target resolution: device-reported partition table, current-slot
/// targeting, image suffix handling, slotless detection, COW discovery and the
/// Qualcomm modem half split. Pure rules, no device.
/// </summary>
public sealed class OugaPartitionResolverTests
{
    private const string GetvarAll = """
        (bootloader) partition-size:boot_a: 0x6000000
        (bootloader) partition-size:boot_b: 0x6000000
        (bootloader) partition-size:modem_a: 0x8000000
        (bootloader) partition-size:modem_b: 0x8000000
        (bootloader) partition-size:userdata: 0x100000000
        (bootloader) partition-size:cow: 0x0
        (bootloader) partition-size:my_cow_2: 0x0
        (bootloader) is-fastbootd: yes
        """;

    [Fact]
    public void ParsePartitionNamesReadsEveryPartitionSizeLine()
    {
        var names = OugaPartitionResolver.ParsePartitionNames(GetvarAll);
        Assert.Contains("boot_a", names);
        Assert.Contains("boot_b", names);
        Assert.Contains("modem_a", names);
        Assert.Contains("userdata", names);
        Assert.DoesNotContain("is-fastbootd", names);
    }

    [Fact]
    public void ImageSuffixDoesNotOverrideCurrentSlot()
    {
        var names = OugaPartitionResolver.ParsePartitionNames(GetvarAll);
        var target = OugaPartitionResolver.Resolve("modem_b.img", "a", names);
        Assert.Equal("modem_a", target.TargetName);
        Assert.Equal("modem", target.BaseName);
        Assert.False(target.IsSlotless);
    }

    [Fact]
    public void SlotlessPartitionResolvesToBaseName()
    {
        var names = OugaPartitionResolver.ParsePartitionNames(GetvarAll);
        var target = OugaPartitionResolver.Resolve("userdata.img", "b", names);
        Assert.Equal("userdata", target.TargetName);
        Assert.True(target.IsSlotless);
    }

    [Fact]
    public void MissingPartitionIsRejectedBeforeWrite()
    {
        var names = OugaPartitionResolver.ParsePartitionNames(GetvarAll);
        var error = Assert.Throws<InvalidOperationException>(
            () => OugaPartitionResolver.Resolve("system.img", "a", names));
        Assert.Contains("不存在目标分区", error.Message);
    }

    [Fact]
    public void MissingSlotOnSlottedPartitionIsRejected()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "boot_a" };
        var error = Assert.Throws<InvalidOperationException>(
            () => OugaPartitionResolver.Resolve("boot.img", "b", names));
        Assert.Contains("boot_b", error.Message);
    }

    [Fact]
    public void ParseCowPartitionsFindsSnapshotPartitions()
    {
        var cow = OugaPartitionResolver.ParseCowPartitions(GetvarAll);
        Assert.Contains("cow", cow);
        Assert.Contains("my_cow_2", cow);
        Assert.DoesNotContain("userdata", cow);
    }

    [Fact]
    public void ModemSplitPutsOddByteIntoSecondHalf()
    {
        var (first, second) = OugaPartitionResolver.SplitModemHalves(101);
        Assert.Equal(50, first);
        Assert.Equal(51, second);
    }

    [Fact]
    public void ModemSplitRejectsTinyImage()
    {
        Assert.Throws<InvalidOperationException>(() => OugaPartitionResolver.SplitModemHalves(1));
    }
}
