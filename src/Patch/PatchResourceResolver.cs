using System;
using System.IO;
using VioletToolBox.Core.Platform;

namespace VioletToolBox.Patch
{
    /// <summary>
    /// Resolves and validates the bundled KernelPatch resources (kptools, akpimg,
    /// fkpimg, msys runtime DLLs). Resolution prefers the published `KernelPatch/` next
    /// to the executable and falls back to the dev-layout `vendor/KernelPatch/` under
    /// the base directory. The executable file name carries the platform suffix:
    /// `.exe` on Windows, bare name elsewhere. Missing files are reported by name
    /// instead of being guessed.
    /// </summary>
    public static class KernelPatchResource
    {
        /// <summary>kptools executable name for the host OS (`.exe` on Windows, bare elsewhere).</summary>
        public static string KptoolsFileName => PlatformInfo.ToolFileName(ToolNames.Kptools);
        public const string AkpimgFileName = "akpimg";
        public const string FkpimgFileName = "fkpimg";

        /// <summary>Ordered candidate roots for the KernelPatch bundle.</summary>
        public static string[] CandidateRoots(string baseDirectory) => new[]
        {
            Path.Combine(baseDirectory, "KernelPatch"),
            Path.Combine(baseDirectory, "vendor", "KernelPatch"),
        };

        /// <summary>Finds an existing KernelPatch root; throws naming the searched candidates.</summary>
        public static string ResolveRoot(string? baseDirectory, Func<string, bool>? directoryExists = null)
        {
            var exists = directoryExists ?? Directory.Exists;
            foreach (var root in CandidateRoots(baseDirectory ?? PlatformInfo.ApplicationRootDirectory))
            {
                if (exists(root)) return root;
            }
            throw new DirectoryNotFoundException(
                $"未找到 KernelPatch 资源目录（{KptoolsFileName} / akpimg / fkpimg），请确认资源已随程序发布");
        }

        /// <summary>
        /// Picks the kpimg for the scheme and validates that kptools and the kpimg
        /// both exist. Each missing file produces a distinct FileNotFoundException.
        /// On non-Windows the tool's execute bit is restored when absent.
        /// </summary>
        public static (string KptoolsPath, string KpimgPath) EnsureResources(
            string? scheme, string root, Func<string, bool>? fileExists = null)
        {
            var exists = fileExists ?? File.Exists;
            var kptoolsPath = Path.Combine(root, KptoolsFileName);
            if (!exists(kptoolsPath))
                throw new FileNotFoundException($"未找到 KernelPatch 修补器 {KptoolsFileName}", kptoolsPath);

            var kpimgName = string.Equals(scheme, PatchScheme.FolkPatch, StringComparison.OrdinalIgnoreCase)
                ? FkpimgFileName
                : AkpimgFileName;
            var kpimgPath = Path.Combine(root, kpimgName);
            if (!exists(kpimgPath))
                throw new FileNotFoundException(
                    $"未找到 {scheme} 内核补丁文件 {kpimgName}", kpimgPath);

            ExecutableBitGuard.EnsureExecutable(kptoolsPath);
            return (kptoolsPath, kpimgPath);
        }

        /// <summary>KernelPatch schemes only accept boot.img; init_boot.img is rejected outright.</summary>
        public static void EnsureBootImage(string? sourceImagePath, string? scheme)
        {
            if (!PatchScheme.IsKernelPatchScheme(scheme)) return;
            var fileName = Path.GetFileName(sourceImagePath?.Trim() ?? string.Empty);
            if (fileName.Contains("init_boot", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"{scheme} 只能修补 boot.img，不能使用 init_boot.img");
        }
    }

    /// <summary>
    /// Resolves and validates the bundled LKM_Patch resources (ksud plus the
    /// KernelSU / ReSukiSU / SukiSU_Ultra KMI kernel objects). A KMI that has no
    /// matching .ko is rejected instead of falling back to a nearby build.
    /// </summary>
    public static class LkmPatchResource
    {
        /// <summary>ksud executable name for the host OS (`.exe` on Windows, bare elsewhere).</summary>
        public static string KsudFileName => PlatformInfo.ToolFileName(ToolNames.Ksud);

        /// <summary>Ordered candidate roots for the LKM_Patch bundle.</summary>
        public static string[] CandidateRoots(string baseDirectory) => new[]
        {
            Path.Combine(baseDirectory, "LKM_Patch"),
            Path.Combine(baseDirectory, "vendor", "LKM_Patch"),
        };

        /// <summary>Finds an existing LKM_Patch root; throws naming the searched candidates.</summary>
        public static string ResolveRoot(string? baseDirectory, Func<string, bool>? directoryExists = null)
        {
            var exists = directoryExists ?? Directory.Exists;
            foreach (var root in CandidateRoots(baseDirectory ?? PlatformInfo.ApplicationRootDirectory))
            {
                if (exists(root)) return root;
            }
            throw new DirectoryNotFoundException(
                $"未找到 LKM_Patch 资源目录（{KsudFileName} 与 KMI 模块），请确认资源已随程序发布");
        }

        /// <summary>Maps a scheme to its KMI folder inside LKM_Patch.</summary>
        public static string ModuleFolder(string? scheme)
        {
            if (string.Equals(scheme, PatchScheme.ReSukiSuLkm, StringComparison.OrdinalIgnoreCase)) return "ReSukiSU";
            if (string.Equals(scheme, PatchScheme.SukiSuLkm, StringComparison.OrdinalIgnoreCase)) return "SukiSU_Ultra";
            return "KernelSU";
        }

        /// <summary>Validates ksud and selects the exact KMI .ko; rejects unknown KMI.</summary>
        public static string SelectModulePath(string? scheme, string? kmi, string root, Func<string, bool>? fileExists = null)
        {
            if (!AutoRootKernelParser.IsValidKmi(kmi))
                throw new InvalidOperationException($"无效的 LKM KMI: {kmi}");

            var exists = fileExists ?? File.Exists;
            var ksudPath = Path.Combine(root, KsudFileName);
            if (!exists(ksudPath))
                throw new FileNotFoundException($"未找到 LKM 修补器 {KsudFileName}", ksudPath);

            var folder = ModuleFolder(scheme);
            var modulePath = Path.Combine(root, folder, kmi!.Trim() + "_kernelsu.ko");
            if (!exists(modulePath))
                throw new FileNotFoundException(
                    $"{scheme} 不支持当前 KMI {kmi}（缺少 {folder}/{kmi}_kernelsu.ko）", modulePath);

            ExecutableBitGuard.EnsureExecutable(ksudPath);
            return modulePath;
        }
    }
}
