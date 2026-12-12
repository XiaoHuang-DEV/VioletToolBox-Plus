using System;
using System.Buffers.Binary;
using System.IO;

namespace WpfApp1.Ouga;

/// <summary>
/// Parsed anti-rollback (ARB) index from an xbl_config image. A missing or
/// unreadable value reports <see cref="ArbIndex"/> = -1 instead of guessing 0.
/// </summary>
public sealed record XblArbResult(uint MajorVersion, uint MinorVersion, int ArbIndex);

/// <summary>
/// Read-only ARB fuse index parser for xbl_config ELF images (OUGA-06), ported from
/// upstream oujiaflash.cs:7935-8100. The class never writes any ARB-related
/// partition; it only reads bytes. Device read-back streams xbl_config into a temp
/// file on the bridge side and parses it through the same path.
/// </summary>
public static class XblConfigArbParser
{
    public static XblArbResult ParseFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            throw new InvalidDataException("xbl_config 镜像文件不存在。");
        return Parse(File.ReadAllBytes(path));
    }

    public static XblArbResult Parse(byte[] image)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (image.Length < 64)
            throw new InvalidDataException("文件过小，不是有效的 xbl_config 镜像。");

        if (image[0] != 0x7F || image[1] != (byte)'E' || image[2] != (byte)'L' || image[3] != (byte)'F')
            throw new InvalidDataException("文件不是有效的 ELF 镜像。");
        if (image[4] != 2)
            throw new InvalidDataException("xbl_config 不是 ELF64 格式。");
        if (image[5] != 1)
            throw new InvalidDataException("不支持非小端序的 ELF 镜像。");

        ulong programHeaderOffset = ReadUInt64(image, 0x20);
        ushort programHeaderEntrySize = ReadUInt16(image, 0x36);
        ushort programHeaderCount = ReadUInt16(image, 0x38);

        if (programHeaderEntrySize < 56 || programHeaderCount == 0)
            throw new InvalidDataException("ELF 程序头信息无效。");

        ulong hashSegmentOffset = 0;
        ulong hashSegmentSize = 0;
        for (int index = programHeaderCount - 1; index >= 0; index--)
        {
            ulong entryOffset = checked(programHeaderOffset + (ulong)index * programHeaderEntrySize);
            if (entryOffset > (ulong)image.Length || 56UL > (ulong)image.Length - entryOffset)
                throw new InvalidDataException("ELF 程序头超出文件范围。");

            uint segmentType = ReadUInt32(image, (int)entryOffset);
            ulong segmentOffset = ReadUInt64(image, (int)entryOffset + 8);
            ulong segmentFileSize = ReadUInt64(image, (int)entryOffset + 0x20);

            // Same as arbextract: take the last non-empty PT_NULL segment as the HASH segment.
            if (segmentType == 0 && segmentFileSize > 0)
            {
                hashSegmentOffset = segmentOffset;
                hashSegmentSize = segmentFileSize;
                break;
            }
        }

        if (hashSegmentSize == 0)
            throw new InvalidDataException("未找到 xbl_config 的 HASH 段。");
        if (hashSegmentOffset > (ulong)image.Length ||
            hashSegmentSize > (ulong)image.Length - hashSegmentOffset)
            throw new InvalidDataException("HASH 段超出文件范围。");
        if (hashSegmentSize > int.MaxValue)
            throw new InvalidDataException("HASH 段过大，无法安全解析。");

        var hashSegment = new byte[hashSegmentSize];
        Array.Copy(image, (long)hashSegmentOffset, hashSegment, 0, (int)hashSegmentSize);

        int metadataHeaderOffset = -1;
        uint commonMetadataSize = 0;
        uint qtiMetadataSize = 0;
        uint oemMetadataSize = 0;

        for (int offset = 0; offset < 0x1000 && offset + 36 <= hashSegment.Length; offset += 4)
        {
            uint version = ReadUInt32(hashSegment, offset);
            uint commonSize = ReadUInt32(hashSegment, offset + 4);
            uint qtiSize = ReadUInt32(hashSegment, offset + 8);
            uint oemSize = ReadUInt32(hashSegment, offset + 12);
            uint hashTableSize = ReadUInt32(hashSegment, offset + 16);

            if (version < 1 || version > 10 ||
                commonSize > 0x1000 ||
                oemSize < 12 || oemSize > 0x4000 ||
                hashTableSize > 0x4000)
                continue;

            ulong metadataEnd = (ulong)offset + 36UL + commonSize + qtiSize + oemSize;
            if (metadataEnd > (ulong)hashSegment.Length)
                continue;

            metadataHeaderOffset = offset;
            commonMetadataSize = commonSize;
            qtiMetadataSize = qtiSize;
            oemMetadataSize = oemSize;
            break;
        }

        if (metadataHeaderOffset < 0)
            throw new InvalidDataException("未找到 HASH Table Segment Header。");

        ulong oemMetadataOffsetValue =
            (ulong)metadataHeaderOffset + 36UL + commonMetadataSize + qtiMetadataSize;
        if (oemMetadataSize < 12 ||
            oemMetadataOffsetValue > int.MaxValue ||
            oemMetadataOffsetValue + 12UL > (ulong)hashSegment.Length)
            throw new InvalidDataException("OEM Metadata 范围无效。");

        int oemMetadataOffset = (int)oemMetadataOffsetValue;
        uint majorVersion = ReadUInt32(hashSegment, oemMetadataOffset);
        uint minorVersion = ReadUInt32(hashSegment, oemMetadataOffset + 4);
        uint arbIndex = ReadUInt32(hashSegment, oemMetadataOffset + 8);

        return new XblArbResult(majorVersion, minorVersion, (int)arbIndex);
    }

    private static ushort ReadUInt16(byte[] buffer, int offset)
        => BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(offset, sizeof(ushort)));

    private static uint ReadUInt32(byte[] buffer, int offset)
        => BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(offset, sizeof(uint)));

    private static ulong ReadUInt64(byte[] buffer, int offset)
        => BinaryPrimitives.ReadUInt64LittleEndian(buffer.AsSpan(offset, sizeof(ulong)));
}
