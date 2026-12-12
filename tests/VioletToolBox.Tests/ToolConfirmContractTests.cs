using System.Linq;
using System.Text.Json;
using WpfApp1.MCP;
using Xunit;

namespace VioletToolBox.Tests;

/// <summary>
/// Contract between the destructive-tool registry, the schema confirm word and the
/// catalog hint shown to MCP clients. Tools backed by a fixed backend RequireConfirm
/// word carry a schema <c>const</c>; dynamic-word tools expose their description as a
/// readable hint instead of null.
/// </summary>
public sealed class ToolConfirmContractTests
{
    private static readonly IReadOnlyDictionary<string, string> FixedConfirmWords =
        new Dictionary<string, string>
        {
            ["edl_flash_partitions"] = "FLASH-BOOT",
            ["edl_erase_partitions"] = "ERASE",
            ["edl_flash_rom"] = "FLASH-ROM",
            ["edl_factory_reset"] = "RESET",
            ["edl_force_oem"] = "CONFIRM-UNLOCK",
            ["ouga_flash_start"] = "OUGA-FLASH",
            ["downgrade_run"] = "DOWNGRADE",
            ["module_hidden_root"] = "HIDDEN-ROOT",
            ["module_install_detect_apps"] = "INSTALL-DETECT",
            ["module_install"] = "MODULE-INSTALL",
            ["contacts_export_vcf"] = "CONTACTS-EXPORT",
            ["transfer_push"] = "ADB-TRANSFER",
            ["fs_create"] = "ADB-TRANSFER",
            ["fs_delete"] = "FS-DELETE",
            ["app_root_install"] = "INSTALL-ROOT",
            ["basic_switch_mtp"] = "BASIC-USB-CONFIG",
            ["basic_force_usb_settings"] = "BASIC-USB-CONFIG",
            ["basic_enable_diag_port"] = "BASIC-USB-CONFIG",
        };

    [Fact]
    public void FixedConfirmWordsMatchCatalogHint()
    {
        var catalog = ToolCatalogView.Build().ToDictionary(e => e.Name);
        foreach (var (toolName, word) in FixedConfirmWords)
        {
            Assert.True(catalog.TryGetValue(toolName, out var entry), $"Missing catalog entry {toolName}");
            Assert.Equal(word, entry!.Confirm);
        }
    }

    [Fact]
    public void DestructiveToolsWithConfirmPropertyExposeNonEmptyHint()
    {
        var catalog = ToolCatalogView.Build().ToDictionary(e => e.Name);
        foreach (var tool in ToolRegistry.Tools.Where(t => t.Destructive))
        {
            if (!SchemaDeclaresConfirm(tool.InputSchema)) continue;
            Assert.True(catalog.TryGetValue(tool.Name, out var entry), $"Missing catalog entry {tool.Name}");
            Assert.False(string.IsNullOrWhiteSpace(entry!.Confirm), $"{tool.Name} confirm hint is empty");
        }
    }

    [Fact]
    public void CatalogHintMatchesSchemaConstWhenPresent()
    {
        var catalog = ToolCatalogView.Build().ToDictionary(e => e.Name);
        foreach (var tool in ToolRegistry.Tools)
        {
            if (!TryGetSchemaConst(tool.InputSchema, out var expected)) continue;
            Assert.Equal(expected, catalog[tool.Name].Confirm);
        }
    }

    [Fact]
    public void EverySchemaConstIsCoveredByFixedWordMap()
    {
        var knownWords = new HashSet<string>(FixedConfirmWords.Values, StringComparer.Ordinal);
        foreach (var tool in ToolRegistry.Tools)
        {
            if (!TryGetSchemaConst(tool.InputSchema, out var constWord) || constWord is null) continue;
            Assert.Contains(constWord, knownWords);
        }
    }

    private static bool SchemaDeclaresConfirm(string schemaJson)
    {
        using var doc = JsonDocument.Parse(schemaJson);
        return doc.RootElement.TryGetProperty("properties", out var properties) &&
               properties.ValueKind == JsonValueKind.Object &&
               properties.TryGetProperty("confirm", out var confirm) &&
               confirm.ValueKind == JsonValueKind.Object;
    }

    private static bool TryGetSchemaConst(string schemaJson, out string? constValue)
    {
        constValue = null;
        using var doc = JsonDocument.Parse(schemaJson);
        if (!doc.RootElement.TryGetProperty("properties", out var properties) ||
            properties.ValueKind != JsonValueKind.Object)
            return false;
        if (!properties.TryGetProperty("confirm", out var confirm) ||
            confirm.ValueKind != JsonValueKind.Object)
            return false;
        if (confirm.TryGetProperty("const", out var constElement) &&
            constElement.ValueKind == JsonValueKind.String)
        {
            constValue = constElement.GetString();
            return true;
        }
        return false;
    }
}
