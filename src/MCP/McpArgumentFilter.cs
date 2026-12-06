using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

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
/// Fail-closed rules: non-object arguments, an unparseable schema, or a schema
/// that opens `additionalProperties` are rejected by throwing; the invocation
/// pipeline converts the rejection into an error envelope instead of running
/// the bridge. Declared property types and enum values are validated against
/// the schema; range constraints (minimum/maximum) are not enforced here.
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
        {
            throw new InvalidOperationException("MCP 调用参数必须是 JSON 对象");
        }

        Dictionary<string, string> canonicalByAlias;
        Dictionary<string, JsonElement> propertySchemas;
        try
        {
            using var schemaDoc = JsonDocument.Parse(schemaJson);
            var root = schemaDoc.RootElement;
            if (root.TryGetProperty("additionalProperties", out var open) &&
                open.ValueKind == JsonValueKind.True)
            {
                throw new InvalidOperationException("工具 Schema 开放了 additionalProperties，已拒绝调用");
            }
            if (!root.TryGetProperty("properties", out var properties) ||
                properties.ValueKind != JsonValueKind.Object)
            {
                return new FilteredArguments(args, Array.Empty<string>());
            }

            canonicalByAlias = properties.EnumerateObject()
                .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().Name, StringComparer.OrdinalIgnoreCase);
            propertySchemas = properties.EnumerateObject()
                .ToDictionary(p => p.Name, p => p.Value.Clone(), StringComparer.OrdinalIgnoreCase);
        }
        catch (InvalidOperationException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"工具输入 Schema 无效，已拒绝调用：{ex.Message}");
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
                    if (propertySchemas.TryGetValue(property.Name, out var propSchema))
                    {
                        ValidateProperty(property.Name, property.Value, propSchema);
                    }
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

    private static void ValidateProperty(string name, JsonElement value, JsonElement schema)
    {
        if (schema.TryGetProperty("type", out var typeElement) && !MatchesDeclaredType(value, typeElement))
        {
            throw new InvalidOperationException($"参数 \"{name}\" 类型不符：实际为 {DescribeValueKind(value)}");
        }

        if (schema.TryGetProperty("enum", out var enumElement) && enumElement.ValueKind == JsonValueKind.Array)
        {
            bool matched = false;
            foreach (JsonElement entry in enumElement.EnumerateArray())
            {
                if (JsonElementEquivalent(value, entry))
                {
                    matched = true;
                    break;
                }
            }
            if (!matched)
                throw new InvalidOperationException($"参数 \"{name}\" 取值不在 Schema 允许的枚举范围内");
        }

        if (schema.TryGetProperty("const", out var constElement) && !JsonElementEquivalent(value, constElement))
        {
            throw new InvalidOperationException($"参数 \"{name}\" 必须等于 Schema 规定的常量值");
        }

        if (schema.TryGetProperty("pattern", out var patternElement) && patternElement.ValueKind == JsonValueKind.String)
        {
            if (value.ValueKind != JsonValueKind.String)
                throw new InvalidOperationException($"参数 \"{name}\" 声明了 pattern，但值不是字符串");
            try
            {
                if (!Regex.IsMatch(value.GetString() ?? "", patternElement.GetString()!))
                    throw new InvalidOperationException($"参数 \"{name}\" 不符合 Schema 规定的格式");
            }
            catch (ArgumentException ex)
            {
                throw new InvalidOperationException($"工具 Schema 的 pattern 无效，已拒绝调用：{ex.Message}");
            }
        }

        if (schema.TryGetProperty("required", out var requiredElement) &&
            value.ValueKind == JsonValueKind.Object &&
            requiredElement.ValueKind == JsonValueKind.Array)
        {
            foreach (var requiredName in requiredElement.EnumerateArray())
            {
                if (requiredName.ValueKind != JsonValueKind.String) continue;
                if (!value.TryGetProperty(requiredName.GetString()!, out _))
                    throw new InvalidOperationException($"参数 \"{name}\" 缺少必填字段 \"{requiredName.GetString()}\"");
            }
        }

        if (schema.TryGetProperty("items", out var itemSchema) && value.ValueKind == JsonValueKind.Array)
        {
            var index = 0;
            foreach (var item in value.EnumerateArray())
            {
                ValidateProperty($"{name}[{index}]", item, itemSchema);
                index++;
            }
        }
    }

    private static bool MatchesDeclaredType(JsonElement value, JsonElement typeElement)
    {
        if (typeElement.ValueKind == JsonValueKind.String)
        {
            return MatchesSingleType(value, typeElement.GetString()!);
        }
        if (typeElement.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement type in typeElement.EnumerateArray())
            {
                if (type.ValueKind == JsonValueKind.String && MatchesSingleType(value, type.GetString()!))
                {
                    return true;
                }
            }
            return false;
        }
        return true;
    }

    private static bool MatchesSingleType(JsonElement value, string type) => type switch
    {
        "string" => value.ValueKind == JsonValueKind.String,
        "number" => value.ValueKind == JsonValueKind.Number,
        "integer" => value.ValueKind == JsonValueKind.Number && IsIntegralNumber(value),
        "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
        "array" => value.ValueKind == JsonValueKind.Array,
        "object" => value.ValueKind == JsonValueKind.Object,
        _ => true,
    };

    private static bool IsIntegralNumber(JsonElement value)
    {
        if (value.TryGetInt64(out _)) return true;
        if (value.TryGetDouble(out double d))
        {
            return !double.IsNaN(d) && !double.IsInfinity(d) && d == Math.Floor(d);
        }
        return false;
    }

    private static bool JsonElementEquivalent(JsonElement a, JsonElement b)
    {
        if (a.ValueKind != b.ValueKind) return false;
        return a.ValueKind switch
        {
            JsonValueKind.String => string.Equals(a.GetString(), b.GetString(), StringComparison.Ordinal),
            JsonValueKind.Number => a.TryGetDouble(out double da) && b.TryGetDouble(out double db) && da == db,
            JsonValueKind.True or JsonValueKind.False => true,
            JsonValueKind.Null => true,
            _ => string.Equals(a.GetRawText(), b.GetRawText(), StringComparison.Ordinal),
        };
    }

    private static string DescribeValueKind(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => "字符串",
        JsonValueKind.Number => "数字",
        JsonValueKind.True or JsonValueKind.False => "布尔值",
        JsonValueKind.Array => "数组",
        JsonValueKind.Object => "对象",
        JsonValueKind.Null => "null",
        _ => value.ValueKind.ToString(),
    };
}

/// <summary>
/// Outcome of one schema-driven argument filter pass.
/// </summary>
internal sealed record FilteredArguments(JsonElement Arguments, IReadOnlyList<string> DroppedKeys);
