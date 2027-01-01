using System.Text.Json;

namespace VioletToolBox.Bridge
{
    /// <summary>
    /// Completion-event contract for TWRP partition operations. The bridge emits one
    /// <c>twrp.done</c> event after the device command reaches a terminal state; the
    /// WebUI matches it by <see cref="TwrpCompletionEvent.OperationId"/> so a stale
    /// event from a cancelled task cannot resolve a later operation.
    /// </summary>
    internal static class TwrpCompletion
    {
        /// <summary>Event channel pushed when a TWRP operation finishes.</summary>
        public const string Channel = "twrp.done";

        public const string OperationBackup = "backup";
        public const string OperationWrite = "write";
        public const string OperationErase = "erase";

        /// <summary>Error reported when the operation was cancelled through the shared stop slot.</summary>
        public const string CancelledError = "已取消";

        public static object Succeeded(long operationId, string subOperation)
        {
            var tail = DoneEventContract.Tail(DoneEventContract.OperationTwrp);
            return new { ok = true, operationId, operation = tail.Operation, subOperation, epoch = tail.Epoch };
        }

        public static object Cancelled(long operationId, string subOperation)
        {
            var tail = DoneEventContract.Tail(DoneEventContract.OperationTwrp);
            return new { ok = false, operationId, operation = tail.Operation, subOperation, error = CancelledError, epoch = tail.Epoch };
        }

        public static object Failed(long operationId, string subOperation, string error)
        {
            var tail = DoneEventContract.Tail(DoneEventContract.OperationTwrp);
            return new { ok = false, operationId, operation = tail.Operation, subOperation, error, epoch = tail.Epoch };
        }

        /// <summary>
        /// Parses a pushed event payload. Returns <see langword="null"/> when the
        /// payload carries no numeric operation id, so callers can drop unmatched
        /// or malformed events instead of resetting their busy state.
        /// </summary>
        public static TwrpCompletionEvent? Parse(JsonElement args)
        {
            if (!args.TryGetProperty("operationId", out var idProp)
                || idProp.ValueKind != JsonValueKind.Number
                || !idProp.TryGetInt64(out var operationId))
            {
                return null;
            }

            var ok = args.TryGetProperty("ok", out var okProp) && okProp.ValueKind == JsonValueKind.True;
            var channelOperation = args.TryGetProperty("operation", out var opProp)
                && opProp.ValueKind == JsonValueKind.String
                ? opProp.GetString() ?? string.Empty
                : string.Empty;
            var subOperation = args.TryGetProperty("subOperation", out var subProp)
                && subProp.ValueKind == JsonValueKind.String
                ? subProp.GetString() ?? string.Empty
                : string.Empty;
            var error = args.TryGetProperty("error", out var errProp)
                && errProp.ValueKind == JsonValueKind.String
                ? errProp.GetString()
                : null;
            var epoch = args.TryGetProperty("epoch", out var epochProp)
                && epochProp.ValueKind == JsonValueKind.String
                ? epochProp.GetString() ?? string.Empty
                : string.Empty;

            return new TwrpCompletionEvent(ok, operationId, channelOperation, subOperation, error, epoch);
        }
    }

    /// <summary>Terminal state carried by a <c>twrp.done</c> event.</summary>
    internal sealed record TwrpCompletionEvent(bool Ok, long OperationId, string ChannelOperation, string SubOperation, string? Error, string Epoch)
    {
        /// <summary>True when the event belongs to the operation with <paramref name="operationId"/>.</summary>
        public bool Matches(long operationId) => OperationId == operationId;
    }
}
