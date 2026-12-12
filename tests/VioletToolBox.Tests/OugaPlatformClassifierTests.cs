using WpfApp1.Ouga;
using Xunit;

namespace VioletToolBox.Tests;

public sealed class OugaPlatformClassifierTests
{
    [Fact]
    public void MtkLkPartitionEntryDetectsMediaTek()
    {
        var text = "partition-size:lk_a: 131072\r\npartition-type:lk_b: raw\r\nsome other vars";
        Assert.Equal(OugaPlatform.MediaTek, OugaPlatformClassifier.Classify(text));
    }

    [Fact]
    public void QualcommWithoutLkEntryClassifiesQualcomm()
    {
        var text = "partition-size:xbl_a: 131072\r\npartition-type:abl_b: raw\rnbaseband: msm";
        Assert.Equal(OugaPlatform.Qualcomm, OugaPlatformClassifier.Classify(text));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void EmptyOrFailedGetvarIsUnknownNeverGuessed(string? text)
    {
        Assert.Equal(OugaPlatform.Unknown, OugaPlatformClassifier.Classify(text));
    }

    [Fact]
    public void GarbageUnrelatedTextDoesNotGuessMediaTek()
    {
        var text = "product: OP1101B81\r\nbattery-voltage: 4300mV";
        Assert.Equal(OugaPlatform.Qualcomm, OugaPlatformClassifier.Classify(text));
    }
}
