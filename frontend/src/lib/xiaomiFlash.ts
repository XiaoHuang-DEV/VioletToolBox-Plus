/**
 * Confirm-phrase assembly for the official Xiaomi fastboot flash.
 *
 * Mirrors the backend RequireConfirm composition order: the base token, then
 * WIPE-DATA (data wipe), then the optional relock phrase, then the optional
 * anti-rollback override phrase. Keep the order in sync with
 * `BasicXiaomiFlash` in WebUIBridge.Basic.cs.
 */
export function buildXiaomiFlashConfirmToken(clearData: boolean, lockBl: boolean, skipArbCheck: boolean): string {
  const parts = ["XIAOMI-FLASH"];
  if (clearData) parts.push("WIPE-DATA");
  if (lockBl) parts.push("BL-LOCK");
  if (skipArbCheck) parts.push("SKIP-ARB-CHECK");
  return parts.join("+");
}
