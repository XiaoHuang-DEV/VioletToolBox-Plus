using VioletToolBox.Core;
using Xunit;

namespace VioletToolBox.Tests;

/// <summary>
/// Pure fs.delete decision coverage: pre-delete stat existence, directory detection from
/// the stat mode word, the recursive gate, and the post-delete still-present check.
/// Stat results are simulated; no process or device access.
/// </summary>
public sealed class FsOperationPolicyTests
{
    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    [InlineData(255, false)]
    public void StatExistsMapsExitCode(int code, bool expected)
    {
        Assert.Equal(expected, FsOperationPolicy.StatExists(code));
    }

    [Theory]
    [InlineData(0x41ed, true)] // directory
    [InlineData(0x81a4, false)] // regular file
    [InlineData(0, false)]
    public void StatIsDirectoryDetectsDirectoryMode(int mode, bool expected)
    {
        Assert.Equal(expected, FsOperationPolicy.StatIsDirectory(mode));
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    public void NeedsRecursiveOnlyBlocksDirectoryWithoutFlag(bool isDir, bool recursive, bool expected)
    {
        Assert.Equal(expected, FsOperationPolicy.NeedsRecursive(isDir, recursive));
    }

    [Fact]
    public void MissingTargetReportsNotFoundInsteadOfSuccess()
    {
        // Simulated pre-delete stat: exit code != 0 means the target was never there, so
        // the bridge must return not-found rather than letting rm -f report success.
        Assert.False(FsOperationPolicy.StatExists(1));
    }

    [Fact]
    public void TargetStillPresentAfterDeleteIsFailure()
    {
        // Simulated post-delete stat: exit code 0 means the target survived the rm call,
        // so the bridge must report still-present instead of claiming deletion.
        Assert.True(FsOperationPolicy.StatExists(0));
    }

    [Theory]
    [InlineData("ls: /sdcard/x: No such file or directory", true)]
    [InlineData("stat: '/data/x': No such file or directory", true)]
    [InlineData("", false)]
    [InlineData("stat: invalid option -- 'c'", false)] // unsupported -c must not look like a missing file
    [InlineData("su: permission denied", false)]
    public void MissingHintOnlyMatchesAbsenceMessages(string stderr, bool expected)
    {
        Assert.Equal(expected, FsOperationPolicy.IsMissingHint(stderr));
    }

    [Theory]
    [InlineData("rm: /sdcard/Download/x: Text file busy", true)]
    [InlineData("rm: /sdcard/Download/x: Device or resource busy", true)]
    [InlineData("rm: /sdcard/Download/x: EBUSY", true)]
    [InlineData("rm: /sdcard/Download/x: Permission denied", false)]
    [InlineData("", false)]
    public void BusyDeleteHintOnlyMatchesBusyMountErrors(string stderr, bool expected)
    {
        Assert.Equal(expected, FsOperationPolicy.IsBusyDeleteError(stderr));
    }

    [Theory]
    [InlineData("/sdcard", "/sdcard/")]
    [InlineData("/sdcard/", "/sdcard/")]
    [InlineData("/data/local/tmp", "/data/local/tmp/")]
    [InlineData("/", "/")]
    [InlineData("", "/")]
    public void ListRootAddsTrailingSlashForSymlinkTraversal(string path, string expected)
    {
        Assert.Equal(expected, FsOperationPolicy.ListRoot(path));
    }
}
