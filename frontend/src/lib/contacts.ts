/**
 * Parser for `adb content query --projection display_name:data1` output lines.
 * A contact name may itself contain commas, so the name field ends at the
 * separator that precedes the `data1=` field rather than at the first comma.
 */

export interface ContactRow {
  name: string;
  phone: string;
}

const NAME_KEY = "display_name=";
const PHONE_KEY = "data1=";

/**
 * Parse one content-query output line. Returns null when the line lacks both
 * fields or either resolved value is empty.
 */
export function parseContactQueryLine(line: string): ContactRow | null {
  if (!line || !line.includes(NAME_KEY) || !line.includes(PHONE_KEY)) return null;

  const nameStart = line.indexOf(NAME_KEY) + NAME_KEY.length;
  const phoneKeyStart = line.indexOf(PHONE_KEY);
  const phoneStart = phoneKeyStart + PHONE_KEY.length;

  let name = line.slice(nameStart, phoneKeyStart);
  // Drop the field separator that sits right before data1=.
  name = name.replace(/,\s*$/, "").trim();
  const phone = line.slice(phoneStart).trim();

  if (!name || !phone) return null;
  return { name, phone };
}
