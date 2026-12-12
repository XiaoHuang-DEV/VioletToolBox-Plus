using System;
using System.IO;

namespace VioletToolBox.Patch
{
    /// <summary>
    /// Plans the offline boot/init_boot patch without executing any PE binary.
    /// The cloud build cannot run kptools.exe / ksud.exe (Windows PE), so this type
    /// only assembles the partition choice, the command-line arguments, and the
    /// post-run artifact checks the bridge applies once the image exists on a real
    /// machine.
    /// </summary>
    public static class OfflinePatchPlan
    {
        /// <summary>Upstream init_boot marker size: an 8 MiB image is treated as init_boot.</summary>
        public const long InitBootSizeBytes = 8L * 1024L * 1024L;

        /// <summary>
        /// Chooses the target partition for a locally selected image. KernelPatch
        /// schemes always write boot; the size heuristic separates init_boot from boot
        /// for the Alpha/LKM family.
        /// </summary>
        public static string ResolvePartition(string? scheme, long sourceImageBytes)
        {
            if (PatchScheme.IsKernelPatchScheme(scheme)) return "boot";
            return sourceImageBytes == InitBootSizeBytes ? "init_boot" : "boot";
        }

        /// <summary>Builds the upstream output file name `<partition>_patched.img`.</summary>
        public static string OutputImageName(string partition) => partition + "_patched.img";

        /// <summary>kptools `unpack` invocation arguments (working dir = scratch copy).</summary>
        public static string KptoolsUnpackArgs(string workBootName = "boot.img") =>
            $"unpack \"{workBootName}\"";

        /// <summary>kptools kernel feature probe (`-f`) arguments.</summary>
        public static string KptoolsFlagsArgs(string kernelName = "kernel") =>
            $"-i \"{kernelName}\" -f";

        /// <summary>kptools patch-status / verify list (`-l`) arguments.</summary>
        public static string KptoolsListArgs(string kernelName = "kernel") =>
            $"-i \"{kernelName}\" -l";

        /// <summary>
        /// kptools patch arguments. FolkPatch passes the compatibility placeholder
        /// SuperKey `su`; APatch runs keyless (upstream ExecuteKernelPatchAsync).
        /// </summary>
        public static string KptoolsPatchArgs(string? scheme, string originalKernel = "kernel_original", string kpimg = "kpimg", string outputKernel = "kernel")
        {
            var baseArgs = $"-p -i \"{originalKernel}\" -k \"{kpimg}\" -o \"{outputKernel}\"";
            return string.Equals(scheme, PatchScheme.FolkPatch, StringComparison.OrdinalIgnoreCase)
                ? $"-p -i \"{originalKernel}\" -S \"su\" -k \"{kpimg}\" -o \"{outputKernel}\""
                : baseArgs;
        }

        /// <summary>kptools `repack` invocation arguments.</summary>
        public static string KptoolsRepackArgs(string workBootName = "boot.img") =>
            $"repack \"{workBootName}\"";

        /// <summary>ksud `boot-patch` arguments for the LKM family.</summary>
        public static string KsudBootPatchArgs(string sourceImage, string modulePath, string kmi, string outDirectory, string outFileName)
        {
            if (!AutoRootKernelParser.IsValidKmi(kmi))
                throw new InvalidOperationException($"无效的 LKM KMI: {kmi}。");
            return $"boot-patch -b \"{sourceImage}\" -m \"{modulePath}\" --kmi \"{kmi}\" --out \"{outDirectory}\" --out-name \"{outFileName}\"";
        }

        /// <summary>
        /// Validates a produced patch image: must exist and be non-empty. Used by the
        /// bridge after the (real-machine) tool runs; pure overloads accept probes.
        /// </summary>
        public static void ValidateArtifact(string? imagePath, Func<string, bool>? exists = null, Func<string, long>? length = null)
        {
            var probeExists = exists ?? File.Exists;
            var probeLength = length ?? (p => new FileInfo(p).Length);
            if (string.IsNullOrWhiteSpace(imagePath) || !probeExists(imagePath))
                throw new FileNotFoundException("修补流程未生成目标镜像。", imagePath);
            if (probeLength(imagePath!) <= 0)
                throw new FileNotFoundException("修补镜像为空文件。", imagePath);
        }
    }
}
