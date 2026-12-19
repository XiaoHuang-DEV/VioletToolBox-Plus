using System;
using System.IO;
using System.IO.Compression;
using SmartTool;
using Xunit;

namespace VioletToolBox.Tests;

public sealed class DowngradeToolSafetyTests : IDisposable
{
    private readonly string _root;

    public DowngradeToolSafetyTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "vtb-downgrade-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    [Fact]
    public void ValidateApkFileAcceptsZipWithManifest()
    {
        var apk = Path.Combine(_root, "assistant.apk");
        using (var stream = File.Create(apk))
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("AndroidManifest.xml");
            using var streamEntry = entry.Open();
            var payload = new byte[64 * 1024];
            new Random(7).NextBytes(payload);
            streamEntry.Write(payload, 0, payload.Length);
        }

        Assert.Null(DowngradeTool.ValidateApkFile(apk));
    }

    [Fact]
    public void ValidateApkFileRejectsNonApkAndBrokenZip()
    {
        var wrongExt = Path.Combine(_root, "assistant.bin");
        File.WriteAllBytes(wrongExt, new byte[2048]);
        Assert.NotNull(DowngradeTool.ValidateApkFile(wrongExt));

        var broken = Path.Combine(_root, "broken.apk");
        File.WriteAllBytes(broken, new byte[2048]);
        Assert.NotNull(DowngradeTool.ValidateApkFile(broken));

        var missing = Path.Combine(_root, "missing.apk");
        Assert.NotNull(DowngradeTool.ValidateApkFile(missing));
    }

    [Fact]
    public void IsAllowedDownloadUrlRejectsUnsafeSchemesAndCredentials()
    {
        Assert.True(DowngradeTool.IsAllowedDownloadUrl("https://ota.example.com/pkg.ozip", out _));
        Assert.False(DowngradeTool.IsAllowedDownloadUrl("file:///etc/passwd", out _));
        Assert.False(DowngradeTool.IsAllowedDownloadUrl("ftp://ota.example.com/pkg.ozip", out _));
        Assert.False(DowngradeTool.IsAllowedDownloadUrl("https://user:pass@ota.example.com/pkg.ozip", out _));
        Assert.False(DowngradeTool.IsAllowedDownloadUrl("not a url", out _));
    }
}
