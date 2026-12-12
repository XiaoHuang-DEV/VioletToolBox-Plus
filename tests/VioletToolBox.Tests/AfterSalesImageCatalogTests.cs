using System.IO;
using System.Linq;
using WpfApp1.Ouga;
using Xunit;

namespace VioletToolBox.Tests;

public sealed class AfterSalesImageCatalogTests
{
    private static string Root => Path.Combine(Path.GetTempPath(), "ouga_catalog_test");

    private static string Make(string root, params string[] relative)
        => Path.Combine(new[] { root }.Concat(relative).ToArray());

    [Fact]
    public void ImagesDirectoryWinsOverCarrierSubdirectory()
    {
        var root = Root;
        var files = new[]
        {
            Make(root, "IMAGES", "system.img"),
            Make(root, "my_carrier", "system.img")
        };
        var result = AfterSalesImageCatalog.Collect(root, files);
        var entry = Assert.Single(result, e => e.Partition == "system");
        Assert.EndsWith(Path.Combine("IMAGES", "system.img"), entry.FilePath);
    }

    [Fact]
    public void CarrierSubdirectoryBeatsRoot()
    {
        var root = Root;
        var files = new[]
        {
            Make(root, "product.img"),
            Make(root, "my_bigball", "product.img")
        };
        var result = AfterSalesImageCatalog.Collect(root, files);
        var entry = Assert.Single(result, e => e.Partition == "product");
        Assert.Contains("my_bigball", entry.FilePath);
    }

    [Theory]
    [InlineData("super_def.01.json")]
    [InlineData("ProFile.xml")]
    [InlineData("version_info.txt")]
    [InlineData("manifest.json")]
    public void ConfigAndMarkerFilesAreNotPartitions(string name)
    {
        var root = Root;
        var files = new[] { Make(root, name) };
        Assert.Empty(AfterSalesImageCatalog.Collect(root, files));
    }

    [Fact]
    public void NonImageExtensionsAreSkipped()
    {
        var root = Root;
        var files = new[] { Make(root, "boot.zip"), Make(root, "boot.txt") };
        Assert.Empty(AfterSalesImageCatalog.Collect(root, files));
    }

    [Fact]
    public void SamePartitionInDifferentDirsDedupesToPreferred()
    {
        var root = Root;
        var files = new[]
        {
            Make(root, "my_heytap", "vendor.img"),
            Make(root, "RADIO", "modem.img"),
            Make(root, "my_carrier", "vendor.img")
        };
        var result = AfterSalesImageCatalog.Collect(root, files);
        Assert.Equal(2, result.Count);
        Assert.Contains(result, e => e.Partition == "modem");
    }
}
