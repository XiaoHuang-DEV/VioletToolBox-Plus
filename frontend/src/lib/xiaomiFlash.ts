/**
 * Confirm-phrase assembly for the official Xiaomi fastboot flash.
 *
 * Mirrors the backend RequireConfirm composition order: the base token, then the
 * optional relock phrase, then the optional anti-rollback override phrase.
 * Keep the order in sync with `BasicXiaomiFlash` in WebUIBridge.Basic.cs.
 */
export function buildXiaomiFlashConfirmToken(lockBl: boolean, skipArbCheck: boolean): string {
  const parts = ["XIAOMI-FLASH"];
  if (lockBl) parts.push("BL-LOCK");
  if (skipArbCheck) parts.push("SKIP-ARB-CHECK");
  return parts.join("+");
}
