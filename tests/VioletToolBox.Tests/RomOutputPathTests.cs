using WpfApp1.Rom;
using Xunit;

namespace VioletToolBox.Tests;

/// <summary>
/// Pure coverage for the download output-path classifier and URL filename guess
/// (ROM-38): directory-style input, explicit file path split, URL name inference.
/// </summary>
public sealed class RomOutputPathTests
{
    [Theory]
    [InlineData("D:\\Downloads\\", true)]
    [InlineData("D:/Downloads/", true)]
    [InlineData("D:\\Downloads\\firmware.zip", false)]
    [InlineData("D:\\Downloads", false)]
    [InlineData("  ", false)]
    [InlineData(null, false)]
    public void EndsWithDirectorySeparator_DetectsTrailingSeparator(string? path, bool expected)
    {
        Assert.Equal(expected, RomOutputPath.EndsWithDirectorySeparator(path));
    }

    [Fact]
    public void SplitDirectoryAndFile_SeparatesDirectoryAndExplicitFileName()
    {
        RomOutputPath.SplitDirectoryAndFile("D:\\Downloads\\firmware.zip", out var dir, out var file);

        Assert.Equal("D:\\Downloads", dir);
        Assert.Equal("firmware.zip", file);
    }

    [Fact]
    public void SplitDirectoryAndFile_TrailingSeparatorYieldsEmptyFileName()
    {
        RomOutputPath.SplitDirectoryAndFile("D:\\Downloads\\", out var dir, out var file);

        Assert.Equal("D:\\Downloads", dir);
        Assert.Equal("", file);
    }

    [Theory]
    [InlineData("https://cdn.example.com/firmware/full.zip", "full.zip")]
    [InlineData("https://cdn.example.com/a/b/payload.bin?token=xyz", "payload.bin")]
    [InlineData("https://cdn.example.com/directory/", "")]
    [InlineData("https://cdn.example.com", "")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void GuessFileNameFromUrl_ExtractsPathSegment_OrReturnsEmpty(string? url, string expected)
    {
        Assert.Equal(expected, RomOutputPath.GuessFileNameFromUrl(url));
    }
}
