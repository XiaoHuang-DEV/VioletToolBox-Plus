using VioletToolBox.Core;
using Xunit;

namespace VioletToolBox.Tests;

public sealed class BroadcastNoticeFeedTests
{
    [Fact]
    public void ParsesArrayFeedWithHttpUrl()
    {
        const string json = """[{"text":"维护通知","url":"https://example.com/news"},{"text":"纯文本公告"}]""";
        var items = BroadcastNoticeFeed.Parse(json);

        Assert.Equal(2, items.Count);
        Assert.Equal("维护通知", items[0].Text);
        Assert.Equal("https://example.com/news", items[0].Url);
        Assert.Null(items[1].Url);
    }

    [Fact]
    public void ParsesItemsObjectForm()
    {
        const string json = """{"items":[{"text":"版本更新","url":"https://example.com/2"}]}""";
        var items = BroadcastNoticeFeed.Parse(json);
        Assert.Single(items);
        Assert.Equal("版本更新", items[0].Text);
    }

    [Theory]
    [InlineData("""[{"text":"","url":"https://example.com"}]""")]
    [InlineData("""[{"url":"https://example.com"}]""")]
    public void SkipsEntriesWithoutText(string json)
    {
        Assert.Empty(BroadcastNoticeFeed.Parse(json));
    }

    [Theory]
    [InlineData("""[{"text":"外链","url":"ftp://example.com"}]""")]
    [InlineData("""[{"text":"外链","url":"javascript:alert(1)"}]""")]
    public void KeepsTextButDropsNonHttpUrl(string json)
    {
        var items = BroadcastNoticeFeed.Parse(json);
        Assert.Single(items);
        Assert.Equal("外链", items[0].Text);
        Assert.Null(items[0].Url);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("{}")]
    public void InvalidFeedReturnsEmptyList(string json)
    {
        Assert.Empty(BroadcastNoticeFeed.Parse(json));
    }
}
