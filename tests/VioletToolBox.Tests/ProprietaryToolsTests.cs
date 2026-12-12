using System;
using System.IO;
using VioletToolBox.Core;
using Xunit;

namespace VioletToolBox.Tests;

/// <summary>
/// Guards the self-supplied tool probes: the installers and the EDL pipeline rely on
/// the reported names matching the files the user actually has to provide.
/// </summary>
public sealed class ProprietaryToolsTests : IDisposable
{
    private static readonly string[] SaharaOnly = { "QSaharaServer.exe" };

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vtb-tools-" + Guid.NewGuid().ToString("N"));

    public ProprietaryToolsTests()
    {
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { }
    }

    [Fact]
    public void MissingReportsOnlyTheAbsentFiles()
    {
        File.WriteAllText(Path.Combine(_dir, "fh_loader.exe"), "");

        var missing = ProprietaryTools.Missing(_dir, ProprietaryTools.Edl);

        Assert.Equal(SaharaOnly, missing);
    }

    [Fact]
    public void MissingIsEmptyWhenEveryFileIsPresent()
    {
        foreach (var name in ProprietaryTools.Edl)
        {
            File.WriteAllText(Path.Combine(_dir, name), "");
        }

        Assert.Empty(ProprietaryTools.Missing(_dir, ProprietaryTools.Edl));
    }

    [Fact]
    public void EdlMissingMessageStaysFreeOfFileNamesAndFolders()
    {
        var message = ProprietaryTools.EdlMissingMessage();

        Assert.Contains("缺少刷写组件", message);
        Assert.DoesNotContain(".exe", message);
        Assert.DoesNotContain(_dir, message);
    }

    [Fact]
    public void DownloaderMissingMessageStaysFreeOfFileNamesAndFolders()
    {
        var message = ProprietaryTools.DownloaderMissingMessage();

        Assert.Contains("缺少下载组件", message);
        Assert.DoesNotContain(".exe", message);
        Assert.DoesNotContain(_dir, message);
    }
}
