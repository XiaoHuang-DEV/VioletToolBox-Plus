using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using OplusEdlTool.Services;
using Payload_Dumper_C_.Core;
using VioletToolBox.Edl;
using VioletToolBox.Bridge;
using WpfApp1;
using Xunit;

namespace VioletToolBox.Tests;

public sealed class GptCandidateValidatorTests
{
    [Fact]
    public void BuildGptOnlyXmlRewritesResolvedStartSector()
    {
        var dir = Path.Combine(Path.GetTempPath(), "vtb_gpt_xml_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var source = Path.Combine(dir, "rawprogram0.xml");
            File.WriteAllText(source, """
                <?xml version="1.0" ?>
                <data>
                  <program SECTOR_SIZE_IN_BYTES="4096" filename="gpt_main0.bin" label="PrimaryGPT" num_partition_sectors="6" physical_partition_number="0" start_sector="0" />
                  <program SECTOR_SIZE_IN_BYTES="4096" filename="gpt_backup0.bin" label="BackupGPT" num_partition_sectors="6" physical_partition_number="0" start_sector="NUM_DISK_SECTORS-6." />
                  <program SECTOR_SIZE_IN_BYTES="4096" filename="boot.img" label="boot" num_partition_sectors="2" physical_partition_number="0" start_sector="100" />
                </data>
                """);
            var resolved = new Dictionary<string, ulong>(StringComparer.Ordinal)
            {
                [GptPackageXml.GptProgramKey(0, "gpt_main0.bin", true)] = 0UL,
                [GptPackageXml.GptProgramKey(0, "gpt_backup0.bin", false)] = 994UL,
            };

            var output = GptPackageXml.BuildGptOnlyXml(source, dir, resolved);

            Assert.NotNull(output);
            var doc = XDocument.Load(output!);
            var programs = doc.Root!.Elements("program").ToList();
            Assert.Equal(2, programs.Count);
            Assert.Equal("0", (string?)programs[0].Attribute("start_sector"));
            Assert.Equal("994", (string?)programs[1].Attribute("start_sector"));
            Assert.DoesNotContain(programs, program => program.Attribute("label")?.Value == "boot");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void ResolvesNumDiskSectorsExpressionForBackupProgram()
    {
        var guid = Guid.NewGuid();
        var primary = BuildGpt(guid: guid);
        var backup = BuildGpt(backup: true, entriesFirst: true, guid: guid);

        Assert.True(GptTableValidator.TryParseImage(primary, 512, out var p, out var pErr), pErr);
        Assert.True(GptTableValidator.TryParseImage(backup, 512, out var b, out var bErr), bErr);
        Assert.Equal(1UL, b!.AlternateLba);
        Assert.Equal(128UL, b.MyLba);

        var backupProgram = new GptTableValidator.GptProgramDescriptor(
            0, false, "gpt_backup0.bin", 0, 2, "NUM_DISK_SECTORS-2.");
        Assert.True(GptTableValidator.TryResolveProgramStart(backupProgram, p!.AlternateLba + 1, out var start, out var resolveErr), resolveErr);
        Assert.Equal(127UL, start);
        Assert.True(GptTableValidator.ValidateProgramRange(b, false, 0, start, 2, out var rangeErr), rangeErr);
    }

    [Theory]
    [InlineData("NUM_DISK_SECTORS-6.")]
    [InlineData("NUM_DISK_SECTORS+0")]
    [InlineData("NUM_DISK_SECTORS")]
    public void ResolvesSupportedNumDiskSectorsExpressions(string expression)
    {
        var program = new GptTableValidator.GptProgramDescriptor(
            0, false, "gpt_backup0.bin", 0, 6, expression);
        Assert.True(GptTableValidator.TryResolveProgramStart(program, 1000, out var start, out var err), err);
        Assert.True(start > 0 && start <= 1000);
    }

    [Theory]
    [InlineData("NUM_DISK_SECTORS*2")]
    [InlineData("NUM_DISK_SECTORS-2000")]
    [InlineData("0")]
    [InlineData("abc")]
    public void RejectsUnsupportedOrOutOfRangeSectorExpressions(string expression)
    {
        var program = new GptTableValidator.GptProgramDescriptor(
            0, false, "gpt_backup0.bin", 0, 6, expression);
        Assert.False(GptTableValidator.TryResolveProgramStart(program, 1000, out _, out _));
    }

    [Fact]
    public void RejectsNonReciprocalPrimaryBackupLbas()
    {
        var guid = Guid.NewGuid();
        var primaryBytes = BuildGpt(guid: guid);
        var backupBytes = BuildGpt(backup: true, entriesFirst: true, guid: guid);
        Assert.True(GptTableValidator.TryParseImage(primaryBytes, 512, out var primary, out var primaryError), primaryError);
        Assert.True(GptTableValidator.TryParseImage(backupBytes, 512, out var backup, out var backupError), backupError);

        var mismatched = new GptCandidateTable
        {
            DiskGuid = primary!.DiskGuid,
            MyLba = primary.MyLba,
            AlternateLba = primary.AlternateLba + 1,
            EntryLba = primary.EntryLba,
            LastUsableLba = primary.LastUsableLba,
            HeaderOffset = primary.HeaderOffset,
            EntryOffset = primary.EntryOffset,
            ImageBytes = primary.ImageBytes,
            SectorSize = primary.SectorSize,
            Entries = primary.Entries,
        };

        Assert.False(GptTableValidator.ValidateCandidatePair(0, mismatched, backup!, out var pairError));
        Assert.Contains("互指", pairError);
        var device = DeviceEntries(34, 35, "boot_a", 512);
        Assert.False(GptTableValidator.ValidatePair(0, mismatched, backup!, device, guid, out var liveError));
        Assert.Contains("互指", liveError);
    }

    [Fact]
    public void AcceptsCandidateIdenticalToDeviceWithMatchingGuid()
    {
        var guid = Guid.NewGuid();
        var primary = BuildGpt(sectorSize: 512, includeMbr: true, guid: guid);
        var backup = BuildGpt(backup: true, entriesFirst: true, guid: guid);
        var device = DeviceEntries(34, 35, "boot_a", 512);

        Assert.True(GptTableValidator.TryParseImage(primary, 512, out var p, out var pErr), pErr);
        Assert.True(GptTableValidator.TryParseImage(backup, 512, out var b, out var bErr), bErr);

        Assert.True(GptTableValidator.ValidatePair(0, p!, b!, device, guid, out var err), err);
        Assert.True(GptTableValidator.ValidateProgramRange(p!, true, 0, 0, 34, out var rangeErr), rangeErr);
        Assert.True(GptTableValidator.ValidateProgramRange(b!, false, 0, b!.EntryLba, 2, out rangeErr), rangeErr);
    }

    [Fact]
    public void ParsesEmmcMbrLayoutFixture()
    {
        var bytes = BuildGpt(sectorSize: 512, includeMbr: true, entryCount: 32, guid: Guid.NewGuid());

        Assert.True(GptTableValidator.TryParseImage(bytes, 512, out var table, out var err), err);
        Assert.Single(table!.Entries);
        Assert.Equal("boot_a", table.Entries[0].Label);
        Assert.Equal(34UL, table.Entries[0].FirstLba);
    }

    [Fact]
    public void ParsesUfsMbrLayoutFixture()
    {
        var bytes = BuildGpt(sectorSize: 4096, includeMbr: true, entryCount: 4, guid: Guid.NewGuid());

        Assert.True(GptTableValidator.TryParseImage(bytes, 4096, out var table, out var err), err);
        Assert.Single(table!.Entries);
        Assert.Equal("boot_a", table.Entries[0].Label);
    }

    [Fact]
    public void ParsesHeaderAtZeroFixture()
    {
        var bytes = BuildGpt(sectorSize: 512, includeMbr: false, guid: Guid.NewGuid());

        Assert.True(GptTableValidator.TryParseImage(bytes, 512, out var table, out var err), err);
        Assert.Single(table!.Entries);
        Assert.Equal(34UL, table.Entries[0].FirstLba);
    }

    [Fact]
    public void ParsesBackupEntriesFirstHeaderLastFixture()
    {
        var bytes = BuildGpt(backup: true, entriesFirst: true, guid: Guid.NewGuid());

        Assert.True(GptTableValidator.TryParseImage(bytes, 512, out var table, out var err), err);
        Assert.Single(table!.Entries);
        Assert.True(GptTableValidator.ValidateProgramRange(table, false, 0, table.EntryLba, 2, out var rangeErr), rangeErr);
    }

    [Fact]
    public void RejectsHeaderFirstBackupLayout()
    {
        var bytes = BuildGpt(backup: true, entriesFirst: false, guid: Guid.NewGuid());

        Assert.True(GptTableValidator.TryParseImage(bytes, 512, out var table, out var err), err);
        Assert.Single(table!.Entries);
        Assert.False(GptTableValidator.ValidateProgramRange(table!, false, 0, table!.AlternateLba, 2, out var rangeErr));
        Assert.Contains("逻辑备份布局", rangeErr);
    }

    [Fact]
    public void ProgramSetRejectsDuplicatePrimary()
    {
        var set = new[]
        {
            Desc(0, true, "gpt_main0.bin"),
            Desc(0, true, "gpt_main0_2.bin"),
            Desc(0, false, "gpt_backup0.bin"),
        };

        Assert.False(GptTableValidator.ValidateProgramSet(set, out var err));
        Assert.Contains("PrimaryGPT", err);
    }

    [Fact]
    public void ProgramSetRejectsDuplicateBackup()
    {
        var set = new[]
        {
            Desc(0, true, "gpt_main0.bin"),
            Desc(0, false, "gpt_backup0.bin"),
            Desc(0, false, "gpt_backup0_2.bin"),
        };

        Assert.False(GptTableValidator.ValidateProgramSet(set, out var err));
        Assert.Contains("BackupGPT", err);
    }

    [Fact]
    public void ProgramSetRejectsCrossXmlDuplicatePrimary()
    {
        // The same LUN primary declared in two source XMLs surfaces as two primary descriptors;
        // the gate rejects before any WritePatchXmlAsync call reaches the service.
        var set = new[]
        {
            Desc(0, true, "gpt_main0.xml"),
            Desc(0, true, "gpt_main0_other.xml"),
            Desc(0, false, "gpt_backup0.bin"),
        };

        Assert.False(GptTableValidator.ValidateProgramSet(set, out var err));
        Assert.Contains("PrimaryGPT", err);
    }

    [Fact]
    public void ProgramSetRejectsMissingBackup()
    {
        var set = new[] { Desc(0, true, "gpt_main0.bin") };

        Assert.False(GptTableValidator.ValidateProgramSet(set, out var err));
        Assert.Contains("BackupGPT", err);
    }

    [Fact]
    public void ProgramSetAcceptsExactOnePairPerLun()
    {
        var set = new[]
        {
            Desc(0, true, "gpt_main0.bin"),
            Desc(0, false, "gpt_backup0.bin"),
        };

        Assert.True(GptTableValidator.ValidateProgramSet(set, out var err), err);
    }

    private static GptTableValidator.GptProgramDescriptor Desc(int lun, bool primary, string file)
        => new(lun, primary, file, 0, 34);

    [Fact]
    public void RejectsForeignEntryWithDifferentLbaAndSize()
    {
        var guid = Guid.NewGuid();
        var primary = BuildGpt(startLba: 34, endLba: 40, guid: guid);
        var backup = BuildGpt(backup: true, entriesFirst: true, startLba: 34, endLba: 40, guid: guid);
        var device = DeviceEntries(34, 35, "boot_a", 512);

        Assert.True(GptTableValidator.TryParseImage(primary, 512, out var p, out var pErr), pErr);
        Assert.True(GptTableValidator.TryParseImage(backup, 512, out var b, out var bErr), bErr);

        Assert.False(GptTableValidator.ValidatePair(0, p!, b!, device, guid, out var err));
        Assert.Contains("不一致", err);
    }

    [Fact]
    public void RejectsWhenDeviceHasExtraEntry()
    {
        var guid = Guid.NewGuid();
        var primary = BuildGpt(guid: guid);
        var backup = BuildGpt(backup: true, entriesFirst: true, guid: guid);
        var device = new List<PartitionEntry>
        {
            DeviceEntry(34, 35, "boot_a", 512),
            DeviceEntry(100, 120, "system_a", 512),
        };

        Assert.True(GptTableValidator.TryParseImage(primary, 512, out var p, out var pErr), pErr);
        Assert.True(GptTableValidator.TryParseImage(backup, 512, out var b, out var bErr), bErr);

        Assert.False(GptTableValidator.ValidatePair(0, p!, b!, device, guid, out var err));
        Assert.Contains("条目数", err);
    }

    [Fact]
    public void RejectsGuidMismatch()
    {
        var guid = Guid.NewGuid();
        var primary = BuildGpt(guid: guid);
        var backup = BuildGpt(backup: true, entriesFirst: true, guid: guid);
        var device = DeviceEntries(34, 35, "boot_a", 512);

        Assert.True(GptTableValidator.TryParseImage(primary, 512, out var p, out var pErr), pErr);
        Assert.True(GptTableValidator.TryParseImage(backup, 512, out var b, out var bErr), bErr);

        Assert.False(GptTableValidator.ValidatePair(0, p!, b!, device, Guid.NewGuid(), out var err));
        Assert.Contains("GUID", err);
    }

    [Fact]
    public void AcceptsWhenDeviceGuidUnreadableWithMatchingEntries()
    {
        var guid = Guid.NewGuid();
        var primary = BuildGpt(guid: guid);
        var backup = BuildGpt(backup: true, entriesFirst: true, guid: guid);
        var device = DeviceEntries(34, 35, "boot_a", 512);

        Assert.True(GptTableValidator.TryParseImage(primary, 512, out var p, out var pErr), pErr);
        Assert.True(GptTableValidator.TryParseImage(backup, 512, out var b, out var bErr), bErr);

        Assert.True(GptTableValidator.ValidatePair(0, p!, b!, device, null, out var err), err);
    }

    [Fact]
    public void RejectsCorruptedEntryArrayCrc()
    {
        var bytes = BuildGpt();
        bytes[1024 + 40] ^= 0xFF;

        Assert.False(GptTableValidator.TryParseImage(bytes, 512, out _, out var err));
        Assert.Contains("条目区 CRC32", err);
    }

    [Fact]
    public void RejectsCorruptedHeaderCrc()
    {
        var bytes = BuildGpt();
        bytes[512 + 60] ^= 0xFF;

        Assert.False(GptTableValidator.TryParseImage(bytes, 512, out _, out var err));
        Assert.Contains("头 CRC32", err);
    }

    [Fact]
    public void RejectsEntryLbaBeyondLastUsable()
    {
        var bytes = BuildGpt(startLba: 34, endLba: 1000, guid: Guid.NewGuid());

        Assert.False(GptTableValidator.TryParseImage(bytes, 512, out _, out var err));
        Assert.Contains("可用 LBA", err);
    }

    [Fact]
    public void RejectsPrimaryBackupEntryMismatch()
    {
        var guid = Guid.NewGuid();
        var primary = BuildGpt(startLba: 34, endLba: 35, guid: guid);
        var backup = BuildGpt(backup: true, entriesFirst: true, startLba: 34, endLba: 40, guid: guid);
        var device = DeviceEntries(34, 35, "boot_a", 512);

        Assert.True(GptTableValidator.TryParseImage(primary, 512, out var p, out var pErr), pErr);
        Assert.True(GptTableValidator.TryParseImage(backup, 512, out var b, out var bErr), bErr);

        Assert.False(GptTableValidator.ValidatePair(0, p!, b!, device, null, out var err));
        Assert.Contains("主备 GPT 条目", err);
    }

    [Fact]
    public void RejectsNullOrMissingCandidateImage()
    {
        Assert.False(GptTableValidator.TryParseImage(null, 512, out _, out var nullErr));
        Assert.Contains("为空", nullErr);

        Assert.False(GptTableValidator.TryParseImage(Array.Empty<byte>(), 512, out _, out var emptyErr));
        Assert.Contains("为空", emptyErr);
    }

    [Fact]
    public void RejectsWrongSignature()
    {
        var bytes = BuildGpt();
        Encoding.ASCII.GetBytes("NOPE    ").CopyTo(bytes, 512);

        Assert.False(GptTableValidator.TryParseImage(bytes, 512, out _, out var err));
        Assert.Contains("签名", err);
    }

    [Fact]
    public void ProgramRangeRejectsPrimaryRangeThatMissesHeaderLba()
    {
        var primary = BuildGpt(guid: Guid.NewGuid());
        Assert.True(GptTableValidator.TryParseImage(primary, 512, out var p, out var err), err);

        Assert.False(GptTableValidator.ValidateProgramRange(p!, true, 0, 34, 34, out var rangeErr));
        Assert.Contains("未覆盖", rangeErr);
    }

    [Fact]
    public void ProgramRangeRejectsRangeSmallerThanImage()
    {
        var primary = BuildGpt(guid: Guid.NewGuid());
        Assert.True(GptTableValidator.TryParseImage(primary, 512, out var p, out var err), err);

        Assert.False(GptTableValidator.ValidateProgramRange(p!, true, 0, 0, 1, out var rangeErr));
        Assert.Contains("小于候选镜像", rangeErr);
    }

    [Fact]
    public void ProgramRangeRejectsBackupStartSectorZero()
    {
        var backup = BuildGpt(guid: Guid.NewGuid());
        Assert.True(GptTableValidator.TryParseImage(backup, 512, out var b, out var err), err);

        Assert.False(GptTableValidator.ValidateProgramRange(b!, false, 0, 0, 34, out var rangeErr));
        Assert.False(string.IsNullOrEmpty(rangeErr));
    }

    [Fact]
    public void ProgramRangeRejectsShiftedStartSector()
    {
        // Standard main image: MBR@0, header@1, entries@2. start=1 shifts the MBR onto the
        // header and the header onto the entry array; range coverage alone would miss this skew.
        var primary = BuildGpt(guid: Guid.NewGuid());
        Assert.True(GptTableValidator.TryParseImage(primary, 512, out var p, out var err), err);

        Assert.False(GptTableValidator.ValidateProgramRange(p!, true, 0, 1, 34, out var rangeErr));
        Assert.Contains("落点", rangeErr);
    }

    [Fact]
    public void ProgramRangeAcceptsHeaderAtZeroWithStartOne()
    {
        // Dumped gpt_lun style: header at image offset 0, so the program starts at LBA 1.
        var bytes = BuildGpt(includeMbr: false, guid: Guid.NewGuid());
        Assert.True(GptTableValidator.TryParseImage(bytes, 512, out var p, out var err), err);

        Assert.True(GptTableValidator.ValidateProgramRange(p!, true, 0, 1, 34, out var rangeErr), rangeErr);
    }

    [Fact]
    public void ProgramRangeRejectsOversizedPrimaryRange()
    {
        var primary = BuildGpt(guid: Guid.NewGuid());
        Assert.True(GptTableValidator.TryParseImage(primary, 512, out var p, out var err), err);

        Assert.False(GptTableValidator.ValidateProgramRange(p!, true, 0, 0, 100000, out var rangeErr));
        Assert.Contains("可用边界", rangeErr);
    }

    [Fact]
    public void ProgramRangeRejectsOversizedBackupRange()
    {
        var backup = BuildGpt(backup: true, entriesFirst: true, guid: Guid.NewGuid());
        Assert.True(GptTableValidator.TryParseImage(backup, 512, out var b, out var err), err);

        Assert.False(GptTableValidator.ValidateProgramRange(b!, false, 0, b!.EntryLba, 100000, out var rangeErr));
        Assert.Contains("备份头 LBA", rangeErr);
    }

    [Fact]
    public void RequireConfirmRejectsWrongOrMissingWord()
    {
        Assert.Throws<InvalidOperationException>(() => InvokeConfirm(new { confirm = "WRONG" }, "WRITE-GPT"));
        Assert.Throws<InvalidOperationException>(() => InvokeConfirm(new { }, "WRITE-GPT"));
    }

    [Fact]
    public void RequireConfirmAcceptsExactWord()
    {
        InvokeConfirm(new { confirm = "WRITE-GPT" }, "WRITE-GPT");
    }

    private static List<PartitionEntry> DeviceEntries(ulong firstLba, ulong lastLba, string label, int sectorSize)
        => new() { DeviceEntry(firstLba, lastLba, label, sectorSize) };

    private static PartitionEntry DeviceEntry(ulong firstLba, ulong lastLba, string label, int sectorSize)
    {
        var count = EdlBounds.TrySectorCount(firstLba, lastLba) ?? 0;
        EdlBounds.TrySectorBytes(count, sectorSize, out var sizeBytes);
        return new PartitionEntry
        {
            Name = label,
            Lun = 0,
            FirstLBA = firstLba,
            LastLBA = lastLba,
            SizeBytes = sizeBytes,
        };
    }

    private static byte[] BuildGpt(
        int sectorSize = 512,
        bool includeMbr = true,
        bool backup = false,
        bool entriesFirst = false,
        uint entryCount = 1,
        ulong startLba = 34,
        ulong endLba = 35,
        string label = "boot_a",
        Guid? guid = null)
    {
        const int entrySize = 128;
        int entryBytes = (int)entryCount * entrySize;
        ulong myLba = backup ? 128UL : 1UL;
        ulong altLba = backup ? 1UL : 128UL;
        ulong entryLba = backup ? myLba - 1 : 2UL;

        int headerOffset, entryOffset;
        if (backup && entriesFirst) { entryOffset = 0; headerOffset = sectorSize; }
        else if (backup) { headerOffset = 0; entryOffset = sectorSize; }
        else { headerOffset = includeMbr ? sectorSize : 0; entryOffset = headerOffset + sectorSize; }

        var data = new byte[Math.Max(entryOffset + entryBytes, headerOffset + sectorSize)];
        var guidBytes = (guid ?? Guid.NewGuid()).ToByteArray();

        Encoding.ASCII.GetBytes("EFI PART").CopyTo(data, headerOffset);
        BitConverter.GetBytes((uint)92).CopyTo(data, headerOffset + 12);
        BitConverter.GetBytes(myLba).CopyTo(data, headerOffset + 24);
        BitConverter.GetBytes(altLba).CopyTo(data, headerOffset + 32);
        BitConverter.GetBytes(34UL).CopyTo(data, headerOffset + 40);
        BitConverter.GetBytes(127UL).CopyTo(data, headerOffset + 48);
        guidBytes.CopyTo(data, headerOffset + 56);
        BitConverter.GetBytes(entryLba).CopyTo(data, headerOffset + 72);
        BitConverter.GetBytes(entryCount).CopyTo(data, headerOffset + 80);
        BitConverter.GetBytes((uint)entrySize).CopyTo(data, headerOffset + 84);

        var entry = new byte[entrySize];
        entry[0] = 0xAA;
        BitConverter.GetBytes(startLba).CopyTo(entry, 32);
        BitConverter.GetBytes(endLba).CopyTo(entry, 40);
        Encoding.Unicode.GetBytes(label).CopyTo(entry, 56);
        entry.CopyTo(data, entryOffset);

        var entryCrc = Crc32.Compute(new ReadOnlySpan<byte>(data, entryOffset, entryBytes));
        BitConverter.GetBytes(entryCrc).CopyTo(data, headerOffset + 88);

        var headerCopy = new ReadOnlySpan<byte>(data, headerOffset, 92).ToArray();
        BitConverter.GetBytes(0u).CopyTo(headerCopy, 16);
        var headerCrc = Crc32.Compute(headerCopy);
        BitConverter.GetBytes(headerCrc).CopyTo(data, headerOffset + 16);
        return data;
    }

    private static void InvokeConfirm(object request, string expected)
    {
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(request));
        WebUIBridge.RequireConfirm(doc.RootElement, expected);
    }
}
