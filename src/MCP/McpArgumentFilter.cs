using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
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
/// bounds, string/array lengths, nested required fields, nested object
/// properties and array item contracts are validated here. Parsed schemas are
/// cached because the registry is static and tool calls are frequent.
/// Composite schemas currently enforce the `required` clauses of `anyOf`
/// branches; `$ref`, `allOf`, `oneOf` and `if/then` remain a separate
/// contract-hardening step.
/// </summary>
internal static class McpArgumentFilter
{
    // The tool registry ships a fixed set of schemas; the cap keeps ad-hoc
    // schemas supplied by tests or future dynamic tools from growing unbounded.
    private const int MaxCachedSchemas = 512;

    private static readonly ConcurrentDictionary<string, CompiledSchema> SchemaCache = new(StringComparer.Ordinal);

    private sealed class CompiledSchema
    {
        public CompiledSchema(
            JsonElement rootSchema,
            Dictionary<string, string>? canonicalByAlias,
            Dictionary<string, JsonElement>? propertySchemas)
        {
            RootSchema = rootSchema;
            CanonicalByAlias = canonicalByAlias;
            PropertySchemas = propertySchemas;
        }

        public JsonElement RootSchema { get; }
        public Dictionary<string, string>? CanonicalByAlias { get; }
        public Dictionary<string, JsonElement>? PropertySchemas { get; }
    }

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

        var schema = GetCompiledSchema(schemaJson);
        var rootSchema = schema.RootSchema;

        if (schema.CanonicalByAlias is null || schema.PropertySchemas is null)
        {
            var names = new HashSet<string>(
                args.EnumerateObject().Select(p => p.Name),
                StringComparer.OrdinalIgnoreCase);
            ValidateRequired(rootSchema, names);
            ValidateAnyOf(rootSchema, names);
            return new FilteredArguments(args, Array.Empty<string>());
        }

        var kept = new List<KeyValuePair<string, JsonElement>>();
        var keptKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var dropped = new List<string>();
        foreach (var property in args.EnumerateObject())
        {
            if (schema.CanonicalByAlias.TryGetValue(property.Name, out var canonical))
            {
                if (!keptKeys.Add(canonical))
                {
                    // A second case-variant of the same canonical key conflicts with the
                    // first occurrence; report it instead of dropping it silently.
                    dropped.Add($"{property.Name}<duplicate:{canonical}>");
                }
                else
                {
                    var keptValue = property.Value;
                    if (schema.PropertySchemas.TryGetValue(property.Name, out var propSchema))
                    {
                        ValidateProperty(property.Name, property.Value, propSchema);
                        keptValue = SanitizeValue(property.Name, property.Value, propSchema, dropped);
                    }
                    kept.Add(new KeyValuePair<string, JsonElement>(canonical, keptValue));
                }
            }
            else
            {
                dropped.Add(property.Name);
            }
        }

        ValidateRequired(rootSchema, keptKeys);
        ValidateAnyOf(rootSchema, keptKeys);
        var result = WriteFilteredObject(kept);
        return new FilteredArguments(result, dropped);
    }

    private static CompiledSchema GetCompiledSchema(string schemaJson)
    {
        if (SchemaCache.TryGetValue(schemaJson, out var cached))
        {
            return cached;
        }

        var compiled = CompileSchema(schemaJson);
        if (SchemaCache.Count < MaxCachedSchemas)
        {
            SchemaCache.TryAdd(schemaJson, compiled);
        }
        return compiled;
    }

    private static CompiledSchema CompileSchema(string schemaJson)
    {
        try
        {
            using var schemaDoc = JsonDocument.Parse(schemaJson);
            var root = schemaDoc.RootElement;
            var rootSchema = root.Clone();
            if (root.TryGetProperty("additionalProperties", out var open) &&
                open.ValueKind == JsonValueKind.True)
            {
                throw new InvalidOperationException("工具 Schema 开放了 additionalProperties，已拒绝调用");
            }
            if (!root.TryGetProperty("properties", out var properties) ||
                properties.ValueKind != JsonValueKind.Object)
            {
                return new CompiledSchema(rootSchema, null, null);
            }

            var canonicalByAlias = properties.EnumerateObject()
                .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().Name, StringComparer.OrdinalIgnoreCase);
            var propertySchemas = properties.EnumerateObject()
                .ToDictionary(p => p.Name, p => p.Value.Clone(), StringComparer.OrdinalIgnoreCase);
            return new CompiledSchema(rootSchema, canonicalByAlias, propertySchemas);
        }
        catch (InvalidOperationException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"工具输入 Schema 无效，已拒绝调用：{ex.Message}");
        }
    }

    /// <summary>
    /// Writes the kept properties straight from the caller's elements into one JSON
    /// object, avoiding an intermediate JsonNode tree and the extra re-parse it costs.
    /// </summary>

    /// <summary>
    /// Recursively drops undeclared keys from nested objects/array items that have an
    /// explicit schema `properties` map. Free-form objects (no `properties`, used by the
    /// legacy nested `options` bag) are passed through unchanged. Dropped paths are
    /// recorded as "parent.child" entries in <paramref name="dropped"/>.
    /// </summary>
    private static JsonElement SanitizeValue(
        string path, JsonElement value, JsonElement schema, List<string> dropped)
    {
        if (value.ValueKind == JsonValueKind.Array &&
            schema.TryGetProperty("items", out var itemSchema) &&
            itemSchema.ValueKind == JsonValueKind.Object)
        {
            var changed = false;
            var items = new List<JsonElement>();
            var index = 0;
            foreach (var item in value.EnumerateArray())
            {
                var sanitized = SanitizeValue($"{path}[{index}]", item, itemSchema, dropped);
                if (sanitized.ValueKind != item.ValueKind || !sanitized.GetRawText().Equals(item.GetRawText(), StringComparison.Ordinal))
                    changed = true;
                items.Add(sanitized);
                index++;
            }
            if (!changed) return value;
            var buffer = new ArrayBufferWriter<byte>();
            using (var writer = new Utf8JsonWriter(buffer))
            {
                writer.WriteStartArray();
                foreach (var item in items) item.WriteTo(writer);
                writer.WriteEndArray();
            }
            using var doc = JsonDocument.Parse(buffer.WrittenMemory);
            return doc.RootElement.Clone();
        }

        if (value.ValueKind != JsonValueKind.Object ||
            !schema.TryGetProperty("properties", out var nestedProperties) ||
            nestedProperties.ValueKind != JsonValueKind.Object)
            return value;

        var canonicalByAlias = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var schemas = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        foreach (var declared in nestedProperties.EnumerateObject())
        {
            canonicalByAlias[declared.Name] = declared.Name;
            schemas[declared.Name] = declared.Value;
        }

        var kept = new List<KeyValuePair<string, JsonElement>>();
        var keptKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var member in value.EnumerateObject())
        {
            if (!canonicalByAlias.TryGetValue(member.Name, out var canonical))
            {
                dropped.Add($"{path}.{member.Name}");
                continue;
            }
            if (!keptKeys.Add(canonical))
            {
                dropped.Add($"{path}.{member.Name}<duplicate:{canonical}>");
                continue;
            }
            var sanitized = schemas.TryGetValue(member.Name, out var memberSchema)
                ? SanitizeValue($"{path}.{canonical}", member.Value, memberSchema, dropped)
                : member.Value;
            kept.Add(new KeyValuePair<string, JsonElement>(member.Name, sanitized));
        }
        return WriteFilteredObject(kept);
    }

    private static JsonElement WriteFilteredObject(List<KeyValuePair<string, JsonElement>> kept)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            foreach (var entry in kept)
            {
                writer.WritePropertyName(entry.Key);
                entry.Value.WriteTo(writer);
            }
            writer.WriteEndObject();
        }

        using var doc = JsonDocument.Parse(buffer.WrittenMemory);
        return doc.RootElement.Clone();
    }

    private static void ValidateAnyOf(JsonElement schema, HashSet<string> keys)
    {
        if (!schema.TryGetProperty("anyOf", out var anyOf) ||
            anyOf.ValueKind != JsonValueKind.Array)
            return;

        var branches = anyOf.EnumerateArray().ToList();
        if (branches.Count == 0)
            throw new InvalidOperationException("工具 Schema 的 anyOf 为空，已拒绝调用");

        foreach (var branch in branches)
        {
            if (MatchesRequiredClause(branch, keys))
                return;
        }

        throw new InvalidOperationException("参数不满足 Schema 的 anyOf 组合约束");
    }

    private static bool MatchesRequiredClause(JsonElement branch, HashSet<string> keys)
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
            if (!keys.Contains(name))
                return false;
        }

        return true;
    }

    private static void ValidateRequired(JsonElement schema, HashSet<string> keys)
    {
        if (!schema.TryGetProperty("required", out var requiredElement) ||
            requiredElement.ValueKind != JsonValueKind.Array)
            return;

        foreach (var requiredName in requiredElement.EnumerateArray())
        {
            if (requiredName.ValueKind != JsonValueKind.String) continue;
            var name = requiredName.GetString()!;
            if (!keys.Contains(name))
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

        if (value.ValueKind == JsonValueKind.Object &&
            schema.TryGetProperty("properties", out var nestedProperties) &&
            nestedProperties.ValueKind == JsonValueKind.Object)
        {
            ValidateNestedProperties(name, value, nestedProperties);
        }
    }

    private static void ValidateNestedProperties(string parentName, JsonElement value, JsonElement declaredProperties)
    {
        foreach (var member in value.EnumerateObject())
        {
            foreach (var declared in declaredProperties.EnumerateObject())
            {
                if (!string.Equals(declared.Name, member.Name, StringComparison.OrdinalIgnoreCase))
                    continue;
                ValidateProperty($"{parentName}.{declared.Name}", member.Value, declared.Value);
                break;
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
