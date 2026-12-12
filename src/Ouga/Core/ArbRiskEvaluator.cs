using System;

namespace WpfApp1.Ouga;

/// <summary>
/// Read-only ARB downgrade risk conclusion (OUGA-06). A negative value means the
/// index could not be read; missing inputs never produce a positive "safe" verdict.
/// </summary>
public sealed record ArbRiskConclusion(int DeviceArb, int FirmwareArb, bool Risk, string Reason)
{
    public const int Unknown = -1;

    public static ArbRiskConclusion UnknownDevice(int firmwareArb)
        => new(Unknown, firmwareArb, false, "当前设备 ARB 未读取到，无法判定熔断风险。");

    public static ArbRiskConclusion UnknownFirmware(int deviceArb)
        => new(deviceArb, Unknown, false, "固件 ARB 未解析到，无法判定熔断风险。");
}

/// <summary>
/// Pure comparison of the live device ARB against a firmware image ARB. Flashing a
/// package whose ARB index sits below the fused device index bricks the device
/// (anti-rollback fuse blown); equal or higher indexes carry no downgrade risk.
/// </summary>
public static class ArbRiskEvaluator
{
    public static ArbRiskConclusion Evaluate(int deviceArb, int firmwareArb)
    {
        if (deviceArb == ArbRiskConclusion.Unknown)
            return ArbRiskConclusion.UnknownDevice(firmwareArb);
        if (firmwareArb == ArbRiskConclusion.Unknown)
            return ArbRiskConclusion.UnknownFirmware(deviceArb);

        if (firmwareArb < deviceArb)
            return new ArbRiskConclusion(deviceArb, firmwareArb, true,
                $"固件 ARB {firmwareArb} 低于设备已熔断 ARB {deviceArb}，刷入将触发防回滚熔断，存在变砖风险。");

        return new ArbRiskConclusion(deviceArb, firmwareArb, false,
            firmwareArb == deviceArb
                ? $"固件 ARB {firmwareArb} 与设备 ARB {deviceArb} 持平，无回滚降级风险。"
                : $"固件 ARB {firmwareArb} 高于设备 ARB {deviceArb}，无回滚降级风险。");
    }
}
