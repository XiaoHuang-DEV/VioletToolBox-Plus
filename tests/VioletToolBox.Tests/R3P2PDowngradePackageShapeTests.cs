using System.IO;
using Newtonsoft.Json.Linq;
using SmartTool;
using Xunit;

namespace VioletToolBox.Tests;

/// <summary>
/// R3-P2P shape-validation coverage for downgrade package fields. A missing,
/// blank, or non-string <c>otaVersion</c> must be rejected during shape
/// validation instead of being carried forward as an empty version into later
/// download and install steps.
/// </summary>
public sealed class R3P2PDowngradePackageShapeTests
{
    [Fact]
    public void RequireString_MissingToken_RejectsWithMissingFieldMessage()
    {
        var ex = Assert.Throws<InvalidDataException>(
            () => DowngradeTool.RequireString(null, "otaVersion[0]"));

        Assert.Contains("缺少字段", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RequireString_NullToken_RejectsWithMissingFieldMessage()
    {
        var ex = Assert.Throws<InvalidDataException>(
            () => DowngradeTool.RequireString(JValue.CreateNull(), "otaVersion[0]"));

        Assert.Contains("缺少字段", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t")]
    public void RequireString_BlankString_RejectsWithEmptyMessage(string blank)
    {
        var ex = Assert.Throws<InvalidDataException>(
            () => DowngradeTool.RequireString(new JValue(blank), "otaVersion[0]"));

        Assert.Contains("不能为空", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RequireString_NonStringValue_RejectsWithTypeMessage()
    {
        var ex = Assert.Throws<InvalidDataException>(
            () => DowngradeTool.RequireString(new JValue(12345), "otaVersion[0]"));

        Assert.Contains("必须为字符串", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RequireString_ValidString_ReturnsValue()
    {
        var value = DowngradeTool.RequireString(new JValue("OP11.0.0"), "otaVersion[0]");

        Assert.Equal("OP11.0.0", value);
    }
}
