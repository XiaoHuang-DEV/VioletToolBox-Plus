using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using OplusEdlTool.Services;
using VioletToolBox.Bridge;
using WpfApp1;
using Xunit;

namespace VioletToolBox.Tests;

public sealed class FlashPreflightTests : IDisposable
{
    private readonly string _root;

    public FlashPreflightTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "vtb-preflight-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    [Fact]
    public void CheckValidBootImageIsReady()
    {
        var image = WriteImage("boot.img", 4096);
        var parts = new[] { Part("boot", 0, 1, 8, 32768) };
        var files = Files(("boot", image));

        var result = FlashPreflight.Check(parts, files, _root, false, false, "FLASH-BOOT", "ufs");

        Assert.True(result.Ok);
        Assert.True(result.Ready);
        Assert.Empty(result.Errors);
        var warning = Assert.Single(result.Warnings);
        Assert.Contains(FirmwareIntegrityVerifier.ManifestName, warning, StringComparison.Ordinal);
        var entry = Assert.Single(result.Partitions);
        Assert.Equal("boot", entry.Name);
        Assert.True(entry.Ok);
        Assert.Equal(string.Empty, entry.Reason);
    }

    [Theory]
    [InlineData("super")]
    [InlineData("system")]
    [InlineData("userdata")]
    public void CheckProtectedPartitionIsRejectedByGuard(string name)
    {
        var image = WriteImage(name + ".img", 4096);
        var parts = new[] { Part(name, 0, 1, 8, 32768) };
        var files = Files((name, image));

        var result = FlashPreflight.Check(parts, files, _root, false, false, "FLASH-BOOT", "ufs");

        Assert.False(result.Ready);
        Assert.Contains(result.Errors, error => error.Contains("已阻止写入", StringComparison.Ordinal));
        var entry = Assert.Single(result.Partitions);
        Assert.False(entry.Ok);
        Assert.Contains("已阻止写入", entry.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void CheckMissingImageFileReportsError()
    {
        var parts = new[] { Part("boot", 0, 1, 8, 32768) };
        var files = Files(("boot", Path.Combine(_root, "missing.img")));

        var result = FlashPreflight.Check(parts, files, _root, false, false, "FLASH-BOOT", "ufs");

        Assert.False(result.Ready);
        Assert.Contains(result.Errors, error => error.Contains("不存在", StringComparison.Ordinal));
        Assert.False(Assert.Single(result.Partitions).Ok);
        Assert.Contains("不存在", result.Partitions[0].Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void CheckEmptyImageFileReportsError()
    {
        var image = WriteImage("boot.img", 0);
        var parts = new[] { Part("boot", 0, 1, 8, 32768) };
        var files = Files(("boot", image));

        var result = FlashPreflight.Check(parts, files, _root, false, false, "FLASH-BOOT", "ufs");

        Assert.False(result.Ready);
        Assert.Contains(result.Errors, error => error.Contains("为空", StringComparison.Ordinal));
        Assert.False(Assert.Single(result.Partitions).Ok);
    }

    [Fact]
    public void CheckOversizedImageReportsCapacityError()
    {
        var image = WriteImage("boot.img", 12288);
        var parts = new[] { Part("boot", 0, 1, 2, 8192) };
        var files = Files(("boot", image));

        var result = FlashPreflight.Check(parts, files, _root, false, false, "FLASH-BOOT", "ufs");

        Assert.False(result.Ready);
        Assert.Contains(result.Errors, error => error.Contains("超出分区容量", StringComparison.Ordinal));
        Assert.False(Assert.Single(result.Partitions).Ok);
    }

    [Fact]
    public void CheckUnalignedImageReportsAlignmentError()
    {
        var image = WriteImage("boot.img", 1000);
        var parts = new[] { Part("boot", 0, 1, 8, 32768) };
        var files = Files(("boot", image));

        var result = FlashPreflight.Check(parts, files, _root, false, false, "FLASH-BOOT", "ufs");

        Assert.False(result.Ready);
        Assert.Contains(result.Errors, error => error.Contains("扇区对齐", StringComparison.Ordinal));
    }

    [Fact]
    public void CheckEmmcUses512ByteSectors()
    {
        var image = WriteImage("boot.img", 512);
        var parts = new[] { Part("boot", 0, 1, 8, 4096) };
        var files = Files(("boot", image));

        var result = FlashPreflight.Check(parts, files, _root, false, false, "FLASH-BOOT", "emmc");

        Assert.True(result.Ready);
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void CheckInvalidLunReportsPartitionError()
    {
        var image = WriteImage("boot.img", 4096);
        var parts = new[] { Part("boot", 13, 1, 8, 32768) };
        var files = Files(("boot", image));

        var result = FlashPreflight.Check(parts, files, _root, false, false, "FLASH-BOOT", "ufs");

        Assert.False(result.Ready);
        Assert.Contains(result.Errors, error => error.Contains("LUN 13", StringComparison.Ordinal));
        Assert.False(Assert.Single(result.Partitions).Ok);
    }

    [Fact]
    public void CheckWrongConfirmIsReportedWithoutBlockingCheck()
    {
        var image = WriteImage("boot.img", 4096);
        var parts = new[] { Part("boot", 0, 1, 8, 32768) };
        var files = Files(("boot", image));

        var result = FlashPreflight.Check(parts, files, _root, false, false, "WRONG", "ufs");

        Assert.True(result.Ok);
        Assert.False(result.Ready);
        Assert.Contains(result.Errors, error => error.Contains("无法识别", StringComparison.Ordinal));
        Assert.True(Assert.Single(result.Partitions).Ok);
    }

    [Fact]
    public void CheckMissingConfirmIsReported()
    {
        var image = WriteImage("boot.img", 4096);
        var parts = new[] { Part("boot", 0, 1, 8, 32768) };
        var files = Files(("boot", image));

        var result = FlashPreflight.Check(parts, files, _root, false, false, "", "ufs");

        Assert.False(result.Ready);
        Assert.Contains(result.Errors, error => error.Contains("FLASH-BOOT", StringComparison.Ordinal));
    }

    [Fact]
    public void CheckFormatDataAfterRequiresEraseToken()
    {
        var image = WriteImage("boot.img", 4096);
        var parts = new[] { Part("boot", 0, 1, 8, 32768) };
        var files = Files(("boot", image));

        var withoutErase = FlashPreflight.Check(parts, files, _root, false, true, "FLASH-BOOT", "ufs");
        Assert.False(withoutErase.Ready);
        Assert.Contains(withoutErase.Errors, error => error.Contains("ERASE", StringComparison.Ordinal));

        var withErase = FlashPreflight.Check(parts, files, _root, false, true, "FLASH-BOOT+ERASE", "ufs");
        Assert.True(withErase.Ready);
        Assert.Empty(withErase.Errors);
    }

    [Fact]
    public void CheckProtectLun5SkipsUserdataWithWarning()
    {
        var bootImage = WriteImage("boot.img", 4096);
        var parts = new[]
        {
            Part("userdata", 0, 20, 40, 32768),
            Part("boot", 0, 1, 8, 32768)
        };
        var files = Files(("boot", bootImage));

        var result = FlashPreflight.Check(parts, files, _root, true, false, "FLASH-BOOT", "ufs");

        Assert.True(result.Ready);
        Assert.Empty(result.Errors);
        Assert.Contains(result.Warnings, warning => warning.Contains("userdata", StringComparison.Ordinal));
        Assert.Contains("LUN5", result.Warnings[0], StringComparison.Ordinal);
        Assert.Equal(2, result.Partitions.Count);
        var userdata = result.Partitions.Single(p => p.Name == "userdata");
        Assert.True(userdata.Ok);
        Assert.Contains("跳过", userdata.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void CheckProtectLun5WithOnlyUserdataIsNotReady()
    {
        var parts = new[] { Part("userdata", 0, 20, 40, 32768) };

        var result = FlashPreflight.Check(parts, Files(), _root, true, false, "FLASH-BOOT", "ufs");

        Assert.False(result.Ready);
        Assert.Contains(result.Errors, error => error.Contains("保护规则跳过", StringComparison.Ordinal));
        Assert.Contains(result.Warnings, warning => warning.Contains("userdata", StringComparison.Ordinal));
    }

    [Fact]
    public void CheckManifestFailureUnderImagesPathIsReported()
    {
        var payload = new byte[4096];
        var image = WriteImage(Path.Combine("IMAGES", "boot.img"), payload);
        var imagesDir = Path.GetDirectoryName(image)!;
        File.WriteAllText(
            Path.Combine(_root, FirmwareIntegrityVerifier.ManifestName),
            new string('0', 32) + "  IMAGES/boot.img\n");
        var parts = new[] { Part("boot", 0, 1, 8, 32768) };
        var files = Files(("boot", "boot.img"));

        var result = FlashPreflight.Check(parts, files, imagesDir, false, false, "FLASH-BOOT", "ufs");

        Assert.False(result.Ready);
        Assert.Contains(result.Errors, error => error.Contains("固件清单校验失败", StringComparison.Ordinal));
        Assert.Contains(result.Errors, error => error.Contains("MD5", StringComparison.Ordinal));
    }

    [Fact]
    public void CheckManifestNextToAbsoluteFirstFileIsVerified()
    {
        var payload = new byte[4096];
        var image = WriteImage(Path.Combine("IMAGES", "boot.img"), payload);
        File.WriteAllText(
            Path.Combine(_root, FirmwareIntegrityVerifier.ManifestName),
            Md5Hex(payload) + "  IMAGES/boot.img\n");
        var parts = new[] { Part("boot", 0, 1, 8, 32768) };
        var files = Files(("boot", image));

        var result = FlashPreflight.Check(parts, files, null, false, false, "FLASH-BOOT", "ufs");

        Assert.True(result.Ready);
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void CheckNoPartitionsIsNotReady()
    {
        var result = FlashPreflight.Check(Array.Empty<PartitionEntry>(), Files(), _root, false, false, "FLASH-BOOT", "ufs");

        Assert.False(result.Ready);
        Assert.Contains(result.Errors, error => error.Contains("没有选择任何分区", StringComparison.Ordinal));
    }

    [Fact]
    public void CheckResultSerializesWithContractPropertyNames()
    {
        var image = WriteImage("boot.img", 4096);
        var result = FlashPreflight.Check(
            new[] { Part("boot", 0, 1, 8, 32768) }, Files(("boot", image)), _root, false, false, "FLASH-BOOT", "ufs");

        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(result));
        Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
        Assert.True(doc.RootElement.GetProperty("ready").GetBoolean());
        Assert.Equal(JsonValueKind.Array, doc.RootElement.GetProperty("errors").ValueKind);
        Assert.Equal(JsonValueKind.Array, doc.RootElement.GetProperty("warnings").ValueKind);
        var entry = doc.RootElement.GetProperty("partitions")[0];
        Assert.Equal("boot", entry.GetProperty("name").GetString());
        Assert.True(entry.GetProperty("ok").GetBoolean());
        Assert.Equal(JsonValueKind.String, entry.GetProperty("reason").ValueKind);
    }

    private static PartitionEntry Part(string name, int lun, ulong firstLba, ulong lastLba, ulong? sizeBytes = null)
    {
        var sectors = lastLba - firstLba + 1;
        return new PartitionEntry
        {
            Name = name,
            Lun = lun,
            FirstLBA = firstLba,
            LastLBA = lastLba,
            SizeBytes = sizeBytes ?? sectors * 4096UL,
        };
    }

    private static Dictionary<string, string> Files(params (string Name, string Path)[] entries)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, path) in entries)
        {
            map[name] = path;
        }
        return map;
    }

    private string WriteImage(string relativePath, int size) => WriteImage(relativePath, new byte[size]);

    private string WriteImage(string relativePath, byte[] payload)
    {
        var path = Path.Combine(_root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, payload);
        return path;
    }

    private static string Md5Hex(byte[] payload)
    {
#pragma warning disable CA5351 // The package manifest format mandates MD5.
        return Convert.ToHexString(MD5.HashData(payload)).ToLowerInvariant();
#pragma warning restore CA5351
    }
}