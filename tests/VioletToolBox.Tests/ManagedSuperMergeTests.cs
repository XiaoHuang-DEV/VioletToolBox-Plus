using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using OplusEdlTool.Services;
using SuperFix.Core;
using VioletToolBox.Core.Firehose;
using Xunit;
using Yu.Modular.Qualcomm.Firehose.Parsers;

namespace VioletToolBox.Tests
{
    public sealed class ManagedSuperMergeTests : IDisposable
    {
        private const uint BlockSize = 4096;
        private const uint MetadataSize = 65536;
        private const ulong Alignment = 1024 * 1024;
        private static readonly string[] GroupNames = { "default", "main" };
        private static readonly string[] ReorderedGroupNames = { "main", "default" };
        private static readonly string[] PartitionNames = { "system", "product", "vendor" };
        private static readonly uint[] PartitionGroupIndexes = { 1, 1, 0 };
        private static readonly int[] ParserGroupIndexes = { 1, 1, 0 };
        private static readonly string[] ExpectedLpmakeArgs =
        {
            "--metadata-size", "65536",
            "--metadata-slots", "2",
            "--device", "super:900000",
            "--group", "default:0",
            "--group", "main:4294967296",
            "--partition", "system:readonly:1000:main",
            "--image", "system=/tmp/000_system.raw",
            "--partition", "vendor:readonly::default",
            "--image", "vendor=/tmp/001_vendor.raw",
            "--output", "/out/super.img"
        };

        private readonly string _root;

        public ManagedSuperMergeTests()
        {
            _root = Path.Combine(Path.GetTempPath(), "vtb-super-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
        }

        public void Dispose()
        {
            try { Directory.Delete(_root, true); } catch { }
        }

        [Fact]
        public async Task ManagedMergeWritesValidLpMetadataAndPartitionData()
        {
            if (OperatingSystem.IsWindows()) return; // Windows keeps the legacy lpmake path.
            string imagesDir = Path.Combine(_root, "images");
            Directory.CreateDirectory(imagesDir);

            byte[] systemData = Pattern(32768, 31, 7);
            byte[] rawPayload = Pattern(8192, 17, 3);
            byte[] productExpanded = BuildSparseExpansion(rawPayload, 0x11223344, 2, 1);
            byte[] vendorData = Pattern(8192, 13, 5);

            WriteBytes(imagesDir, "system.img", systemData);
            byte[] productSparse = BuildSparse(5,
                RawChunkData(rawPayload),
                FillChunk(0x11223344, 2),
                DontCareChunk(1),
                Crc32Chunk());
            WriteBytes(imagesDir, "product.img", productSparse);
            WriteBytes(imagesDir, "vendor.img", vendorData);

            var config = MakeConfig(
                8UL * 1024 * 1024,
                new (string, string?, string?, string)[]
                {
                    ("system", "system.img", "32768", "main"),
                    ("product", "product.img", "20480", "main"),
                    ("vendor", "vendor.img", "40960", "default")
                });

            var logs = new List<string>();
            var progress = new List<int>();
            var service = new SuperMergeService(logs.Add, progress.Add);

            bool ok = await service.MergeSuperAsync(imagesDir, config, imagesDir);

            Assert.True(ok);
            string superPath = Path.Combine(imagesDir, "super.img");
            Assert.True(File.Exists(superPath));
            Assert.False(File.Exists(superPath + ".partial"));
            Assert.False(File.Exists(Path.Combine(imagesDir, "simg2img.exe")));
            Assert.False(File.Exists(Path.Combine(imagesDir, "lpmake.exe")));
            Assert.Empty(Directory.GetDirectories(imagesDir, "violet_super_raw_*"));
            Assert.Contains(logs, line => line.Contains("super.img 合并完成"));
            Assert.NotEmpty(progress);
            Assert.Equal(100, progress[^1]);
            Assert.All(progress, value => Assert.InRange(value, 0, 100));
            for (int i = 1; i < progress.Count; i++)
                Assert.True(progress[i] >= progress[i - 1], "progress must be monotonic");

            // Metadata extracted by the repository template reader (checksum + relationship validation).
            LpMetadataTemplate template = LpMetadataTemplateReader.Read(superPath);
            Assert.Equal(MetadataSize, template.Geometry.MetadataMaxSize);
            Assert.Equal(2u, template.Geometry.MetadataSlotCount);
            Assert.Equal(BlockSize, template.Geometry.LogicalBlockSize);
            Assert.Equal(52u, template.Geometry.StructSize);
            Assert.Equal((ushort)10, template.Header.MajorVersion);
            Assert.Equal((ushort)0, template.Header.MinorVersion);
            Assert.Equal(128u, template.Header.HeaderSize);
            Assert.Equal(0u, template.Header.Flags);

            LpBlockDeviceInfo device = Assert.Single(template.BlockDevices);
            Assert.Equal("super", device.Name);
            Assert.Equal(8UL * 1024 * 1024, device.Size);
            Assert.Equal((uint)Alignment, device.Alignment);
            Assert.Equal(0u, device.AlignmentOffset);
            Assert.Equal((ulong)(Alignment / 512), device.FirstLogicalSector);
            Assert.Equal(0u, device.Flags);

            Assert.Equal(GroupNames, template.Groups.Select(group => group.Name));
            Assert.Equal(new ulong[] { 0, 8UL * 1024 * 1024 }, template.Groups.Select(group => group.MaximumSize));

            Assert.Equal(PartitionNames, template.Partitions.Select(p => p.Name));
            Assert.All(template.Partitions, p => Assert.Equal(1u, p.Attributes));
            Assert.Equal(PartitionGroupIndexes, template.Partitions.Select(p => p.GroupIndex));
            Assert.Equal(new ulong[] { 32768, 20480, 40960 }, template.Partitions.Select(p => p.Size));

            ulong systemOffset = Alignment;
            ulong productOffset = 2 * Alignment;
            ulong vendorOffset = 3 * Alignment;
            Assert.Equal(4, template.Extents.Count);
            AssertExtent(template.Extents[0], 64, 0, systemOffset / 512, 0);
            AssertExtent(template.Extents[1], 40, 0, productOffset / 512, 0);
            AssertExtent(template.Extents[2], 16, 0, vendorOffset / 512, 0);
            AssertExtent(template.Extents[3], 64, 1, 0, 0);

            long expectedLength = (long)(vendorOffset + 8192);
            Assert.Equal(expectedLength, new FileInfo(superPath).Length);

            Assert.Equal(systemData, ReadSlice(superPath, (long)systemOffset, systemData.Length));
            Assert.Equal(productExpanded, ReadSlice(superPath, (long)productOffset, productExpanded.Length));
            Assert.Equal(vendorData, ReadSlice(superPath, (long)vendorOffset, vendorData.Length));

            VerifyGeometryAndMetadataCopies(superPath, MetadataSize, 2, BlockSize);

            // Independent second parser from EdlVersionInfo.
            using (var reader = new FileByteReader(superPath))
            {
                var partitions = LpMetadataParser.Parse(reader);
                Assert.NotNull(partitions);
                Assert.Equal(PartitionNames, partitions!.Select(p => p.Name));
                Assert.Equal(new long[] { 64, 40, 80 }, partitions.Select(p => p.TotalSectors));
                Assert.Equal(ParserGroupIndexes, partitions.Select(p => p.GroupIndex));
                Assert.Equal((long)(systemOffset / 512), Assert.Single(partitions[0].Extents).PhysicalSector);
                Assert.Equal((long)(productOffset / 512), Assert.Single(partitions[1].Extents).PhysicalSector);
                Assert.Equal(2, partitions[2].Extents.Count);
                Assert.Equal((long)(vendorOffset / 512), partitions[2].Extents[0].PhysicalSector);
                Assert.Equal(16L, partitions[2].Extents[0].NumSectors);
                Assert.True(partitions[2].Extents[1].IsZero);
                Assert.Equal(64L, partitions[2].Extents[1].NumSectors);
            }
        }

        [Fact]
        public async Task ManagedMergeHonorsCustomMetadataSizeAndZeroAlignment()
        {
            if (OperatingSystem.IsWindows()) return; // Windows keeps the legacy lpmake path.
            string imagesDir = Path.Combine(_root, "images");
            Directory.CreateDirectory(imagesDir);
            byte[] data = Pattern(8192, 29, 11);
            WriteBytes(imagesDir, "system.img", data);

            // alignment "0" falls back to block_size, so the first partition sits right after
            // the metadata region; metadata_max_size 8192 shrinks the region to 4096 + 2 * 4096 + 4 * 8192.
            ulong metadataSize = 8192;
            ulong region = 4096 + 2 * 4096 + 2 * metadataSize * 2;
            var config = MakeConfig(
                deviceSize: 1024 * 1024,
                partitions: new (string, string?, string?, string)[] { ("system", "system.img", "8192", "main") },
                metadataSize: "8192",
                blockSize: "4096",
                alignment: "0");
            config.Groups.Clear();
            config.Groups.Add(new SuperMergeService.Group { Name = "default", MaximumSize = "0" });
            config.Groups.Add(new SuperMergeService.Group { Name = "main", MaximumSize = null });

            var logs = new List<string>();
            var service = new SuperMergeService(logs.Add);
            bool ok = await service.MergeSuperAsync(imagesDir, config, imagesDir);

            Assert.True(ok, string.Join(" | ", logs));
            string superPath = Path.Combine(imagesDir, "super.img");
            LpMetadataTemplate template = LpMetadataTemplateReader.Read(superPath);
            Assert.Equal((uint)metadataSize, template.Geometry.MetadataMaxSize);
            LpBlockDeviceInfo device = Assert.Single(template.BlockDevices);
            Assert.Equal((uint)BlockSize, device.Alignment);
            Assert.Equal(region / 512, device.FirstLogicalSector);
            Assert.Equal(region, Assert.Single(template.Extents).TargetData * 512);
            Assert.Equal(data, ReadSlice(superPath, (long)region, data.Length));
            Assert.Equal((long)(region + 8192), new FileInfo(superPath).Length);
            Assert.Equal(0UL, template.Groups[1].MaximumSize);
        }

        [Fact]
        public async Task ManagedMergePlacesZeroExtentForOversizedDeclarationAndSkipsEmptyImage()
        {
            if (OperatingSystem.IsWindows()) return; // Windows keeps the legacy lpmake path.
            string imagesDir = Path.Combine(_root, "images");
            Directory.CreateDirectory(imagesDir);
            WriteBytes(imagesDir, "empty_declared.img", Array.Empty<byte>());
            WriteBytes(imagesDir, "data.img", Pattern(4096, 23, 9));

            var config = MakeConfig(
                4UL * 1024 * 1024,
                new (string, string?, string?, string)[]
                {
                    ("blank", "empty_declared.img", "16384", "default"),
                    ("data", "data.img", null, "main")
                });

            var logs = new List<string>();
            var service = new SuperMergeService(logs.Add);
            bool ok = await service.MergeSuperAsync(imagesDir, config, imagesDir);

            Assert.True(ok, string.Join(" | ", logs));
            LpMetadataTemplate template = LpMetadataTemplateReader.Read(Path.Combine(imagesDir, "super.img"));
            SuperFix.Core.LpPartitionInfo blank = template.Partitions[0];
            Assert.Equal(16384UL, blank.Size);
            Assert.Equal(1u, blank.NumExtents);
            Assert.Equal(1u, template.Extents[(int)blank.FirstExtentIndex].TargetType);
            Assert.Equal(32UL, template.Extents[(int)blank.FirstExtentIndex].NumSectors);

            SuperFix.Core.LpPartitionInfo data = template.Partitions[1];
            Assert.Equal(4096UL, data.Size);
            Assert.Equal(1u, data.NumExtents);
            Assert.Equal(Alignment / 512, template.Extents[(int)data.FirstExtentIndex].TargetData);
        }

        [Fact]
        public async Task ManagedMergeCancellationRemovesPartialOutput()
        {
            if (OperatingSystem.IsWindows()) return; // Windows keeps the legacy lpmake path.
            string imagesDir = Path.Combine(_root, "images");
            Directory.CreateDirectory(imagesDir);
            WriteBytes(imagesDir, "a.img", Pattern(4096, 7, 1));
            WriteBytes(imagesDir, "b.img", Pattern(4096, 9, 2));
            var config = MakeConfig(
                4UL * 1024 * 1024,
                new (string, string?, string?, string)[]
                {
                    ("a", "a.img", "4096", "main"),
                    ("b", "b.img", "4096", "main")
                });

            var logs = new List<string>();
            SuperMergeService? service = null;
            service = new SuperMergeService(logs.Add, _ => service!.Cancel());

            bool ok = await service.MergeSuperAsync(imagesDir, config, imagesDir);

            Assert.False(ok);
            Assert.False(File.Exists(Path.Combine(imagesDir, "super.img")));
            Assert.False(File.Exists(Path.Combine(imagesDir, "super.img.partial")));
            Assert.Contains(logs, line => line.Contains("cancelled", StringComparison.OrdinalIgnoreCase)
                                        || line.Contains("取消"));
        }

        [Fact]
        public async Task ManagedMergeRejectsUnsafeMissingAndCorruptInputs()
        {
            if (OperatingSystem.IsWindows()) return; // Windows keeps the legacy lpmake path.
            string imagesDir = Path.Combine(_root, "images");
            Directory.CreateDirectory(imagesDir);
            WriteBytes(imagesDir, "ok.img", Pattern(4096, 5, 4));
            File.WriteAllBytes(Path.Combine(imagesDir, "broken.img"), new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 });

            // Unsafe path escaping the package root.
            await AssertFailsAsync(imagesDir,
                MakeConfig(4UL * 1024 * 1024, new (string, string?, string?, string)[] { ("a", "../escape.img", "4096", "main") }),
                "unsafe image path");

            // Missing image file; a stale super.img must not survive a failed merge.
            File.WriteAllBytes(Path.Combine(imagesDir, "super.img"), new byte[] { 0xFF, 0xEE });
            await AssertFailsAsync(imagesDir,
                MakeConfig(4UL * 1024 * 1024, new (string, string?, string?, string)[] { ("a", "missing.img", "4096", "main") }),
                "not found");
            Assert.False(File.Exists(Path.Combine(imagesDir, "super.img")));

            // Declared size smaller than the actual image.
            await AssertFailsAsync(imagesDir,
                MakeConfig(4UL * 1024 * 1024, new (string, string?, string?, string)[] { ("a", "ok.img", "2048", "main") }),
                "小于镜像实际大小");

            // Unaligned image size.
            File.WriteAllBytes(Path.Combine(imagesDir, "odd.img"), new byte[100]);
            await AssertFailsAsync(imagesDir,
                MakeConfig(4UL * 1024 * 1024, new (string, string?, string?, string)[] { ("a", "odd.img", null, "main") }),
                "未按 512 字节对齐");

            // Sparse header magic followed by garbage fails validation instead of being merged blindly.
            byte[] corrupt = new byte[64];
            BinaryPrimitives.WriteUInt32LittleEndian(corrupt.AsSpan(0), SparseImageMerger.SparseMagic);
            BinaryPrimitives.WriteUInt16LittleEndian(corrupt.AsSpan(4), 1);
            BinaryPrimitives.WriteUInt16LittleEndian(corrupt.AsSpan(8), 28);
            BinaryPrimitives.WriteUInt16LittleEndian(corrupt.AsSpan(10), 12);
            BinaryPrimitives.WriteUInt32LittleEndian(corrupt.AsSpan(12), 4096);
            BinaryPrimitives.WriteUInt32LittleEndian(corrupt.AsSpan(16), 1);
            BinaryPrimitives.WriteUInt32LittleEndian(corrupt.AsSpan(20), 1);
            File.WriteAllBytes(Path.Combine(imagesDir, "corrupt.img"), corrupt);
            await AssertFailsAsync(imagesDir,
                MakeConfig(4UL * 1024 * 1024, new (string, string?, string?, string)[] { ("a", "corrupt.img", null, "main") }),
                "内置合并失败");
        }

        [Fact]
        public async Task ManagedMergeRejectsInvalidConfigurations()
        {
            if (OperatingSystem.IsWindows()) return; // Windows keeps the legacy lpmake path.
            string imagesDir = Path.Combine(_root, "images");
            Directory.CreateDirectory(imagesDir);
            WriteBytes(imagesDir, "ok.img", Pattern(4096, 5, 4));

            // Unknown group.
            await AssertFailsAsync(imagesDir,
                MakeConfig(4UL * 1024 * 1024, new (string, string?, string?, string)[] { ("a", "ok.img", null, "ghost") }),
                "未定义的分区组");

            // Group maximum exceeded.
            var groupExceeded = MakeConfig(4UL * 1024 * 1024, new (string, string?, string?, string)[] { ("a", "ok.img", "8192", "main") });
            groupExceeded.Partitions[0].Size = "8192";
            await AssertFailsAsync(imagesDir, groupExceeded, "超过上限", groups: new (string, string?)[] { ("default", "0"), ("main", "4096") });

            // Device too small for the aligned first partition.
            await AssertFailsAsync(imagesDir,
                MakeConfig(1024 * 1024, new (string, string?, string?, string)[] { ("a", "ok.img", null, "main") }),
                "超出 super 可用容量");

            // Metadata table does not fit into super_meta.size (3 partitions exceed 512 bytes).
            await AssertFailsAsync(imagesDir,
                MakeConfig(4UL * 1024 * 1024, new (string, string?, string?, string)[]
                {
                    ("a", "ok.img", null, "main"),
                    ("b", "ok.img", null, "main"),
                    ("c", "ok.img", null, "main")
                }, metadataSize: "512"),
                "超过 super_meta.size");

            // Duplicate partition names.
            await AssertFailsAsync(imagesDir,
                MakeConfig(4UL * 1024 * 1024, new (string, string?, string?, string)[]
                {
                    ("a", "ok.img", null, "main"),
                    ("a", "ok.img", null, "main")
                }),
                "重复");

            // No block device.
            var noDevice = MakeConfig(4UL * 1024 * 1024, new (string, string?, string?, string)[] { ("a", "ok.img", null, "main") });
            noDevice.BlockDevices.Clear();
            await AssertFailsAsync(imagesDir, noDevice, "block device");

            // Invalid metadata size (not 512-aligned).
            await AssertFailsAsync(imagesDir,
                MakeConfig(4UL * 1024 * 1024, new (string, string?, string?, string)[] { ("a", "ok.img", null, "main") }, metadataSize: "1000"),
                "super_meta.size");
        }

        [Fact]
        public async Task ManagedMergeAddsImplicitDefaultGroupWhenReferenced()
        {
            if (OperatingSystem.IsWindows()) return; // Windows keeps the legacy lpmake path.
            string imagesDir = Path.Combine(_root, "images");
            Directory.CreateDirectory(imagesDir);
            WriteBytes(imagesDir, "a.img", Pattern(4096, 9, 6));
            var config = MakeConfig(
                4UL * 1024 * 1024,
                new (string, string?, string?, string)[] { ("a", "a.img", null, "default") });
            config.Groups.Clear();
            config.Groups.Add(new SuperMergeService.Group { Name = "main", MaximumSize = "0" });

            var logs = new List<string>();
            bool ok = await new SuperMergeService(logs.Add).MergeSuperAsync(imagesDir, config, imagesDir);

            Assert.True(ok, string.Join(" | ", logs));
            LpMetadataTemplate template = LpMetadataTemplateReader.Read(Path.Combine(imagesDir, "super.img"));
            Assert.Equal(ReorderedGroupNames, template.Groups.Select(group => group.Name));
            Assert.Equal(1u, Assert.Single(template.Partitions).GroupIndex);
        }

        [Fact]
        public void WindowsEngineSelectionAndLpmakeArgumentsAreUnchanged()
        {
            Assert.False(SuperMergeService.UseManagedMergeEngine(isWindows: true));
            Assert.True(SuperMergeService.UseManagedMergeEngine(isWindows: false));

            var service = new SuperMergeService();
            var config = new SuperMergeService.SuperConfig
            {
                SuperMeta = new SuperMergeService.SuperMeta { Size = "65536" },
                Groups =
                {
                    new SuperMergeService.Group { Name = "default", MaximumSize = "0" },
                    new SuperMergeService.Group { Name = "main", MaximumSize = "4294967296" },
                    new SuperMergeService.Group { Name = "unlimited", MaximumSize = null }
                },
                Partitions =
                {
                    new SuperMergeService.Partition { Name = "system", Path = "system.img", Size = "1000", GroupName = "main" },
                    new SuperMergeService.Partition { Name = "vendor", Path = "vendor.img", GroupName = "default" },
                    new SuperMergeService.Partition { Name = "noimage", Path = null, Size = "1000", GroupName = "default" }
                },
                BlockDevices = { new SuperMergeService.BlockDevice { Name = "super", Size = "900000" } }
            };
            var rawByName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["system"] = "/tmp/000_system.raw",
                ["vendor"] = "/tmp/001_vendor.raw"
            };

            List<string> args = service.BuildLpmakeArgs(config, rawByName, "/out/super.img");

            Assert.Equal(ExpectedLpmakeArgs, args);

            config.SuperMeta = null;
            List<string> withoutMeta = service.BuildLpmakeArgs(config, rawByName, "/out/super.img");
            Assert.DoesNotContain("--metadata-size", withoutMeta);
        }

        [Fact]
        public void ParseSuperDefJsonReadsExistingSchema()
        {
            string defPath = Path.Combine(_root, "super_def.json");
            File.WriteAllText(defPath, """
            {
              "super_meta": { "path": "super_meta.img", "size": "65536" },
              "block_devices": [ { "name": "super", "size": "8388608", "block_size": "4096", "alignment": "1048576" } ],
              "groups": [ { "name": "default", "maximum_size": "0" }, { "name": "main", "maximum_size": "8388608" } ],
              "partitions": [
                { "name": "system", "path": "system.img", "size": "32768", "group_name": "main", "is_dynamic": true }
              ]
            }
            """);
            var logs = new List<string>();
            SuperMergeService.SuperConfig? config = new SuperMergeService(logs.Add).ParseSuperDefJson(defPath);

            Assert.NotNull(config);
            Assert.Equal("65536", config!.SuperMeta!.Size);
            Assert.Equal(2, config.Groups.Count);
            Assert.Equal("system", Assert.Single(config.Partitions).Name);
            Assert.True(config.Partitions[0].IsDynamic);
        }

        private static SuperMergeService.SuperConfig MakeConfig(
            ulong deviceSize,
            (string Name, string? Path, string? Size, string Group)[] partitions,
            (string Name, string? Max)[]? groups = null,
            string? metadataSize = "65536",
            string blockSize = "4096",
            string alignment = "1048576")
        {
            var config = new SuperMergeService.SuperConfig
            {
                SuperMeta = metadataSize == null ? null : new SuperMergeService.SuperMeta { Path = "super_meta.img", Size = metadataSize },
                BlockDevices =
                {
                    new SuperMergeService.BlockDevice
                    {
                        Name = "super",
                        Size = deviceSize.ToString(CultureInfo.InvariantCulture),
                        BlockSize = blockSize,
                        Alignment = alignment
                    }
                }
            };
            foreach ((string name, string? max) in groups ?? new (string, string?)[]
                     {
                         ("default", "0"),
                         ("main", deviceSize.ToString(CultureInfo.InvariantCulture))
                     })
            {
                config.Groups.Add(new SuperMergeService.Group { Name = name, MaximumSize = max });
            }
            foreach ((string name, string? path, string? size, string group) in partitions)
            {
                config.Partitions.Add(new SuperMergeService.Partition
                {
                    Name = name,
                    Path = path,
                    Size = size,
                    GroupName = group,
                    IsDynamic = true
                });
            }
            return config;
        }

        private static async Task AssertFailsAsync(
            string imagesDir,
            SuperMergeService.SuperConfig config,
            string expectedLogFragment,
            (string Name, string? Max)[]? groups = null)
        {
            if (groups != null)
            {
                config.Groups.Clear();
                foreach ((string name, string? max) in groups)
                    config.Groups.Add(new SuperMergeService.Group { Name = name, MaximumSize = max });
            }
            var logs = new List<string>();
            bool ok = await new SuperMergeService(logs.Add).MergeSuperAsync(imagesDir, config, imagesDir);
            Assert.False(ok);
            Assert.Contains(logs, line => line.Contains(expectedLogFragment, StringComparison.Ordinal));
            Assert.False(File.Exists(Path.Combine(imagesDir, "super.img.partial")));
        }

        private static void AssertExtent(LpExtentInfo extent, ulong sectors, uint targetType, ulong targetData, uint source)
        {
            Assert.Equal(sectors, extent.NumSectors);
            Assert.Equal(targetType, extent.TargetType);
            Assert.Equal(targetData, extent.TargetData);
            Assert.Equal(source, extent.TargetSource);
        }

        private static void VerifyGeometryAndMetadataCopies(string imagePath, ulong metadataSize, uint slotCount, uint blockSize)
        {
            using var stream = new FileStream(imagePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            Assert.True(stream.Length >= 4096);

            byte[] reserved = ReadAt(stream, 0, 4096);
            Assert.All(reserved, value => Assert.Equal((byte)0, value));

            byte[] primaryGeometry = ReadAt(stream, 4096, 4096);
            byte[] backupGeometry = ReadAt(stream, 8192, 4096);
            Assert.Equal(primaryGeometry, backupGeometry);
            Assert.Equal(0x616c4467u, BinaryPrimitives.ReadUInt32LittleEndian(primaryGeometry));
            Assert.Equal(52u, BinaryPrimitives.ReadUInt32LittleEndian(primaryGeometry.AsSpan(4)));
            Assert.Equal((uint)metadataSize, BinaryPrimitives.ReadUInt32LittleEndian(primaryGeometry.AsSpan(40)));
            Assert.Equal(slotCount, BinaryPrimitives.ReadUInt32LittleEndian(primaryGeometry.AsSpan(44)));
            Assert.Equal(blockSize, BinaryPrimitives.ReadUInt32LittleEndian(primaryGeometry.AsSpan(48)));

            byte[] geometryBody = primaryGeometry.AsSpan(0, 52).ToArray();
            byte[] geometryChecksum = geometryBody.AsSpan(8, 32).ToArray();
            geometryBody.AsSpan(8, 32).Clear();
            Assert.Equal(geometryChecksum, SHA256.HashData(geometryBody));
            for (int i = 52; i < 4096; i++)
                Assert.Equal((byte)0, primaryGeometry[i]);

            byte[]? reference = null;
            uint metadataMaxSize = (uint)metadataSize;
            for (uint slot = 0; slot < slotCount; slot++)
            {
                VerifyMetadataCopy(stream, 4096 + 2 * 4096 + (long)metadataMaxSize * slot, metadataMaxSize, ref reference);
                long backupOffset = 4096 + 2 * 4096 + (long)metadataMaxSize * slotCount + (long)metadataMaxSize * slot;
                VerifyMetadataCopy(stream, backupOffset, metadataMaxSize, ref reference);
            }
        }

        private static void VerifyMetadataCopy(FileStream stream, long offset, uint metadataMaxSize, ref byte[]? reference)
        {
            byte[] copy = ReadAt(stream, offset, checked((int)metadataMaxSize));
            Assert.Equal(0x414c5030u, BinaryPrimitives.ReadUInt32LittleEndian(copy));
            Assert.Equal((ushort)10, BinaryPrimitives.ReadUInt16LittleEndian(copy.AsSpan(4)));
            Assert.Equal((ushort)0, BinaryPrimitives.ReadUInt16LittleEndian(copy.AsSpan(6)));
            Assert.Equal(128u, BinaryPrimitives.ReadUInt32LittleEndian(copy.AsSpan(8)));
            uint tablesSize = BinaryPrimitives.ReadUInt32LittleEndian(copy.AsSpan(44));
            Assert.True(128 + tablesSize <= metadataMaxSize);

            byte[] header = copy.AsSpan(0, 128).ToArray();
            byte[] storedHeaderChecksum = header.AsSpan(12, 32).ToArray();
            byte[] storedTablesChecksum = header.AsSpan(48, 32).ToArray();
            header.AsSpan(12, 32).Clear();
            Assert.Equal(storedHeaderChecksum, SHA256.HashData(header));
            Assert.Equal(storedTablesChecksum, SHA256.HashData(copy.AsSpan(128, (int)tablesSize)));

            for (int i = checked((int)(128 + tablesSize)); i < copy.Length; i++)
                Assert.Equal((byte)0, copy[i]);

            if (reference == null)
                reference = copy;
            else
                Assert.Equal(reference, copy);
        }

        private static byte[] ReadAt(FileStream stream, long offset, int count)
        {
            byte[] buffer = new byte[count];
            stream.Position = offset;
            stream.ReadExactly(buffer);
            return buffer;
        }

        private static byte[] ReadSlice(string path, long offset, int count)
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return ReadAt(stream, offset, count);
        }

        private static byte[] Pattern(int length, int multiplier, int addend)
        {
            byte[] data = new byte[length];
            for (int i = 0; i < length; i++)
                data[i] = (byte)((i * multiplier + addend) & 0xFF);
            return data;
        }

        private static void WriteBytes(string directory, string fileName, byte[] data)
        {
            File.WriteAllBytes(Path.Combine(directory, fileName), data);
        }

        private static byte[] BuildSparse(uint totalBlocks, params byte[][] chunks)
        {
            byte[] header = new byte[28];
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0), SparseImageMerger.SparseMagic);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4), 1);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(6), 0);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(8), 28);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(10), 12);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(12), BlockSize);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(16), totalBlocks);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(20), (uint)chunks.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(24), 0);
            using var body = new MemoryStream();
            body.Write(header);
            foreach (byte[] chunk in chunks)
                body.Write(chunk);
            return body.ToArray();
        }

        private static byte[] Chunk(ushort type, uint blockCount, byte[] payload)
        {
            byte[] header = new byte[12];
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(0), type);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(2), 0);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), blockCount);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(8), (uint)(12 + payload.Length));
            byte[] chunk = new byte[12 + payload.Length];
            header.CopyTo(chunk, 0);
            payload.CopyTo(chunk, 12);
            return chunk;
        }

        private static byte[] RawChunkData(byte[] payload) => Chunk(0xCAC1, (uint)(payload.Length / BlockSize), payload);
        private static byte[] FillChunk(uint value, uint blocks) => Chunk(0xCAC2, blocks, BitConverter.GetBytes(value));
        private static byte[] DontCareChunk(uint blocks) => Chunk(0xCAC3, blocks, Array.Empty<byte>());
        private static byte[] Crc32Chunk() => Chunk(0xCAC4, 0, BitConverter.GetBytes(0x12345678u));

        private static byte[] BuildSparseExpansion(byte[] rawPayload, uint fillValue, uint fillBlocks, uint dontCareBlocks)
        {
            var expanded = new List<byte>(rawPayload.Length + (int)((fillBlocks + dontCareBlocks) * BlockSize));
            expanded.AddRange(rawPayload);
            byte[] pattern = BitConverter.GetBytes(fillValue);
            for (int i = 0; i < fillBlocks * BlockSize; i++)
                expanded.Add(pattern[i % 4]);
            expanded.AddRange(new byte[dontCareBlocks * BlockSize]);
            return expanded.ToArray();
        }
    }
}
