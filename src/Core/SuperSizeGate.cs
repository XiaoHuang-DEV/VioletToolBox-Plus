using System;

namespace VioletToolBox.Core;

/// <summary>
/// Explicit, auditable exemption for a super-partition size mismatch. The only accepted
/// confirm word is <see cref="RequiredConfirmWord"/>; a loose "continue" acknowledgement
/// is not an exemption. The record carries the audit fields: model, image size, and the
/// reported device super capacity.
/// </summary>
public sealed record SuperSizeExemption(string ConfirmWord, string Model, ulong ImageSize, ulong DeviceSuperSize)
{
    /// <summary>Strong confirm word required to bypass the super size mismatch gate.</summary>
    public const string RequiredConfirmWord = "SUPER-MISMATCH";

    public bool IsValid =>
        string.Equals(ConfirmWord?.Trim(), RequiredConfirmWord, StringComparison.Ordinal)
        && !string.IsNullOrWhiteSpace(Model)
        && ImageSize > 0
        && DeviceSuperSize > 0;
}

/// <summary>
/// Hard capacity gate for the super repair/flash path. A size mismatch is rejected by
/// default; the service layer must not expose a boolean that disables this gate. The only
/// way past a mismatch is a valid <see cref="SuperSizeExemption"/> carrying the strong
/// confirm word and the audit fields.
/// </summary>
public static class SuperSizeGate
{
    /// <summary>True when the reported device capacity matches the image size.</summary>
    public static bool SizesMatch(ulong imageSize, ulong deviceSuperSize) =>
        deviceSuperSize != 0 && deviceSuperSize == imageSize;

    /// <summary>
    /// Returns null when the flash may proceed; otherwise the reject reason. A missing
    /// device capacity fails closed; a null or invalid exemption rejects the mismatch.
    /// </summary>
    public static string? RejectionReason(
        ulong imageSize,
        ulong deviceSuperSize,
        SuperSizeExemption? exemption)
    {
        if (SizesMatch(imageSize, deviceSuperSize)) return null;
        if (deviceSuperSize == 0)
            return "设备未报告 super 分区容量，拒绝刷写（fail-closed）。";
        if (exemption is null || !exemption.IsValid)
        {
            return $"设备 Super 容量 0x{deviceSuperSize:X} 与镜像 0x{imageSize:X} 不一致，已阻止刷写；" +
                   "豁免必须输入强确认词 SUPER-MISMATCH 并记录机型与容量。";
        }

        return null;
    }
}
