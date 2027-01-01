using System;
using System.IO;
using System.Linq;
using WpfApp1.Ouga;
using Xunit;

using VioletToolBox.Bridge;
namespace VioletToolBox.Tests;

/// <summary>
/// Contract for destructive Ouga confirm words. The three entries are not MCP-registered
/// (write-only), so the gate is pinned here: constant values fixed, and every bridge
/// handler must pass its matching constant to RequireConfirm; a typo or a missing gate
/// fails the build of the test project.
/// </summary>
public sealed class OugaConfirmWordContractTests
{
    [Fact]
    public void ConfirmWordsAreFixedAsSpecified()
    {
        Assert.Equal("OUGA-FLASH", OugaConfirmWords.Flash);
        Assert.Equal("OUGA-FBD-FIX", OugaConfirmWords.FixFastbootD);
        Assert.Equal("OUGA-BRICK", OugaConfirmWords.AutoBrick);
    }

    [Theory]
    [InlineData("WebUIBridge.OugaTools.cs", "OugaConfirmWords.FixFastbootD")]
    [InlineData("WebUIBridge.OugaTools.cs", "OugaConfirmWords.AutoBrick")]
    [InlineData("WebUIBridge.Workflows.cs", "OugaConfirmWords.Flash")]
    public void BridgeSourcePassesConfirmConstantToRequireConfirm(string file, string constant)
    {
        string root = FindRepoRoot();
        string path = Directory.EnumerateFiles(root, file, SearchOption.AllDirectories)
            .FirstOrDefault(p => p.Contains("Bridge"))
            ?? throw new FileNotFoundException($"bridge source {file} not found");
        string source = File.ReadAllText(path);
        Assert.Contains($"RequireConfirm(args, {constant})", source);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "VioletToolBox.sln")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new DirectoryNotFoundException("repository root not found");
    }
}
