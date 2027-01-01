using System;
using System.IO;

namespace VioletToolBox.Bridge
{
    /// <summary>
    /// Local/device path guards shared by the bridge. Local sources must be regular files
    /// (no directories, missing files, or reparse points); device-side paths must be absolute
    /// and free of traversal segments, control characters, and shell metacharacters.
    /// </summary>
    internal static class BridgePathPolicy
    {
        private static readonly char[] DeviceControlChars = { '\0', '\r', '\n', '\t' };

        private static readonly char[] DeviceShellMetachars =
        {
            ';', '&', '|', '$', '`', '>', '<', '"', '\'', '\\', '(', ')', '{', '}', '*', '?'
        };

        /// <summary>
        /// Resolves the path and rejects missing files, directories, device namespace
        /// entries, and any reparse point (symlink / junction / mount point). Returns the
        /// full local path on success.
        /// </summary>
        public static string EnsureRegularFile(string? path, string parameterName = "file")
        {
            if (string.IsNullOrWhiteSpace(path))
                throw new InvalidOperationException($"{parameterName} 文件路径不能为空");

            var trimmed = path.Trim();
            if (trimmed.StartsWith(@"\\.\", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"拒绝设备命名空间路径: {path}");

            string full;
            try
            {
                full = Path.GetFullPath(trimmed);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                throw new InvalidOperationException($"文件路径非法: {path}", ex);
            }

            if (!File.Exists(full))
                throw new InvalidOperationException($"文件不存在: {path}");
            if (Directory.Exists(full))
                throw new InvalidOperationException($"路径必须是文件，不能是目录: {path}");

            if (!IsRegularFile(full))
            {
                var attributes = File.GetAttributes(full);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidOperationException($"拒绝符号链接或重解析点文件: {path}");
                if (new FileInfo(full).LinkTarget != null)
                    throw new InvalidOperationException($"拒绝指向其他位置的链接文件: {path}");
                throw new InvalidOperationException($"文件必须是常规文件，不能是目录: {path}");
            }

            if (new FileInfo(full).Length == 0)
                throw new InvalidOperationException($"文件为 0 字节空文件，已拒绝: {path}");

            return full;
        }

        /// <summary>
        /// True when <paramref name="full"/> is an existing regular file: not a directory and
        /// not a reparse point / symbolic link. Callers must resolve to a full path first.
        /// </summary>
        public static bool IsRegularFile(string full)
        {
            if (!File.Exists(full) || Directory.Exists(full)) return false;
            var attributes = File.GetAttributes(full);
            if ((attributes & FileAttributes.ReparsePoint) != 0) return false;
            return new FileInfo(full).LinkTarget == null;
        }

        /// <summary>
        /// Validates an Android-side absolute path. Rejects relative paths, traversal
        /// segments, control characters, shell metacharacters, and option-like leading dashes.
        /// </summary>
        public static bool IsSafeDevicePath(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            var trimmed = path.Trim();
            if (trimmed.Length > 4096) return false;
            if (!trimmed.StartsWith("/", StringComparison.Ordinal)) return false;
            if (trimmed.StartsWith("-", StringComparison.Ordinal)) return false;
            if (trimmed.IndexOfAny(DeviceControlChars) >= 0) return false;
            if (trimmed.IndexOfAny(DeviceShellMetachars) >= 0) return false;

            var segments = trimmed.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
            foreach (var segment in segments)
            {
                if (segment is "." or "..") return false;
            }

            return true;
        }

        /// <summary>Throws an <see cref="InvalidOperationException"/> when the device path is unsafe.</summary>
        public static void RequireSafeDevicePath(string? path, string parameterName = "remote")
        {
            if (!IsSafeDevicePath(path))
                throw new InvalidOperationException(
                    $"{parameterName} 设备路径非法（需为绝对路径，无路径穿越/控制字符/shell 元字符）: {path}");
        }
    }
}
