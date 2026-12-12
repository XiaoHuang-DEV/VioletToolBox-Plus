/**
 * Pure helpers for the device file browser. Validation rules mirror the backend
 * `DeviceEntryPolicy` so the UI can reject bad input before a bridge round-trip;
 * the backend re-validates every value as the final safety gate.
 */

import { translate, type I18nKey } from "../i18n/translate.ts";

export type FsLocation = "storage" | "camera" | "root";

export interface FsEntry {
  name: string;
  path: string;
  isDir: boolean;
  modified: number;
  mode: number;
  ext: string;
  previewable: boolean;
}

export interface FsLocationPreset {
  labelKey: I18nKey;
  path: string;
  root: boolean;
}

/** Location presets shown in the browser location radio group. */
export const FS_LOCATION_PRESET: Record<FsLocation, FsLocationPreset> = {
  storage: { labelKey: "fs.preset.storage", path: "/sdcard/", root: false },
  camera: { labelKey: "fs.preset.camera", path: "/sdcard/DCIM/Camera/", root: false },
  root: { labelKey: "fs.preset.root", path: "/", root: true },
};

const NAME_METACHARS = [
  "/", "\\", "\0", "\r", "\n", "\t",
  ";", "&", "|", "$", "`", ">", "<", "\"", "'", "{", "}", "*", "?", "(", ")",
];

const PREVIEW_EXTENSIONS = new Set([".jpg", ".jpeg", ".png", ".bmp", ".gif"]);

/** Maximum entry name length in UTF-8 bytes, matching the backend policy. */
export const MAX_ENTRY_NAME_BYTES = 255;

/**
 * Validate a single-segment entry name. Returns a reason when rejected so the
 * UI can explain the failure inline.
 */
export function validateEntryName(name: string): { ok: boolean; reason?: string } {
  if (!name || !name.trim()) return { ok: false, reason: translate("fs.name.empty") };
  const trimmed = name.trim();
  if (trimmed === "." || trimmed === "..") {
    return { ok: false, reason: translate("fs.name.dotSegment") };
  }
  if (NAME_METACHARS.some((ch) => trimmed.includes(ch))) {
    return { ok: false, reason: translate("fs.name.illegalChars") };
  }
  for (const ch of trimmed) {
    if (ch.charCodeAt(0) < 0x20) {
      return { ok: false, reason: translate("fs.name.controlChars") };
    }
  }
  if (new TextEncoder().encode(trimmed).length > MAX_ENTRY_NAME_BYTES) {
    return {
      ok: false,
      reason: translate("fs.name.tooLong", { bytes: MAX_ENTRY_NAME_BYTES }),
    };
  }
  return { ok: true };
}

/** Join a validated parent directory and a single-segment name into an absolute device path. */
export function combineDevicePath(parent: string, name: string): string {
  const trimmedParent = parent.replace(/\/+$/, "");
  return trimmedParent.length === 0 ? `/${name}` : `${trimmedParent}/${name}`;
}

/** Return the parent directory of an absolute device path; "/" when at the root. */
export function parentOfPath(path: string): string {
  const trimmed = path.replace(/\/+$/, "");
  const idx = trimmed.lastIndexOf("/");
  if (idx <= 0) return "/";
  return trimmed.slice(0, idx);
}

/** Sort directories first, then by locale-aware name order. */
export function sortEntries(entries: FsEntry[]): FsEntry[] {
  return [...entries].sort((a, b) => {
    if (a.isDir !== b.isDir) return a.isDir ? -1 : 1;
    return a.name.localeCompare(b.name, "zh-Hans-CN");
  });
}

export function isPreviewableImage(ext: string): boolean {
  return PREVIEW_EXTENSIONS.has(ext.toLowerCase());
}

/** Format a byte count into a human-readable size string. */
export function formatSize(bytes: number | undefined): string {
  if (typeof bytes !== "number" || !Number.isFinite(bytes) || bytes < 0) return "-";
  if (bytes < 1024) return `${bytes} B`;
  const units = ["KB", "MB", "GB"];
  let value = bytes / 1024;
  let unitIndex = 0;
  while (value >= 1024 && unitIndex < units.length - 1) {
    value /= 1024;
    unitIndex += 1;
  }
  return `${value.toFixed(value >= 100 ? 0 : 1)} ${units[unitIndex]}`;
}
