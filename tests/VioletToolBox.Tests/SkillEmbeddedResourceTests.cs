using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace VioletToolBox.Tests;

/// <summary>
/// Guards the regression where the bundled Agent Skill sources were dropped from the
/// embedded-resource list when the bridge moved into the Core library. The Core assembly
/// must embed the four Markdown files under the resource names consumed by
/// <c>WebUIBridge.SkillExport</c>; otherwise the export route fails on every host.
/// </summary>
public sealed class SkillEmbeddedResourceTests
{
    private static readonly (string SourceFile, string LogicalName)[] ExpectedResources =
    {
        ("skills/violet-toolbox-flash/SKILL.md", "VioletToolBox.Skill.SKILL.md"),
        ("skills/violet-toolbox-flash/references/tools.md", "VioletToolBox.Skill.references_tools.md"),
        ("skills/violet-toolbox-flash/references/workflows.md", "VioletToolBox.Skill.references_workflows.md"),
        ("skills/violet-toolbox-flash/references/confirm-words.md", "VioletToolBox.Skill.references_confirm-words.md"),
    };

    [Fact]
    public void CoreProjectEmbedsEveryBundledSkillFile()
    {
        string repoRoot = RepoRoot();
        string csprojPath = Path.Combine(repoRoot, "src", "VioletToolBox.Core", "VioletToolBox.Core.csproj");
        var doc = XDocument.Load(csprojPath);
        var ns = doc.Root!.Name.Namespace;

        var embedded = doc.Descendants(ns + "EmbeddedResource")
            .Select(e => new
            {
                Include = e.Attribute("Include")?.Value,
                LogicalName = e.Attribute("LogicalName")?.Value,
            })
            .ToList();

        foreach (var (sourceFile, logicalName) in ExpectedResources)
        {
            Assert.True(File.Exists(Path.Combine(repoRoot, sourceFile)), $"missing skill source: {sourceFile}");
            Assert.Contains(embedded, e =>
                e.LogicalName == logicalName &&
                e.Include!.Replace('/', '\\').EndsWith(sourceFile.Replace('/', '\\'), StringComparison.Ordinal));
        }
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "VioletToolBox.sln")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new DirectoryNotFoundException("repository root not found");
    }
}
