/**
 * TWRP long-task watchdog budgets.
 *
 * A TWRP backup copies a whole partition off the device through the recovery
 * shell, an erase zeroes the partition, and a write pushes an image back. Real
 * runs on large partitions regularly exceeded the old flat 5-minute budget, so
 * each operation gets a tiered base budget. The budget can rise linearly with
 * partition size and is capped. Every result stays at or above the 10-minute
 * floor so a stalled task cannot time out before the device has a fair chance
 * to finish.
 */

export type TwrpWatchdogOp = "backup" | "write" | "erase";

/** Minimum watchdog budget for any TWRP operation. */
export const TWRP_WATCHDOG_FLOOR_MS = 10 * 60_000;

/** Upper bound so an oversized partition cannot stretch the watchdog forever. */
export const TWRP_WATCHDOG_CAP_MS = 20 * 60_000;

/** Base budget per operation type, before any size uplift. */
const BASE_BUDGET_MS: Record<TwrpWatchdogOp, number> = {
  backup: 15 * 60_000,
  write: 12 * 60_000,
  erase: 15 * 60_000,
};

/**
 * Extra watchdog allowance per megabyte of partition image. Large copies earn
 * proportionally more headroom; the rate is kept small so the cap, not the
 * uplift, bounds very long runs.
 */
const PER_MB_UPLIFT_MS = 1_000;

/**
 * Resolve the watchdog budget for a TWRP operation, optionally accounting for
 * the partition image size in bytes. The result is clamped to the floor and cap.
 */
export function twrpWatchdogBudget(op: TwrpWatchdogOp, sizeBytes?: number): number {
  let budget = BASE_BUDGET_MS[op];
  if (typeof sizeBytes === "number" && sizeBytes > 0) {
    budget += Math.round((sizeBytes / 1_048_576) * PER_MB_UPLIFT_MS);
  }
  return Math.min(TWRP_WATCHDOG_CAP_MS, Math.max(TWRP_WATCHDOG_FLOOR_MS, budget));
}
