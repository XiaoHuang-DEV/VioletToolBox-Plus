using VioletToolBox.Bridge;
using VioletToolBox.Core;
using Xunit;

namespace VioletToolBox.Tests;

/// <summary>
/// Empty/whitespace path arguments are rejected up front with a Chinese readable error
/// instead of an English .NET <see cref="ArgumentException"/> leak.
/// </summary>
public sealed class PathPolicyEmptyInputTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void EnsureRegularFileEmptyPathThrowsChineseError(string? path)
    {
        var ex = Assert.Throws<InvalidOperationException>(
            () => BridgePathPolicy.EnsureRegularFile(path, "input"));
        Assert.Contains("文件路径不能为空", ex.Message);
        Assert.DoesNotContain("File path is required", ex.Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ValidateUserOutputDirectoryEmptyPathThrowsChineseError(string? path)
    {
        var ex = Assert.Throws<InvalidOperationException>(
            () => SafePath.ValidateUserOutputDirectory(path, "destDir"));
        Assert.Contains("输出目录不能为空", ex.Message);
        Assert.DoesNotContain("Output directory is required", ex.Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ValidateUserOutputFileEmptyPathThrowsChineseError(string? path)
    {
        var ex = Assert.Throws<InvalidOperationException>(
            () => SafePath.ValidateUserOutputFile(path, "savePath"));
        Assert.Contains("输出文件路径不能为空", ex.Message);
        Assert.DoesNotContain("Output file path is required", ex.Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void GetSafeFileNameEmptyNameThrowsChineseError(string? name)
    {
        var ex = Assert.Throws<InvalidOperationException>(() => SafePath.GetSafeFileName(name));
        Assert.Contains("文件名不能为空", ex.Message);
        Assert.DoesNotContain("File name is required", ex.Message);
    }

    [Fact]
    public void CombineUnderRootEmptyRootThrowsChineseError()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => SafePath.CombineUnderRoot("  ", "super.img"));
        Assert.Contains("根目录不能为空", ex.Message);
        Assert.DoesNotContain("Root directory is required", ex.Message);
    }

    [Fact]
    public void CombineUnderRootEmptyRelativeThrowsChineseError()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => SafePath.CombineUnderRoot("/tmp/root", " "));
        Assert.Contains("相对路径不能为空", ex.Message);
        Assert.DoesNotContain("Relative path is required", ex.Message);
    }
}
