import { test } from "node:test";
import assert from "node:assert/strict";

import {
  twrpWatchdogBudget,
  TWRP_WATCHDOG_FLOOR_MS,
  TWRP_WATCHDOG_CAP_MS,
} from "../src/lib/twrpWatchdog.ts";

test("TWRP watchdog tiers meet the 10-minute floor and match per-operation bases", () => {
  assert.equal(twrpWatchdogBudget("backup"), 15 * 60_000);
  assert.equal(twrpWatchdogBudget("erase"), 15 * 60_000);
  assert.equal(twrpWatchdogBudget("write"), 12 * 60_000);
  for (const op of ["backup", "write", "erase"] as const) {
    assert.equal(twrpWatchdogBudget(op) >= TWRP_WATCHDOG_FLOOR_MS, true);
  }
});

test("TWRP watchdog grows with partition size but stays under the cap", () => {
  const small = twrpWatchdogBudget("backup", 64 * 1_048_576);
  assert.equal(small > 15 * 60_000, true);
  const huge = twrpWatchdogBudget("write", 64 * 1_073_741_824);
  assert.equal(huge, TWRP_WATCHDOG_CAP_MS);
  assert.equal(huge <= TWRP_WATCHDOG_CAP_MS, true);
});

test("TWRP watchdog ignores zero, negative and NaN sizes and stays finite under huge sizes", () => {
  for (const size of [0, -1024, NaN]) {
    for (const op of ["backup", "write", "erase"] as const) {
      const budget = twrpWatchdogBudget(op, size);
      assert.equal(Number.isFinite(budget), true);
      assert.equal(budget >= TWRP_WATCHDOG_FLOOR_MS, true);
      assert.equal(budget <= TWRP_WATCHDOG_CAP_MS, true);
      assert.equal(budget, twrpWatchdogBudget(op));
    }
  }

  const huge = twrpWatchdogBudget("backup", 2 ** 53);
  assert.equal(Number.isFinite(huge), true);
  assert.equal(huge, TWRP_WATCHDOG_CAP_MS);
});
