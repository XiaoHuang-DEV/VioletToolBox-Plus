using System;
using System.IO;
using System.Linq;
using VioletToolBox.Core.Platform;
using Xunit;

namespace VioletToolBox.Tests;

/// <summary>
/// Covers bundled tool lookup: candidate order, fallback layouts, the structured
/// missing result and the expected path used by lazy existence checks.
/// </summary>
public sealed class ToolResolverTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vtb-resolver-" + Guid.NewGuid().ToString("N"));
    private readonly string _local = Path.Combine(Path.GetTempPath(), "vtb-resolver-local-" + Guid.NewGuid().ToString("N"));
    private readonly string _cache = Path.Combine(Path.GetTempPath(), "vtb-resolver-cache-" + Guid.NewGuid().ToString("N"));

    public ToolResolverTests()
    {
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(_local);
        Directory.CreateDirectory(_cache);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
        try { Directory.Delete(_local, recursive: true); }
        catch (IOException) { }
        try { Directory.Delete(_cache, recursive: true); }
        catch (IOException) { }
    }

    private void Touch(params string[] relative)
    {
        var parts = new string[relative.Length + 1];
        parts[0] = _root;
        Array.Copy(relative, 0, parts, 1, relative.Length);
        var full = Path.Combine(parts);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, string.Empty);
    }

    private void TouchLocal(string fileName)
    {
        Directory.CreateDirectory(_local);
        File.WriteAllText(Path.Combine(_local, fileName), string.Empty);
    }

    [Fact]
    public void AdbResolvesFromPlatformTools()
    {
        Touch("platform-tools", PlatformInfo.ToolFileName(ToolNames.Adb));

        var resolution = ToolResolver.Resolve(ToolNames.Adb, _root, _local, _cache);

        Assert.True(resolution.Found);
        Assert.Equal(Path.Combine(_root, "platform-tools", PlatformInfo.ToolFileName(ToolNames.Adb)), resolution.FullPath);
        Assert.Equal("platform-tools", resolution.Source);
    }

    [Fact]
    public void ScrcpyPrefersPlatformToolsOverLegacyLayouts()
    {
        Touch("platform-tools", PlatformInfo.ToolFileName(ToolNames.Scrcpy));
        Touch("scrcpy", PlatformInfo.ToolFileName(ToolNames.Scrcpy));

        var resolution = ToolResolver.Resolve(ToolNames.Scrcpy, _root, _local, _cache);

        Assert.True(resolution.Found);
        Assert.Equal("platform-tools", resolution.Source);
    }

    [Fact]
    public void ScrcpyFallsBackToScrcpyFolder()
    {
        Touch("scrcpy", PlatformInfo.ToolFileName(ToolNames.Scrcpy));
        Assert.Equal("scrcpy", ToolResolver.Resolve(ToolNames.Scrcpy, _root, _local, _cache).Source);
    }

    [Fact]
    public void ScrcpyAcceptsRootAndExeLayout()
    {
        Touch(PlatformInfo.ToolFileName(ToolNames.Scrcpy));
        Assert.Equal("应用根目录", ToolResolver.Resolve(ToolNames.Scrcpy, _root, _local, _cache).Source);

        File.Delete(Path.Combine(_root, PlatformInfo.ToolFileName(ToolNames.Scrcpy)));
        Touch("exe", "scrcpy", PlatformInfo.ToolFileName(ToolNames.Scrcpy));
        Assert.Equal(Path.Combine("exe", "scrcpy"), ToolResolver.Resolve(ToolNames.Scrcpy, _root, _local, _cache).Source);
    }

    [Fact]
    public void KptoolsFallsBackToVendorLayout()
    {
        Touch("vendor", "KernelPatch", PlatformInfo.ToolFileName(ToolNames.Kptools));

        var resolution = ToolResolver.Resolve(ToolNames.Kptools, _root, _local, _cache);

        Assert.True(resolution.Found);
        Assert.Equal(Path.Combine("vendor", "KernelPatch"), resolution.Source);
    }

    [Fact]
    public void KsudFallsBackToVendorLayout()
    {
        Touch("vendor", "LKM_Patch", PlatformInfo.ToolFileName(ToolNames.Ksud));

        var resolution = ToolResolver.Resolve(ToolNames.Ksud, _root, _local, _cache);

        Assert.True(resolution.Found);
        Assert.Equal(Path.Combine("vendor", "LKM_Patch"), resolution.Source);
    }

    [Fact]
    public void MagiskbootResolvesFromApplicationRoot()
    {
        Touch(PlatformInfo.ToolFileName(ToolNames.Magiskboot));

        var resolution = ToolResolver.Resolve(ToolNames.Magiskboot, _root, _local, _cache);

        Assert.True(resolution.Found);
        Assert.Equal("应用根目录", resolution.Source);
    }

    [Fact]
    public void MissingToolReturnsStructuredResultWithChineseReason()
    {
        var resolution = ToolResolver.Resolve(ToolNames.Adb, _root, _local, _cache);

        Assert.False(resolution.Found);
        Assert.Null(resolution.FullPath);
        Assert.Null(resolution.Source);
        Assert.Contains(PlatformInfo.ToolFileName(ToolNames.Adb), resolution.MissingReason);
        Assert.Contains("platform-tools", resolution.MissingReason);
    }

    [Fact]
    public void RequireResolvedPathThrowsWithMissingReason()
    {
        var resolution = ToolResolver.Resolve(ToolNames.Adb, _root, _local, _cache);

        var ex = Assert.Throws<InvalidOperationException>(() => resolution.RequireResolvedPath());
        Assert.Equal(resolution.MissingReason, ex.Message);
    }

    [Fact]
    public void ExpectedPathIsFirstCandidateRegardlessOfExistence()
    {
        var expected = ToolResolver.ExpectedPath(ToolNames.Fastboot, _root);

        Assert.Equal(Path.Combine(_root, "platform-tools", PlatformInfo.ToolFileName(ToolNames.Fastboot)), expected);
    }

    [Fact]
    public void UnknownLogicalNameReturnsMissingReason()
    {
        var resolution = ToolResolver.Resolve("ntool", _root, _local, _cache);

        Assert.False(resolution.Found);
        Assert.Contains("ntool", resolution.MissingReason);
    }

    [Fact]
    public void UserLocalDirectoryIsProbedAfterApplicationFolders()
    {
        Touch("platform-tools", PlatformInfo.ToolFileName(ToolNames.Adb));
        TouchLocal(PlatformInfo.ToolFileName(ToolNames.Adb));

        var resolution = ToolResolver.Resolve(ToolNames.Adb, _root, _local, _cache);

        Assert.True(resolution.Found);
        Assert.Equal("platform-tools", resolution.Source);
        Assert.Equal(Path.Combine(_root, "platform-tools", PlatformInfo.ToolFileName(ToolNames.Adb)), resolution.FullPath);
    }

    [Fact]
    public void SelfBuiltBinaryResolvesFromUserLocalDirectory()
    {
        TouchLocal(PlatformInfo.ToolFileName(ToolNames.Kptools));

        var resolution = ToolResolver.Resolve(ToolNames.Kptools, _root, _local, _cache);

        Assert.True(resolution.Found);
        Assert.Equal(ToolResolver.UserToolSource, resolution.Source);
        Assert.Equal(Path.Combine(_local, PlatformInfo.ToolFileName(ToolNames.Kptools)), resolution.FullPath);
    }

    [Fact]
    public void MissingReasonNamesTheUserLocalDirectory()
    {
        var resolution = ToolResolver.Resolve(ToolNames.Magiskboot, _root, _local, _cache);
        Assert.False(resolution.Found);

        var adb = ToolResolver.Resolve(ToolNames.Adb, _root, _local, _cache);
        Assert.False(adb.Found);
        Assert.Contains(_local, adb.MissingReason);
        Assert.Contains(ToolResolver.UserToolSource, adb.MissingReason);
    }

    [Fact]
    public void CachedToolResolvesFromProvisionerCacheAfterUserFolder()
    {
        if (PlatformInfo.IsWindows) return; // The runtime provisioner cache is macOS-only.

        var installDir = Path.Combine(_cache, "platform-tools");
        Directory.CreateDirectory(installDir);
        var adbName = PlatformInfo.ToolFileName(ToolNames.Adb);
        var fastbootName = PlatformInfo.ToolFileName(ToolNames.Fastboot);
        File.WriteAllText(Path.Combine(installDir, adbName), string.Empty);
        File.WriteAllText(Path.Combine(installDir, fastbootName), string.Empty);

        var resolution = ToolResolver.Resolve(ToolNames.Adb, _root, _local, _cache);

        Assert.True(resolution.Found);
        Assert.Equal("运行时缓存", resolution.Source);
        Assert.Equal(Path.GetFullPath(Path.Combine(installDir, adbName)), resolution.FullPath);

        TouchLocal(adbName);
        var overridden = ToolResolver.Resolve(ToolNames.Adb, _root, _local, _cache);
        Assert.Equal(ToolResolver.UserToolSource, overridden.Source);
    }
}
