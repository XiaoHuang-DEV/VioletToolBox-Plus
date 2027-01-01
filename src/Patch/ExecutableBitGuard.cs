using System;
using System.IO;

namespace VioletToolBox.Patch
{
    /// <summary>
    /// Non-Windows executable bit enforcement. Bundled tools may ship without a
    /// guaranteed +x mode; the owner execute bit is restored on first use. Windows
    /// ignores Unix mode bits entirely and exits early.
    /// </summary>
    public static class ExecutableBitGuard
    {
        /// <summary>
        /// Restores the owner execute bit on a non-Windows tool. A missing bit is
        /// repaired in place; when the repair itself fails the failure is surfaced as
        /// an explicit message instead of a silent launch. Probe-only call sites pass
        /// synthetic paths that do not exist on disk; existence has already been
        /// validated by the caller, so the guard skips them.
        /// </summary>
        public static void EnsureExecutable(string path)
        {
            if (OperatingSystem.IsWindows()) return;
            if (!File.Exists(path)) return;

            try
            {
                var mode = File.GetUnixFileMode(path);
                if ((mode & UnixFileMode.UserExecute) != 0) return;
                File.SetUnixFileMode(path, mode | UnixFileMode.UserExecute | UnixFileMode.GroupExecute);
            }
            catch (IOException ex)
            {
                throw new InvalidOperationException(
                    $"修补器 {Path.GetFileName(path)} 缺少可执行权限，请赋予执行权限后重试", ex);
            }
            catch (UnauthorizedAccessException ex)
            {
                throw new InvalidOperationException(
                    $"修补器 {Path.GetFileName(path)} 缺少可执行权限，请赋予执行权限后重试", ex);
            }
        }
    }
}
