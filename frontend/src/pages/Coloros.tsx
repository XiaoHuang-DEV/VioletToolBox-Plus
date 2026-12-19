import { useCallback, useEffect, useRef, useState } from "react";
import {
  Button,
  Card,
  Chip,
  Input,
  Label,
  ProgressBar,
  Spinner,
  Table,
  TextField,
  Tooltip,
} from "@heroui/react";

import {
  FolderOpen,
  FileText,
  Rocket,
  Search,
  Package,
  Link2,
  Trash2,
  StopCircle,
} from "lucide-react";
import { PageEmpty } from "../components/PageEmpty";
import { api, onHostEvent } from "../lib/api";
import { clampPercent } from "../lib/percent";
import { userMessage } from "../lib/userMessage";
import { startDoneWatchdog, startDoneWatchdogBudget, doneTimeoutMessage, type DoneWatchdog } from "../lib/awaitDone";
import ConfirmDialog, { ConfirmSpec } from "../components/ConfirmDialog";
import { useI18n, type I18nKey } from "../i18n";
import { useLogLines, type LogLine } from "../lib/useLogLines";

// Mirrors DowngradeTool.OnPackagesFound -> downgrade.packages event args.packages.
interface DowngradePackage {
  index: number;
  colorosVersion: string;
  androidVersionDisplay: string;
  otaVersion: string;
  sizeGb: number;
  downloadUrl: string;
}

const APK_DOWNLOAD_URL = "https://wwauy.lanzouv.com/i7s3z3l8dmve";

/**
 * Query-only budget: the pass lists downgradable versions over ADB and finishes
 * quickly, so it sits below the flash flow's default 5-minute budget while still
 * giving the missing-done backstop a chance to fire.
 */
const QUERY_WATCHDOG_BUDGET_MS = 3 * 60_000;

export default function Coloros() {
  const { t } = useI18n();
  const [downloadDir, setDownloadDir] = useState("");
  const [pushFile, setPushFile] = useState("");
  const [apkPath, setApkPath] = useState("");
  const [packages, setPackages] = useState<DowngradePackage[]>([]);
  const [selectedIndex, setSelectedIndex] = useState<number | null>(null);
  // Read-only pre-download metadata inspection for the selected cloud package.
  // Failure only logs a warning and never blocks the downgrade flow.
  const [metaBusy, setMetaBusy] = useState(false);
  const [metaInfo, setMetaInfo] = useState<{
    model?: string;
    productName?: string;
    androidVersion?: string;
    versionName?: string;
    securityPatch?: string;
  } | null>(null);
  const [metaError, setMetaError] = useState<string | null>(null);
  const [running, setRunning] = useState(false);
  const [confirmState, setConfirmState] = useState<ConfirmSpec | null>(null);
  const [progress, setProgress] = useState(0);
  const [progressState, setProgressState] = useState<{ key?: I18nKey; text?: string }>({ key: "coloros.status.ready" });
  const progressText = progressState.key ? t(progressState.key) : progressState.text ?? "";
  const { logs, pushLog, clearLogs } = useLogLines();
  const logRef = useRef<HTMLDivElement>(null);
  const watchdogRef = useRef<DoneWatchdog | null>(null);

  const onWatchdogTimeout = useCallback(() => {
    watchdogRef.current = null;
    setRunning(false);
    pushLog("warn", doneTimeoutMessage());
    void api.downgradeCancel().catch(() => undefined);
  }, [pushLog]);

  const armWatchdog = useCallback(() => {
    watchdogRef.current?.clear();
    watchdogRef.current = startDoneWatchdog("default", onWatchdogTimeout);
  }, [onWatchdogTimeout]);

  const bumpWatchdog = useCallback(() => {
    if (!watchdogRef.current) return;
    watchdogRef.current.clear();
    watchdogRef.current = startDoneWatchdog("default", onWatchdogTimeout);
  }, [onWatchdogTimeout]);

  // Clear the pending watchdog when the page unmounts.
  useEffect(() => () => {
    watchdogRef.current?.clear();
    watchdogRef.current = null;
  }, []);

  useEffect(() => {
    logRef.current?.scrollTo({ top: logRef.current.scrollHeight });
  }, [logs]);

  // Stable scalar key for the metadata effect: the downloadUrl string changes
  // only when the selected package actually changes, unlike the packages array
  // identity, which is replaced on every downgrade.packages event and would
  // otherwise refire the request repeatedly.
  const selectedDownloadUrl =
    packages.find((p) => p.index === selectedIndex)?.downloadUrl ?? "";

  // Read-only pre-download metadata inspection for the selected cloud package.
  // Failure only renders a warning note and never blocks query or flash.
  useEffect(() => {
    if (!selectedDownloadUrl) return;
    let cancelled = false;
    // eslint-disable-next-line react-hooks/set-state-in-effect
    setMetaBusy(true);
    setMetaError(null);
    setMetaInfo(null);
    api
      .downgradePackageMetadata(selectedDownloadUrl)
      .then((r) => {
        if (cancelled) return;
        if (r.ok && r.metadata) {
          setMetaInfo(r.metadata);
        } else {
          setMetaInfo(null);
          setMetaError(userMessage(r.error) || t("coloros.error.metaMissing"));
        }
      })
      .catch((e) => {
        if (cancelled) return;
        setMetaInfo(null);
        setMetaError(userMessage((e as Error).message));
      })
      .finally(() => {
        if (!cancelled) setMetaBusy(false);
      });
    return () => {
      cancelled = true;
    };
  }, [selectedDownloadUrl, t]);

  // Subscribe to host events: downgrade flow logs / progress / downgradable version list.
  useEffect(() => {
    return onHostEvent((ev) => {
      if (ev.method === "log") {
        const e = ev.args as { level?: string; message?: string; channel?: string } | null | undefined;
        if (e?.channel === "downgrade" || !e?.channel) {
          pushLog((e?.level as LogLine["level"]) || "info", e?.message || "");
        }
      }
      if (ev.method === "downgrade.progress") {
        const p = ev.args as { pct?: number; speed?: number; text?: string } | null | undefined;
        if (typeof p?.pct === "number") setProgress(clampPercent(p.pct));
        if (p?.text) setProgressState({ text: p.text });
        bumpWatchdog();
      }
      if (ev.method === "downgrade.packages") {
        const list = (ev.args as { packages?: DowngradePackage[] })?.packages || [];
        setPackages(list);
        setSelectedIndex((prev) =>
          prev != null && list.some((pkg) => pkg.index === prev)
            ? prev
            : list.length > 0
              ? list[0].index
              : null
        );
        pushLog("success", t("coloros.log.found", { count: list.length }));
      }
      if (ev.method === "downgrade.done") {
        const d = ev.args as { ok?: boolean; error?: string } | null | undefined;
        watchdogRef.current?.clear();
        watchdogRef.current = null;
        setRunning(false);
        if (d?.ok) {
          setProgress(100);
          setProgressState({ key: "coloros.status.done" });
          pushLog("success", t("coloros.log.done"));
        } else {
          setProgressState({ key: "coloros.status.failed" });
          pushLog("error", t("coloros.log.failed", { error: userMessage(d?.error) || t("coloros.error.unknown") }));
        }
      }
    });
  }, [pushLog, bumpWatchdog, t]);

  // ---------- Config selection ----------
  const pickDir = async () => {
    const r = await api.folderPick(t("coloros.pick.downloadDir"));
    if (r?.path) setDownloadDir(r.path);
  };

  const pickPushFile = async () => {
    const r = await api.filePick(t("coloros.pick.pushFile"), t("coloros.filter.zip"));
    if (r?.path) setPushFile(r.path);
  };

  const pickApk = async () => {
    const r = await api.filePick(t("coloros.pick.apk"), t("coloros.filter.apk"));
    if (r?.path) setApkPath(r.path);
  };

  const openApkLink = async () => {
    try {
      await api.shellOpenExternal(APK_DOWNLOAD_URL);
    } catch (e) {
      pushLog("error", t("coloros.error.openLinkFailed", { error: userMessage((e as Error).message) }));
    }
  };

  // ---------- Page-level primary action (DowngradeTool.RunAsync) ----------
  const run = async (queryOnly: boolean) => {
    if (running) return;
    // The actual downgrade flash is destructive: confirmation dialog (backend gates confirm=DOWNGRADE unless queryOnly).
    if (!queryOnly) {
      setConfirmState({
        title: t("coloros.dialog.title"),
        description: t("coloros.dialog.desc"),
        confirmText: "DOWNGRADE",
        confirmLabel: t("coloros.confirmLabel.downgrade"),
        action: () => doRun(false),
      });
      return;
    }
    await doRun(true);
  };

  const doRun = async (queryOnly: boolean) => {
    if (running) return;
    setRunning(true);
    setProgress(0);
    setProgressState({ key: queryOnly ? "coloros.status.startQuery" : "coloros.status.startDowngrade" });
    pushLog("info", queryOnly ? t("coloros.log.startQuery") : t("coloros.log.startDowngrade"));
    try {
      await api.downgradeRun({
        port: 8500,
        pkgIndex: selectedIndex ?? 0,
        downloadDir,
        queryOnly,
        pushOnlyFile: pushFile,
        apkPath: apkPath || undefined, // empty lets the backend use its bundled OTA_113.apk
        installApkBeforeQuery: !!apkPath,
        confirm: queryOnly ? "" : "DOWNGRADE",
      });
      // Completion is owned by the backend downgrade.done event. The flash flow
      // downloads and pushes a full package and keeps the default 5-minute
      // budget; the query-only pass lists versions over ADB, so it arms the
      // shorter budget instead of skipping the backstop entirely.
      if (queryOnly) {
        watchdogRef.current?.clear();
        watchdogRef.current = startDoneWatchdogBudget(
          QUERY_WATCHDOG_BUDGET_MS,
          onWatchdogTimeout
        );
      } else {
        armWatchdog();
      }
      pushLog("info", queryOnly ? t("coloros.log.queryAccepted") : t("coloros.log.downgradeAccepted"));
    } catch (e) {
      pushLog("error", t("coloros.error.flowFailed", { error: userMessage((e as Error).message) }));
      setProgressState({ key: "coloros.status.failed" });
      setRunning(false);
    }
  };

  const copyLink = async (pkg: DowngradePackage) => {
    if (!pkg.downloadUrl) {
      pushLog("warn", t("coloros.warn.noLink"));
      return;
    }
    try {
      await navigator.clipboard.writeText(pkg.downloadUrl);
      pushLog("success", t("coloros.log.linkCopied", { version: pkg.colorosVersion }));
    } catch {
      pushLog("error", t("coloros.error.copyFailed"));
    }
  };

  const selected = packages.find((p) => p.index === selectedIndex) || null;

  const onSelectionChange = (keys: "all" | Set<unknown>) => {
    if (keys === "all") {
      if (packages.length > 0) setSelectedIndex(packages[0].index);
      return;
    }
    const k = [...keys][0];
    if (k == null) {
      setSelectedIndex(null);
      return;
    }
    const next = Number(k);
    setSelectedIndex(Number.isFinite(next) ? next : null);
  };

  // Compact config row: input flex-1, browse button right-aligned on the same row.
  const compactField = (
    label: string,
    value: string,
    onChange: (v: string) => void,
    browse: () => void
  ) => (
    <div className="flex items-end gap-2">
      <TextField value={value} onChange={onChange} isReadOnly className="min-w-0 flex-1">
        <Label>{label}</Label>
        <Input placeholder={t("coloros.placeholder.path")} />
      </TextField>
      <Button variant="ghost" size="sm" onPress={browse} className="shrink-0">
        {t("coloros.button.browse")}
      </Button>
    </div>
  );

  return (
    <div className="mx-auto flex max-w-[1400px] flex-col gap-3 px-6 py-6">
      {/* Header: title | status chip + page-level primary action */}
      <div className="flex flex-wrap items-start justify-between gap-3">
        <div>
          <h1 className="page-title">{t("coloros.title")}</h1>
          <p className="page-subtitle">{t("coloros.subtitle")}</p>
        </div>
        <div className="flex items-center gap-3">
          <Chip color={running ? "warning" : "success"} variant="soft" size="md">
            {running ? t("coloros.chip.running") : t("coloros.chip.ready")}
          </Chip>
          {running && (
            <Button
              variant="secondary"
              size="md"
              onPress={() => {
                api.downgradeCancel()
                  .then(() => {
                    pushLog("warn", t("coloros.log.stopRequested"));
                    setProgressState({ key: "coloros.status.stopping" });
                  })
                  .catch((e: Error) => pushLog("error", t("coloros.error.stopFailed", { error: userMessage(e.message) })));
              }}
            >
              <StopCircle size={15} />
              {t("coloros.button.stop")}
            </Button>
          )}
          <Button variant="secondary" size="md" onPress={() => run(true)} isPending={running}>
            {({ isPending }) => (
              <>
                {isPending ? <Spinner color="current" size="sm" /> : <Search size={15} />}
                {isPending ? t("coloros.button.querying") : t("coloros.button.query")}
              </>
            )}
          </Button>
          <Tooltip delay={0} isDisabled={packages.length > 0 || running}>
            <Button
              variant="primary"
              size="md"
              onPress={() => run(false)}
              isPending={running}
              isDisabled={packages.length === 0 && !running}
            >
              {({ isPending }) => (
                <>
                  {isPending ? <Spinner color="current" size="sm" /> : <Rocket size={15} />}
                  {isPending ? t("coloros.button.downgrading") : t("coloros.button.startDowngrade")}
                </>
              )}
            </Button>
            <Tooltip.Content><p>{t("coloros.tooltip.queryFirst")}</p></Tooltip.Content>
          </Tooltip>
        </div>
      </div>

      <div className="grid grid-cols-1 gap-3 min-[1120px]:grid-cols-[minmax(0,1fr)_320px]">
        {/* Main column: downgradable versions */}
        <Card className="flex min-w-0 flex-col">
          <Card.Header className="flex items-center justify-between gap-2">
            <h2 className="card__title flex items-center gap-2 text-[15px]">
              <Package size={16} className="text-accent" /> {t("coloros.card.versions")}
            </h2>
            {selected && (
              <Chip color="accent" variant="soft" size="sm">
                {t("coloros.chip.selected", { version: selected.colorosVersion })}
              </Chip>
            )}
          </Card.Header>
          <Card.Content className="min-h-0 flex-1 overflow-auto">
            {packages.length === 0 ? (
              <PageEmpty
                icon={<Package size={22} />}
                title={t("coloros.empty.title")}
                hint={t("coloros.empty.hint")}
              />
            ) : (
              <Table aria-label={t("coloros.table.aria")}>
                <Table.ScrollContainer>
                  <Table.Content
                    selectionMode="single"
                    className="min-w-[640px] text-[12.5px]"
                    selectedKeys={selectedIndex != null ? [String(selectedIndex)] : []}
                    onSelectionChange={onSelectionChange}
                  >
                    <Table.Header>
                      <Table.Column isRowHeader>#</Table.Column>
                      <Table.Column>{t("coloros.table.coloros")}</Table.Column>
                      <Table.Column>{t("coloros.table.android")}</Table.Column>
                      <Table.Column>{t("coloros.table.ota")}</Table.Column>
                      <Table.Column>{t("coloros.table.size")}</Table.Column>
                      <Table.Column>{t("coloros.table.action")}</Table.Column>
                    </Table.Header>
                    <Table.Body items={packages}>
                      {(p) => (
                        <Table.Row id={String(p.index)}>
                          <Table.Cell className="text-foreground/50">{p.index}</Table.Cell>
                          <Table.Cell className="font-medium">{p.colorosVersion}</Table.Cell>
                          <Table.Cell className="text-foreground/60">{p.androidVersionDisplay || "-"}</Table.Cell>
                          <Table.Cell className="text-foreground/60">{p.otaVersion || "-"}</Table.Cell>
                          <Table.Cell className="text-foreground/60">{p.sizeGb ? `${p.sizeGb.toFixed(1)} GB` : "-"}</Table.Cell>
                          <Table.Cell>
                            <Button variant="ghost" size="sm" onPress={() => copyLink(p)}>
                              <Link2 size={13} />
                              {t("coloros.button.copyLink")}
                            </Button>
                          </Table.Cell>
                        </Table.Row>
                      )}
                    </Table.Body>
                  </Table.Content>
                </Table.ScrollContainer>
              </Table>
            )}

            {selected ? (
              <div className="mt-3 rounded-2xl border border-foreground/10 bg-surface p-3">
                <div className="mb-1.5 flex items-center gap-1.5 text-[12.5px] font-semibold">
                  <Package size={13} className="text-accent" /> {t("coloros.card.meta")}
                  {metaBusy ? <Spinner size="sm" color="current" /> : null}
                </div>
                {metaError ? (
                  <p className="text-[12px] leading-relaxed text-warning">
                    {t("coloros.meta.error", { error: metaError })}
                  </p>
                ) : metaInfo ? (
                  <dl className="grid grid-cols-2 gap-x-6 gap-y-1 text-[12px]">
                    {[
                      [t("coloros.meta.model"), metaInfo.model || "-"],
                      [t("coloros.meta.product"), metaInfo.productName || "-"],
                      [t("coloros.meta.android"), metaInfo.androidVersion || "-"],
                      [t("coloros.meta.version"), metaInfo.versionName || "-"],
                      [t("coloros.meta.patch"), metaInfo.securityPatch || "-"],
                    ].map(([k, v]) => (
                      <div
                        key={k}
                        className="flex items-baseline justify-between gap-4 border-b border-foreground/5 py-1 last:border-0"
                      >
                        <dt className="text-foreground/50">{k}</dt>
                        <dd className="font-medium">{v}</dd>
                      </div>
                    ))}
                  </dl>
                ) : (
                  <p className="text-[12px] text-foreground/45">
                    {metaBusy ? t("coloros.meta.loading") : t("coloros.meta.empty")}
                  </p>
                )}
              </div>
            ) : null}
          </Card.Content>
        </Card>

        {/* Right side column: downgrade config (compact form) */}
        <Card>
          <Card.Header>
            <h2 className="card__title flex items-center gap-2 text-[15px]">
              <FolderOpen size={16} className="text-accent" /> {t("coloros.card.config")}
            </h2>
          </Card.Header>
          <Card.Content className="flex flex-col gap-3">
            {compactField(t("coloros.field.downloadDir"), downloadDir, setDownloadDir, pickDir)}
            {compactField(t("coloros.field.pushFile"), pushFile, setPushFile, pickPushFile)}
            <div className="flex items-end gap-2">
              <TextField value={apkPath} onChange={setApkPath} isReadOnly className="min-w-0 flex-1">
                <Label>{t("coloros.field.apk")}</Label>
                <Input placeholder={t("coloros.placeholder.apk")} />
              </TextField>
              <Button variant="ghost" size="sm" onPress={pickApk} className="shrink-0">
                <FileText size={14} />
                {t("coloros.button.browse")}
              </Button>
            </div>
            <Button variant="ghost" size="sm" onPress={openApkLink}>
              <Link2 size={14} />
              {t("coloros.button.downloadApk")}
            </Button>
            <p className="border-t border-foreground/10 pt-2 text-[12px] text-foreground/50">
              {t("coloros.config.flow")}
            </p>
          </Card.Content>
        </Card>
      </div>

      {/* Bottom full-width log bar */}
      <div className="shrink-0 overflow-hidden rounded-2xl border border-foreground/10 bg-foreground/[0.03]">
        <div className="flex items-center gap-3 px-3 pt-2">
          <span className="flex shrink-0 items-center gap-2 text-[13px] font-semibold">
            <FileText size={14} className="text-accent" /> {t("coloros.card.log")}
          </span>
          <div className="flex min-w-0 flex-1 items-center gap-2">
            <ProgressBar value={progress} color={progress >= 100 ? "success" : "accent"} size="sm" className="flex-1" />
            <span className="max-w-[220px] shrink-0 truncate text-[11.5px] font-medium text-foreground/55">
              {progressText}
            </span>
          </div>
          <Tooltip delay={0}><Button
            variant="ghost"
            size="sm"
            isIconOnly
            onPress={() => clearLogs()}
            aria-label={t("coloros.log.clearAria")}
          >
            <Trash2 size={14} />
          </Button><Tooltip.Content><p>{t("coloros.log.clearTooltip")}</p></Tooltip.Content></Tooltip>
        </div>
        <div
          ref={logRef}
          className="mono-log min-h-24 max-h-44 overflow-y-auto p-3 text-[11.5px] leading-relaxed"
        >
          {logs.length === 0 ? (
            <PageEmpty title={t("coloros.log.emptyTitle")} hint={t("coloros.log.emptyHint")} />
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

      <ConfirmDialog spec={confirmState} onClose={() => setConfirmState(null)} />
    </div>
  );
}
