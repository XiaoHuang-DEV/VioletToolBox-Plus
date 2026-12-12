using System;
using System.Linq;

namespace Payload_Dumper_C_.Core;

/// <summary>
/// Pure zip-slip validation for generic ZIP entry export. A crafted archive may carry
/// entries like <c>../../evil.sh</c>, absolute paths, drive-letter paths or UNC paths;
/// the guard rejects them before the bridge hands the relative name to
/// <see cref="SafePath.CombineUnderRoot"/>, which stays rooted as the second layer.
/// </summary>
public static class ZipEntryPathGuard
{
    private static readonly char[] InvalidSegmentChars = { '<', '>', '"', '|', '?', '*', ':' };

    /// <summary>
    /// Validates an archive entry name for extraction. Returns the normalized forward-slash
    /// relative path on success; directories and traversal/absolute entries are rejected.
    /// </summary>
    public static bool TryValidate(string? entryName, out string safeRelative, out string reason)
    {
        safeRelative = string.Empty;
        reason = string.Empty;

        if (string.IsNullOrWhiteSpace(entryName))
        {
            reason = "条目名为空，已拒绝导出";
            return false;
        }

        var name = entryName.Trim();

        if (name.EndsWith('/') || name.EndsWith('\\'))
        {
            reason = "目录条目不支持导出";
            return false;
        }

        if (name.StartsWith('/') || name.StartsWith('\\'))
        {
            reason = "绝对路径条目已拒绝";
            return false;
        }

        if (name.Length >= 2 && name[1] == ':' && char.IsAsciiLetter(name[0]))
        {
            reason = "盘符路径条目已拒绝";
            return false;
        }

        var normalized = name.Replace('\\', '/');
        var segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);

        if (segments.Length == 0)
        {
            reason = "条目名无效，已拒绝";
            return false;
        }

        foreach (var segment in segments)
        {
            if (segment is "." or "..")
            {
                reason = "条目包含路径跳转段，已拒绝";
                return false;
            }

            foreach (var ch in segment)
            {
                if (char.IsControl(ch) || InvalidSegmentChars.Contains(ch))
                {
                    reason = "条目名包含非法字符，已拒绝";
                    return false;
                }
            }
        }

        safeRelative = string.Join('/', segments);
        return true;
    }
}
