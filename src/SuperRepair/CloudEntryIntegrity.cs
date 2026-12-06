using System.Globalization;

namespace SuperFix.Services;

/// <summary>
/// One duplicate cloud-package candidate resolved by the service layer.
/// The service reads the actual decompressed bytes and supplies the size and
/// SHA-256 hex digest; this type carries no IO itself.
/// </summary>
public sealed record CloudEntryCandidate(string Name, int Depth, long Size, string? Sha256Hex);

/// <summary>
/// One entry parsed from a package checksum manifest (self-attested material;
/// only the file name and digest string are retained for coverage matching).
/// </summary>
public sealed record ManifestEntry(string FileName, string HashHex);

/// <summary>
/// Result of matching the files actually consumed by this run against a
/// parsed package manifest. <see cref="CoverageReport.ManifestRecognized"/>
/// is false when no manifest line could be parsed, so the caller can warn
/// that coverage was not checked instead of reporting a clean result.
/// </summary>
public sealed record CoverageReport(bool ManifestRecognized, IReadOnlyList<string> MissingFiles);

/// <summary>
/// Duplicate-entry resolution and manifest coverage rules for cloud super
/// packages. Kept free of IO and WPF dependencies so the decision logic can
/// be exercised by focused unit tests.
/// </summary>
public static class CloudEntryIntegrity
{
    private const int HashPrefixLength = 12;

    /// <summary>
    /// Picks the single candidate to keep among same-named package entries.
    /// Fail-closed: mismatched sizes, differing content digests, or an
    /// unreadable candidate all raise <see cref="InvalidDataException"/>
    /// instead of silently selecting the shallowest path.
    /// </summary>
    /// <param name="candidates">Candidates already grouped by file name, ordered by path depth.</param>
    /// <param name="groupName">Group file name, used in the diagnostic message.</param>
    /// <param name="kind">Human-readable entry kind, used in the diagnostic message.</param>
    /// <returns>Index of the selected candidate within <paramref name="candidates"/>.</returns>
    public static int ResolveUniqueCandidate(
        IReadOnlyList<CloudEntryCandidate> candidates,
        string groupName,
        string kind)
    {
        ArgumentNullException.ThrowIfNull(candidates);

        if (candidates.Count == 0)
        {
            throw new InvalidDataException($"售后包中 {kind} 组 \"{groupName}\" 没有候选条目");
        }

        if (candidates.Count == 1)
        {
            return 0;
        }

        long firstSize = candidates[0].Size;
        if (candidates.Any(candidate => candidate.Size != firstSize))
        {
            throw new InvalidDataException(BuildMismatchMessage(groupName, kind, candidates, "解压大小"));
        }

        // An unreadable candidate cannot be proven identical to the others.
        if (candidates.Any(candidate => string.IsNullOrWhiteSpace(candidate.Sha256Hex)))
        {
            throw new InvalidDataException(
                $"售后包中同名 {kind} \"{groupName}\" 存在无法读取内容的候选条目，已拒绝选择");
        }

        string firstHash = candidates[0].Sha256Hex!;
        bool contentMatches = candidates.Skip(1).All(candidate =>
            string.Equals(candidate.Sha256Hex, firstHash, StringComparison.OrdinalIgnoreCase));
        if (!contentMatches)
        {
            throw new InvalidDataException(BuildMismatchMessage(groupName, kind, candidates, "SHA-256"));
        }

        // Identical content: keep the shallowest path. Input order wins on ties.
        int best = 0;
        for (int i = 1; i < candidates.Count; i++)
        {
            if (candidates[i].Depth < candidates[best].Depth)
            {
                best = i;
            }
        }

        return best;
    }

    /// <summary>
    /// Parses the accepted checksum-manifest line formats:
    /// <c>&lt;hex&gt;  &lt;path&gt;</c>, <c>&lt;hex&gt; *&lt;path&gt;</c>,
    /// and <c>&lt;path&gt;: &lt;hex&gt;</c>. Unknown line shapes are skipped;
    /// this method never fabricates a digest or a file name.
    /// </summary>
    public static IReadOnlyList<ManifestEntry> ParseManifestLines(IEnumerable<string> lines)
    {
        var entries = new List<ManifestEntry>();
        if (lines is null)
        {
            return entries;
        }

        foreach (string rawLine in lines)
        {
            string line = (rawLine ?? string.Empty).Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            if (TryParseManifestLine(line, out string path, out string hash))
            {
                string fileName = NormalizeFileName(path);
                if (fileName.Length > 0)
                {
                    entries.Add(new ManifestEntry(fileName, hash));
                }
            }
        }

        return entries;
    }

    /// <summary>
    /// Checks whether every consumed file name appears in the manifest.
    /// Matching is path-separator and case insensitive, and compares file
    /// names only because manifest paths may be package-relative full paths.
    /// </summary>
    public static CoverageReport CheckCoverage(
        IReadOnlyList<ManifestEntry> manifest,
        IReadOnlyList<string> consumedFileNames)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(consumedFileNames);

        if (manifest.Count == 0)
        {
            return new CoverageReport(false, Array.Empty<string>());
        }

        var covered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (ManifestEntry entry in manifest)
        {
            covered.Add(entry.FileName);
        }

        string[] missing = consumedFileNames
            .Select(NormalizeFileName)
            .Where(name => name.Length > 0 && !covered.Contains(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return new CoverageReport(true, missing);
    }

    /// <summary>
    /// Verifies each consumed entry's computed SHA-256 against the digest recorded
    /// in the manifest. Fail-closed: a digest mismatch raises
    /// <see cref="InvalidDataException"/> and blocks later generation/flashing.
    /// Entries absent from the manifest are still reported through
    /// <see cref="CheckCoverage"/>; they do not block here.
    /// </summary>
    public static void VerifyManifestHashes(
        IReadOnlyList<ManifestEntry> manifest,
        IReadOnlyList<CloudEntryCandidate> entries)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(entries);

        if (manifest.Count == 0)
        {
            return;
        }

        var byName = new Dictionary<string, ManifestEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (ManifestEntry entry in manifest)
        {
            byName[entry.FileName] = entry;
        }

        foreach (CloudEntryCandidate candidate in entries)
        {
            string name = NormalizeFileName(candidate.Name);
            if (name.Length == 0 || !byName.TryGetValue(name, out ManifestEntry? manifestEntry) || manifestEntry is null)
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(manifestEntry.HashHex))
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(candidate.Sha256Hex))
            {
                throw new InvalidDataException($"售后包条目 \"{candidate.Name}\" 无法读取内容，无法校验清单摘要");
            }

            if (!string.Equals(candidate.Sha256Hex, manifestEntry.HashHex, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    BuildHashMismatchMessage(candidate.Name, manifestEntry.HashHex, candidate.Sha256Hex));
            }
        }
    }

    /// <summary>
    /// Normalizes a manifest or entry path to its case-insensitive file name:
    /// separators are unified to <c>/</c> and only the last segment survives.
    /// </summary>
    public static string NormalizeFileName(string path)
    {
        string normalized = (path ?? string.Empty).Replace('\\', '/').Trim('/');
        int lastSlash = normalized.LastIndexOf('/');
        return lastSlash >= 0 ? normalized[(lastSlash + 1)..] : normalized;
    }

    private static string BuildMismatchMessage(
        string groupName,
        string kind,
        IReadOnlyList<CloudEntryCandidate> candidates,
        string comparison)
    {
        var details = candidates
            .Select((candidate, index) =>
            {
                string digest = string.IsNullOrWhiteSpace(candidate.Sha256Hex)
                    ? "哈希不可用"
                    : HashPrefix(candidate.Sha256Hex!);
                return $"[{index}] {candidate.Name}（{candidate.Size} 字节，{comparison} {digest}）";
            })
            .ToArray();

        return $"售后包中存在多份内容不同的 {kind} \"{groupName}\"，无法安全选择：{string.Join("；", details)}";
    }

    private static string BuildHashMismatchMessage(string name, string manifestHash, string actualHash)
    {
        return $"售后包条目 \"{name}\" 清单 SHA-256 与实际内容不符（清单 {HashPrefix(manifestHash)}，实际 {HashPrefix(actualHash)}），已拒绝生成/刷入";
    }

    private static bool TryParseManifestLine(string line, out string path, out string hash)
    {
        // Format: <path>: <hex>
        int colon = line.IndexOf(':');
        if (colon > 0)
        {
            string left = line[..colon].Trim();
            string right = line[(colon + 1)..].Trim();
            if (IsHex64(right) && left.Length > 0)
            {
                path = left;
                hash = right.ToLowerInvariant();
                return true;
            }
        }

        // Formats: <hex>  <path>  |  <hex> *<path>
        int separator = line.IndexOfAny(new[] { ' ', '\t' });
        if (separator > 0)
        {
            string first = line[..separator].Trim();
            string rest = line[(separator + 1)..].TrimStart();
            if (rest.StartsWith('*'))
            {
                rest = rest[1..].TrimStart();
            }

            if (IsHex64(first) && rest.Length > 0)
            {
                path = rest;
                hash = first.ToLowerInvariant();
                return true;
            }
        }

        path = string.Empty;
        hash = string.Empty;
        return false;
    }

    private static bool IsHex64(string value)
    {
        if (value.Length != 64)
        {
            return false;
        }

        foreach (char ch in value)
        {
            bool hexDigit = ch is >= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F';
            if (!hexDigit)
            {
                return false;
            }
        }

        return true;
    }

    private static string HashPrefix(string hash) =>
        hash[..Math.Min(HashPrefixLength, hash.Length)].ToLowerInvariant();
}
