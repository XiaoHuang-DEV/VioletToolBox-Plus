using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using OplusEdlTool.Services;
using Xunit;

using VioletToolBox.Bridge;
namespace VioletToolBox.Tests;

public sealed class WebUISafetyTests
{
    [Fact]
    public void BuiltinMiscWriteAcceptsOnlyFixedBuiltinImagesOnMisc()
    {
        WebUIBridge.GuardBuiltinMiscWrite("misc", MiscImageBuilder.BuildRecovery());
        WebUIBridge.GuardBuiltinMiscWrite("misc", MiscImageBuilder.BuildFastbootd());
    }

    [Fact]
    public void BuiltinMiscWriteRejectsOtherPartitions()
    {
        Assert.Throws<InvalidOperationException>(() =>
            WebUIBridge.GuardBuiltinMiscWrite("system", MiscImageBuilder.BuildRecovery()));
    }

    [Fact]
    public void BuiltinMiscWriteRejectsTamperedOrForeignImages()
    {
        var tampered = MiscImageBuilder.BuildRecovery();
        tampered[100] = 0x55;
        Assert.Throws<InvalidOperationException>(() =>
            WebUIBridge.GuardBuiltinMiscWrite("misc", tampered));

        Assert.Throws<InvalidOperationException>(() =>
            WebUIBridge.GuardBuiltinMiscWrite("misc", new byte[MiscImageBuilder.TotalSize]));
    }

    [Fact]
    public void GenericFlashStillRejectsMisc()
    {
        // The controlled exception does not open the generic write gate: edl.flashSelected /
        // TWRP user images writing misc stay rejected through GuardPartitionWrite.
        Assert.Throws<InvalidOperationException>(() =>
            WebUIBridge.GuardPartitionWrite("misc"));
    }

    [Fact]
    public void FastbootFlashBootRequiresFlashBootConfirmation()
    {
        Assert.Throws<InvalidOperationException>(() =>
            InvokeGuard("fastboot.exe", ["flash", "boot", "boot.img"], new { }));
    }

    [Fact]
    public void FastbootFlashBootPassesWithConfirmation()
    {
        using var image = TempImageFile.Create(4096);
        InvokeGuard("fastboot.exe", ["flash", "boot", image.Path], new { confirm = "FLASH-BOOT" });
    }

    [Fact]
    public void FastbootFlashRejectsMissingEmptyOrSymlinkImage()
    {
        var missing = Path.Combine(Path.GetTempPath(), "vtb-missing-" + Guid.NewGuid().ToString("N") + ".img");
        var exception = Assert.Throws<InvalidOperationException>(() =>
            InvokeGuard("fastboot.exe", ["flash", "boot", missing], new { confirm = "FLASH-BOOT" }));
        Assert.Contains("文件不存在", exception.Message, StringComparison.Ordinal);

        using var empty = TempImageFile.Create(0);
        Assert.Throws<InvalidOperationException>(() =>
            InvokeGuard("fastboot.exe", ["flash", "boot", empty.Path], new { confirm = "FLASH-BOOT" }));

        using var real = TempImageFile.Create(4096);
        var link = Path.Combine(Path.GetTempPath(), "vtb-link-" + Guid.NewGuid().ToString("N") + ".img");
        var symlinkCreated = true;
        try
        {
            File.CreateSymbolicLink(link, real.Path);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            // Restricted Windows accounts can lack SeCreateSymbolicLinkPrivilege;
            // the missing and empty checks still cover the gate on those hosts.
            symlinkCreated = false;
        }
        try
        {
            if (symlinkCreated)
            {
                Assert.Throws<InvalidOperationException>(() =>
                    InvokeGuard("fastboot.exe", ["flash", "boot", link], new { confirm = "FLASH-BOOT" }));
            }
        }
        finally
        {
            try { File.Delete(link); } catch { }
        }
    }

    [Fact]
    public void FastbootCombinedFlashAndSetActiveRequiresBothConfirmations()
    {
        using var image = TempImageFile.Create(4096);
        Assert.Throws<InvalidOperationException>(() =>
            InvokeGuard("fastboot", ["--set-active=a", "flash", "boot", image.Path], new { }));
        Assert.Throws<InvalidOperationException>(() =>
            InvokeGuard("fastboot", ["--set-active=a", "flash", "boot", image.Path], new { confirm = "FLASH-BOOT" }));
        // A single confirm field cannot satisfy two distinct exact-match words, so
        // combining --set-active with flash stays fail-closed for every confirmation.
        Assert.Throws<InvalidOperationException>(() =>
            InvokeGuard("fastboot", ["--set-active=a", "flash", "boot", image.Path],
                new { confirm = "SWITCH-SLOT+FLASH-BOOT" }));
    }

    [Fact]
    public void FastbootRejectsSecondDestructiveVerbInSameCommand()
    {
        using var image = TempImageFile.Create(4096);
        var exception = Assert.Throws<InvalidOperationException>(() =>
            InvokeGuard("fastboot", ["flash", "boot", image.Path, "erase", "userdata"], new { confirm = "FLASH-BOOT" }));
        Assert.Contains("额外的破坏性动作", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void FastbootFlashTargetParserHandlesSlotOptions()
    {
        using var image = TempImageFile.Create(4096);
        var targets = WebUIBridge.GetFastbootFlashTargets(
            ["-s", "SERIAL123", "flash", "--slot=all", "boot", image.Path]);
        var target = Assert.Single(targets);
        Assert.Equal("boot", target.Partition);
        Assert.Equal(image.Path, target.ImagePath);
    }

    [Fact]
    public void FastbootEraseBootIsBlockedEvenWithEraseConfirmation()
    {
        var exception = Assert.Throws<InvalidOperationException>(() =>
            InvokeGuard("fastboot", ["erase", "boot"], new { confirm = "ERASE" }));
        Assert.Contains("引导/恢复分区", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void FastbootEraseUserDataRequiresEraseConfirmation()
    {
        Assert.Throws<InvalidOperationException>(() =>
            InvokeGuard("fastboot", ["erase", "userdata"], new { }));
        InvokeGuard("fastboot", ["erase", "userdata"], new { confirm = "ERASE" });
    }

    [Theory]
    [InlineData("persist")]
    [InlineData("sns")]
    [InlineData("secdata")]
    public void FastbootEraseIrreplaceableStateIsBlockedEvenWithEraseConfirmation(string partition)
    {
        // The ERASE confirm word cannot waive the hard precondition: these partitions hold
        // calibration / security state that cannot be rebuilt after erase.
        var exception = Assert.Throws<InvalidOperationException>(() =>
            InvokeGuard("fastboot", ["erase", partition], new { confirm = "ERASE" }));
        Assert.Contains("不可重建", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void FlashPersistPassesWithFlashBootConfirmationForRestoreBackup()
    {
        // Write stays allowed through the FLASH-BOOT gate so a persisted backup can be restored.
        using var image = TempImageFile.Create(4096);
        InvokeGuard("fastboot.exe", ["flash", "persist", image.Path], new { confirm = "FLASH-BOOT" });
    }

    [Fact]
    public void FlashPersistRequiresFlashBootConfirmation()
    {
        using var image = TempImageFile.Create(4096);
        Assert.Throws<InvalidOperationException>(() =>
            InvokeGuard("fastboot.exe", ["flash", "persist", image.Path], new { }));
    }

    [Fact]
    public void TwrpEraseEntryRejectsPersistBeforeServiceDispatch()
    {
        // TwrpErasePartition calls GuardPartitionErase before the detached long task that
        // reaches the service layer; the guard throws here, so ErasePartitionAsync is not dispatched.
        Assert.Throws<InvalidOperationException>(() =>
            WebUIBridge.GuardPartitionErase("persist"));
    }

    [Fact]
    public void EdlEraseEntryRejectsPersistBeforeServiceDispatch()
    {
        // EdlErasePartitions calls GuardPartitionErase before EdlLongTaskAsync reaches the service layer.
        Assert.Throws<InvalidOperationException>(() =>
            WebUIBridge.GuardPartitionErase("persist"));
    }

    [Fact]
    public void FactoryResetTargetsPassEraseGate()
    {
        // EDL-15: the factory-reset channel erases exactly userdata/metadata/frp; each target
        // must pass GuardPartitionErase, while misc.img patching stays blocked (not implemented).
        foreach (var target in new[] { "userdata", "metadata", "frp" })
            WebUIBridge.GuardPartitionErase(target);
    }

    [Theory]
    [InlineData("sns")]
    [InlineData("secdata")]
    public void EraseEntryRejectsSnsSecdataBeforeServiceDispatch(string partition)
    {
        Assert.Throws<InvalidOperationException>(() =>
            WebUIBridge.GuardPartitionErase(partition));
    }

    [Fact]
    public void FastbootFlashSuperIsBlockedRegardlessOfConfirmation()
    {
        Assert.Throws<InvalidOperationException>(() =>
            InvokeGuard("fastboot", ["flash", "super", "super.img"], new { confirm = "FLASH-BOOT" }));
    }

    [Fact]
    public void FastbootMassFlashCommandsAreRejected()
    {
        Assert.Throws<InvalidOperationException>(() =>
            InvokeGuard("fastboot", ["flashall"], new { confirm = "FLASH-BOOT" }));
        Assert.Throws<InvalidOperationException>(() =>
            InvokeGuard("fastboot", ["format"], new { confirm = "ERASE" }));
    }

    [Fact]
    public void FastbootUnlockRequiresBootloaderConfirmation()
    {
        Assert.Throws<InvalidOperationException>(() =>
            InvokeGuard("fastboot", ["flashing", "unlock"], new { confirm = "FLASH-BOOT" }));
        InvokeGuard("fastboot", ["flashing", "unlock"], new { confirm = "BL-UNLOCK" });
    }

    [Fact]
    public void AdbShellDestructiveCommandRequiresAdbShellConfirmation()
    {
        Assert.Throws<InvalidOperationException>(() =>
            InvokeGuard("adb.exe", ["shell", "rm -rf /data"], new { }));
        Assert.Throws<InvalidOperationException>(() =>
            InvokeGuard("adb.exe", ["shell", "rm -rf /data"], new { confirm = "ADB-SHELL" }));
    }

    [Fact]
    public void AdbShellRootRemovalRequiresAdbShellConfirmation()
    {
        Assert.Throws<InvalidOperationException>(() =>
            InvokeGuard("adb.exe", ["shell", "rm -rf /"], new { }));
        Assert.Throws<InvalidOperationException>(() =>
            InvokeGuard("adb.exe", ["shell", "rm -rf /*"], new { }));
        Assert.Throws<InvalidOperationException>(() =>
            InvokeGuard("adb.exe", ["shell", "rm -rf / --no-preserve-root"], new { }));
        Assert.Throws<InvalidOperationException>(() =>
            InvokeGuard("adb.exe", ["shell", "rm -rf /*"], new { confirm = "ADB-SHELL" }));
    }

    [Fact]
    public void FhLoaderRawExecIsRejected()
    {
        var exception = Assert.Throws<InvalidOperationException>(() =>
            InvokeGuard("fh_loader.exe", ["--sendxml=rawprogram.xml"], new { }));
        Assert.Contains("EDL 专用功能内部使用", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void FhLoaderIsNotInGenericExecutableAllowList()
    {
        var allowed = WebUIBridge.AllowedExecutables;
        Assert.DoesNotContain("fh_loader.exe", allowed, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void FastbootOemVendorAliasesRequireExplicitConfirmation()
    {
        Assert.Throws<InvalidOperationException>(() =>
            InvokeGuard("fastboot", ["oem", "unlock-go"], new { }));
        Assert.Throws<InvalidOperationException>(() =>
            InvokeGuard("fastboot", ["oem", "lock-go"], new { confirm = "BL-UNLOCK" }));
        InvokeGuard("fastboot", ["oem", "unlock-go"], new { confirm = "BL-UNLOCK" });
        InvokeGuard("fastboot", ["oem", "lock-go"], new { confirm = "BL-LOCK" });
    }

    [Fact]
    public void FastbootOemUnknownVendorCommandIsRejected()
    {
        Assert.Throws<InvalidOperationException>(() =>
            InvokeGuard("fastboot", ["oem", "set-gpu-preemption"], new { confirm = "BL-UNLOCK" }));
    }

    [Fact]
    public void FastbootOemDeviceInfoRemainsReadOnly()
    {
        InvokeGuard("fastboot", ["oem", "device-info"], new { });
    }

    [Fact]
    public void AdbShellQuotedDestructiveCommandIsStillDetected()
    {
        Assert.Throws<InvalidOperationException>(() =>
            InvokeGuard("adb.exe", ["shell", "\"rm -rf /data\""], new { }));
    }

    [Fact]
    public void AdbPullIntoAppDataIsRejected()
    {
        if (!OperatingSystem.IsWindows())
        {
            // AppData resolution is Windows-specific; covered by the Windows run.
            return;
        }

        var target = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "violet-test-evil.bin");
        Assert.Throws<InvalidOperationException>(() =>
            InvokeGuard("adb.exe", ["pull", "/sdcard/x", target], new { }));
    }

    [Fact]
    public void AdbShellReadOnlyCommandDoesNotRequireConfirmation()
    {
        InvokeGuard("adb.exe", ["shell", "pm", "list", "packages"], new { });
        InvokeGuard("adb.exe", ["shell", "content", "query", "--uri", "content://com.android.contacts/data/phones"], new { });
    }

    [Fact]
    public void OugaSnapdragonSchemeSelectsKeyPartitions()
    {
        var selected = InvokeOugaScheme("高通修复FastbootD关键分区", ["boot", "init_boot", "vendor_boot", "dtbo", "vbmeta", "super"]);

        Assert.Equal(new[] { "boot", "dtbo", "init_boot", "vbmeta", "vendor_boot" }, selected.OrderBy(x => x, StringComparer.Ordinal));
        Assert.DoesNotContain("super", selected);
    }

    [Fact]
    public void OugaMediaTekSchemeAddsBootloaderPartitions()
    {
        var selected = InvokeOugaScheme("联发科修复FastbootD关键分区", ["boot", "lk", "preloader", "super"]);

        Assert.Equal(new[] { "boot", "lk", "preloader" }, selected.OrderBy(x => x, StringComparer.Ordinal));
    }

    [Fact]
    public void OugaUnknownSchemeIsRejected()
    {
        Assert.Throws<InvalidOperationException>(() =>
            InvokeOugaScheme("未知方案", ["boot"]));
    }

    [Fact]
    public void OugaExplicitSchemeMatchesCaseInsensitively()
    {
        var selected = InvokeOugaScheme("BOOT，dtbo", ["boot", "dtbo", "vendor_boot"]);

        Assert.Equal(new[] { "boot", "dtbo" }, selected.OrderBy(x => x, StringComparer.Ordinal));
    }

    [Fact]
    public void DeviceMutationCommandsAreSerialized()
    {
        Assert.True(WebUIBridge.ShouldSerializeDeviceCommand("fastboot", new[] { "flash", "boot", "boot.img" }));
        Assert.True(WebUIBridge.ShouldSerializeDeviceCommand("adb", new[] { "push", "local", "/sdcard/x" }));
        Assert.True(WebUIBridge.ShouldSerializeDeviceCommand("adb", new[] { "shell", "rm", "-rf", "/data" }));
        Assert.True(WebUIBridge.ShouldSerializeDeviceCommand("fh_loader", new[] { "--help" }));
    }

    [Fact]
    public void ReadOnlyCommandsAreNotSerialized()
    {
        Assert.False(WebUIBridge.ShouldSerializeDeviceCommand("fastboot", new[] { "getvar", "current-slot" }));
        Assert.False(WebUIBridge.ShouldSerializeDeviceCommand("adb", new[] { "devices" }));
        Assert.False(WebUIBridge.ShouldSerializeDeviceCommand("adb", new[] { "shell", "getprop", "ro.product.model" }));
    }

    [Fact]
    public void AdbShellGlobRemovalRequiresAdbShellConfirmation()
    {
        Assert.Throws<InvalidOperationException>(() =>
            InvokeGuard("adb.exe", ["shell", "rm -rf /data/*"], new { }));
        Assert.Throws<InvalidOperationException>(() =>
            InvokeGuard("adb.exe", ["shell", "find /data -delete"], new { }));
        Assert.Throws<InvalidOperationException>(() =>
            InvokeGuard("adb.exe", ["shell", "rm -rf /data/*"], new { confirm = "ADB-SHELL" }));
    }

    [Fact]
    public void AdbExecOutDestructiveCommandRequiresAdbShellConfirmation()
    {
        Assert.Throws<InvalidOperationException>(() =>
            InvokeGuard("adb.exe", ["exec-out", "rm", "-rf", "/data"], new { }));
        Assert.Throws<InvalidOperationException>(() =>
            InvokeGuard("adb.exe", ["exec-out", "rm", "-rf", "/data"], new { confirm = "ADB-SHELL" }));
    }

    [Fact]
    public void AdbSideloadRequiresSideloadConfirmation()
    {
        Assert.Throws<InvalidOperationException>(() =>
            InvokeGuard("adb.exe", ["sideload", "update.zip"], new { }));
        InvokeGuard("adb.exe", ["sideload", "update.zip"], new { confirm = "SIDELOAD" });
    }

    [Fact]
    public void FastbootFlashRawRequiresFlashBootConfirmation()
    {
        using var image = TempImageFile.Create(4096);
        Assert.Throws<InvalidOperationException>(() =>
            InvokeGuard("fastboot", ["flash:raw", "boot", image.Path], new { }));
        InvokeGuard("fastboot", ["flash:raw", "boot", image.Path], new { confirm = "FLASH-BOOT" });
    }

    [Fact]
    public void FastbootSetActiveRequiresSwitchSlotConfirmationAndValidSlot()
    {
        Assert.Throws<InvalidOperationException>(() =>
            InvokeGuard("fastboot", ["set_active", "b"], new { }));
        Assert.Throws<InvalidOperationException>(() =>
            InvokeGuard("fastboot", ["--set-active=b"], new { }));
        Assert.Throws<InvalidOperationException>(() =>
            InvokeGuard("fastboot", ["set_active", "c"], new { confirm = "SWITCH-SLOT" }));
        InvokeGuard("fastboot", ["set_active", "b"], new { confirm = "SWITCH-SLOT" });
        InvokeGuard("fastboot", ["--set-active=b"], new { confirm = "SWITCH-SLOT" });
    }

    [Fact]
    public void TaskkillIsRestrictedToScrcpyProcesses()
    {
        Assert.Throws<InvalidOperationException>(() =>
            InvokeGuard("taskkill.exe", ["/f", "/im", "cmd.exe"], new { }));
        Assert.Throws<InvalidOperationException>(() =>
            InvokeGuard("taskkill.exe", ["/im", "scrcpy.exe", "/f"], new { }));
        InvokeGuard("taskkill.exe", ["/f", "/im", "scrcpy.exe"], new { });
        InvokeGuard("taskkill.exe", ["/f", "/im", "scrcpy-server.exe"], new { });
    }

    [Fact]
    public void GenericExecutableAllowListIsMinimal()
    {
        var allowed = WebUIBridge.AllowedExecutables;
        Assert.Equal(
            new[] { "adb.exe", "explorer.exe", "fastboot.exe", "taskkill.exe" },
            allowed.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray(),
            StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void ExplorerGuardAcceptsOnlyExistingDirectory()
    {
        InvokeGuard("explorer.exe", [Path.GetTempPath()], new { });
        Assert.Throws<InvalidOperationException>(() =>
            InvokeGuard("explorer.exe", [Path.Combine(Path.GetTempPath(), "missing-dir-xyz")], new { }));
    }

    [Fact]
    public void EdlPortNormalizationAcceptsComAndNativeUsbAliases()
    {
        Assert.Equal("COM3", WebUIBridge.NormalizeEdlPort("com3"));
        Assert.Equal("COM12", WebUIBridge.NormalizeEdlPort("COM12"));
        Assert.Throws<InvalidOperationException>(() => WebUIBridge.NormalizeEdlPort("COM0"));
        Assert.Throws<InvalidOperationException>(() => WebUIBridge.NormalizeEdlPort("COM3; rm -rf /"));
        Assert.Throws<InvalidOperationException>(() => WebUIBridge.NormalizeEdlPort(@"\\.\COM3"));

        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal("USB", WebUIBridge.NormalizeEdlPort("usb"));
            Assert.Equal("USB12", WebUIBridge.NormalizeEdlPort("usb12"));
            Assert.Throws<InvalidOperationException>(() => WebUIBridge.NormalizeEdlPort("USB0"));
            Assert.Throws<InvalidOperationException>(() => WebUIBridge.NormalizeEdlPort("USB1; reboot"));
        }
        else
        {
            Assert.Throws<InvalidOperationException>(() => WebUIBridge.NormalizeEdlPort("USB"));
        }
    }

    [Fact]
    public void PartitionRangeValidationRejectsForgedLbaOrSize()
    {
        var requested = new OplusEdlTool.Services.PartitionEntry
        {
            Name = "boot",
            Lun = 0,
            FirstLBA = 10,
            LastLBA = 20,
            SizeBytes = 11 * 4096
        };
        var actual = new OplusEdlTool.Services.PartitionEntry
        {
            Name = "boot",
            Lun = 0,
            FirstLBA = 10,
            LastLBA = 20,
            SizeBytes = 11 * 4096
        };
        WebUIBridge.ValidatePartitionsAgainstDevice(new[] { requested }, new[] { actual });

        var forged = new OplusEdlTool.Services.PartitionEntry
        {
            Name = "boot",
            Lun = 0,
            FirstLBA = 5,
            LastLBA = 20,
            SizeBytes = 16 * 4096
        };
        var exception = Assert.Throws<InvalidOperationException>(() =>
            WebUIBridge.ValidatePartitionsAgainstDevice(new[] { forged }, new[] { actual }));
        Assert.Contains("GPT 不一致", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void PackageNameValidationRejectsShellMetacharacters()
    {
        Assert.Equal("com.example.app", WebUIBridge.ValidateAndroidPackageName("com.example.app"));
        Assert.Throws<InvalidOperationException>(() =>
            WebUIBridge.ValidateAndroidPackageName("com.example; rm -rf /"));
    }

    [Fact]
    public void WorkingDirectoryAllowsProgramDirectoryItself()
    {
        var baseDir = System.AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
        Assert.Equal(baseDir, WebUIBridge.NormalizeWorkingDirectory(baseDir));
    }

    [Theory]
    [InlineData("install")]
    [InlineData("install-multiple")]
    [InlineData("install-multi-package")]
    [InlineData("install-create")]
    [InlineData("install-commit")]
    [InlineData("install-abandon")]
    [InlineData("install-unknown-variant")]
    [InlineData("restore")]
    [InlineData("uninstall")]
    public void AdbInstallRestoreFamilyIsRejected(string verb)
    {
        Assert.Throws<InvalidOperationException>(() =>
            InvokeGuard("adb.exe", [verb, "com.example.app"], new { }));
    }

    [Fact]
    public void AdbReadOnlyShellStillPassesAfterInstallGate()
    {
        InvokeGuard("adb.exe", ["shell", "pm", "list", "packages"], new { });
    }

    [Fact]
    public void AdbShellPmUninstallReachesShellGuard()
    {
        InvokeGuard("adb.exe", ["-s", "SERIAL", "shell", "pm", "uninstall", "com.example.app"],
            new { confirm = "ADB-UNINSTALL" });
    }

    [Fact]
    public void AdbUninstallWithSerialIsStillRejected()
    {
        Assert.Throws<InvalidOperationException>(() =>
            InvokeGuard("adb.exe", ["-s", "SERIAL", "uninstall", "com.example.app"], new { }));
    }

    [Fact]
    public void AdbInstallMultipleWithSerialIsStillRejected()
    {
        Assert.Throws<InvalidOperationException>(() =>
            InvokeGuard("adb.exe", ["-s", "SERIAL", "install-multiple", "x.apk"], new { }));
    }

    [Fact]
    public void SafePathStripsExtendedLengthPrefixBeforeSensitiveMatch()
    {
        if (!OperatingSystem.IsWindows())
        {
            // Extended-length prefixes and drive letters are Windows-specific; covered by the Windows run.
            return;
        }

        var dir = Path.Combine(@"D:\", "violet-prefix-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var resolved = VioletToolBox.Core.SafePath.ValidateUserOutputDirectory(@"\\?\" + dir, "destDir");
            Assert.False(resolved.StartsWith(@"\\?\", StringComparison.OrdinalIgnoreCase));

            var appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var evil = @"\\?\" + Path.Combine(appData, "violet-prefix-evil.bin");
            Assert.Throws<InvalidOperationException>(() =>
                VioletToolBox.Core.SafePath.ValidateUserOutputFile(evil, "destDir"));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void CombineUnderRootNormalizesExtendedLengthRootPrefix()
    {
        var root = Path.Combine(@"D:\", "violet-prefix-root-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var result = VioletToolBox.Core.SafePath.CombineUnderRoot(@"\\?\" + root, "boot.img");
            Assert.False(result.StartsWith(@"\\?\", StringComparison.OrdinalIgnoreCase));
            Assert.StartsWith(Path.GetFullPath(root), result, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Theory]
    [InlineData("basic_switch_mtp")]
    [InlineData("basic_force_usb_settings")]
    [InlineData("basic_enable_diag_port")]
    public void BasicUsbToolsAreDestructiveAndDeclareConfirm(string toolName)
    {
        var def = FindRegistryTool(toolName);
        Assert.True(def.Destructive);
        using var doc = JsonDocument.Parse(def.InputSchema);
        Assert.True(doc.RootElement.TryGetProperty("properties", out var properties) &&
                    properties.TryGetProperty("confirm", out _));
        Assert.Contains("BASIC-USB-CONFIG",
            properties.GetProperty("confirm").GetProperty("description").GetString());
    }

    [Fact]
    public void EdlFirehoseSchemaDeclaresDigestGuardAndVerifyFlags()
    {
        var properties = SchemaProperties(FindRegistryTool("edl_enter_firehose"));
        Assert.True(properties.TryGetProperty("requireDigest", out _));
        Assert.True(properties.TryGetProperty("verify", out _));
    }

    [Fact]
    public void EdlFirehoseSchemasRequireProgrammerDigestAndSignature()
    {
        var firehose = FindRegistryTool("edl_enter_firehose");
        using var firehoseDoc = JsonDocument.Parse(firehose.InputSchema);
        var firehoseRequired = firehoseDoc.RootElement.GetProperty("required")
            .EnumerateArray().Select(x => x.GetString()).ToArray();
        Assert.Contains("devprg", firehoseRequired);
        Assert.Contains("digest", firehoseRequired);
        Assert.Contains("sig", firehoseRequired);

        var rom = FindRegistryTool("edl_flash_rom");
        using var romDoc = JsonDocument.Parse(rom.InputSchema);
        var romRequired = romDoc.RootElement.GetProperty("required")
            .EnumerateArray().Select(x => x.GetString()).ToArray();
        Assert.Contains("devprg", romRequired);
        Assert.Contains("digest", romRequired);
        Assert.Contains("sig", romRequired);
    }

    [Fact]
    public void EdlParseXmlSchemaDeclaresLegacyPathAlias()
    {
        var properties = SchemaProperties(FindRegistryTool("edl_parse_xml"));
        Assert.True(properties.TryGetProperty("path", out _));
    }

    [Fact]
    public void EdlFlashSchemasDeclareNestedOptionsAndGuardFlags()
    {
        var selected = SchemaProperties(FindRegistryTool("edl_flash_partitions"));
        Assert.True(selected.TryGetProperty("options", out _));

        var rom = SchemaProperties(FindRegistryTool("edl_flash_rom"));
        Assert.True(rom.TryGetProperty("options", out _));
        Assert.True(rom.TryGetProperty("requireDigest", out _));
        Assert.True(rom.TryGetProperty("verify", out _));
    }

    [Fact]
    public void OugaUnpackPayloadSchemaDeclaresScheme()
    {
        var properties = SchemaProperties(FindRegistryTool("ouga_unpack_payload"));
        Assert.True(properties.TryGetProperty("scheme", out _));
    }

    private static WpfApp1.MCP.ToolDefinition FindRegistryTool(string name) =>
        WpfApp1.MCP.ToolRegistry.Tools.First(t => t.Name == name);

    private static JsonElement SchemaProperties(WpfApp1.MCP.ToolDefinition def)
    {
        using var doc = JsonDocument.Parse(def.InputSchema);
        return doc.RootElement.GetProperty("properties").Clone();
    }

    [Fact]
    public void NonWindowsExplorerOpensThroughSystemOpener()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var opener = WebUIBridge.ResolveAllowedExecutable("explorer.exe");
        Assert.Equal(OperatingSystem.IsMacOS() ? "/usr/bin/open" : "/usr/bin/xdg-open", opener);
    }

    [Fact]
    public void NonWindowsExplorerOpenerKeepsSingleExistingDirectoryRule()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        InvokeGuard("open", [Path.GetTempPath()], new { });
        Assert.Throws<InvalidOperationException>(() => InvokeGuard("open", [Path.GetTempPath(), "--background"], new { }));
        Assert.Throws<InvalidOperationException>(() =>
            InvokeGuard("xdg-open", [Path.Combine(Path.GetTempPath(), "vtb-missing-" + Guid.NewGuid().ToString("N"))], new { }));
        Assert.False(WebUIBridge.IsAllowedExecutable("open"));
        Assert.False(WebUIBridge.IsAllowedExecutable("xdg-open"));
    }

    [Fact]
    public void NonWindowsAllowedToolOutsideAppDirectoryAndUserFolderIsRejected()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var root = Path.Combine(Path.GetTempPath(), "vtb-allowed-" + Guid.NewGuid().ToString("N"));
        var appDir = Path.Combine(root, "app");
        var localDir = Path.Combine(root, "local");
        var strayDir = Path.Combine(root, "stray");
        Directory.CreateDirectory(appDir);
        Directory.CreateDirectory(localDir);
        Directory.CreateDirectory(strayDir);
        try
        {
            var stray = Path.Combine(strayDir, "adb");
            File.WriteAllBytes(stray, Array.Empty<byte>());
            Assert.Throws<InvalidOperationException>(() =>
                WebUIBridge.ResolveAllowedExecutable(stray, appDir, localDir));

            // The user drop-in folder is a documented location for allowed tools.
            var local = Path.Combine(localDir, "adb");
            File.WriteAllBytes(local, Array.Empty<byte>());
            Assert.Equal(Path.GetFullPath(local), WebUIBridge.ResolveAllowedExecutable(local, appDir, localDir));
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    private sealed class TempImageFile : IDisposable
    {
        public string Path { get; }

        private TempImageFile(string path) => Path = path;

        public static TempImageFile Create(int length)
        {
            var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "vtb-img-" + Guid.NewGuid().ToString("N") + ".img");
            using (var fs = File.Create(path))
            {
                if (length > 0)
                {
                    var buffer = new byte[length];
                    fs.Write(buffer, 0, buffer.Length);
                }
            }
            return new TempImageFile(path);
        }

        public void Dispose()
        {
            try { File.Delete(Path); } catch { }
        }
    }

    private static void InvokeGuard(string executable, string[] arguments, object request)
    {
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(request));
        WebUIBridge.GuardExecCommand(executable, arguments, document.RootElement);
    }

    private static HashSet<string> InvokeOugaScheme(string scheme, string[] partitions)
    {
        return WebUIBridge.ResolveOugaExtractSet(scheme, partitions);
    }
}
