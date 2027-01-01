using System;
using System.IO;
using System.Text.Json;

namespace VioletToolBox.Core.Host;

/// <summary>
/// Reads the runtime version from the single Version.json shipped next to the
/// executable. MCP and the upgrade diagnostic both use this value instead of
/// keeping their own copies.
/// </summary>
public static class BuildInfo
{
    public static string Version { get; } = ReadVersion();

    private static string ReadVersion()
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "Version.json");
            if (!File.Exists(path)) return "0.0.0";

            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var version = doc.RootElement.TryGetProperty("version", out var value) &&
                          value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;

            return string.IsNullOrWhiteSpace(version) ? "0.0.0" : version.Trim();
        }
        catch
        {
            return "0.0.0";
        }
    }
}
