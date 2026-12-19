using System.Text.Json;

namespace WpfApp1.MCP;

/// <summary>
/// Parses a static JSON schema string into an independent <see cref="JsonElement"/>.
/// The returned value owns its memory and stays valid after the temporary
/// <see cref="JsonDocument"/> is disposed.
/// </summary>
internal static class McpSchemaElement
{
    public static JsonElement Parse(string schemaJson)
    {
        using var document = JsonDocument.Parse(schemaJson);
        return document.RootElement.Clone();
    }
}
