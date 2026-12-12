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
import {
  oppositeSlot,
  formatWirelessEndpoint,
  formatBytes,
  noticeNextIndex,
} from "../src/lib/homeTools.ts";
import {
  isNoticeDismissed,
  noticeSignature,
} from "../src/lib/noticeDismissal.ts";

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
  assert.equal(ougaRequiresProductBinding(["super"]), true);
  assert.equal(ougaRequiresProductBinding(["boot", "init_boot", "vendor_boot"]), true);
  assert.equal(ougaRequiresProductBinding(["vbmeta", "dtbo", "vbmeta_system"]), true);
  assert.equal(ougaRequiresProductBinding(["userdata", "metadata", "cache"]), false);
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
  assert.equal(blocksWithoutProduct(["super"], ""), true);
  assert.equal(blocksWithoutProduct(["boot", "vbmeta"], ""), true);
  assert.equal(blocksWithoutProduct(["userdata", "metadata"], ""), false);
});

test("buildXiaomiFlashConfirmToken joins phrases in backend order", () => {
  assert.equal(buildXiaomiFlashConfirmToken(false, false, false), "XIAOMI-FLASH");
  assert.equal(buildXiaomiFlashConfirmToken(true, true, false), "XIAOMI-FLASH+WIPE-DATA+BL-LOCK");
  assert.equal(buildXiaomiFlashConfirmToken(false, false, true), "XIAOMI-FLASH+SKIP-ARB-CHECK");
  assert.equal(buildXiaomiFlashConfirmToken(true, true, true), "XIAOMI-FLASH+WIPE-DATA+BL-LOCK+SKIP-ARB-CHECK");
});

test("oppositeSlot mirrors backend a/b rules and rejects anything else", () => {
  assert.equal(oppositeSlot("a"), "b");
  assert.equal(oppositeSlot("b"), "a");
  assert.equal(oppositeSlot("A"), "b");
  assert.equal(oppositeSlot(" b "), "a");
  assert.equal(oppositeSlot("c"), null);
  assert.equal(oppositeSlot(""), null);
  assert.equal(oppositeSlot(undefined), null);
});

test("formatWirelessEndpoint joins trimmed ip and port and rejects empty input", () => {
  assert.equal(formatWirelessEndpoint("192.168.1.10", "5555"), "192.168.1.10:5555");
  assert.equal(formatWirelessEndpoint(" 10.0.0.2 ", " 5555 "), "10.0.0.2:5555");
  assert.equal(formatWirelessEndpoint("", "5555"), null);
  assert.equal(formatWirelessEndpoint("192.168.1.10", ""), null);
});

test("formatBytes renders human sizes and falls back to dash for invalid input", () => {
  assert.equal(formatBytes(0), "0 B");
  assert.equal(formatBytes(1536), "1.5 KB");
  assert.equal(formatBytes(1048576), "1.0 MB");
  assert.equal(formatBytes(NaN), "-");
  assert.equal(formatBytes(-5), "-");
  assert.equal(formatBytes(undefined), "-");
});

test("noticeNextIndex wraps around the list and keeps a single item at 0", () => {
  assert.equal(noticeNextIndex(0, 3), 1);
  assert.equal(noticeNextIndex(2, 3), 0);
  assert.equal(noticeNextIndex(0, 1), 0);
  assert.equal(noticeNextIndex(4, 0), 0);
});

test("noticeSignature changes when notice text or link changes", () => {
  const base = noticeSignature([{ text: "开源公告", url: "https://example.com/star" }]);
  assert.equal(
    base,
    noticeSignature([{ text: " 开源公告 ", url: " https://example.com/star " }])
  );
  const renamed = noticeSignature([{ text: "版本公告", url: "https://example.com/star" }]);
  const relinked = noticeSignature([{ text: "开源公告", url: "https://example.com/new" }]);
  assert.equal(base === renamed, false);
  assert.equal(base === relinked, false);
});

test("isNoticeDismissed only accepts the exact current signature", () => {
  assert.equal(isNoticeDismissed(null, "abc"), false);
  assert.equal(isNoticeDismissed("", "abc"), false);
  assert.equal(isNoticeDismissed("abc", "abc"), true);
  assert.equal(isNoticeDismissed("old", "abc"), false);
});
