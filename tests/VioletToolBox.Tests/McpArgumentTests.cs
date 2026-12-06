using System.Linq;
using System.Text.Json;
using WpfApp1.MCP;
using Xunit;

namespace VioletToolBox.Tests;

public sealed class McpArgumentTests
{
    private const string ClosedSchema =
        @"{""type"":""object"",""properties"":{""cmd"":{""type"":""string""},""mode"":{""type"":""string""}},""additionalProperties"":false}";

    private static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static Dictionary<string, JsonElement> Properties(JsonElement element) =>
        element.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone());

    // ── Argument filter: C-R2-16 ──────────────────────────────────────────

    [Fact]
    public void CaseInsensitiveMatch_KeptUnderCanonicalKeyName()
    {
        var result = McpArgumentFilter.Filter(Parse(@"{""MODE"":""system""}"), ClosedSchema);

        var kept = Properties(result.Arguments);
        Assert.Single(kept);
        Assert.True(kept.ContainsKey("mode"));
        Assert.Equal("system", kept["mode"].GetString());
        Assert.DoesNotContain("MODE", kept.Keys);
        Assert.Empty(result.DroppedKeys);
    }

    [Fact]
    public void DuplicateCaseVariant_ReportedInDroppedKeys()
    {
        var result = McpArgumentFilter.Filter(Parse(@"{""mode"":""system"",""MODE"":""other""}"), ClosedSchema);

        var kept = Properties(result.Arguments);
        Assert.Single(kept);
        Assert.Equal("system", kept["mode"].GetString());
        Assert.Equal(new[] { "MODE<duplicate:mode>" }, result.DroppedKeys);
    }

    [Fact]
    public void UnknownKeys_DroppedAndListed()
    {
        var result = McpArgumentFilter.Filter(
            Parse(@"{""cmd"":""adb"",""bogus"":1,""other"":""x""}"), ClosedSchema);

        var kept = Properties(result.Arguments);
        Assert.Single(kept);
        Assert.True(kept.ContainsKey("cmd"));
        Assert.Equal(new[] { "bogus", "other" }, result.DroppedKeys);
    }

    [Fact]
    public void DeclaredKey_OriginalCasePreserved()
    {
        var result = McpArgumentFilter.Filter(Parse(@"{""cmd"":""adb""}"), ClosedSchema);

        var kept = Properties(result.Arguments);
        Assert.True(kept.ContainsKey("cmd"));
        Assert.Equal("adb", kept["cmd"].GetString());
        Assert.Empty(result.DroppedKeys);
    }

    [Fact]
    public void EmptyObject_KeptAndNoDroppedKeys()
    {
        var result = McpArgumentFilter.Filter(Parse("{}"), ClosedSchema);

        Assert.Equal(JsonValueKind.Object, result.Arguments.ValueKind);
        Assert.Empty(Properties(result.Arguments));
        Assert.Empty(result.DroppedKeys);
    }

    [Fact]
    public void NonObjectArgs_Rejected()
    {
        Assert.Throws<InvalidOperationException>(
            () => McpArgumentFilter.Filter(Parse("[1,2,3]"), ClosedSchema));
    }

    [Fact]
    public void OpenSchema_AdditionalPropertiesTrue_Rejected()
    {
        const string openSchema =
            @"{""type"":""object"",""properties"":{""cmd"":{""type"":""string""}},""additionalProperties"":true}";

        Assert.Throws<InvalidOperationException>(
            () => McpArgumentFilter.Filter(Parse(@"{""cmd"":""adb"",""extra"":""x""}"), openSchema));
    }

    [Fact]
    public void InvalidSchema_Rejected()
    {
        Assert.Throws<InvalidOperationException>(
            () => McpArgumentFilter.Filter(Parse(@"{""cmd"":""adb""}"), "{not-json"));
    }

    [Fact]
    public void WrongPropertyType_Rejected()
    {
        Assert.Throws<InvalidOperationException>(
            () => McpArgumentFilter.Filter(Parse(@"{""cmd"":123}"), ClosedSchema));
    }

    [Fact]
    public void EnumOutOfRange_Rejected()
    {
        const string enumSchema =
            @"{""properties"":{""mode"":{""type"":""string"",""enum"":[""a"",""b""]}}}";

        Assert.Throws<InvalidOperationException>(
            () => McpArgumentFilter.Filter(Parse(@"{""mode"":""c""}"), enumSchema));
    }

    [Fact]
    public void ValidArguments_PassFilter()
    {
        var result = McpArgumentFilter.Filter(Parse(@"{""cmd"":""adb"",""mode"":""system""}"), ClosedSchema);

        var kept = Properties(result.Arguments);
        Assert.Equal(2, kept.Count);
        Assert.Equal("adb", kept["cmd"].GetString());
        Assert.Equal("system", kept["mode"].GetString());
        Assert.Empty(result.DroppedKeys);
    }

    // ── Tool catalog: C-R2-12 backend contract ───────────────────────────

    [Fact]
    public void CatalogCountMatchesRegistry()
    {
        var catalog = ToolCatalogView.Build();
        Assert.Equal(ToolRegistry.Tools.Count, catalog.Count);
    }

    [Fact]
    public void CatalogNamesMatchRegistry()
    {
        var catalogNames = ToolCatalogView.Build().Select(e => e.Name).ToArray();
        var registryNames = ToolRegistry.Tools.Select(t => t.Name).ToArray();
        Assert.Equal(registryNames, catalogNames);
    }

    [Fact]
    public void CatalogDestructiveSetMatchesRegistry()
    {
        var catalogDestructive = ToolCatalogView.Build()
            .Where(e => e.Destructive)
            .Select(e => e.Name)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToArray();
        var registryDestructive = ToolRegistry.Tools
            .Where(t => t.Destructive)
            .Select(t => t.Name)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(registryDestructive, catalogDestructive);
    }

    [Fact]
    public void CatalogEntryDestructiveFlagMatchesRegistryPerTool()
    {
        var byName = ToolCatalogView.Build().ToDictionary(e => e.Name, e => e.Destructive);
        foreach (var tool in ToolRegistry.Tools)
        {
            Assert.True(byName.ContainsKey(tool.Name));
            Assert.Equal(tool.Destructive, byName[tool.Name]);
        }
    }

    [Fact]
    public void ConfirmHint_ReadsConstFirst()
    {
        const string schema =
            @"{""properties"":{""confirm"":{""const"":""FLASH-BOOT"",""default"":""RESET""}}}";
        Assert.Equal("FLASH-BOOT", ToolCatalogView.ConfirmHint(schema));
    }

    [Fact]
    public void ConfirmHint_ReadsDefaultWhenNoConst()
    {
        const string schema =
            @"{""properties"":{""confirm"":{""default"":""RESET""}}}";
        Assert.Equal("RESET", ToolCatalogView.ConfirmHint(schema));
    }

    [Fact]
    public void ConfirmHint_FallsBackToDescription()
    {
        const string schema =
            @"{""properties"":{""confirm"":{""description"":""动态确认词：FORMAT-LUN<编号>""}}}";
        Assert.Equal("动态确认词：FORMAT-LUN<编号>", ToolCatalogView.ConfirmHint(schema));
    }

    [Fact]
    public void ConfirmHint_NullWhenConfirmAbsent()
    {
        const string schema = @"{""properties"":{""cmd"":{""type"":""string""}}}";
        Assert.Null(ToolCatalogView.ConfirmHint(schema));
    }

    [Fact]
    public void ConfirmHint_NullForInvalidSchema()
    {
        Assert.Null(ToolCatalogView.ConfirmHint("{not-json"));
    }
}
