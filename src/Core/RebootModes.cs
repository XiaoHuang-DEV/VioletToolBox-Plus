using System.Collections.Generic;

namespace VioletToolBox.Core;

/// <summary>
/// Pure normalization for the device reboot mode accepted by the bridge.
/// The alias mapping and whitelist live here so they can be unit-tested
/// without constructing a WPF window.
/// </summary>
public static class RebootModes
{
    private static readonly HashSet<string> Allowed = new(StringComparer.OrdinalIgnoreCase)
    {
        "system", "bootloader", "recovery", "edl", "fastboot"
    };

    /// <summary>
    /// Trims the leading <c>reboot</c> prefix, applies the legacy alias mapping,
    /// and returns the whitelisted mode. Throws for anything outside the whitelist.
    /// </summary>
    public static string Normalize(string? mode)
    {
        var value = (mode ?? string.Empty).Trim();
        if (value.StartsWith("reboot", StringComparison.OrdinalIgnoreCase))
            value = value["reboot".Length..].Trim();
        if (string.IsNullOrEmpty(value))
            value = "system";

        value = value.ToLowerInvariant();

        value = value switch
        {
            "fastboot" => "bootloader",
            "fastbootd" => "fastboot",
            _ => value
        };

        if (!Allowed.Contains(value))
            throw new InvalidOperationException($"不支持的重启模式: {mode}");

        return value;
    }
}
