using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Payload_Dumper_C_.Core;
using VioletToolBox.Edl;

namespace OplusEdlTool.Services
{
    public class GptPartitionInfo
    {
        public string Label { get; set; } = string.Empty;
        public ulong StartSector { get; set; }
        public ulong NumPartitionSectors { get; set; }
        public string StartByteHex { get; set; } = string.Empty;
        public double SizeInKB { get; set; }
        public int SectorSize { get; set; }
    }

    /// <summary>
    /// Outcome of a GPT parse pass. <see cref="Invalid"/> means the image cannot
    /// be trusted (bad signature, forged metadata, out-of-range entry array, or
    /// an exception); <see cref="Empty"/> means a structurally valid table with
    /// no usable entries; <see cref="Success"/> means at least one entry was read.
    /// </summary>
    public enum GptParseStatus
    {
        Invalid,
        Empty,
        Success
    }

    /// <summary>Typed result returned by <see cref="GptParser.TryParseGpt"/>.</summary>
    public readonly record struct GptParseResult(
        GptParseStatus Status,
        List<GptPartitionInfo> Partitions,
        int SectorSize);

    public class GptParser
    {
        private const int HeaderSize = 92;
        private const int MaxEntryCount = 4096;
        private const int MaxEntryArrayBytes = 4 * 1024 * 1024;

        private readonly Action<string>? _onLog;

        public GptParser(Action<string>? onLog = null)
        {
            _onLog = onLog;
        }

        private void Log(string message)
        {
            _onLog?.Invoke(message);
        }

        public (List<GptPartitionInfo> partitions, int sectorSize) ParseGpt(string gptFilePath, int defaultSectorSize = 4096)
        {
            var result = TryParseGpt(gptFilePath, defaultSectorSize);
            return (result.Partitions, result.SectorSize);
        }

        /// <summary>
        /// Parses the GPT image and reports whether the table is valid, empty, or
        /// corrupt. Callers must distinguish <see cref="GptParseStatus.Invalid"/>
        /// from <see cref="GptParseStatus.Empty"/> instead of treating an empty
        /// partition list as a harmless no-op.
        /// </summary>
        public GptParseResult TryParseGpt(string gptFilePath, int defaultSectorSize = 4096)
        {
            var partitions = new List<GptPartitionInfo>();
            int sectorSize = defaultSectorSize;

            try
            {
                using var stream = new FileStream(gptFilePath, FileMode.Open, FileAccess.Read, FileShare.Read);
                long fileLength = stream.Length;

                if (!TryReadHeader(stream, sectorSize, out ulong entryLba, out uint numEntries, out uint entrySize,
                        out uint storedHeaderCrc, out uint storedEntryCrc, out int headerSize))
                {
                    Log("GPT signature not found at default offset, trying offset 512...");
                    sectorSize = 512;
                    if (!TryReadHeader(stream, sectorSize, out entryLba, out numEntries, out entrySize,
                            out storedHeaderCrc, out storedEntryCrc, out headerSize))
                    {
                        Log("Invalid GPT signature");
                        return new GptParseResult(GptParseStatus.Invalid, partitions, sectorSize);
                    }
                }

                if (headerSize < HeaderSize || headerSize > 4096 || headerSize > sectorSize)
                {
                    Log($"Invalid GPT header size: {headerSize}");
                    return new GptParseResult(GptParseStatus.Invalid, partitions, sectorSize);
                }

                byte[] headerBytes = new byte[headerSize];
                stream.Position = sectorSize;
                stream.ReadExactly(headerBytes, 0, headerBytes.Length);
                BitConverter.GetBytes(0u).CopyTo(headerBytes, 16);
                if (Crc32.Compute(headerBytes) != storedHeaderCrc)
                {
                    Log("GPT header CRC32 mismatch");
                    return new GptParseResult(GptParseStatus.Invalid, partitions, sectorSize);
                }

                if (numEntries > MaxEntryCount || entrySize < 128 || entrySize > 4096 || entrySize % 128 != 0)
                {
                    Log($"Invalid GPT entry array: count={numEntries} size={entrySize}");
                    return new GptParseResult(GptParseStatus.Invalid, partitions, sectorSize);
                }

                long entryOffset;
                long entryBytes;
                try
                {
                    entryOffset = checked((long)entryLba * sectorSize);
                    entryBytes = checked((long)numEntries * entrySize);
                }
                catch (OverflowException)
                {
                    Log("GPT entry array offset overflow");
                    return new GptParseResult(GptParseStatus.Invalid, partitions, sectorSize);
                }
                if (entryBytes > MaxEntryArrayBytes || entryOffset < 0 ||
                    entryOffset > fileLength || entryBytes > fileLength - entryOffset)
                {
                    Log($"GPT entry array out of range: offset={entryOffset} bytes={entryBytes} file={fileLength}");
                    return new GptParseResult(GptParseStatus.Invalid, partitions, sectorSize);
                }

                byte[] entryData = new byte[(int)entryBytes];
                stream.Position = entryOffset;
                stream.ReadExactly(entryData, 0, entryData.Length);
                if (Crc32.Compute(entryData) != storedEntryCrc)
                {
                    Log("GPT entry array CRC32 mismatch");
                    return new GptParseResult(GptParseStatus.Invalid, partitions, sectorSize);
                }

                for (int i = 0; i < numEntries; i++)
                {
                    long offset = (long)i * entrySize;
                    if (offset + entrySize > entryData.Length)
                        break;
                    bool isEmpty = true;
                    for (int j = 0; j < 16; j++)
                    {
                        if (entryData[(int)offset + j] != 0)
                        {
                            isEmpty = false;
                            break;
                        }
                    }
                    if (isEmpty) continue;

                    int baseOffset = (int)offset;
                    ulong startLba = BitConverter.ToUInt64(entryData, baseOffset + 32);
                    ulong endLba = BitConverter.ToUInt64(entryData, baseOffset + 40);
                    var sectorCount = EdlBounds.TrySectorCount(startLba, endLba);
                    if (sectorCount is null)
                    {
                        Log($"Invalid GPT entry LBA range: i={i} start={startLba} end={endLba}");
                        continue;
                    }

                    byte[] nameBytes = new byte[72];
                    Array.Copy(entryData, baseOffset + 56, nameBytes, 0, 72);
                    string name = Encoding.Unicode.GetString(nameBytes).TrimEnd('\0');

                    ulong numSectors = sectorCount.Value;
                    ulong startByteHex;
                    try
                    {
                        startByteHex = checked(startLba * (ulong)sectorSize);
                    }
                    catch (OverflowException)
                    {
                        Log($"GPT entry byte offset overflow: i={i} start={startLba}");
                        continue;
                    }
                    double sizeKb = numSectors * (ulong)sectorSize / 1024.0;

                    partitions.Add(new GptPartitionInfo
                    {
                        Label = name,
                        StartSector = startLba,
                        NumPartitionSectors = numSectors,
                        StartByteHex = $"0x{startByteHex:x}",
                        SizeInKB = sizeKb,
                        SectorSize = sectorSize
                    });
                }

                var status = partitions.Count > 0 ? GptParseStatus.Success : GptParseStatus.Empty;
                return new GptParseResult(status, partitions, sectorSize);
            }
            catch (Exception ex)
            {
                Log($"Error parsing GPT: {ex.Message}");
                return new GptParseResult(GptParseStatus.Invalid, partitions, sectorSize);
            }
        }

        private static bool TryReadHeader(
            Stream stream,
            int offset,
            out ulong entryLba,
            out uint numEntries,
            out uint entrySize,
            out uint storedHeaderCrc,
            out uint storedEntryCrc,
            out int headerSize)
        {
            entryLba = 0;
            numEntries = 0;
            entrySize = 0;
            storedHeaderCrc = 0;
            storedEntryCrc = 0;
            headerSize = 0;
            if (offset < 0 || offset > stream.Length || HeaderSize > stream.Length - offset)
                return false;

            byte[] header = new byte[HeaderSize];
            stream.Position = offset;
            stream.ReadExactly(header, 0, header.Length);
            string signature = Encoding.ASCII.GetString(header, 0, 8);
            if (signature != "EFI PART")
                return false;

            var rawHeaderSize = BitConverter.ToUInt32(header, 12);
            headerSize = rawHeaderSize > int.MaxValue ? int.MaxValue : (int)rawHeaderSize;
            storedHeaderCrc = BitConverter.ToUInt32(header, 16);
            storedEntryCrc = BitConverter.ToUInt32(header, 88);
            entryLba = BitConverter.ToUInt64(header, 72);
            numEntries = BitConverter.ToUInt32(header, 80);
            entrySize = BitConverter.ToUInt32(header, 84);
            return true;
        }

        public GptPartitionInfo? FindPartition(List<GptPartitionInfo> partitions, string label)
        {
            foreach (var p in partitions)
            {
                if (p.Label.Equals(label, StringComparison.OrdinalIgnoreCase))
                    return p;
            }
            return null;
        }
    }

    /// <summary>
    /// One partition entry extracted from a candidate GPT image, normalized to the same
    /// shape as <see cref="PartitionEntry"/> for an exact-match comparison against the live table.
    /// </summary>
    public sealed record GptCandidateEntry(
        string Label,
        ulong FirstLba,
        ulong LastLba,
        ulong SizeBytes);

    /// <summary>Parsed candidate GPT table: header metadata, disk GUID and entry list.</summary>
    public sealed class GptCandidateTable
    {
        public Guid? DiskGuid { get; init; }
        public ulong MyLba { get; init; }
        public ulong AlternateLba { get; init; }
        public ulong EntryLba { get; init; }
        public ulong LastUsableLba { get; init; }
        public int HeaderOffset { get; init; }
        public int EntryOffset { get; init; }
        public long ImageBytes { get; init; }
        public int SectorSize { get; init; }
        public IReadOnlyList<GptCandidateEntry> Entries { get; init; } = Array.Empty<GptCandidateEntry>();
    }

    /// <summary>
    /// Fail-closed validation for a candidate primary/backup GPT pair before it is written
    /// over the device table. The logic is pure and device-free so the gate can be exercised
    /// by unit tests without a serial connection.
    /// </summary>
    public static class GptTableValidator
    {
        private const int HeaderSize = 92;
        private const int MaxEntryCount = 4096;
        private const int MaxEntrySize = 4096;
        private const int MaxLun = 12;

        /// <summary>
        /// Parses one concatenated GPT image and verifies the header CRC32, entry-array CRC32,
        /// entry metadata and LBA bounds. The header may sit at offset 0 (dumped table) or after
        /// the protective MBR at LBA1 (standard package layout); the entry array offset is derived
        /// from the header LBA and entry-array LBA instead of assuming a fixed sector offset.
        /// </summary>
        public static bool TryParseImage(byte[]? data, int sectorSize, out GptCandidateTable? table, out string error)
        {
            table = null;
            error = string.Empty;
            if (data == null || data.Length == 0) { error = "GPT 镜像为空"; return false; }
            if (sectorSize <= 0) { error = "扇区尺寸非法"; return false; }

            // Scan sector by sector for the GPT signature: a backup header can sit after its
            // entry array (factory gpt_backup layout), so a fixed three-offset probe misses it.
            const long MaxScanBytes = 4L * 1024 * 1024;
            long scanLimit = Math.Min(data.Length, MaxScanBytes);
            int? headerOffset = null;
            for (long off = 0; off + HeaderSize <= scanLimit; off += sectorSize)
            {
                if (Encoding.ASCII.GetString(data, (int)off, 8) == "EFI PART")
                {
                    headerOffset = (int)off;
                    break;
                }
            }
            if (headerOffset is null) { error = "GPT 头签名不符"; return false; }
            int hOff = headerOffset.Value;

            uint headerSize = BinaryPrimitives.ReadUInt32LittleEndian(new ReadOnlySpan<byte>(data, hOff + 12, 4));
            if (headerSize < HeaderSize || headerSize > (uint)sectorSize) { error = "GPT 头大小异常"; return false; }

            var myLba = ReadU64(data, hOff + 24);
            var altLba = ReadU64(data, hOff + 32);
            var firstUsable = ReadU64(data, hOff + 40);
            var lastUsable = ReadU64(data, hOff + 48);
            var diskGuidBytes = new ReadOnlySpan<byte>(data, hOff + 56, 16).ToArray();
            var entryLba = ReadU64(data, hOff + 72);
            var entryCount = BinaryPrimitives.ReadUInt32LittleEndian(new ReadOnlySpan<byte>(data, hOff + 80, 4));
            var entrySize = BinaryPrimitives.ReadUInt32LittleEndian(new ReadOnlySpan<byte>(data, hOff + 84, 4));
            var storedEntryCrc = BinaryPrimitives.ReadUInt32LittleEndian(new ReadOnlySpan<byte>(data, hOff + 88, 4));
            var storedHeaderCrc = BinaryPrimitives.ReadUInt32LittleEndian(new ReadOnlySpan<byte>(data, hOff + 16, 4));

            if (entryCount == 0 || entryCount > MaxEntryCount || entrySize < 128 ||
                entrySize > MaxEntrySize || entrySize % 128 != 0)
            {
                error = "GPT 条目区元数据非法";
                return false;
            }

            long entryBytes;
            try { entryBytes = checked((long)entryCount * entrySize); }
            catch (OverflowException) { error = "GPT 条目区尺寸溢出"; return false; }

            // The entry array may sit before the backup header, after it, or at the LBA-derived
            // offset. Try each candidate and keep the one whose entry-array CRC matches the header;
            // a negative relative offset (backup table) is allowed, not rejected outright.
            var relativeOffset = hOff + ((long)entryLba - (long)myLba) * sectorSize;
            var candidateOffsets = new HashSet<long> { relativeOffset, hOff + sectorSize, 0 };
            long entryOffset = -1;
            var entrySpan = default(ReadOnlySpan<byte>);
            foreach (var cand in candidateOffsets)
            {
                if (cand < 0 || cand + entryBytes > data.Length) continue;
                var span = new ReadOnlySpan<byte>(data, (int)cand, (int)entryBytes);
                if (Crc32.Compute(span) == storedEntryCrc)
                {
                    entryOffset = cand;
                    entrySpan = span;
                    break;
                }
            }
            if (entryOffset < 0) { error = "GPT 条目区 CRC32 校验失败"; return false; }

            var headerCopy = new ReadOnlySpan<byte>(data, hOff, (int)headerSize).ToArray();
            BinaryPrimitives.WriteUInt32LittleEndian(new Span<byte>(headerCopy, 16, 4), 0);
            if (Crc32.Compute(headerCopy) != storedHeaderCrc) { error = "GPT 头 CRC32 校验失败"; return false; }

            var entries = new List<GptCandidateEntry>();
            for (uint i = 0; i < entryCount; i++)
            {
                long off = (long)i * entrySize;
                if (off + entrySize > entrySpan.Length) break;
                if (IsAllZero(entrySpan, (int)off, 16)) continue;

                var startLba = BinaryPrimitives.ReadUInt64LittleEndian(entrySpan.Slice((int)off + 32, 8));
                var endLba = BinaryPrimitives.ReadUInt64LittleEndian(entrySpan.Slice((int)off + 40, 8));
                var sectorCount = EdlBounds.TrySectorCount(startLba, endLba);
                if (sectorCount is null) { error = $"GPT 条目 {i} LBA 范围非法"; return false; }
                if (!EdlBounds.TrySectorBytes(sectorCount.Value, sectorSize, out var sizeBytes))
                {
                    error = $"GPT 条目 {i} 容量溢出";
                    return false;
                }
                if (firstUsable > 0 && lastUsable >= firstUsable &&
                    (startLba < firstUsable || endLba > lastUsable))
                {
                    error = $"GPT 条目 {i} 落在可用 LBA 区间之外";
                    return false;
                }

                var nameBytes = entrySpan.Slice((int)off + 56, 72).ToArray();
                var name = Encoding.Unicode.GetString(nameBytes).TrimEnd('\0');
                if (string.IsNullOrWhiteSpace(name)) continue;
                entries.Add(new GptCandidateEntry(name, startLba, endLba, sizeBytes));
            }

            Guid? guid = diskGuidBytes.Any(b => b != 0) ? new Guid(diskGuidBytes) : null;
            table = new GptCandidateTable
            {
                DiskGuid = guid,
                MyLba = myLba,
                AlternateLba = altLba,
                EntryLba = entryLba,
                LastUsableLba = lastUsable,
                HeaderOffset = hOff,
                EntryOffset = (int)entryOffset,
                ImageBytes = data.Length,
                SectorSize = sectorSize,
                Entries = entries,
            };
            return true;
        }

        private static ulong ReadU64(byte[] data, int offset) =>
            BinaryPrimitives.ReadUInt64LittleEndian(new ReadOnlySpan<byte>(data, offset, 8));

        /// <summary>
        /// Validates a candidate primary/backup pair without comparing it to the live
        /// device table. Used by whole-package flashing, where the package may legitimately
        /// change the table layout: the pair itself must still be internally consistent
        /// and must carry the same entries and disk GUID on both copies.
        /// </summary>
        public static bool ValidateCandidatePair(
            int lun,
            GptCandidateTable primary,
            GptCandidateTable backup,
            out string error)
        {
            error = string.Empty;
            if (lun < 0 || lun > MaxLun) { error = $"LUN {lun} 超出允许范围"; return false; }
            if (primary.DiskGuid.HasValue && backup.DiskGuid.HasValue &&
                !primary.DiskGuid.Value.Equals(backup.DiskGuid.Value))
            {
                error = "主备 GPT 的 disk GUID 不一致";
                return false;
            }
            if (!HasReciprocalHeaderLbas(primary, backup))
            {
                error = "主备 GPT 头记录的 MyLBA/AlternateLBA 互指不一致";
                return false;
            }
            if (!EntrySetsEqual(primary.Entries, backup.Entries))
            {
                error = "主备 GPT 条目不一致";
                return false;
            }
            return true;
        }

        private static bool HasReciprocalHeaderLbas(GptCandidateTable primary, GptCandidateTable backup) =>
            primary.MyLba != 0 && backup.MyLba != 0 &&
            primary.AlternateLba == backup.MyLba && backup.AlternateLba == primary.MyLba;

        /// <summary>
        /// Validates a primary/backup candidate pair against the live device table for one LUN.
        /// Both tables must parse cleanly, carry identical entries, and match the device entries
        /// entry-for-entry. The disk GUID is compared when it is readable from either side; when
        /// it cannot be obtained, an exact entry match (name/LUN/LBA/size) plus matching capacity
        /// and a coexisting primary+backup pair is the equivalent precondition: a foreign table
        /// that remaps any range would diverge on at least one of those fields, so GUID absence
        /// does not open a silent bypass.
        /// </summary>
        public static bool ValidatePair(
            int lun,
            GptCandidateTable primary,
            GptCandidateTable backup,
            IReadOnlyList<PartitionEntry> deviceEntries,
            Guid? deviceDiskGuid,
            out string error)
        {
            error = string.Empty;
            if (lun < 0 || lun > MaxLun) { error = $"LUN {lun} 超出允许范围"; return false; }

            if (primary.DiskGuid.HasValue && backup.DiskGuid.HasValue &&
                !primary.DiskGuid.Value.Equals(backup.DiskGuid.Value))
            {
                error = "主备 GPT 的 disk GUID 不一致";
                return false;
            }
            if (!HasReciprocalHeaderLbas(primary, backup))
            {
                error = "主备 GPT 头记录的 MyLBA/AlternateLBA 互指不一致";
                return false;
            }
            if (deviceDiskGuid.HasValue && primary.DiskGuid.HasValue &&
                !deviceDiskGuid.Value.Equals(primary.DiskGuid.Value))
            {
                error = "候选 GPT disk GUID 与设备 GPT 不一致";
                return false;
            }

            if (!EntrySetsEqual(primary.Entries, backup.Entries))
            {
                error = "主备 GPT 条目不一致";
                return false;
            }

            var deviceForLun = deviceEntries.Where(e => e.Lun == lun).ToList();
            if (deviceForLun.Count != primary.Entries.Count)
            {
                error = $"LUN{lun} 候选 GPT 条目数 ({primary.Entries.Count}) 与设备分区表 ({deviceForLun.Count}) 不一致";
                return false;
            }

            foreach (var candidate in primary.Entries)
            {
                var match = deviceForLun.FirstOrDefault(e =>
                    e.Name.Equals(candidate.Label, StringComparison.OrdinalIgnoreCase) &&
                    e.FirstLBA == candidate.FirstLba &&
                    e.LastLBA == candidate.LastLba &&
                    e.SizeBytes == candidate.SizeBytes);
                if (match == null)
                {
                    error = $"LUN{lun} 条目 {candidate.Label} 的 LUN/LBA/容量与设备 GPT 不一致";
                    return false;
                }
            }
            return true;
        }

        /// <summary>
        /// Checks that the rawprogram GPT program's LUN/start sector/sector count agrees with the
        /// candidate GPT header and stays within the candidate image bounds. XML fields are never
        /// forwarded unchecked to the firehose loader. The primary program commonly starts at
        /// sector 0 (protective MBR + header + entries); the backup program starts at the backup
        /// entry array LBA, ahead of the alternate header, so the range only has to cover the
        /// header LBA instead of starting exactly on it.
        /// </summary>
        public static bool ValidateProgramRange(
            GptCandidateTable table,
            bool isPrimary,
            int lun,
            ulong startSector,
            ulong numSectors,
            out string error)
        {
            error = string.Empty;
            if (lun < 0 || lun > MaxLun) { error = $"LUN {lun} 超出允许范围"; return false; }
            if (numSectors == 0) { error = "GPT 程序扇区数为 0"; return false; }
            var lastSectorOpt = EdlBounds.TryLastLba(startSector, numSectors);
            if (lastSectorOpt is null)
            {
                error = "GPT 程序扇区范围溢出";
                return false;
            }
            var lastSector = lastSectorOpt.Value;
            if (!EdlBounds.TrySectorBytes(numSectors, table.SectorSize, out var rangeBytes))
            {
                error = "GPT 程序扇区数容量溢出";
                return false;
            }
            if (rangeBytes < (ulong)table.ImageBytes)
            {
                error = "GPT 程序扇区范围小于候选镜像尺寸";
                return false;
            }

            if (!isPrimary && table.EntryOffset >= table.HeaderOffset)
            {
                error = "该文件是逻辑备份布局（备头在前、条目在后），不能作为 rawprogram 镜像写回";
                return false;
            }

            var targetLba = table.MyLba;
            if (targetLba != 0 && (startSector > targetLba || lastSector < targetLba))
            {
                error = $"GPT 程序范围 [{startSector}, {lastSector}] 未覆盖候选 {(isPrimary ?"主" : "备")} GPT 头 LBA {targetLba}";
                return false;
            }

            // Absolute placement: the image's header and entry array must land on the LBA
            // recorded in the candidate header. A shifted start sector moves the protective MBR
            // onto the header or the header onto the entry array even when the range still
            // covers the header LBA.
            var headerSectorInImage = (ulong)table.HeaderOffset / (ulong)table.SectorSize;
            var entrySectorInImage = (ulong)table.EntryOffset / (ulong)table.SectorSize;
            if (startSector > ulong.MaxValue - headerSectorInImage ||
                startSector + headerSectorInImage != table.MyLba)
            {
                error = $"GPT 头落点 LBA 与候选头记录的 MyLba {table.MyLba} 不一致";
                return false;
            }
            if (startSector > ulong.MaxValue - entrySectorInImage ||
                startSector + entrySectorInImage != table.EntryLba)
            {
                error = $"GPT 条目区落点 LBA 与候选头记录的 EntryLba {table.EntryLba} 不一致";
                return false;
            }
            if (isPrimary)
            {
                if (table.LastUsableLba > 0 && lastSector > table.LastUsableLba)
                {
                    error = $"GPT 程序范围末端 LBA {lastSector} 越过可用边界 {table.LastUsableLba}";
                    return false;
                }
            }
            else if (table.MyLba > 0 && lastSector > table.MyLba)
            {
                error = $"备 GPT 程序范围末端 LBA {lastSector} 超过备份头 LBA {table.MyLba}";
                return false;
            }
            if (!isPrimary && startSector == 0)
            {
                error = "备 GPT 程序起始 LBA 为 0，拒绝覆盖保护 MBR";
                return false;
            }
            return true;
        }

        /// <summary>One rawprogram GPT program descriptor, carrying the XML fields used by the gate.</summary>
        public sealed record GptProgramDescriptor(
            int Lun,
            bool IsPrimary,
            string FileName,
            ulong StartSector,
            ulong NumSectors,
            string? StartSectorExpression = null);

        /// <summary>
        /// Resolves a rawprogram <c>start_sector</c> expression against the disk sector count
        /// recorded in the candidate GPT. Only the qfil-compatible <c>NUM_DISK_SECTORS</c>
        /// form with an optional <c>+N</c> or <c>-N</c> offset (and optional trailing dot) is
        /// accepted; anything else fails closed instead of being treated as sector zero.
        /// </summary>
        public static bool TryResolveProgramStart(
            GptProgramDescriptor program,
            ulong diskSectors,
            out ulong startSector,
            out string error)
        {
            error = string.Empty;
            startSector = program.StartSector;
            if (string.IsNullOrWhiteSpace(program.StartSectorExpression))
                return true;
            if (diskSectors == 0)
            {
                error = "设备总扇区数为 0，无法解析 start_sector 表达式";
                return false;
            }

            string expression = program.StartSectorExpression!.Trim();
            if (expression.EndsWith('.'))
                expression = expression[..^1].TrimEnd();
            const string token = "NUM_DISK_SECTORS";
            if (!expression.StartsWith(token, StringComparison.Ordinal))
            {
                error = $"不支持的 start_sector 表达式：{program.StartSectorExpression}";
                return false;
            }
            string rest = expression[token.Length..].Trim();
            if (rest.Length == 0)
            {
                startSector = diskSectors;
                return true;
            }
            char op = rest[0];
            if (op != '+' && op != '-')
            {
                error = $"不支持的 start_sector 表达式：{program.StartSectorExpression}";
                return false;
            }
            if (!ulong.TryParse(rest[1..].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out ulong operand))
            {
                error = $"不支持的 start_sector 表达式：{program.StartSectorExpression}";
                return false;
            }
            if (op == '+')
            {
                if (diskSectors > ulong.MaxValue - operand)
                {
                    error = $"start_sector 表达式溢出：{program.StartSectorExpression}";
                    return false;
                }
                startSector = diskSectors + operand;
            }
            else
            {
                if (operand > diskSectors)
                {
                    error = $"start_sector 表达式结果为负：{program.StartSectorExpression}";
                    return false;
                }
                startSector = diskSectors - operand;
            }
            if (startSector == 0)
            {
                error = $"start_sector 表达式结果为 0，拒绝覆盖保护 MBR：{program.StartSectorExpression}";
                return false;
            }
            return true;
        }

        /// <summary>
        /// Ensures every LUN in the write set has exactly one PrimaryGPT and one BackupGPT.
        /// A duplicate slot program, a missing slot, or the same LUN defined across multiple
        /// XMLs is rejected: the validated subset must match the programs actually dispatched.
        /// </summary>
        public static bool ValidateProgramSet(IReadOnlyList<GptProgramDescriptor> programs, out string error)
        {
            error = string.Empty;
            foreach (var group in programs.GroupBy(p => p.Lun))
            {
                var primaries = group.Where(p => p.IsPrimary).ToList();
                var backups = group.Where(p => !p.IsPrimary).ToList();
                if (primaries.Count == 0)
                {
                    error = $"LUN{group.Key} 缺少 PrimaryGPT 条目，已拒绝写入";
                    return false;
                }
                if (backups.Count == 0)
                {
                    error = $"LUN{group.Key} 缺少 BackupGPT 条目，已拒绝写入";
                    return false;
                }
                if (primaries.Count > 1)
                {
                    error = $"LUN{group.Key} 存在 {primaries.Count} 条 PrimaryGPT，重复定义已拒绝";
                    return false;
                }
                if (backups.Count > 1)
                {
                    error = $"LUN{group.Key} 存在 {backups.Count} 条 BackupGPT，重复定义已拒绝";
                    return false;
                }
            }
            return true;
        }

        private static bool EntrySetsEqual(IReadOnlyList<GptCandidateEntry> a, IReadOnlyList<GptCandidateEntry> b)
        {
            if (a.Count != b.Count) return false;
            var orderedA = a.OrderBy(e => e.Label, StringComparer.OrdinalIgnoreCase).ToList();
            var orderedB = b.OrderBy(e => e.Label, StringComparer.OrdinalIgnoreCase).ToList();
            for (int i = 0; i < orderedA.Count; i++)
            {
                var x = orderedA[i];
                var y = orderedB[i];
                if (!x.Label.Equals(y.Label, StringComparison.OrdinalIgnoreCase) ||
                    x.FirstLba != y.FirstLba || x.LastLba != y.LastLba || x.SizeBytes != y.SizeBytes)
                    return false;
            }
            return true;
        }

        private static bool IsAllZero(ReadOnlySpan<byte> data, int offset, int length)
        {
            for (int i = 0; i < length; i++)
            {
                if (data[offset + i] != 0) return false;
            }
            return true;
        }
    }
}
