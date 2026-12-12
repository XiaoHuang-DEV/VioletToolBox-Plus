using VioletToolBox.Core;
using Xunit;

namespace VioletToolBox.Tests;

public sealed class BatchTaskSummaryTests
{
    private static readonly string[] FailedApk = ["b.apk"];

    [Fact]
    public void CountsSuccessAndFailureItems()
    {
        var summary = new BatchTaskSummary();
        summary.Add("a.apk", true);
        summary.Add("b.apk", false, "install aborted");
        summary.Add("c.apk", true);

        Assert.Equal(3, summary.Total);
        Assert.Equal(2, summary.Success);
        Assert.Equal(1, summary.Failed);
        Assert.Equal(FailedApk, summary.FailedTargets);
    }

    [Fact]
    public void RejectsEmptyTargetAndExposesReportShape()
    {
        Assert.Throws<System.ArgumentException>(() => new BatchTaskSummary().Add("   ", false));

        var summary = new BatchTaskSummary();
        summary.Add("pkg", false, "pm clear failed");
        dynamic report = summary.ToReport();
        Assert.Equal(1, (int)report.total);
        Assert.Equal(0, (int)report.success);
        Assert.Equal(1, (int)report.failed);
    }
}
