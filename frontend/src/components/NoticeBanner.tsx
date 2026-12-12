import { useEffect, useState } from "react";
import { Megaphone, ExternalLink, X } from "lucide-react";
import { Button } from "@heroui/react";
import { api } from "../lib/api";
import { useI18n } from "../i18n";
import { noticeNextIndex } from "../lib/homeTools";
import {
  NOTICE_DISMISS_KEY,
  isNoticeDismissed,
  noticeSignature,
} from "../lib/noticeDismissal";

interface NoticeItem {
  text: string;
  url?: string;
}

const ROTATE_MS = 6000;

/**
 * Broadcast notice bar. The feed fetch failure (offline, malformed, timeout)
 * keeps the bar hidden silently; only successful items render. Multiple items
 * rotate on a timer; an item with an http/https URL opens through
 * shell.openExternal.
 */
export default function NoticeBanner() {
  const { t } = useI18n();
  const [items, setItems] = useState<NoticeItem[]>([]);
  const [index, setIndex] = useState(0);
  const [openError, setOpenError] = useState<string | null>(null);
  const [dismissed, setDismissed] = useState(false);

  useEffect(() => {
    let cancelled = false;
    api
      .noticeFetch()
      .then((r) => {
        if (cancelled) return;
        if (r.ok && r.items && r.items.length > 0) {
          const next = r.items.slice(0, 20);
          setItems(next);
          try {
            setDismissed(
              isNoticeDismissed(
                localStorage.getItem(NOTICE_DISMISS_KEY),
                noticeSignature(next)
              )
            );
          } catch {
            /* Storage unavailable: keep the bar visible. */
          }
        }
      })
      .catch(() => {
        /* Feed unreachable: stay hidden, do not surface an error popup. */
      });
    return () => {
      cancelled = true;
    };
  }, []);

  useEffect(() => {
    if (items.length <= 1) return;
    const timer = setInterval(
      () => setIndex((i) => noticeNextIndex(i, items.length)),
      ROTATE_MS
    );
    return () => clearInterval(timer);
  }, [items.length]);

  if (items.length === 0 || dismissed) return null;
  const current = items[index % items.length];
  if (!current) return null;

  const dismiss = () => {
    setDismissed(true);
    try {
      localStorage.setItem(NOTICE_DISMISS_KEY, noticeSignature(items));
    } catch {
      /* Session-only dismissal when storage is unavailable. */
    }
  };

  const open = async () => {
    if (!current.url) return;
    setOpenError(null);
    try {
      await api.shellOpenExternal(current.url);
    } catch (e) {
      console.error("[notice] openExternal failed:", e);
      setOpenError(t("notice.openFailed"));
    }
  };

  return (
    <div className="flex h-9 shrink-0 items-center gap-2 border-b border-[var(--border)] bg-surface-secondary px-4">
      <Megaphone size={14} className="shrink-0 text-accent" />
      {current.url ? (
        <button
          onClick={open}
          className="flex min-w-0 items-center gap-1.5 text-left text-[12.5px] text-foreground/70 hover:text-accent"
        >
          <span className="truncate">{current.text}</span>
          <ExternalLink size={12} className="shrink-0" />
        </button>
      ) : (
        <span className="min-w-0 truncate text-[12.5px] text-foreground/70">{current.text}</span>
      )}
      {openError ? (
        <span className="shrink-0 text-[11.5px] text-danger">{openError}</span>
      ) : null}
      {items.length > 1 ? (
        <span className="ml-auto flex shrink-0 items-center gap-1">
          {items.map((_, i) => (
            <span
              key={i}
              className={`h-1 w-1 rounded-full ${i === index % items.length ? "bg-accent" : "bg-foreground/20"}`}
            />
          ))}
        </span>
      ) : null}
      <Button
        isIconOnly
        variant="ghost"
        size="sm"
        className={`${items.length > 1 ? "" : "ml-auto"} h-7 w-7 min-w-0 shrink-0 rounded-lg text-foreground/40 hover:bg-foreground/5 hover:text-foreground`}
        onPress={dismiss}
        aria-label={t("notice.dismiss")}
      >
        <X size={14} />
      </Button>
    </div>
  );
}
