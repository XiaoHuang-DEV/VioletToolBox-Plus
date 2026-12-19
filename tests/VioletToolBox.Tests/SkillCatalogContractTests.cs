using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using WpfApp1.MCP;
using Xunit;

namespace VioletToolBox.Tests;

/// <summary>
/// Keeps the flash Agent Skill in sync with the MCP registry: every registered tool must
/// appear in the generated reference, every confirm-gated tool in the confirm table,
/// and the entry document must link to all companion references.
/// </summary>
public sealed class SkillCatalogContractTests
{
    [Fact]
    public void ToolsReferenceCoversEveryRegisteredTool()
    {
        string toolsDoc = File.ReadAllText(Path.Combine(SkillDirectory(), "references", "tools.md"));
        foreach (var tool in ToolRegistry.Tools)
        {
            Assert.Contains($"#### `{tool.Name}`", toolsDoc);
        }
        foreach (var meta in McpMetaTools.All)
        {
            Assert.Contains($"#### `{meta.Name}`", toolsDoc);
        }
        Assert.DoesNotContain("桥接", toolsDoc);
        Assert.DoesNotContain("BridgeMethod", toolsDoc);
    }

    [Fact]
    public void ConfirmReferenceCoversEveryToolWithConfirmArgument()
    {
        string doc = File.ReadAllText(Path.Combine(SkillDirectory(), "references", "confirm-words.md"));
        foreach (var tool in ToolRegistry.Tools)
        {
            using var schema = JsonDocument.Parse(tool.InputSchema);
            if (!schema.RootElement.TryGetProperty("properties", out var props))
                continue;
            if (props.TryGetProperty("confirm", out _))
                Assert.Contains($"`{tool.Name}`", doc);
        }
    }

    [Fact]
    public void SkillEntryLinksCompanionReferencesAndEventsMetaTool()
    {
        string root = SkillDirectory();
        string skill = File.ReadAllText(Path.Combine(root, "SKILL.md"));
        Assert.Contains("name: violet-toolbox-flash", skill);
        Assert.Contains("violet_get_events", skill);
        Assert.Contains($"共 {ToolRegistry.Tools.Count + McpMetaTools.All.Count} 个工具", skill);
        Assert.DoesNotContain("桥接", skill);
        foreach (string file in new[] { "tools.md", "workflows.md", "confirm-words.md" })
        {
            Assert.Contains($"references/{file}", skill);
            Assert.True(File.Exists(Path.Combine(root, "references", file)));
        }
    }

    private static string SkillDirectory()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "VioletToolBox.sln")))
            dir = dir.Parent;
        string repoRoot = dir?.FullName ?? throw new DirectoryNotFoundException("repository root not found");
        return Path.Combine(repoRoot, "skills", "violet-toolbox-flash");
    }
}