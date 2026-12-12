using System.IO;
using System.Linq;
using WpfApp1.Ouga;
using Xunit;

namespace VioletToolBox.Tests;

public sealed class AfterSalesSuperMarkerTests
{
    [Fact]
    public void MarkedDirectoryReportsMarkerPresent()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"ouga_marker_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        Assert.False(AfterSalesSuperMarker.IsMarked(dir));
        AfterSalesSuperMarker.MarkMerged(dir);
        Assert.True(AfterSalesSuperMarker.IsMarked(dir));
        Directory.Delete(dir, true);
    }

    [Fact]
    public void MissingDirectoryReportsUnmarked()
    {
        Assert.False(AfterSalesSuperMarker.IsMarked(Path.Combine(Path.GetTempPath(), $"ouga_nonexistent_{Guid.NewGuid():N}")));
    }

    [Fact]
    public void FindSuperDefPicksDeepestSuperDefJson()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"ouga_def_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var nested = Path.Combine(dir, "META");
        Directory.CreateDirectory(nested);
        var expected = Path.Combine(nested, "super_def.01.json");
        File.WriteAllText(expected, "{}");
        var found = AfterSalesSuperMarker.FindSuperDef(dir);
        Assert.Equal(expected, found);
        Directory.Delete(dir, true);
    }
}
