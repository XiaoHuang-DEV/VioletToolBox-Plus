using System.Text.Json;
using WpfApp1.Rom;
using Xunit;

namespace VioletToolBox.Tests;

/// <summary>
/// Pure coverage for the Lenovo MTM preset map (ROM-17), archive password
/// constant (ROM-18) and comma-list MTM matching with fallback (ROM-19).
/// </summary>
public sealed class LenovoPackageMatcherTests
{
    [Theory]
    [InlineData("Y700二代", "ZACW0006CN")]
    [InlineData("y700三代", "ZAEF0029CN")]
    [InlineData("Y700四代", "ZAG40005CN")]
    [InlineData("Y700五代", "ZAH20097CN")]
    [InlineData("自定义MTM", "自定义MTM")]
    [InlineData("", "")]
    public void ResolvePresetMtm_MapsKnownModels_AndPassesThroughUnknown(string input, string expected)
    {
        Assert.Equal(expected, LenovoPackageMatcher.ResolvePresetMtm(input));
    }

    [Fact]
    public void PackagePassword_MatchesUpstreamConstant()
    {
        Assert.Equal("FC(fv:SknR", LenovoPackageMatcher.PackagePassword);
    }

    [Fact]
    public void PickByMtm_MatchesCommaList_CaseInsensitive()
    {
        var json = """
        [
          { "product_name": "Tablet A", "download_url": "https://a/pkg.zip", "mtm": "ZACW0006CN, ZAEF0029CN" },
          { "product_name": "Tablet B", "download_url": "https://b/pkg.zip", "mtm": "ZAG40005CN" }
        ]
        """;
        using var doc = JsonDocument.Parse(json);

        var picked = LenovoPackageMatcher.PickByMtm(doc.RootElement, "zaef0029cn");

        Assert.NotNull(picked);
        Assert.Equal("Tablet A", picked!.ProductName);
        Assert.Equal("ZAEF0029CN", picked.Mtm);
    }

    [Fact]
    public void PickByMtm_FallsBackToFirst_WhenNoMatch()
    {
        var json = """
        [
          { "product_name": "First", "download_url": "https://a/pkg.zip", "mtm": "ZAG40005CN" },
          { "product_name": "Second", "download_url": "https://b/pkg.zip", "mtm": "ZAH20097CN" }
        ]
        """;
        using var doc = JsonDocument.Parse(json);

        var picked = LenovoPackageMatcher.PickByMtm(doc.RootElement, "UNKNOWN1234");

        Assert.NotNull(picked);
        Assert.Equal("First", picked!.ProductName);
    }

    [Fact]
    public void PickByMtm_ReturnsNull_ForNonArrayOrInvalidJsonShape()
    {
        using var doc = JsonDocument.Parse("""{ "data": "not-an-array" }""");
        Assert.Null(LenovoPackageMatcher.PickByMtm(doc.RootElement, "ZACW0006CN"));

        using var empty = JsonDocument.Parse("[]");
        Assert.Null(LenovoPackageMatcher.PickByMtm(empty.RootElement, "ZACW0006CN"));
    }
}
