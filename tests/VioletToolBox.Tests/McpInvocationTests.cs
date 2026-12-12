using System.Text.Json;
using System.Threading.Tasks;
using WpfApp1.MCP;
using Xunit;

namespace VioletToolBox.Tests;

/// <summary>
/// Covers the testable MCP bridge pipeline: consent gate, schema-driven filtering,
/// and result wrapping, using a fake bridge delegate instead of the real stdio host.
/// </summary>
public sealed class McpInvocationTests
{
    private const string Schema =
        @"{""type"":""object"",""properties"":{""savePath"":{""type"":""string""},""confirm"":{""type"":""string""}},""additionalProperties"":false}";

    [Fact]
    public async Task UndeclaredKeysAreDroppedBeforeBridgeCall()
    {
        string? receivedMethod = null;
        JsonElement receivedArgs = default;
        var bridge = new McpInvocation.BridgeInvoke((method, args) =>
        {
            receivedMethod = method;
            receivedArgs = args;
            return Task.FromResult<object?>(new { ok = true });
        });

        var input = JsonSerializer.SerializeToElement(new
        {
            savePath = "/sdcard/x.bin",
            confirm = "X",
            secret = "drop-me"
        });

        await McpInvocation.InvokeAsync("transfer_push", "transfer.push", Schema, input, bridge, consentAccepted: true);

        Assert.Equal("transfer.push", receivedMethod);
        Assert.False(receivedArgs.TryGetProperty("secret", out _));
        Assert.True(receivedArgs.TryGetProperty("savePath", out var path));
        Assert.Equal("/sdcard/x.bin", path.GetString());
        Assert.True(receivedArgs.TryGetProperty("confirm", out _));
    }

    [Fact]
    public async Task ConsentRejectionDoesNotInvokeBridge()
    {
        var bridge = new McpInvocation.BridgeInvoke((_, _) =>
            throw new InvalidOperationException("bridge must not run without consent"));
        var input = JsonSerializer.SerializeToElement(new { savePath = "/sdcard/x.bin" });

        var result = await McpInvocation.InvokeAsync("transfer_push", "transfer.push", Schema, input, bridge, consentAccepted: false);

        var envelope = JsonSerializer.SerializeToElement(result);
        Assert.False(envelope.GetProperty("ok").GetBoolean());
        Assert.True(envelope.TryGetProperty("error", out _));
    }

    [Fact]
    public async Task NullBridgeResultIsWrappedAsOkTrue()
    {
        var bridge = new McpInvocation.BridgeInvoke((_, _) => Task.FromResult<object?>(null));
        var input = JsonSerializer.SerializeToElement(new { savePath = "/sdcard/x.bin" });

        var result = await McpInvocation.InvokeAsync("transfer_push", "transfer.push", Schema, input, bridge, consentAccepted: true);

        var envelope = JsonSerializer.SerializeToElement(result);
        Assert.True(envelope.GetProperty("ok").GetBoolean());
    }

    [Fact]
    public async Task BridgeFailureIsReturnedAsSanitizedEnvelope()
    {
        var bridge = new McpInvocation.BridgeInvoke((_, _) =>
            throw new InvalidOperationException("拒绝删除受保护的系统路径: C:\\Users\\Admin\\secret"));
        var input = JsonSerializer.SerializeToElement(new { savePath = "/sdcard/x.bin" });

        var result = await McpInvocation.InvokeAsync("transfer_push", "transfer.push", Schema, input, bridge, consentAccepted: true);

        var envelope = JsonSerializer.SerializeToElement(result);
        Assert.False(envelope.GetProperty("ok").GetBoolean());
        var error = envelope.GetProperty("error").GetString();
        Assert.Contains("拒绝删除受保护的系统路径", error);
        Assert.DoesNotContain("C:\\Users\\Admin", error);
    }

    [Fact]
    public async Task DeclaredKeyAliasIsKeptUnderCanonicalName()
    {
        JsonElement receivedArgs = default;
        var bridge = new McpInvocation.BridgeInvoke((_, args) =>
        {
            receivedArgs = args;
            return Task.FromResult<object?>(new { ok = true });
        });

        var input = JsonSerializer.SerializeToElement(new { savepath = "/sdcard/y.bin" });

        await McpInvocation.InvokeAsync("transfer_push", "transfer.push", Schema, input, bridge, consentAccepted: true);

        Assert.True(receivedArgs.TryGetProperty("savePath", out var path));
        Assert.Equal("/sdcard/y.bin", path.GetString());
    }
}
