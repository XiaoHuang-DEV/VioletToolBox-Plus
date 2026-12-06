using System.Globalization;
using System.Xml.Linq;

namespace VioletToolBox.Core;

/// <summary>
/// One entry in a programmer rawprogram XML. Sectors are the unit used by the
/// device's partition table; byte offsets are derived from the sector size.
/// </summary>
internal sealed record VisualRawProgramEntry(
    string FileName,
    string Label,
    int Lun,
    int SectorSize,
    ulong StartSector,
    ulong SectorCount);

/// <summary>
/// Generates rawprogram XML for images read back from a live GPT. The caller is
/// responsible for validating file names and confirming that each image is
/// exactly the number of sectors recorded in GPT.
/// </summary>
internal static class VisualFlashXml
{
    public static string Build(int lun, IEnumerable<VisualRawProgramEntry> entries)
    {
        var ordered = entries
            .Where(entry => entry.Lun == lun)
            .OrderBy(entry => entry.StartSector)
            .ToList();
        if (ordered.Count == 0)
            throw new ArgumentException("XML 至少需要一个分区条目。", nameof(entries));

        foreach (var entry in ordered)
        {
            if (entry.SectorSize <= 0 || entry.SectorCount == 0)
                throw new ArgumentOutOfRangeException(nameof(entries), "分区扇区大小或扇区数无效。");
            if (string.IsNullOrWhiteSpace(entry.FileName) || string.IsNullOrWhiteSpace(entry.Label))
                throw new ArgumentException("分区文件名和标签不能为空。", nameof(entries));
        }

        var root = new XElement("data",
            ordered.Select(entry => new XElement("program",
                new XAttribute("SECTOR_SIZE_IN_BYTES", entry.SectorSize),
                new XAttribute("file_sector_offset", "0"),
                new XAttribute("filename", entry.FileName),
                new XAttribute("label", entry.Label),
                new XAttribute("num_partition_sectors", entry.SectorCount.ToString(CultureInfo.InvariantCulture)),
                new XAttribute("physical_partition_number", entry.Lun),
                new XAttribute("size_in_KB", ((decimal)entry.SectorCount * entry.SectorSize / 1024m).ToString("0.###", CultureInfo.InvariantCulture)),
                new XAttribute("sparse", "false"),
                new XAttribute("start_byte_hex", string.Format(CultureInfo.InvariantCulture, "0x{0:X}", entry.StartSector * (ulong)entry.SectorSize)),
                new XAttribute("start_sector", entry.StartSector.ToString(CultureInfo.InvariantCulture)))));

        var document = new XDocument(new XDeclaration("1.0", "utf-8", null), root);
        return document.ToString(SaveOptions.DisableFormatting);
    }

    public static string FileNameForLun(int lun) => $"rawprogram{lun}.xml";
}
