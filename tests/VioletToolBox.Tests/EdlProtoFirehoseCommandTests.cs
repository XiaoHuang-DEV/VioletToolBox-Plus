using System;
using System.Text;
using VioletToolBox.Core.Firehose;
using Xunit;

namespace VioletToolBox.Tests.Firehose
{
    public sealed class EdlProtoFirehoseCommandTests
    {
        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(2)]
        public void SetBootableStorageDriveEmitsValue(int value)
        {
            var xml = FirehoseProtocol.BuildSetBootableStorageDrive(value);

            Assert.Contains("<setbootablestoragedrive", xml);
            Assert.Contains($"value=\"{value}\"", xml);
        }

        [Fact]
        public void SetBootableStorageDriveRejectsOutOfRangeValue()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => FirehoseProtocol.BuildSetBootableStorageDrive(3));
            Assert.Throws<ArgumentOutOfRangeException>(() => FirehoseProtocol.BuildSetBootableStorageDrive(-1));
        }

        [Fact]
        public void SigCommandCarriesTargetNameSizeAndVerbose()
        {
            var xml = FirehoseProtocol.BuildSigCommand("sig", 256, verbose: true);

            Assert.Contains("TargetName=\"sig\"", xml);
            Assert.Contains("size_in_bytes=\"256\"", xml);
            Assert.Contains("verbose=\"1\"", xml);
        }

        private const string RealPatchXml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <patches xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
              <patch SECTOR_SIZE_IN_BYTES="4096" byte_offset="52" filename="DISK" physical_partition_number="0" size_in_bytes="8" start_sector="NUM_DISK_SECTORS-1." value="NUM_DISK_SECTORS-34." what="Update Backup Header Disk Signature"/>
              <patch SECTOR_SIZE_IN_BYTES="4096" byte_offset="0" filename="gpt_main0.bin" physical_partition_number="0" size_in_bytes="48" start_sector="1" value="CRC32(2,4096)" what="Update Primary Header CRC"/>
              <patch SECTOR_SIZE_IN_BYTES="4096" byte_offset="88" filename="gpt_backup0.bin" physical_partition_number="0" size_in_bytes="8" start_sector="2" value="0" what="Zero Out Header CRC in Backup Header"/>
              <patch SECTOR_SIZE_IN_BYTES="4096" byte_offset="16" filename="DISK" physical_partition_number="1" size_in_bytes="4" start_sector="NUM_DISK_SECTORS-2." value="0" what="Reset Cookie"/>
            </patches>
            """;

        [Fact]
        public void RealPatchXmlParsesRawFieldsWithoutNumericConversion()
        {
            var entries = FirehosePatchCommand.Parse(RealPatchXml);

            Assert.Equal(4, entries.Count);
            var patch = entries[0];
            Assert.Equal("4096", patch.SectorSize);
            Assert.Equal("52", patch.ByteOffset);
            Assert.Equal("DISK", patch.FileName);
            Assert.Equal("0", patch.PhysicalPartitionNumber);
            Assert.Equal("8", patch.SizeInBytes);
            Assert.Equal("NUM_DISK_SECTORS-1.", patch.StartSector);
            Assert.Equal("NUM_DISK_SECTORS-34.", patch.Value);
            Assert.Equal("Update Backup Header Disk Signature", patch.What);
            Assert.True(patch.IsDiskPatch);
            Assert.StartsWith("<patch", patch.RawElement, StringComparison.Ordinal);
            Assert.Contains("what=\"Update Backup Header Disk Signature\"", patch.RawElement);

            Assert.False(entries[1].IsDiskPatch);
            Assert.Equal("gpt_main0.bin", entries[1].FileName);
            Assert.Equal("CRC32(2,4096)", entries[1].Value);
            Assert.Equal("gpt_backup0.bin", entries[2].FileName);
            Assert.True(entries[3].IsDiskPatch);
            Assert.Equal("1", entries[3].PhysicalPartitionNumber);
            Assert.Equal("NUM_DISK_SECTORS-2.", entries[3].StartSector);
        }

        [Fact]
        public void DiskPatchCommandWrapsRawElementIntoDataDocument()
        {
            var entries = FirehosePatchCommand.Parse(RealPatchXml);

            var command = FirehosePatchCommand.BuildDiskPatchCommand(entries[0]);

            Assert.StartsWith("<?xml version=\"1.0\" ?><data><patch ", command, StringComparison.Ordinal);
            Assert.EndsWith("/></data>", command, StringComparison.Ordinal);
            var doc = System.Xml.Linq.XDocument.Parse(command);
            Assert.Equal("data", doc.Root!.Name.LocalName);
            var patch = Assert.Single(doc.Root.Elements("patch"));
            Assert.Equal("DISK", (string?)patch.Attribute("filename"));
            Assert.Equal("NUM_DISK_SECTORS-1.", (string?)patch.Attribute("start_sector"));
            Assert.Equal("NUM_DISK_SECTORS-34.", (string?)patch.Attribute("value"));
            Assert.Equal("52", (string?)patch.Attribute("byte_offset"));
            Assert.Equal("8", (string?)patch.Attribute("size_in_bytes"));
            Assert.Equal("4096", (string?)patch.Attribute("SECTOR_SIZE_IN_BYTES"));
            Assert.Equal("Update Backup Header Disk Signature", (string?)patch.Attribute("what"));
        }

        [Fact]
        public void DiskPatchCommandRejectsLocalFilePatch()
        {
            var entries = FirehosePatchCommand.Parse(RealPatchXml);

            var ex = Assert.Throws<EdlTransportException>(
                () => FirehosePatchCommand.BuildDiskPatchCommand(entries[1]));
            Assert.Contains("DISK", ex.Message, StringComparison.Ordinal);
        }

        [Fact]
        public void PlanDevicePatchesSendsOnlyDiskPatchesAndSkipsLocalFiles()
        {
            var entries = FirehosePatchCommand.Parse(RealPatchXml);

            var plan = FirehosePatchCommand.PlanDevicePatches(entries);

            Assert.Equal(2, plan.DiskCommands.Count);
            Assert.Equal(2, plan.DiskPatches.Count);
            Assert.Equal(2, plan.SkippedLocalPatches.Count);
            Assert.Equal("gpt_main0.bin", plan.SkippedLocalPatches[0].FileName);
            Assert.Equal("gpt_backup0.bin", plan.SkippedLocalPatches[1].FileName);
            Assert.All(plan.DiskCommands, command => Assert.Contains("filename=\"DISK\"", command, StringComparison.Ordinal));
        }

        [Fact]
        public void DiskPatchDetectionIgnoresFileNameCase()
        {
            const string xml = "<patches><patch SECTOR_SIZE_IN_BYTES=\"512\" byte_offset=\"0\" filename=\"disk\" physical_partition_number=\"0\" size_in_bytes=\"4\" start_sector=\"1\" value=\"0\" what=\"x\"/></patches>";
            var entries = FirehosePatchCommand.Parse(xml);

            Assert.Single(entries);
            Assert.True(entries[0].IsDiskPatch);
            var command = FirehosePatchCommand.BuildDiskPatchCommand(entries[0]);
            Assert.StartsWith("<?xml version=\"1.0\" ?><data><patch ", command, StringComparison.Ordinal);
        }

        [Fact]
        public void PatchParseDetectsPatchNodesAndRejectsGarbage()
        {
            Assert.True(FirehosePatchCommand.ContainsPatch(RealPatchXml));
            Assert.True(FirehosePatchCommand.ContainsPatch("<data><patch label=\"p1\" /></data>"));
            Assert.False(FirehosePatchCommand.ContainsPatch("<data><program label=\"p1\" /></data>"));
            Assert.Throws<EdlTransportException>(() => FirehosePatchCommand.Parse(string.Empty));
        }

        [Fact]
        public void GptReadXmlBuildAndParseRoundTrip()
        {
            var reads = new[]
            {
                new UfsGptLunRead(0, 1, 1, 4096),
                new UfsGptLunRead(1, 1, 1, 4096),
            };

            var xml = UfsGptXml.BuildGptReadXml(reads);
            var parsed = UfsGptXml.ParseGptReadXml(xml);

            Assert.Equal(2, parsed.Count);
            Assert.Equal(0, parsed[0].Lun);
            Assert.Equal(1UL, parsed[0].StartSector);
            Assert.Equal(1UL, parsed[0].NumSectors);
            Assert.Equal(4096, parsed[0].SectorSize);
            Assert.Equal(1, parsed[1].Lun);
        }

        [Fact]
        public void SuperReadXmlCarriesSuperRange()
        {
            var xml = UfsGptXml.BuildSuperReadXml(100, 120, 4096, "gpt_main0.bin");

            Assert.Contains("label=\"super\"", xml);
            Assert.Contains("start_sector=\"100\"", xml);
            Assert.Contains("num_partition_sectors=\"120\"", xml);
        }

        [Fact]
        public void GptBlobParserDecodesSuperEntryWithCompleteFields()
        {
            const int sectorSize = 4096;
            var blob = BuildGptBlob(sectorSize, superFirstLba: 100, superLastLba: 199);

            var entries = UfsGptXml.ParseGptBlob(blob, sectorSize);

            Assert.Single(entries);
            var super = UfsGptXml.FindSuper(entries);
            Assert.NotNull(super);
            Assert.Equal("super", super!.Name);
            Assert.Equal(100UL, super.FirstLba);
            Assert.Equal(199UL, super.LastLba);
            Assert.Equal(100UL * sectorSize, super.SizeBytes);
            Assert.False(string.IsNullOrWhiteSpace(super.TypeGuid));
        }

        [Fact]
        public void GptBlobParserRejectsTruncatedBlob()
        {
            var shortBlob = new byte[64];
            Assert.Empty(UfsGptXml.ParseGptBlob(shortBlob, 4096));
        }

        private static byte[] BuildGptBlob(int sectorSize, ulong superFirstLba, ulong superLastLba)
        {
            var blob = new byte[(ulong)sectorSize * 3];
            var headerOffset = sectorSize;

            Encoding.ASCII.GetBytes("EFI PART").CopyTo(blob, headerOffset);
            BitConverter.GetBytes(2UL).CopyTo(blob, headerOffset + 72);
            BitConverter.GetBytes(1U).CopyTo(blob, headerOffset + 80);
            BitConverter.GetBytes(128U).CopyTo(blob, headerOffset + 84);

            var entryOffset = sectorSize * 2;
            var typeGuid = new byte[16];
            for (var i = 0; i < 16; i++) typeGuid[i] = (byte)(i + 1);
            typeGuid.CopyTo(blob, entryOffset);
            BitConverter.GetBytes(superFirstLba).CopyTo(blob, entryOffset + 32);
            BitConverter.GetBytes(superLastLba).CopyTo(blob, entryOffset + 40);

            var name = Encoding.Unicode.GetBytes("super");
            name.CopyTo(blob, entryOffset + 56);
            return blob;
        }
    }
}
