import { useEffect, useState } from "react";
import { Alert, Button, ProgressBar } from "@heroui/react";
import { AlertTriangle, Download, X } from "lucide-react";

import { api, onHostEvent } from "../lib/api";
import type { ToolStatus } from "../lib/api";
import { clampPercent } from "../lib/percent";
import { userMessage } from "../lib/userMessage";
import { useI18n } from "../i18n";

interface ToolInstallProgressEvent {
  operationId?: number;
  name?: string;
  stage?: string;
  downloadedBytes?: number;
  totalBytes?: number | null;
  percent?: number | null;
}

interface ToolInstallNoticeProps {
  /** Logical tool name as reported by the host catalog (adb, fastboot, scrcpy, ...). */
  tool: string;
  /** Latest status entry for this tool; null/undefined hides the notice. */
  status: ToolStatus | null | undefined;
  /** Page-specific alert title; falls back to the generic missing-component title. */
  title?: string;
  /** Page-specific description used when the host sent neither reason nor hint. */
  fallback?: string;
  /** Called after a successful install so the page can reload the tool catalog. */
  onInstalled?: () => void | Promise<void>;
  /** Optional log sink; lifecycle lines are mirrored into the page log. */
  onLog?: (level: "info" | "success" | "warn" | "error", message: string) => void;
  className?: string;
}

/**
 * Warning banner for a tool that does not resolve on this machine. When the host
 * marks the tool as provisionable, the banner offers a download action with live
 * progress and a cancel button; otherwise it only explains the missing reason and
 * where a self-built binary belongs. Rendering is suppressed once the tool resolves
 * so pages can mount it unconditionally next to their status data.
 */
export function ToolInstallNotice({
  tool,
  status,
  title,
  fallback,
  onInstalled,
  onLog,
  className,
}: ToolInstallNoticeProps) {
  const { t } = useI18n();
  const [installing, setInstalling] = useState(false);
  const [percent, setPercent] = useState<number | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    return onHostEvent((ev) => {
      if (ev.method !== "toolInstall.progress") return;
      const payload = ev.args as ToolInstallProgressEvent | null | undefined;
      if (!payload || payload.name !== tool) return;
      setPercent(typeof payload.percent === "number" ? clampPercent(payload.percent) : null);
    });
  }, [tool]);

  if (!status || status.available) return null;

  const runInstall = async () => {
    if (installing) return;
    setInstalling(true);
    setError(null);
    setPercent(0);
    onLog?.("info", t("tool.install.logStart", { tool }));
    try {
      const result = await api.toolInstall(tool);
      setPercent(100);
      onLog?.(
        "success",
        result.fromCache ? t("tool.install.logCached", { tool }) : t("tool.install.logDone", { tool }),
      );
      await onInstalled?.();
    } catch (e) {
      const message = userMessage((e as Error).message);
      setError(message);
      onLog?.("error", t("tool.install.logFailed", { tool, error: message }));
    } finally {
      setInstalling(false);
    }
  };

  const requestCancel = async () => {
    try {
      await api.toolInstallCancel();
    } catch {
      // A rejected cancel request leaves the download running; the install promise
      // still settles and clears the busy state.
    }
  };

  const reason = status.missingReason || status.hint || fallback || "";
  const detail = status.missingReason && status.hint ? status.hint : "";

  return (
    <Alert status="warning" className={className}>
      <Alert.Indicator>
        <AlertTriangle size={15} />
      </Alert.Indicator>
      <Alert.Content>
        <Alert.Title>{title ?? t("tool.install.title", { tool })}</Alert.Title>
        <Alert.Description>
          {reason}
          {detail && <span className="mt-1 block opacity-70">{detail}</span>}
        </Alert.Description>
        {status.provisionable && (
          <div className="mt-2.5 flex flex-col gap-2">
            <div className="flex flex-wrap items-center gap-2">
              {installing ? (
                <Button variant="secondary" size="sm" onPress={() => void requestCancel()}>
                  <X size={13} />
                  {t("tool.install.cancel")}
                </Button>
              ) : (
                <Button variant="primary" size="sm" onPress={() => void runInstall()}>
                  <Download size={13} />
                  {t("tool.install.action")}
                </Button>
              )}
              {installing && (
                <span className="text-[12px] text-foreground/60">
                  {percent === null
                    ? t("tool.install.downloading")
                    : t("tool.install.progress", { percent: Math.round(percent) })}
                </span>
              )}
            </div>
            {installing && <ProgressBar value={percent ?? 0} color="accent" size="sm" />}
            {error && <p className="text-[12px] text-danger">{error}</p>}
          </div>
        )}
      </Alert.Content>
    </Alert>
  );
}
