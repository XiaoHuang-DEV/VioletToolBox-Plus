using WpfApp1.Rom;
using Xunit;

namespace VioletToolBox.Tests;

/// <summary>
/// Three-tier resource-list parser coverage (ROM-28): strict JSON, loose regex
/// JSON, key-value text, plus the Gitee blob/raw dual-source candidate builder.
/// </summary>
public sealed class DriverListParserTests
{
    [Fact]
    public void Parse_StrictJsonArray_ExtractsNameAndUrl()
    {
        var json = """
        {
          "files": [
            { "name": "驱动 A", "url": "https://example.com/a.zip" },
            { "title": "驱动 B", "downloadUrl": "https://example.com/b.zip" }
          ]
        }
        """;

        var items = DriverListParser.Parse(json);

        Assert.Equal(2, items.Count);
        Assert.Equal("驱动 A", items[0].Name);
        Assert.Equal("https://example.com/a.zip", items[0].Url);
        Assert.Equal("驱动 B", items[1].Name);
    }

    [Fact]
    public void Parse_LooseJson_FallsBackWhenStrictParseFails()
    {
        // Trailing comma breaks strict JsonDocument.Parse but the regex still extracts it.
        var text = """[{ "name": "驱动 A", "url": "https://example.com/a.zip", }]""";

        var items = DriverListParser.Parse(text);

        Assert.Single(items);
        Assert.Equal("驱动 A", items[0].Name);
        Assert.Equal("https://example.com/a.zip", items[0].Url);
    }

    [Fact]
    public void Parse_KeyValueText_FallsBackLast()
    {
        var text = """
        name: 驱动 A
        url: https://example.com/a.zip
        name: 驱动 B
        https://example.com/b.zip
        """;

        var items = DriverListParser.Parse(text);

        Assert.Equal(2, items.Count);
        Assert.Equal("驱动 B", items[1].Name);
        Assert.Equal("https://example.com/b.zip", items[1].Url);
    }

    [Theory]
    [InlineData("", 0)]
    [InlineData("<html><body>人机验证</body></html>", 0)]
    [InlineData("no entries here", 0)]
    public void Parse_InvalidOrHtmlInput_ReturnsEmpty(string text, int expectedCount)
    {
        Assert.Equal(expectedCount, DriverListParser.Parse(text).Count);
    }

    [Fact]
    public void BuildSourceCandidates_ConvertsBlobToRaw_AndKeepsOriginal()
    {
        var candidates = DriverListParser.BuildSourceCandidates(
            "https://gitee.com/smartpaocai/smart-tool/blob/master/download/qudong.json");

        Assert.Equal(2, candidates.Count);
        Assert.Equal("https://gitee.com/smartpaocai/smart-tool/raw/master/download/qudong.json", candidates[0]);
        Assert.Contains("blob", candidates[1]);
    }

    [Fact]
    public void BuildSourceCandidates_DeduplicatesAlreadyRawUrl()
    {
        var raw = "https://gitee.com/smartpaocai/smart-tool/raw/master/download/rootmanager.json";
        var candidates = DriverListParser.BuildSourceCandidates(raw);

        Assert.Single(candidates);
        Assert.Equal(raw, candidates[0]);
    }

    [Fact]
    public void BuildSourceCandidates_EmptyInput_ReturnsEmpty()
    {
        Assert.Empty(DriverListParser.BuildSourceCandidates("   "));
    }
}
