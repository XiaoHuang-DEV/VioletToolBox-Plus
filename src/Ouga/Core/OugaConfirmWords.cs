namespace WpfApp1.Ouga;

/// <summary>
/// Fixed confirm words for destructive Ouga entries. The frontend must collect the
/// exact word and the backend re-checks it through RequireConfirm; the test suite
/// pins each word so a typo cannot silently downgrade the gate.
/// </summary>
public static class OugaConfirmWords
{
    /// <summary>Full-device OUGA fastboot flash (existing entry).</summary>
    public const string Flash = "OUGA-FLASH";

    /// <summary>Independent FastbootD bootloader repair (OUGA-05).</summary>
    public const string FixFastbootD = "OUGA-FBD-FIX";

    /// <summary>Fully automatic after-sales brick recovery (OUGA-12).</summary>
    public const string AutoBrick = "OUGA-BRICK";
}
