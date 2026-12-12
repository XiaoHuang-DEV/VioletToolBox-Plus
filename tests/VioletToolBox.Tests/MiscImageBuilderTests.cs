using System.Text;
using OplusEdlTool.Services;
using Xunit;

namespace VioletToolBox.Tests;

/// <summary>
/// Pure bootloader_message layout coverage for the built-in misc reboot patch: struct
/// offsets/lengths, command-field confinement, exact 2048-byte size, empty/over-long
/// rejection, and read-back byte comparison. No device or file access.
/// </summary>
public sealed class MiscImageBuilderTests
{
    [Fact]
    public void StructOffsetsAndLengthsMatchBootloaderMessageLayout()
    {
        Assert.Equal(2048, MiscImageBuilder.TotalSize);
        Assert.Equal(0, MiscImageBuilder.CommandOffset);
        Assert.Equal(32, MiscImageBuilder.CommandLength);
        Assert.Equal(32, MiscImageBuilder.StatusOffset);
        Assert.Equal(32, MiscImageBuilder.StatusLength);
        Assert.Equal(64, MiscImageBuilder.RecoveryOffset);
        Assert.Equal(768, MiscImageBuilder.RecoveryLength);
        Assert.Equal(832, MiscImageBuilder.StageOffset);
        Assert.Equal(32, MiscImageBuilder.StageLength);
        Assert.Equal(864, MiscImageBuilder.ReservedOffset);
        Assert.Equal(1184, MiscImageBuilder.ReservedLength);
        Assert.Equal(864 + 1184, MiscImageBuilder.TotalSize);
    }

    [Fact]
    public void BuiltinImagesAreExactly2048Bytes()
    {
        Assert.Equal(MiscImageBuilder.TotalSize, MiscImageBuilder.BuildRecovery().Length);
        Assert.Equal(MiscImageBuilder.TotalSize, MiscImageBuilder.BuildFastbootd().Length);
    }

    [Fact]
    public void RecoveryImageCarriesCommandAndKeepsOtherFieldsZero()
    {
        var img = MiscImageBuilder.BuildRecovery();
        Assert.Equal("boot-recovery", Encoding.ASCII.GetString(img, 0, 13));
        // Command confined to its 32-byte field: the rest of the field and every other
        // struct field stay zero (no bleed into status/recovery/stage/reserved).
        for (var i = 13; i < MiscImageBuilder.TotalSize; i++)
            Assert.Equal(0, img[i]);
    }

    [Fact]
    public void FastbootdImageCarriesCommandAndKeepsOtherFieldsZero()
    {
        var img = MiscImageBuilder.BuildFastbootd();
        Assert.Equal("boot-fastboot", Encoding.ASCII.GetString(img, 0, 13));
        for (var i = 13; i < MiscImageBuilder.TotalSize; i++)
            Assert.Equal(0, img[i]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void EmptyCommandIsRejected(string command)
    {
        Assert.Throws<InvalidOperationException>(() => MiscImageBuilder.Build(command));
    }

    [Fact]
    public void OverLongCommandIsRejected()
    {
        // 32 ASCII bytes cannot fit the 31-byte command field with its NUL terminator.
        Assert.Throws<InvalidOperationException>(() => MiscImageBuilder.Build(new string('a', 32)));
    }

    [Fact]
    public void IsBuiltinMiscImageAcceptsOnlyFixedCommands()
    {
        Assert.True(MiscImageBuilder.IsBuiltinMiscImage(MiscImageBuilder.BuildRecovery()));
        Assert.True(MiscImageBuilder.IsBuiltinMiscImage(MiscImageBuilder.BuildFastbootd()));
    }

    [Fact]
    public void IsBuiltinMiscImageRejectsTamperedAndForeignImages()
    {
        var recovery = MiscImageBuilder.BuildRecovery();
        recovery[100] = 0x55; // touched recovery field
        Assert.False(MiscImageBuilder.IsBuiltinMiscImage(recovery));

        var custom = MiscImageBuilder.Build("boot-fastboot");
        custom[0] = (byte)'x'; // command mutated
        Assert.False(MiscImageBuilder.IsBuiltinMiscImage(custom));

        Assert.False(MiscImageBuilder.IsBuiltinMiscImage(new byte[100]));
        Assert.False(MiscImageBuilder.IsBuiltinMiscImage(null));
    }

    [Fact]
    public void ReadbackMatchesComparesAll2048Bytes()
    {
        var expected = MiscImageBuilder.BuildRecovery();
        var readback = (byte[])expected.Clone();
        Assert.True(MiscImageBuilder.ReadbackMatches(expected, readback));

        readback[12] = 0;
        Assert.False(MiscImageBuilder.ReadbackMatches(expected, readback));
    }

    [Fact]
    public void ReadbackMatchesRejectsShortBuffer()
    {
        var expected = MiscImageBuilder.BuildRecovery();
        Assert.False(MiscImageBuilder.ReadbackMatches(expected, new byte[1024]));
        Assert.False(MiscImageBuilder.ReadbackMatches(expected, null!));
    }
}
