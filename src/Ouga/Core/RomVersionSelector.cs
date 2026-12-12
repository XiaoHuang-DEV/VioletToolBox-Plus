using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace WpfApp1.Ouga;

/// <summary>
/// Semantic version selector for the Super hard-brick repair channel (OUGA-20).
/// Replaces the legacy "last list entry" pick with semantic-version ordering plus a
/// stable/enterprise track preference: stable builds outrank enterprise builds at
/// the same version, and entries without a parseable version never displace a
/// parseable one. Pure: operates on an in-memory list.
/// </summary>
public static class RomVersionSelector
{
    private static readonly Regex SemanticVersion = new(
        @"(?<!\d)\d+(?:\.\d+){1,5}(?!\d)",
        RegexOptions.Compiled);

    private static int[]? ExtractSemanticVersion(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;

        int[]? best = null;
        foreach (Match match in SemanticVersion.Matches(text))
        {
            var parts = match.Value
                .Split('.')
                .Select(part => int.TryParse(part, out var value) ? value : 0)
                .ToArray();
            // Prefer the longest component run when the text holds several numbers
            // (e.g. "ColorOS 15.0.0 15.0.0.705").
            if (best == null || parts.Length > best.Length)
                best = parts;
        }

        return best;
    }

    private static int TrackRank(string version)
    {
        if (version.Contains("稳定版", StringComparison.OrdinalIgnoreCase) ||
            version.Contains("stable", StringComparison.OrdinalIgnoreCase))
            return 2;
        if (version.Contains("企业版", StringComparison.OrdinalIgnoreCase) ||
            version.Contains("company", StringComparison.OrdinalIgnoreCase) ||
            version.Contains("enterprise", StringComparison.OrdinalIgnoreCase))
            return 0;
        return 1;
    }

    private sealed class SemverArrayComparer : IComparer<int[]>
    {
        public int Compare(int[]? left, int[]? right)
        {
            if (left != null && right != null)
            {
                var length = Math.Max(left.Length, right.Length);
                for (var i = 0; i < length; i++)
                {
                    var comparison = (i < left.Length ? left[i] : 0)
                        .CompareTo(i < right.Length ? right[i] : 0);
                    if (comparison != 0) return comparison;
                }
                return 0;
            }
            return left != null ? -1 : right != null ? 1 : 0;
        }
    }

    /// <summary>
    /// Returns the version to download: highest parseable semantic version, stable
    /// track preferred on ties, original list order kept as the final tiebreak.
    /// Falls back to the raw last entry when nothing parses (legacy contract).
    /// </summary>
    public static string SelectLatest(IReadOnlyList<string> versions)
    {
        ArgumentNullException.ThrowIfNull(versions);
        if (versions.Count == 0)
            throw new InvalidOperationException("云端没有该机型的售后包版本");

        var parsed = versions
            .Select((version, index) => new
            {
                Version = version,
                Index = index,
                Semantic = ExtractSemanticVersion(version)
            })
            .Where(item => item.Semantic != null)
            .OrderBy(item => item.Semantic!, new SemverArrayComparer())
            .ThenBy(item => TrackRank(item.Version))
            .ThenBy(item => item.Index)
            .Select(item => item.Version)
            .ToList();

        return parsed.LastOrDefault() ?? versions[versions.Count - 1];
    }
}
