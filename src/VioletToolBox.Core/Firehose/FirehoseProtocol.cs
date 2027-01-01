using System;
using System.Collections.Generic;
using System.Linq;
using System.Security;
using System.Xml.Linq;

namespace VioletToolBox.Core.Firehose
{
    /// <summary>
    /// Firehose XML command builders and response parser. The Firehose host speaks small
    /// XML documents over the USB bulk channel: a command document under <c>&lt;data&gt;</c>,
    /// answered by a response document carrying <c>&lt;response value="ACK|NACK"/&gt;</c>
    /// and optional <c>&lt;log&gt;</c> lines.
    /// </summary>
    public static class FirehoseProtocol
    {
        /// <summary>One <c>&lt;program&gt;</c> entry parsed from a rawprogram-style XML document.</summary>
        public sealed record ProgramEntry(
            string Label,
            string FileName,
            int Lun,
            ulong StartSector,
            ulong NumSectors,
            int SectorSize,
            string? StartSectorExpression = null,
            bool HasStartSector = true,
            bool HasValidSectorSize = true,
            bool Sparse = false,
            ulong FileSectorOffset = 0);

        /// <summary>Parsed Firehose response document.</summary>
        public sealed class Response
        {
            public string Value { get; }
            public IReadOnlyList<string> Logs { get; }
            public bool RawMode { get; }
            public bool IsAck { get; }
            public bool IsNack => !IsAck;

            public Response(string value, IReadOnlyList<string> logs, bool rawMode = false)
            {
                Value = value ?? string.Empty;
                Logs = logs ?? Array.Empty<string>();
                RawMode = rawMode;
                IsAck = string.Equals(Value, "ACK", StringComparison.OrdinalIgnoreCase);
            }
        }

        /// <summary>Builds the configure command selecting the storage medium.</summary>
        public static string BuildConfigure(string memoryName, uint maxPayloadBytes, bool zlpAwareHost)
        {
            var zlp = zlpAwareHost ? "1" : "0";
            return $"<?xml version=\"1.0\" ?><data><configure MemoryName=\"{Escape(memoryName)}\" Verbose=\"0\" " +
                   $"AlwaysValidate=\"0\" MaxDigestTableSizeInBytes=\"8192\" MaxPayloadSizeToTargetInBytes=\"{maxPayloadBytes}\" " +
                   $"ZlpAwareHost=\"{zlp}\" SkipStorageInit=\"0\" /></data>";
        }

        /// <summary>Builds a program command (write image to a sector range).</summary>
        public static string BuildProgram(int sectorSize, string? fileName, int lun, string label,
            ulong startSector, ulong numSectors)
        {
            return $"<?xml version=\"1.0\" ?><data><program SECTOR_SIZE_IN_BYTES=\"{sectorSize}\" " +
                   $"filename=\"{Escape(fileName ?? string.Empty)}\" physical_partition_number=\"{lun}\" " +
                   $"label=\"{Escape(label)}\" start_sector=\"{startSector}\" num_partition_sectors=\"{numSectors}\" " +
                   $"sparse=\"false\" /></data>";
        }

        /// <summary>Builds a read command (read a sector range from the device).</summary>
        public static string BuildRead(int sectorSize, int lun, ulong startSector, ulong numSectors,
            string? fileName = null)
        {
            return $"<?xml version=\"1.0\" ?><data><read SECTOR_SIZE_IN_BYTES=\"{sectorSize}\" " +
                   $"filename=\"{Escape(fileName ?? "read.bin")}\" physical_partition_number=\"{lun}\" " +
                   $"num_partition_sectors=\"{numSectors}\" start_sector=\"{startSector}\" /></data>";
        }

        /// <summary>Builds an erase command over a sector range.</summary>
        public static string BuildErase(int sectorSize, string label, int lun, ulong startSector, ulong numSectors)
        {
            return $"<?xml version=\"1.0\" ?><data><erase SECTOR_SIZE_IN_BYTES=\"{sectorSize}\" " +
                   $"label=\"{Escape(label)}\" physical_partition_number=\"{lun}\" " +
                   $"start_sector=\"{startSector}\" num_partition_sectors=\"{numSectors}\" /></data>";
        }

        /// <summary>Builds the power reset command (device reboots out of EDL).</summary>
        public static string BuildPowerReset() =>
            "<?xml version=\"1.0\" ?><data><power value=\"reset\" /></data>";

        /// <summary>Builds the format command for one LUN.</summary>
        public static string BuildFormat(int lun) =>
            $"<?xml version=\"1.0\" ?><data><format physical_partition_number=\"{lun}\" /></data>";

        /// <summary>Builds the ping/verify command used to probe an alive Firehose session.</summary>
        public static string BuildVerifyPing() =>
            "<?xml version=\"1.0\" ?><data><verify value=\"ping\" EnableVip=\"1\" /></data>";

        /// <summary>Builds the sha256 initialization command.</summary>
        public static string BuildSha256Init() =>
            "<?xml version=\"1.0\" ?><data><sha256init Verbose=\"1\" /></data>";

        /// <summary>
        /// Builds the <c>&lt;setbootablestoragedrive&gt;</c> command selecting which
        /// storage medium the boot ROM treats as bootable.
        /// </summary>
        /// <param name="value">0 = eMMC, 1 = UFS, 2 = secondary; the range is validated by the caller.</param>
        /// <exception cref="ArgumentOutOfRangeException">The value is outside 0..2.</exception>
        public static string BuildSetBootableStorageDrive(int value)
        {
            if (value is < 0 or > 2)
                throw new ArgumentOutOfRangeException(nameof(value), "setbootablestoragedrive value must be 0, 1 or 2.");
            return $"<?xml version=\"1.0\" ?><data><setbootablestoragedrive value=\"{value}\" /></data>";
        }

        /// <summary>
        /// Builds the <c>&lt;sig&gt;</c> auth node announcing the following signed blob.
        /// The raw blob itself is sent as a bulk payload after this command is ACKed.
        /// </summary>
        public static string BuildSigCommand(string targetName, int sizeBytes, bool verbose)
        {
            var verboseFlag = verbose ? "1" : "0";
            return $"<?xml version=\"1.0\" ?><data><sig TargetName=\"{Escape(targetName)}\" " +
                   $"size_in_bytes=\"{sizeBytes}\" verbose=\"{verboseFlag}\" /></data>";
        }

        /// <summary>
        /// Parses all <c>&lt;program&gt;</c> entries from a rawprogram-style XML. Entries that
        /// carry no usable sector range are skipped.
        /// </summary>
        public static IReadOnlyList<ProgramEntry> ParseProgramCommands(string xml)
        {
            if (string.IsNullOrWhiteSpace(xml))
                throw new EdlTransportException("Firehose 命令 XML 为空");

            XDocument doc;
            try
            {
                doc = XDocument.Parse(xml);
            }
            catch (Exception ex) when (ex is System.Xml.XmlException or ArgumentException)
            {
                throw new EdlTransportException($"Firehose 命令 XML 解析失败：{ex.Message}", ex);
            }

            var entries = new List<ProgramEntry>();
            foreach (var program in doc.Descendants("program"))
            {
                var label = (string?)program.Attribute("label") ?? string.Empty;
                var fileName = (string?)program.Attribute("filename") ?? string.Empty;
                var lun = int.TryParse((string?)program.Attribute("physical_partition_number"), out var parsedLun)
                    ? parsedLun : 0;
                var startAttr = program.Attribute("start_sector");
                var startText = startAttr?.Value.Trim();
                var hasStartSector = startAttr != null && !string.IsNullOrWhiteSpace(startText);
                ulong startSector = 0;
                string? startExpression = null;
                if (hasStartSector && !ulong.TryParse(startText, out startSector))
                {
                    startSector = 0;
                    startExpression = startText;
                }
                var numSectors = ulong.TryParse((string?)program.Attribute("num_partition_sectors"), out var parsedNum)
                    ? parsedNum : 0;
                var sectorSizeText = ((string?)program.Attribute("SECTOR_SIZE_IN_BYTES"))?.Trim();
                var hasValidSectorSize = int.TryParse(sectorSizeText, out var parsedSize) && parsedSize > 0;
                var sectorSize = hasValidSectorSize ? parsedSize : 4096;
                var sparseText = ((string?)program.Attribute("sparse"))?.Trim();
                var sparse = string.Equals(sparseText, "true", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(sparseText, "1", StringComparison.OrdinalIgnoreCase);
                var fileOffsetText = ((string?)program.Attribute("file_sector_offset"))?.Trim();
                ulong fileSectorOffset = 0;
                if (!string.IsNullOrWhiteSpace(fileOffsetText) && !ulong.TryParse(fileOffsetText, out fileSectorOffset))
                    fileSectorOffset = ulong.MaxValue;
                entries.Add(new ProgramEntry(label, fileName, lun, startSector, numSectors, sectorSize,
                    startExpression, hasStartSector, hasValidSectorSize, sparse, fileSectorOffset));
            }
            return entries;
        }

        /// <summary>True when the XML carries a <c>&lt;patch&gt;</c> entry (not handled by the native transport).</summary>
        public static bool ContainsPatchCommand(string xml)
        {
            if (string.IsNullOrWhiteSpace(xml)) return false;
            try
            {
                return XDocument.Parse(xml).Descendants("patch").Any();
            }
            catch (System.Xml.XmlException)
            {
                return false;
            }
        }

        /// <summary>Parses a Firehose response document.</summary>
        /// <exception cref="EdlTransportException">The response is not a valid Firehose XML document.</exception>
        public static Response ParseResponse(ReadOnlySpan<byte> responseBytes)
        {
            if (responseBytes.Length == 0)
                throw new EdlTransportException("Firehose 应答为空");

            string text;
            try
            {
                text = System.Text.Encoding.UTF8.GetString(responseBytes);
            }
            catch (Exception ex) when (ex is System.Text.DecoderFallbackException or ArgumentException)
            {
                throw new EdlTransportException("Firehose 应答不是有效的 UTF-8 文本", ex);
            }

            XDocument doc;
            try
            {
                doc = XDocument.Parse(text);
            }
            catch (Exception ex) when (ex is System.Xml.XmlException or ArgumentException)
            {
                throw new EdlTransportException($"Firehose 应答 XML 解析失败：{ex.Message}", ex);
            }

            var response = doc.Descendants("response").FirstOrDefault();
            var value = (string?)response?.Attribute("value") ?? string.Empty;
            var rawModeText = (string?)response?.Attribute("rawmode") ?? (string?)response?.Attribute("rawMode");
            var rawMode = string.Equals(rawModeText, "true", StringComparison.OrdinalIgnoreCase);
            var logs = doc.Descendants("log")
                .Select(log =>
                {
                    var attributeValue = (string?)log.Attribute("value");
                    return !string.IsNullOrWhiteSpace(attributeValue)
                        ? attributeValue
                        : (string?)log.Value ?? string.Empty;
                })
                .Where(line => !string.IsNullOrWhiteSpace(line))
                .ToList();
            return new Response(value, logs, rawMode);
        }

        /// <summary>Ceiling division: number of sectors needed to hold <paramref name="bytes"/> bytes.</summary>
        public static ulong SectorsForBytes(ulong bytes, int sectorSize)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sectorSize);
            return bytes == 0 ? 0 : (bytes + (ulong)sectorSize - 1) / (ulong)sectorSize;
        }

        /// <summary>Byte count covered by <paramref name="sectors"/> sectors.</summary>
        public static ulong BytesForSectors(ulong sectors, int sectorSize)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sectorSize);
            return sectors * (ulong)sectorSize;
        }

        /// <summary>XML-escapes an attribute value.</summary>
        public static string Escape(string? text) =>
            SecurityElement.Escape(text ?? string.Empty) ?? string.Empty;
    }
}
