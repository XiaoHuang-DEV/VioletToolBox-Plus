using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using SuperFix.Core;
using VioletToolBox.Core.Firehose;

namespace OplusEdlTool.Services
{
    /// <summary>One partition image resolved to an on-disk file with its expanded byte size.</summary>
    internal sealed record ManagedPartitionSource(string Name, string SourcePath, long ImageSize);

    /// <summary>Placement of one logical partition inside the generated super image.</summary>
    internal sealed class ManagedPartitionPlacement
    {
        public required string Name { get; init; }
        public required string GroupName { get; init; }
        public required uint GroupIndex { get; init; }
        public required string SourcePath { get; init; }
        public required long ImageSize { get; init; }
        public required ulong DeclaredSize { get; init; }
        public required ulong PhysicalOffset { get; init; }
        public required ulong LinearSectors { get; init; }
        public required ulong ZeroSectors { get; init; }
    }

    /// <summary>Resolved LP metadata and extent layout for one super image.</summary>
    internal sealed class ManagedSuperPlan
    {
        public required uint MetadataMaxSize { get; init; }
        public required uint MetadataSlotCount { get; init; }
        public required uint LogicalBlockSize { get; init; }
        public required uint Alignment { get; init; }
        public required string DeviceName { get; init; }
        public required ulong DeviceSize { get; init; }
        public required ulong FirstLogicalSector { get; init; }
        public required ulong MetadataRegionSize { get; init; }
        public required ulong OutputLength { get; init; }
        public required byte[] GeometryBlock { get; init; }
        public required byte[] Metadata { get; init; }
        public required IReadOnlyList<ManagedPartitionPlacement> Partitions { get; init; }
    }

    /// <summary>
    /// Managed replacement for the Windows-only <c>lpmake.exe</c> step of the scattered
    /// super merge. Builds liblp geometry/metadata that Android lpdump, fastbootd and the
    /// repository LP parsers accept, places every partition on the configured alignment
    /// boundary and streams partition images (raw or Android sparse) straight into the
    /// output image without intermediate raw files.
    /// </summary>
    internal static class ManagedSuperImageBuilder
    {
        public const uint DefaultMetadataMaxSize = 65536;
        public const uint MetadataSlotCount = 2;
        public const uint DefaultLogicalBlockSize = 4096;
        public const uint DefaultAlignment = 1024 * 1024;
        public const uint PartitionAttributeReadonly = 0x1;
        public const uint TargetTypeLinear = 0;
        public const uint TargetTypeZero = 1;

        private const ushort HeaderMajorVersion = 10;
        private const ushort HeaderMinorVersion = 0;
        private const uint MinMetadataMaxSize = 512;
        private const int CopyBufferSize = 1024 * 1024;

        /// <summary>
        /// Validates the configuration and computes the metadata tables, partition
        /// placement and output length without touching the disk.
        /// </summary>
        public static ManagedSuperPlan BuildPlan(
            SuperMergeService.SuperConfig config,
            IReadOnlyList<ManagedPartitionSource> sources)
        {
            ArgumentNullException.ThrowIfNull(config);
            ArgumentNullException.ThrowIfNull(sources);

            uint metadataMaxSize = ParseMetadataMaxSize(config.SuperMeta?.Size);
            if (config.BlockDevices.Count != 1)
            {
                throw new InvalidOperationException(
                    $"super_def 必须且只能包含一个 super block device，当前为 {config.BlockDevices.Count} 个");
            }

            SuperMergeService.BlockDevice device = config.BlockDevices[0];
            ValidateName(device.Name, "block device");
            ulong deviceSize = ParseDecimalUInt64(device.Size, "block device 容量");
            if (deviceSize == 0)
                throw new InvalidOperationException("block device 容量必须大于 0");

            uint blockSize = ParseDecimalUInt32(device.BlockSize, DefaultLogicalBlockSize, "block_size");
            if (!IsPowerOfTwo(blockSize) || blockSize % LpConstants.SectorSize != 0 || blockSize > 65536)
            {
                throw new InvalidOperationException(
                    $"block_size 无效：{blockSize}，必须为 512 至 65536 之间的 2 的幂且按 512 字节对齐");
            }
            if (deviceSize % blockSize != 0)
                throw new InvalidOperationException($"super 容量 {deviceSize} 未按 block_size {blockSize} 对齐");

            uint alignment = ParseDecimalUInt32(device.Alignment, DefaultAlignment, "alignment");
            if (alignment == 0)
                alignment = blockSize;
            if (!IsPowerOfTwo(alignment) || alignment % LpConstants.SectorSize != 0 || alignment % blockSize != 0)
            {
                throw new InvalidOperationException(
                    $"alignment 无效：{alignment}，必须为 block_size 的整数倍且按 512 字节对齐");
            }

            ulong metadataRegionSize = checked((ulong)LpConstants.GetTotalMetadataSize(metadataMaxSize, MetadataSlotCount));
            ulong firstLogicalByte = AlignUp(metadataRegionSize, alignment);
            if (firstLogicalByte > deviceSize)
            {
                throw new InvalidOperationException(
                    $"super 容量 {deviceSize} 小于 metadata 区域对齐后的首个分区起点 {firstLogicalByte}");
            }

            var groups = new List<(string Name, ulong MaximumSize)>();
            var groupIndexByName = new Dictionary<string, uint>(StringComparer.Ordinal);
            foreach (SuperMergeService.Group group in config.Groups)
            {
                ValidateName(group.Name, "分区组");
                if (groupIndexByName.ContainsKey(group.Name))
                    throw new InvalidOperationException($"分区组名称重复：{group.Name}");
                ulong maximumSize = string.IsNullOrWhiteSpace(group.MaximumSize)
                    ? 0UL
                    : ParseDecimalUInt64(group.MaximumSize, $"分区组 {group.Name} 的 maximum_size");
                groupIndexByName[group.Name] = (uint)groups.Count;
                groups.Add((group.Name, maximumSize));
            }

            var sourceByName = new Dictionary<string, ManagedPartitionSource>(StringComparer.Ordinal);
            foreach (ManagedPartitionSource source in sources)
            {
                if (!sourceByName.TryAdd(source.Name, source))
                    throw new InvalidOperationException($"分区镜像重复：{source.Name}");
            }

            var partitionNames = new HashSet<string>(StringComparer.Ordinal);
            var placements = new List<ManagedPartitionPlacement>();
            var partitionEntries = new List<(string Name, uint FirstExtent, uint NumExtents, uint GroupIndex)>();
            var extents = new List<(ulong NumSectors, uint TargetType, ulong TargetData)>();
            var groupUsage = new Dictionary<uint, ulong>();
            ulong cursor = firstLogicalByte;
            ulong outputLength = metadataRegionSize;

            foreach (SuperMergeService.Partition partition in config.Partitions)
            {
                if (string.IsNullOrEmpty(partition.Path))
                    continue;

                ValidateName(partition.Name, "分区");
                if (!partitionNames.Add(partition.Name))
                    throw new InvalidOperationException($"分区名称重复：{partition.Name}");
                if (!sourceByName.TryGetValue(partition.Name, out ManagedPartitionSource? source))
                    throw new InvalidOperationException($"缺少分区 {partition.Name} 的镜像信息");

                long imageSize = source.ImageSize;
                if (imageSize < 0 || imageSize % LpConstants.SectorSize != 0)
                {
                    throw new InvalidOperationException(
                        $"分区 {partition.Name} 的镜像大小 {imageSize} 未按 512 字节对齐");
                }

                ulong declaredSize = string.IsNullOrWhiteSpace(partition.Size)
                    ? 0UL
                    : ParseDecimalUInt64(partition.Size, $"分区 {partition.Name} 的 size");
                if (declaredSize > 0 && declaredSize < (ulong)imageSize)
                {
                    throw new InvalidOperationException(
                        $"分区 {partition.Name} 的声明大小 {declaredSize} 小于镜像实际大小 {imageSize}");
                }
                if (declaredSize % LpConstants.SectorSize != 0)
                {
                    throw new InvalidOperationException(
                        $"分区 {partition.Name} 的声明大小 {declaredSize} 未按 512 字节对齐");
                }
                if (imageSize == 0 && declaredSize == 0)
                    throw new InvalidOperationException($"分区 {partition.Name} 的镜像为空且未声明大小");

                ulong partitionSize = declaredSize > 0 ? declaredSize : (ulong)imageSize;
                if (partitionSize > deviceSize)
                {
                    throw new InvalidOperationException(
                        $"分区 {partition.Name} 的大小 {partitionSize} 超过 super 容量 {deviceSize}");
                }

                if (!groupIndexByName.TryGetValue(partition.GroupName, out uint groupIndex))
                {
                    if (!string.Equals(partition.GroupName, "default", StringComparison.Ordinal))
                        throw new InvalidOperationException($"分区 {partition.Name} 引用了未定义的分区组：{partition.GroupName}");
                    ValidateName("default", "分区组");
                    groupIndex = (uint)groups.Count;
                    groupIndexByName["default"] = groupIndex;
                    groups.Add(("default", 0));
                }

                uint firstExtent = (uint)extents.Count;
                ulong physicalOffset = 0;
                ulong linearSectors = 0;
                ulong zeroSectors = 0;
                if (imageSize > 0)
                {
                    ulong alignedStart = AlignUp(cursor, alignment);
                    ulong end = checked(alignedStart + (ulong)imageSize);
                    if (end > deviceSize)
                    {
                        throw new InvalidOperationException(
                            $"分区 {partition.Name} 超出 super 可用容量（需要 {end} 字节，容量 {deviceSize} 字节）");
                    }
                    physicalOffset = alignedStart;
                    linearSectors = (ulong)imageSize / LpConstants.SectorSize;
                    extents.Add((linearSectors, TargetTypeLinear, alignedStart / LpConstants.SectorSize));
                    cursor = end;
                    outputLength = Math.Max(outputLength, end);
                }
                if (partitionSize > (ulong)imageSize)
                {
                    zeroSectors = (partitionSize - (ulong)imageSize) / LpConstants.SectorSize;
                    extents.Add((zeroSectors, TargetTypeZero, 0));
                }

                ulong used = groupUsage.TryGetValue(groupIndex, out ulong current) ? current : 0UL;
                groupUsage[groupIndex] = checked(used + partitionSize);
                placements.Add(new ManagedPartitionPlacement
                {
                    Name = partition.Name,
                    GroupName = groups[(int)groupIndex].Name,
                    GroupIndex = groupIndex,
                    SourcePath = source.SourcePath,
                    ImageSize = imageSize,
                    DeclaredSize = partitionSize,
                    PhysicalOffset = physicalOffset,
                    LinearSectors = linearSectors,
                    ZeroSectors = zeroSectors
                });
                partitionEntries.Add((partition.Name, firstExtent, (uint)extents.Count - firstExtent, groupIndex));
            }

            if (placements.Count == 0)
                throw new InvalidOperationException("super_def 中没有可合并的分区镜像");

            for (int i = 0; i < groups.Count; i++)
            {
                if (groups[i].MaximumSize > 0 &&
                    groupUsage.TryGetValue((uint)i, out ulong used) && used > groups[i].MaximumSize)
                {
                    throw new InvalidOperationException(
                        $"分区组 {groups[i].Name} 的声明总量 {used} 超过上限 {groups[i].MaximumSize}");
                }
            }

            int partitionsTableSize = checked(partitionEntries.Count * LpConstants.PartitionEntrySize);
            int extentsTableSize = checked(extents.Count * LpConstants.ExtentEntrySize);
            int groupsTableSize = checked(groups.Count * LpConstants.GroupEntrySize);
            int devicesTableSize = LpConstants.BlockDeviceEntrySize;
            int tablesSize = checked(partitionsTableSize + extentsTableSize + groupsTableSize + devicesTableSize);
            int metadataLength = checked(LpConstants.HeaderV10Size + tablesSize);
            if ((uint)metadataLength > metadataMaxSize)
            {
                throw new InvalidOperationException(
                    $"metadata 体积 {metadataLength} 字节超过 super_meta.size {metadataMaxSize} 字节");
            }

            byte[] tables = new byte[tablesSize];
            int offset = 0;
            foreach ((string name, uint firstExtent, uint numExtents, uint groupIndex) in partitionEntries)
            {
                Span<byte> entry = tables.AsSpan(offset, LpConstants.PartitionEntrySize);
                BinaryHelpers.WriteFixedAscii(entry[..LpConstants.NameLength], name);
                BinaryHelpers.WriteUInt32(entry, 36, PartitionAttributeReadonly);
                BinaryHelpers.WriteUInt32(entry, 40, firstExtent);
                BinaryHelpers.WriteUInt32(entry, 44, numExtents);
                BinaryHelpers.WriteUInt32(entry, 48, groupIndex);
                offset += LpConstants.PartitionEntrySize;
            }
            foreach ((ulong numSectors, uint targetType, ulong targetData) in extents)
            {
                Span<byte> entry = tables.AsSpan(offset, LpConstants.ExtentEntrySize);
                BinaryHelpers.WriteUInt64(entry, 0, numSectors);
                BinaryHelpers.WriteUInt32(entry, 8, targetType);
                BinaryHelpers.WriteUInt64(entry, 12, targetData);
                BinaryHelpers.WriteUInt32(entry, 20, 0);
                offset += LpConstants.ExtentEntrySize;
            }
            foreach ((string name, ulong maximumSize) in groups)
            {
                Span<byte> entry = tables.AsSpan(offset, LpConstants.GroupEntrySize);
                BinaryHelpers.WriteFixedAscii(entry[..LpConstants.NameLength], name);
                BinaryHelpers.WriteUInt32(entry, 36, 0);
                BinaryHelpers.WriteUInt64(entry, 40, maximumSize);
                offset += LpConstants.GroupEntrySize;
            }
            {
                Span<byte> entry = tables.AsSpan(offset, LpConstants.BlockDeviceEntrySize);
                BinaryHelpers.WriteUInt64(entry, 0, firstLogicalByte / LpConstants.SectorSize);
                BinaryHelpers.WriteUInt32(entry, 8, alignment);
                BinaryHelpers.WriteUInt32(entry, 12, 0);
                BinaryHelpers.WriteUInt64(entry, 16, deviceSize);
                BinaryHelpers.WriteFixedAscii(entry.Slice(24, LpConstants.NameLength), device.Name);
                BinaryHelpers.WriteUInt32(entry, 60, 0);
            }

            byte[] metadata = new byte[metadataLength];
            Span<byte> header = metadata.AsSpan(0, LpConstants.HeaderV10Size);
            BinaryHelpers.WriteUInt32(header, 0, LpConstants.HeaderMagic);
            BinaryHelpers.WriteUInt16(header, 4, HeaderMajorVersion);
            BinaryHelpers.WriteUInt16(header, 6, HeaderMinorVersion);
            BinaryHelpers.WriteUInt32(header, 8, LpConstants.HeaderV10Size);
            BinaryHelpers.WriteUInt32(header, 44, (uint)tablesSize);
            WriteDescriptor(header, 80, 0, (uint)partitionEntries.Count, LpConstants.PartitionEntrySize);
            WriteDescriptor(header, 92, (uint)partitionsTableSize, (uint)extents.Count, LpConstants.ExtentEntrySize);
            WriteDescriptor(header, 104, (uint)(partitionsTableSize + extentsTableSize), (uint)groups.Count, LpConstants.GroupEntrySize);
            WriteDescriptor(
                header,
                116,
                (uint)(partitionsTableSize + extentsTableSize + groupsTableSize),
                1,
                LpConstants.BlockDeviceEntrySize);
            BinaryHelpers.Sha256(tables).CopyTo(header.Slice(48, 32));
            BinaryHelpers.Sha256(header).CopyTo(header.Slice(12, 32));
            tables.CopyTo(metadata, LpConstants.HeaderV10Size);

            byte[] geometry = new byte[LpConstants.GeometryBlockSize];
            BinaryHelpers.WriteUInt32(geometry, 0, LpConstants.GeometryMagic);
            BinaryHelpers.WriteUInt32(geometry, 4, LpConstants.GeometryStructSize);
            BinaryHelpers.WriteUInt32(geometry, 40, metadataMaxSize);
            BinaryHelpers.WriteUInt32(geometry, 44, MetadataSlotCount);
            BinaryHelpers.WriteUInt32(geometry, 48, blockSize);
            BinaryHelpers.Sha256(geometry.AsSpan(0, (int)LpConstants.GeometryStructSize))
                .CopyTo(geometry.AsSpan(8, 32));

            return new ManagedSuperPlan
            {
                MetadataMaxSize = metadataMaxSize,
                MetadataSlotCount = MetadataSlotCount,
                LogicalBlockSize = blockSize,
                Alignment = alignment,
                DeviceName = device.Name,
                DeviceSize = deviceSize,
                FirstLogicalSector = firstLogicalByte / LpConstants.SectorSize,
                MetadataRegionSize = metadataRegionSize,
                OutputLength = outputLength,
                GeometryBlock = geometry,
                Metadata = metadata,
                Partitions = placements
            };
        }

        /// <summary>
        /// Builds the plan and writes the complete raw super image to a sibling
        /// <c>.partial</c> file, then moves it into place. No intermediate raw files are
        /// created: sparse inputs stream straight into their aligned offset in the output.
        /// </summary>
        public static void WriteImage(
            SuperMergeService.SuperConfig config,
            IReadOnlyList<ManagedPartitionSource> sources,
            string outputPath,
            Action<string>? onLog = null,
            Action<int>? onProgress = null,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(outputPath))
                throw new ArgumentException("缺少 super.img 输出路径", nameof(outputPath));
            ArgumentNullException.ThrowIfNull(sources);

            string fullOutput = Path.GetFullPath(outputPath);
            string directory = Path.GetDirectoryName(fullOutput)
                ?? throw new InvalidOperationException("无法确定输出目录");
            Directory.CreateDirectory(directory);

            ManagedSuperPlan plan = BuildPlan(config, sources);
            var sourceByName = sources.ToDictionary(source => source.Name, StringComparer.Ordinal);
            long totalBytes = 0;
            foreach (ManagedPartitionPlacement placement in plan.Partitions)
                totalBytes = checked(totalBytes + placement.ImageSize);
            long writtenBytes = 0;

            void ReportProgress()
            {
                if (onProgress == null)
                    return;
                int percent = totalBytes > 0 ? (int)Math.Min(99, writtenBytes * 100 / totalBytes) : 99;
                onProgress(percent);
            }

            string partialPath = fullOutput + ".partial";
            TryDelete(partialPath);
            try
            {
                using (var output = new FileStream(
                           partialPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                           CopyBufferSize, FileOptions.SequentialScan))
                {
                    output.SetLength(checked((long)plan.OutputLength));
                    output.Position = 0;
                    output.Write(new byte[LpConstants.ReservedBytes]);
                    output.Write(plan.GeometryBlock);
                    output.Write(plan.GeometryBlock);

                    byte[] paddedMetadata = new byte[plan.MetadataMaxSize];
                    plan.Metadata.CopyTo(paddedMetadata, 0);
                    for (uint slot = 0; slot < plan.MetadataSlotCount; slot++)
                        output.Write(paddedMetadata);
                    for (uint slot = 0; slot < plan.MetadataSlotCount; slot++)
                        output.Write(paddedMetadata);

                    int index = 0;
                    foreach (ManagedPartitionPlacement placement in plan.Partitions)
                    {
                        index++;
                        cancellationToken.ThrowIfCancellationRequested();
                        if (placement.ImageSize == 0)
                        {
                            onLog?.Invoke($"分区 {placement.Name} 无镜像数据，仅写入声明的分区大小");
                            continue;
                        }

                        onLog?.Invoke($"正在写入分区 {placement.Name}（{index}/{plan.Partitions.Count}）");
                        output.Position = checked((long)placement.PhysicalOffset);
                        long partitionWritten = 0;
                        ManagedPartitionSource source = sourceByName[placement.Name];
                        SparseImageMerger.ExpandToStream(
                            source.SourcePath,
                            output,
                            chunk =>
                            {
                                partitionWritten += chunk;
                                writtenBytes += chunk;
                                ReportProgress();
                            },
                            cancellationToken);
                        if (partitionWritten != placement.ImageSize)
                        {
                            throw new InvalidDataException(
                                $"分区 {placement.Name} 的镜像在合并过程中发生变化：{partitionWritten} != {placement.ImageSize}");
                        }
                    }

                    output.SetLength(checked((long)plan.OutputLength));
                    output.Flush(true);
                }

                File.Move(partialPath, fullOutput, true);
                onProgress?.Invoke(100);
            }
            catch
            {
                TryDelete(partialPath);
                throw;
            }
        }

        private static uint ParseMetadataMaxSize(string? raw)
        {
            uint value = ParseDecimalUInt32(raw, DefaultMetadataMaxSize, "super_meta.size");
            if (value < MinMetadataMaxSize ||
                value > LpConstants.MaxMetadataSize ||
                value % LpConstants.SectorSize != 0)
            {
                throw new InvalidOperationException(
                    $"super_meta.size 必须按 512 字节对齐且位于 {MinMetadataMaxSize} 至 {LpConstants.MaxMetadataSize} 之间：{value}");
            }
            return value;
        }

        private static uint ParseDecimalUInt32(string? raw, uint fallback, string label)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return fallback;
            if (!uint.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out uint value))
                throw new InvalidOperationException($"{label} 无效：{raw}");
            return value;
        }

        private static ulong ParseDecimalUInt64(string? raw, string label)
        {
            if (string.IsNullOrWhiteSpace(raw))
                throw new InvalidOperationException($"{label} 缺失");
            if (!ulong.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out ulong value))
                throw new InvalidOperationException($"{label} 无效：{raw}");
            return value;
        }

        private static void ValidateName(string? name, string label)
        {
            if (string.IsNullOrWhiteSpace(name) ||
                name.Length > LpConstants.NameLength - 1 ||
                name.Any(character => character <= 0x20 || character > 0x7E))
            {
                throw new InvalidOperationException($"{label}名称无效：{name}");
            }
        }

        private static bool IsPowerOfTwo(uint value) => value != 0 && (value & (value - 1)) == 0;

        private static ulong AlignUp(ulong value, ulong alignment)
        {
            if (alignment <= 1)
                return value;
            ulong remainder = value % alignment;
            return remainder == 0 ? value : checked(value + alignment - remainder);
        }

        private static void WriteDescriptor(Span<byte> header, int offset, uint tableOffset, uint count, uint entrySize)
        {
            BinaryHelpers.WriteUInt32(header, offset, tableOffset);
            BinaryHelpers.WriteUInt32(header, offset + 4, count);
            BinaryHelpers.WriteUInt32(header, offset + 8, entrySize);
        }

        private static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch
            {
            }
        }
    }
}
