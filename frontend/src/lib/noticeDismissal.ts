export const NOTICE_DISMISS_KEY = "vtb.notice.dismissed.v1";

export interface DismissibleNotice {
  text: string;
  url?: string;
}

/**
 * A stable fingerprint of the current feed. Dismissal applies only to this
 * exact set of notices: when the server publishes a new or edited notice the
 * signature changes and the bar becomes visible again.
 */
export function noticeSignature(items: DismissibleNotice[]): string {
  return items
    .map((item) => `${item.text.trim()}\u001f${(item.url ?? "").trim()}`)
    .join("\u001e");
}

export function isNoticeDismissed(raw: string | null, signature: string): boolean {
  return raw !== null && raw === signature;
}
