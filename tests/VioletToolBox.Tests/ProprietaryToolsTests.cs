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
    public void EdlMissingMessageNamesTheFileAndTargetFolder()
    {
        var message = ProprietaryTools.EdlMissingMessage(_dir, SaharaOnly);

        Assert.Contains("QSaharaServer.exe", message);
        Assert.Contains(_dir, message);
        Assert.Contains("不随附", message);
    }

    [Fact]
    public void DownloaderMissingMessageNamesTheFileAndProbedCandidates()
    {
        var candidates = new[] { Path.Combine(_dir, "exe", "Neko.exe") };

        var message = ProprietaryTools.DownloaderMissingMessage("Neko.exe", candidates);

        Assert.Contains("Neko.exe", message);
        Assert.Contains(candidates[0], message);
        Assert.Contains("不随附", message);
    }
}
