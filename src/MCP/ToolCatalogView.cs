using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace WpfApp1.MCP;

/// <summary>
/// One MCP tool that is not backed by <see cref="ToolRegistry"/> (for example the
/// event polling tool). Shared by McpHost registration and ToolCatalogView so the
/// UI catalog and the MCP server expose the same tool set.
/// </summary>
public sealed record McpToolSpec(string Name, string Description, string InputSchema, bool Destructive, bool Idempotent);

/// <summary>
/// Single source of truth for MCP meta tools registered alongside the bridge tools.
/// </summary>
public static class McpMetaTools
{
    public const string EventsName = "violet_get_events";

    public const string EventsInputSchema = """
        {"type":"object","properties":{
          "afterSeq":{"type":"number","description":"只返回序号大于 afterSeq 的事件；不填返回全部事件（最多 2000 条）"}},
         "additionalProperties":false}
        """;

    public const string EventsDescription =
        "查询 VioletToolBox 事件流，用于轮询长任务的日志、进度与完成事件（含 log、progress、basic.done、edl.done、ouga.done、vf.done、twrp.done、payload.done、patch.done、repair.done、repair.confirm、module.done、transfer.done、avb.done、downgrade.done、romExtract.done 等）" +
        "；afterSeq 传上次返回的 lastSeq 只取新增事件，不填返回全部事件（最多 2000 条）" +
        "；事件 args 结构：log 为 { channel, level, message }，progress 为 { percent, operationId? }，*.done 为 { ok, error?, operationId?, subOperation?, operation?, epoch? }，repair.confirm 为 { requestId, message } 并需配合 repair_confirm 应答";

    public static IReadOnlyList<McpToolSpec> All { get; } = new[]
    {
        new McpToolSpec(EventsName, EventsDescription, EventsInputSchema, Destructive: false, Idempotent: true)
    };
}

/// <summary>
/// Read-only projection of <see cref="ToolRegistry"/> for UI / bridge
/// consumption. The frontend reads this catalog instead of maintaining a
/// hand-copied list of destructive tools.
/// </summary>
public static class ToolCatalogView
{
    private static readonly Lazy<IReadOnlyList<ToolCatalogEntry>> CachedCatalog = new(
        () => Array.AsReadOnly(
            ToolRegistry.Tools
                .Select(t => new ToolCatalogEntry(t.Name, t.Destructive, ConfirmHint(t.InputSchema)))
                .Concat(McpMetaTools.All
                    .Select(m => new ToolCatalogEntry(m.Name, m.Destructive, ConfirmHint(m.InputSchema))))
                .ToArray()),
        LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>
    /// Returns the immutable catalog built once from the static registry, in registry order.
    /// </summary>
    public static IReadOnlyList<ToolCatalogEntry> Build() => CachedCatalog.Value;

    /// <summary>
    /// Reads the confirm-word hint from the schema's `confirm` property:
    /// `const` wins, otherwise `default`; for dynamic confirm words the
    /// `description` is returned as a readable hint instead. Returns null when
    /// the property is absent or the schema cannot be parsed.
    /// </summary>
    internal static string? ConfirmHint(string schemaJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(schemaJson);
            if (!doc.RootElement.TryGetProperty("properties", out var properties) ||
                properties.ValueKind != JsonValueKind.Object)
                return null;
            if (!properties.TryGetProperty("confirm", out var confirm) ||
                confirm.ValueKind != JsonValueKind.Object)
                return null;

            if (confirm.TryGetProperty("const", out var constValue) &&
                constValue.ValueKind == JsonValueKind.String)
                return constValue.GetString();
            if (confirm.TryGetProperty("default", out var defaultValue) &&
                defaultValue.ValueKind == JsonValueKind.String)
                return defaultValue.GetString();
            if (confirm.TryGetProperty("description", out var description) &&
                description.ValueKind == JsonValueKind.String)
                return description.GetString();
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>
/// Read-only catalog projection of one MCP tool.
/// </summary>
/// <param name="Name">Registered tool name.</param>
/// <param name="Destructive">Whether the tool is flagged destructive in the registry.</param>
/// <param name="Confirm">Confirm-word hint extracted from the schema, or null when absent.</param>
public sealed record ToolCatalogEntry(string Name, bool Destructive, string? Confirm);
