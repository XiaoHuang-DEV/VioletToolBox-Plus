using System.Text.Json;
using WpfApp1.MCP;
using Xunit;

namespace VioletToolBox.Tests;

/// <summary>
/// Pre-deserialization guard for tools/call requests: a missing/blank tool name is
/// recognized before the SDK binds the required string, so the host can return
/// invalid params (-32602) instead of a generic internal error (-32603).
/// </summary>
public sealed class McpRequestGuardTests
{
    private static JsonElement? ElementOf(string json) =>
        JsonDocument.Parse(json).RootElement.Clone();

    [Theory]
    [InlineData(null)]
    [InlineData("{}")]
    [InlineData("{\"name\": \"\"}")]
    [InlineData("{\"name\": \"   \"}")]
    [InlineData("{\"arguments\": {}}")]
    public void ToolCallWithoutNameIsDetected(string? json)
    {
        JsonElement? parameters = json is null ? null : ElementOf(json);
        Assert.True(McpRequestGuard.IsToolCallWithoutName("tools/call", parameters));
    }

    [Fact]
    public void ToolCallWithNameIsAccepted()
    {
        Assert.False(McpRequestGuard.IsToolCallWithoutName("tools/call", ElementOf("{\"name\": \"device.reboot\"}")));
    }

    [Theory]
    [InlineData("tools/list")]
    [InlineData("prompts/get")]
    public void OtherMethodsAreLeftToSdkValidation(string method)
    {
        Assert.False(McpRequestGuard.IsToolCallWithoutName(method, ElementOf("{}")));
        Assert.False(McpRequestGuard.IsToolCallWithoutName(method, null));
    }
}
