import { test } from "node:test";
import assert from "node:assert/strict";

import { isLongOp } from "../src/lib/bridge.ts";
import {
  startDoneWatchdog,
  clearAllActiveWatchdogs,
  activeWatchdogCount,
} from "../src/lib/awaitDone.ts";
import { safeDeviceFileName, sanitizeDeviceFileName } from "../src/lib/devicePath.ts";
import { api, pickOrNull } from "../src/lib/api.ts";

test("safeDeviceFileName accepts the .. substring inside a legitimate name", () => {
  assert.equal(safeDeviceFileName("my..backup.vcf"), true);
  assert.equal(safeDeviceFileName("photo..1.jpg"), true);
  assert.equal(sanitizeDeviceFileName("my..backup.vcf"), "my..backup.vcf");
});

test("safeDeviceFileName rejects a real traversal segment", () => {
  assert.equal(safeDeviceFileName(".."), false);
  assert.equal(safeDeviceFileName("../contacts.vcf"), false);
  assert.equal(safeDeviceFileName("dir/../contacts.vcf"), false);
  assert.equal(sanitizeDeviceFileName("dir/../x.vcf", "backup.vcf"), "backup.vcf");
});

test("LONG_OPS covers EDL long tasks, download zone catalog and existing catalog methods", () => {
  for (const method of [
    "edl.factoryReset",
    "edl.backupGpt",
    "edl.backupModemFingerprint",
    "edl.forceOem",
    "edl.formatLun",
    "cmd.exec",
    "edl.flashPreflight",
    "edl.cloudLoaders",
    "edl.cloudDownload",
    "downloadZone.fetchList",
    "edl.parseXml",
    "rom.series",
    "rom.repairNetwork",
    "repair.catalog.devices",
    "patch.gkiBuild",
    "downgrade.packageMetadata",
    "app.installApks",
    "app.freeze",
    "app.unfreeze",
    "app.clearData",
    "app.freezeMiuiUpdater",
    "app.restoreMiuiUpdater",
  ]) {
    assert.equal(isLongOp(method), true, `${method} should use the long budget`);
  }
  for (const method of ["device.refresh", "file.pick", "folder.pick"]) {
    assert.equal(isLongOp(method), false, `${method} should keep the short budget`);
  }
});

test("watchdog registry tracks armed watchdogs and clearAll disposes every one", () => {
  clearAllActiveWatchdogs();
  assert.equal(activeWatchdogCount(), 0);

  const w1 = startDoneWatchdog("default", () => {});
  startDoneWatchdog("repair", () => {});
  assert.equal(activeWatchdogCount(), 2);

  w1.clear();
  assert.equal(activeWatchdogCount(), 1);

  clearAllActiveWatchdogs();
  assert.equal(activeWatchdogCount(), 0);
});

test("pickOrNull resolves null on rejection and keeps a successful result", async () => {
  assert.equal(await pickOrNull<{ path: string }>(Promise.reject(new Error("host down"))), null);
  assert.deepEqual(await pickOrNull(Promise.resolve({ path: "/sdcard/x.vcf" })), {
    path: "/sdcard/x.vcf",
  });
});

test("api exposes a repairStop wrapper for the repair.cancel channel", () => {
  assert.equal(typeof api.repairStop, "function");
});
