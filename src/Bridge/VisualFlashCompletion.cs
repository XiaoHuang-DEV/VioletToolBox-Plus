using System.Text.Json;

namespace VioletToolBox.Bridge
{
    /// <summary>
    /// Completion-event contract for the visual partition workspace. The bridge emits
    /// one <c>vf.done</c> event after a read, backup, write or erase reaches a terminal
    /// state. The WebUI matches it by <see cref="VisualFlashCompletionEvent.OperationId"/>
    /// so stale completions cannot resolve a later operation.
    /// </summary>
    internal static class VisualFlashCompletion
    {
        public const string Channel = "vf.done";

        public const string OperationRead = "read";
        public const string OperationBackupGpt = "backup-gpt";
        public const string OperationWrite = "write";
        public const string OperationErase = "erase";
        public const string OperationScriptReplay = "script-replay";
        public const string OperationBackupBatch = "backup-batch";

        public const string CancelledError = "已取消";

        public static object Succeeded(long operationId, string subOperation, string? outputDir = null, IReadOnlyList<string>? files = null, IReadOnlyList<string>? xmlFiles = null)
        {
            var tail = DoneEventContract.Tail(DoneEventContract.OperationVisualFlash);
            return new
            {
                ok = true,
                operationId,
                operation = tail.Operation,
                subOperation,
                epoch = tail.Epoch,
                outputDir,
                files = files ?? Array.Empty<string>(),
                xmlFiles = xmlFiles ?? Array.Empty<string>(),
            };
        }

        public static object Cancelled(long operationId, string subOperation)
        {
            var tail = DoneEventContract.Tail(DoneEventContract.OperationVisualFlash);
            return new
            {
                ok = false,
                operationId,
                operation = tail.Operation,
                subOperation,
                error = CancelledError,
                epoch = tail.Epoch,
            };
        }

        public static object Failed(long operationId, string subOperation, string error)
        {
            var tail = DoneEventContract.Tail(DoneEventContract.OperationVisualFlash);
            return new
            {
                ok = false,
                operationId,
                operation = tail.Operation,
                subOperation,
                error,
                epoch = tail.Epoch,
            };
        }

        public static VisualFlashCompletionEvent? Parse(JsonElement args)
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
            var outputDir = args.TryGetProperty("outputDir", out var outDirProp)
                && outDirProp.ValueKind == JsonValueKind.String
                ? outDirProp.GetString()
                : null;
            var files = ReadStringArray(args, "files");
            var xmlFiles = ReadStringArray(args, "xmlFiles");

            return new VisualFlashCompletionEvent(ok, operationId, channelOperation, subOperation, error, epoch, outputDir, files, xmlFiles);
        }

        private static IReadOnlyList<string> ReadStringArray(JsonElement args, string property)
        {
            if (!args.TryGetProperty(property, out var value) || value.ValueKind != JsonValueKind.Array)
                return Array.Empty<string>();

            var result = new List<string>();
            foreach (var item in value.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String)
                {
                    var text = item.GetString();
                    if (!string.IsNullOrWhiteSpace(text)) result.Add(text);
                }
            }
            return result;
        }
    }

    internal sealed record VisualFlashCompletionEvent(
        bool Ok,
        long OperationId,
        string ChannelOperation,
        string SubOperation,
        string? Error,
        string Epoch,
        string? OutputDir,
        IReadOnlyList<string> Files,
        IReadOnlyList<string> XmlFiles)
    {
        public bool Matches(long operationId) => OperationId == operationId;
    }
}
