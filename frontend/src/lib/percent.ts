/**
 * Clamp a progress percent reported by the host into the [0, 100] range.
 * Non-numeric, NaN and Infinity values fall back to 0 so the progress bar
 * never renders an out-of-range or non-numeric state.
 */
export function clampPercent(value: unknown): number {
  if (typeof value !== "number" || !Number.isFinite(value)) return 0;
  if (value < 0) return 0;
  if (value > 100) return 100;
  return value;
}
