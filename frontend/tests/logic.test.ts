import { test } from "node:test";
import assert from "node:assert/strict";

import { clampPercent } from "../src/lib/percent.ts";
import {
  validateDeviceRemotePath,
  safeDeviceFileName,
  sanitizeDeviceFileName,
} from "../src/lib/devicePath.ts";
import { parseContactQueryLine } from "../src/lib/contacts.ts";
import {
  ougaPartitionBaseName,
  ougaRequiresProductBinding,
  isValidExpectedProduct,
} from "../src/lib/ougaProductBinding.ts";
import { buildXiaomiFlashConfirmToken } from "../src/lib/xiaomiFlash.ts";

test("clampPercent falls back to 0 for non-finite and non-numeric input", () => {
  assert.equal(clampPercent(NaN), 0);
  assert.equal(clampPercent(Infinity), 0);
  assert.equal(clampPercent(-Infinity), 0);
  assert.equal(clampPercent("42"), 0);
  assert.equal(clampPercent(null), 0);
  assert.equal(clampPercent(undefined), 0);
});

test("clampPercent clamps negative and over-100 values", () => {
  assert.equal(clampPercent(-5), 0);
  assert.equal(clampPercent(0), 0);
  assert.equal(clampPercent(42), 42);
  assert.equal(clampPercent(100), 100);
  assert.equal(clampPercent(150), 100);
});

test("validateDeviceRemotePath rejects empty, relative, traversal and control-char paths", () => {
  assert.equal(validateDeviceRemotePath("").ok, false);
  assert.equal(validateDeviceRemotePath("   ").ok, false);
  assert.equal(validateDeviceRemotePath("sdcard/foo").ok, false);
  assert.equal(validateDeviceRemotePath("/sdcard/../foo").ok, false);
  assert.equal(validateDeviceRemotePath("/sdcard/foo\\bar").ok, false);
  assert.equal(validateDeviceRemotePath("/sdcard/foo\u0001bar").ok, false);
});

test("validateDeviceRemotePath accepts a normal absolute POSIX path", () => {
  assert.equal(validateDeviceRemotePath("/sdcard/").ok, true);
  assert.equal(validateDeviceRemotePath("/sdcard/Download/backup.vcf").ok, true);
});

test("safeDeviceFileName rejects paths, traversal and control characters", () => {
  assert.equal(safeDeviceFileName("contacts.vcf"), true);
  assert.equal(safeDeviceFileName("../contacts.vcf"), false);
  assert.equal(safeDeviceFileName("dir/contacts.vcf"), false);
  assert.equal(safeDeviceFileName("contacts\\vcf"), false);
  assert.equal(safeDeviceFileName("contacts\u0001.vcf"), false);
  assert.equal(safeDeviceFileName(""), false);
});

test("sanitizeDeviceFileName falls back to the default name", () => {
  assert.equal(sanitizeDeviceFileName("contacts.vcf"), "contacts.vcf");
  assert.equal(sanitizeDeviceFileName("../contacts.vcf"), "contacts.vcf");
  assert.equal(sanitizeDeviceFileName("bad/name.vcf", "backup.vcf"), "backup.vcf");
});

test("parseContactQueryLine extracts name and phone from a normal line", () => {
  const row = parseContactQueryLine("display_name=张三,data1=13800000000");
  assert.deepEqual(row, { name: "张三", phone: "13800000000" });
});

test("parseContactQueryLine keeps commas inside the contact name", () => {
  const row = parseContactQueryLine("display_name=张,三,data1=13800000000");
  assert.deepEqual(row, { name: "张,三", phone: "13800000000" });
});

test("parseContactQueryLine returns null when a field is missing or empty", () => {
  assert.equal(parseContactQueryLine("display_name=张三"), null);
  assert.equal(parseContactQueryLine("data1=13800000000"), null);
  assert.equal(parseContactQueryLine("display_name=,data1=13800000000"), null);
  assert.equal(parseContactQueryLine("display_name=张三,data1="), null);
  assert.equal(parseContactQueryLine(""), null);
});

test("ougaPartitionBaseName strips the trailing slot suffix", () => {
  assert.equal(ougaPartitionBaseName("abl_a"), "abl");
  assert.equal(ougaPartitionBaseName("xbl_config_b"), "xbl_config");
  assert.equal(ougaPartitionBaseName("xbl_config"), "xbl_config");
});

test("ougaRequiresProductBinding flags boot-chain partitions and waives data-only packages", () => {
  assert.equal(ougaRequiresProductBinding(["abl_a", "tz_b", "super"]), true);
  assert.equal(ougaRequiresProductBinding(["BOOTLOADER", "aop"]), true);
  assert.equal(ougaRequiresProductBinding(["super", "userdata", "boot", "init_boot", "vendor_boot"]), false);
  assert.equal(ougaRequiresProductBinding([]), false);
});

test("isValidExpectedProduct accepts product codes and rejects malformed values", () => {
  assert.equal(isValidExpectedProduct("casablanca"), true);
  assert.equal(isValidExpectedProduct("OnePlus_13-5G"), true);
  assert.equal(isValidExpectedProduct("  model-x1  "), true);
  assert.equal(isValidExpectedProduct(""), false);
  assert.equal(isValidExpectedProduct("   "), false);
  assert.equal(isValidExpectedProduct("model/name"), false);
  assert.equal(isValidExpectedProduct("model name"), false);
  assert.equal(isValidExpectedProduct("a".repeat(65)), false);
});

test("edl whole-ROM flash blocks boot-chain packages without a product code and waives data-only packages", () => {
  const blocksWithoutProduct = (parts: string[], code: string) =>
    ougaRequiresProductBinding(parts) && code.trim() === "";
  assert.equal(blocksWithoutProduct(["abl_a", "xbl_config_b", "tz"], ""), true);
  assert.equal(blocksWithoutProduct(["abl_a", "hyp_b"], "casablanca"), false);
  assert.equal(blocksWithoutProduct(["super", "userdata", "boot", "init_boot"], ""), false);
});

test("buildXiaomiFlashConfirmToken joins phrases in backend order", () => {
  assert.equal(buildXiaomiFlashConfirmToken(false, false), "XIAOMI-FLASH");
  assert.equal(buildXiaomiFlashConfirmToken(true, false), "XIAOMI-FLASH+BL-LOCK");
  assert.equal(buildXiaomiFlashConfirmToken(false, true), "XIAOMI-FLASH+SKIP-ARB-CHECK");
  assert.equal(buildXiaomiFlashConfirmToken(true, true), "XIAOMI-FLASH+BL-LOCK+SKIP-ARB-CHECK");
});
