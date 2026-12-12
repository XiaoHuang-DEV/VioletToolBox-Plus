namespace VioletToolBox.Core;

/// <summary>
/// Pure assembly of the scrcpy <c>--window-title</c> string from the selected
/// device-info fields. Field order, prefix formatting and sanitization live here
/// so the rules are unit-testable without a device. Missing values are skipped
/// rather than faked; an empty selection falls back to the app title.
/// </summary>
public static class MirrorTitleBuilder
{
    public const string DefaultTitle = "紫罗兰工具箱";

    /// <summary>Fixed display order of the ten selectable title fields.</summary>
    public static readonly string[] FieldOrder =
    {
        "deviceCode",
        "androidVersion",
        "slot",
        "serial",
        "deviceName",
        "buildInfo",
        "unlock",
        "batteryTemp",
        "batteryLevel",
        "storage"
    };

    /// <summary>
    /// Builds the window title from the supplied field values. Unknown keys are
    /// ignored; blank values are dropped. Quotes, carriage returns and newlines
    /// are neutralized so the assembled string can never break the scrcpy
    /// argument boundary.
    /// </summary>
    public static string Build(IReadOnlyDictionary<string, string?>? parts)
    {
        var segments = new List<string>();
        foreach (var key in FieldOrder)
        {
            if (parts is null || !parts.TryGetValue(key, out var raw)) continue;
            var value = Sanitize(raw);
            if (string.IsNullOrWhiteSpace(value)) continue;
            segments.Add(Format(key, value));
        }

        return segments.Count == 0 ? DefaultTitle : string.Join("_", segments);
    }

    private static string Sanitize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        return value.Replace("\"", "'").Replace("\r", " ").Replace("\n", " ").Trim();
    }

    private static string Format(string key, string value) => key switch
    {
        "slot" => $"槽位{value.ToUpperInvariant()}",
        "androidVersion" => $"安卓{value}",
        "serial" => $"序列号{value}",
        "deviceCode" => $"代号{value}",
        _ => value
    };
}
