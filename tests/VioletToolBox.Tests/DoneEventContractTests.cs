using System;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using VioletToolBox.Bridge;
using WpfApp1;
using WpfApp1.MCP;
using Xunit;

namespace VioletToolBox.Tests;

/// <summary>
/// Contract coverage for the shared completion-event tail (<c>operation</c> +
/// <c>epoch</c>), the module cancel slot, and the newly exposed cancel tools.
/// The tail helper is pure; the module cancel behavior is exercised through the
/// same <see cref="OperationCtsSlot"/> / <see cref="LongTaskCancelHelper"/>
/// primitives the bridge cancel method delegates to.
/// </summary>
public sealed class DoneEventContractTests
{
    public static TheoryData<string> KnownOperations => new()
    {
        DoneEventContract.OperationTwrp,
        DoneEventContract.OperationOuga,
        DoneEventContract.OperationBasic,
        DoneEventContract.OperationPayload,
        DoneEventContract.OperationModule,
        DoneEventContract.OperationRepair,
        DoneEventContract.OperationTransfer,
        DoneEventContract.OperationEdl,
        DoneEventContract.OperationDowngrade,
        DoneEventContract.OperationVisualFlash,
        DoneEventContract.OperationRom,
        DoneEventContract.OperationAvb,
    };

    [Theory]
    [MemberData(nameof(KnownOperations))]
    public void Tail_OperationMatchesChannel_AndEpochIsUtc(string operation)
    {
        var tail = DoneEventContract.Tail(operation);

        Assert.Equal(operation, tail.Operation);
        Assert.True(DoneEventContract.IsKnownOperation(tail.Operation));
        DoneEventEpochAssertions.ValidUtcEpoch(tail.Epoch);
    }

    [Fact]
    public void Epoch_IsRoundTripUtcIso8601()
    {
        var epoch = DoneEventContract.NewEpoch();

        Assert.True(DateTimeOffset.TryParse(epoch, null,
            DateTimeStyles.AdjustToUniversal, out var parsed));
        Assert.Equal(TimeSpan.Zero, parsed.Offset);
        Assert.Equal(epoch, parsed.ToString("O", CultureInfo.InvariantCulture));
    }

    [Fact]
    public void ModuleDonePayload_RetainsLegacyFields_AndCarriesSharedTail()
    {
        var tail = DoneEventContract.Tail(DoneEventContract.OperationModule);
        var payload = new
        {
            ok = true,
            operationId = 42,
            installed = 3,
            failed = 0,
            missing = 1,
            operation = tail.Operation,
            subOperation = "install",
            epoch = tail.Epoch
        };

        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(payload));
        var root = doc.RootElement;

        Assert.True(root.GetProperty("ok").GetBoolean());
        Assert.Equal(42, root.GetProperty("operationId").GetInt64());
        Assert.Equal(3, root.GetProperty("installed").GetInt32());
        Assert.Equal(0, root.GetProperty("failed").GetInt32());
        Assert.Equal(1, root.GetProperty("missing").GetInt32());
        Assert.Equal("install", root.GetProperty("subOperation").GetString());
        Assert.Equal(DoneEventContract.OperationModule, root.GetProperty("operation").GetString());
        DoneEventEpochAssertions.ValidUtcEpoch(root.GetProperty("epoch").GetString());
    }

    [Fact]
    public void PayloadDonePayload_RetainsOutDir_AndCarriesSharedTail()
    {
        var tail = DoneEventContract.Tail(DoneEventContract.OperationPayload);
        var payload = new { ok = true, outDir = "D:\\payload", operationId = 7, operation = tail.Operation, epoch = tail.Epoch };

        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(payload));
        var root = doc.RootElement;

        Assert.Equal("D:\\payload", root.GetProperty("outDir").GetString());
        Assert.Equal(7, root.GetProperty("operationId").GetInt64());
        Assert.Equal(DoneEventContract.OperationPayload, root.GetProperty("operation").GetString());
        DoneEventEpochAssertions.ValidUtcEpoch(root.GetProperty("epoch").GetString());
    }

    [Fact]
    public void OugaDonePayload_RetainsImagesDir_AndCarriesSharedTail()
    {
        var tail = DoneEventContract.Tail(DoneEventContract.OperationOuga);
        var payload = new { ok = true, imagesDir = "D:\\ouga", operationId = 9, operation = tail.Operation, epoch = tail.Epoch };

        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(payload));
        var root = doc.RootElement;

        Assert.Equal("D:\\ouga", root.GetProperty("imagesDir").GetString());
        Assert.Equal(9, root.GetProperty("operationId").GetInt64());
        Assert.Equal(DoneEventContract.OperationOuga, root.GetProperty("operation").GetString());
        DoneEventEpochAssertions.ValidUtcEpoch(root.GetProperty("epoch").GetString());
    }

    [Fact]
    public void BasicDonePayload_RetainsSkipped_AndCarriesSharedTail()
    {
        var tail = DoneEventContract.Tail(DoneEventContract.OperationBasic);
        var payload = new
        {
            ok = true,
            operation = tail.Operation,
            subOperation = "xiaomi-flash",
            epoch = tail.Epoch,
            skipped = new[] { "boot" }
        };

        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(payload));
        var root = doc.RootElement;

        Assert.Single(root.GetProperty("skipped").EnumerateArray());
        Assert.Equal("xiaomi-flash", root.GetProperty("subOperation").GetString());
        Assert.Equal(DoneEventContract.OperationBasic, root.GetProperty("operation").GetString());
        DoneEventEpochAssertions.ValidUtcEpoch(root.GetProperty("epoch").GetString());
    }

    [Fact]
    public void ModuleCancel_NoActiveSlot_ReturnsInactive()
    {
        var outcome = LongTaskCancelHelper.Cancel(null);

        Assert.False(outcome.Ok);
        Assert.False(outcome.Cancelled);
    }

    [Fact]
    public void ModuleCancel_ActiveSlot_SignalsToken()
    {
        var slot = new OperationCtsSlot();
        using var cts = new CancellationTokenSource();
        slot.Replace(cts);

        var outcome = LongTaskCancelHelper.Cancel(slot.Current);

        Assert.True(outcome.Ok);
        Assert.True(outcome.Cancelled);
        Assert.True(cts.IsCancellationRequested);
        slot.Clear(cts);
    }

    [Fact]
    public void ModuleCancel_RepeatedCalls_AreIdempotent()
    {
        var slot = new OperationCtsSlot();
        using var cts = new CancellationTokenSource();
        slot.Replace(cts);

        var first = LongTaskCancelHelper.Cancel(slot.Current);
        var second = LongTaskCancelHelper.Cancel(slot.Current);

        Assert.True(first.Cancelled);
        Assert.True(second.Cancelled);
        Assert.True(cts.IsCancellationRequested);
        slot.Clear(cts);
    }

    [Theory]
    [InlineData("basic_stop", "basic.stop")]
    [InlineData("downgrade_cancel", "downgrade.cancel")]
    [InlineData("module_cancel", "module.cancel")]
    public void NewCancelTools_AreRegistered_NoArgSchema_Idempotent(string toolName, string bridgeMethod)
    {
        var tool = ToolRegistry.Tools.SingleOrDefault(t => t.Name == toolName);

        Assert.NotNull(tool);
        Assert.Equal(bridgeMethod, tool!.BridgeMethod);
        Assert.False(tool.Destructive);
        Assert.True(tool.Idempotent);

        using var doc = JsonDocument.Parse(tool.InputSchema);
        var root = doc.RootElement;
        Assert.Equal("object", root.GetProperty("type").GetString());
        Assert.False(root.TryGetProperty("required", out var required) && required.GetArrayLength() > 0);
        Assert.False(root.GetProperty("additionalProperties").GetBoolean());
        Assert.Empty(root.GetProperty("properties").EnumerateObject());
    }
}

internal static class DoneEventEpochAssertions
{
    public static void ValidUtcEpoch(string? epoch)
    {
        Assert.False(string.IsNullOrWhiteSpace(epoch));
        Assert.True(DateTimeOffset.TryParse(epoch, null,
            DateTimeStyles.AdjustToUniversal, out var parsed),
            $"epoch '{epoch}' is not a parseable timestamp");
        Assert.Equal(TimeSpan.Zero, parsed.Offset);
    }
}
