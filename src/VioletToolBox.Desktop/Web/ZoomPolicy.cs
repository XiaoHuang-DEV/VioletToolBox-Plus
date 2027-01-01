using System;

namespace VioletToolBox.Desktop.Web;

/// <summary>
/// Bounds and step for the shell-level page zoom. The web view wrapper exposes
/// no native zoom API, so the host applies a CSS zoom factor through script
/// injection; this policy keeps the factor within a sensible range.
/// </summary>
internal static class ZoomPolicy
{
    public const double Minimum = 0.5;
    public const double Maximum = 2.0;
    public const double Step = 0.1;
    public const double Default = 1.0;

    public static double Clamp(double value) => Math.Min(Maximum, Math.Max(Minimum, Math.Round(value, 2)));

    public static double Increase(double current) => Clamp(current + Step);

    public static double Decrease(double current) => Clamp(current - Step);
}
