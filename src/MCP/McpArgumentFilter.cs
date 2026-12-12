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
/// the bridge. Declared property types, enums, constants, patterns, numeric
/// bounds, string/array lengths and nested required fields are validated here.
/// Composite schemas currently enforce the `required` clauses of `anyOf`
/// branches; `$ref`, `allOf`, `oneOf`, `if/then` and nested property-type
/// expansion remain a separate contract-hardening step.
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
        JsonElement rootSchema;
        try
        {
            using var schemaDoc = JsonDocument.Parse(schemaJson);
            var root = schemaDoc.RootElement;
            rootSchema = root.Clone();
            if (root.TryGetProperty("additionalProperties", out var open) &&
                open.ValueKind == JsonValueKind.True)
            {
                throw new InvalidOperationException("工具 Schema 开放了 additionalProperties，已拒绝调用");
            }
            if (!root.TryGetProperty("properties", out var properties) ||
                properties.ValueKind != JsonValueKind.Object)
            {
                var passthrough = JsonNode.Parse(args.GetRawText()) as JsonObject ?? new JsonObject();
                ValidateRequired(rootSchema, passthrough);
                ValidateAnyOf(rootSchema, passthrough);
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

        ValidateRequired(rootSchema, kept);
        ValidateAnyOf(rootSchema, kept);
        var result = JsonSerializer.SerializeToElement(kept);
        return new FilteredArguments(result, dropped);
    }

    private static void ValidateAnyOf(JsonElement schema, JsonObject arguments)
    {
        if (!schema.TryGetProperty("anyOf", out var anyOf) ||
            anyOf.ValueKind != JsonValueKind.Array)
            return;

        var branches = anyOf.EnumerateArray().ToList();
        if (branches.Count == 0)
            throw new InvalidOperationException("工具 Schema 的 anyOf 为空，已拒绝调用");

        foreach (var branch in branches)
        {
            if (MatchesRequiredClause(branch, arguments))
                return;
        }

        throw new InvalidOperationException("参数不满足 Schema 的 anyOf 组合约束");
    }

    private static bool MatchesRequiredClause(JsonElement branch, JsonObject arguments)
    {
        if (branch.ValueKind != JsonValueKind.Object)
            return false;
        if (!branch.TryGetProperty("required", out var required) ||
            required.ValueKind != JsonValueKind.Array)
            return true;

        foreach (var requiredName in required.EnumerateArray())
        {
            if (requiredName.ValueKind != JsonValueKind.String) continue;
            var name = requiredName.GetString()!;
            if (!arguments.Any(p => string.Equals(p.Key, name, StringComparison.OrdinalIgnoreCase)))
                return false;
        }

        return true;
    }

    private static void ValidateRequired(JsonElement schema, JsonObject arguments)
    {
        if (!schema.TryGetProperty("required", out var requiredElement) ||
            requiredElement.ValueKind != JsonValueKind.Array)
            return;

        foreach (var requiredName in requiredElement.EnumerateArray())
        {
            if (requiredName.ValueKind != JsonValueKind.String) continue;
            var name = requiredName.GetString()!;
            if (!arguments.Any(p => string.Equals(p.Key, name, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException($"缺少必填参数 \"{name}\"");
        }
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

        if (value.ValueKind == JsonValueKind.Number)
        {
            if (schema.TryGetProperty("minimum", out var minimum) && minimum.ValueKind == JsonValueKind.Number &&
                value.GetDouble() < minimum.GetDouble())
                throw new InvalidOperationException($"参数 \"{name}\" 小于允许的最小值");
            if (schema.TryGetProperty("maximum", out var maximum) && maximum.ValueKind == JsonValueKind.Number &&
                value.GetDouble() > maximum.GetDouble())
                throw new InvalidOperationException($"参数 \"{name}\" 大于允许的最大值");
            if (schema.TryGetProperty("exclusiveMinimum", out var exclusiveMinimum) && exclusiveMinimum.ValueKind == JsonValueKind.Number &&
                value.GetDouble() <= exclusiveMinimum.GetDouble())
                throw new InvalidOperationException($"参数 \"{name}\" 必须大于允许的最小值");
            if (schema.TryGetProperty("exclusiveMaximum", out var exclusiveMaximum) && exclusiveMaximum.ValueKind == JsonValueKind.Number &&
                value.GetDouble() >= exclusiveMaximum.GetDouble())
                throw new InvalidOperationException($"参数 \"{name}\" 必须小于允许的最大值");
        }

        if (value.ValueKind == JsonValueKind.String)
        {
            var text = value.GetString() ?? "";
            if (schema.TryGetProperty("minLength", out var minLength) && minLength.ValueKind == JsonValueKind.Number &&
                text.Length < minLength.GetInt32())
                throw new InvalidOperationException($"参数 \"{name}\" 长度小于允许的最小值");
            if (schema.TryGetProperty("maxLength", out var maxLength) && maxLength.ValueKind == JsonValueKind.Number &&
                text.Length > maxLength.GetInt32())
                throw new InvalidOperationException($"参数 \"{name}\" 长度大于允许的最大值");
        }

        if (value.ValueKind == JsonValueKind.Array)
        {
            var length = value.GetArrayLength();
            if (schema.TryGetProperty("minItems", out var minItems) && minItems.ValueKind == JsonValueKind.Number &&
                length < minItems.GetInt32())
                throw new InvalidOperationException($"参数 \"{name}\" 少于允许的最小项数");
            if (schema.TryGetProperty("maxItems", out var maxItems) && maxItems.ValueKind == JsonValueKind.Number &&
                length > maxItems.GetInt32())
                throw new InvalidOperationException($"参数 \"{name}\" 多于允许的最大项数");
        }

        if (schema.TryGetProperty("required", out var requiredElement) &&
            value.ValueKind == JsonValueKind.Object &&
            requiredElement.ValueKind == JsonValueKind.Array)
        {
            foreach (var requiredName in requiredElement.EnumerateArray())
            {
                if (requiredName.ValueKind != JsonValueKind.String) continue;
                var nestedName = requiredName.GetString()!;
                if (!value.EnumerateObject().Any(p => string.Equals(p.Name, nestedName, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidOperationException($"参数 \"{name}\" 缺少必填字段 \"{nestedName}\"");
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
