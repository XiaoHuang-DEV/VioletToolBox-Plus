/**
 * Normalizes a raw bridge error string before it reaches the UI.
 *
 * Backend sanitization replaces machine paths, profile folders and network
 * shares with placeholders; this module turns those placeholders into plain
 * wording, hides bridge-level transport details, and drops empty fragments so
 * the panel never shows raw tokens. The original error stays in console logs;
 * only the normalized copy renders.
 */
import { translate, type I18nKey } from "../i18n/translate.ts";

const PLACEHOLDERS: ReadonlyArray<[RegExp, I18nKey]> = [
  [/<unc-path>/g, "userMessage.placeholder.uncPath"],
  [/<path>/g, "userMessage.placeholder.path"],
  [/<user>/g, "userMessage.placeholder.user"],
  [/<tool>|<exe>/g, "userMessage.placeholder.component"],
];

/**
 * Sanitize a backend or bridge error message for display. Returns an empty
 * string for null/empty input so callers can fall back to a static prompt.
 */
export function userMessage(raw?: string | null): string {
  if (raw == null) return "";
  let text = raw.trim();
  if (!text) return "";
  if (/^bridge timeout:/i.test(text)) return translate("userMessage.timeout");
  if (text === "host error") return translate("userMessage.hostError");
  for (const [pattern, key] of PLACEHOLDERS) text = text.replace(pattern, translate(key));
  text = text
    .replace(/[;\uff1b]\s*(?:[;\uff1b]\s*)+/g, "; ")
    .replace(/\s{2,}/g, " ")
    .trim();
  return text;
}
