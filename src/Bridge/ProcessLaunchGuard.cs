using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;

namespace VioletToolBox.Bridge
{
    /// <summary>
    /// Shared child-process launch wrapper. A start failure is translated into a Chinese
    /// structured error for the bridge caller; the Win32 message, absolute executable path
    /// and working directory are never propagated, and the original exception is kept only
    /// for the local diagnostic log.
    /// </summary>
    internal static class ProcessLaunchGuard
    {
        /// <summary>Chinese fallback message returned when the child process cannot be launched.</summary>
        public const string LaunchFailureMessage =
            "外部程序启动失败：未找到可执行文件或工具不可运行，请检查工具链是否完整安装后重试";

        /// <summary>Starts the process described by <paramref name="psi"/> and wraps start failures.</summary>
        public static Process Start(ProcessStartInfo psi)
        {
            var process = new Process { StartInfo = psi };
            return Start(process);
        }

        /// <summary>Starts an already constructed <paramref name="process"/> and wraps start failures.</summary>
        public static Process Start(Process process)
        {
            try
            {
                process.Start();
                return process;
            }
            catch (InvalidOperationException)
            {
                // Already a structured bridge error; leave it untouched.
                throw;
            }
            catch (Exception ex) when (ex is Win32Exception or FileNotFoundException or NotSupportedException or IOException or ArgumentException)
            {
                throw new InvalidOperationException(LaunchFailureMessage, ex);
            }
        }
    }
}
