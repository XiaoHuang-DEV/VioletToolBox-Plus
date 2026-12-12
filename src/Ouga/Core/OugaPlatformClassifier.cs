using System.Text.RegularExpressions;

namespace WpfApp1.Ouga;

/// <summary>
/// Processor-family verdict derived from `fastboot getvar all` text. Pure: takes the
/// captured output instead of spawning fastboot, so the caller owns device I/O and a
/// failed getvar surfaces as <see cref="OugaPlatform.Unknown"/> rather than a guess.
/// Evidence: upstream oujiaflash.cs DetectOujiaProcessorPlatformAsync matches the
/// MediaTek bootloader partition (`lk` / `lk_a` / `lk_b`) exposed in getvar all;
/// Qualcomm builds never carry that entry.
/// </summary>
public enum OugaPlatform
{
    Unknown,
    Qualcomm,
    MediaTek
}

public static class OugaPlatformClassifier
{
    private static readonly Regex MtkLkPartition = new(
        @"partition-(?:size|type):(?:lk|lk_a|lk_b)\s*:",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// Classifies the captured `getvar all` body. An empty / whitespace body (or a
    /// getvar failure) returns <see cref="OugaPlatform.Unknown"/>; callers must refuse
    /// to guess instead of defaulting to Qualcomm.
    /// </summary>
    public static OugaPlatform Classify(string? getvarAllText)
    {
        if (string.IsNullOrWhiteSpace(getvarAllText))
            return OugaPlatform.Unknown;

        return MtkLkPartition.IsMatch(getvarAllText)
            ? OugaPlatform.MediaTek
            : OugaPlatform.Qualcomm;
    }
}
