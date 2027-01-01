using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using OplusEdlTool.Services;
using Payload_Dumper_C_.Core;
using VioletToolBox.Bridge;
using WpfApp1;
using Xunit;

namespace VioletToolBox.Tests;

public sealed class WholeRomPolicyTests
{
    private static readonly Dictionary<string, ulong> Capacities = new()
    {
        ["boot"] = 64UL * 1024 * 1024,
        ["vendor_boot"] = 32UL * 1024 * 1024,
        ["system"] = 2UL * 1024 * 1024 * 1024,
        ["modem"] = 96UL * 1024 * 1024,
    };

    [Fact]
    public void SyntheticGptFixture_DrivesPolicyDecisions()
    {
        var gptPath = Path.Combine(Path.GetTempPath(), $"vtb_gpt_{Guid.NewGuid():N}.bin");
        File.WriteAllBytes(gptPath, BuildSyntheticGpt());

        try
        {
            var parsed = new GptParser().TryParseGpt(gptPath, 4096);
            Assert.Equal(GptParseStatus.Success, parsed.Status);

            var capacities = parsed.Partitions.ToDictionary(
                partition => partition.Label,
                partition => (ulong)(partition.SizeInKB * 1024),
                StringComparer.OrdinalIgnoreCase);

            var accepted = WholeRomPolicy.Evaluate(
                new List<(string Name, ulong ImageSize)> { ("boot", 32UL * 1024 * 1024) },
                capacities);
            Assert.False(accepted.Blocked);

            var withProtected = WholeRomPolicy.Evaluate(
                new List<(string Name, ulong ImageSize)> { ("boot", 32UL * 1024 * 1024), ("persist", 4096) },
                capacities);
            Assert.False(withProtected.Blocked);
            Assert.Contains("persist", withProtected.SkippedPartitions, StringComparer.OrdinalIgnoreCase);

            var unknown = WholeRomPolicy.Evaluate(
                new List<(string Name, ulong ImageSize)> { ("ghost", 1024) },
                capacities);
            Assert.True(unknown.Blocked);
        }
        finally
        {
            File.Delete(gptPath);
        }
    }

    /// <summary>
    /// Builds a 512-byte-sector synthetic GPT image: header at LBA 1 and four
    /// 128-byte entries at LBA 2. No CRC is written because the parser validates
    /// structure and ranges, not the header checksum.
    /// </summary>
    private static byte[] BuildSyntheticGpt()
    {
        const int sectorSize = 512;
        const int entryCount = 4;
        const int entrySize = 128;
        var image = new byte[sectorSize * 4];

        var header = Encoding.ASCII.GetBytes("EFI PART");
        Buffer.BlockCopy(header, 0, image, sectorSize, header.Length);
        BitConverter.GetBytes((uint)92).CopyTo(image, sectorSize + 12);
        BitConverter.GetBytes(2UL).CopyTo(image, sectorSize + 72);
        BitConverter.GetBytes((uint)entryCount).CopyTo(image, sectorSize + 80);
        BitConverter.GetBytes((uint)entrySize).CopyTo(image, sectorSize + 84);

        WriteEntry(image, sectorSize * 2, 0, entrySize, "boot", 100UL, 100UL + 131071UL);
        WriteEntry(image, sectorSize * 2, 1, entrySize, "persist", 200UL, 200UL + 1023UL);
        WriteEntry(image, sectorSize * 2, 2, entrySize, "modem", 300UL, 300UL + 196607UL);
        WriteEntry(image, sectorSize * 2, 3, entrySize, "system", 400UL, 400UL + 4194303UL);

        var entryBytes = entryCount * entrySize;
        BitConverter.GetBytes(Crc32.Compute(new ReadOnlySpan<byte>(image, sectorSize * 2, entryBytes)))
            .CopyTo(image, sectorSize + 88);
        var headerCopy = new ReadOnlySpan<byte>(image, sectorSize, 92).ToArray();
        BitConverter.GetBytes(0u).CopyTo(headerCopy, 16);
        BitConverter.GetBytes(Crc32.Compute(headerCopy)).CopyTo(image, sectorSize + 16);

        return image;
    }

    private static void WriteEntry(
        byte[] image, int entriesOffset, int index, int entrySize, string name, ulong startLba, ulong endLba)
    {
        int offset = entriesOffset + index * entrySize;
        // The parser treats an all-zero 16-byte type GUID as an empty entry slot.
        image[offset] = 0x01;
        image[offset + 1] = 0x02;
        BitConverter.GetBytes(startLba).CopyTo(image, offset + 32);
        BitConverter.GetBytes(endLba).CopyTo(image, offset + 40);

        var nameBytes = Encoding.Unicode.GetBytes(name);
        Buffer.BlockCopy(nameBytes, 0, image, offset + 56, Math.Min(nameBytes.Length, 72));
    }

    [Fact]
    public void Accepted_PartitionWithinCapacity_IsNotBlocked()
    {
        var package = new List<(string Name, ulong ImageSize)>
        {
            ("boot", 32UL * 1024 * 1024),
        };

        var result = WholeRomPolicy.Evaluate(package, Capacities);

        Assert.False(result.Blocked);
        Assert.Single(result.Decisions);
        Assert.Equal(WholeRomPolicy.Verdict.Accepted, result.Decisions[0].Verdict);
        Assert.Empty(result.SkippedPartitions);
        Assert.Null(result.RejectReason);
    }

    [Fact]
    public void NeverWrite_Partition_IsSkipped_AndReported()
    {
        var package = new List<(string Name, ulong ImageSize)>
        {
            ("persist", 4096),
            ("nvdata", 4096),
            ("modemst1", 4096),
            ("frp_bak", 4096),
            ("apdp", 4096),
            ("msadp", 4096),
        };

        var result = WholeRomPolicy.Evaluate(package, Capacities);

        Assert.False(result.Blocked);
        Assert.All(result.Decisions, d => Assert.Equal(WholeRomPolicy.Verdict.Skipped, d.Verdict));
        Assert.Equal(6, result.SkippedPartitions.Count);
    }

    [Fact]
    public void Unknown_Partition_IsRejected_NotSilentlySkipped()
    {
        var package = new List<(string Name, ulong ImageSize)>
        {
            ("boot", 32UL * 1024 * 1024),
            ("does_not_exist", 1024),
        };

        var result = WholeRomPolicy.Evaluate(package, Capacities);

        Assert.True(result.Blocked);
        Assert.Contains(result.Decisions, d => d.Partition == "does_not_exist" && d.Verdict == WholeRomPolicy.Verdict.Rejected);
        Assert.NotNull(result.RejectReason);
    }

    [Fact]
    public void Oversized_Image_IsRejected()
    {
        var package = new List<(string Name, ulong ImageSize)>
        {
            ("boot", 128UL * 1024 * 1024),
        };

        var result = WholeRomPolicy.Evaluate(package, Capacities);

        Assert.True(result.Blocked);
        var decision = Assert.Single(result.Decisions);
        Assert.Equal(WholeRomPolicy.Verdict.Rejected, decision.Verdict);
    }

    [Fact]
    public void Empty_Package_IsRejected()
    {
        var result = WholeRomPolicy.Evaluate(new List<(string Name, ulong ImageSize)>(), Capacities);

        Assert.True(result.Blocked);
        Assert.NotNull(result.RejectReason);
    }

    [Fact]
    public void Duplicate_Partition_IsRejected()
    {
        var package = new List<(string Name, ulong ImageSize)>
        {
            ("boot", 32UL * 1024 * 1024),
            ("BOOT", 32UL * 1024 * 1024),
        };

        var result = WholeRomPolicy.Evaluate(package, Capacities);

        Assert.True(result.Blocked);
        Assert.Contains(result.Decisions, d => d.Verdict == WholeRomPolicy.Verdict.Rejected && d.Partition == "BOOT");
    }

    [Fact]
    public void GptTableEntry_IsRejected()
    {
        var capacities = new Dictionary<string, ulong>(Capacities) { ["PrimaryGPT"] = 1024 * 1024 };
        var package = new List<(string Name, ulong ImageSize)> { ("PrimaryGPT", 1024) };

        var result = WholeRomPolicy.Evaluate(package, capacities);

        Assert.True(result.Blocked);
        Assert.Equal(WholeRomPolicy.Verdict.Rejected, result.Decisions[0].Verdict);
    }

    [Fact]
    public void Empty_CriticalPartitionImage_IsRejected()
    {
        var package = new List<(string Name, ulong ImageSize)> { ("boot_a", 0) };

        var result = WholeRomPolicy.Evaluate(package, Capacities);

        Assert.True(result.Blocked);
        Assert.Equal(WholeRomPolicy.Verdict.Rejected, result.Decisions[0].Verdict);
    }

    [Fact]
    public void SlotSuffix_MatchesBaseNameCapacity()
    {
        var package = new List<(string Name, ulong ImageSize)>
        {
            ("boot_a", 32UL * 1024 * 1024),
            ("vendor_boot_b", 16UL * 1024 * 1024),
        };

        var result = WholeRomPolicy.Evaluate(package, Capacities);

        Assert.False(result.Blocked);
        Assert.All(result.Decisions, d => Assert.Equal(WholeRomPolicy.Verdict.Accepted, d.Verdict));
    }
}
