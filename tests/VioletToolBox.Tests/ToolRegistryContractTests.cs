using System;
using System.Linq;
using System.Text.Json;
using WpfApp1.MCP;
using Xunit;

namespace VioletToolBox.Tests;

public sealed class ToolRegistryContractTests
{
    [Fact]
    public void RegistryExposesExpectedToolCount()
    {
        Assert.Equal(96, ToolRegistry.Tools.Count);
    }

    [Fact]
    public void EveryToolSchemaIsValidJson()
    {
        foreach (var tool in ToolRegistry.Tools)
        {
            using var doc = JsonDocument.Parse(tool.InputSchema);
            Assert.Equal("object", doc.RootElement.GetProperty("type").GetString());
        }
    }

    [Theory]
    [InlineData("edl_backup_partitions")]
    [InlineData("edl_flash_partitions")]
    [InlineData("edl_erase_partitions")]
    [InlineData("edl_flash_rom")]
    public void EdlPartitionToolsRequireLunAndLbaFields(string toolName)
    {
        var tool = ToolRegistry.Tools.Single(t => t.Name == toolName);
        using var doc = JsonDocument.Parse(tool.InputSchema);
        var partitions = doc.RootElement.GetProperty("properties").GetProperty("partitions");
        var items = partitions.GetProperty("items");
        var properties = items.GetProperty("properties");
        var required = items.GetProperty("required").EnumerateArray().Select(x => x.GetString()).ToArray();

        Assert.True(properties.TryGetProperty("lun", out _));
        Assert.Contains("name", required);
        Assert.Contains("lun", required);
        Assert.Contains("start", required);
        Assert.Contains("end", required);
        Assert.Contains("size", required);
    }

    [Theory]
    [InlineData("edl_flash_partitions")]
    [InlineData("edl_flash_rom")]
    public void EdlFlashToolsRequireFile(string toolName)
    {
        var tool = ToolRegistry.Tools.Single(t => t.Name == toolName);
        using var doc = JsonDocument.Parse(tool.InputSchema);
        var required = doc.RootElement.GetProperty("properties")
            .GetProperty("partitions").GetProperty("items")
            .GetProperty("required").EnumerateArray().Select(x => x.GetString()).ToArray();
        Assert.Contains("file", required);
    }

    [Fact]
    public void LegacyFlashSelectedToolNameIsNotRegistered()
    {
        Assert.DoesNotContain(ToolRegistry.Tools, t => t.Name == "edl_flash_selected");
    }

    // ─────────────────────────────────────────────────────────────────────
    // Handler contract audit (second round).
    //
    // The map below records the TOP-LEVEL argument keys each registered tool's
    // bridge handler actually reads. Provenance:
    //   dispatch : src/WebUIWindow.xaml.cs -> InvokeBridgeAsync switch
    //   handlers : src/Bridge/WebUIBridge.*.cs (Str / Bool / Int / Long /
    //              BoolArgOrOptions / TryGetProperty array and scalar reads)
    //
    // This table is the regression gate: every listed key must appear in the
    // tool's schema `properties`; otherwise McpHost.FilterArguments drops it
    // before the handler runs and the parameter is silently lost.
    //
    // Deliberately omitted:
    //  - Keys a shared handler parses but never consumes for this endpoint
    //    (`series` in RomCatalogAsync for the series-only endpoints;
    //    `destDir` in transfer.push, `local` in transfer.pull).
    //  - Nested array element fields (partitions[].name/lun/...), validated
    //    by the bridge against the partition item schema.
    //  - Nested `options` object keys: see NestedOptionKeys below.
    //
    // Note: the `violet_get_events` meta tool is registered directly in
    // McpHost (not in ToolRegistry.Tools) and is out of this table's scope.
    private static readonly IReadOnlyDictionary<string, string[]> HandlerReadKeys =
        new Dictionary<string, string[]>
        {
            ["device_status"] = Array.Empty<string>(),
            ["device_reboot"] = new[] { "mode" },
            ["device_list"] = Array.Empty<string>(),
            ["notice_fetch"] = Array.Empty<string>(),
            ["downgrade_package_metadata"] = new[] { "url" },
            ["tool_paths"] = Array.Empty<string>(),
            ["open_external_url"] = new[] { "url" },
            ["exec_command"] = new[] { "cmd", "args", "cwd", "confirm" },
            ["rom_list_series"] = new[] { "packageType", "brand" },
            ["rom_list_devices"] = new[] { "packageType", "brand", "series" },
            ["rom_list_versions"] = new[] { "packageType", "brand", "series", "device" },
            ["rom_get_download_link"] = new[] { "packageType", "brand", "series", "device", "version" },
            ["rom_lenovo_query"] = new[] { "sn", "mtm" },
            ["rom_launch_downloader"] = new[] { "name" },
            ["rom_lenovo_presets"] = Array.Empty<string>(),
            ["rom_repair_network"] = new[] { "confirm" },
            ["repair_list_series"] = new[] { "brand" },
            ["repair_list_devices"] = new[] { "brand", "series" },
            ["repair_run"] = new[] { "brand", "series", "device", "outDir", "confirm" },
            ["repair_stop"] = Array.Empty<string>(),
            ["repair_confirm"] = new[] { "requestId", "allow" },
            ["patch_schemes"] = Array.Empty<string>(),
            ["patch_plan_offline"] = new[] { "sourceImage", "scheme", "kmi" },
            ["patch_auto_root_probe"] = Array.Empty<string>(),
            ["root_detect_manager"] = Array.Empty<string>(),
            ["avb_analyze"] = new[] { "input" },
            ["download_engine_status"] = Array.Empty<string>(),
            ["download_start"] = new[] { "url", "outputDir", "split", "headers", "sha256", "maxBytes" },
            ["download_pause"] = Array.Empty<string>(),
            ["download_zone_list"] = new[] { "category" },
            ["download_zone_launch"] = new[] { "name" },
            ["mirror_start"] = new[]
            {
                "serial", "bitrateMbps", "maxFps", "maxSize", "windowWidth", "windowHeight",
                "clipboardSync", "stayAwake", "fullscreen", "topmost", "captureOrientation"
            },
            ["mirror_stop"] = Array.Empty<string>(),
            ["mirror_screenshot"] = new[] { "serial" },
            ["edl_detect"] = Array.Empty<string>(),
            ["edl_enter_firehose"] = new[] { "port", "devprg", "digest", "sig", "storage", "requireDigest", "verify" },
            ["edl_parse_xml"] = new[] { "file", "path", "paths" },
            ["edl_read_partition_table"] = new[] { "port", "storage" },
            ["edl_backup_partitions"] = new[] { "port", "partitions", "destDir", "exportXml", "storage" },
            ["edl_flash_partitions"] = new[]
            {
                "port", "partitions", "imagesPath", "protectLun5", "autoReboot", "options", "storage", "confirm"
            },
            ["edl_erase_partitions"] = new[] { "port", "partitions", "confirm", "storage" },
            ["edl_flash_rom"] = new[]
            {
                "devprg", "digest", "sig", "port", "partitions", "protectLun5", "skipPatch", "autoReboot",
                "requireDigest", "verify", "options", "xmls", "imagesPath", "expectedProduct", "storage", "confirm"
            },
            ["edl_stop"] = Array.Empty<string>(),
            ["edl_factory_reset"] = new[] { "port", "storage", "confirm" },
            ["edl_backup_gpt"] = new[] { "port", "storage", "destDir" },
            ["edl_backup_modem_fingerprint"] = new[] { "port", "storage", "destDir" },
            ["edl_force_oem"] = new[] { "port", "storage", "confirm" },
            ["edl_format_lun"] = new[] { "port", "storage", "lun", "confirm" },
            ["edl_ocdt_analyze"] = new[] { "input", "file" },
            ["edl_ocdt_generate"] = new[] { "projId", "size", "variant", "strId", "osigFile", "destDir" },
            ["edl_export_logs"] = new[] { "destDir" },
            ["twrp_read_table"] = Array.Empty<string>(),
            ["twrp_backup_partition"] = new[] { "partition", "destDir" },
            ["twrp_write_partition"] = new[] { "partition", "file", "confirm" },
            ["twrp_erase_partition"] = new[] { "partition", "confirm" },
            ["vf_load_rom_folder"] = new[] { "dir" },
            ["vf_load_rom_file"] = new[] { "file" },
            ["vf_parse_script"] = new[] { "file", "slotA" },
            ["ouga_detect"] = Array.Empty<string>(),
            ["ouga_load_image_folder"] = new[] { "dir" },
            ["ouga_load_aftersales_folder"] = new[] { "dir" },
            ["ouga_unpack_payload"] = new[] { "payload", "scheme" },
            ["ouga_flash_start"] = new[]
            {
                "mode", "dir", "clearData", "autoReboot", "fbdMode", "partitionTableValidation",
                "autoBrickRecovery", "aftersalesMode", "expectedProduct", "partitions", "confirm"
            },
            ["ouga_cancel"] = Array.Empty<string>(),
            ["ouga_arb_check"] = new[] { "mode", "image" },
            ["downgrade_cancel"] = Array.Empty<string>(),
            ["downgrade_run"] = new[]
            {
                "port", "pkgIndex", "downloadDir", "queryOnly", "pushOnlyFile", "apkPath",
                "installApkBeforeQuery", "confirm"
            },
            ["payload_parse"] = new[] { "input" },
            ["payload_extract"] = new[] { "input", "outDir", "names" },
            ["payload_cancel"] = Array.Empty<string>(),
            ["module_hidden_root"] = new[] { "zipPath", "schemes", "extraLsp", "rescueModule", "confirm" },
            ["module_download_package"] = Array.Empty<string>(),
            ["module_install_detect_apps"] = new[] { "apps", "confirm" },
            ["module_install"] = new[] { "files", "confirm" },
            ["module_cancel"] = Array.Empty<string>(),
            ["contacts_export_vcf"] = new[] { "savePath", "confirm" },
            ["transfer_push"] = new[] { "local", "remote", "confirm" },
            ["transfer_pull"] = new[] { "remote", "destDir" },
            ["fs_root_probe"] = Array.Empty<string>(),
            ["fs_list"] = new[] { "path", "root" },
            ["fs_create"] = new[] { "parent", "name", "kind", "root", "confirm" },
            ["fs_delete"] = new[] { "parent", "name", "recursive", "root", "confirm" },
            ["fs_preview"] = new[] { "path" },
            ["app_resolve_names"] = new[] { "packages" },
            ["app_root_install"] = new[] { "apk", "confirm" },
            ["basic_adb_exec"] = new[] { "command", "root", "confirm" },
            ["basic_fix_adb"] = Array.Empty<string>(),
            ["basic_switch_mtp"] = new[] { "confirm" },
            ["basic_force_usb_settings"] = new[] { "confirm" },
            ["basic_read_ddr"] = Array.Empty<string>(),
            ["basic_read_partition"] = new[] { "partition", "destDir" },
            ["basic_backup_gpt"] = new[] { "destDir" },
            ["basic_xiaomi_flash"] = new[] { "dir", "expectedProduct", "clearData", "lockBl", "confirm" },
            ["basic_enable_diag_port"] = new[] { "confirm" },
            ["basic_stop"] = Array.Empty<string>(),
            ["ouga_extract_partition"] = new[] { "source", "outDir", "scheme", "sha256" }
        };

    // Nested boolean keys read through BoolArgOrOptions: the handler first
    // checks the top-level key, then falls back to the same key inside the
    // `options` object. The `options` property is a free-form object in the
    // schema; these nested names are recorded to keep that fallback contract.
    private static readonly IReadOnlyDictionary<string, string[]> NestedOptionKeys =
        new Dictionary<string, string[]>
        {
            ["edl_flash_partitions"] = new[] { "protectLun5", "autoReboot", "formatDataAfter" },
            ["edl_flash_rom"] = new[] { "protectLun5", "skipPatch", "autoReboot" }
        };

    [Fact]
    public void EverySchemaIsObjectWithClosedAdditionalProperties()
    {
        foreach (var tool in ToolRegistry.Tools)
        {
            using var doc = JsonDocument.Parse(tool.InputSchema);
            var root = doc.RootElement;

            Assert.Equal("object", root.GetProperty("type").GetString());
            Assert.True(root.TryGetProperty("properties", out var properties) &&
                        properties.ValueKind == JsonValueKind.Object);
            Assert.True(root.TryGetProperty("additionalProperties", out var closed) &&
                        closed.ValueKind == JsonValueKind.False);
        }
    }

    [Fact]
    public void AuditTableCoversEveryRegisteredTool()
    {
        var registered = ToolRegistry.Tools.Select(t => t.Name)
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToArray();
        var audited = HandlerReadKeys.Keys
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(registered, audited);
    }

    [Fact]
    public void EveryHandlerReadKeyIsDeclaredInSchema()
    {
        foreach (var tool in ToolRegistry.Tools)
        {
            using var doc = JsonDocument.Parse(tool.InputSchema);
            var declared = doc.RootElement.GetProperty("properties").EnumerateObject()
                .Select(p => p.Name)
                .ToHashSet(StringComparer.Ordinal);

            Assert.True(HandlerReadKeys.TryGetValue(tool.Name, out var readKeys),
                $"No audit row for registered tool '{tool.Name}'.");
            foreach (var key in readKeys!)
            {
                Assert.Contains(key, declared);
            }
        }
    }

    [Fact]
    public void RequiredKeysAreDeclaredInProperties()
    {
        foreach (var tool in ToolRegistry.Tools)
        {
            using var doc = JsonDocument.Parse(tool.InputSchema);
            var root = doc.RootElement;
            if (!root.TryGetProperty("required", out var required)) continue;

            var declared = root.GetProperty("properties").EnumerateObject()
                .Select(p => p.Name)
                .ToHashSet(StringComparer.Ordinal);
            foreach (var key in required.EnumerateArray().Select(x => x.GetString()!))
            {
                Assert.Contains(key, declared);
            }
        }
    }

    [Fact]
    public void OptionsPropertyIsDeclaredAsObject()
    {
        foreach (var toolName in NestedOptionKeys.Keys)
        {
            var tool = ToolRegistry.Tools.Single(t => t.Name == toolName);
            using var doc = JsonDocument.Parse(tool.InputSchema);
            var options = doc.RootElement.GetProperty("properties").GetProperty("options");
            Assert.Equal("object", options.GetProperty("type").GetString());
        }
    }

    [Fact]
    public void EveryDeclaredPropertyDeclaresAType()
    {
        foreach (var tool in ToolRegistry.Tools)
        {
            using var doc = JsonDocument.Parse(tool.InputSchema);
            var properties = doc.RootElement.GetProperty("properties");
            foreach (var property in properties.EnumerateObject())
            {
                Assert.True(property.Value.TryGetProperty("type", out var type),
                    $"Tool '{tool.Name}' property '{property.Name}' has no declared type.");
                Assert.NotEqual(JsonValueKind.Undefined, type.ValueKind);
            }
        }
    }

    [Fact]
    public void ConfirmPropertyCarriesDescriptionWhenPresent()
    {
        foreach (var tool in ToolRegistry.Tools)
        {
            using var doc = JsonDocument.Parse(tool.InputSchema);
            var properties = doc.RootElement.GetProperty("properties");
            if (!properties.TryGetProperty("confirm", out var confirm) ||
                confirm.ValueKind != JsonValueKind.Object)
                continue;

            Assert.True(confirm.TryGetProperty("description", out var description) &&
                        description.ValueKind == JsonValueKind.String &&
                        !string.IsNullOrWhiteSpace(description.GetString()),
                $"Tool '{tool.Name}' confirm property has no readable description.");
        }
    }

    [Fact]
    public void AvbAnalyze_IsRegistered_ReadOnly()
    {
        var tool = ToolRegistry.Tools.FirstOrDefault(t => t.Name == "avb_analyze");
        Assert.NotNull(tool);
        Assert.Equal("avb.analyze", tool!.BridgeMethod);
        Assert.False(tool.Destructive);
    }

    [Fact]
    public void AvbSign_IsNotRegistered_InMcp()
    {
        Assert.DoesNotContain(ToolRegistry.Tools, t =>
            t.Name == "avb_sign" || t.BridgeMethod == "avb.sign");
    }
}
