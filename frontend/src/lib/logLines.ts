export type LogLevel = "info" | "success" | "warn" | "error";

export interface LogLine {
  level: LogLevel;
  text: string;
  ts: number;
}

export const LOG_LINE_CAPACITY = 500;

/**
 * Append freshly produced lines and retain only the newest `capacity` entries.
 * Batching lets the page pay one concat and one trim per batch instead of
 * copying the whole history for every incoming line.
 */
export function appendLogLines(
  existing: readonly LogLine[],
  incoming: readonly LogLine[],
  capacity: number = LOG_LINE_CAPACITY
): LogLine[] {
  if (incoming.length === 0) return existing as LogLine[];
  if (capacity <= 0) return [];
  const combined = existing.concat(incoming);
  return combined.length > capacity ? combined.slice(combined.length - capacity) : combined;
}