using System;

namespace VioletToolBox.Core;

/// <summary>
/// Pure A/B slot rules for fastboot <c>set_active</c>. Only slots <c>a</c> and <c>b</c>
/// are accepted; the opposite slot flips one to the other. Kept free of process access so
/// the guard and the computed target can be unit-tested.
/// </summary>
public static class FastbootSlot
{
    /// <summary>True when the slot is exactly <c>a</c> or <c>b</c> (case-insensitive).</summary>
    public static bool IsValid(string? slot)
    {
        var normalized = slot?.Trim().ToLowerInvariant();
        return normalized is "a" or "b";
    }

    /// <summary>
    /// Returns the opposite slot for a validated current slot; throws for anything outside
    /// a/b so the backend never forwards an unvalidated target to <c>set_active</c>.
    /// </summary>
    public static string Opposite(string? current)
    {
        var normalized = current?.Trim().ToLowerInvariant();
        return normalized switch
        {
            "a" => "b",
            "b" => "a",
            _ => throw new InvalidOperationException($"无法由当前槽位计算对侧槽位: {current}")
        };
    }
}
