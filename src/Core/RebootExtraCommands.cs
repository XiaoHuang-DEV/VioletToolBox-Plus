using System.Collections.Generic;

namespace VioletToolBox.Core;

/// <summary>Transport used to reach the device for an extra reboot-style command.</summary>
public enum RebootExtraTransport
{
    Adb,
    Fastboot
}

/// <summary>
/// One registered extra reboot-style action. The bridge dispatches only keys present in
/// <see cref="RebootExtraCommands"/>; unknown keys are rejected instead of falling through
/// to a generic shell path. Commands with a confirm word require the manual confirm word
/// before the backend issues the child process.
/// </summary>
public sealed record RebootExtraCommand(
    string Key,
    string DisplayName,
    RebootExtraTransport Transport,
    string Arguments,
    string? ConfirmWord);

/// <summary>
/// Whitelist for the home-page extra reboot actions beyond the normal ADB reboot modes:
/// <c>adb reboot sideload</c>, <c>fastboot oem edl</c> and <c>adb shell reboot -p</c>
/// (power off). Kept pure so the registry and confirm words can be unit-tested.
/// </summary>
public static class RebootExtraCommands
{
    public static readonly IReadOnlyList<RebootExtraCommand> All = new List<RebootExtraCommand>
    {
        new("sideload", "重启到 Sideload 模式", RebootExtraTransport.Adb, "reboot sideload", null),
        new("oem-edl", "进入 EDL（OEM EDL）", RebootExtraTransport.Fastboot, "oem edl", "OEM-EDL"),
        new("poweroff", "关机", RebootExtraTransport.Adb, "shell reboot -p", "POWEROFF"),
    };

    /// <summary>Looks up a registered command by key; unknown keys return false.</summary>
    public static bool TryGet(string? key, out RebootExtraCommand command)
    {
        command = null!;
        if (string.IsNullOrWhiteSpace(key)) return false;
        foreach (var entry in All)
        {
            if (entry.Key.Equals(key.Trim(), System.StringComparison.OrdinalIgnoreCase))
            {
                command = entry;
                return true;
            }
        }
        return false;
    }
}
