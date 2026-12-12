using System;
using System.IO;
using OplusEdlTool.Services;
using Xunit;

namespace VioletToolBox.Tests;

/// <summary>
/// Pure sahara_config.xml manifest parsing guards: detection, required fields,
/// duplicate image_id rejection, and QSaharaServer argument construction.
/// </summary>
public sealed class SaharaProgrammerManifestTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "violet_manifest_" + Guid.NewGuid().ToString("N"));

    private string WriteFile(string name, string content)
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, content);
        return path;
    }

    private const string ValidManifest = """
<sahara_config>
  <image image_id="13" image_path="devprg.mbn" />
  <image image_id="14" image_path="xbl.elf" />
</sahara_config>
""";

    [Fact]
    public void IsManifestTrueForSaharaXml()
    {
        var path = WriteFile("sahara_config.xml", ValidManifest);
        Assert.True(SaharaProgrammerManifest.IsManifest(path));
    }

    [Theory]
    [InlineData("devprg.mbn")]
    [InlineData("missing.xml")]
    public void IsManifestFalseForNonManifest(string name)
    {
        var path = name == "missing.xml"
            ? Path.Combine(_dir, name)
            : WriteFile(name, "raw");
        Assert.False(SaharaProgrammerManifest.IsManifest(path));
    }

    [Fact]
    public void LoadMissingFileRejected()
    {
        Assert.Throws<InvalidDataException>(() =>
            SaharaProgrammerManifest.Load(Path.Combine(_dir, "nope.xml")));
    }

    [Fact]
    public void LoadNonSaharaRootRejected()
    {
        var path = WriteFile("other.xml", "<config><image image_id=\"13\" image_path=\"a\" /></config>");
        Assert.Throws<InvalidDataException>(() => SaharaProgrammerManifest.Load(path));
    }

    [Fact]
    public void LoadMissingImageIdRejected()
    {
        var path = WriteFile("bad.xml", "<sahara_config><image image_path=\"a\" /></sahara_config>");
        Assert.Throws<InvalidDataException>(() => SaharaProgrammerManifest.Load(path));
    }

    [Fact]
    public void LoadMissingImagePathRejected()
    {
        var path = WriteFile("bad.xml", "<sahara_config><image image_id=\"13\" /></sahara_config>");
        Assert.Throws<InvalidDataException>(() => SaharaProgrammerManifest.Load(path));
    }

    [Fact]
    public void LoadDuplicateImageIdRejected()
    {
        var path = WriteFile("dup.xml",
            "<sahara_config><image image_id=\"13\" image_path=\"a\" /><image image_id=\"13\" image_path=\"b\" /></sahara_config>");
        Assert.Throws<InvalidDataException>(() => SaharaProgrammerManifest.Load(path));
    }

    [Fact]
    public void LoadEmptyImagesRejected()
    {
        var path = WriteFile("empty.xml", "<sahara_config></sahara_config>");
        Assert.Throws<InvalidDataException>(() => SaharaProgrammerManifest.Load(path));
    }

    [Fact]
    public void LoadValidPreservesIdsAndPaths()
    {
        var path = WriteFile("sahara_config.xml", ValidManifest);
        var images = SaharaProgrammerManifest.Load(path);
        Assert.Equal(2, images.Count);
        Assert.Equal(13, images[0].ImageId);
        Assert.Equal("devprg.mbn", images[0].FilePath);
        Assert.Equal(14, images[1].ImageId);
    }

    [Fact]
    public void BuildArgumentsFormatsSFlagPairs()
    {
        var path = WriteFile("sahara_config.xml", ValidManifest);
        var images = SaharaProgrammerManifest.Load(path);
        var args = SaharaProgrammerManifest.BuildArguments(images);
        Assert.Equal("-s 13:\"devprg.mbn\" -s 14:\"xbl.elf\"", args);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); } catch { }
    }
}
