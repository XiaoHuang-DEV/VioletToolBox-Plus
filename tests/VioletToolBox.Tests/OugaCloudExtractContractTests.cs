using System;
using System.IO;
using Xunit;

namespace VioletToolBox.Tests;

/// <summary>
/// Guards the cloud-extraction transport: a remote package must be read in place with
/// bounded range requests. A regression here silently turns "extract boot" into a
/// multi-gigabyte whole-package download before the manifest is even parsed.
/// </summary>
public sealed class OugaCloudExtractContractTests
{
    [Fact]
    public void RemoteExtractionReadsTheSourceInPlace()
    {
        var method = ReadOugaExtractMethod();

        Assert.Contains("PayloadProcessing.OpenSourceAsync", method, StringComparison.Ordinal);
        Assert.DoesNotContain("DownloadOugaFileAsync", method, StringComparison.Ordinal);
        Assert.DoesNotContain("violet_extract_", method, StringComparison.Ordinal);
        Assert.DoesNotContain("File.Create(", method, StringComparison.Ordinal);
    }

    [Fact]
    public void BridgeDeclaresNoWholePackageDownloadHelper()
    {
        var source = File.ReadAllText(BridgeFile());

        Assert.DoesNotContain("DownloadOugaFileAsync", source, StringComparison.Ordinal);
        Assert.DoesNotContain("MaxOugaDownloadBytes", source, StringComparison.Ordinal);
    }

    private static string ReadOugaExtractMethod()
    {
        var source = File.ReadAllText(BridgeFile()).Replace("\r\n", "\n", StringComparison.Ordinal);
        var start = source.IndexOf("private object OugaExtractPartitionImpl", StringComparison.Ordinal);
        Assert.True(start >= 0, "OugaExtractPartitionImpl not found");

        var end = source.IndexOf("\n        private ", start + 10, StringComparison.Ordinal);
        var classEnd = source.IndexOf("\n    }\n}", start, StringComparison.Ordinal);
        if (end < 0 || (classEnd > start && classEnd < end)) end = classEnd;
        Assert.True(end > start, "OugaExtractPartitionImpl end not found");
        return source[start..end];
    }

    private static string BridgeFile()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "src", "Bridge", "WebUIBridge.Basic.cs");
            if (File.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Repository root not found above " + AppContext.BaseDirectory);
    }
}