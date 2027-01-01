using System.Diagnostics;

namespace VioletToolBox.Core.Platform
{
    /// <summary>
    /// Platform-neutral description of a child process launch. Carries the executable,
    /// arguments, working directory and the hidden-window flag; Windows-only flags are
    /// applied by <see cref="ToStartInfo"/> instead of being set at every call site.
    /// </summary>
    public sealed record ProcessLaunchSpec
    {
        /// <summary>Resolved executable path or system command name.</summary>
        public string FileName { get; init; } = string.Empty;

        /// <summary>Command-line arguments as a single string.</summary>
        public string Arguments { get; init; } = string.Empty;

        /// <summary>Working directory for the child; null keeps the current directory.</summary>
        public string? WorkingDirectory { get; init; }

        /// <summary>Hide the child console window. Windows-only; ignored on other OSes.</summary>
        public bool CreateNoWindow { get; init; }

        /// <summary>Whether the shell launches the executable; defaults to direct process launch.</summary>
        public bool UseShellExecute { get; init; }

        /// <summary>Builds a process start info, applying the hidden-window flag only on Windows.</summary>
        public ProcessStartInfo ToStartInfo()
        {
            var psi = new ProcessStartInfo(FileName, Arguments)
            {
                WorkingDirectory = WorkingDirectory ?? string.Empty,
                UseShellExecute = UseShellExecute
            };
            if (PlatformInfo.IsWindows)
            {
                psi.CreateNoWindow = CreateNoWindow;
            }

            return psi;
        }
    }
}
