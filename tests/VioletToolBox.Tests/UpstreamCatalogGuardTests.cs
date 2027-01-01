using System.Text.Json;
using VioletToolBox.Bridge;
using Xunit;

namespace VioletToolBox.Tests;

/// <summary>
/// Upstream empty/non-JSON payloads surface a Chinese structured error instead of the
/// .NET JSON parser exception text.
/// </summary>
public sealed class UpstreamCatalogGuardTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("<html><body>500 Internal Server Error</body></html>")]
    [InlineData("The input does not contain any JSON tokens.")]
    public void ParseInvalidPayloadThrowsChineseError(string? body)
    {
        var ex = Assert.Throws<InvalidOperationException>(() => UpstreamCatalogGuard.Parse(body));
        Assert.Contains("上游接口返回的数据无法解析", ex.Message);
        Assert.DoesNotContain("JSON tokens", ex.Message);
    }

    [Fact]
    public void ParseValidJsonReturnsDocument()
    {
        using var doc = UpstreamCatalogGuard.Parse("{\"items\":[\"one\"]}");
        Assert.True(doc.RootElement.TryGetProperty("items", out var arr));
        Assert.Equal(JsonValueKind.Array, arr.ValueKind);
    }

    [Fact]
    public void StatusFailureMessageKeepsCodeAndOmitsBody()
    {
        var message = UpstreamCatalogGuard.StatusFailureMessage(500);
        Assert.Contains("HTTP 500", message);
        Assert.Contains("上游接口返回错误", message);
        Assert.DoesNotContain("<html", message);
    }
}
