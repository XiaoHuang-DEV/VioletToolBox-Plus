using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace WpfApp1.MCP;

/// <summary>
/// Schema-driven argument filtering for MCP tool calls.
///
/// Declared properties are matched case-insensitively against the tool's
/// JSON Schema `properties` set; the output keeps the schema's canonical
/// key name. Undeclared keys are dropped and reported through
/// <see cref="FilteredArguments.DroppedKeys"/> so the host can emit a
/// visible diagnostic instead of silently treating them as absent.
///
/// Preserved fail-open behavior for shapes that cannot be filtered:
/// non-object arguments, a schema that opens `additionalProperties`,
/// a schema without `properties`, or a schema that fails to parse keep
/// the original arguments untouched, with an empty dropped list.
/// </summary>
internal static class McpArgumentFilter
{
    /// <summary>
    /// Filters <paramref name="args"/> against the schema declared on a tool.
    /// </summary>
    /// <param name="args">Deserialized tool call arguments.</param>
    /// <param name="schemaJson">Tool input JSON Schema.</param>
    public static FilteredArguments Filter(JsonElement args, string schemaJson)
    {
        if (args.ValueKind != JsonValueKind.Object)
            return new FilteredArguments(args, Array.Empty<string>());

        Dictionary<string, string> canonicalByAlias;
        try
        {
            using var schemaDoc = JsonDocument.Parse(schemaJson);
            var root = schemaDoc.RootElement;
            if (root.TryGetProperty("additionalProperties", out var open) &&
                open.ValueKind == JsonValueKind.True)
                return new FilteredArguments(args, Array.Empty<string>());
            if (!root.TryGetProperty("properties", out var properties) ||
                properties.ValueKind != JsonValueKind.Object)
                return new FilteredArguments(args, Array.Empty<string>());

            canonicalByAlias = properties.EnumerateObject()
                .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().Name, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            return new FilteredArguments(args, Array.Empty<string>());
        }

        var kept = new JsonObject();
        var dropped = new List<string>();
        foreach (var property in args.EnumerateObject())
        {
            if (canonicalByAlias.TryGetValue(property.Name, out var canonical))
            {
                if (kept.ContainsKey(canonical))
                {
                    // A second case-variant of the same canonical key conflicts with the
                    // first occurrence; report it instead of dropping it silently.
                    dropped.Add($"{property.Name}<duplicate:{canonical}>");
                }
                else
                {
                    kept[canonical] = JsonNode.Parse(property.Value.GetRawText());
                }
            }
            else
            {
                dropped.Add(property.Name);
            }
        }

        var result = JsonSerializer.SerializeToElement(kept);
        return new FilteredArguments(result, dropped);
    }
}

/// <summary>
/// Outcome of one schema-driven argument filter pass.
/// </summary>
internal sealed record FilteredArguments(JsonElement Arguments, IReadOnlyList<string> DroppedKeys);
