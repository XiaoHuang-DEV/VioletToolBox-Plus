import { useCallback, useEffect, useMemo, useRef, useState } from "react";
import {
  Button,
  Card,
  Checkbox,
  Chip,
  Input,
  Label,
  ProgressBar,
  TextField,
  Tooltip,
} from "@heroui/react";

import {
  AppWindow,
  Download,
  FileText,
  FolderOpen,
  PackageOpen,
  Shield,
  StopCircle,
  Trash2,
  Upload,
} from "lucide-react";
import { PageEmpty } from "../components/PageEmpty";
import ConfirmDialog, { ConfirmSpec } from "../components/ConfirmDialog";
import { api, onHostEvent } from "../lib/api";
import { useI18n, type I18nKey } from "../i18n";
import { clampPercent } from "../lib/percent";
import { startDoneWatchdog, moduleDoneMatchesTag } from "../lib/awaitDone";
import { LongTaskSession } from "../lib/longTaskSession";
import { userMessage } from "../lib/userMessage";

interface LogLine {
  level: "info" | "success" | "warn" | "error";
  text: string;
  ts: number;
}

interface ModuleFile {
  path: string;
  name: string;
  selected: boolean;
}

// Hide scheme (labels carried over from the legacy HiddenEnvironmentView)
const SCHEMES: { id: string; labelKey: I18nKey; descKey: I18nKey }[] = [
  { id: "alpha28", labelKey: "module.scheme.alpha28Label", descKey: "module.scheme.alpha28Desc" },
  { id: "alpha29", labelKey: "module.scheme.alpha29Label", descKey: "module.scheme.alpha29Desc" },
  { id: "suki-lkm", labelKey: "module.scheme.sukiLkmLabel", descKey: "module.scheme.sukiLkmDesc" },
  { id: "suki-gki", labelKey: "module.scheme.sukiGkiLabel", descKey: "module.scheme.sukiGkiDesc" },
];

// Detection apps (labels from the legacy HiddenEnvironmentView quick-install area; selected by default).
// The array values are protocol identifiers sent to the backend; only display labels map to keys.
const DETECT_APPS = [
  "Momo",
  "密钥认证", // i18n-ignore: backend protocol identifier
  "Hunter",
  "春秋检测", // i18n-ignore: backend protocol identifier
  "MT管理器", // i18n-ignore: backend protocol identifier
  "RURU",
  "紫色放大镜", // i18n-ignore: backend protocol identifier
  "Luna",
  "应用检测", // i18n-ignore: backend protocol identifier
];

const DETECT_APP_LABELS: Record<string, I18nKey | null> = {
  密钥认证: "module.detect.keyauth", // i18n-ignore: backend protocol identifier key
  春秋检测: "module.detect.chunqiu", // i18n-ignore: backend protocol identifier key
  MT管理器: "module.detect.mt", // i18n-ignore: backend protocol identifier key
  紫色放大镜: "module.detect.magnifier", // i18n-ignore: backend protocol identifier key
  应用检测: "module.detect.app", // i18n-ignore: backend protocol identifier key
};

export default function Module() {
  const { t } = useI18n();
  const detectLabel = (app: string) => {
    const labelKey = DETECT_APP_LABELS[app];
    return labelKey ? t(labelKey) : app;
  };
  const [zipPath, setZipPath] = useState("");
  const [schemes, setSchemes] = useState<Record<string, boolean>>({});
  const [extraLsp, setExtraLsp] = useState(false);
  const [rescueModule, setRescueModule] = useState(false);
  const [detectApps, setDetectApps] = useState<Record<string, boolean>>(
    Object.fromEntries(DETECT_APPS.map((a) => [a, true]))
  );
  const [modules, setModules] = useState<ModuleFile[]>([]);
  const [hiddenProgress, setHiddenProgress] = useState(0);
  const [busy, setBusy] = useState(false);
  const [pkgUrl, setPkgUrl] = useState<string | null>(null);
  const [pkgNote, setPkgNote] = useState("");
  const [logs, setLogs] = useState<LogLine[]>([]);
  const logRef = useRef<HTMLDivElement>(null);
  const [confirmState, setConfirmState] = useState<ConfirmSpec | null>(null);
  const busyOperationRef = useRef<string | null>(null);
  const session = useMemo(() => new LongTaskSession(), []);

  const pushLog = useCallback((level: LogLine["level"], text: string) => {
    setLogs((l) => [...l.slice(-499), { level, text, ts: Date.now() }]);
  }, []);

  // If the accepted cancel is never confirmed within the grace window, release
  // the busy gate with an explicit unknown-status message instead of claiming
  // the task was cancelled or completed.
  const releaseAfterUnconfirmedCancel = useCallback(() => {
    session.release();
    busyOperationRef.current = null;
    setBusy(false);
    pushLog("warn", t("module.log.cancelUnconfirmed"));
  }, [pushLog, setBusy, session, t]);

  const requestModuleCancel = useCallback(async (): Promise<boolean> => {
    try {
      const r = await api.moduleCancel();
      if (r?.ok) {
        session.acceptCancel();
        pushLog("warn", t("module.log.cancelRequested"));
        session.armCancelFallback(60_000, releaseAfterUnconfirmedCancel);
        return true;
      }
    } catch {
      // Fall through to the unknown-status message below.
    }
    // The host reported no accepted cancellation (or the call failed): release
    // every pending timer and the busy gate instead of leaving the page spinning.
    session.rejectCancel();
    busyOperationRef.current = null;
    setBusy(false);
    pushLog("warn", t("module.log.cancelUnconfirmed"));
    return false;
  }, [pushLog, releaseAfterUnconfirmedCancel, setBusy, session, t]);

  const onWatchdogTimeout = useCallback(async () => {
    await requestModuleCancel();
  }, [requestModuleCancel]);

  const armModuleWatchdog = useCallback(() => {
    session.setWatchdog(startDoneWatchdog("module", onWatchdogTimeout));
  }, [onWatchdogTimeout, session]);

  const bumpModuleWatchdog = useCallback(() => {
    if (!session.acceptsProgress()) return;
    session.refreshWatchdog(() => startDoneWatchdog("module", onWatchdogTimeout));
  }, [onWatchdogTimeout, session]);

  // Clear the pending watchdog and fallback when the page unmounts.
  useEffect(() => () => session.dispose(), [session]);

  useEffect(() => {
    logRef.current?.scrollTo({ top: logRef.current.scrollHeight });
  }, [logs]);

  // Subscribe to low-level events: log(channel=module) live logs, progress hide-ROOT progress, module.done flow end
  useEffect(() => {
    return onHostEvent((ev) => {
      if (ev.method === "log") {
        const e = ev.args as { level?: string; message?: string; channel?: string } | null | undefined;
        if (e?.channel === "module") {
          pushLog((e?.level as LogLine["level"]) || "info", e?.message || "");
        }
      }
      if (ev.method === "progress") {
        const p = ev.args as { percent?: number } | null | undefined;
        if (typeof p?.percent === "number") setHiddenProgress(clampPercent(p.percent));
        bumpModuleWatchdog();
      }
      if (ev.method === "module.done") {
        const d = ev.args as { ok?: boolean; operationId?: number; epoch?: string; error?: string; installed?: number; failed?: number; missing?: number; subOperation?: string } | null | undefined;
        if (d?.subOperation && d.subOperation !== busyOperationRef.current) return;
        const matches =
          typeof d?.operationId === "number"
            ? session.activeId === d.operationId
            : moduleDoneMatchesTag(busyOperationRef.current, d?.subOperation);
        if (!matches) return;
        session.release();
        busyOperationRef.current = null;
        setBusy(false);
        if (d?.ok === false) {
          pushLog(
            "error",
            t("module.log.flowEndError", {
              error:
                userMessage(d?.error) ||
                t("module.log.installFailedMissing", {
                  failed: d?.failed ?? 0,
                  missing: d?.missing ?? 0,
                }),
            })
          );
        } else {
          setHiddenProgress((prev) => (prev > 0 ? 100 : prev));
          pushLog("success", t("module.log.flowEnd"));
        }
      }
    });
  }, [pushLog, bumpModuleWatchdog, session, t]);

  // Select the hidden-environment resource package 7z (maps to the legacy SelectHiddenRootZipButton)
  const pickZip = async () => {
    const r = await api.filePick(
      t("module.pick.zipTitle"),
      t("module.filter.zip")
    );
    if (r?.path) {
      setZipPath(r.path);
      pushLog("success", t("module.log.pickedZip", { path: r.path }));
    }
  };

  // Manually select module files (maps to the legacy SelectModuleButton; multiple files can be added in sequence)
  const pickModule = async () => {
    const r = await api.filePick(
      t("module.pick.moduleTitle"),
      t("module.filter.module")
    );
    if (r?.path) {
      const name = r.path.split(/[\\/]/).pop() || r.path;
      setModules((ms) => [...ms, { path: r.path, name, selected: true }]);
      pushLog("info", t("module.log.addedModule", { name }));
    }
  };

  // Start hiding (primary action: 7z unpack -> su prefix mapping -> push -> install 1/2/3/5(+6/9).zip -> reboot)
  const startHiddenRoot = async () => {
    if (!zipPath) {
      pushLog("warn", t("module.log.pickZipFirst"));
      return;
    }
    const schemeIds = Object.keys(schemes).filter((k) => schemes[k]);
    setConfirmState({
      title: t("module.dialog.hiddenRootTitle"),
      description: t("module.dialog.hiddenRootDesc"),
      confirmText: "HIDDEN-ROOT",
      confirmLabel: t("module.dialog.hiddenRootConfirm"),
      action: async () => {
        busyOperationRef.current = "hidden-root";
        setBusy(true);
        setHiddenProgress(0);
        pushLog("info", t("module.log.submitHiddenRoot"));
        try {
          const r = await api.moduleHiddenRoot({
            zipPath,
            schemes: schemeIds,
            extraLsp,
            rescueModule,
            confirm: "HIDDEN-ROOT",
          });
          if (!r.ok) throw new Error(r.error || t("module.log.hiddenRootAcceptFailed"));
          if (typeof r.operationId === "number") session.start(r.operationId);
          armModuleWatchdog();
          pushLog("info", t("module.log.hiddenRootAccepted"));
        } catch (e) {
          session.release();
          busyOperationRef.current = null;
          pushLog("error", t("module.log.hiddenRootFailed", { error: userMessage((e as Error).message) }));
          setBusy(false);
        }
      },
    });
  };

  // Download the hidden-environment resource package V7.0 (returns the real Lanzou URL; the page collapses it to small text + an open button)
  const downloadPackage = async () => {
    setBusy(true);
    pushLog("info", t("module.log.requestPkgUrl"));
    try {
      const r = await api.moduleDownloadPackage();
      if (r.ok) {
        if (r.url) {
          setPkgUrl(r.url);
          pushLog("success", t("module.log.pkgUrl", { url: r.url }));
        }
        if (r.note) setPkgNote(r.note);
      } else {
        pushLog("error", t("module.log.pkgUrlFailed", { error: userMessage(r.error) || t("module.log.unknownError") }));
      }
    } catch (e) {
      pushLog("error", t("module.log.pkgUrlFailed", { error: userMessage((e as Error).message) }));
    }
    setBusy(false);
  };

  const openPkgUrl = async () => {
    if (!pkgUrl) return;
    try {
      await api.shellOpenExternal(pkgUrl);
    } catch (e) {
      pushLog("error", t("module.log.pkgUrlOpenFailed", { error: userMessage((e as Error).message) }));
    }
  };

  // Quick-install detection apps (search the program directory for real APKs, then adb install -r)
  const installDetectApps = async () => {
    const apps = Object.keys(detectApps).filter((k) => detectApps[k]);
    if (apps.length === 0) {
      pushLog("warn", t("module.log.pickDetectAppFirst"));
      return;
    }
    setBusy(true);
    busyOperationRef.current = "detect-apps";
    pushLog("info", t("module.log.preparingInstall", { count: apps.length }));
    try {
      const r = await api.moduleInstallDetectApps(apps);
      if (!r.ok) throw new Error(r.error || t("module.log.detectInstallAcceptFailed"));
      if (typeof r.operationId === "number") session.start(r.operationId);
      armModuleWatchdog();
      pushLog("info", t("module.log.detectInstallAccepted"));
    } catch (e) {
      session.release();
      busyOperationRef.current = null;
      pushLog("error", t("module.log.detectInstallFailed", { error: userMessage((e as Error).message) }));
      setBusy(false);
    }
  };

  // Module install (adb push to /data/local/tmp -> su verify -> magisk --install-module)
  const startModuleInstall = () => {
    const selected = modules.filter((m) => m.selected);
    if (selected.length === 0) {
      pushLog("warn", t("module.log.moduleListEmpty"));
      return;
    }
    setConfirmState({
      title: t("module.dialog.installTitle"),
      description: t("module.dialog.installDesc", { count: selected.length }),
      confirmText: "MODULE-INSTALL",
      confirmLabel: t("module.dialog.installConfirm"),
      action: async () => {
        setBusy(true);
        busyOperationRef.current = "install";
        pushLog("info", t("module.log.startInstall", { count: selected.length }));
        try {
          const r = await api.moduleInstall(
            selected.map((m) => m.path),
            "MODULE-INSTALL"
          );
          if (!r.ok) throw new Error(r.error || t("module.log.installAcceptFailed"));
          if (typeof r.operationId === "number") session.start(r.operationId);
          armModuleWatchdog();
          pushLog("info", t("module.log.installAccepted"));
        } catch (e) {
          session.release();
          busyOperationRef.current = null;
          pushLog("error", t("module.log.installFailed", { error: userMessage((e as Error).message) }));
          setBusy(false);
        }
      },
    });
  };

  return (
    <div className="mx-auto max-w-[1400px] px-6 py-6">
      {/* Header: left title + right status chip group */}
      <div className="mb-4 flex items-start justify-between">
        <div>
          <h1 className="page-title">{t("module.title")}</h1>
          <p className="page-subtitle">{t("module.subtitle")}</p>
        </div>
        <div className="flex items-center gap-3">
          <Chip color={zipPath ? "success" : "default"} variant="soft" size="md">
            {zipPath ? t("module.chip.zipSelected") : t("module.chip.zipUnselected")}
          </Chip>
          <Button
            variant="danger"
            size="md"
            onPress={() => void requestModuleCancel()}
            isDisabled={!busy}
          >
            <StopCircle size={15} />
            {t("module.button.cancel")}
          </Button>
        </div>
      </div>

      <div className="flex flex-col gap-3">
        {/* Primary card: hide ROOT (core task) */}
        <Card>
          <Card.Header className="flex items-center justify-between gap-2">
            <h2 className="card__title flex items-center gap-2 text-[15px]">
              <Shield size={16} className="text-accent" /> {t("module.card.hideRoot")}
            </h2>
            <Button variant="primary" size="md" onPress={startHiddenRoot} isDisabled={busy || !zipPath}>
              <Upload size={15} />
              {t("module.button.startHide")}
            </Button>
          </Card.Header>
          <Card.Content className="flex flex-col gap-4">
            {/* Resource directory: browse button and input on the right of the same row */}
            <div className="flex items-center gap-2">
              <TextField value={zipPath} onChange={setZipPath} isReadOnly className="flex-1">
                <Label>{t("module.field.zipLabel")}</Label>
                <Input placeholder={t("module.field.zipPlaceholder")} />
              </TextField>
              <Button variant="ghost" size="sm" onPress={pickZip}>
                <FolderOpen size={14} />
                {t("module.button.browse")}
              </Button>
            </div>

            {/* Hide scheme: compact 2 columns */}
            <div>
              <div className="mb-2 text-[13px] font-semibold">{t("module.schemes.title")}</div>
              <div className="grid grid-cols-2 gap-x-4 gap-y-1.5">
                {SCHEMES.map((s) => (
                  <Checkbox
                    key={s.id}
                    id={s.id}
                    isSelected={!!schemes[s.id]}
                    onChange={(v) => setSchemes((p) => ({ ...p, [s.id]: v }))}
                  >
                    <Checkbox.Content>
                      <Checkbox.Control>
                        <Checkbox.Indicator />
                      </Checkbox.Control>
                      <span>
                        {t(s.labelKey)}
                        <span className="ml-1.5 text-[11.5px] text-foreground/45">{t(s.descKey)}</span>
                      </span>
                    </Checkbox.Content>
                  </Checkbox>
                ))}
              </div>
            </div>

            <div className="flex items-center gap-2">
              <Checkbox id="extra-lsp" isSelected={extraLsp} onChange={setExtraLsp}>
                <Checkbox.Content>
                  <Checkbox.Control>
                    <Checkbox.Indicator />
                  </Checkbox.Control>
                  {t("module.option.extraLsp")}
                </Checkbox.Content>
              </Checkbox>
            </div>

            {/* Progress */}
            <div className="flex items-center gap-3">
              <ProgressBar value={hiddenProgress} color="accent" size="sm" className="flex-1" />
              <span className="text-[11.5px] text-foreground/45">
                {hiddenProgress > 0 ? `${hiddenProgress}%` : t("module.progress.waiting")}
              </span>
            </div>

            <p className="text-[12px] text-foreground/50">
              {t("module.note.kernelSu")}
            </p>

            {/* Download resource package: collapsed to a small-text row */}
            <div className="flex flex-wrap items-center gap-2">
              <Button variant="secondary" size="sm" onPress={downloadPackage} isDisabled={busy}>
                <Download size={14} />
                {t("module.button.getPkg")}
              </Button>
            </div>
            {pkgUrl && (
              <div className="flex items-center gap-2 rounded-xl bg-foreground/[0.03] px-3 py-2">
                <Download size={13} className="shrink-0 text-foreground/40" />
                <span
                  className="min-w-0 flex-1 truncate text-[11.5px] text-foreground/55"
                  title={pkgUrl}
                >
                  {pkgUrl}
                </span>
                <Button variant="outline" size="sm" onPress={openPkgUrl}>
                  {t("module.button.open")}
                </Button>
              </div>
            )}
            {pkgNote && <p className="text-[11.5px] text-foreground/45">{pkgNote}</p>}

            {/* Dangerous/optional items kept separate from the primary action */}
            <div className="mt-1 border-t border-foreground/10 pt-3">
              <Checkbox id="rescue-module" isSelected={rescueModule} onChange={setRescueModule}>
                <Checkbox.Content>
                  <Checkbox.Control>
                    <Checkbox.Indicator />
                  </Checkbox.Control>
                  {t("module.option.rescue")}
                </Checkbox.Content>
              </Checkbox>
            </div>
          </Card.Content>
        </Card>

        {/* Secondary card: quick install */}
        <Card>
          <Card.Header>
            <h2 className="card__title flex items-center gap-2 text-[15px]">
              <AppWindow size={16} className="text-accent" /> {t("module.card.detect")}
            </h2>
          </Card.Header>
          <Card.Content className="flex flex-col gap-3">
            <div className="grid grid-cols-3 gap-x-4 gap-y-1.5">
              {DETECT_APPS.map((a) => (
                <Checkbox
                  key={a}
                  id={`detect-${a}`}
                  isSelected={!!detectApps[a]}
                  onChange={(v) => setDetectApps((p) => ({ ...p, [a]: v }))}
                >
                  <Checkbox.Content>
                    <Checkbox.Control>
                      <Checkbox.Indicator />
                    </Checkbox.Control>
                    {detectLabel(a)}
                  </Checkbox.Content>
                </Checkbox>
              ))}
            </div>
            <div className="flex justify-end">
              <Button variant="primary" size="md" onPress={installDetectApps} isDisabled={busy}>
                <AppWindow size={15} />
                {t("module.button.install")}
              </Button>
            </div>
          </Card.Content>
        </Card>

        {/* Secondary card: module install */}
        <Card>
          <Card.Header>
            <h2 className="card__title flex items-center gap-2 text-[15px]">
              <PackageOpen size={16} className="text-accent" /> {t("module.card.install")}
            </h2>
          </Card.Header>
          <Card.Content className="flex flex-col gap-3">
            <div className="flex items-center gap-2">
              <Button variant="secondary" size="sm" onPress={pickModule}>
                <FolderOpen size={14} />
                {t("module.button.pickModule")}
              </Button>
              <Button
                variant="secondary"
                size="sm"
                onPress={() => setModules([])}
                isDisabled={modules.length === 0}
              >
                {t("module.button.clearList")}
              </Button>
              <span className="ml-auto text-[11.5px] text-foreground/40">
                {t("module.hint.pickModule")}
              </span>
            </div>

            {modules.length === 0 ? (
              <div className="flex min-h-32 flex-col items-center justify-center gap-2 rounded-xl border border-dashed border-foreground/15 text-center">
                <PackageOpen size={22} className="text-foreground/25" />
                <p className="text-[12.5px] text-foreground/45">
                  {t("module.empty.noModules")}
                </p>
              </div>
            ) : (
              <div className="flex flex-col gap-1.5">
                {modules.map((m, i) => (
                  <div
                    key={`${m.path}-${i}`}
                    className="flex items-center gap-2.5 rounded-xl border border-foreground/10 bg-surface px-3 py-2 transition-colors hover:bg-accent/5"
                  >
                    <Checkbox
                      id={`mod-${i}`}
                      isSelected={m.selected}
                      onChange={(v) =>
                        setModules((ms) => ms.map((x, j) => (j === i ? { ...x, selected: v } : x)))
                      }
                      aria-label={t("module.row.selectAria")}
                    >
                      <Checkbox.Content>
                        <Checkbox.Control>
                          <Checkbox.Indicator />
                        </Checkbox.Control>
                      </Checkbox.Content>
                    </Checkbox>
                    <PackageOpen size={14} className="shrink-0 text-foreground/40" />
                    <span className="min-w-0 flex-1 truncate text-[12.5px]" title={m.path}>
                      {m.name}
                    </span>
                    <Button
                      variant="ghost"
                      size="sm"
                      isIconOnly
                      aria-label={t("module.row.removeAria")}
                      onPress={() => setModules((ms) => ms.filter((_, j) => j !== i))}
                    >
                      <Trash2 size={13} />
                    </Button>
                  </div>
                ))}
              </div>
            )}

            <Button
              variant="primary"
              size="md"
              fullWidth
              onPress={startModuleInstall}
              isDisabled={busy || modules.length === 0}
            >
              <Upload size={15} />
              {t("module.button.installModules")}
            </Button>
          </Card.Content>
        </Card>

        {/* Log area: full-width bottom strip */}
        <div className="shrink-0 rounded-2xl border border-foreground/10 bg-surface">
          <div className="flex items-center justify-between border-b border-foreground/10 px-4 py-2.5">
            <span className="flex items-center gap-2 text-[13px] font-medium">
              <FileText size={15} className="text-accent" /> {t("module.log.title")}
            </span>
            <Tooltip delay={0}><Button
              variant="ghost"
              size="sm"
              isIconOnly
              aria-label={t("module.log.clearAria")}
              onPress={() => setLogs([])}
            >
              <Trash2 size={14} />
            </Button><Tooltip.Content><p>{t("module.log.clearTooltip")}</p></Tooltip.Content></Tooltip>
          </div>
          <div
            ref={logRef}
            className="mono-log min-h-24 max-h-48 overflow-y-auto bg-foreground/[0.03] px-4 py-3 text-[11.5px] leading-relaxed"
          >
            {logs.length === 0 ? (
              <PageEmpty title={t("module.log.emptyTitle")} hint={t("module.log.emptyHint")} />
            ) : (
              logs.map((l, i) => (
                <p
                  key={i}
                  className={
                    l.level === "success"
                      ? "text-success"
                      : l.level === "warn"
                        ? "text-warning"
                        : l.level === "error"
                          ? "text-danger"
                          : "text-foreground/70"
                  }
                >
                  {l.text}
                </p>
              ))
            )}
          </div>
        </div>
      </div>
      <ConfirmDialog spec={confirmState} onClose={() => setConfirmState(null)} />
    </div>
  );
}
