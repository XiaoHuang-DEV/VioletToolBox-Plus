using System.IO;
using System.Text;
using WpfApp1.Avb;
using Xunit;

namespace VioletToolBox.Tests;

public sealed class AvbAtomicWriteTests : IDisposable
{
    private readonly string _dir;

    public AvbAtomicWriteTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "avb-atomic-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    [Fact]
    public void PromoteReplacesTargetContentAndRemovesWorkingCopy()
    {
        string target = Path.Combine(_dir, "partition.img");
        File.WriteAllBytes(target, Encoding.UTF8.GetBytes("original"));

        string workingCopy = AvbAtomicReplace.PrepareWorkingCopy(target);
        File.WriteAllBytes(workingCopy, Encoding.UTF8.GetBytes("replaced"));

        AvbAtomicReplace.Promote(workingCopy, target);

        Assert.Equal("replaced", File.ReadAllText(target));
        Assert.False(File.Exists(workingCopy));
    }

    [Fact]
    public void DiscardedWorkingCopyLeavesOriginalUntouched()
    {
        string target = Path.Combine(_dir, "partition.img");
        File.WriteAllBytes(target, Encoding.UTF8.GetBytes("original"));

        string workingCopy = AvbAtomicReplace.PrepareWorkingCopy(target);
        File.WriteAllBytes(workingCopy, Encoding.UTF8.GetBytes("corrupted"));

        AvbAtomicReplace.TryDelete(workingCopy);

        Assert.Equal("original", File.ReadAllText(target));
        Assert.False(File.Exists(workingCopy));
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, true);
        }
    }
}
