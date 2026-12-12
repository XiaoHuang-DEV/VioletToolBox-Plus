using System;
using System.IO;
using System.Linq;
using OplusEdlTool.Services;
using Xunit;

namespace VioletToolBox.Tests;

/// <summary>
/// Package-internal programmer resolution guards: explicit-file detection, Sahara manifest
/// priority, generated multi-image manifest, firehose fallback, OPlus digest/sign pairing,
/// and readable failure text.
/// </summary>
public sealed class EdlProgrammerLocatorTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "violet_locator_" + Guid.NewGuid().ToString("N"));

    private string WriteFile(string name, string content = "payload")
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, content);
        return path;
    }

    private static string ValidManifest(string imagePath = "prog_firehose_ddr.elf") =>
        $"<sahara_config><image image_id=\"13\" image_path=\"{imagePath}\" /></sahara_config>";

    private void WriteCompleteImageSet()
    {
        var names = new[]
        {
            "multi_image_qti.mbn", "multi_image.mbn", "xbl_sc.elf",
            "signed_firmware_soc_view.elf", "sequencer_ram.elf", "tme_config.elf",
            "prog_firehose_ddr.elf", "xbl_config_devprg.elf"
        };
        foreach (var name in names) WriteFile(name, new string('x', name.Length));
    }

    [Fact]
    public void IsPackageDirectoryTrueForDirectoryFalseForFileAndMissing()
    {
        var file = WriteFile("prog_firehose_ddr.elf");
        Assert.True(EdlProgrammerLocator.IsPackageDirectory(_dir));
        Assert.False(EdlProgrammerLocator.IsPackageDirectory(file));
        Assert.False(EdlProgrammerLocator.IsPackageDirectory(Path.Combine(_dir, "missing")));
        Assert.False(EdlProgrammerLocator.IsPackageDirectory(null));
    }

    [Fact]
    public void LocatePrefersExistingSaharaManifestOverFirehose()
    {
        WriteFile("qsahara_device_programmer.xml", ValidManifest());
        WriteFile("prog_firehose_ddr.elf");

        var result = EdlProgrammerLocator.Locate(Directory.GetFiles(_dir), requiresOplusPackage: false);

        Assert.True(result.Found);
        Assert.False(result.GeneratedManifest);
        Assert.NotNull(result.ManifestPath);
        Assert.Null(result.RawFirehosePath);
        Assert.EndsWith("qsahara_device_programmer.xml", result.ManifestPath!);
    }

    [Fact]
    public void LocatePrefersQsaharaDeviceProgrammerNameAmongValidManifests()
    {
        WriteFile("sahara_config.xml", ValidManifest("a.elf"));
        WriteFile("qsahara_device_programmer.xml", ValidManifest("b.elf"));

        var result = EdlProgrammerLocator.Locate(Directory.GetFiles(_dir), requiresOplusPackage: false);

        Assert.EndsWith("qsahara_device_programmer.xml", result.ManifestPath!);
    }

    [Fact]
    public void LocateIgnoresNonSaharaXml()
    {
        WriteFile("rawprogram0.xml", "<data><program label=\"system\" /></data>");
        WriteFile("prog_firehose_ddr.elf");

        var result = EdlProgrammerLocator.Locate(Directory.GetFiles(_dir), requiresOplusPackage: false);

        Assert.Null(result.ManifestPath);
        Assert.NotNull(result.RawFirehosePath);
        Assert.EndsWith("prog_firehose_ddr.elf", result.RawFirehosePath!);
    }

    [Fact]
    public void LocateGeneratesMultiImageManifestWhenImageSetComplete()
    {
        WriteCompleteImageSet();

        var result = EdlProgrammerLocator.Locate(Directory.GetFiles(_dir), requiresOplusPackage: false);

        Assert.True(result.GeneratedManifest);
        Assert.NotNull(result.ManifestPath);
        Assert.True(File.Exists(result.ManifestPath));
        var images = SaharaProgrammerManifest.Load(result.ManifestPath!);
        Assert.Equal(8, images.Count);
        var firehose = images.Single(img => img.ImageId == 13);
        Assert.True(File.Exists(firehose.FilePath));
        Assert.EndsWith("prog_firehose_ddr.elf", firehose.FilePath);
    }

    [Fact]
    public void LocateDoesNotGenerateWhenImageSetIncomplete()
    {
        WriteFile("multi_image_qti.mbn");
        WriteFile("prog_firehose_ddr.elf");

        var result = EdlProgrammerLocator.Locate(Directory.GetFiles(_dir), requiresOplusPackage: false);

        Assert.False(result.GeneratedManifest);
        Assert.Null(result.ManifestPath);
        Assert.EndsWith("prog_firehose_ddr.elf", result.RawFirehosePath!);
    }

    [Fact]
    public void LocateFirehoseFallbackPrefersProgFirehoseName()
    {
        WriteFile("another_loader.elf", new string('y', 4096));
        WriteFile("prog_firehose_ddr.elf", new string('z', 128));

        var result = EdlProgrammerLocator.Locate(Directory.GetFiles(_dir), requiresOplusPackage: false);

        Assert.EndsWith("prog_firehose_ddr.elf", result.RawFirehosePath!);
    }

    [Fact]
    public void LocateFirehoseFallbackExcludesAuxiliaryFiles()
    {
        WriteFile("multi_image.mbn");
        WriteFile("sequencer_ram.elf");
        WriteFile("xbl_sc.elf");
        WriteFile("tme_config.elf");
        WriteFile("loader.elf");

        var result = EdlProgrammerLocator.Locate(Directory.GetFiles(_dir), requiresOplusPackage: false);

        Assert.EndsWith("loader.elf", result.RawFirehosePath!);
    }

    [Fact]
    public void LocateOplusSkipsManifestBranchesAndPairsDigestSign()
    {
        WriteFile("qsahara_device_programmer.xml", ValidManifest());
        WriteFile("prog_firehose_ddr.elf");
        WriteFile("digest.bin");
        WriteFile("sign.bin");

        var result = EdlProgrammerLocator.Locate(Directory.GetFiles(_dir), requiresOplusPackage: true);

        Assert.Null(result.ManifestPath);
        Assert.NotNull(result.RawFirehosePath);
        Assert.EndsWith("prog_firehose_ddr.elf", result.RawFirehosePath!);
        Assert.EndsWith("digest.bin", result.DigestPath!);
        Assert.EndsWith("sign.bin", result.SignaturePath!);
    }

    [Fact]
    public void LocateExplicitSingleFileResolvesAsFirehose()
    {
        var file = WriteFile("devprg.mbn");

        var result = EdlProgrammerLocator.Locate(new[] { file }, requiresOplusPackage: false);

        Assert.Equal(file, result.RawFirehosePath);
        Assert.Null(result.ManifestPath);
    }

    [Fact]
    public void ResolvePackageDirectoryFindsManifestInNestedSubfolder()
    {
        var sub = Path.Combine(_dir, "bootloader");
        Directory.CreateDirectory(sub);
        File.WriteAllText(Path.Combine(sub, "qsahara_device_programmer.xml"), ValidManifest());

        var result = EdlProgrammerLocator.ResolvePackageDirectory(_dir, requiresOplusPackage: false);

        Assert.True(result.Found);
        Assert.EndsWith("qsahara_device_programmer.xml", result.ManifestPath!);
    }

    [Fact]
    public void ResolvePackageDirectoryEmptyDirThrowsReadableErrorWithoutPathOrExe()
    {
        Directory.CreateDirectory(_dir);
        var ex = Assert.Throws<InvalidOperationException>(() =>
            EdlProgrammerLocator.ResolvePackageDirectory(_dir, requiresOplusPackage: false));

        Assert.Contains("未找到", ex.Message);
        Assert.DoesNotContain(_dir, ex.Message);
        Assert.DoesNotContain(".exe", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ResolvePackageDirectoryOplusMissingDigestThrowsReadableError()
    {
        WriteFile("prog_firehose_ddr.elf");
        WriteFile("sign.bin");

        var ex = Assert.Throws<InvalidOperationException>(() =>
            EdlProgrammerLocator.ResolvePackageDirectory(_dir, requiresOplusPackage: true));

        Assert.Contains("digest", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(_dir, ex.Message);
    }

    [Fact]
    public void ResolvePackageDirectoryOplusMissingSignatureThrowsReadableError()
    {
        WriteFile("prog_firehose_ddr.elf");
        WriteFile("digest.bin");

        var ex = Assert.Throws<InvalidOperationException>(() =>
            EdlProgrammerLocator.ResolvePackageDirectory(_dir, requiresOplusPackage: true));

        Assert.Contains("签名", ex.Message);
        Assert.DoesNotContain(_dir, ex.Message);
    }

    [Fact]
    public void ResolvePackageDirectoryMissingPathThrowsWithoutAbsolutePath()
    {
        var missing = Path.Combine(_dir, "no_such_dir");
        var ex = Assert.Throws<InvalidOperationException>(() =>
            EdlProgrammerLocator.ResolvePackageDirectory(missing, requiresOplusPackage: false));

        Assert.DoesNotContain(missing, ex.Message);
        Assert.DoesNotContain(".exe", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); } catch { }
    }
}
