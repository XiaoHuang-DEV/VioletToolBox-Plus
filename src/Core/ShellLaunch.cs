using System.Diagnostics;
using System.IO;

namespace VioletToolBox.Core;

/// <summary>
/// Fixed local shell entry points exposed through the bridge. Callers cannot supply
/// a path, command, or argument; the only targets are the bundled CMD console and
/// the system Device Manager.
/// </summary>
public static class ShellLaunch
{
    public const string CmdConsoleBatName = "CMD.bat";
    public const string DeviceManagerFileName = "mmc.exe";
    public const string DeviceManagerArguments = "devmgmt.msc";

    /// <summary>
    /// Resolves the bundled console batch under <c>platform-tools</c>. Returns an
    /// empty string when the asset is missing; no caller path is accepted.
    /// </summary>
    public static string ResolveCmdConsolePath(string baseDirectory)
    {
        if (string.IsNullOrWhiteSpace(baseDirectory)) return string.Empty;
        var platformTools = Path.Combine(baseDirectory, "platform-tools");
        var bat = Path.Combine(platformTools, CmdConsoleBatName);
        return File.Exists(bat) ? Path.GetFullPath(bat) : string.Empty;
    }

    /// <summary>Builds the start info for the bundled CMD console.</summary>
    public static ProcessStartInfo CreateCmdConsoleStartInfo(string cmdBatPath)
    {
        if (string.IsNullOrWhiteSpace(cmdBatPath))
            throw new InvalidOperationException("未找到 CMD.bat 文件");
        return new ProcessStartInfo
        {
            FileName = cmdBatPath,
            WorkingDirectory = Path.GetDirectoryName(cmdBatPath) ?? string.Empty,
            UseShellExecute = true
        };
    }

    /// <summary>Builds the start info for the system Device Manager.</summary>
    public static ProcessStartInfo CreateDeviceManagerStartInfo(bool elevated)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = DeviceManagerFileName,
            Arguments = DeviceManagerArguments,
            UseShellExecute = true
        };
        if (elevated) startInfo.Verb = "runas";
        return startInfo;
    }
}
