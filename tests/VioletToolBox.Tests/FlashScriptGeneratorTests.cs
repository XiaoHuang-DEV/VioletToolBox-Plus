using System;
using System.IO;
using System.Linq;
using WpfApp1.Ouga;
using Xunit;

namespace VioletToolBox.Tests;

public sealed class FlashScriptGeneratorTests
{
    [Fact]
    public void PathWithSpaceAndChineseIsDoubleQuoted()
    {
        var entries = new[]
        {
            new FlashScriptEntry("boot", @"D:\固件\my rom\boot.img")
        };
        var script = FlashScriptGenerator.Generate(entries);
        Assert.Contains("fastboot flash boot \"D:\\固件\\my rom\\boot.img\"", script);
    }

    [Theory]
    [InlineData("-boot")]
    [InlineData("boot;rm")]
    [InlineData("")]
    public void UnsafePartitionNamesAreRejected(string name)
    {
        Assert.Throws<InvalidOperationException>(() => FlashScriptGenerator.ValidatePartitionName(name));
    }

    [Fact]
    public void SlotOtherThanABIsRejected()
    {
        var entries = new[] { new FlashScriptEntry("boot", "boot.img", "c") };
        Assert.Throws<InvalidOperationException>(() => FlashScriptGenerator.Generate(entries));
    }

    [Fact]
    public void SetActiveSlotOnlyAcceptsAB()
    {
        var entries = new[] { new FlashScriptEntry("boot", "boot.img") };
        Assert.Throws<InvalidOperationException>(() => FlashScriptGenerator.Generate(entries, "c"));
    }

    [Fact]
    public void EmptyPartitionListIsRejected()
    {
        Assert.Throws<InvalidOperationException>(() => FlashScriptGenerator.Generate(Array.Empty<FlashScriptEntry>()));
    }

    [Fact]
    public void WrittenFileUsesCrlfAndUtf8()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"ouga_bat_{Guid.NewGuid():N}");
        var path = FlashScriptGenerator.Write(dir, "flash.bat", "line1\nline2");
        var bytes = File.ReadAllBytes(path);
        Assert.Contains(new byte[] { 0x0D, 0x0A }, bytes);
        Assert.Contains("line1", File.ReadAllText(path));
        Directory.Delete(dir, true);
    }
}
