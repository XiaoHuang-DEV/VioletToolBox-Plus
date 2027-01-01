using System;
using System.Collections.Generic;
using System.Text;

namespace VioletToolBox.Patch
{
    /// <summary>
    /// Pure step definitions for the GKI repack. The legacy GKIPatch.bat drove a
    /// sequence of magiskboot invocations through cmd.exe; this plan describes the
    /// same steps as plain argument tokens so the runner can launch magiskboot
    /// directly on every platform. The real launch passes tokens through
    /// ProcessStartInfo.ArgumentList, which applies the OS quoting rules natively;
    /// <see cref="RenderCommandLine"/> mirrors those rules for diagnostics and the
    /// command-line contract tests.
    /// </summary>
    public static class GkiBuildPlan
    {
        /// <summary>Fixed scratch copy of the boot image inside the working directory.</summary>
        public const string BootImageName = "boot.img";

        /// <summary>Repacked image produced by magiskboot.</summary>
        public const string OutputImageName = "boot-new.img";

        /// <summary>Resolved kernel image inside the working directory.</summary>
        public const string KernelName = "kernel";

        /// <summary>skip_initramfs bytes matched by the initramfs hexpatch.</summary>
        public const string SkipInitramfsHex = "736B69705F696E697472616D6673";

        /// <summary>want_initramfs bytes written by the initramfs hexpatch.</summary>
        public const string WantInitramfsHex = "77616E745F696E697472616D6673";

        /// <summary>Kernel source variants probed in order when no explicit kernel was copied.</summary>
        public static IReadOnlyList<string> DecompressibleKernelVariants { get; } = new[]
        {
            "Image.gz", "Image.lz4", "Image.xz", "zImage",
        };

        /// <summary>magiskboot `unpack` arguments for the scratch boot image.</summary>
        public static IReadOnlyList<string> UnpackArgs(string bootImage) => new[] { "unpack", bootImage };

        /// <summary>magiskboot `dtb patch` arguments for one DTB blob.</summary>
        public static IReadOnlyList<string> DtbPatchArgs(string dtbFile) => new[] { "dtb", dtbFile, "patch" };

        /// <summary>magiskboot `decompress` arguments for a compressed kernel variant.</summary>
        public static IReadOnlyList<string> DecompressArgs(string source, string target) =>
            new[] { "decompress", source, target };

        /// <summary>magiskboot `hexpatch` arguments flipping the initramfs boot marker.</summary>
        public static IReadOnlyList<string> HexpatchArgs(string kernel) =>
            new[] { "hexpatch", kernel, SkipInitramfsHex, WantInitramfsHex };

        /// <summary>magiskboot `repack` arguments producing the output image.</summary>
        public static IReadOnlyList<string> RepackArgs(string bootImage, string outputImage) =>
            new[] { "repack", bootImage, outputImage };

        /// <summary>
        /// Renders tokens into a single command-line string following the host quoting
        /// rules. <paramref name="windows"/> selects the Win32 CommandLineToArgvW
        /// escaping; otherwise POSIX shell quoting is used.
        /// </summary>
        public static string RenderCommandLine(IReadOnlyList<string> arguments, bool windows)
        {
            ArgumentNullException.ThrowIfNull(arguments);
            var parts = new List<string>(arguments.Count);
            foreach (var argument in arguments)
            {
                parts.Add(windows ? QuoteWindows(argument) : QuotePosix(argument));
            }
            return string.Join(" ", parts);
        }

        private static string QuoteWindows(string argument)
        {
            var needsQuote = argument.Length == 0;
            foreach (var ch in argument)
            {
                if (ch == ' ' || ch == '\t' || ch == '"' || ch == '\\' || ch > 127)
                {
                    needsQuote = true;
                    break;
                }
            }
            if (!needsQuote) return argument;

            var sb = new StringBuilder(argument.Length + 2);
            sb.Append('"');
            var backslashes = 0;
            foreach (var ch in argument)
            {
                if (ch == '\\')
                {
                    backslashes++;
                    continue;
                }
                if (ch == '"')
                {
                    sb.Append('\\', backslashes * 2 + 1);
                    sb.Append('"');
                    backslashes = 0;
                    continue;
                }
                if (backslashes > 0)
                {
                    sb.Append('\\', backslashes);
                    backslashes = 0;
                }
                sb.Append(ch);
            }
            sb.Append('\\', backslashes * 2);
            sb.Append('"');
            return sb.ToString();
        }

        private static string QuotePosix(string argument)
        {
            var needsQuote = argument.Length == 0;
            foreach (var ch in argument)
            {
                if (!IsPosixSafe(ch))
                {
                    needsQuote = true;
                    break;
                }
            }
            if (!needsQuote) return argument;

            var sb = new StringBuilder(argument.Length + 2);
            sb.Append('\'');
            foreach (var ch in argument)
            {
                if (ch == '\'')
                {
                    sb.Append("'\\''");
                }
                else
                {
                    sb.Append(ch);
                }
            }
            sb.Append('\'');
            return sb.ToString();
        }

        private static bool IsPosixSafe(char ch)
        {
            return char.IsAsciiLetterOrDigit(ch) || ch switch
            {
                '-' or '.' or '_' or '/' or ':' or '=' or '%' or '+' or ',' => true,
                _ => false,
            };
        }
    }
}
