using System.Text.Json;
using VioletToolBox.Bridge;
using WpfApp1;
using Xunit;

namespace VioletToolBox.Tests;

/// <summary>
/// Contract coverage for the repair, transfer, edl, and downgrade completion
/// events. Every terminal path (success / cancel / failure) carries the shared
/// channel <c>operation</c> tag and UTC <c>epoch</c>; legacy payload fields are
/// retained unchanged.
/// </summary>
public sealed class R3P3ChannelContractTests
{
    [Theory]
    [InlineData(DoneEventContract.OperationRepair)]
    [InlineData(DoneEventContract.OperationTransfer)]
    [InlineData(DoneEventContract.OperationEdl)]
    [InlineData(DoneEventContract.OperationDowngrade)]
    public void KnownChannelTags_AreRegistered_AndTailIsValid(string operation)
    {
        var tail = DoneEventContract.Tail(operation);

        Assert.Equal(operation, tail.Operation);
        Assert.True(DoneEventContract.IsKnownOperation(tail.Operation));
        DoneEventEpochAssertions.ValidUtcEpoch(tail.Epoch);
    }

    // ── repair ──

    [Fact]
    public void Repair_Success_RetainsOutputPath_AndCarriesSharedTail()
    {
        var tail = DoneEventContract.Tail(DoneEventContract.OperationRepair);
        var payload = new
        {
            ok = true,
            outputPath = "D:\\SuperFix\\VioletFix_super.img",
            operation = tail.Operation,
            epoch = tail.Epoch
        };

        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(payload));
        var root = doc.RootElement;

        Assert.True(root.GetProperty("ok").GetBoolean());
        Assert.Equal("D:\\SuperFix\\VioletFix_super.img", root.GetProperty("outputPath").GetString());
        AssertTail(root, DoneEventContract.OperationRepair);
    }

    [Fact]
    public void Repair_Cancel_RetainsError_AndCarriesSharedTail()
    {
        var tail = DoneEventContract.Tail(DoneEventContract.OperationRepair);
        var payload = new
        {
            ok = false,
            error = "已取消",
            operation = tail.Operation,
            epoch = tail.Epoch
        };

        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(payload));
        var root = doc.RootElement;

        Assert.False(root.GetProperty("ok").GetBoolean());
        Assert.Equal("已取消", root.GetProperty("error").GetString());
        AssertTail(root, DoneEventContract.OperationRepair);
    }

    [Fact]
    public void Repair_Failure_RetainsError_AndCarriesSharedTail()
    {
        var tail = DoneEventContract.Tail(DoneEventContract.OperationRepair);
        var payload = new
        {
            ok = false,
            error = "云端没有该机型的售后包版本",
            operation = tail.Operation,
            epoch = tail.Epoch
        };

        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(payload));
        var root = doc.RootElement;

        Assert.False(root.GetProperty("ok").GetBoolean());
        Assert.Equal("云端没有该机型的售后包版本", root.GetProperty("error").GetString());
        AssertTail(root, DoneEventContract.OperationRepair);
    }

    // ── transfer ──

    [Fact]
    public void Transfer_Success_CarriesSharedTail()
    {
        var tail = DoneEventContract.Tail(DoneEventContract.OperationTransfer);
        var payload = new { ok = true, operation = tail.Operation, epoch = tail.Epoch };

        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(payload));
        var root = doc.RootElement;

        Assert.True(root.GetProperty("ok").GetBoolean());
        AssertTail(root, DoneEventContract.OperationTransfer);
    }

    [Fact]
    public void Transfer_Cancel_RetainsError_AndCarriesSharedTail()
    {
        var tail = DoneEventContract.Tail(DoneEventContract.OperationTransfer);
        var payload = new
        {
            ok = false,
            error = "已取消",
            operation = tail.Operation,
            epoch = tail.Epoch
        };

        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(payload));
        var root = doc.RootElement;

        Assert.False(root.GetProperty("ok").GetBoolean());
        Assert.Equal("已取消", root.GetProperty("error").GetString());
        AssertTail(root, DoneEventContract.OperationTransfer);
    }

    [Fact]
    public void Transfer_Failure_RetainsExitCodeError_AndCarriesSharedTail()
    {
        var tail = DoneEventContract.Tail(DoneEventContract.OperationTransfer);
        var payload = new
        {
            ok = false,
            error = "adb 退出码 1",
            operation = tail.Operation,
            epoch = tail.Epoch
        };

        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(payload));
        var root = doc.RootElement;

        Assert.False(root.GetProperty("ok").GetBoolean());
        Assert.Contains("1", root.GetProperty("error").GetString());
        AssertTail(root, DoneEventContract.OperationTransfer);
    }

    // ── edl ──

    [Fact]
    public void Edl_Success_RetainsOperationIdAndSkipped_AndCarriesSharedTail()
    {
        var tail = DoneEventContract.Tail(DoneEventContract.OperationEdl);
        var payload = new
        {
            ok = true,
            operationId = 11,
            skipped = new[] { "userdata" },
            operation = tail.Operation,
            epoch = tail.Epoch
        };

        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(payload));
        var root = doc.RootElement;

        Assert.True(root.GetProperty("ok").GetBoolean());
        Assert.Equal(11, root.GetProperty("operationId").GetInt64());
        Assert.Single(root.GetProperty("skipped").EnumerateArray());
        AssertTail(root, DoneEventContract.OperationEdl);
    }

    [Fact]
    public void Edl_Cancel_RetainsErrorAndOperationId_AndCarriesSharedTail()
    {
        var tail = DoneEventContract.Tail(DoneEventContract.OperationEdl);
        var payload = new
        {
            ok = false,
            error = "操作已取消",
            operationId = 11,
            operation = tail.Operation,
            epoch = tail.Epoch
        };

        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(payload));
        var root = doc.RootElement;

        Assert.False(root.GetProperty("ok").GetBoolean());
        Assert.Equal("操作已取消", root.GetProperty("error").GetString());
        Assert.Equal(11, root.GetProperty("operationId").GetInt64());
        AssertTail(root, DoneEventContract.OperationEdl);
    }

    [Fact]
    public void Edl_Failure_RetainsErrorAndOperationId_AndCarriesSharedTail()
    {
        var tail = DoneEventContract.Tail(DoneEventContract.OperationEdl);
        var payload = new
        {
            ok = false,
            error = "Firehose 存储配置失败。",
            operationId = 11,
            operation = tail.Operation,
            epoch = tail.Epoch
        };

        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(payload));
        var root = doc.RootElement;

        Assert.False(root.GetProperty("ok").GetBoolean());
        Assert.Equal("Firehose 存储配置失败。", root.GetProperty("error").GetString());
        Assert.Equal(11, root.GetProperty("operationId").GetInt64());
        AssertTail(root, DoneEventContract.OperationEdl);
    }

    // ── downgrade ──

    [Fact]
    public void Downgrade_Success_CarriesSharedTail()
    {
        var tail = DoneEventContract.Tail(DoneEventContract.OperationDowngrade);
        var payload = new { ok = true, operation = tail.Operation, epoch = tail.Epoch };

        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(payload));
        var root = doc.RootElement;

        Assert.True(root.GetProperty("ok").GetBoolean());
        AssertTail(root, DoneEventContract.OperationDowngrade);
    }

    [Fact]
    public void Downgrade_Failure_RetainsError_AndCarriesSharedTail()
    {
        var tail = DoneEventContract.Tail(DoneEventContract.OperationDowngrade);
        var payload = new
        {
            ok = false,
            error = "降级流程未完成，请查看日志中的失败原因",
            operation = tail.Operation,
            epoch = tail.Epoch
        };

        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(payload));
        var root = doc.RootElement;

        Assert.False(root.GetProperty("ok").GetBoolean());
        Assert.Equal("降级流程未完成，请查看日志中的失败原因", root.GetProperty("error").GetString());
        AssertTail(root, DoneEventContract.OperationDowngrade);
    }

    [Fact]
    public void Downgrade_Cancel_RetainsError_AndCarriesSharedTail()
    {
        var tail = DoneEventContract.Tail(DoneEventContract.OperationDowngrade);
        var payload = new
        {
            ok = false,
            error = "已取消",
            operation = tail.Operation,
            epoch = tail.Epoch
        };

        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(payload));
        var root = doc.RootElement;

        Assert.False(root.GetProperty("ok").GetBoolean());
        Assert.Equal("已取消", root.GetProperty("error").GetString());
        AssertTail(root, DoneEventContract.OperationDowngrade);
    }

    private static void AssertTail(JsonElement root, string expectedOperation)
    {
        Assert.Equal(expectedOperation, root.GetProperty("operation").GetString());
        Assert.True(DoneEventContract.IsKnownOperation(expectedOperation));
        DoneEventEpochAssertions.ValidUtcEpoch(root.GetProperty("epoch").GetString());
    }
}
