using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using VioletToolBox.Edl;

namespace VioletToolBox.Core.Firehose
{
    /// <summary>One partition entry decoded from a raw GPT blob.</summary>
    public sealed record UfsGptPartitionEntry(
        string Name,
        string TypeGuid,
        int Lun,
        ulong FirstLba,
        ulong LastLba,
        ulong SizeBytes);

    /// <summary>One <c>&lt;program&gt;</c> entry describing a GPT read for one LUN.</summary>
    public sealed record UfsGptLunRead(int Lun, ulong StartSector, ulong NumSectors, int SectorSize);

    /// <summary>
    /// Builders and parser for the <c>ufs_gpt.xml</c> Firehose document and the raw
    /// GPT blob it reads back. Kept free of process/device dependencies so the
    /// sector-range and field decoding can be exercised offline.
    /// </summary>
    public static class UfsGptXml
    {
        private const int HeaderSignatureSize = 8;
        private const string HeaderSignature = "EFI PART";
        private const int EntrySizeMin = 128;
        private const int EntrySizeMax = 4096;
        private const int MaxEntryCount = 4096;
        private const int GuidByteSize = 16;

        /// <summary>
        /// Builds the ufs_gpt.xml document reading the GPT header of each requested LUN.
        /// </summary>
        public static string BuildGptReadXml(IReadOnlyList<UfsGptLunRead> reads)
        {
            ArgumentNullException.ThrowIfNull(reads);
            if (reads.Count == 0)
                throw new ArgumentException("ufs_gpt.xml needs at least one LUN read", nameof(reads));

            var lines = new List<string>(reads.Count)
            {
                "<?xml version=\"1.0\" ?><data>"
            };
            foreach (var read in reads)
            {
                lines.Add(
                    $"<program SECTOR_SIZE_IN_BYTES=\"{read.SectorSize}\" filename=\"gpt_main{read.Lun}.bin\" " +
                    $"physical_partition_number=\"{read.Lun}\" label=\"gpt_lun{read.Lun}\" " +
                    $"start_sector=\"{read.StartSector}\" num_partition_sectors=\"{read.NumSectors}\" />");
            }
            lines.Add("</data>");
            return string.Concat(lines);
        }

        /// <summary>Builds the program document used to read the super partition range.</summary>
        public static string BuildSuperReadXml(ulong startSector, ulong numSectors, int sectorSize, string outputFileName)
        {
            return $"<?xml version=\"1.0\" ?><data><program SECTOR_SIZE_IN_BYTES=\"{sectorSize}\" " +
                   $"filename=\"{FirehoseProtocol.Escape(outputFileName)}\" physical_partition_number=\"0\" " +
                   $"label=\"super\" start_sector=\"{startSector}\" num_partition_sectors=\"{numSectors}\" /></data>";
        }

        /// <summary>Parses the <c>&lt;program&gt;</c> reads declared in a ufs_gpt.xml document.</summary>
        public static IReadOnlyList<UfsGptLunRead> ParseGptReadXml(string xml)
        {
            if (string.IsNullOrWhiteSpace(xml))
                throw new EdlTransportException("ufs_gpt.xml 为空");

            XDocument doc;
            try
            {
                doc = XDocument.Parse(xml);
            }
            catch (Exception ex) when (ex is System.Xml.XmlException or ArgumentException)
            {
                throw new EdlTransportException($"ufs_gpt.xml 解析失败：{ex.Message}", ex);
            }

            var reads = new List<UfsGptLunRead>();
            foreach (var program in doc.Descendants("program"))
            {
                var lun = int.TryParse((string?)program.Attribute("physical_partition_number"), out var parsedLun)
                    ? parsedLun : 0;
                var startSector = ulong.TryParse((string?)program.Attribute("start_sector"), out var parsedStart)
                    ? parsedStart : 0;
                var numSectors = ulong.TryParse((string?)program.Attribute("num_partition_sectors"), out var parsedNum)
                    ? parsedNum : 0;
                var sectorSize = int.TryParse((string?)program.Attribute("SECTOR_SIZE_IN_BYTES"), out var parsedSize)
                    ? parsedSize : 4096;
                reads.Add(new UfsGptLunRead(lun, startSector, numSectors, sectorSize));
            }
            return reads;
        }

        /// <summary>
        /// Parses a raw GPT blob (one padding sector, header sector, entry array) into
        /// partition entries with every decoded field. A missing or malformed header
        /// yields an empty list rather than a half-decoded partition.
        /// </summary>
        public static IReadOnlyList<UfsGptPartitionEntry> ParseGptBlob(ReadOnlySpan<byte> data, int sectorSize)
        {
            if (sectorSize <= 0)
                throw new ArgumentOutOfRangeException(nameof(sectorSize), "Sector size must be greater than zero");
            if (data.Length < HeaderSignatureSize)
                return Array.Empty<UfsGptPartitionEntry>();

            var headerOffset = FindHeaderOffset(data, sectorSize);
            if (headerOffset < 0)
                return Array.Empty<UfsGptPartitionEntry>();

            var header = data.Slice(headerOffset);
            if (header.Length < 92)
                return Array.Empty<UfsGptPartitionEntry>();

            var entryCount = BitConverter.ToUInt32(header.Slice(80));
            var entrySize = BitConverter.ToUInt32(header.Slice(84));
            if (entryCount == 0 || entryCount > MaxEntryCount ||
                entrySize < EntrySizeMin || entrySize > EntrySizeMax || entrySize % 8 != 0)
                return Array.Empty<UfsGptPartitionEntry>();

            var entryBytes = checked((ulong)entryCount * entrySize);
            var entryOffset = (ulong)headerOffset + (ulong)sectorSize;
            if (entryOffset + entryBytes > (ulong)data.Length)
                return Array.Empty<UfsGptPartitionEntry>();

            var entries = new List<UfsGptPartitionEntry>((int)entryCount);
            for (var i = 0; i < entryCount; i++)
            {
                var offset = (int)(entryOffset + (ulong)i * entrySize);
                if (offset + EntrySizeMin > data.Length) break;

                var typeGuidBytes = data.Slice(offset, GuidByteSize).ToArray();
                var firstLba = BitConverter.ToUInt64(data.Slice(offset + 32));
                var lastLba = BitConverter.ToUInt64(data.Slice(offset + 40));
                var nameBytes = data.Slice(offset + 56, 72).ToArray();
                var name = Encoding.Unicode.GetString(nameBytes).TrimEnd('\0');

                if (firstLba == 0 && lastLba == 0) continue;
                var sizeBytes = EdlBounds.TrySectorCount(firstLba, lastLba) is { } count &&
                    EdlBounds.TrySectorBytes(count, sectorSize, out var size)
                    ? size : 0UL;

                entries.Add(new UfsGptPartitionEntry(
                    string.IsNullOrWhiteSpace(name) ? $"part{i}" : name,
                    GuidToString(typeGuidBytes),
                    0,
                    firstLba,
                    lastLba,
                    sizeBytes));
            }
            return entries;
        }

        /// <summary>Locates the entry named <c>super</c> (case-insensitive) in the decoded list.</summary>
        public static UfsGptPartitionEntry? FindSuper(IReadOnlyList<UfsGptPartitionEntry> entries)
        {
            ArgumentNullException.ThrowIfNull(entries);
            return entries.FirstOrDefault(e =>
                e.Name.Equals("super", StringComparison.OrdinalIgnoreCase));
        }

        private static int FindHeaderOffset(ReadOnlySpan<byte> data, int sectorSize)
        {
            var scanSectors = Math.Min(3, data.Length / sectorSize);
            for (var sector = 0; sector < scanSectors; sector++)
            {
                var offset = sector * sectorSize;
                if (offset + HeaderSignatureSize > data.Length) break;
                if (Encoding.ASCII.GetString(data.Slice(offset, HeaderSignatureSize)) == HeaderSignature)
                    return offset;
            }
            return -1;
        }

        private static string GuidToString(byte[] bytes)
        {
            if (bytes.Length < GuidByteSize) return string.Empty;
            var a = BitConverter.ToInt32(bytes, 0);
            var c = BitConverter.ToInt16(bytes, 4);
            var d = BitConverter.ToInt16(bytes, 6);
            return new Guid(a, c, d, bytes[8], bytes[9], bytes[10], bytes[11],
                bytes[12], bytes[13], bytes[14], bytes[15]).ToString();
        }
    }
}
