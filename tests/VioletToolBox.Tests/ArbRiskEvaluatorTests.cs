using WpfApp1.Ouga;
using Xunit;

namespace VioletToolBox.Tests;

public sealed class ArbRiskEvaluatorTests
{
    [Fact]
    public void LowerFirmwareArbThanDeviceIsDowngradeRisk()
    {
        var result = ArbRiskEvaluator.Evaluate(deviceArb: 3, firmwareArb: 1);
        Assert.True(result.Risk);
        Assert.Contains("熔断", result.Reason);
    }

    [Fact]
    public void EqualArbIsSafe()
    {
        var result = ArbRiskEvaluator.Evaluate(3, 3);
        Assert.False(result.Risk);
    }

    [Fact]
    public void HigherFirmwareArbIsSafe()
    {
        var result = ArbRiskEvaluator.Evaluate(2, 5);
        Assert.False(result.Risk);
    }

    [Theory]
    [InlineData(ArbRiskConclusion.Unknown, 3)]
    [InlineData(3, ArbRiskConclusion.Unknown)]
    public void MissingIndexNeverReportsRisk(int device, int firmware)
    {
        var result = ArbRiskEvaluator.Evaluate(device, firmware);
        Assert.False(result.Risk);
    }
}
