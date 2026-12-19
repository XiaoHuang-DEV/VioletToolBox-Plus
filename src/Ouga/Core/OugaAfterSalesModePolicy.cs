using System;

namespace WpfApp1.Ouga
{
    /// <summary>
    /// Resolves the explicit after-sales tri-state (fb / fbd / brick) together with the
    /// legacy fbdMode / autoBrickRecovery booleans. Callers that send both must send
    /// consistent values; conflicting combinations reject before any device work starts.
    /// </summary>
    public readonly record struct OugaAfterSalesModeResolution(
        bool FbdMode,
        bool AutoBrickRecovery,
        bool AutoReboot);

    public static class OugaAfterSalesModePolicy
    {
        public static OugaAfterSalesModeResolution Resolve(
            string? aftersalesMode,
            bool fbdMode,
            bool autoBrickRecovery,
            bool autoReboot,
            bool fbdModeSpecified = false,
            bool autoBrickRecoverySpecified = false)
        {
            var mode = (aftersalesMode ?? string.Empty).Trim().ToLowerInvariant();
            if (mode.Length == 0)
            {
                if (autoBrickRecovery)
                    return new OugaAfterSalesModeResolution(true, true, true);
                return new OugaAfterSalesModeResolution(fbdMode, autoBrickRecovery, autoReboot);
            }

            if (mode is not ("fb" or "fbd" or "brick"))
                throw new InvalidOperationException("aftersalesMode 仅允许 fb / fbd / brick");

            var expectedFbd = mode is "fbd" or "brick";
            var expectedBrick = mode == "brick";
            if (fbdModeSpecified && fbdMode != expectedFbd)
                throw new InvalidOperationException(
                    $"aftersalesMode={mode} 与 fbdMode 冲突：fbdMode 应为 {expectedFbd.ToString().ToLowerInvariant()}");
            if (autoBrickRecoverySpecified && autoBrickRecovery != expectedBrick)
                throw new InvalidOperationException(
                    $"aftersalesMode={mode} 与 autoBrickRecovery 冲突：autoBrickRecovery 应为 {expectedBrick.ToString().ToLowerInvariant()}");

            return new OugaAfterSalesModeResolution(expectedFbd, expectedBrick, expectedBrick || autoReboot);
        }
    }
}
