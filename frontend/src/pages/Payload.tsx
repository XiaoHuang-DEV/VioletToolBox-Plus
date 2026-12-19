import { useCallback, useEffect, useRef, useState } from "react";
import {
  Button,
  Card,
  Chip,
  Input,
  Label,
  ProgressBar,
  Table,
  TextField,
  Tooltip,
  Checkbox,
} from "@heroui/react";
import type { Selection } from "@heroui/react";


import {
  Layers,
  PackageOpen,
  FileArchive,
  FolderOpen,
  FileText,
  Search,
  ScanLine,
  FolderDown,
  Square,
  Trash2,
  Info,
} from "lucide-react";
import { PageEmpty } from "../components/PageEmpty";
import { CheckboxOption } from "../components/Choice";
import { api, onHostEvent } from "../lib/api";
import { useI18n, type I18nKey } from "../i18n";
import { clampPercent } from "../lib/percent";
import { formatBytes } from "../lib/homeTools";
import { userMessage } from "../lib/userMessage";
import {
  startDoneWatchdog,
  DoneBuffer,
  OPERATION,
  doneTimeoutMessage,
  type DoneWatchdog,
} from "../lib/awaitDone";
import { useLogLines, type LogLine } from "../lib/useLogLines";

interface PayloadDoneEvent {
  ok?: boolean;
  message?: string;
  error?: string;
  outDir?: string;
  operationId?: number;
  operation?: string;
  epoch?: string;
}

interface PayloadPartition {
  name: string;
  sizeReadable: string;
  selected: boolean;
}

interface PayloadMetadata {
  model?: string;
  productName?: string;
  androidVersion?: string;
  versionName?: string;
  securityPatch?: string;
}

type PageStatus = "待机" | "读取中" | "提取中" | "完成" | "已停止" | "失败" | "准备就绪" | "已请求停止"; // i18n-ignore: PageStatus state-machine literal values; rendered through STATUS_LABELS

// State-machine literals stay verbatim; only the display label maps to a dict key.
const STATUS_LABELS: Record<PageStatus, I18nKey> = {
  "待机": "payload.status.idle", // i18n-ignore: state-machine literal key
  "读取中": "payload.status.reading", // i18n-ignore: state-machine literal key
  "提取中": "payload.status.extracting", // i18n-ignore: state-machine literal key
  "完成": "payload.status.done", // i18n-ignore: state-machine literal key
  "已停止": "payload.status.stopped", // i18n-ignore: state-machine literal key
  "失败": "payload.status.failed", // i18n-ignore: state-machine literal key
  "准备就绪": "payload.status.ready", // i18n-ignore: state-machine literal key
  "已请求停止": "payload.status.stopRequested", // i18n-ignore: state-machine literal key
};

export default function Payload() {
  const { t } = useI18n();
  const [input, setInput] = useState("");
  const [outDir, setOutDir] = useState("");
  const [partitions, setPartitions] = useState<PayloadPartition[]>([]);
  // Generic ZIP mode: no payload.bin, the list holds archive entries exported
  // by their stored path instead of payload partitions.
  const [genericMode, setGenericMode] = useState(false);
  const [metadata, setMetadata] = useState<PayloadMetadata | null>(null);
  const [search, setSearch] = useState("");
  const [status, setStatus] = useState<PageStatus>("待机"); // i18n-ignore: state-machine initial literal
  const [parsing, setParsing] = useState(false);
  const [extracting, setExtracting] = useState(false);
  const [progress, setProgress] = useState(0);
  const [speed, setSpeed] = useState("");
  const { logs, pushLog, clearLogs } = useLogLines();
  const logRef = useRef<HTMLDivElement>(null);
  const activePayloadRef = useRef<number | null>(null);
  const payloadDoneBufferRef = useRef<DoneBuffer<PayloadDoneEvent>>(new DoneBuffer());
  const watchdogRef = useRef<DoneWatchdog | null>(null);

  const busy = parsing || extracting;

  const applyPayloadDone = useCallback(
    (d: PayloadDoneEvent) => {
      watchdogRef.current?.clear();
      watchdogRef.current = null;
      activePayloadRef.current = null;
      if (d.ok === false) {
        setExtracting(false);
        setStatus("失败"); // i18n-ignore: state-machine literal
        pushLog("error", t("payload.log.extractFailed", { error: userMessage(d.error) || userMessage(d.message) || t("payload.log.unknownError") }));
        return;
      }
      if (d.ok === true) {
        setExtracting(false);
        setProgress(100);
        setStatus("完成"); // i18n-ignore: state-machine literal
        if (d.outDir) setOutDir(d.outDir);
        pushLog("success", d.message || t("payload.log.allDone"));
      }
    },
    [pushLog, setExtracting, setOutDir, setProgress, setStatus, t]
  );

  useEffect(() => {
    logRef.current?.scrollTo({ top: logRef.current.scrollHeight });
  }, [logs]);

  // Clear the pending watchdog when the page unmounts. App.tsx also clears the
  // whole watchdog registry on route change as a backstop, but this per-page
  // cleanup releases the timer promptly if the component unmounts directly.
  useEffect(
    () => () => {
      watchdogRef.current?.clear();
      watchdogRef.current = null;
    },
    []
  );

  useEffect(() => {
    return onHostEvent((ev) => {
      if (ev.method === "log") {
        const e = ev.args as { level?: string; message?: string; channel?: string };
        if (e?.channel === "payload" || !e?.channel) {
          pushLog((e.level as LogLine["level"]) || "info", e.message || "");
        }
      }
      if (ev.method === "progress") {
        const p = ev.args as { percent?: number; speed?: string; elapsed?: string };
        if (typeof p?.percent === "number") {
          setProgress(clampPercent(p.percent));
          watchdogRef.current?.bump();
        }
        if (typeof p?.speed === "string") setSpeed(p.speed);
      }
      if (ev.method === "payload.done") {
        const d = ev.args as PayloadDoneEvent;
        if (typeof d?.operationId !== "number") return;
        if (activePayloadRef.current === d.operationId) {
          activePayloadRef.current = null;
          applyPayloadDone(d);
        } else {
          payloadDoneBufferRef.current.store(d);
        }
      }
    });
  }, [applyPayloadDone, pushLog]);

  const pickInput = async () => {
    const r = await api.filePick(
      t("payload.pick.inputTitle"),
      t("payload.filter.input")
    );
    if (r?.path) {
      setInput(r.path);
      pushLog("success", t("payload.log.picked"));
    }
  };

  const pickOutput = async () => {
    const r = await api.folderPick(t("payload.pick.outputTitle"));
    if (r?.path) {
      setOutDir(r.path);
      pushLog("success", t("payload.log.outputDir"));
    }
  };

  const readInfo = async () => {
    if (!input.trim()) {
      pushLog("warn", t("payload.log.needInput"));
      return;
    }
    setParsing(true);
    setProgress(0);
    setSpeed("");
    setStatus("读取中"); // i18n-ignore: state-machine literal
    setPartitions([]);
    setGenericMode(false);
    setMetadata(null);
    pushLog("info", t("payload.log.reading"));
    try {
      const r = await api.payloadParse(input.trim());
      if (!r.ok) {
        throw new Error(r.error || t("payload.log.readFailed"));
      }
      if (r.isGenericZip && r.entries) {
        setGenericMode(true);
        setPartitions(
          r.entries.map((e) => ({
            name: e.name,
            sizeReadable: formatBytes(e.uncompressedSize || e.compressedSize),
            selected: true,
          }))
        );
        pushLog("success", t("payload.log.genericZip", { count: r.entries.length }));
      } else {
        const list = r.partitions ?? [];
        setPartitions(list.map((p) => ({ ...p, selected: true })));
        pushLog("success", t("payload.log.readDone", { count: list.length }));
      }
      setMetadata(r.metadata ?? null);
      const m = r.metadata;
      if (m && (m.productName || m.androidVersion || m.versionName || m.securityPatch)) {
        if (m.model) pushLog("info", t("payload.log.metaModel", { value: m.model }));
        if (m.productName) pushLog("info", t("payload.log.metaProduct", { value: m.productName }));
        if (m.androidVersion) pushLog("info", t("payload.log.metaAndroid", { value: m.androidVersion }));
        if (m.versionName) pushLog("info", t("payload.log.metaVersion", { value: m.versionName }));
        if (m.securityPatch) pushLog("info", t("payload.log.metaPatch", { value: m.securityPatch }));
      } else {
        pushLog("info", t("payload.log.noMeta"));
      }
      setStatus("准备就绪"); // i18n-ignore: state-machine literal
    } catch (e) {
      pushLog("error", t("payload.log.readInfoFailed", { error: userMessage((e as Error).message) }));
      setStatus("失败"); // i18n-ignore: state-machine literal
    }
    setParsing(false);
  };

  const extract = async () => {
    if (partitions.length === 0) {
      pushLog("warn", t("payload.log.readFirst"));
      return;
    }
    const names = partitions.filter((p) => p.selected).map((p) => p.name);
    if (names.length === 0) {
      pushLog("warn", t("payload.log.pickPartitions"));
      return;
    }
    if (!outDir.trim()) {
      pushLog("info", t("payload.log.defaultOutDir"));
    }
    activePayloadRef.current = null;
    setExtracting(true);
    setProgress(0);
    setSpeed("");
    setStatus("提取中"); // i18n-ignore: state-machine literal
    try {
      const ack = await api.payloadExtract({
        input: input.trim(),
        outDir: outDir.trim() || undefined,
        // Generic ZIP entries are exported by their stored archive path; payload
        // partitions keep the partition-name whitelist.
        ...(genericMode ? { entries: names } : { names }),
      });
      if (!ack?.ok) throw new Error(ack?.error || t("payload.log.submitFailed"));
      if (typeof ack.operationId !== "number") {
        throw new Error(t("payload.log.noTaskId"));
      }
      activePayloadRef.current = ack.operationId;
      const buffered = payloadDoneBufferRef.current.take({
        operation: OPERATION.payload,
        operationId: ack.operationId,
      });
      // Drop leftovers from the superseded task before arming the watchdog.
      payloadDoneBufferRef.current.clear();
      if (buffered) {
        activePayloadRef.current = null;
        applyPayloadDone(buffered);
      } else {
        watchdogRef.current?.clear();
        watchdogRef.current = startDoneWatchdog("payload", () => {
          watchdogRef.current = null;
          activePayloadRef.current = null;
          setExtracting(false);
          setStatus("失败"); // i18n-ignore: state-machine literal
          pushLog("warn", `${doneTimeoutMessage()}${t("payload.watchdogSuffix")}`);
          void api.payloadCancel().catch(() => undefined);
        });
      }
      pushLog("info", t("payload.log.submitted"));
    } catch (e) {
      setExtracting(false);
      pushLog("error", t("payload.log.extractImageFailed", { error: userMessage((e as Error).message) }));
      setStatus("失败"); // i18n-ignore: state-machine literal
    }
  };

  const stop = async () => {
    try {
      const res = await api.payloadCancel();
      if (res?.ok === false) {
        pushLog("error", t("payload.log.stopFailed", { error: userMessage(res.error) || t("payload.log.unknownError") }));
        return;
      }
      setStatus("已请求停止"); // i18n-ignore: state-machine literal
      pushLog("warn", t("payload.log.stopRequested"));
    } catch (e) {
      pushLog("error", t("payload.log.stopFailed", { error: userMessage((e as Error).message) }));
    }
  };

  const filtered = partitions.filter((p) =>
    p.name.toLowerCase().includes(search.trim().toLowerCase())
  );

  const selectedCount = partitions.filter((p) => p.selected).length;
  const allSelected = partitions.length > 0 && selectedCount === partitions.length;

  const selectedKeys: Selection =
    partitions.length > 0 && selectedCount === partitions.length
      ? "all"
      : new Set(partitions.filter((p) => p.selected).map((p) => p.name));

  const toggleAll = () =>
    setPartitions((ps) => ps.map((p) => ({ ...p, selected: !allSelected })));

  const onSelectionChange = (keys: Selection) =>
    setPartitions((ps) =>
      ps.map((p) => ({
        ...p,
        selected: keys === "all" ? true : (keys as Set<string>).has(p.name),
      }))
    );

  const statusColor: "default" | "success" | "warning" | "danger" =
    status === "提取中" || status === "读取中" // i18n-ignore: state-machine literal comparison
      ? "warning"
      : status === "完成" // i18n-ignore: state-machine literal comparison
        ? "success"
        : status === "失败" // i18n-ignore: state-machine literal comparison
          ? "danger"
          : "default";

  const metaRows: [I18nKey, string][] = metadata
    ? [
        ["payload.meta.model", metadata.model || "-"],
        ["payload.meta.product", metadata.productName || "-"],
        ["payload.meta.android", metadata.androidVersion || "-"],
        ["payload.meta.version", metadata.versionName || "-"],
        ["payload.meta.patch", metadata.securityPatch || "-"],
      ]
    : [];

  return (
    <div className="mx-auto max-w-[1400px] px-6 py-6">
      {/* Header */}
      <div className="mb-4 flex flex-wrap items-start justify-between gap-3">
        <div>
          <h1 className="page-title">Payload</h1>
          <p className="page-subtitle">
            {t("payload.subtitle")}
          </p>
        </div>
        <Chip color={statusColor} variant="soft" size="md">
          {t(STATUS_LABELS[status])}
        </Chip>
      </div>

      <div className="flex min-h-0 flex-1 flex-col gap-3">
        <div className="grid grid-cols-1 gap-3 min-[1120px]:grid-cols-[minmax(0,1fr)_320px]">
          {/* Primary column: partition list (main action area) */}
          <Card className="flex min-w-0 flex-col">
            <Card.Header className="flex flex-wrap items-center justify-between gap-2">
              <div className="flex min-w-0 flex-wrap items-center gap-x-3 gap-y-1">
                <h2 className="card__title flex shrink-0 items-center gap-2 whitespace-nowrap text-[15px]">
                  <Layers size={16} className="text-accent" /> {genericMode ? t("payload.card.zipEntries") : t("payload.card.partitions")}
                </h2>
                <CheckboxOption isSelected={allSelected} onChange={toggleAll} aria-label={t("payload.card.selectAria")} className="shrink-0 gap-1.5 whitespace-nowrap text-[12px] text-foreground/60">
                  {t("payload.card.selectAll")}
                </CheckboxOption>
                <span className="whitespace-nowrap text-[12px] text-foreground/45">
                  {t("payload.card.selectedCount", { selected: selectedCount, total: partitions.length })}
                </span>
              </div>
              <div className="relative w-52 min-w-[140px] max-w-full shrink">
                <Search size={14} className="pointer-events-none absolute left-2.5 top-1/2 -translate-y-1/2 text-foreground/40 z-10" />
                <TextField
                  value={search}
                  onChange={setSearch}
                  className="h-8 w-full"
                  aria-label={t("payload.card.searchAria")}
                >
                  <Input
                    placeholder={t("payload.card.searchPlaceholder")}
                    className="h-8 pl-8"
                  />
                </TextField>
              </div>
            </Card.Header>
            <Card.Content className="min-h-0 flex-1 overflow-auto">
              {filtered.length === 0 ? (
                <PageEmpty
                  icon={<PackageOpen size={22} />}
                  title={partitions.length === 0 ? (genericMode ? t("payload.card.emptyNoEntries") : t("payload.card.emptyNoPartitions")) : t("payload.card.emptyNoMatch")}
                  hint={
                    partitions.length === 0
                      ? t("payload.card.emptyHintPick")
                      : t("payload.card.emptyHintRetry")
                  }
                />
              ) : (
                <Table>
                  <Table.ScrollContainer className="overflow-y-auto">
                    <Table.Content
                      aria-label={t("payload.card.listAria")}
                      className="text-[12.5px]"
                      selectedKeys={selectedKeys}
                      selectionMode="multiple"
                      onSelectionChange={onSelectionChange}
                    >
                      <Table.Header>
                        <Table.Column className="w-10 pe-0" aria-label={t("payload.card.selectAria")} />
                        <Table.Column isRowHeader>{t("payload.table.name")}</Table.Column>
                        <Table.Column>{t("payload.table.size")}</Table.Column>
                      </Table.Header>
                      <Table.Body>
                        {filtered.map((p) => (
                          <Table.Row key={p.name} id={p.name} className="text-[12.5px]">
                            <Table.Cell className="pe-0">
                              <Checkbox aria-label={t("payload.row.selectAria", { name: p.name })} slot="selection">
                                <Checkbox.Content>
                                  <Checkbox.Control>
                                    <Checkbox.Indicator />
                                  </Checkbox.Control>
                                </Checkbox.Content>
                              </Checkbox>
                            </Table.Cell>
                            <Table.Cell className="font-medium">{p.name}</Table.Cell>
                            <Table.Cell className="text-foreground/60">{p.sizeReadable}</Table.Cell>
                          </Table.Row>
                        ))}
                      </Table.Body>
                    </Table.Content>
                  </Table.ScrollContainer>
                </Table>
              )}
            </Card.Content>
            <Card.Footer className="flex items-center gap-4 border-t border-foreground/10">
              <Button variant="danger" size="md" onPress={stop} isDisabled={!busy}>
                <Square size={13} />
                {t("payload.button.stop")}
              </Button>
              <Button
                variant="primary"
                size="md"
                className="ml-auto"
                onPress={extract}
                isPending={extracting}
                isDisabled={busy || partitions.length === 0}
              >
                <FolderDown size={15} />
                {genericMode ? t("payload.button.exportSelected") : t("payload.button.extractSelected")}
              </Button>
            </Card.Footer>
          </Card>

          {/* Right column: package source and output (≤320px configuration narrow column) */}
          <Card>
            <Card.Header>
              <h2 className="card__title flex items-center gap-2 text-[15px]">
                <PackageOpen size={16} className="text-accent" /> {t("payload.card.sourceOutput")}
              </h2>
            </Card.Header>
            <Card.Content className="flex flex-1 flex-col gap-4">
              <div className="flex flex-col gap-1">
                <Label>{t("payload.field.sourceLabel")}</Label>
                <div className="flex items-center gap-2">
                  <TextField value={input} onChange={setInput} className="min-w-0 flex-1">
                    <Input placeholder={t("payload.placeholder.input")} aria-label={t("payload.field.sourceAria")} />
                  </TextField>
                  <Button variant="ghost" size="sm" onPress={pickInput} className="shrink-0">
                    <FileArchive size={14} />
                    {t("payload.button.browse")}
                  </Button>
                </div>
              </div>

              <div className="flex flex-col gap-1">
                <Label>{t("payload.field.outputLabel")}</Label>
                <div className="flex items-center gap-2">
                  <TextField value={outDir} onChange={setOutDir} isReadOnly className="min-w-0 flex-1">
                    <Input placeholder={t("payload.placeholder.output")} aria-label={t("payload.field.outputAria")} />
                  </TextField>
                  <Button variant="ghost" size="sm" onPress={pickOutput} className="shrink-0">
                    <FolderOpen size={14} />
                    {t("payload.button.choose")}
                  </Button>
                </div>
              </div>

              <Button
                variant="secondary"
                size="md"
                fullWidth
                onPress={readInfo}
                isPending={parsing}
                isDisabled={busy}
              >
                <ScanLine size={15} />
                {t("payload.button.readInfo")}
              </Button>

              {metaRows.length > 0 && (
                <div className="rounded-2xl border border-foreground/10 bg-surface p-3">
                  <div className="mb-1.5 flex items-center gap-1.5 text-[12.5px] font-semibold">
                    <Info size={13} className="text-accent" /> {t("payload.meta.title")}
                  </div>
                  {metaRows.map(([k, v]) => (
                    <div
                      key={k}
                      className="flex items-baseline justify-between border-b border-foreground/5 py-1 last:border-0"
                    >
                      <span className="text-[11.5px] text-foreground/50">{t(k)}</span>
                      <span className="max-w-[60%] truncate text-[11.5px] font-medium">{v}</span>
                    </div>
                  ))}
                </div>
              )}
              <div className="mt-auto rounded-xl border border-foreground/10 bg-foreground/[0.02] p-3 text-[11.5px] leading-relaxed text-foreground/45">
                {t("payload.hint.readOnly")}
              </div>
            </Card.Content>
          </Card>
        </div>

        {/* Full-width bottom log strip */}
        <Card className="shrink-0">
          <Card.Header className="flex items-center gap-4">
            <h2 className="card__title flex items-center gap-2 text-[15px]">
              <FileText size={16} className="text-accent" /> {t("payload.log.title")}
            </h2>
            <div className="flex min-w-0 flex-1 items-center gap-3">
              <ProgressBar
                value={progress}
                color={progress >= 100 ? "success" : "accent"}
                size="sm"
                className="min-w-24 flex-1"
              />
              <span className="shrink-0 text-[12px] font-medium text-foreground/55">
                {progress > 0 ? `${progress.toFixed(0)}%` : t("payload.progress.idle")}
              </span>
              {speed && <span className="shrink-0 text-[12px] text-foreground/45">{speed}</span>}
            </div>
            <Tooltip delay={0}><Button
              variant="ghost"
              size="sm"
              isIconOnly
              onPress={() => clearLogs()}
              aria-label={t("payload.log.clearAria")}
            >
              <Trash2 size={14} />
            </Button><Tooltip.Content><p>{t("payload.log.clearTooltip")}</p></Tooltip.Content></Tooltip>
          </Card.Header>
          <Card.Content className="p-0">
            <div
              ref={logRef}
              className="mono-log min-h-24 max-h-48 overflow-y-auto rounded-b-2xl border-t border-foreground/10 bg-foreground/[0.03] p-3 text-[11.5px] leading-relaxed"
            >
              {logs.length === 0 ? (
                <PageEmpty title={t("payload.log.emptyTitle")} hint={t("payload.log.emptyHint")} />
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
