using System;
using System.Text;
using OplusEdlTool.Services;
using Xunit;

namespace VioletToolBox.Tests;

/// <summary>
/// Pure TDCO/OCDT header and config parsing guards. Fixtures are built in-memory;
/// no file or device access. Rejection cases cover the upstream analyzer's fail-closed
/// checks (magic, length, header offset/length) and the variant/device classification.
/// </summary>
public sealed class OcdtAnalyzerTests
{
    private static byte[] PlainConfig(int projId, Action<byte[]>? tweak = null)
    {
        var c = new byte[52];
        c[0] = (byte)(projId & 0xFF);
        c[1] = (byte)((projId >> 8) & 0xFF);
        c[4] = c[0];
        c[5] = c[1];
        c[8] = c[0];
        c[9] = c[1];
        tweak?.Invoke(c);
        return OcdtAnalyzer.GeyixueEncrypt(c);
    }

    private static byte[] BuildImage(byte[] config, long length = 0x44, uint dataOffset = 0x10, uint dataLength = 0x34)
    {
        var data = new byte[length];
        Encoding.ASCII.GetBytes("TDCO").CopyTo(data, 0);
        BitConverter.GetBytes((ushort)0x0001).CopyTo(data, 4);
        BitConverter.GetBytes(dataOffset).CopyTo(data, 8);
        BitConverter.GetBytes(dataLength).CopyTo(data, 12);
        Buffer.BlockCopy(config, 0, data, 0x10, Math.Min(config.Length, (int)length - 0x10));
        return data;
    }

    [Fact]
    public void BadMagicRejected()
    {
        var data = BuildImage(PlainConfig(20828));
        Encoding.ASCII.GetBytes("XXXX").CopyTo(data, 0);
        Assert.Throws<InvalidDataException>(() => OcdtAnalyzer.Analyze(data, data.LongLength));
    }

    [Fact]
    public void ShortFileRejected()
    {
        var data = new byte[0x20];
        Encoding.ASCII.GetBytes("TDCO").CopyTo(data, 0);
        Assert.Throws<InvalidDataException>(() => OcdtAnalyzer.Analyze(data, data.LongLength));
    }

    [Fact]
    public void HeaderOffsetBeyondFileRejected()
    {
        var data = BuildImage(PlainConfig(20828), dataOffset: 0x100000, dataLength: 0x34);
        Assert.Throws<InvalidDataException>(() => OcdtAnalyzer.Analyze(data, data.LongLength));
    }

    [Fact]
    public void HeaderLengthBeyondFileRejected()
    {
        var data = BuildImage(PlainConfig(20828), dataOffset: 0x10, dataLength: 0x100000);
        Assert.Throws<InvalidDataException>(() => OcdtAnalyzer.Analyze(data, data.LongLength));
    }

    [Fact]
    public void StandardConfigParsesProjectIdAndDevice()
    {
        var data = BuildImage(PlainConfig(20828));
        var r = OcdtAnalyzer.Analyze(data, data.LongLength);

        Assert.True(r.ProjectIdsMatch);
        Assert.False(r.ProjectIdEmpty);
        Assert.Equal("standard", r.Variant);
        Assert.Equal(20828, r.ProjectId1);
        Assert.Equal("LE2100", r.MatchedDevice);
        Assert.Equal("128KB 高通", r.FileType);
        Assert.False(r.HasOsig);
    }

    [Fact]
    public void Fill02VariantDetected()
    {
        var data = BuildImage(PlainConfig(20828, c => { c[2] = 0x02; c[6] = 0x02; c[10] = 0x02; }));
        var r = OcdtAnalyzer.Analyze(data, data.LongLength);
        Assert.Equal("fill02", r.Variant);
    }

    [Fact]
    public void GeyixueFillVariantDetected()
    {
        var data = BuildImage(PlainConfig(20828, c =>
        {
            Buffer.BlockCopy(OcdtAnalyzer.GeyixueKey, 0, c, 22, OcdtAnalyzer.GeyixueKey.Length);
        }));
        var r = OcdtAnalyzer.Analyze(data, data.LongLength);
        Assert.Equal("geyixue_fill", r.Variant);
    }

    [Fact]
    public void MixedProjectIdVariantAndMismatch()
    {
        var c = new byte[52];
        c[0] = 0x1C; c[1] = 0x51; // 20828
        c[4] = 0x01; c[5] = 0x00; // 1
        c[8] = 0x1C; c[9] = 0x51;
        var data = BuildImage(OcdtAnalyzer.GeyixueEncrypt(c));
        var r = OcdtAnalyzer.Analyze(data, data.LongLength);
        Assert.False(r.ProjectIdsMatch);
        Assert.Equal("mixed_projid", r.Variant);
    }

    [Fact]
    public void EmptyConfigProjectIdEmpty()
    {
        var data = BuildImage(OcdtAnalyzer.GeyixueEncrypt(new byte[52]));
        var r = OcdtAnalyzer.Analyze(data, data.LongLength);
        Assert.True(r.ProjectIdEmpty);
        Assert.False(r.Valid);
    }

    [Fact]
    public void EightMbImageWithOsigClassifies()
    {
        var data = BuildImage(PlainConfig(20001), length: 8L * 1024 * 1024);
        Encoding.ASCII.GetBytes("OSIG").CopyTo(data, 0x1000);
        BitConverter.GetBytes(1u).CopyTo(data, 0x1004);
        var r = OcdtAnalyzer.Analyze(data, data.LongLength);
        Assert.True(r.HasOsig);
        Assert.Equal(1u, r.OsigVersion);
        Assert.Equal("8MB MTK + OSIG", r.FileType);
        Assert.True(r.MtkNeedsOsig);
    }
}
