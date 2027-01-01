using System;
using System.IO;
using System.Linq;
using VioletToolBox.Patch;
using Xunit;

namespace VioletToolBox.Tests;

public sealed class PatchResourceResolverTests
{
    private static bool DirSet(System.Collections.Generic.HashSet<string> dirs, string path) => dirs.Contains(Path.GetFullPath(path));
    private static bool FileSet(System.Collections.Generic.HashSet<string> files, string path) => files.Contains(Path.GetFullPath(path));

    // ── KernelPatch root ────────────────────────────────────────────────────
    [Fact]
    public void KernelPatchRootMissingDirectoryThrows()
    {
        var dirs = new System.Collections.Generic.HashSet<string>();
        var ex = Assert.Throws<DirectoryNotFoundException>(
            () => KernelPatchResource.ResolveRoot("/base", p => DirSet(dirs, p)));
        Assert.Contains("KernelPatch", ex.Message);
    }

    [Fact]
    public void KernelPatchRootPrefersPublishedLayoutThenVendorLayout()
    {
        var published = Path.GetFullPath("/base/KernelPatch");
        var vendor = Path.GetFullPath("/base/vendor/KernelPatch");
        var dirs = new System.Collections.Generic.HashSet<string> { published, vendor };
        Assert.Equal(published, Path.GetFullPath(KernelPatchResource.ResolveRoot("/base", p => DirSet(dirs, p))));
        dirs.Remove(published);
        Assert.Equal(vendor, Path.GetFullPath(KernelPatchResource.ResolveRoot("/base", p => DirSet(dirs, p))));
    }

    [Fact]
    public void KernelPatchReportsMissingKptools()
    {
        var root = Path.GetFullPath("/base/KernelPatch");
        var files = new System.Collections.Generic.HashSet<string>();
        var ex = Assert.Throws<FileNotFoundException>(
            () => KernelPatchResource.EnsureResources("APatch", root, p => FileSet(files, p)));
        Assert.Contains(KernelPatchResource.KptoolsFileName, ex.FileName);
    }

    [Fact]
    public void KernelPatchSelectsFkpimgForFolkPatchAndReportsMissing()
    {
        var root = Path.GetFullPath("/base/KernelPatch");
        var files = new System.Collections.Generic.HashSet<string>
        {
            Path.Combine(root, KernelPatchResource.KptoolsFileName),
            Path.Combine(root, KernelPatchResource.AkpimgFileName),
        };
        var ex = Assert.Throws<FileNotFoundException>(
            () => KernelPatchResource.EnsureResources("FolkPatch", root, p => FileSet(files, p)));
        Assert.Contains("fkpimg", ex.FileName);
    }

    [Fact]
    public void KernelPatchAcceptsApatchWithAkpimg()
    {
        var root = Path.GetFullPath("/base/KernelPatch");
        var files = new System.Collections.Generic.HashSet<string>
        {
            Path.Combine(root, KernelPatchResource.KptoolsFileName),
            Path.Combine(root, KernelPatchResource.AkpimgFileName),
        };
        var (kptools, kpimg) = KernelPatchResource.EnsureResources("APatch", root, p => FileSet(files, p));
        Assert.EndsWith(KernelPatchResource.KptoolsFileName, kptools);
        Assert.EndsWith("akpimg", kpimg);
    }

    [Theory]
    [InlineData("APatch")]
    [InlineData("FolkPatch")]
    public void KernelPatchRejectsInitBoot(string scheme)
    {
        Assert.Throws<InvalidOperationException>(
            () => KernelPatchResource.EnsureBootImage("C:/x/init_boot.img", scheme));
    }

    [Fact]
    public void KernelPatchAllowsInitBootForNonKpScheme()
    {
        KernelPatchResource.EnsureBootImage("C:/x/init_boot.img", "KernelSU LKM");
    }

    // ── LKM root ────────────────────────────────────────────────────────────
    [Fact]
    public void LkmRootMissingDirectoryThrows()
    {
        var dirs = new System.Collections.Generic.HashSet<string>();
        Assert.Throws<DirectoryNotFoundException>(
            () => LkmPatchResource.ResolveRoot("/base", p => DirSet(dirs, p)));
    }

    [Fact]
    public void LkmReportsMissingKsud()
    {
        var root = Path.GetFullPath("/base/LKM_Patch");
        var files = new System.Collections.Generic.HashSet<string>();
        var ex = Assert.Throws<FileNotFoundException>(
            () => LkmPatchResource.SelectModulePath("KernelSU LKM", "android14-6.1", root, p => FileSet(files, p)));
        Assert.Contains(LkmPatchResource.KsudFileName, ex.FileName);
    }

    [Theory]
    [InlineData("android14", false)]
    [InlineData("6.1", false)]
    [InlineData("", false)]
    public void LkmRejectsInvalidKmiBeforeProbingFiles(string kmi, bool _)
    {
        var root = Path.GetFullPath("/base/LKM_Patch");
        Assert.Throws<InvalidOperationException>(
            () => LkmPatchResource.SelectModulePath("KernelSU LKM", kmi, root, p => true));
    }

    [Fact]
    public void LkmRejectsUnmatchedKmiInsteadOfPickingNearby()
    {
        var root = Path.GetFullPath("/base/LKM_Patch");
        var files = new System.Collections.Generic.HashSet<string>
        {
            Path.Combine(root, LkmPatchResource.KsudFileName),
            Path.Combine(root, "KernelSU", "android14-6.1_kernelsu.ko"),
        };
        var ex = Assert.Throws<FileNotFoundException>(
            () => LkmPatchResource.SelectModulePath("KernelSU LKM", "android15-6.6", root, p => FileSet(files, p)));
        Assert.Contains("android15-6.6", ex.FileName);
    }

    [Theory]
    [InlineData("ReSukiSU LKM", "ReSukiSU")]
    [InlineData("SukiSU LKM", "SukiSU_Ultra")]
    [InlineData("KernelSU LKM", "KernelSU")]
    public void LkmMapsSchemeToFolder(string scheme, string folder)
    {
        Assert.Equal(folder, LkmPatchResource.ModuleFolder(scheme));
    }

    [Fact]
    public void LkmSelectsExactKmiKo()
    {
        var root = Path.GetFullPath("/base/LKM_Patch");
        var ko = Path.Combine(root, "SukiSU_Ultra", "android14-6.1_kernelsu.ko");
        var files = new System.Collections.Generic.HashSet<string>
        {
            Path.Combine(root, LkmPatchResource.KsudFileName),
            ko,
        };
        var selected = LkmPatchResource.SelectModulePath("SukiSU LKM", "android14-6.1", root, p => FileSet(files, p));
        Assert.Equal(Path.GetFullPath(ko), selected);
    }

    // ── Platform suffix and executable bit ───────────────────────────────────

    [Fact]
    public void FileNamesCarryPlatformSuffix()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.EndsWith(".exe", KernelPatchResource.KptoolsFileName);
            Assert.EndsWith(".exe", LkmPatchResource.KsudFileName);
        }
        else
        {
            Assert.DoesNotContain(".exe", KernelPatchResource.KptoolsFileName);
            Assert.DoesNotContain(".exe", LkmPatchResource.KsudFileName);
        }
    }

    [Fact]
    public void MissingResourceMessageFollowsPlatformName()
    {
        var root = Path.GetFullPath("/base/KernelPatch");
        var files = new System.Collections.Generic.HashSet<string>();
        var ex = Assert.Throws<FileNotFoundException>(
            () => KernelPatchResource.EnsureResources("APatch", root, p => FileSet(files, p)));
        Assert.Contains(KernelPatchResource.KptoolsFileName, ex.Message);
    }

    [Fact]
    public void NonWindowsToolRestoresOwnerExecuteBit()
    {
        if (OperatingSystem.IsWindows()) return;

        var dir = Path.Combine(Path.GetTempPath(), "vtoolbox-exec-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var tool = Path.Combine(dir, KernelPatchResource.KptoolsFileName);
            File.WriteAllText(tool, "#!/bin/sh\n");
            File.SetUnixFileMode(tool, UnixFileMode.UserRead | UnixFileMode.UserWrite);

            ExecutableBitGuard.EnsureExecutable(tool);

            var mode = File.GetUnixFileMode(tool);
            Assert.True((mode & UnixFileMode.UserExecute) != 0);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
