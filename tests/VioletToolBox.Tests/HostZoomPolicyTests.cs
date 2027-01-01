using VioletToolBox.Desktop.Web;
using Xunit;

namespace VioletToolBox.Tests;

public sealed class HostZoomPolicyTests
{
    [Fact]
    public void IncreaseAddsStep()
    {
        Assert.Equal(1.1, ZoomPolicy.Increase(1.0), 3);
    }

    [Fact]
    public void DecreaseSubtractsStep()
    {
        Assert.Equal(0.9, ZoomPolicy.Decrease(1.0), 3);
    }

    [Fact]
    public void IncreaseIsClampedAtMaximum()
    {
        Assert.Equal(ZoomPolicy.Maximum, ZoomPolicy.Increase(ZoomPolicy.Maximum), 3);
    }

    [Fact]
    public void DecreaseIsClampedAtMinimum()
    {
        Assert.Equal(ZoomPolicy.Minimum, ZoomPolicy.Decrease(ZoomPolicy.Minimum), 3);
    }

    [Fact]
    public void DefaultIsOne()
    {
        Assert.Equal(1.0, ZoomPolicy.Default, 3);
    }

    [Fact]
    public void ClampKeepsValueWithinRange()
    {
        Assert.Equal(1.75, ZoomPolicy.Clamp(1.75), 3);
    }
}
