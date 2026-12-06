using System;
using System.Collections.Generic;
using System.IO;
using OplusEdlTool.Services;
using Payload_Dumper_C_.Core;
using Xunit;

namespace VioletToolBox.Tests;

public sealed class GptParserTests
{
    [Fact]
    public void ParseGptReadsEntryArrayWithoutLoadingWholeFile()
    {
        using var temp = new TemporaryGptFile(BuildGpt(512, 128, 128, 34UL, 35UL, "boot_a"));

        var result = new GptParser().ParseGpt(temp.Path, 4096);

        Assert.Equal(512, result.sectorSize);
        Assert.Single(result.partitions);
        GptPartitionInfo partition = result.partitions[0];
        Assert.Equal("boot_a", partition.Label);
        Assert.Equal(34UL, partition.StartSector);
        Assert.Equal(2UL, partition.NumPartitionSectors);
    }

    [Fact]
    public void ParseGptHandlesFourKilobyteSectors()
    {
        using var temp = new TemporaryGptFile(BuildGpt(4096, 128, 128, 10UL, 12UL, "system_a"));

        var result = new GptParser().ParseGpt(temp.Path, 4096);

        Assert.Equal(4096, result.sectorSize);
        Assert.Single(result.partitions);
        Assert.Equal("system_a", result.partitions[0].Label);
        Assert.Equal(3UL, result.partitions[0].NumPartitionSectors);
    }

    [Theory]
    [InlineData(0u, 128u)]
    [InlineData(5000u, 128u)]
    [InlineData(128u, 64u)]
    [InlineData(128u, 8192u)]
    public void ParseGptRejectsInvalidEntryArrayMetadata(uint entryCount, uint entrySize)
    {
        using var temp = new TemporaryGptFile(BuildGpt(512, entryCount, entrySize, 34UL, 35UL, "boot_a"));

        var result = new GptParser().ParseGpt(temp.Path, 4096);

        Assert.Empty(result.partitions);
    }

    [Fact]
    public void ParseGptRejectsEntryArrayBeyondFile()
    {
        using var temp = new TemporaryGptFile(BuildGpt(512, 128, 128, 34UL, 35UL, "boot_a"));
        using (var stream = new FileStream(temp.Path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
        {
            stream.Position = 512 + 72;
            stream.Write(BitConverter.GetBytes(ulong.MaxValue / 2));
        }

        var result = new GptParser().ParseGpt(temp.Path, 4096);

        Assert.Empty(result.partitions);
    }

    [Fact]
    public void TryParseReportsSuccessForValidTable()
    {
        using var temp = new TemporaryGptFile(BuildGpt(512, 128, 128, 34UL, 35UL, "boot_a"));

        var result = new GptParser().TryParseGpt(temp.Path, 4096);

        Assert.Equal(GptParseStatus.Success, result.Status);
        Assert.Single(result.Partitions);
    }

    [Fact]
    public void TryParseReportsEmptyForBlankEntryArray()
    {
        using var temp = new TemporaryGptFile(BuildBlankGpt(512, 128, 128));

        var result = new GptParser().TryParseGpt(temp.Path, 4096);

        Assert.Equal(GptParseStatus.Empty, result.Status);
        Assert.Empty(result.Partitions);
    }

    [Fact]
    public void TryParseReportsInvalidForCorruptHeader()
    {
        var bytes = new byte[4096];
        new Random(20261202).NextBytes(bytes);
        using var temp = new TemporaryGptFile(bytes);

        var result = new GptParser().TryParseGpt(temp.Path, 4096);

        Assert.Equal(GptParseStatus.Invalid, result.Status);
        Assert.Empty(result.Partitions);
    }

    private static byte[] BuildBlankGpt(int sectorSize, uint entryCount, uint entrySize)
    {
        int entryOffset = sectorSize * 2;
        int entryBytes = Math.Max(128, checked((int)(entryCount * entrySize)));
        byte[] data = new byte[entryOffset + entryBytes];
        byte[] header = new byte[92];
        System.Text.Encoding.ASCII.GetBytes("EFI PART").CopyTo(header, 0);
        BitConverter.GetBytes((uint)92).CopyTo(header, 12);
        BitConverter.GetBytes(2UL).CopyTo(header, 72);
        BitConverter.GetBytes(entryCount).CopyTo(header, 80);
        BitConverter.GetBytes(entrySize).CopyTo(header, 84);
        header.CopyTo(data, sectorSize);
        WriteGptCrcs(data, sectorSize, entryOffset, entryBytes);
        return data;
    }

    private static byte[] BuildGpt(
        int sectorSize,
        uint entryCount,
        uint entrySize,
        ulong startLba,
        ulong endLba,
        string label)
    {
        int entryOffset = sectorSize * 2;
        int entryBytes = Math.Max(128, checked((int)(entryCount * entrySize)));
        byte[] data = new byte[entryOffset + entryBytes];
        byte[] header = new byte[92];
        System.Text.Encoding.ASCII.GetBytes("EFI PART").CopyTo(header, 0);
        BitConverter.GetBytes((uint)92).CopyTo(header, 12);
        BitConverter.GetBytes(2UL).CopyTo(header, 72);
        BitConverter.GetBytes(entryCount).CopyTo(header, 80);
        BitConverter.GetBytes(entrySize).CopyTo(header, 84);
        header.CopyTo(data, sectorSize);

        byte[] entry = new byte[128];
        entry[0] = 0xAA;
        BitConverter.GetBytes(startLba).CopyTo(entry, 32);
        BitConverter.GetBytes(endLba).CopyTo(entry, 40);
        byte[] name = System.Text.Encoding.Unicode.GetBytes(label);
        name.CopyTo(entry, 56);
        entry.CopyTo(data, entryOffset);
        WriteGptCrcs(data, sectorSize, entryOffset, entryBytes);
        return data;
    }

    private static void WriteGptCrcs(byte[] data, int headerOffset, int entryOffset, int entryBytes)
    {
        BitConverter.GetBytes(Crc32.Compute(new ReadOnlySpan<byte>(data, entryOffset, entryBytes)))
            .CopyTo(data, headerOffset + 88);
        var headerCopy = new ReadOnlySpan<byte>(data, headerOffset, 92).ToArray();
        BitConverter.GetBytes(0u).CopyTo(headerCopy, 16);
        BitConverter.GetBytes(Crc32.Compute(headerCopy)).CopyTo(data, headerOffset + 16);
    }

    private sealed class TemporaryGptFile : IDisposable
    {
        public TemporaryGptFile(byte[] content)
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                $"violet-gpt-{Guid.NewGuid():N}.bin");
            File.WriteAllBytes(Path, content);
        }

        public string Path { get; }

        public void Dispose()
        {
            File.Delete(Path);
        }
    }
}
