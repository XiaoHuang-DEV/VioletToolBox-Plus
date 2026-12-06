using SuperFix.Services;
using Xunit;

namespace VioletToolBox.Tests;

public sealed class CloudEntryIntegrityTests
{
    private const string HashA = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string HashB = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";

    [Fact]
    public void SameSizeDifferentHashRejectsGroupInsteadOfPickingShallowest()
    {
        var candidates = new[]
        {
            new CloudEntryCandidate("META/deep/super_def.json", 2, 10, HashA),
            new CloudEntryCandidate("META/super_def.json", 1, 10, HashB),
        };

        InvalidDataException exception = Assert.Throws<InvalidDataException>(
            () => CloudEntryIntegrity.ResolveUniqueCandidate(candidates, "super_def.json", "super_def*.json"));

        Assert.Contains("super_def.json", exception.Message, StringComparison.Ordinal);
        Assert.Contains(HashA[..12], exception.Message, StringComparison.Ordinal);
        Assert.Contains(HashB[..12], exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SameSizeSameHashKeepsShallowestCandidate()
    {
        var candidates = new[]
        {
            new CloudEntryCandidate("META/deep/super_def.json", 2, 10, HashA),
            new CloudEntryCandidate("META/super_def.json", 1, 10, HashA),
        };

        int selected = CloudEntryIntegrity.ResolveUniqueCandidate(candidates, "super_def.json", "super_def*.json");

        Assert.Equal(1, selected);
    }

    [Fact]
    public void DifferentSizeRejectsGroupBeforeContentComparison()
    {
        var candidates = new[]
        {
            new CloudEntryCandidate("META/super_def.json", 1, 10, HashA),
            new CloudEntryCandidate("META/duplicate.json", 1, 11, HashA),
        };

        InvalidDataException exception = Assert.Throws<InvalidDataException>(
            () => CloudEntryIntegrity.ResolveUniqueCandidate(candidates, "super_def.json", "super_def*.json"));

        Assert.Contains("解压大小", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void UnreadableCandidateFailsClosed()
    {
        var candidates = new[]
        {
            new CloudEntryCandidate("META/super_def.json", 1, 10, HashA),
            new CloudEntryCandidate("META/duplicate.json", 1, 10, null),
        };

        Assert.Throws<InvalidDataException>(
            () => CloudEntryIntegrity.ResolveUniqueCandidate(candidates, "super_def.json", "super_def*.json"));
    }

    [Fact]
    public void EmptyCandidateGroupRejects()
    {
        Assert.Throws<InvalidDataException>(
            () => CloudEntryIntegrity.ResolveUniqueCandidate(
                Array.Empty<CloudEntryCandidate>(), "super_def.json", "super_def*.json"));
    }

    [Fact]
    public void SingleCandidateIsSelectedWithoutComparison()
    {
        var candidates = new[]
        {
            new CloudEntryCandidate("META/super_def.json", 1, 10, (string?)null),
        };

        int selected = CloudEntryIntegrity.ResolveUniqueCandidate(candidates, "super_def.json", "super_def*.json");

        Assert.Equal(0, selected);
    }

    [Fact]
    public void ParsesSha256SumTextFormat()
    {
        var entries = CloudEntryIntegrity.ParseManifestLines(new[] { $"{HashA}  META/super_def.json" });

        Assert.Single(entries);
        Assert.Equal("super_def.json", entries[0].FileName);
        Assert.Equal(HashA, entries[0].HashHex);
    }

    [Fact]
    public void ParsesSha256SumBinaryFormat()
    {
        var entries = CloudEntryIntegrity.ParseManifestLines(new[] { $"{HashA} *IMAGES\\super_meta.raw" });

        Assert.Single(entries);
        Assert.Equal("super_meta.raw", entries[0].FileName);
    }

    [Fact]
    public void ParsesPathColonHashFormat()
    {
        var entries = CloudEntryIntegrity.ParseManifestLines(new[] { $"version_info.txt: {HashA}" });

        Assert.Single(entries);
        Assert.Equal("version_info.txt", entries[0].FileName);
    }

    [Fact]
    public void UnknownLinesAreSkippedWithoutFabricatingEntries()
    {
        var entries = CloudEntryIntegrity.ParseManifestLines(new[]
        {
            "# comment line",
            string.Empty,
            "garbage row without a digest",
            $"{HashA}  version_info.txt",
        });

        Assert.Single(entries);
        Assert.Equal("version_info.txt", entries[0].FileName);
    }

    [Fact]
    public void CoverageReportsConsumedFilesMissingFromManifest()
    {
        var manifest = CloudEntryIntegrity.ParseManifestLines(new[] { $"{HashA}  version_info.txt" });

        CoverageReport report = CloudEntryIntegrity.CheckCoverage(
            manifest,
            new[] { "version_info.txt", "super_def.json" });

        Assert.True(report.ManifestRecognized);
        Assert.Contains("super_def.json", report.MissingFiles);
        Assert.DoesNotContain("version_info.txt", report.MissingFiles);
    }

    [Fact]
    public void UnparsedManifestIsMarkedNotRecognized()
    {
        var manifest = CloudEntryIntegrity.ParseManifestLines(new[] { "this line is not a checksum manifest row" });

        CoverageReport report = CloudEntryIntegrity.CheckCoverage(manifest, new[] { "version_info.txt" });

        Assert.False(report.ManifestRecognized);
        Assert.Empty(report.MissingFiles);
    }

    [Fact]
    public void CoverageMatchesFileNameOnlySeparatedAndCaseInsensitive()
    {
        var manifest = CloudEntryIntegrity.ParseManifestLines(new[] { $"{HashA}  IMAGES\\Sub\\Super_Meta.RAW" });

        CoverageReport report = CloudEntryIntegrity.CheckCoverage(manifest, new[] { "super_meta.raw" });

        Assert.True(report.ManifestRecognized);
        Assert.Empty(report.MissingFiles);
    }

    [Fact]
    public void MatchingManifestDigestPassesHashVerification()
    {
        var manifest = CloudEntryIntegrity.ParseManifestLines(new[] { $"{HashA}  version_info.txt" });
        var entries = new[]
        {
            new CloudEntryCandidate("version_info.txt", 0, 11, HashA),
        };

        CloudEntryIntegrity.VerifyManifestHashes(manifest, entries);
    }

    [Fact]
    public void MismatchedManifestDigestFailsClosed()
    {
        var manifest = CloudEntryIntegrity.ParseManifestLines(new[] { $"{HashA}  version_info.txt" });
        var entries = new[]
        {
            new CloudEntryCandidate("version_info.txt", 0, 11, HashB),
        };

        Assert.Throws<InvalidDataException>(
            () => CloudEntryIntegrity.VerifyManifestHashes(manifest, entries));
    }

    [Fact]
    public void EntryAbsentFromManifestIsReportedMissingButNotHashChecked()
    {
        var manifest = CloudEntryIntegrity.ParseManifestLines(new[] { $"{HashA}  version_info.txt" });

        CoverageReport report = CloudEntryIntegrity.CheckCoverage(
            manifest,
            new[] { "version_info.txt", "super_def.json" });

        Assert.True(report.ManifestRecognized);
        Assert.Contains("super_def.json", report.MissingFiles);

        var entries = new[]
        {
            new CloudEntryCandidate("super_def.json", 0, 12, HashB),
        };
        CloudEntryIntegrity.VerifyManifestHashes(manifest, entries);
    }
}
