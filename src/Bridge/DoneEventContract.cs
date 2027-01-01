using System;
using System.Collections.Generic;

namespace VioletToolBox.Bridge;

/// <summary>
/// Shared completion-event contract for long-running bridge operations. Every
/// <c>*.done</c> payload carries a channel-level <c>operation</c> tag and a UTC
/// <c>epoch</c> timestamp, so a stale late event cannot be matched to a later
/// operation that reuses the same id. This helper is pure: it has no WPF, bridge
/// or event-sink dependency and can be verified in isolation.
/// </summary>
internal static class DoneEventContract
{
    // Channel-level operation tags shared by every completion payload of a channel.
    public const string OperationTwrp = "twrp";
    public const string OperationOuga = "ouga";
    public const string OperationBasic = "basic";
    public const string OperationPayload = "payload";
    public const string OperationModule = "module";
    public const string OperationRepair = "repair";
    public const string OperationTransfer = "transfer";
    public const string OperationEdl = "edl";
    public const string OperationDowngrade = "downgrade";
    public const string OperationVisualFlash = "vf";
    public const string OperationRom = "rom";
    public const string OperationAvb = "avb";

    /// <summary>All known channel-level operation tags, in registry order.</summary>
    public static readonly IReadOnlyCollection<string> KnownOperations = new[]
    {
        OperationTwrp,
        OperationOuga,
        OperationBasic,
        OperationPayload,
        OperationModule,
        OperationRepair,
        OperationTransfer,
        OperationEdl,
        OperationDowngrade,
        OperationVisualFlash,
        OperationRom,
        OperationAvb,
    };

    /// <summary>UTC timestamp formatted as an ISO-8601 round-trip string (ends with Z).</summary>
    public static string NewEpoch() => DateTimeOffset.UtcNow.ToString("O");

    /// <summary>
    /// Common tail fields appended to a completion payload. <paramref name="operation"/>
    /// must be one of the channel constants declared on this type.
    /// </summary>
    public static (string Operation, string Epoch) Tail(string operation)
        => (operation, NewEpoch());

    /// <summary>Returns <see langword="true"/> when <paramref name="operation"/> is a known channel tag.</summary>
    public static bool IsKnownOperation(string operation) =>
        KnownOperations.Contains(operation, StringComparer.Ordinal);
}
