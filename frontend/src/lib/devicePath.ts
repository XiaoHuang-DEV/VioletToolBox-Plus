/**
 * Validation helpers for device-side paths and filenames accepted from the
 * Web UI. These mirror the backend SafePath rules: absolute Android paths,
 * single-segment filenames, no traversal segments or control characters.
 */

import { translate } from "../i18n/translate.ts";

const MAX_FILE_NAME_LENGTH = 255;

export interface PathValidation {
  ok: boolean;
  reason?: string;
}

function hasControlChar(value: string): boolean {
  for (const ch of value) {
    if (ch.charCodeAt(0) < 0x20) return true;
  }
  return false;
}

/**
 * Validate an Android device remote path (adb push/pull target or source).
 * Must be an absolute POSIX path, non-empty, with no `..` segment,
 * backslash or control character.
 */
export function validateDeviceRemotePath(path: string): PathValidation {
  const value = (path || "").trim();
  if (!value) return { ok: false, reason: translate("devicePath.empty") };
  if (!value.startsWith("/")) return { ok: false, reason: translate("devicePath.notAbsolute") };
  if (value.includes("\\")) return { ok: false, reason: translate("devicePath.backslash") };
  if (hasControlChar(value)) return { ok: false, reason: translate("devicePath.controlChars") };
  const segments = value.split("/");
  if (segments.some((seg) => seg === "..")) {
    return { ok: false, reason: translate("devicePath.traversal") };
  }
  return { ok: true };
}

/**
 * Check that a device-returned name is a single safe filename, never a path.
 */
export function safeDeviceFileName(name: string): boolean {
  if (!name || name.length > MAX_FILE_NAME_LENGTH) return false;
  if (/[\\/]/.test(name)) return false;
  // Reject only an actual traversal segment, not the `..` substring inside a
  // legitimate name such as `my..backup.vcf`.
  const segments = name.split(/[\\/]/);
  if (segments.some((seg) => seg === "..")) return false;
  if (hasControlChar(name)) return false;
  return true;
}

/**
 * Return the filename when safe, otherwise the fallback name.
 */
export function sanitizeDeviceFileName(name: string, fallback = "contacts.vcf"): string {
  return safeDeviceFileName(name) ? name : fallback;
}
