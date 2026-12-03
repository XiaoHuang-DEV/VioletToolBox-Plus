using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace WpfApp1.MCP;

/// <summary>
/// Read-only projection of <see cref="ToolRegistry"/> for UI / bridge
/// consumption. The frontend reads this catalog instead of maintaining a
/// hand-copied list of destructive tools.
/// </summary>
public static class ToolCatalogView
{
    /// <summary>
    /// Builds one catalog entry for every registered tool, in registry order.
    /// </summary>
    public static IReadOnlyList<ToolCatalogEntry> Build() =>
        ToolRegistry.Tools
            .Select(t => new ToolCatalogEntry(t.Name, t.Destructive, ConfirmHint(t.InputSchema)))
            .ToArray();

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
