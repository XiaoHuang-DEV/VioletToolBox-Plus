import { useCallback, useEffect, useRef, useState } from "react";
import {
  Alert,
  Button,
  Card,
  Chip,
  Label,
  ListBox,
  ProgressBar,
  Select,
  Spinner,
  Tooltip,
} from "@heroui/react";

import {
  Wrench,
  CloudDownload,
  RefreshCw,
  FileText,
  Trash2,
  AlertTriangle,
  MonitorSmartphone,
  Check,
  X,
  Activity,
} from "lucide-react";
import { PageEmpty } from "../components/PageEmpty";
import { api, onHostEvent } from "../lib/api";
import type { ToolStatus } from "../lib/api";
import { clampPercent } from "../lib/percent";
import { userMessage } from "../lib/userMessage";
import { startDoneWatchdog, doneTimeoutMessage, type DoneWatchdog } from "../lib/awaitDone";
import { useI18n, type I18nKey, type InterpolateParams } from "../i18n";
import { useLogLines, type LogLine } from "../lib/useLogLines";
import { ToolInstallNotice } from "../components/ToolInstallNotice";

interface BrandOption {
  labelKey: I18nKey;
  apiName: string;
}

// Supported brand list
const BRANDS: BrandOption[] = [
  { labelKey: "repair.brand.onePlus", apiName: "OnePlus" },
  { labelKey: "repair.brand.realme", apiName: "Realme" },
];

export default function Repair() {
  const { t } = useI18n();
  const [brand, setBrand] = useState(BRANDS[0].apiName);
  const [series, setSeries] = useState("");
  const [device, setDevice] = useState("");
  const [seriesList, setSeriesList] = useState<string[]>([]);
  const [deviceList, setDeviceList] = useState<string[]>([]);
  const [catalogBusy, setCatalogBusy] = useState(false);
  const [running, setRunning] = useState(false);
  const [progress, setProgress] = useState(0);
  const [statusState, setStatusState] = useState<{ key: I18nKey; vars?: InterpolateParams }>({ key: "repair.status.waitingModel" });
  const statusText = t(statusState.key, statusState.vars);
  const [fastbootReady, setFastbootReady] = useState<boolean | null>(null);
  const [fastbootStatus, setFastbootStatus] = useState<ToolStatus | null>(null);
  const [confirmReq, setConfirmReq] = useState<{ requestId: number; message: string } | null>(null);
  const { logs, pushLog, clearLogs } = useLogLines();
  const logRef = useRef<HTMLDivElement>(null);
  const watchdogRef = useRef<DoneWatchdog | null>(null);
  const catalogSeqRef = useRef(0);

  const busy = catalogBusy || running;

  const onWatchdogTimeout = useCallback(() => {
    watchdogRef.current = null;
    setRunning(false);
    pushLog("warn", doneTimeoutMessage());
    api.repairStop().catch((e) => pushLog("error", t("repair.watchdogStopFailed", { error: userMessage((e as Error).message) })));
  }, [pushLog, t]);

  // Clear the pending watchdog when the page unmounts.
  useEffect(() => () => {
    watchdogRef.current?.clear();
    watchdogRef.current = null;
  }, []);

  useEffect(() => {
    logRef.current?.scrollTo({ top: logRef.current.scrollHeight });
  }, [logs]);

  useEffect(() => {
    return onHostEvent((ev) => {
      if (ev.method === "log") {
        const e = ev.args as { level?: string; message?: string; channel?: string } | null | undefined;
        if (e?.channel === "repair" || !e?.channel) {
          pushLog((e?.level as LogLine["level"]) || "info", e?.message || "");
        }
      }
      if (ev.method === "progress") {
        const p = ev.args as { percent?: number } | null | undefined;
        if (typeof p?.percent === "number") {
          setProgress(clampPercent(p.percent));
          watchdogRef.current?.bump();
        }
      }
      if (ev.method === "repair.confirm") {
        const c = ev.args as { requestId?: number; message?: string } | null | undefined;
        if (typeof c?.requestId === "number") {
          setConfirmReq({
            requestId: c.requestId,
            message: c.message || t("repair.confirm.mismatchMessage"),
          });
          pushLog("warn", c.message || t("repair.confirm.mismatchLog"));
        }
      }
      if (ev.method === "repair.done") {
        const d = ev.args as { ok?: boolean; error?: string; outputPath?: string } | null | undefined;
        watchdogRef.current?.clear();
        watchdogRef.current = null;
        setRunning(false);
        if (d?.ok) {
          setProgress(100);
          setStatusState({ key: "repair.status.resetDone" });
          pushLog("success", t("repair.log.resetDone"));
        } else {
          setStatusState({ key: "repair.status.failed" });
          pushLog("error", userMessage(d?.error) || t("repair.log.canceledOrFailed"));
        }
      }
    });
  }, [pushLog, t]);

  // Check the fastboot tool path (the offline patch flow depends on the Bootloader Fastboot precheck)
  const loadFastbootStatus = useCallback(async () => {
    try {
      const status = await api.toolStatuses();
      const fastboot = status.tools.find((x) => x.name === "fastboot") ?? null;
      const ok = !!fastboot?.available && !!fastboot.resolvedPath;
      setFastbootStatus(fastboot);
      setFastbootReady(ok);
      pushLog(
        ok ? "success" : "warn",
        ok ? t("repair.log.fastbootTool") : fastboot?.missingReason || fastboot?.hint || t("repair.log.fastbootMissing"),
      );
    } catch {
      setFastbootStatus(null);
      setFastbootReady(false);
      pushLog("warn", t("repair.log.fastbootUnavailable"));
    }
  }, [pushLog, t]);

  useEffect(() => {
    // loadFastbootStatus is shared with the install notice; setState updates fastboot
    // state after the awaited bridge call resolves.
    // eslint-disable-next-line react-hooks/set-state-in-effect
    void loadFastbootStatus();
  }, [loadFastbootStatus]);

  const loadDevices = useCallback(
    async (b: string, s: string) => {
      const seq = ++catalogSeqRef.current;
      if (!s) {
        if (seq === catalogSeqRef.current) {
          setDeviceList([]);
          setDevice("");
        }
        return;
      }
      setCatalogBusy(true);
      setStatusState({ key: "repair.status.loadingModel" });
      pushLog("info", t("repair.log.loadingModel", { brand: b, series: s }));
      try {
        const result = await api.repairCatalogDevices(b, s);
        if (seq !== catalogSeqRef.current) return;
        const list = Array.isArray(result) ? result : [];
        setDeviceList(list);
        setDevice(list[0] ?? "");
        setStatusState(
          list.length > 0
            ? { key: "repair.status.loadedCount", vars: { count: list.length } }
            : { key: "repair.status.noModels" }
        );
      } catch (e) {
        if (seq !== catalogSeqRef.current) return;
        pushLog("error", t("repair.log.loadModelsFailed", { error: userMessage((e as Error).message) }));
        setStatusState({ key: "repair.status.loadModelsFailed" });
      } finally {
        if (seq === catalogSeqRef.current) setCatalogBusy(false);
      }
    },
    [pushLog, t]
  );

  const loadSeriesAndDevices = useCallback(
    async (b: string) => {
      const seq = ++catalogSeqRef.current;
      setCatalogBusy(true);
      setSeriesList([]);
      setDeviceList([]);
      setSeries("");
      setDevice("");
      setStatusState({ key: "repair.status.loadingSeries" });
      pushLog("info", t("repair.log.loadingSeries"));
      try {
        const result = await api.repairCatalogSeries(b);
        if (seq !== catalogSeqRef.current) return;
        const list = Array.isArray(result) ? result : [];
        setSeriesList(list);
        const s = list[0] ?? "";
        setSeries(s);
        setStatusState(s ? { key: "repair.status.loadingSeriesModels", vars: { series: s } } : { key: "repair.status.noSeries" });
        if (s) await loadDevices(b, s);
      } catch (e) {
        if (seq !== catalogSeqRef.current) return;
        pushLog("error", t("repair.log.loadSeriesFailed", { error: userMessage((e as Error).message) }));
        setStatusState({ key: "repair.status.loadSeriesFailed" });
      } finally {
        if (seq === catalogSeqRef.current) setCatalogBusy(false);
      }
    },
    [loadDevices, pushLog, t]
  );

  useEffect(() => {
    // loadSeriesAndDevices is shared with the manual reload button; setState
    // updates series/device state after the awaited bridge call resolves.
    // eslint-disable-next-line react-hooks/set-state-in-effect
    loadSeriesAndDevices(brand);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [brand]);

  const onSeriesChange = (v: string) => {
    setSeries(v);
    if (!busy) loadDevices(brand, v);
  };

  const startRepair = async () => {
    if (!brand || !series || !device) {
      setStatusState({ key: "repair.status.pickAll" });
      pushLog("warn", t("repair.log.pickAll"));
      return;
    }
    const brandOption = BRANDS.find((b) => b.apiName === brand);
    const brandLabel = brandOption ? t(brandOption.labelKey) : brand;
    setRunning(true);
    setProgress(0);
    setStatusState({ key: "repair.status.querying" });
    pushLog("info", t("repair.log.querying", { brand: brandLabel, series, device }));
    try {
      const r = await api.repairRun({ brand, series, device });
      if (!r.ok) throw new Error(r.error || t("repair.error.acceptFailed"));
      watchdogRef.current?.clear();
      watchdogRef.current = startDoneWatchdog("repair", onWatchdogTimeout);
      // The backend runs the long task asynchronously; repair.done owns the final state.
      setStatusState({ key: "repair.status.started" });
      pushLog("info", t("repair.log.accepted"));
    } catch (e) {
      pushLog("error", userMessage((e as Error).message) || t("repair.error.acceptFailed"));
      setStatusState({ key: "repair.status.repairFailed" });
      setRunning(false);
    }
  };

  const resolveConfirm = async (allow: boolean) => {
    if (!confirmReq) return;
    const req = confirmReq;
    try {
      const r = (await api.repairConfirmResolve(req.requestId, allow)) as { ok?: boolean; error?: string };
      if (r?.ok === false) throw new Error(r.error || t("repair.error.confirmExpired"));
      setConfirmReq(null);
      pushLog(allow ? "warn" : "info", allow ? t("repair.log.userConfirmed") : t("repair.log.userCanceled"));
    } catch (e) {
      // Keep the dialog open so the user can retry instead of leaving the backend waiting.
      pushLog("error", t("repair.log.confirmFailed", { error: userMessage((e as Error).message) }));
    }
  };

  const canRepair = !busy && !!brand && !!series && !!device;

  return (
    <div className="mx-auto max-w-[1400px] px-6 py-6">
      {/* Header */}
      <div className="mb-4 flex flex-wrap items-start justify-between gap-3">
        <div>
          <h1 className="page-title">{t("repair.title")}</h1>
          <p className="page-subtitle">{t("repair.subtitle")}</p>
        </div>
        <div className="flex items-center gap-3">
          <Chip
            color={fastbootReady == null ? "default" : fastbootReady ? "success" : "warning"}
            variant="soft"
            size="md"
          >
            <MonitorSmartphone size={13} className="mr-1" />
            {fastbootReady == null
              ? t("repair.chip.detecting")
              : fastbootReady
                ? t("repair.chip.ready")
                : t("repair.chip.notReady")}
          </Chip>
          <Button
            variant="secondary"
            size="sm"
            onPress={() => loadSeriesAndDevices(brand)}
            isDisabled={busy}
            isPending={catalogBusy}
          >
            <RefreshCw size={14} />
            {t("repair.button.refresh")}
          </Button>
        </div>
      </div>

      <ToolInstallNotice
        tool="fastboot"
        status={fastbootStatus}
        onInstalled={loadFastbootStatus}
        onLog={pushLog}
        className="mb-4"
      />

      <div className="flex min-h-0 flex-1 flex-col gap-3">
        <div className="grid grid-cols-1 gap-3 min-[1120px]:grid-cols-[minmax(0,1fr)_320px]">
          {/* Primary column: device model selection and repair actions */}
          <Card>
            <Card.Header className="flex flex-wrap items-center justify-between gap-2">
              <h2 className="card__title flex items-center gap-2 text-[15px]">
                <Wrench size={16} className="text-accent" /> {t("repair.card.catalog")}
              </h2>
              <p className="text-[12px] text-foreground/50">
                {t("repair.card.catalogHint")}
              </p>
            </Card.Header>
            <Card.Content className="flex flex-col gap-5">
              {/* Three-level model selection: three selects on the same row */}
              <div className="grid grid-cols-3 gap-3">
                <div className="flex min-w-0 flex-col gap-1.5">
                  <Label>{t("repair.label.brand")}</Label>
                  <Select
                    value={brand}
                    onChange={(k) => setBrand(String(k ?? ""))}
                    isDisabled={busy}
                    fullWidth
                    className="text-[12.5px]"
                  >
                    <Select.Trigger>
                      <Select.Value />
                    </Select.Trigger>
                    <Select.Popover>
                      <ListBox>
                        {BRANDS.map((b) => (
                          <ListBox.Item key={b.apiName} id={b.apiName}>
                            {t(b.labelKey)}
                          </ListBox.Item>
                        ))}
                      </ListBox>
                    </Select.Popover>
                  </Select>
                </div>
                <div className="flex min-w-0 flex-col gap-1.5">
                  <Label>{t("repair.label.series")}</Label>
                  <Select
                    value={series}
                    onChange={(k) => onSeriesChange(String(k ?? ""))}
                    placeholder={catalogBusy ? t("repair.placeholder.loading") : seriesList.length === 0 ? t("repair.placeholder.noSeries") : t("repair.placeholder.selectSeries")}
                    isDisabled={busy || seriesList.length === 0}
                    fullWidth
                    className="text-[12.5px]"
                  >
                    <Select.Trigger>
                      <Select.Value />
                    </Select.Trigger>
                    <Select.Popover>
                      <ListBox>
                        {seriesList.map((s) => (
                          <ListBox.Item key={s} id={s}>
                            {s}
                          </ListBox.Item>
                        ))}
                      </ListBox>
                    </Select.Popover>
                  </Select>
                </div>
                <div className="flex min-w-0 flex-col gap-1.5">
                  <Label>{t("repair.label.model")}</Label>
                  <Select
                    value={device}
                    onChange={(k) => setDevice(String(k ?? ""))}
                    placeholder={catalogBusy ? t("repair.placeholder.loading") : deviceList.length === 0 ? t("repair.placeholder.noModel") : t("repair.placeholder.selectModel")}
                    isDisabled={busy || deviceList.length === 0}
                    fullWidth
                    className="text-[12.5px]"
                  >
                    <Select.Trigger>
                      <Select.Value />
                    </Select.Trigger>
                    <Select.Popover>
                      <ListBox>
                        {deviceList.map((d) => (
                          <ListBox.Item key={d} id={d}>
                            {d}
                          </ListBox.Item>
                        ))}
                      </ListBox>
                    </Select.Popover>
                  </Select>
                </div>
              </div>

              {/* Super size mismatch danger confirmation (shown on demand) */}
              {confirmReq && (
                <Alert status="warning">
                  <Alert.Indicator>
                    <AlertTriangle size={15} />
                  </Alert.Indicator>
                  <Alert.Content>
                    <Alert.Title>{t("repair.alert.title")}</Alert.Title>
                    <Alert.Description>{confirmReq.message}</Alert.Description>
                    <div className="mt-2.5 flex gap-2">
                      <Button variant="primary" size="sm" onPress={() => resolveConfirm(true)}>
                        <Check size={13} />
                        {t("repair.alert.confirm")}
                      </Button>
                      <Button variant="secondary" size="sm" onPress={() => resolveConfirm(false)}>
                        <X size={13} />
                        {t("common.cancel")}
                      </Button>
                    </div>
                  </Alert.Content>
                </Alert>
              )}

              {/* Primary action: fullWidth at the card bottom */}
              <Button
                variant="primary"
                size="md"
                fullWidth
                onPress={startRepair}
                isPending={running}
                isDisabled={!canRepair}
              >
                {({ isPending }) => (
                  <>
                    {isPending ? <Spinner color="current" size="sm" /> : <CloudDownload size={15} />}
                    {isPending ? t("repair.button.repairing") : t("repair.button.startRepair")}
                  </>
                )}
              </Button>
            </Card.Content>
          </Card>

          {/* Right column: status (≤320px narrow column) */}
          <Card>
            <Card.Header>
              <h2 className="card__title flex items-center gap-2 text-[15px]">
                <Activity size={16} className="text-accent" /> {t("repair.card.status")}
              </h2>
            </Card.Header>
            <Card.Content className="flex flex-col gap-3">
              <Chip
                color={running ? "warning" : progress >= 100 ? "success" : "default"}
                variant="soft"
                size="md"
              >
                {running ? t("repair.status.busy") : progress >= 100 ? t("repair.status.done") : t("repair.status.idle")}
              </Chip>
              <p className="text-[12.5px] text-foreground/60">{statusText}</p>
              <div className="border-t border-foreground/10 pt-3 text-[11.5px] leading-relaxed text-foreground/45">
                {t("repair.output.note")}
                {t("repair.output.path")}
              </div>
            </Card.Content>
          </Card>
        </div>

        {/* Full-width bottom log strip */}
        <Card className="shrink-0">
          <Card.Header className="flex items-center gap-4">
            <h2 className="card__title flex items-center gap-2 text-[15px]">
              <FileText size={16} className="text-accent" /> {t("repair.card.log")}
            </h2>
            <div className="flex min-w-0 flex-1 items-center gap-3">
              <ProgressBar
                value={progress}
                color={progress >= 100 ? "success" : "accent"}
                size="sm"
                className="min-w-24 flex-1"
              />
              <span className="shrink-0 text-[12px] font-medium text-foreground/55">
                {running ? t("repair.progress.busy", { percent: progress.toFixed(0) }) : progress >= 100 ? t("repair.status.done") : t("repair.status.idle")}
              </span>
            </div>
            <Tooltip delay={0}><Button
              variant="ghost"
              size="sm"
              isIconOnly
              onPress={() => clearLogs()}
              aria-label={t("repair.log.clearAria")}
            >
              <Trash2 size={14} />
            </Button><Tooltip.Content><p>{t("repair.log.clearTooltip")}</p></Tooltip.Content></Tooltip>
          </Card.Header>
          <Card.Content className="p-0">
            <div
              ref={logRef}
              className="mono-log min-h-24 max-h-48 overflow-y-auto rounded-b-2xl border-t border-foreground/10 bg-foreground/[0.03] p-3 text-[11.5px] leading-relaxed"
            >
              {logs.length === 0 ? (
                <PageEmpty title={t("repair.log.emptyTitle")} hint={t("repair.log.emptyHint")} />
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
          </Card.Content>
        </Card>
      </div>
    </div>
  );
}
