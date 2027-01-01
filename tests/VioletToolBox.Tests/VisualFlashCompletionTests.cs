using System.Text.Json;
using VioletToolBox.Bridge;
using WpfApp1;
using Xunit;

namespace VioletToolBox.Tests;

public sealed class VisualFlashCompletionTests
{
    [Fact]
    public void Parse_ReadsIdentityAndOutputMetadata()
    {
        using var document = JsonDocument.Parse("""
            {
              "ok": true,
              "operationId": 41,
              "operation": "vf",
              "subOperation": "read",
              "epoch": "2026-12-06T00:00:00.000Z",
              "outputDir": "D:\\backup",
              "files": ["D:\\backup\\LUN0_boot.img"],
              "xmlFiles": ["D:\\backup\\rawprogram0.xml"]
            }
            """);

        var parsed = VisualFlashCompletion.Parse(document.RootElement);

        Assert.NotNull(parsed);
        Assert.True(parsed.Ok);
        Assert.Equal(41, parsed.OperationId);
        Assert.Equal(DoneEventContract.OperationVisualFlash, parsed.ChannelOperation);
        Assert.Equal(VisualFlashCompletion.OperationRead, parsed.SubOperation);
        Assert.Equal("D:\\backup", parsed.OutputDir);
        Assert.Single(parsed.Files);
        Assert.Single(parsed.XmlFiles);
    }

    [Fact]
    public void Parse_MissingOperationId_ReturnsNull()
    {
        using var document = JsonDocument.Parse("""{"ok":false,"operation":"vf","error":"已取消"}""");
        Assert.Null(VisualFlashCompletion.Parse(document.RootElement));
    }

    [Fact]
    public void FailedPayload_CarriesKnownOperationTagAndEpoch()
    {
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(
            VisualFlashCompletion.Failed(7, VisualFlashCompletion.OperationWrite, "disk error")));

        var root = document.RootElement;
        Assert.False(root.GetProperty("ok").GetBoolean());
        Assert.Equal(DoneEventContract.OperationVisualFlash, root.GetProperty("operation").GetString());
        Assert.False(string.IsNullOrEmpty(root.GetProperty("epoch").GetString()));
        Assert.Equal("disk error", root.GetProperty("error").GetString());
    }
}
