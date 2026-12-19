using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using OplusEdlTool.Services;
using Xunit;

namespace VioletToolBox.Tests;

public sealed class FirmwareIntegrityVerifierTests : IDisposable
{
    private readonly string _root;

    public FirmwareIntegrityVerifierTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "vtb-integrity-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    [Fact]
    public void VerifyAcceptsMatchingManifest()
    {
        var payload = Path.Combine(_root, "IMAGES", "boot.img");
        Directory.CreateDirectory(Path.GetDirectoryName(payload)!);
        File.WriteAllText(payload, "boot-image");
        File.WriteAllText(
            Path.Combine(_root, FirmwareIntegrityVerifier.ManifestName),
            $"{Md5("boot-image")}  IMAGES/boot.img\n");

        var result = FirmwareIntegrityVerifier.Verify(_root);

        Assert.True(result.Ok);
        Assert.Equal(1, result.Entries);
        Assert.Empty(result.Errors);
        Assert.Equal(1, result.Verified);
    }

    [Fact]
    public void VerifyRejectsMismatchedHash()
    {
        var payload = Path.Combine(_root, "IMAGES", "boot.img");
        Directory.CreateDirectory(Path.GetDirectoryName(payload)!);
        File.WriteAllText(payload, "tampered");
        File.WriteAllText(
            Path.Combine(_root, FirmwareIntegrityVerifier.ManifestName),
            $"{Md5("original")}  IMAGES/boot.img\n");

        var result = FirmwareIntegrityVerifier.Verify(_root);

        Assert.False(result.Ok);
        Assert.Contains(result.Errors, error => error.Contains("MD5", StringComparison.Ordinal));
    }

    [Fact]
    public void VerifyRejectsTraversalPath()
    {
        File.WriteAllText(
            Path.Combine(_root, FirmwareIntegrityVerifier.ManifestName),
            $"{Md5("outside")}  ../outside.bin\n");

        var result = FirmwareIntegrityVerifier.Verify(_root);

        Assert.False(result.Ok);
        Assert.Contains(result.Errors, error => error.Contains("越界", StringComparison.Ordinal));
    }

    [Fact]
    public void VerifyResolvesImagesSubdirectoryToPackageRoot()
    {
        var images = Path.Combine(_root, "IMAGES");
        Directory.CreateDirectory(images);
        File.WriteAllText(Path.Combine(images, "system.img"), "system");
        File.WriteAllText(
            Path.Combine(_root, FirmwareIntegrityVerifier.ManifestName),
            $"{Md5("system")}  IMAGES/system.img\n");

        Assert.True(FirmwareIntegrityVerifier.HasManifest(images));
        Assert.True(FirmwareIntegrityVerifier.Verify(images).Ok);
    }

    [Fact]
    public void ComputeFingerprintIsStableAndChangesWithContent()
    {
        var payload = Path.Combine(_root, "IMAGES", "boot.img");
        Directory.CreateDirectory(Path.GetDirectoryName(payload)!);
        File.WriteAllText(payload, "boot-image");

        var first = FirmwareIntegrityVerifier.ComputeFingerprint(_root);
        var second = FirmwareIntegrityVerifier.ComputeFingerprint(_root);
        Assert.StartsWith("sha256:", first, StringComparison.Ordinal);
        Assert.Equal(first, second);

        File.WriteAllText(payload, "boot-image-modified");
        var changed = FirmwareIntegrityVerifier.ComputeFingerprint(_root);
        Assert.NotEqual(first, changed);
    }

    private static string Md5(string content)
    {
#pragma warning disable CA5351 // The package manifest format mandates MD5.
        var hash = MD5.HashData(System.Text.Encoding.UTF8.GetBytes(content));
#pragma warning restore CA5351
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
