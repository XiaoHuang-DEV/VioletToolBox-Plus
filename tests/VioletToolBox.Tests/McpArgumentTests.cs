using System.Linq;
using System.Text.Json;
using WpfApp1.MCP;
using Xunit;

namespace VioletToolBox.Tests;

public sealed class McpArgumentTests
{
    private const string ClosedSchema =
        @"{""type"":""object"",""properties"":{""cmd"":{""type"":""string""},""mode"":{""type"":""string""}},""additionalProperties"":false}";

    private static JsonElement Parse(string json) => JsonElement.Parse(json);

    private static Dictionary<string, JsonElement> Properties(JsonElement element) =>
        element.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone());

    [Fact]
    public void RegisteredToolSchemasDeclareEveryRequiredProperty()
    {
        foreach (var tool in ToolRegistry.Tools)
        {
            using var doc = JsonDocument.Parse(tool.InputSchema);
            var root = doc.RootElement;
            if (!root.TryGetProperty("required", out var required) ||
                required.ValueKind != JsonValueKind.Array)
                continue;
            var declared = root.TryGetProperty("properties", out var properties) &&
                           properties.ValueKind == JsonValueKind.Object
                ? properties.EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase)
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var name in required.EnumerateArray())
            {
                Assert.Equal(JsonValueKind.String, name.ValueKind);
                Assert.Contains(name.GetString()!, declared);
            }
        }
    }

    [Fact]
    public void RegisteredToolSchemasRejectEmptyArgumentsWhenRequired()
    {
        foreach (var tool in ToolRegistry.Tools)
        {
            using var doc = JsonDocument.Parse(tool.InputSchema);
            var root = doc.RootElement;
            if (!root.TryGetProperty("required", out var required) ||
                required.ValueKind != JsonValueKind.Array ||
                !required.EnumerateArray().Any())
                continue;

            Assert.Throws<InvalidOperationException>(
                () => McpArgumentFilter.Filter(Parse("{}"), tool.InputSchema));
        }
    }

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
    public void MissingTopLevelRequired_Rejected()
    {
        const string requiredSchema =
            @"{""type"":""object"",""properties"":{""cmd"":{""type"":""string""},""mode"":{""type"":""string""}},""required"":[""cmd""],""additionalProperties"":false}";

        Assert.Throws<InvalidOperationException>(
            () => McpArgumentFilter.Filter(Parse(@"{""mode"":""system""}"), requiredSchema));
    }

    [Fact]
    public void CaseVariantTopLevelRequired_Accepted()
    {
        const string requiredSchema =
            @"{""type"":""object"",""properties"":{""cmd"":{""type"":""string""}},""required"":[""cmd""],""additionalProperties"":false}";

        var result = McpArgumentFilter.Filter(Parse(@"{""CMD"":""adb""}"), requiredSchema);
        Assert.Equal("adb", Properties(result.Arguments)["cmd"].GetString());
    }

    [Fact]
    public void CaseVariantNestedRequired_Accepted()
    {
        const string nestedSchema =
            @"{""type"":""object"",""properties"":{""options"":{""type"":""object"",""properties"":{""force"":{""type"":""boolean""}},""required"":[""force""]}},""additionalProperties"":false}";

        var result = McpArgumentFilter.Filter(Parse(@"{""options"":{""FORCE"":true}}"), nestedSchema);
        Assert.True(Properties(result.Arguments)["options"].GetProperty("FORCE").GetBoolean());
    }

    [Fact]
    public void NumericRangeOutOfBounds_Rejected()
    {
        const string rangeSchema =
            @"{""type"":""object"",""properties"":{""count"":{""type"":""integer"",""minimum"":1,""maximum"":10}},""additionalProperties"":false}";

        Assert.Throws<InvalidOperationException>(
            () => McpArgumentFilter.Filter(Parse(@"{""count"":0}"), rangeSchema));
        Assert.Throws<InvalidOperationException>(
            () => McpArgumentFilter.Filter(Parse(@"{""count"":11}"), rangeSchema));
    }

    [Fact]
    public void ArrayItemCountOutOfBounds_Rejected()
    {
        const string itemsSchema =
            @"{""type"":""object"",""properties"":{""names"":{""type"":""array"",""minItems"":1,""maxItems"":2,""items"":{""type"":""string""}}},""additionalProperties"":false}";

        Assert.Throws<InvalidOperationException>(
            () => McpArgumentFilter.Filter(Parse(@"{""names"":[]}"), itemsSchema));
        Assert.Throws<InvalidOperationException>(
            () => McpArgumentFilter.Filter(Parse(@"{""names"":[""a"",""b"",""c""]}"), itemsSchema));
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

    [Fact]
    public void AnyOf_MissingEveryBranch_Rejected()
    {
        const string anyOfSchema =
            @"{""type"":""object"",""properties"":{""file"":{""type"":""string""},""paths"":{""type"":""array"",""items"":{""type"":""string""}}},""anyOf"":[{""required"":[""file""]},{""required"":[""paths""]}],""additionalProperties"":false}";

        Assert.Throws<InvalidOperationException>(
            () => McpArgumentFilter.Filter(Parse("{}"), anyOfSchema));
    }

    [Fact]
    public void AnyOf_OneBranchPresent_Accepted()
    {
        const string anyOfSchema =
            @"{""type"":""object"",""properties"":{""file"":{""type"":""string""},""paths"":{""type"":""array"",""items"":{""type"":""string""}}},""anyOf"":[{""required"":[""file""]},{""required"":[""paths""]}],""additionalProperties"":false}";

        var result = McpArgumentFilter.Filter(Parse(@"{""file"":""rawprogram0.xml""}"), anyOfSchema);

        Assert.Equal("rawprogram0.xml", Properties(result.Arguments)["file"].GetString());
    }

    [Fact]
    public void EdlParseXmlSchema_RejectsEmptyArguments()
    {
        var tool = ToolRegistry.Tools.Single(t => t.Name == "edl_parse_xml");

        Assert.Throws<InvalidOperationException>(
            () => McpArgumentFilter.Filter(Parse("{}"), tool.InputSchema));
    }

    [Fact]
    public void EdlParseXmlSchema_AcceptsLegacyPathAlias()
    {
        var tool = ToolRegistry.Tools.Single(t => t.Name == "edl_parse_xml");

        var result = McpArgumentFilter.Filter(
            Parse(@"{""path"":""rawprogram0.xml""}"), tool.InputSchema);

        Assert.Equal("rawprogram0.xml", Properties(result.Arguments)["path"].GetString());
    }

    [Fact]
    public void RepeatedFilterCalls_KeepIdenticalOutputUsingCachedSchema()
    {
        var first = McpArgumentFilter.Filter(Parse(@"{""CMD"":""adb"",""bogus"":1}"), ClosedSchema);
        var second = McpArgumentFilter.Filter(Parse(@"{""cmd"":""adb"",""bogus"":1}"), ClosedSchema);

        Assert.Equal("adb", Properties(first.Arguments)["cmd"].GetString());
        Assert.Equal("adb", Properties(second.Arguments)["cmd"].GetString());
        Assert.Equal(new[] { "bogus" }, first.DroppedKeys);
        Assert.Equal(first.DroppedKeys, second.DroppedKeys);
    }

    [Fact]
    public void InvalidSchema_RejectedOnEveryCall()
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            Assert.Throws<InvalidOperationException>(
                () => McpArgumentFilter.Filter(Parse(@"{""cmd"":""adb""}"), "{not-json"));
        }
    }

    [Fact]
    public void NestedPropertyWrongType_Rejected()
    {
        const string nestedSchema =
            @"{""type"":""object"",""properties"":{""options"":{""type"":""object"",""properties"":{""force"":{""type"":""boolean""}},""required"":[""force""]}},""additionalProperties"":false}";

        var ex = Assert.Throws<InvalidOperationException>(
            () => McpArgumentFilter.Filter(Parse(@"{""options"":{""force"":""yes""}}"), nestedSchema));
        Assert.Contains("options.force", ex.Message);
    }

    [Fact]
    public void NestedPropertyEnumOutOfRange_Rejected()
    {
        const string nestedSchema =
            @"{""type"":""object"",""properties"":{""item"":{""type"":""object"",""properties"":{""mode"":{""type"":""string"",""enum"":[""a"",""b""]}}}}}";

        Assert.Throws<InvalidOperationException>(
            () => McpArgumentFilter.Filter(Parse(@"{""item"":{""mode"":""c""}}"), nestedSchema));
        var ok = McpArgumentFilter.Filter(Parse(@"{""item"":{""MODE"":""a""}}"), nestedSchema);
        Assert.Equal("a", Properties(ok.Arguments)["item"].GetProperty("MODE").GetString());
    }

    [Fact]
    public void ArrayItemNestedPropertyWrongType_Rejected()
    {
        const string itemsSchema =
            @"{""type"":""object"",""properties"":{""parts"":{""type"":""array"",""items"":{""type"":""object"",""properties"":{""name"":{""type"":""string""},""size"":{""type"":[""integer"",""string""]}},""required"":[""name"",""size""]}}},""additionalProperties"":false}";

        var ex = Assert.Throws<InvalidOperationException>(
            () => McpArgumentFilter.Filter(Parse(@"{""parts"":[{""name"":""boot"",""size"":true}]}"), itemsSchema));
        Assert.Contains("parts[0].size", ex.Message);

        var ok = McpArgumentFilter.Filter(Parse(@"{""parts"":[{""name"":""boot"",""size"":""4096""}]}"), itemsSchema);
        Assert.Equal("4096", Properties(ok.Arguments)["parts"][0].GetProperty("size").GetString());
    }

    [Fact]
    public void NestedUnknownKeys_AreDroppedRecursivelyAndReported()
    {
        const string nestedSchema =
            @"{""type"":""object"",""properties"":{""item"":{""type"":""object"",""properties"":{""name"":{""type"":""string""},""meta"":{""type"":""object"",""properties"":{""flag"":{""type"":""boolean""}}}}}},""additionalProperties"":false}";

        var result = McpArgumentFilter.Filter(
            Parse(@"{""item"":{""NAME"":""boot"",""junk"":1,""meta"":{""flag"":true,""extra"":""x""}}}"),
            nestedSchema);
        var item = Properties(result.Arguments)["item"];
        Assert.Equal("boot", item.GetProperty("NAME").GetString());
        Assert.False(item.TryGetProperty("junk", out _));
        Assert.True(item.GetProperty("meta").GetProperty("flag").GetBoolean());
        Assert.False(item.GetProperty("meta").TryGetProperty("extra", out _));
        Assert.Contains("item.junk", result.DroppedKeys);
        Assert.Contains("item.meta.extra", result.DroppedKeys);
    }

    [Fact]
    public void ArrayItemUnknownKeys_AreDroppedAndReported()
    {
        const string itemsSchema =
            @"{""type"":""object"",""properties"":{""parts"":{""type"":""array"",""items"":{""type"":""object"",""properties"":{""name"":{""type"":""string""}}}}}}";

        var result = McpArgumentFilter.Filter(
            Parse(@"{""parts"":[{""name"":""boot"",""size"":4096}]}"), itemsSchema);
        var part = Properties(result.Arguments)["parts"][0];
        Assert.Equal("boot", part.GetProperty("name").GetString());
        Assert.False(part.TryGetProperty("size", out _));
        Assert.Contains("parts[0].size", result.DroppedKeys);
    }

    [Fact]
    public void EdlFlashPartitionsSchema_ValidatesNestedPartitionFields()
    {
        var tool = ToolRegistry.Tools.Single(t => t.Name == "edl_flash_partitions");
        const string validArgs =
            @"{""partitions"":[{""name"":""boot"",""lun"":0,""start"":2048,""end"":4095,""size"":1048576,""file"":""boot.img""}],""confirm"":""FLASH-BOOT""}";
        const string badTypeArgs =
            @"{""partitions"":[{""name"":""boot"",""lun"":true,""start"":2048,""end"":4095,""size"":1048576,""file"":""boot.img""}],""confirm"":""FLASH-BOOT""}";
        const string missingFieldArgs =
            @"{""partitions"":[{""name"":""boot"",""lun"":0,""start"":2048,""end"":4095,""size"":1048576}],""confirm"":""FLASH-BOOT""}";

        var filtered = McpArgumentFilter.Filter(Parse(validArgs), tool.InputSchema);
        Assert.Equal("FLASH-BOOT", Properties(filtered.Arguments)["confirm"].GetString());

        Assert.Throws<InvalidOperationException>(
            () => McpArgumentFilter.Filter(Parse(badTypeArgs), tool.InputSchema));
        Assert.Throws<InvalidOperationException>(
            () => McpArgumentFilter.Filter(Parse(missingFieldArgs), tool.InputSchema));
    }

    // ── Tool catalog: C-R2-12 backend contract ───────────────────────────

    [Fact]
    public void CatalogCountMatchesRegisteredTools()
    {
        var catalog = ToolCatalogView.Build();
        Assert.Equal(ToolRegistry.Tools.Count + McpMetaTools.All.Count, catalog.Count);
        Assert.Equal(146, catalog.Count);
    }

    [Fact]
    public void CatalogNamesMatchRegisteredTools()
    {
        var catalogNames = ToolCatalogView.Build().Select(e => e.Name).ToArray();
        var expectedNames = ToolRegistry.Tools.Select(t => t.Name)
            .Concat(McpMetaTools.All.Select(m => m.Name))
            .ToArray();
        Assert.Equal(expectedNames, catalogNames);
        Assert.Contains(McpMetaTools.EventsName, catalogNames);
    }

    [Fact]
    public void CatalogDestructiveSetMatchesRegisteredTools()
    {
        var catalogDestructive = ToolCatalogView.Build()
            .Where(e => e.Destructive)
            .Select(e => e.Name)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToArray();
        var registryDestructive = ToolRegistry.Tools
            .Where(t => t.Destructive)
            .Select(t => t.Name)
            .Concat(McpMetaTools.All.Where(m => m.Destructive).Select(m => m.Name))
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(registryDestructive, catalogDestructive);
    }

    [Fact]
    public void CatalogEntryDestructiveFlagMatchesRegisteredToolsPerTool()
    {
        var byName = ToolCatalogView.Build().ToDictionary(e => e.Name, e => e.Destructive);
        foreach (var tool in ToolRegistry.Tools)
        {
            Assert.True(byName.ContainsKey(tool.Name));
            Assert.Equal(tool.Destructive, byName[tool.Name]);
        }
        foreach (var meta in McpMetaTools.All)
        {
            Assert.True(byName.ContainsKey(meta.Name));
            Assert.Equal(meta.Destructive, byName[meta.Name]);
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
