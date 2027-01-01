using System;
using System.Text;
using VioletToolBox.Core.Firehose;
using Xunit;

namespace VioletToolBox.Tests.Firehose
{
    public sealed class FirehoseProtocolTests
    {
        private static byte[] XmlBytes(string xml) => Encoding.UTF8.GetBytes(xml);

        [Fact]
        public void BuildProgramCarriesSectorRangeAndLabel()
        {
            var xml = FirehoseProtocol.BuildProgram(4096, "boot.img", 0, "boot", 100, 20);

            Assert.Contains("SECTOR_SIZE_IN_BYTES=\"4096\"", xml);
            Assert.Contains("filename=\"boot.img\"", xml);
            Assert.Contains("physical_partition_number=\"0\"", xml);
            Assert.Contains("label=\"boot\"", xml);
            Assert.Contains("start_sector=\"100\"", xml);
            Assert.Contains("num_partition_sectors=\"20\"", xml);
        }

        [Fact]
        public void BuildReadEmitsReadElementWithSectorRange()
        {
            var xml = FirehoseProtocol.BuildRead(512, 1, 200, 300, "out.img");

            Assert.Contains("<read", xml);
            Assert.DoesNotContain("<program", xml);
            Assert.Contains("SECTOR_SIZE_IN_BYTES=\"512\"", xml);
            Assert.Contains("filename=\"out.img\"", xml);
            Assert.Contains("physical_partition_number=\"1\"", xml);
            Assert.Contains("start_sector=\"200\"", xml);
            Assert.Contains("num_partition_sectors=\"300\"", xml);
        }

        [Fact]
        public void BuildEraseCarriesSectorRange()
        {
            var xml = FirehoseProtocol.BuildErase(512, "userdata", 1, 200, 300);

            Assert.Contains("SECTOR_SIZE_IN_BYTES=\"512\"", xml);
            Assert.Contains("label=\"userdata\"", xml);
            Assert.Contains("physical_partition_number=\"1\"", xml);
            Assert.Contains("start_sector=\"200\"", xml);
            Assert.Contains("num_partition_sectors=\"300\"", xml);
        }

        [Fact]
        public void BuildConfigureSelectsMemoryName()
        {
            var xml = FirehoseProtocol.BuildConfigure("ufs", 1048576, true);
            Assert.Contains("MemoryName=\"ufs\"", xml);
            Assert.Contains("MaxPayloadSizeToTargetInBytes=\"1048576\"", xml);
        }

        [Fact]
        public void SimpleCommandBuildersEmitKnownElements()
        {
            Assert.Contains("<power value=\"reset\"", FirehoseProtocol.BuildPowerReset());
            Assert.Contains("<format physical_partition_number=\"2\"", FirehoseProtocol.BuildFormat(2));
            Assert.Contains("<verify value=\"ping\"", FirehoseProtocol.BuildVerifyPing());
            Assert.Contains("<sha256init", FirehoseProtocol.BuildSha256Init());
        }

        [Fact]
        public void ParseResponseRecognizesAck()
        {
            var response = FirehoseProtocol.ParseResponse(XmlBytes("<response value=\"ACK\" />"));
            Assert.True(response.IsAck);
            Assert.False(response.IsNack);
            Assert.Equal("ACK", response.Value);
        }

        [Fact]
        public void ParseResponseCapturesNackLogs()
        {
            var xml = "<response value=\"NACK\"><log>partition out of range</log></response>";
            var response = FirehoseProtocol.ParseResponse(XmlBytes(xml));

            Assert.True(response.IsNack);
            Assert.Single(response.Logs);
            Assert.Contains("out of range", response.Logs[0]);
        }

        [Fact]
        public void ParseResponseReadsRawModeAndLogValueAttributes()
        {
            var xml = "<?xml version=\"1.0\" ?><data><response value=\"ACK\" rawmode=\"true\" />" +
                      "<log value=\"INFO: raw read ready\" /></data>";
            var response = FirehoseProtocol.ParseResponse(XmlBytes(xml));

            Assert.True(response.IsAck);
            Assert.True(response.RawMode);
            Assert.Single(response.Logs);
            Assert.Equal("INFO: raw read ready", response.Logs[0]);
        }

        [Fact]
        public void ParseResponseRejectsGarbage()
        {
            Assert.Throws<EdlTransportException>(() => FirehoseProtocol.ParseResponse(XmlBytes("not xml")));
            Assert.Throws<EdlTransportException>(() => FirehoseProtocol.ParseResponse(Array.Empty<byte>()));
        }

        [Fact]
        public void ParseProgramCommandsMapsEntries()
        {
            var xml = "<?xml version=\"1.0\" ?><data><program SECTOR_SIZE_IN_BYTES=\"4096\" filename=\"a.img\" " +
                      "physical_partition_number=\"3\" label=\"system\" start_sector=\"50\" num_partition_sectors=\"120\" /></data>";

            var entries = FirehoseProtocol.ParseProgramCommands(xml);
            Assert.Single(entries);
            var entry = entries[0];
            Assert.Equal("a.img", entry.FileName);
            Assert.Equal(3, entry.Lun);
            Assert.Equal(50ul, entry.StartSector);
            Assert.Equal(120ul, entry.NumSectors);
            Assert.Equal(4096, entry.SectorSize);
        }

        [Fact]
        public void ParseProgramCommandsPreservesStartSectorExpression()
        {
            var xml = "<data><program SECTOR_SIZE_IN_BYTES=\"4096\" filename=\"gpt_backup0.bin\" " +
                      "physical_partition_number=\"0\" label=\"BackupGPT\" start_sector=\"NUM_DISK_SECTORS-6.\" num_partition_sectors=\"6\" /></data>";

            var entry = Assert.Single(FirehoseProtocol.ParseProgramCommands(xml));
            Assert.Equal(0ul, entry.StartSector);
            Assert.Equal("NUM_DISK_SECTORS-6.", entry.StartSectorExpression);
        }

        [Fact]
        public void ParseProgramCommandsFlagsMissingAndUnsupportedAttributes()
        {
            var xml = "<data><program SECTOR_SIZE_IN_BYTES=\"\" filename=\"a.img\" physical_partition_number=\"0\" " +
                      "label=\"a\" num_partition_sectors=\"1\" sparse=\"true\" file_sector_offset=\"2\" /></data>";

            var entry = Assert.Single(FirehoseProtocol.ParseProgramCommands(xml));
            Assert.False(entry.HasStartSector);
            Assert.Null(entry.StartSectorExpression);
            Assert.False(entry.HasValidSectorSize);
            Assert.True(entry.Sparse);
            Assert.Equal(2ul, entry.FileSectorOffset);
        }

        [Fact]
        public void ContainsPatchCommandDetectsPatchNodes()
        {
            Assert.True(FirehoseProtocol.ContainsPatchCommand("<data><patch label=\"p1\" /></data>"));
            Assert.False(FirehoseProtocol.ContainsPatchCommand("<data><program label=\"p1\" /></data>"));
        }

        [Theory]
        [InlineData(5120, 512, 10)]
        [InlineData(5121, 512, 11)]
        [InlineData(0, 512, 0)]
        public void SectorsForBytesCeilingDivides(ulong bytes, int sectorSize, ulong expected)
        {
            Assert.Equal(expected, FirehoseProtocol.SectorsForBytes(bytes, sectorSize));
        }

        [Fact]
        public void BytesForSectorsMultiplies()
        {
            Assert.Equal(5120ul, FirehoseProtocol.BytesForSectors(10, 512));
            Assert.Equal(8192ul, FirehoseProtocol.BytesForSectors(2, 4096));
        }

        [Fact]
        public void EscapeEncodesXmlSpecialCharacters()
        {
            Assert.Equal("a &amp; b", FirehoseProtocol.Escape("a & b"));
            Assert.Equal("a&quot;b", FirehoseProtocol.Escape("a\"b"));
        }
    }
}
