using System.Collections.Generic;
using OplusEdlTool.Services;
using Xunit;

namespace VioletToolBox.Tests;

public sealed class VfConfirmGrammarTests
{
    [Fact]
    public void ReplayRequiredTokenPresentPasses()
    {
        VfConfirmGrammar.ValidateReplay("FLASH-BOOT", new HashSet<string> { "FLASH-BOOT" });
        VfConfirmGrammar.ValidateReplay("FLASH-BOOT+ERASE+SWITCH-SLOT",
            new HashSet<string> { "FLASH-BOOT", "ERASE", "SWITCH-SLOT" });
    }

    [Fact]
    public void ReplayMissingRequiredTokenThrows()
    {
        var exception = Assert.Throws<InvalidOperationException>(() =>
            VfConfirmGrammar.ValidateReplay("FLASH-BOOT", new HashSet<string> { "ERASE" }));
        Assert.Contains("ERASE", exception.Message);
    }

    [Fact]
    public void ReplayUnknownTokenThrows()
    {
        Assert.Throws<InvalidOperationException>(() =>
            VfConfirmGrammar.ValidateReplay("FLASH-BOOT+SKIP-ARB-CHECK", new HashSet<string> { "FLASH-BOOT" }));
    }

    [Fact]
    public void ReplayWipeDataAndBlLockTokensAccepted()
    {
        VfConfirmGrammar.ValidateReplay("FLASH-BOOT+WIPE-DATA+BL-LOCK",
            new HashSet<string> { "FLASH-BOOT", "WIPE-DATA", "BL-LOCK" });
    }

    [Fact]
    public void FlashSelectedBaseTokenPassesWithoutFormat()
    {
        VfConfirmGrammar.ValidateFlashSelected("FLASH-BOOT", false);
    }

    [Fact]
    public void FlashSelectedMissingBaseTokenThrows()
    {
        Assert.Throws<InvalidOperationException>(() =>
            VfConfirmGrammar.ValidateFlashSelected("ERASE", false));
    }

    [Fact]
    public void FlashSelectedFormatRequiresEraseToken()
    {
        Assert.Throws<InvalidOperationException>(() =>
            VfConfirmGrammar.ValidateFlashSelected("FLASH-BOOT", true));
        VfConfirmGrammar.ValidateFlashSelected("FLASH-BOOT+ERASE", true);
    }

    [Fact]
    public void FlashSelectedUnknownTokenThrows()
    {
        Assert.Throws<InvalidOperationException>(() =>
            VfConfirmGrammar.ValidateFlashSelected("FLASH-BOOT+WIPE-DATA", false));
    }
}
