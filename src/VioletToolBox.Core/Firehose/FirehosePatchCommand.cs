using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;

namespace VioletToolBox.Core.Firehose
{
    /// <summary>
    /// One <c>&lt;patch&gt;</c> entry from a real oplus <c>patchN.xml</c> document. The
    /// original attribute strings are kept verbatim (sector expressions such as
    /// <c>NUM_DISK_SECTORS-1.</c> and values such as <c>CRC32(...)</c> are resolved by the
    /// device, never converted to numbers on the host).
    /// </summary>
    public sealed record PatchEntry(
        string SectorSize,
        string ByteOffset,
        string FileName,
        string PhysicalPartitionNumber,
        string SizeInBytes,
        string StartSector,
        string Value,
        string What,
        string Label,
        string RawElement)
    {
        /// <summary>
        /// True for a <c>filename="DISK"</c> patch that the device applies itself. Local file
        /// patches (<c>gpt_main0.bin</c>, <c>gpt_backup0.bin</c>, ...) are not sent over
        /// Firehose, matching the qfil behavior.
        /// </summary>
        public bool IsDiskPatch =>
            string.Equals(FileName.Trim(), "DISK", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Native dispatch plan for a patch XML document.</summary>
    public sealed record PatchDispatchPlan(
        IReadOnlyList<string> DiskCommands,
        IReadOnlyList<PatchEntry> DiskPatches,
        IReadOnlyList<PatchEntry> SkippedLocalPatches);

    /// <summary>
    /// Parser and command builder for the oplus <c>&lt;patches&gt;</c> XML document. Each
    /// <c>&lt;patch&gt;</c> node patches a few bytes at a sector/offset on a LUN; the root
    /// element is <c>&lt;patches&gt;</c> (not the rawprogram <c>&lt;data&gt;</c> document).
    /// </summary>
    public static class FirehosePatchCommand
    {
        /// <summary>
        /// Parses every <c>&lt;patch&gt;</c> node from the supplied XML, preserving the raw
        /// attribute strings and the original element markup.
        /// </summary>
        /// <exception cref="EdlTransportException">The XML is empty or malformed.</exception>
        public static IReadOnlyList<PatchEntry> Parse(string xml)
        {
            if (string.IsNullOrWhiteSpace(xml))
                throw new EdlTransportException("Firehose patch XML 为空");

            XDocument doc;
            try
            {
                doc = XDocument.Parse(xml);
            }
            catch (Exception ex) when (ex is System.Xml.XmlException or ArgumentException)
            {
                throw new EdlTransportException($"Firehose patch XML 解析失败：{ex.Message}", ex);
            }

            var entries = new List<PatchEntry>();
            foreach (var patch in doc.Descendants())
            {
                if (!string.Equals(patch.Name.LocalName, "patch", StringComparison.Ordinal))
                    continue;
                entries.Add(new PatchEntry(
                    ReadAttribute(patch, "SECTOR_SIZE_IN_BYTES"),
                    ReadAttribute(patch, "byte_offset"),
                    ReadAttribute(patch, "filename"),
                    ReadAttribute(patch, "physical_partition_number"),
                    ReadAttribute(patch, "size_in_bytes"),
                    ReadAttribute(patch, "start_sector"),
                    ReadAttribute(patch, "value"),
                    ReadAttribute(patch, "what"),
                    ReadAttribute(patch, "label"),
                    patch.ToString(SaveOptions.DisableFormatting)));
            }

            return entries;
        }

        /// <summary>True when the document carries at least one <c>&lt;patch&gt;</c> node.</summary>
        public static bool ContainsPatch(string xml)
        {
            if (string.IsNullOrWhiteSpace(xml)) return false;
            try
            {
                return XDocument.Parse(xml)
                    .Descendants()
                    .Any(node => string.Equals(node.Name.LocalName, "patch", StringComparison.Ordinal));
            }
            catch (System.Xml.XmlException)
            {
                return false;
            }
        }

        /// <summary>
        /// Wraps one <c>filename="DISK"</c> patch into the Firehose command document
        /// <c>&lt;?xml version="1.0" ?&gt;&lt;data&gt;&lt;patch .../&gt;&lt;/data&gt;</c>,
        /// keeping the original element attributes untouched.
        /// </summary>
        /// <exception cref="EdlTransportException">The entry is not a DISK patch or carries no element.</exception>
        public static string BuildDiskPatchCommand(PatchEntry entry)
        {
            ArgumentNullException.ThrowIfNull(entry);
            if (!entry.IsDiskPatch)
            {
                throw new EdlTransportException(
                    $"仅 filename 为 DISK 的补丁可下发设备：{entry.FileName}");
            }
            var element = entry.RawElement;
            if (string.IsNullOrWhiteSpace(element) ||
                !element.StartsWith("<patch", StringComparison.OrdinalIgnoreCase))
            {
                throw new EdlTransportException("补丁条目缺少原始 <patch> 节点");
            }
            return "<?xml version=\"1.0\" ?><data>" + element + "</data>";
        }

        /// <summary>
        /// Splits parsed patch entries into the commands sent to the device (DISK patches)
        /// and the local file patches that must be skipped (never sent over Firehose).
        /// </summary>
        public static PatchDispatchPlan PlanDevicePatches(IReadOnlyList<PatchEntry> entries)
        {
            ArgumentNullException.ThrowIfNull(entries);
            var diskPatches = new List<PatchEntry>();
            var commands = new List<string>();
            var skipped = new List<PatchEntry>();
            foreach (var entry in entries)
            {
                if (entry == null)
                    continue;
                if (entry.IsDiskPatch)
                {
                    diskPatches.Add(entry);
                    commands.Add(BuildDiskPatchCommand(entry));
                }
                else
                {
                    skipped.Add(entry);
                }
            }
            return new PatchDispatchPlan(commands, diskPatches, skipped);
        }

        private static string ReadAttribute(XElement element, string name)
        {
            var attribute = element.Attribute(name);
            if (attribute == null)
            {
                foreach (var candidate in element.Attributes())
                {
                    if (string.Equals(candidate.Name.LocalName, name, StringComparison.OrdinalIgnoreCase))
                    {
                        attribute = candidate;
                        break;
                    }
                }
            }
            return attribute?.Value ?? string.Empty;
        }
    }
}
