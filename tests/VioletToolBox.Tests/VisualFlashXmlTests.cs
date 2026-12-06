using System.Xml.Linq;
using VioletToolBox.Core;
using Xunit;

namespace VioletToolBox.Tests;

public sealed class VisualFlashXmlTests
{
    [Fact]
    public void Build_EmitsProgrammerAttributesInSectorOrder()
    {
        var xml = VisualFlashXml.Build(2, new[]
        {
            new VisualRawProgramEntry("boot.img", "boot", 2, 4096, 2048, 1024),
            new VisualRawProgramEntry("gpt_main2.bin", "PrimaryGPT", 2, 4096, 0, 34),
            new VisualRawProgramEntry("gpt_backup2.bin", "BackupGPT", 2, 4096, 4096, 33),
        });

        var document = XDocument.Parse(xml);
        var programs = document.Root!.Elements("program").ToList();
        Assert.Equal(3, programs.Count);
        Assert.Equal("PrimaryGPT", programs[0].Attribute("label")!.Value);
        Assert.Equal("boot", programs[1].Attribute("label")!.Value);
        Assert.Equal("BackupGPT", programs[2].Attribute("label")!.Value);

        var boot = programs[1];
        Assert.Equal("2", boot.Attribute("physical_partition_number")!.Value);
        Assert.Equal("4096", boot.Attribute("SECTOR_SIZE_IN_BYTES")!.Value);
        Assert.Equal("0x800000", boot.Attribute("start_byte_hex")!.Value);
        Assert.Equal("2048", boot.Attribute("start_sector")!.Value);
        Assert.Equal("1024", boot.Attribute("num_partition_sectors")!.Value);
        Assert.Equal("4096", boot.Attribute("size_in_KB")!.Value);
        Assert.Equal("false", boot.Attribute("sparse")!.Value);
    }

    [Fact]
    public void Build_RejectsEmptyOrInvalidEntries()
    {
        Assert.Throws<ArgumentException>(() => VisualFlashXml.Build(0, Array.Empty<VisualRawProgramEntry>()));
        Assert.Throws<ArgumentOutOfRangeException>(() => VisualFlashXml.Build(0, new[]
        {
            new VisualRawProgramEntry("boot.img", "boot", 0, 4096, 1, 0),
        }));
        Assert.Throws<ArgumentException>(() => VisualFlashXml.Build(0, new[]
        {
            new VisualRawProgramEntry("", "boot", 0, 4096, 1, 1),
        }));
    }

    [Fact]
    public void FileNameForLun_UsesProgrammerConvention()
    {
        Assert.Equal("rawprogram5.xml", VisualFlashXml.FileNameForLun(5));
    }
}
