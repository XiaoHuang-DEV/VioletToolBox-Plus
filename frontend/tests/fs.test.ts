import { test } from "node:test";
import assert from "node:assert/strict";

import {
  FS_LOCATION_PRESET,
  combineDevicePath,
  formatSize,
  isPreviewableImage,
  parentOfPath,
  sortEntries,
  validateEntryName,
  type FsEntry,
} from "../src/lib/fs.ts";
import { ensureLang, setLang } from "../src/i18n/translate.ts";

function entry(name: string, path: string, isDir: boolean, ext = ""): FsEntry {
  return { name, path, isDir, modified: 0, mode: 0, ext, previewable: false };
}

test("validateEntryName accepts plain, spaced and non-ASCII names", () => {
  assert.equal(validateEntryName("photo.jpg").ok, true);
  assert.equal(validateEntryName("my backup").ok, true);
  assert.equal(validateEntryName("截图 001").ok, true);
  assert.equal(validateEntryName("éclair-123").ok, true);
});

test("validateEntryName rejects empty, whitespace and traversal segments", () => {
  assert.equal(validateEntryName("").ok, false);
  assert.equal(validateEntryName("   ").ok, false);
  assert.equal(validateEntryName(".").ok, false);
  assert.equal(validateEntryName("..").ok, false);
});

test("validateEntryName rejects separators, shell metacharacters and control chars", () => {
  assert.equal(validateEntryName("a/b").ok, false);
  assert.equal(validateEntryName("a\\b").ok, false);
  assert.equal(validateEntryName("a;b").ok, false);
  assert.equal(validateEntryName("a&b").ok, false);
  assert.equal(validateEntryName("a|b").ok, false);
  assert.equal(validateEntryName("a$b").ok, false);
  assert.equal(validateEntryName("a`b`").ok, false);
  assert.equal(validateEntryName('a"b').ok, false);
  assert.equal(validateEntryName("a'b").ok, false);
  assert.equal(validateEntryName("a*b").ok, false);
  assert.equal(validateEntryName("a?b").ok, false);
  assert.equal(validateEntryName("a)b").ok, false);
  assert.equal(validateEntryName("a\u0001b").ok, false);
  assert.equal(validateEntryName("a\nb").ok, false);
});

test("validateEntryName rejects names over the UTF-8 byte cap", () => {
  const longAscii = "a".repeat(256);
  assert.equal(validateEntryName(longAscii).ok, false);
  // Each Chinese character is 3 UTF-8 bytes; 86 characters exceed 255 bytes.
  const longChinese = "中".repeat(86);
  assert.equal(validateEntryName(longChinese).ok, false);
  assert.equal(validateEntryName("中".repeat(85)).ok, true);
});

test("combineDevicePath joins parent and name and strips trailing slashes", () => {
  assert.equal(combineDevicePath("/sdcard/DCIM/Camera", "photo.jpg"), "/sdcard/DCIM/Camera/photo.jpg");
  assert.equal(combineDevicePath("/sdcard/DCIM/Camera/", "photo.jpg"), "/sdcard/DCIM/Camera/photo.jpg");
  assert.equal(combineDevicePath("/", "Download"), "/Download");
});

test("parentOfPath strips the final segment and stays at root", () => {
  assert.equal(parentOfPath("/sdcard/DCIM/Camera/photo.jpg"), "/sdcard/DCIM/Camera");
  assert.equal(parentOfPath("/sdcard/DCIM/Camera/"), "/sdcard/DCIM");
  assert.equal(parentOfPath("/sdcard"), "/");
  assert.equal(parentOfPath("/"), "/");
});

test("sortEntries puts directories first and orders by locale name", () => {
  const rows = [
    entry("zebra", "/zebra", false, ".jpg"),
    entry("Apple", "/Apple", true),
    entry("banana", "/banana", false),
    entry("Mango", "/Mango", true),
  ];
  const sorted = sortEntries(rows).map((r) => r.name);
  assert.deepEqual(sorted, ["Apple", "Mango", "banana", "zebra"]);
});

test("isPreviewableImage recognizes image extensions only", () => {
  assert.equal(isPreviewableImage(".jpg"), true);
  assert.equal(isPreviewableImage(".JPEG"), true);
  assert.equal(isPreviewableImage(".png"), true);
  assert.equal(isPreviewableImage(".bmp"), true);
  assert.equal(isPreviewableImage(".gif"), true);
  assert.equal(isPreviewableImage(".webp"), false);
  assert.equal(isPreviewableImage(".mp4"), false);
  assert.equal(isPreviewableImage(""), false);
});

test("formatSize renders byte units and falls back for invalid input", () => {
  assert.equal(formatSize(0), "0 B");
  assert.equal(formatSize(512), "512 B");
  assert.equal(formatSize(1024), "1.0 KB");
  assert.equal(formatSize(1536), "1.5 KB");
  assert.equal(formatSize(1048576), "1.0 MB");
  assert.equal(formatSize(undefined), "-");
  assert.equal(formatSize(NaN), "-");
  assert.equal(formatSize(-10), "-");
});

test("location presets expose the three browse positions", () => {
  assert.equal(FS_LOCATION_PRESET.storage.path, "/sdcard/");
  assert.equal(FS_LOCATION_PRESET.camera.path, "/sdcard/DCIM/Camera/");
  assert.equal(FS_LOCATION_PRESET.root.path, "/");
  assert.equal(FS_LOCATION_PRESET.root.root, true);
  assert.equal(FS_LOCATION_PRESET.storage.root, false);
});

test("entry-name reasons follow the active language", async () => {
  await ensureLang("en");
  setLang("en");
  try {
    assert.equal(validateEntryName("").reason, "Name cannot be empty");
    assert.equal(validateEntryName("..").reason, "Name cannot be . or ..");
    assert.equal(validateEntryName("a".repeat(256)).reason, "Name exceeds 255 bytes");
    assert.equal(FS_LOCATION_PRESET.storage.labelKey, "fs.preset.storage");
  } finally {
    setLang("zh");
  }
  assert.equal(validateEntryName("").reason, "名称不能为空");
});
