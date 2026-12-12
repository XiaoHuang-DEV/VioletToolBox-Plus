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
 * Masks machine paths and executable names inside a block of raw tool output
 * (adb / fastboot / loader stderr or script stdout) while keeping the rest of
 * the text, multiline layout and error wording intact: troubleshooting detail
 * must stay readable, only the host layout is hidden.
 */
const DETAIL_PATTERNS: ReadonlyArray<[RegExp, I18nKey]> = [
  [/\b[A-Za-z0-9_.\-]+\.exe\b/gi, "userMessage.placeholder.component"],
];

const QUOTED_UNC = /(["'])(?:\\\\|\/\/)[^"']*\1/g;
const QUOTED_PATH = /(["'])[A-Za-z]:\\[^"']*\1/g;
const BARE_UNC = /(?:\\\\|\/\/)[^\s"'<>|,:;()]+/g;
const BARE_PATH = /[A-Za-z]:\\[^\s"'<>|,:;()]*/g;

/**
 * Replace quoted paths as a whole first: unquoted matching has to stop at the
 * first whitespace, which would leave the tail of a path containing spaces
 * (for example a Program Files install) on screen.
 */
function maskPaths(text: string): string {
  const pathWord = translate("userMessage.placeholder.path");
  const uncWord = translate("userMessage.placeholder.uncPath");
  return text
    .replace(QUOTED_UNC, (_match, quote: string) => quote + uncWord + quote)
    .replace(QUOTED_PATH, (_match, quote: string) => quote + pathWord + quote)
    .replace(BARE_UNC, uncWord)
    .replace(BARE_PATH, pathWord);
}

export function redactDetail(raw?: string | null): string {
  if (raw == null) return "";
  let text = maskPaths(raw);
  for (const [pattern, key] of DETAIL_PATTERNS) text = text.replace(pattern, translate(key));
  return text
    .split("\n")
    .map((line) => line.trim())
    .filter(Boolean)
    .join("\n");
}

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
