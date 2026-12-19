using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using WpfApp1.MCP;
using Xunit;

namespace VioletToolBox.Tests;

public sealed class McpSchemaCacheTests
{
    private static readonly string[] StorageKinds = { "ufs", "emmc" };

    [Fact]
    public void ParseSchemaElementMatchesEveryRegisteredToolSchema()
    {
        foreach (var tool in ToolRegistry.Tools)
        {
            using var expected = JsonDocument.Parse(tool.InputSchema);
            var parsed = McpSchemaElement.Parse(tool.InputSchema);

            Assert.Equal(JsonValueKind.Object, parsed.ValueKind);
            Assert.Equal(expected.RootElement.GetRawText(), parsed.GetRawText());
            Assert.True(
                parsed.TryGetProperty("type", out var type) &&
                type.ValueKind == JsonValueKind.String &&
                type.GetString() == "object",
                $"Tool '{tool.Name}' schema does not declare type=object.");
            Assert.True(
                parsed.TryGetProperty("properties", out var properties) &&
                properties.ValueKind == JsonValueKind.Object,
                $"Tool '{tool.Name}' schema does not declare an object properties map.");
            Assert.True(
                parsed.TryGetProperty("additionalProperties", out var closed) &&
                closed.ValueKind == JsonValueKind.False,
                $"Tool '{tool.Name}' schema is not closed with additionalProperties=false.");
        }
    }

    [Fact]
    public void ParseSchemaElementPreservesStructuredValues()
    {
        const string schema =
            @"{""type"":""object"",""properties"":{""n"":{""type"":""number"",""default"":1.5},""flag"":{""type"":""boolean"",""default"":true},""kind"":{""type"":""string"",""enum"":[""ufs"",""emmc""]}}}";

        var parsed = McpSchemaElement.Parse(schema);
        var properties = parsed.GetProperty("properties");

        Assert.Equal(1.5, properties.GetProperty("n").GetProperty("default").GetDouble());
        Assert.True(properties.GetProperty("flag").GetProperty("default").GetBoolean());
        Assert.Equal(
            StorageKinds,
            properties.GetProperty("kind").GetProperty("enum").EnumerateArray().Select(v => v.GetString()).ToArray());
    }

    [Theory]
    [InlineData("")]
    [InlineData("{not-json")]
    public void ParseSchemaElementRejectsInvalidJson(string schema)
    {
        Assert.ThrowsAny<JsonException>(() => McpSchemaElement.Parse(schema));
    }

    [Fact]
    public void BuildReturnsTheSameCachedCatalogWithRegistryContent()
    {
        var first = ToolCatalogView.Build();
        var second = ToolCatalogView.Build();

        Assert.Same(first, second);
        var expected = ToolRegistry.Tools
            .Select(t => new ToolCatalogEntry(t.Name, t.Destructive, ToolCatalogView.ConfirmHint(t.InputSchema)))
            .Concat(McpMetaTools.All.Select(m =>
                new ToolCatalogEntry(m.Name, m.Destructive, ToolCatalogView.ConfirmHint(m.InputSchema))))
            .ToArray();
        Assert.Equal(expected, first);
    }

    [Fact]
    public async Task BuildConcurrentCallersShareTheSameCatalogInstance()
    {
        var results = await Task.WhenAll(
            Enumerable.Range(0, 16).Select(_ => Task.Run(() => ToolCatalogView.Build())));

        var first = results[0];
        Assert.All(results, result => Assert.Same(first, result));
    }
}