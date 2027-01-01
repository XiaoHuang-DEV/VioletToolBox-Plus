using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using WpfApp1.MCP;
using Xunit;

using VioletToolBox.Bridge;
namespace VioletToolBox.Tests;

public sealed class ToolRegistryContractTests
{
    private static readonly string?[] FlashSelectedConfirmWords = { "FLASH-BOOT", "FLASH-BOOT+ERASE" };
    private static readonly string?[] AbSlotValues = { "a", "b" };
    private static readonly string?[] XmlItemTypes = { "string", "object" };
    private static readonly string?[] AdbFastbootModes = { "adb", "fastboot" };
    private static readonly string?[] ReplayRequiredKeys = { "file", "selected", "confirm" };
    private static readonly string?[] ImageBinExtensions = { "img", "bin" };
    private static readonly string[] ExpectedVfTools =
    {
        "vf_backup_batch", "vf_backup_gpt", "vf_detect", "vf_erase_selected",
        "vf_load_rom_file", "vf_load_rom_folder", "vf_parse_script", "vf_read_partitions",
        "vf_read_table", "vf_replay_script", "vf_stop", "vf_write_selected"
    };

    [Fact]
    public void RegistryExposesExpectedToolCount()
    {
        Assert.Equal(148, ToolRegistry.Tools.Count);
    }

    private static readonly string[] UiOnlyBridgeRoutes =
    {
        "device.saveInfo", "file.pick", "file.pickMany", "folder.pick", "mcp.listTools",
        "shell.close", "shell.maximize", "shell.minimize", "shell.openCmd",
        "shell.openDeviceManager", "skill.export"
    };

    [Fact]
    public void EveryBridgeRouteIsExposedOrDeclaredUiOnly()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "VioletToolBox.sln")))
            dir = dir.Parent;
        string root = dir?.FullName ?? throw new DirectoryNotFoundException("repository root not found");
        string windowSource = File.ReadAllText(Path.Combine(root, "src", "Bridge", "WebUIBridge.Device.cs"));
        var routes = System.Text.RegularExpressions.Regex
            .Matches(windowSource, "\"([A-Za-z][A-Za-z0-9]*\\.[A-Za-z0-9.]+)\"\\s*=>")
            .Select(m => m.Groups[1].Value)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToArray();
        var covered = ToolRegistry.Tools.Select(t => t.BridgeMethod)
            .Concat(UiOnlyBridgeRoutes)
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(routes, covered);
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

    [Fact]
    public void DeviceSelectSchemaAcceptsOptionalTransportPool()
    {
        var tool = ToolRegistry.Tools.Single(t => t.Name == "device_select");
        using var doc = JsonDocument.Parse(tool.InputSchema);
        var root = doc.RootElement;
        var properties = root.GetProperty("properties");
        Assert.Equal(AdbFastbootModes,
            properties.GetProperty("transport").GetProperty("enum").EnumerateArray().Select(x => x.GetString()).ToArray());
        var required = root.GetProperty("required").EnumerateArray().Select(x => x.GetString()).ToArray();
        Assert.Equal("serial", Assert.Single(required));
        Assert.False(root.GetProperty("additionalProperties").GetBoolean());
    }

    [Theory]
    [InlineData("edl_backup_partitions")]
    [InlineData("edl_flash_preflight")]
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
    [InlineData("edl_flash_preflight")]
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
    //   dispatch : src/WebUIBridge.xaml.cs -> InvokeBridgeAsync switch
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
            ["device_select"] = new[] { "serial", "transport" },
            ["device_extra_reboot"] = new[] { "mode", "confirm" },
            ["device_switch_slot"] = new[] { "confirm" },
            ["device_wireless_connect"] = new[] { "endpoint" },
            ["notice_fetch"] = Array.Empty<string>(),
            ["downgrade_package_metadata"] = new[] { "url" },
            ["tool_paths"] = Array.Empty<string>(),
            ["tool_statuses"] = Array.Empty<string>(),
            ["tool_install"] = new[] { "name" },
            ["tool_install_cancel"] = Array.Empty<string>(),
            ["open_external_url"] = new[] { "url" },
            ["exec_command"] = new[] { "cmd", "args", "cwd", "confirm" },
            ["rom_list_series"] = new[] { "packageType", "brand" },
            ["rom_list_devices"] = new[] { "packageType", "brand", "series" },
            ["rom_list_versions"] = new[] { "packageType", "brand", "series", "device" },
            ["rom_get_download_link"] = new[] { "packageType", "brand", "series", "device", "version" },
            ["rom_lenovo_query"] = new[] { "sn", "mtm" },
            ["rom_launch_downloader"] = new[] { "name" },
            ["rom_lenovo_presets"] = Array.Empty<string>(),
            ["rom_extract_partition"] = new[] { "packageType", "brand", "series", "device", "version", "partition", "saveDir" },
            ["rom_extract_cancel"] = Array.Empty<string>(),
            ["rom_repair_network"] = new[] { "confirm" },
            ["repair_list_series"] = new[] { "brand" },
            ["repair_list_devices"] = new[] { "brand", "series" },
            ["repair_run"] = new[] { "brand", "series", "device", "outDir", "confirm" },
            ["repair_stop"] = Array.Empty<string>(),
            ["repair_confirm"] = new[] { "requestId", "allow" },
            ["patch_schemes"] = Array.Empty<string>(),
            ["patch_plan_offline"] = new[] { "sourceImage", "scheme", "kmi" },
            ["patch_auto_root_probe"] = Array.Empty<string>(),
            ["patch_offline_run"] = new[] { "sourceImage", "scheme", "kmi" },
            ["patch_auto_root_run"] = new[] { "scheme", "confirm" },
            ["patch_gki_build"] = new[] { "bootImage", "kernel", "outputDir", "patchDtb", "wantInitramfs" },
            ["patch_flash_patched_image"] = new[] { "patchedImage", "partition", "confirm" },
            ["root_detect_manager"] = Array.Empty<string>(),
            ["avb_analyze"] = new[] { "input" },
            ["avb_sign"] = new[]
            {
                "mode", "images", "vbmeta", "vbmeta_system", "boot", "init_boot",
                "useOriginalSalt", "keySelection", "keyFile", "outputDir", "destDir", "confirm"
            },
            ["download_engine_status"] = Array.Empty<string>(),
            ["download_start"] = new[] { "url", "outputDir", "outputPath", "split", "headers", "sha256", "maxBytes" },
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
            ["mirror_key_event"] = new[] { "keycode" },
            ["mirror_auto_reconnect"] = new[] { "enabled", "params" },
            ["mirror_auto_mirror"] = new[] { "enabled", "params" },
            ["edl_detect"] = Array.Empty<string>(),
            ["edl_enter_firehose"] = new[] { "port", "devprg", "digest", "sig", "storage", "requireDigest", "verify" },
            ["edl_parse_xml"] = new[] { "file", "path", "paths" },
            ["edl_read_partition_table"] = new[] { "port", "storage" },
            ["edl_read_version_info"] = new[] { "port", "storage" },
            ["edl_slot_read"] = new[] { "port", "storage" },
            ["edl_backup_partitions"] = new[] { "port", "partitions", "destDir", "exportXml", "storage" },
            ["edl_flash_preflight"] = new[]
            {
                "port", "partitions", "imagesPath", "protectLun5", "autoReboot", "options", "storage", "confirm"
            },
            ["edl_flash_partitions"] = new[]
            {
                "port", "partitions", "imagesPath", "protectLun5", "autoReboot", "expectedProduct",
                "options", "storage", "confirm"
            },
            ["edl_erase_partitions"] = new[] { "port", "partitions", "confirm", "storage" },
            ["edl_flash_rom"] = new[]
            {
                "devprg", "digest", "sig", "port", "partitions", "protectLun5", "skipPatch", "autoReboot",
                "requireDigest", "verify", "options", "xmls", "imagesPath", "expectedProduct", "storage", "confirm"
            },
            ["edl_write_gpt"] = new[] { "port", "xmls", "imagesPath", "storage", "confirm" },
            ["edl_slot_switch"] = new[] { "port", "target", "storage", "confirm" },
            ["edl_stop"] = Array.Empty<string>(),
            ["edl_factory_reset"] = new[] { "port", "storage", "confirm" },
            ["edl_backup_gpt"] = new[] { "port", "storage", "destDir" },
            ["edl_backup_modem_fingerprint"] = new[] { "port", "storage", "destDir" },
            ["edl_force_oem"] = new[] { "port", "storage", "confirm" },
            ["edl_format_lun"] = new[] { "port", "storage", "lun", "confirm" },
            ["edl_reboot_to_edl"] = new[] { "port", "storage" },
            ["edl_reboot_to_recovery"] = new[] { "confirm" },
            ["edl_reboot_to_fastbootd"] = new[] { "confirm" },
            ["edl_cloud_loaders"] = Array.Empty<string>(),
            ["edl_cloud_download"] = new[]
            {
                "displayName", "brandName", "folderName", "downloadUrl", "requiresOplusPackage",
                "sortOrder", "loaderType", "firehoseProfile", "authType"
            },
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
            ["vf_detect"] = Array.Empty<string>(),
            ["vf_read_table"] = new[] { "mode" },
            ["vf_read_partitions"] = new[] { "destDir", "extension", "exportXml", "serial", "partitions" },
            ["vf_backup_gpt"] = new[] { "destDir", "exportXml", "serial" },
            ["vf_write_selected"] = new[] { "mode", "confirm", "serial", "partitions", "reboot" },
            ["vf_erase_selected"] = new[] { "mode", "confirm", "serial", "partitions" },
            ["vf_replay_script"] = new[]
            {
                "file", "slotA", "serial", "skipCrc", "wipeData", "lockBl", "switchSlotA",
                "autoReboot", "selected", "confirm"
            },
            ["vf_backup_batch"] = new[]
            {
                "destDir", "extension", "exportXml", "includeFingerprint", "serial", "partitions"
            },
            ["vf_stop"] = Array.Empty<string>(),
            ["ouga_detect"] = Array.Empty<string>(),
            ["ouga_load_image_folder"] = new[] { "dir" },
            ["ouga_load_aftersales_folder"] = new[] { "dir" },
            ["ouga_unpack_payload"] = new[] { "payload", "scheme" },
            ["ouga_flash_start"] = new[]
            {
                "mode", "dir", "clearData", "autoReboot", "fbdMode", "partitionTableValidation",
                "autoBrickRecovery", "aftersalesMode", "abTargetSlot", "expectedProduct", "partitions", "confirm"
            },
            ["ouga_cancel"] = Array.Empty<string>(),
            ["ouga_arb_check"] = new[] { "mode", "image" },
            ["ouga_fix_fastbootd"] = new[] { "dir", "images", "expectedProduct", "confirm" },
            ["ouga_auto_brick"] = new[] { "brand", "series", "device", "confirm" },
            ["tools_super_merge"] = new[] { "imagesDir", "superDef", "outputDir" },
            ["tools_ofp_extract"] = new[] { "file", "outputDir" },
            ["tools_ops_extract"] = new[] { "file", "outputDir" },
            ["tools_ofp_super_merge"] = new[] { "directory", "output", "segments" },
            ["tools_flash_script"] = new[] { "outputDir", "setActiveSlot", "partitions" },
            ["downgrade_cancel"] = Array.Empty<string>(),
            ["downgrade_run"] = new[]
            {
                "port", "pkgIndex", "downloadDir", "queryOnly", "pushOnlyFile", "apkPath",
                "installApkBeforeQuery", "confirm"
            },
            ["payload_parse"] = new[] { "input" },
            ["payload_extract"] = new[] { "input", "outDir", "names" },
            ["payload_cancel"] = Array.Empty<string>(),
            ["module_hidden_root"] = new[] { "zipPath", "schemes", "extraLsp", "extraSusfs", "rescueModule", "confirm" },
            ["module_download_package"] = Array.Empty<string>(),
            ["module_install_detect_apps"] = new[] { "apps", "confirm" },
            ["module_install"] = new[] { "files", "manager", "confirm" },
            ["module_cancel"] = Array.Empty<string>(),
            ["contacts_export_vcf"] = new[] { "savePath", "confirm" },
            ["transfer_push"] = new[] { "local", "remote", "confirm" },
            ["transfer_pull"] = new[] { "remote", "destDir" },
            ["transfer_push_many"] = new[] { "files", "remoteDir", "confirm" },
            ["transfer_pull_many"] = new[] { "remotes", "destDir" },
            ["transfer_cancel"] = Array.Empty<string>(),
            ["fs_root_probe"] = Array.Empty<string>(),
            ["fs_list"] = new[] { "path", "root" },
            ["fs_create"] = new[] { "parent", "name", "kind", "root", "confirm" },
            ["fs_delete"] = new[] { "parent", "name", "recursive", "root", "confirm" },
            ["fs_preview"] = new[] { "path" },
            ["app_resolve_names"] = new[] { "packages" },
            ["app_root_install"] = new[] { "apk", "confirm" },
            ["app_install_apks"] = new[] { "files", "confirm" },
            ["app_freeze"] = new[] { "packages", "confirm" },
            ["app_unfreeze"] = new[] { "packages", "confirm" },
            ["app_clear_data"] = new[] { "packages", "confirm" },
            ["app_freeze_miui_updater"] = new[] { "confirm" },
            ["app_restore_miui_updater"] = new[] { "confirm" },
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
            ["edl_flash_preflight"] = new[] { "protectLun5", "autoReboot", "formatDataAfter" },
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
    public void AvbSign_IsRegistered_WithConfirmWord()
    {
        var tool = ToolRegistry.Tools.Single(t => t.Name == "avb_sign");
        Assert.Equal("avb.sign", tool.BridgeMethod);
        Assert.True(tool.Destructive);
        using var doc = JsonDocument.Parse(tool.InputSchema);
        var confirm = doc.RootElement.GetProperty("properties").GetProperty("confirm");
        Assert.Equal("AVB-SIGN", confirm.GetProperty("const").GetString());
    }

    [Fact]
    public void EdlFlashPartitions_ConfirmSchemaAcceptsBaseAndEraseCombination()
    {
        var tool = ToolRegistry.Tools.Single(t => t.Name == "edl_flash_partitions");
        using var doc = JsonDocument.Parse(tool.InputSchema);
        var confirm = doc.RootElement.GetProperty("properties").GetProperty("confirm");
        var allowed = confirm.GetProperty("enum").EnumerateArray().Select(x => x.GetString()).ToArray();
        Assert.Equal(FlashSelectedConfirmWords, allowed);
        Assert.Equal("FLASH-BOOT", confirm.GetProperty("default").GetString());
        Assert.False(confirm.TryGetProperty("const", out _));

        const string partition = @"{""name"":""boot"",""lun"":0,""start"":2048,""end"":4095,""size"":1048576,""file"":""boot.img""}";
        foreach (var word in allowed)
        {
            var args = JsonElement.Parse($@"{{""partitions"":[{partition}],""confirm"":""{word}""}}");
            var filtered = McpArgumentFilter.Filter(args, tool.InputSchema);
            Assert.Equal(word, filtered.Arguments.GetProperty("confirm").GetString());
        }

        Assert.Throws<InvalidOperationException>(() => McpArgumentFilter.Filter(
            JsonElement.Parse($@"{{""partitions"":[{partition}],""confirm"":""ERASE""}}"), tool.InputSchema));
        Assert.Throws<InvalidOperationException>(() => McpArgumentFilter.Filter(
            JsonElement.Parse($@"{{""partitions"":[{partition}],""confirm"":""FLASH-BOOT+WIPE-DATA""}}"), tool.InputSchema));
    }

    [Fact]
    public void EdlFlashPartitions_SchemaDeclaresExpectedProduct()
    {
        var tool = ToolRegistry.Tools.Single(t => t.Name == "edl_flash_partitions");
        using var doc = JsonDocument.Parse(tool.InputSchema);
        var expected = doc.RootElement.GetProperty("properties").GetProperty("expectedProduct");
        Assert.Equal("string", expected.GetProperty("type").GetString());
        Assert.True(expected.TryGetProperty("pattern", out var pattern));
        Assert.Equal("^[A-Za-z0-9_-]{1,64}$", pattern.GetString());

        const string partition = @"{""name"":""boot"",""lun"":0,""start"":2048,""end"":4095,""size"":1048576,""file"":""boot.img""}";
        var ok = McpArgumentFilter.Filter(JsonElement.Parse(
            $@"{{""partitions"":[{partition}],""expectedProduct"":""Casablanca"",""confirm"":""FLASH-BOOT""}}"), tool.InputSchema);
        Assert.Equal("Casablanca", ok.Arguments.GetProperty("expectedProduct").GetString());

        Assert.Throws<InvalidOperationException>(() => McpArgumentFilter.Filter(JsonElement.Parse(
            $@"{{""partitions"":[{partition}],""expectedProduct"":""bad value!"",""confirm"":""FLASH-BOOT""}}"), tool.InputSchema));
    }

    [Fact]
    public void OugaFlashStart_SchemaDeclaresAbTargetSlot()
    {
        var tool = ToolRegistry.Tools.Single(t => t.Name == "ouga_flash_start");
        using var doc = JsonDocument.Parse(tool.InputSchema);
        var slot = doc.RootElement.GetProperty("properties").GetProperty("abTargetSlot");
        Assert.Equal("string", slot.GetProperty("type").GetString());
        Assert.Equal(AbSlotValues, slot.GetProperty("enum").EnumerateArray().Select(x => x.GetString()).ToArray());

        const string args = @"{""mode"":""Ab"",""dir"":""C:/pkg"",""abTargetSlot"":""b"",""partitions"":[],""confirm"":""OUGA-FLASH""}";
        var filtered = McpArgumentFilter.Filter(JsonElement.Parse(args), tool.InputSchema);
        Assert.Equal("b", filtered.Arguments.GetProperty("abTargetSlot").GetString());

        const string badArgs = @"{""mode"":""Ab"",""dir"":""C:/pkg"",""abTargetSlot"":""c"",""partitions"":[],""confirm"":""OUGA-FLASH""}";
        Assert.Throws<InvalidOperationException>(() => McpArgumentFilter.Filter(JsonElement.Parse(badArgs), tool.InputSchema));
    }

    [Fact]
    public void EdlFlashRom_XmlsSchemaAcceptsPathStringsAndPathObjects()
    {
        var tool = ToolRegistry.Tools.Single(t => t.Name == "edl_flash_rom");
        using var doc = JsonDocument.Parse(tool.InputSchema);
        var xmls = doc.RootElement.GetProperty("properties").GetProperty("xmls");
        var item = xmls.GetProperty("items");
        Assert.Equal(XmlItemTypes, item.GetProperty("type").EnumerateArray().Select(x => x.GetString()).ToArray());

        const string valid = @"{""devprg"":""p.bin"",""digest"":""d.bin"",""sig"":""s.bin"",""partitions"":[],""xmls"":[""rawprogram0.xml"",{""path"":""rawprogram1.xml""}],""confirm"":""FLASH-ROM""}";
        var filtered = McpArgumentFilter.Filter(JsonElement.Parse(valid), tool.InputSchema);
        Assert.Equal(2, filtered.Arguments.GetProperty("xmls").GetArrayLength());

        const string badType = @"{""devprg"":""p.bin"",""digest"":""d.bin"",""sig"":""s.bin"",""partitions"":[],""xmls"":[123],""confirm"":""FLASH-ROM""}";
        Assert.Throws<InvalidOperationException>(() => McpArgumentFilter.Filter(JsonElement.Parse(badType), tool.InputSchema));

        const string missingPath = @"{""devprg"":""p.bin"",""digest"":""d.bin"",""sig"":""s.bin"",""partitions"":[],""xmls"":[{""name"":""x""}],""confirm"":""FLASH-ROM""}";
        Assert.Throws<InvalidOperationException>(() => McpArgumentFilter.Filter(JsonElement.Parse(missingPath), tool.InputSchema));
    }

    [Theory]
    [InlineData("vf_detect", "vf.detect", false, true)]
    [InlineData("vf_read_table", "vf.readTable", false, true)]
    [InlineData("vf_read_partitions", "vf.readPartitions", false, true)]
    [InlineData("vf_backup_gpt", "vf.backupGpt", false, true)]
    [InlineData("vf_write_selected", "vf.writeSelected", true, false)]
    [InlineData("vf_erase_selected", "vf.eraseSelected", true, false)]
    [InlineData("vf_replay_script", "vf.replayScript", true, false)]
    [InlineData("vf_backup_batch", "vf.backupBatch", false, true)]
    [InlineData("vf_stop", "vf.stop", false, true)]
    public void VisualFlashTools_AreRegisteredWithExpectedBridgeAndFlags(
        string name, string bridge, bool destructive, bool idempotent)
    {
        var tool = ToolRegistry.Tools.Single(t => t.Name == name);
        Assert.Equal(bridge, tool.BridgeMethod);
        Assert.Equal(destructive, tool.Destructive);
        Assert.Equal(idempotent, tool.Idempotent);
    }

    [Fact]
    public void VisualFlashTools_AreAllRegistered()
    {
        var vfTools = ToolRegistry.Tools
            .Where(t => t.Name.StartsWith("vf_", StringComparison.Ordinal))
            .Select(t => t.Name)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(ExpectedVfTools, vfTools);
    }

    [Theory]
    [InlineData("vf_write_selected", "FLASH-BOOT")]
    [InlineData("vf_erase_selected", "ERASE")]
    public void VisualFlashDestructiveSchemas_RequireModeEnumAndFixedConfirm(string toolName, string confirmWord)
    {
        var tool = ToolRegistry.Tools.Single(t => t.Name == toolName);
        using var doc = JsonDocument.Parse(tool.InputSchema);
        var root = doc.RootElement;
        var properties = root.GetProperty("properties");
        Assert.Equal(AdbFastbootModes,
            properties.GetProperty("mode").GetProperty("enum").EnumerateArray().Select(x => x.GetString()).ToArray());
        var required = root.GetProperty("required").EnumerateArray().Select(x => x.GetString()).ToArray();
        Assert.Contains("mode", required);
        Assert.Contains("partitions", required);
        Assert.Contains("confirm", required);
        Assert.Equal(confirmWord, properties.GetProperty("confirm").GetProperty("const").GetString());

        var partition = toolName == "vf_write_selected"
            ? @"{""name"":""boot"",""lun"":0,""firstLba"":2048,""lastLba"":4095,""sizeBytes"":1048576,""sectorSize"":512,""file"":""boot.img""}"
            : @"{""name"":""userdata"",""lun"":0,""firstLba"":2048,""lastLba"":4095,""sizeBytes"":1048576,""sectorSize"":512}";
        var valid = JsonElement.Parse($@"{{""mode"":""fastboot"",""partitions"":[{partition}],""confirm"":""{confirmWord}""}}");
        var filtered = McpArgumentFilter.Filter(valid, tool.InputSchema);
        Assert.Equal(confirmWord, filtered.Arguments.GetProperty("confirm").GetString());

        Assert.Throws<InvalidOperationException>(() => McpArgumentFilter.Filter(
            JsonElement.Parse($@"{{""mode"":""auto"",""partitions"":[{partition}],""confirm"":""{confirmWord}""}}"), tool.InputSchema));
        Assert.Throws<InvalidOperationException>(() => McpArgumentFilter.Filter(
            JsonElement.Parse($@"{{""partitions"":[{partition}],""confirm"":""{confirmWord}""}}"), tool.InputSchema));
    }

    [Fact]
    public void VfReplayScriptSchema_DeclaresSelectedAndTopLevelSwitches()
    {
        var tool = ToolRegistry.Tools.Single(t => t.Name == "vf_replay_script");
        using var doc = JsonDocument.Parse(tool.InputSchema);
        var root = doc.RootElement;
        var properties = root.GetProperty("properties");
        foreach (var key in new[] { "file", "selected", "slotA", "skipCrc", "wipeData", "lockBl", "switchSlotA", "autoReboot", "serial", "confirm" })
            Assert.True(properties.TryGetProperty(key, out _), $"Missing property {key}");
        Assert.False(properties.TryGetProperty("options", out _));

        var selected = properties.GetProperty("selected");
        Assert.Equal("array", selected.GetProperty("type").GetString());
        Assert.Equal("integer", selected.GetProperty("items").GetProperty("type").GetString());
        Assert.Equal(1, selected.GetProperty("minItems").GetInt32());
        Assert.Equal(ReplayRequiredKeys,
            root.GetProperty("required").EnumerateArray().Select(x => x.GetString()).ToArray());

        var confirm = properties.GetProperty("confirm");
        Assert.False(confirm.TryGetProperty("const", out _));
        Assert.False(confirm.TryGetProperty("default", out _));
        var description = confirm.GetProperty("description").GetString()!;
        foreach (var token in new[] { "FLASH-BOOT", "ERASE", "SWITCH-SLOT", "WIPE-DATA", "BL-LOCK" })
            Assert.Contains(token, description);

        const string valid = @"{""file"":""C:/pkg/flash_all.bat"",""selected"":[0,2],""slotA"":true,""wipeData"":true,""lockBl"":true,""switchSlotA"":true,""autoReboot"":true,""skipCrc"":false,""confirm"":""FLASH-BOOT+WIPE-DATA+BL-LOCK+SWITCH-SLOT""}";
        var filtered = McpArgumentFilter.Filter(JsonElement.Parse(valid), tool.InputSchema);
        Assert.Equal(2, filtered.Arguments.GetProperty("selected").GetArrayLength());
        Assert.True(filtered.Arguments.GetProperty("wipeData").GetBoolean());
    }

    [Fact]
    public void VfReadAndBackupSchemas_RequireDestDirAndUseExpectedOptionEnums()
    {
        foreach (var toolName in new[] { "vf_read_partitions", "vf_backup_batch" })
        {
            var tool = ToolRegistry.Tools.Single(t => t.Name == toolName);
            using var doc = JsonDocument.Parse(tool.InputSchema);
            var root = doc.RootElement;
            var properties = root.GetProperty("properties");
            Assert.Contains("destDir", root.GetProperty("required").EnumerateArray().Select(x => x.GetString()));
            Assert.Equal(ImageBinExtensions,
                properties.GetProperty("extension").GetProperty("enum").EnumerateArray().Select(x => x.GetString()).ToArray());
            Assert.True(properties.TryGetProperty("exportXml", out _));
            Assert.True(properties.TryGetProperty("serial", out _));
        }

        var read = ToolRegistry.Tools.Single(t => t.Name == "vf_read_partitions");
        using var readDoc = JsonDocument.Parse(read.InputSchema);
        Assert.Contains("partitions", readDoc.RootElement.GetProperty("required").EnumerateArray().Select(x => x.GetString()));

        var backup = ToolRegistry.Tools.Single(t => t.Name == "vf_backup_batch");
        using var backupDoc = JsonDocument.Parse(backup.InputSchema);
        Assert.DoesNotContain("partitions", backupDoc.RootElement.GetProperty("required").EnumerateArray().Select(x => x.GetString()));
        Assert.True(backupDoc.RootElement.GetProperty("properties").GetProperty("includeFingerprint").GetProperty("default").GetBoolean());
    }
}
