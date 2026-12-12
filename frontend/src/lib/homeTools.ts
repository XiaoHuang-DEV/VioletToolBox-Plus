/**
 * Pure helpers for the home-page device tools. The rules mirror the backend
 * validators (FastbootSlot, WirelessDebugEndpoint) so the UI hint never
 * contradicts the server-side gate; no device or network access here.
 */

/** Backend FastbootSlot.Opposite: only a/b are valid; anything else returns null. */
export function oppositeSlot(slot?: string): "a" | "b" | null {
  const normalized = slot?.trim().toLowerCase();
  if (normalized === "a") return "b";
  if (normalized === "b") return "a";
  return null;
}

/** Join IP and port into the endpoint string the backend validator expects (ip:port). */
export function formatWirelessEndpoint(ip: string, port: string): string | null {
  const trimmedIp = ip.trim();
  const trimmedPort = port.trim();
  if (!trimmedIp || !trimmedPort) return null;
  return `${trimmedIp}:${trimmedPort}`;
}

/** Human-readable byte size for generic ZIP entries; unknown sizes render "-". */
export function formatBytes(value?: number): string {
  if (typeof value !== "number" || !Number.isFinite(value) || value < 0) return "-";
  if (value < 1024) return `${value} B`;
  const units = ["KB", "MB", "GB", "TB"];
  let size = value / 1024;
  let unit = 0;
  while (size >= 1024 && unit < units.length - 1) {
    size /= 1024;
    unit += 1;
  }
  return `${size.toFixed(size >= 100 ? 0 : 1)} ${units[unit]}`;
}

/** Advance the rotating notice index; a single-item list stays at index 0. */
export function noticeNextIndex(current: number, count: number): number {
  if (count <= 1) return 0;
  return (current + 1) % count;
}
