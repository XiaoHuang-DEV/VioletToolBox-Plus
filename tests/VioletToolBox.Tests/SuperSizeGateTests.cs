using VioletToolBox.Core;
using Xunit;

namespace VioletToolBox.Tests;

public sealed class SuperSizeGateTests
{
    private const ulong Image = 12288UL * 1024UL * 1024UL;
    private const ulong DeviceMatch = Image;
    private const ulong DeviceMismatch = Image - 1024UL * 1024UL;

    private static SuperSizeExemption ValidExemption(ulong deviceSize = DeviceMismatch) =>
        new(SuperSizeExemption.RequiredConfirmWord, "oppo/PGJ110/PGJ110", Image, deviceSize);

    [Theory]
    [InlineData(Image, DeviceMatch, true)]
    [InlineData(Image, DeviceMismatch, false)]
    [InlineData(Image, 0UL, false)]
    public void SizesMatchHonorsCapacityOnly(ulong image, ulong device, bool expected)
    {
        Assert.Equal(expected, SuperSizeGate.SizesMatch(image, device));
    }

    [Fact]
    public void MatchingSizesProceedUnconditionally()
    {
        Assert.Null(SuperSizeGate.RejectionReason(Image, DeviceMatch, null));
        Assert.Null(SuperSizeGate.RejectionReason(Image, DeviceMatch, ValidExemption()));
    }

    [Fact]
    public void MismatchWithoutExemptionIsRejected()
    {
        Assert.NotNull(SuperSizeGate.RejectionReason(Image, DeviceMismatch, null));
    }

    [Fact]
    public void MismatchWithNullExemptionStillRejectedAfterSwitchRemoval()
    {
        // The old caller-controlled boolean that disabled the gate is gone; passing null
        // cannot turn validation off.
        Assert.NotNull(SuperSizeGate.RejectionReason(Image, DeviceMismatch, null));
    }

    [Fact]
    public void MissingDeviceCapacityFailsClosedEvenWithExemption()
    {
        Assert.NotNull(SuperSizeGate.RejectionReason(Image, 0UL, ValidExemption(0UL)));
    }

    [Fact]
    public void WrongStrongConfirmWordIsRejected()
    {
        var exemption = new SuperSizeExemption("continue", "oppo/PGJ110/PGJ110", Image, DeviceMismatch);
        Assert.NotNull(SuperSizeGate.RejectionReason(Image, DeviceMismatch, exemption));
    }

    [Fact]
    public void BlankConfirmWordIsRejected()
    {
        var exemption = new SuperSizeExemption(string.Empty, "oppo/PGJ110/PGJ110", Image, DeviceMismatch);
        Assert.False(exemption.IsValid);
        Assert.NotNull(SuperSizeGate.RejectionReason(Image, DeviceMismatch, exemption));
    }

    [Fact]
    public void ValidExemptionRecordsAuditFieldsAndProceeds()
    {
        var exemption = ValidExemption();
        Assert.True(exemption.IsValid);
        Assert.Null(SuperSizeGate.RejectionReason(Image, DeviceMismatch, exemption));
        Assert.Equal("oppo/PGJ110/PGJ110", exemption.Model);
        Assert.Equal(Image, exemption.ImageSize);
        Assert.Equal(DeviceMismatch, exemption.DeviceSuperSize);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void EmptyModelRejectsExemption(string model)
    {
        var exemption = new SuperSizeExemption(SuperSizeExemption.RequiredConfirmWord, model, Image, DeviceMismatch);
        Assert.False(exemption.IsValid);
        Assert.NotNull(SuperSizeGate.RejectionReason(Image, DeviceMismatch, exemption));
    }

    [Fact]
    public void ZeroImageOrDeviceSizeRejectsExemption()
    {
        Assert.False(new SuperSizeExemption(SuperSizeExemption.RequiredConfirmWord, "m", 0UL, DeviceMismatch).IsValid);
        Assert.False(new SuperSizeExemption(SuperSizeExemption.RequiredConfirmWord, "m", Image, 0UL).IsValid);
    }
}
