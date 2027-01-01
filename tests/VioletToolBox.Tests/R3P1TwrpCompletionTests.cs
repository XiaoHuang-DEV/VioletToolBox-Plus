using System.Text.Json;
using VioletToolBox.Bridge;
using WpfApp1;
using Xunit;

namespace VioletToolBox.Tests;

/// <summary>
/// R3-P1 contract coverage for the TWRP completion event. The bridge emits one
/// <c>twrp.done</c> event after the device command reaches a terminal state; the
/// WebUI matches it by <see cref="TwrpCompletionEvent.OperationId"/> so a stale
/// event from a cancelled task cannot resolve a later operation. The payload
/// also carries the shared <c>operation</c> channel tag and UTC <c>epoch</c>.
/// </summary>
public sealed class R3P1TwrpCompletionTests
{
    private static TwrpCompletionEvent? ParsePayload(object payload)
    {
        var json = JsonSerializer.Serialize(payload);
        using var doc = JsonDocument.Parse(json);
        return TwrpCompletion.Parse(doc.RootElement);
    }

    [Fact]
    public void Succeeded_ParsesOkTrueAndOperationId()
    {
        var ev = ParsePayload(TwrpCompletion.Succeeded(42, TwrpCompletion.OperationBackup));

        Assert.NotNull(ev);
        Assert.True(ev!.Ok);
        Assert.Equal(42, ev.OperationId);
        Assert.Equal(TwrpCompletion.OperationBackup, ev.SubOperation);
        Assert.Equal(DoneEventContract.OperationTwrp, ev.ChannelOperation);
        DoneEventEpochAssertions.ValidUtcEpoch(ev.Epoch);
    }

    [Fact]
    public void Succeeded_SerializedPayloadKeepsLegacyAndSharedFields()
    {
        var json = JsonSerializer.Serialize(TwrpCompletion.Succeeded(42, TwrpCompletion.OperationBackup));
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        Assert.True(root.GetProperty("ok").GetBoolean());
        Assert.Equal(42, root.GetProperty("operationId").GetInt64());
        Assert.Equal(DoneEventContract.OperationTwrp, root.GetProperty("operation").GetString());
        Assert.Equal(TwrpCompletion.OperationBackup, root.GetProperty("subOperation").GetString());
        DoneEventEpochAssertions.ValidUtcEpoch(root.GetProperty("epoch").GetString());
    }

    [Fact]
    public void Cancelled_ParsesOkFalseAndCancelledError()
    {
        var ev = ParsePayload(TwrpCompletion.Cancelled(7, TwrpCompletion.OperationWrite));

        Assert.NotNull(ev);
        Assert.False(ev!.Ok);
        Assert.Equal(7, ev.OperationId);
        Assert.Equal(TwrpCompletion.OperationWrite, ev.SubOperation);
        Assert.Equal(TwrpCompletion.CancelledError, ev.Error);
        Assert.Equal(DoneEventContract.OperationTwrp, ev.ChannelOperation);
        DoneEventEpochAssertions.ValidUtcEpoch(ev.Epoch);
    }

    [Fact]
    public void Failed_ParsesOkFalseAndSanitizedError()
    {
        var ev = ParsePayload(TwrpCompletion.Failed(9, TwrpCompletion.OperationErase, "dd failed"));

        Assert.NotNull(ev);
        Assert.False(ev!.Ok);
        Assert.Equal(9, ev.OperationId);
        Assert.Equal(TwrpCompletion.OperationErase, ev.SubOperation);
        Assert.Equal("dd failed", ev.Error);
        Assert.Equal(DoneEventContract.OperationTwrp, ev.ChannelOperation);
        DoneEventEpochAssertions.ValidUtcEpoch(ev.Epoch);
    }

    [Fact]
    public void MissingOperationId_ReturnsNull()
    {
        using var doc = JsonDocument.Parse("""{ "ok": true, "operation": "twrp" }""");

        Assert.Null(TwrpCompletion.Parse(doc.RootElement));
    }

    [Fact]
    public void NonNumericOperationId_ReturnsNull()
    {
        using var doc = JsonDocument.Parse("""{ "ok": true, "operationId": "n/a" }""");

        Assert.Null(TwrpCompletion.Parse(doc.RootElement));
    }

    [Fact]
    public void MatchingOperationId_ResolvesAndChannelSlugsAreStable()
    {
        var ev = ParsePayload(TwrpCompletion.Succeeded(13, TwrpCompletion.OperationBackup));

        Assert.NotNull(ev);
        Assert.True(ev!.Matches(13));
        Assert.False(ev.Matches(14));
        Assert.Equal("twrp.done", TwrpCompletion.Channel);
        Assert.Equal("backup", TwrpCompletion.OperationBackup);
        Assert.Equal("write", TwrpCompletion.OperationWrite);
        Assert.Equal("erase", TwrpCompletion.OperationErase);
        Assert.NotEqual(TwrpCompletion.OperationBackup, TwrpCompletion.OperationWrite);
        Assert.NotEqual(TwrpCompletion.OperationBackup, TwrpCompletion.OperationErase);
        Assert.NotEqual(TwrpCompletion.OperationWrite, TwrpCompletion.OperationErase);
    }
}
