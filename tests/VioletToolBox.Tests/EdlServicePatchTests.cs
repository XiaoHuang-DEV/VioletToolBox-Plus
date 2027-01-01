using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OplusEdlTool.Services;
using Payload_Dumper_C_.Core;
using VioletToolBox.Core.Firehose;
using VioletToolBox.Core.Platform;
using Xunit;

namespace VioletToolBox.Tests.Firehose
{
    public sealed class EdlServiceNativePatchTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "violet_edl_patch_" + Guid.NewGuid().ToString("N"));
        private readonly List<string> _logs = new();
        private static readonly int[] GptLunZero = [0];

        private const string RealPatchXml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <patches xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
              <patch SECTOR_SIZE_IN_BYTES="4096" byte_offset="52" filename="DISK" physical_partition_number="0" size_in_bytes="8" start_sector="NUM_DISK_SECTORS-1." value="NUM_DISK_SECTORS-34." what="Update Backup Header Disk Signature"/>
              <patch SECTOR_SIZE_IN_BYTES="4096" byte_offset="0" filename="gpt_main0.bin" physical_partition_number="0" size_in_bytes="48" start_sector="1" value="CRC32(2,4096)" what="Update Primary Header CRC"/>
              <patch SECTOR_SIZE_IN_BYTES="4096" byte_offset="88" filename="gpt_backup0.bin" physical_partition_number="0" size_in_bytes="8" start_sector="2" value="0" what="Zero Out Header CRC in Backup Header"/>
              <patch SECTOR_SIZE_IN_BYTES="4096" byte_offset="16" filename="DISK" physical_partition_number="1" size_in_bytes="4" start_sector="NUM_DISK_SECTORS-2." value="0" what="Reset Cookie"/>
            </patches>
            """;

        private const string LocalOnlyPatchXml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <patches>
              <patch SECTOR_SIZE_IN_BYTES="4096" byte_offset="0" filename="gpt_main0.bin" physical_partition_number="0" size_in_bytes="48" start_sector="1" value="CRC32(2,4096)" what="Update Primary Header CRC"/>
              <patch SECTOR_SIZE_IN_BYTES="4096" byte_offset="88" filename="gpt_backup0.bin" physical_partition_number="0" size_in_bytes="8" start_sector="2" value="0" what="Zero Out Header CRC in Backup Header"/>
            </patches>
            """;

        private const string RawProgramXml = """
            <?xml version="1.0" ?>
            <data>
              <program SECTOR_SIZE_IN_BYTES="512" filename="boot.bin" label="boot" num_partition_sectors="2" physical_partition_number="0" start_sector="100" sparse="false"/>
            </data>
            """;

        private const string MixedXml = """
            <?xml version="1.0" ?>
            <data>
              <program SECTOR_SIZE_IN_BYTES="512" filename="boot.bin" label="boot" num_partition_sectors="2" physical_partition_number="0" start_sector="100" sparse="false"/>
              <patch SECTOR_SIZE_IN_BYTES="4096" byte_offset="52" filename="DISK" physical_partition_number="0" size_in_bytes="8" start_sector="NUM_DISK_SECTORS-1." value="NUM_DISK_SECTORS-34." what="Update Backup Header Disk Signature"/>
            </data>
            """;

        public EdlServiceNativePatchTests() => Directory.CreateDirectory(_dir);

        private static byte[] MakeDevicePacket(uint command, byte[] payload)
        {
            var packet = new byte[SaharaProtocol.HeaderSize + payload.Length];
            BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(0), command);
            BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(4), (uint)packet.Length);
            payload.CopyTo(packet.AsSpan(SaharaProtocol.HeaderSize));
            return packet;
        }

        private static byte[] HelloPacket()
        {
            var payload = new byte[40];
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(0), 2);
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(4), 1);
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(8), 0x10000);
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(12), SaharaProtocol.ModeImageTxPending);
            return MakeDevicePacket(SaharaProtocol.CommandHello, payload);
        }

        private static byte[] EndOfImagePacket(uint imageId, uint status)
        {
            var payload = new byte[8];
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(0), imageId);
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(4), status);
            return MakeDevicePacket(SaharaProtocol.CommandEndOfImage, payload);
        }

        private static byte[] DoneResponsePacket(uint status)
        {
            var payload = new byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(0), status);
            return MakeDevicePacket(SaharaProtocol.CommandDoneResponse, payload);
        }

        private static byte[] AckResponse() => Encoding.UTF8.GetBytes("<response value=\"ACK\" />");

        private (EdlService Service, FakeUsbTransport Fake) CreateConnectedService(string storage = "ufs")
        {
            var fake = new FakeUsbTransport();
            fake.Inbound.Enqueue(HelloPacket());
            fake.Inbound.Enqueue(EndOfImagePacket(13, SaharaProtocol.StatusSuccess));
            fake.Inbound.Enqueue(DoneResponsePacket(SaharaProtocol.DoneStatusComplete));
            var transport = new EdlTransport(fake, _logs.Add);
            var programmer = Path.Combine(_dir, "programmer.bin");
            File.WriteAllBytes(programmer, new byte[64]);
            transport.EnterFirehoseAsync(programmer, CancellationToken.None).GetAwaiter().GetResult();

            EdlService.ResetNativeTransport();
            EdlService.NativeTransportFactory = () => transport;
            var service = new EdlService(_logs.Add) { StorageType = storage };
            return (service, fake);
        }

        private string WriteFile(string name, string content)
        {
            var path = Path.Combine(_dir, name);
            File.WriteAllText(path, content);
            return path;
        }

        private string WriteImage(string name, int bytes)
        {
            var path = Path.Combine(_dir, name);
            var data = new byte[bytes];
            for (var i = 0; i < bytes; i++) data[i] = (byte)((i * 17 + 3) % 251);
            File.WriteAllBytes(path, data);
            return path;
        }

        private static List<string> XmlOutbound(FakeUsbTransport fake) =>
            fake.Outbound
                .Select(packet => Encoding.UTF8.GetString(packet))
                .Where(text => text.StartsWith("<?xml", StringComparison.Ordinal))
                .ToList();

        [Fact]
        public async Task RealPatchXmlNativeBranchSendsOnlyDiskPatches()
        {
            if (!PlatformInfo.UseNativeEdlTransport) return;
            var (service, fake) = CreateConnectedService();
            var patchPath = WriteFile("patch0.xml", RealPatchXml);
            fake.Inbound.Enqueue(AckResponse());
            fake.Inbound.Enqueue(AckResponse());

            var ok = await service.WritePatchXmlAsync("port-unused", patchPath, "", cancellationToken: CancellationToken.None);

            Assert.True(ok);
            var commands = XmlOutbound(fake);
            Assert.Equal(2, commands.Count);
            Assert.All(commands, command =>
            {
                Assert.StartsWith("<?xml version=\"1.0\" ?><data><patch ", command, StringComparison.Ordinal);
                Assert.EndsWith("/></data>", command, StringComparison.Ordinal);
                Assert.Contains("filename=\"DISK\"", command, StringComparison.Ordinal);
            });
            Assert.Contains(commands, command =>
                command.Contains("start_sector=\"NUM_DISK_SECTORS-1.\"", StringComparison.Ordinal) &&
                command.Contains("value=\"NUM_DISK_SECTORS-34.\"", StringComparison.Ordinal) &&
                command.Contains("physical_partition_number=\"0\"", StringComparison.Ordinal));
            Assert.Contains(commands, command =>
                command.Contains("start_sector=\"NUM_DISK_SECTORS-2.\"", StringComparison.Ordinal) &&
                command.Contains("physical_partition_number=\"1\"", StringComparison.Ordinal));
            Assert.DoesNotContain(commands, command => command.Contains("gpt_main0.bin", StringComparison.Ordinal));
            Assert.DoesNotContain(commands, command => command.Contains("gpt_backup0.bin", StringComparison.Ordinal));
            Assert.Contains(_logs, line => line.Contains("跳过本地文件补丁", StringComparison.Ordinal)
                && line.Contains("gpt_main0.bin", StringComparison.Ordinal));
            Assert.Contains(_logs, line => line.Contains("跳过本地文件补丁", StringComparison.Ordinal)
                && line.Contains("gpt_backup0.bin", StringComparison.Ordinal));
            Assert.Contains(_logs, line => line.Contains("补丁处理完成：下发 2 条 DISK 补丁，跳过 2 条本地文件补丁", StringComparison.Ordinal));
        }

        [Fact]
        public async Task PatchXmlWithOnlyLocalFilesSucceedsWithoutDeviceCommands()
        {
            if (!PlatformInfo.UseNativeEdlTransport) return;
            var (service, fake) = CreateConnectedService();
            var patchPath = WriteFile("patch1.xml", LocalOnlyPatchXml);

            var ok = await service.WritePatchXmlAsync("port-unused", patchPath, "", cancellationToken: CancellationToken.None);

            Assert.True(ok);
            Assert.Empty(XmlOutbound(fake));
            Assert.Contains(_logs, line => line.Contains("补丁处理完成：下发 0 条 DISK 补丁，跳过 2 条本地文件补丁", StringComparison.Ordinal));
        }

        [Fact]
        public async Task DiskPatchNackFailsPatchApplication()
        {
            if (!PlatformInfo.UseNativeEdlTransport) return;
            var (service, fake) = CreateConnectedService();
            var patchPath = WriteFile("patch2.xml", """
                <?xml version="1.0" ?>
                <patches>
                  <patch SECTOR_SIZE_IN_BYTES="4096" byte_offset="52" filename="DISK" physical_partition_number="0" size_in_bytes="8" start_sector="NUM_DISK_SECTORS-1." value="NUM_DISK_SECTORS-34." what="Update Backup Header Disk Signature"/>
                </patches>
                """);
            fake.Inbound.Enqueue(Encoding.UTF8.GetBytes(
                "<data><log value=\"patch rejected\"/><response value=\"NACK\" /></data>"));

            var ok = await service.WritePatchXmlAsync("port-unused", patchPath, "", cancellationToken: CancellationToken.None);

            Assert.False(ok);
            Assert.Contains(_logs, line => line.Contains("Firehose 命令被设备拒绝", StringComparison.Ordinal)
                && line.Contains("patch rejected", StringComparison.Ordinal));
        }

        [Fact]
        public async Task RawProgramXmlNativeBranchStreamsProgramImage()
        {
            if (!PlatformInfo.UseNativeEdlTransport) return;
            var (service, fake) = CreateConnectedService();
            var imagePath = WriteImage("boot.bin", 1024);
            var image = File.ReadAllBytes(imagePath);
            var xmlPath = WriteFile("raw_write.xml", RawProgramXml);
            fake.Inbound.Enqueue(AckResponse());
            fake.Inbound.Enqueue(AckResponse());

            var ok = await service.WritePatchXmlAsync("port-unused", xmlPath, "", searchPath: _dir,
                cancellationToken: CancellationToken.None);

            Assert.True(ok);
            Assert.Contains(XmlOutbound(fake), command =>
                command.Contains("<program", StringComparison.Ordinal) &&
                command.Contains("start_sector=\"100\"", StringComparison.Ordinal) &&
                command.Contains("num_partition_sectors=\"2\"", StringComparison.Ordinal));
            Assert.Contains(fake.Outbound, packet => packet.SequenceEqual(image));
            Assert.DoesNotContain(_logs, line => line.Contains("跳过本地文件补丁", StringComparison.Ordinal));
        }

        [Fact]
        public async Task RawProgramXmlMissingImageFailsExplicitly()
        {
            if (!PlatformInfo.UseNativeEdlTransport) return;
            var (service, fake) = CreateConnectedService();
            var xmlPath = WriteFile("raw_write_missing.xml", RawProgramXml);

            var ok = await service.WritePatchXmlAsync("port-unused", xmlPath, "", searchPath: _dir,
                cancellationToken: CancellationToken.None);

            Assert.False(ok);
            Assert.Empty(XmlOutbound(fake));
            Assert.Contains(_logs, line => line.Contains("镜像文件不存在：boot.bin", StringComparison.Ordinal));
        }

        [Fact]
        public async Task MixedProgramAndPatchXmlAppliesBothBranches()
        {
            if (!PlatformInfo.UseNativeEdlTransport) return;
            var (service, fake) = CreateConnectedService();
            var imagePath = WriteImage("boot.bin", 1024);
            var image = File.ReadAllBytes(imagePath);
            var xmlPath = WriteFile("mixed.xml", MixedXml);
            fake.Inbound.Enqueue(AckResponse());
            fake.Inbound.Enqueue(AckResponse());
            fake.Inbound.Enqueue(AckResponse());

            var ok = await service.WritePatchXmlAsync("port-unused", xmlPath, "", searchPath: _dir,
                cancellationToken: CancellationToken.None);

            Assert.True(ok);
            var commands = XmlOutbound(fake);
            Assert.Contains(commands, command => command.Contains("<program", StringComparison.Ordinal));
            Assert.Contains(commands, command => command.Contains("<data><patch ", StringComparison.Ordinal));
            Assert.Contains(fake.Outbound, packet => packet.SequenceEqual(image));
            Assert.Contains(_logs, line => line.Contains("已下发设备补丁", StringComparison.Ordinal));
        }

        [Fact]
        public async Task FlashPartitionNormalAsyncNativeBranchDoesNotRequireToolsDirectory()
        {
            if (!PlatformInfo.UseNativeEdlTransport) return;
            var (service, fake) = CreateConnectedService(storage: "emmc");
            var imagePath = WriteImage("boot.img", 1024);
            var image = File.ReadAllBytes(imagePath);
            var partition = new PartitionEntry
            {
                Name = "boot",
                Lun = 0,
                FirstLBA = 100,
                LastLBA = 101,
                SizeBytes = 1024,
            };
            fake.Inbound.Enqueue(AckResponse());
            fake.Inbound.Enqueue(AckResponse());

            var ok = await service.FlashPartitionNormalAsync("port-unused", "", partition, imagePath,
                CancellationToken.None);

            Assert.True(ok);
            Assert.Contains(XmlOutbound(fake), command =>
                command.Contains("<program", StringComparison.Ordinal) &&
                command.Contains("start_sector=\"100\"", StringComparison.Ordinal) &&
                command.Contains("num_partition_sectors=\"2\"", StringComparison.Ordinal));
            Assert.Contains(fake.Outbound, packet => packet.SequenceEqual(image));
        }

        [Fact]
        public async Task FlashPartitionNormalAsyncRejectsUnalignedImageBeforeNativeTransfer()
        {
            if (!PlatformInfo.UseNativeEdlTransport) return;
            var (service, fake) = CreateConnectedService(storage: "emmc");
            var imagePath = WriteImage("boot_bad.img", 1000);
            var partition = new PartitionEntry
            {
                Name = "boot",
                Lun = 0,
                FirstLBA = 100,
                LastLBA = 101,
                SizeBytes = 1024,
            };

            var ex = await Assert.ThrowsAsync<InvalidOperationException>(
                () => service.FlashPartitionNormalAsync("port-unused", "", partition, imagePath, CancellationToken.None));

            Assert.Contains("镜像未按 512 字节扇区对齐", ex.Message, StringComparison.Ordinal);
            Assert.Empty(XmlOutbound(fake));
        }

        [Fact]
        public async Task PatchXmlFailureStopsBeforeRemainingPatchFiles()
        {
            if (!PlatformInfo.UseNativeEdlTransport) return;
            var (service, fake) = CreateConnectedService();
            WriteFile("patch0.xml", """
                <?xml version="1.0" ?>
                <patches>
                  <patch SECTOR_SIZE_IN_BYTES="4096" byte_offset="52" filename="DISK" physical_partition_number="0" size_in_bytes="8" start_sector="NUM_DISK_SECTORS-1." value="0" what="First"/>
                </patches>
                """);
            WriteFile("patch1.xml", """
                <?xml version="1.0" ?>
                <patches>
                  <patch SECTOR_SIZE_IN_BYTES="4096" byte_offset="52" filename="DISK" physical_partition_number="0" size_in_bytes="8" start_sector="NUM_DISK_SECTORS-1." value="0" what="Second"/>
                </patches>
                """);
            fake.Inbound.Enqueue(Encoding.UTF8.GetBytes(
                "<data><log value=\"first patch rejected\"/><response value=\"NACK\" /></data>"));

            var result = await service.WritePatchXmlsAsync(
                "port-unused",
                new[] { Path.Combine(_dir, "rawprogram0.xml"), Path.Combine(_dir, "rawprogram1.xml") },
                _dir,
                "",
                CancellationToken.None);

            Assert.Equal(2, result.Total);
            Assert.Equal(0, result.Success);
            Assert.Equal(1, result.Failed);
            Assert.Equal(0, result.Missing);
            Assert.Single(XmlOutbound(fake));
            Assert.Contains(_logs, line => line.Contains("aborting remaining patch files", StringComparison.Ordinal));
        }

        [Fact]
        public async Task MissingPatchXmlStopsRemainingPatchFiles()
        {
            if (!PlatformInfo.UseNativeEdlTransport) return;
            var (service, fake) = CreateConnectedService();
            WriteFile("patch1.xml", """
                <?xml version="1.0" ?>
                <patches>
                  <patch SECTOR_SIZE_IN_BYTES="4096" byte_offset="52" filename="DISK" physical_partition_number="0" size_in_bytes="8" start_sector="NUM_DISK_SECTORS-1." value="0" what="Second"/>
                </patches>
                """);

            var result = await service.WritePatchXmlsAsync(
                "port-unused",
                new[] { Path.Combine(_dir, "rawprogram0.xml"), Path.Combine(_dir, "rawprogram1.xml") },
                _dir,
                "",
                CancellationToken.None);

            Assert.Equal(2, result.Total);
            Assert.Equal(0, result.Success);
            Assert.Equal(0, result.Failed);
            Assert.Equal(1, result.Missing);
            Assert.Empty(XmlOutbound(fake));
            Assert.Contains(_logs, line => line.Contains("aborting remaining patch files", StringComparison.Ordinal));
        }

        [Fact]
        public async Task RawProgramWithUnresolvedSectorExpressionFailsBeforeWriting()
        {
            if (!PlatformInfo.UseNativeEdlTransport) return;
            var (service, fake) = CreateConnectedService();
            WriteImage("boot.bin", 4096);
            var xmlPath = WriteFile("rawprogram0.xml", """
                <?xml version="1.0" ?>
                <data>
                  <program SECTOR_SIZE_IN_BYTES="4096" filename="boot.bin" label="boot" num_partition_sectors="1" physical_partition_number="0" start_sector="100" sparse="false"/>
                  <program SECTOR_SIZE_IN_BYTES="4096" filename="boot.bin" label="recovery" num_partition_sectors="1" physical_partition_number="0" start_sector="NUM_DISK_SECTORS-6." sparse="false"/>
                </data>
                """);

            var ok = await service.WritePatchXmlAsync("port-unused", xmlPath, "", searchPath: _dir, cancellationToken: CancellationToken.None);

            Assert.False(ok);
            Assert.Empty(XmlOutbound(fake));
            Assert.Contains(_logs, line => line.Contains("start_sector 表达式未解析", StringComparison.Ordinal));
        }

        [Fact]
        public async Task RawProgramMissingStartSectorFailsBeforeWriting()
        {
            if (!PlatformInfo.UseNativeEdlTransport) return;
            var (service, fake) = CreateConnectedService();
            WriteImage("boot.bin", 1024);
            var xmlPath = WriteFile("rawprogram_missing_start.xml", """
                <?xml version="1.0" ?>
                <data>
                  <program SECTOR_SIZE_IN_BYTES="512" filename="boot.bin" label="boot" num_partition_sectors="2" physical_partition_number="0" sparse="false"/>
                </data>
                """);

            var ok = await service.WritePatchXmlAsync("port-unused", xmlPath, "", searchPath: _dir, cancellationToken: CancellationToken.None);

            Assert.False(ok);
            Assert.Empty(XmlOutbound(fake));
            Assert.Contains(_logs, line => line.Contains("缺少 start_sector", StringComparison.Ordinal));
        }

        [Theory]
        [InlineData("")]
        [InlineData("0")]
        [InlineData("-512")]
        [InlineData("abc")]
        public async Task RawProgramInvalidSectorSizeFailsBeforeWriting(string sectorSize)
        {
            if (!PlatformInfo.UseNativeEdlTransport) return;
            var (service, fake) = CreateConnectedService();
            WriteImage("boot.bin", 1024);
            var xmlPath = WriteFile("rawprogram_bad_sector.xml",
                "<?xml version=\"1.0\" ?><data>" +
                $"<program SECTOR_SIZE_IN_BYTES=\"{sectorSize}\" filename=\"boot.bin\" label=\"boot\" num_partition_sectors=\"2\" physical_partition_number=\"0\" start_sector=\"100\" sparse=\"false\"/>" +
                "</data>");

            var ok = await service.WritePatchXmlAsync("port-unused", xmlPath, "", searchPath: _dir, cancellationToken: CancellationToken.None);

            Assert.False(ok);
            Assert.Empty(XmlOutbound(fake));
            Assert.Contains(_logs, line => line.Contains("扇区大小非法", StringComparison.Ordinal));
        }

        [Theory]
        [InlineData("sparse=\"true\"", "sparse program")]
        [InlineData("file_sector_offset=\"1\"", "file_sector_offset")]
        [InlineData("file_sector_offset=\"bad\"", "file_sector_offset")]
        public async Task RawProgramUnsupportedAttributesFailBeforeWriting(string attribute, string expected)
        {
            if (!PlatformInfo.UseNativeEdlTransport) return;
            var (service, fake) = CreateConnectedService();
            WriteImage("boot.bin", 1024);
            var xmlPath = WriteFile("rawprogram_attr.xml",
                "<?xml version=\"1.0\" ?><data>" +
                $"<program SECTOR_SIZE_IN_BYTES=\"512\" filename=\"boot.bin\" label=\"boot\" num_partition_sectors=\"2\" physical_partition_number=\"0\" start_sector=\"100\" {attribute} />" +
                "</data>");

            var ok = await service.WritePatchXmlAsync("port-unused", xmlPath, "", searchPath: _dir, cancellationToken: CancellationToken.None);

            Assert.False(ok);
            Assert.Empty(XmlOutbound(fake));
            Assert.Contains(_logs, line => line.Contains(expected, StringComparison.Ordinal));
        }

        [Fact]
        public async Task RawProgramImageLargerThanDeclaredRangeFailsBeforeWriting()
        {
            if (!PlatformInfo.UseNativeEdlTransport) return;
            var (service, fake) = CreateConnectedService();
            WriteImage("boot.bin", 2048);
            var xmlPath = WriteFile("rawprogram_small_range.xml", """
                <?xml version="1.0" ?>
                <data>
                  <program SECTOR_SIZE_IN_BYTES="512" filename="boot.bin" label="boot" num_partition_sectors="2" physical_partition_number="0" start_sector="100" sparse="false"/>
                </data>
                """);

            var ok = await service.WritePatchXmlAsync("port-unused", xmlPath, "", searchPath: _dir, cancellationToken: CancellationToken.None);

            Assert.False(ok);
            Assert.Empty(XmlOutbound(fake));
            Assert.Contains(_logs, line => line.Contains("超过 program 声明的扇区范围", StringComparison.Ordinal));
        }

        [Fact]
        public async Task VerifyDeviceGptPairReadsBackupAndAcceptsConsistentPair()
        {
            if (!PlatformInfo.UseNativeEdlTransport) return;
            var (service, fake) = CreateConnectedService();
            var primary = BuildDeviceGpt(backup: false);
            var backup = BuildDeviceGpt(backup: true);
            EnqueueRead(fake, primary.Header);
            EnqueueRead(fake, primary.Entries);
            EnqueueRead(fake, backup.Header);
            EnqueueRead(fake, backup.Entries);

            await service.VerifyDeviceGptPairAsync("port-unused", GptLunZero, "", CancellationToken.None);

            var reads = XmlOutbound(fake).Where(command => command.Contains("<read ", StringComparison.Ordinal)).ToList();
            Assert.Equal(4, reads.Count);
            Assert.Contains(reads, command => command.Contains("start_sector=\"2\"", StringComparison.Ordinal));
            Assert.Contains(reads, command => command.Contains("start_sector=\"128\"", StringComparison.Ordinal));
            Assert.Contains(reads, command => command.Contains("start_sector=\"127\"", StringComparison.Ordinal));
        }

        [Fact]
        public async Task VerifyDeviceGptPairRejectsBackupEntryMismatch()
        {
            if (!PlatformInfo.UseNativeEdlTransport) return;
            var (service, fake) = CreateConnectedService();
            var primary = BuildDeviceGpt(backup: false);
            var backup = BuildDeviceGpt(backup: true, label: "system_a");
            EnqueueRead(fake, primary.Header);
            EnqueueRead(fake, primary.Entries);
            EnqueueRead(fake, backup.Header);
            EnqueueRead(fake, backup.Entries);

            var ex = await Assert.ThrowsAsync<InvalidOperationException>(
                () => service.VerifyDeviceGptPairAsync("port-unused", GptLunZero, "", CancellationToken.None));

            Assert.Contains("设备主备 GPT 复核失败", ex.Message, StringComparison.Ordinal);
            Assert.Contains("条目不一致", ex.Message, StringComparison.Ordinal);
        }

        private static (byte[] Header, byte[] Entries) BuildDeviceGpt(bool backup, int sectorSize = 4096, string label = "boot_a")
        {
            const int entryCount = 1;
            const int entrySize = 128;
            var entries = new byte[sectorSize];
            entries[0] = 0xAA;
            BinaryPrimitives.WriteUInt64LittleEndian(entries.AsSpan(32), 34UL);
            BinaryPrimitives.WriteUInt64LittleEndian(entries.AsSpan(40), 35UL);
            Encoding.Unicode.GetBytes(label).CopyTo(entries, 56);

            var header = new byte[sectorSize];
            var myLba = backup ? 128UL : 1UL;
            var altLba = backup ? 1UL : 128UL;
            var entryLba = backup ? 127UL : 2UL;
            var guidBytes = new Guid("11111111-2222-3333-4444-555555555555").ToByteArray();
            Encoding.ASCII.GetBytes("EFI PART").CopyTo(header, 0);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(12), 92);
            BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(24), myLba);
            BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(32), altLba);
            BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(40), 34UL);
            BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(48), 127UL);
            guidBytes.CopyTo(header.AsSpan(56));
            BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(72), entryLba);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(80), entryCount);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(84), entrySize);
            var entryCrc = Crc32.Compute(entries.AsSpan(0, entryCount * entrySize));
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(88), entryCrc);
            var headerCopy = header.AsSpan(0, 92).ToArray();
            BinaryPrimitives.WriteUInt32LittleEndian(headerCopy.AsSpan(16), 0);
            var headerCrc = Crc32.Compute(headerCopy);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(16), headerCrc);
            return (header, entries);
        }

        private static void EnqueueRead(FakeUsbTransport fake, byte[] data)
        {
            fake.Inbound.Enqueue(AckResponse());
            fake.Inbound.Enqueue(data);
            fake.Inbound.Enqueue(AckResponse());
        }

        public void Dispose()
        {
            EdlService.NativeTransportFactory = null;
            EdlService.ResetNativeTransport();
            if (Directory.Exists(_dir))
                Directory.Delete(_dir, true);
        }
    }
}
