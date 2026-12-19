import { useCallback, useEffect, useMemo, useRef, useState } from "react";
import {
  Button,
  Card,
  Checkbox,
  Chip,
  ProgressBar,
  SearchField,
  Spinner,
  Table,
} from "@heroui/react";
import type { Selection } from "@heroui/react";
import {
  Database,
  Download,
  Eraser,
  FilePlay,
  FileText,
  FolderOpen,
  HardDrive,
  RefreshCw,
  ShieldCheck,
  Square,
  Upload,
  Usb,
} from "lucide-react";
import { PageEmpty } from "../components/PageEmpty";
import { SwitchOption } from "../components/Choice";
import { SelectionCheckbox } from "../components/SelectionCheckbox";
import ConfirmDialog, { type ConfirmSpec } from "../components/ConfirmDialog";
import { api, onHostEvent } from "../lib/api";
import type { VfDoneEvent, VfMode, VfPartition, VfScriptStep } from "../lib/api";
import { userMessage } from "../lib/userMessage";
import { useI18n } from "../i18n";
import {
  DoneBuffer,
  doneTimeoutMessage,
  OPERATION,
  startDoneWatchdog,
  type DoneWatchdog,
} from "../lib/awaitDone";
import { clampPercent } from "../lib/percent";
import { useLogLines, type LogLine } from "../lib/useLogLines";

interface VfWaiter {
  id: number;
  epoch?: string;
  resolve: (event: VfDoneEvent) => void;
  reject: (error: Error) => void;
}

const rowKey = (part: VfPartition) => `${part.lun}:${part.name}`;
const fileName = (path: string) => path.split(/[\\/]/).pop() || path;

export default function VisualFlash() {
  const { t } = useI18n();
  const [deviceMode, setDeviceMode] = useState<VfMode>("none");
  const [serial, setSerial] = useState("");
  const [product, setProduct] = useState("");
  const [slot, setSlot] = useState("");
  const [unlocked, setUnlocked] = useState("");
  const [detecting, setDetecting] = useState(false);
  const [busy, setBusy] = useState(false);
  const [partitions, setPartitions] = useState<VfPartition[]>([]);
  const [selectedKeys, setSelectedKeys] = useState<Selection>(new Set());
  const [search, setSearch] = useState("");
  const { logs, pushLog } = useLogLines();
  const [progress, setProgress] = useState(0);
  const [outputDir, setOutputDir] = useState("");
  const [xmlFiles, setXmlFiles] = useState<string[]>([]);
  const [extension, setExtension] = useState<"img" | "bin">("img");
  const [exportXml, setExportXml] = useState(true);
  const [autoReboot, setAutoReboot] = useState(false);
  const [includeFingerprint, setIncludeFingerprint] = useState(true);
  // Xiaomi flash-all script replay (EDL-52/53/55)
  const [scriptPath, setScriptPath] = useState("");
  const [scriptSteps, setScriptSteps] = useState<VfScriptStep[]>([]);
  const [slotA, setSlotA] = useState(false);
  const [scriptSelected, setScriptSelected] = useState<Set<number>>(new Set());
  const [scriptLoading, setScriptLoading] = useState(false);
  const [optWipeData, setOptWipeData] = useState(false);
  const [optLockBl, setOptLockBl] = useState(false);
  const [optSwitchSlotA, setOptSwitchSlotA] = useState(false);
  const [optAutoReboot, setOptAutoReboot] = useState(false);
  const [optSkipCrc, setOptSkipCrc] = useState(false);
  const [confirmState, setConfirmState] = useState<ConfirmSpec | null>(null);

  const logRef = useRef<HTMLDivElement>(null);
  const waiterRef = useRef<VfWaiter | null>(null);
  const doneBufferRef = useRef(new DoneBuffer<VfDoneEvent>());
  const activeOperationRef = useRef<number | null>(null);
  const watchdogRef = useRef<DoneWatchdog | null>(null);

  const stopWatchdog = useCallback(() => {
    watchdogRef.current?.clear();
    watchdogRef.current = null;
  }, []);

  useEffect(() => {
    logRef.current?.scrollTo({ top: logRef.current.scrollHeight });
  }, [logs]);

  const tRef = useRef(t);
  useEffect(() => {
    tRef.current = t;
  }, [t]);

  useEffect(() => () => {
    stopWatchdog();
    waiterRef.current?.reject(new Error(tRef.current("visualFlash.error.unmounted")));
    waiterRef.current = null;
  }, [stopWatchdog]);

  const handleDone = useCallback((event: VfDoneEvent) => {
    stopWatchdog();
    activeOperationRef.current = null;
    setBusy(false);
    if (!event.ok) {
      if (event.error === "已取消") { // i18n-ignore: backend protocol identifier
        pushLog("warn", t("visualFlash.log.canceled"));
      } else {
        console.error(event.error);
        pushLog("error", t("visualFlash.log.failed"));
      }
      return;
    }
    if (event.subOperation === "read") {
      pushLog("success", event.files?.length
        ? t("visualFlash.log.readDoneFiles", { count: event.files.length })
        : t("visualFlash.log.readDone"));
    } else if (event.subOperation === "backup-gpt") {
      pushLog("success", t("visualFlash.log.gptBackupDone"));
    } else if (event.subOperation === "write") {
      pushLog("success", t("visualFlash.log.writeDone"));
    } else if (event.subOperation === "erase") {
      pushLog("success", t("visualFlash.log.eraseDone"));
    } else if (event.subOperation === "script-replay") {
      pushLog("success", t("visualFlash.log.scriptReplayDone"));
    } else if (event.subOperation === "backup-batch") {
      pushLog("success", event.files?.length
        ? t("visualFlash.log.batchBackupDoneParts", { count: event.files.length })
        : t("visualFlash.log.batchBackupDone"));
    } else {
      pushLog("success", t("visualFlash.log.operationDone"));
    }
    if (event.outputDir) {
      setOutputDir(event.outputDir);
      pushLog("info", t("visualFlash.log.outputDir"));
    }
    if (event.xmlFiles?.length) {
      setXmlFiles(event.xmlFiles);
      pushLog("info", t("visualFlash.log.xmlGenerated", { files: event.xmlFiles.map(fileName).join(t("common.listSeparator")) }));
    }
    setProgress(100);
  }, [pushLog, stopWatchdog, t]);

  const runVfTask = useCallback(async (
    action: () => Promise<{ ok: boolean; operationId?: number }>,
    successLabel: string
  ) => {
    if (busy) return;
    setBusy(true);
    setProgress(0);
    setOutputDir("");
    setXmlFiles([]);
    let operationId: number | undefined;
    let watchdog: DoneWatchdog | undefined;
    try {
      pushLog("info", t("visualFlash.log.submitting", { label: successLabel }));
      const ack = await action();
      operationId = ack?.operationId;
      if (!ack?.ok || typeof operationId !== "number") {
        throw new Error(t("visualFlash.error.noOpId"));
      }

      const identity = { operation: OPERATION.vf, operationId };
      activeOperationRef.current = operationId;
      const buffered = doneBufferRef.current.take(identity);
      // Drop leftovers from the superseded task before waiting on this one.
      doneBufferRef.current.clear();
      if (buffered) {
        handleDone(buffered);
        return;
      }

      const done = new Promise<VfDoneEvent>((resolveDone, rejectDone) => {
        waiterRef.current = { id: operationId as number, resolve: resolveDone, reject: rejectDone };
      });
      watchdog = startDoneWatchdog("vf", () => {
        pushLog("warn", doneTimeoutMessage());
        void api.vfStop().catch(() => undefined);
        const waiter = waiterRef.current;
        waiterRef.current = null;
        waiter?.reject(new Error(doneTimeoutMessage()));
        setBusy(false);
        activeOperationRef.current = null;
      });
      watchdogRef.current = watchdog;
      const event = await done;
      handleDone(event);
    } catch (error) {
      stopWatchdog();
      setBusy(false);
      activeOperationRef.current = null;
      console.error(error);
      const detail = userMessage((error as Error).message) || t("visualFlash.log.unknownError");
      pushLog("error", `${t("visualFlash.log.taskFailed", { label: successLabel })} (${detail})`);
    } finally {
      watchdog?.clear();
      if (watchdogRef.current === watchdog) watchdogRef.current = null;
      if (operationId !== undefined) {
        doneBufferRef.current.remove({ operation: OPERATION.vf, operationId });
        if (waiterRef.current?.id === operationId) waiterRef.current = null;
      }
      setBusy(false);
    }
  }, [busy, handleDone, pushLog, stopWatchdog, t]);

  useEffect(() => {
    return onHostEvent((event) => {
      if (event.method === "log") {
        const payload = event.args as { level?: string; message?: string; channel?: string } | null | undefined;
        if (payload?.channel === "vf") {
          pushLog((payload.level as LogLine["level"]) || "info", payload.message || "");
        }
      } else if (event.method === "progress") {
        const payload = event.args as { percent?: number; operationId?: number } | null | undefined;
        if (typeof payload?.operationId !== "number" ||
            activeOperationRef.current === null ||
            payload.operationId !== activeOperationRef.current) {
          return;
        }
        if (typeof payload?.percent === "number") {
          setProgress(clampPercent(payload.percent));
          watchdogRef.current?.bump();
        }
      } else if (event.method === "vf.done") {
        const result = event.args as VfDoneEvent;
        if (typeof result.operationId !== "number") return;
        const current = waiterRef.current;
        const epochMatches = !current?.epoch || !result.epoch || current.epoch === result.epoch;
        if (current?.id === result.operationId && epochMatches) {
          waiterRef.current = null;
          current.resolve(result);
        } else {
          doneBufferRef.current.store(result);
        }
      }
    });
  }, [pushLog]);

  const resetTable = useCallback(() => {
    setPartitions([]);
    setSelectedKeys(new Set());
    setProgress(0);
    setOutputDir("");
    setXmlFiles([]);
  }, []);

  const refreshDevice = useCallback(async () => {
    setDetecting(true);
    try {
      const result = await api.vfDetect();
      const nextMode = result.mode;
      if (nextMode !== deviceMode || (result.serial || "") !== serial) resetTable();
      setDeviceMode(nextMode);
      setSerial(result.serial || "");
      setProduct(result.product || result.model || "");
      setSlot(result.slot || "");
      setUnlocked(result.unlocked || "");
      if (nextMode === "none") pushLog("warn", result.message || t("visualFlash.warn.noDevice"));
      else pushLog("success", t("visualFlash.log.deviceConnected", {
        mode: nextMode === "adb" ? "ADB" : "Fastboot",
        serial: result.serial,
        product: result.product ? ` / ${result.product}` : "",
      }));
    } catch (error) {
      pushLog("error", t("visualFlash.error.detectFailed", { error: userMessage((error as Error).message) }));
    } finally {
      setDetecting(false);
    }
  }, [deviceMode, pushLog, resetTable, serial, t]);

  useEffect(() => {
    // eslint-disable-next-line react-hooks/set-state-in-effect
    void refreshDevice();
    // Detection only runs on mount; the refresh button handles later reconnects.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  const filtered = useMemo(() => {
    const query = search.trim().toLowerCase();
    if (!query) return partitions;
    return partitions.filter((part) =>
      part.name.toLowerCase().includes(query) ||
      String(part.lun).includes(query) ||
      part.size.toLowerCase().includes(query)
    );
  }, [partitions, search]);

  const selectedRows = useCallback(() => {
    const keys = selectedKeys === "all"
      ? new Set(partitions.map(rowKey))
      : new Set([...selectedKeys].map(String));
    return partitions.filter((part) => keys.has(rowKey(part)));
  }, [partitions, selectedKeys]);

  const readTable = useCallback(async () => {
    if (busy) return;
    if (deviceMode === "none") {
      pushLog("warn", t("visualFlash.warn.connectAdbOrFastboot"));
      return;
    }
    setBusy(true);
    setProgress(0);
    try {
      pushLog("info", deviceMode === "adb"
        ? t("visualFlash.log.readingAdbGpt")
        : t("visualFlash.log.readingFastbootTable"));
      const result = await api.vfReadTable(deviceMode);
      if (!result.ok) {
        throw new Error(userMessage(result.error || result.message) || t("visualFlash.log.unknownError"));
      }
      setPartitions(result.partitions || []);
      setSelectedKeys(new Set());
      setSerial(result.serial || serial);
      setProduct(result.product || product);
      pushLog("success", t("visualFlash.log.partitionsRead", { count: result.partitions?.length ?? 0 }));
    } catch (error) {
      pushLog("error", t("visualFlash.error.readTableFailed", { error: userMessage((error as Error).message) }));
    } finally {
      setBusy(false);
    }
  }, [busy, deviceMode, product, pushLog, serial, t]);

  const bindFile = useCallback(async (part: VfPartition) => {
    const picked = await api.filePick(
      t("visualFlash.pick.partitionImage", { name: part.name }),
      t("visualFlash.filter.image")
    );
    if (!picked?.path) return;
    setPartitions((current) => current.map((item) =>
      item.name === part.name && item.lun === part.lun ? { ...item, file: picked.path } : item
    ));
    setSelectedKeys((current) => {
      const keys = current === "all" ? new Set(partitions.map(rowKey)) : new Set([...current].map(String));
      keys.add(rowKey(part));
      return keys;
    });
    pushLog("info", t("visualFlash.log.imageBound", { name: part.name }));
  }, [partitions, pushLog, t]);

  const readSelected = useCallback(async () => {
    if (deviceMode !== "adb") {
      pushLog("warn", t("visualFlash.warn.readNeedAdbRoot"));
      return;
    }
    const selected = selectedRows();
    if (selected.length === 0) {
      pushLog("warn", t("visualFlash.warn.pickReadPartitions"));
      return;
    }
    const folder = await api.folderPick(t("visualFlash.pick.readOutputDir"));
    if (!folder?.path) return;
    await runVfTask(
      () => api.vfReadPartitions({
        destDir: folder.path,
        extension,
        exportXml,
        serial,
        partitions: selected,
      }),
      t("visualFlash.task.readCount", { count: selected.length })
    );
  }, [deviceMode, exportXml, extension, pushLog, runVfTask, selectedRows, serial, t]);

  const backupGpt = useCallback(async () => {
    if (deviceMode !== "adb") {
      pushLog("warn", t("visualFlash.warn.gptNeedAdbRoot"));
      return;
    }
    const folder = await api.folderPick(t("visualFlash.pick.gptDir"));
    if (!folder?.path) return;
    await runVfTask(
      () => api.vfBackupGpt({ destDir: folder.path, exportXml, serial }),
      t("visualFlash.task.backupGpt")
    );
  }, [deviceMode, exportXml, pushLog, runVfTask, serial, t]);

  // ── Xiaomi flash-all script parse / controlled replay (EDL-52/53/55) ──

  const parseScript = useCallback(async (path?: string, reapplySlotA?: boolean) => {
    if (busy) return;
    let target = path || scriptPath;
    if (!target) {
      const picked = await api.filePick(
        t("visualFlash.pick.script"),
        t("visualFlash.filter.script")
      );
      if (!picked?.path) return;
      target = picked.path;
    }
    setScriptLoading(true);
    try {
      const result = await api.vfParseScript(target, reapplySlotA ?? slotA);
      if (!result.ok) {
        throw new Error(userMessage(result.error || result.message) || t("visualFlash.log.unknownError"));
      }
      setScriptPath(target);
      setScriptSteps(result.steps || []);
      const pre = new Set<number>();
      for (const step of result.steps || []) {
        if (!step.blocked && !step.crcList) pre.add(step.index);
      }
      setScriptSelected(pre);
      pushLog("success", t("visualFlash.log.stepsParsed", { count: result.steps?.length ?? 0 }));
    } catch (error) {
      pushLog("error", t("visualFlash.error.scriptParseFailed", { error: userMessage((error as Error).message) }));
    } finally {
      setScriptLoading(false);
    }
  }, [busy, pushLog, scriptPath, slotA, t]);

  const toggleScriptStep = useCallback((index: number) => {
    setScriptSelected((current) => {
      const next = new Set(current);
      if (next.has(index)) next.delete(index);
      else next.add(index);
      return next;
    });
  }, []);

  const changeSlotA = useCallback((value: boolean) => {
    setSlotA(value);
    if (scriptPath) void parseScript(scriptPath, value);
  }, [parseScript, scriptPath]);

  const replayScript = useCallback(() => {
    if (deviceMode !== "fastboot") {
      pushLog("warn", t("visualFlash.warn.replayNeedFastboot"));
      return;
    }
    const chosen = scriptSteps.filter((step) => scriptSelected.has(step.index));
    if (chosen.length === 0) {
      pushLog("warn", t("visualFlash.warn.pickScriptSteps"));
      return;
    }
    const blocked = chosen.filter((step) => step.blocked);
    if (blocked.length > 0) {
      pushLog("error", t("visualFlash.error.blockedSteps", {
        list: blocked.map((step) => `#${step.index + 1} ${step.reason}`).join(t("common.stepSeparator")), 
      }));
      return;
    }
    const crcConflicts = optSkipCrc ? chosen.filter((step) => step.crcList) : [];
    if (crcConflicts.length > 0) {
      pushLog("error", t("visualFlash.error.crcConflict", {
        list: crcConflicts.map((step) => `#${step.index + 1}`).join(t("common.listSeparator")),
      }));
      return;
    }
    const tokens = new Set<string>();
    for (const step of chosen) {
      if (step.action === "flash") tokens.add("FLASH-BOOT");
      else if (step.action === "erase") tokens.add("ERASE");
      else if (step.action === "set_active") tokens.add("SWITCH-SLOT");
    }
    if (optWipeData) tokens.add("WIPE-DATA");
    if (optLockBl) tokens.add("BL-LOCK");
    if (optSwitchSlotA) tokens.add("SWITCH-SLOT");
    const confirm = [...tokens].join("+");
    const blockedCount = scriptSteps.filter((step) => step.blocked).length;
    const stepLines = chosen.slice(0, 8)
      .map((step) => `  · #${step.index + 1} ${step.action} ${step.partition}${step.image ? ` <- ${fileName(step.image)}` : ""}`)
      .join("\n");
    const stepsText = stepLines + (chosen.length > 8 ? t("visualFlash.dialog.replayOverflow", { count: chosen.length }) : "");
    setConfirmState({
      title: t("visualFlash.dialog.replayTitle", { count: chosen.length }),
      description:
        t("visualFlash.dialog.replaySteps", { steps: stepsText }) + "\n\n" +
        (blockedCount > 0 ? t("visualFlash.dialog.replayBlockedNote", { count: blockedCount }) : "") +
        t("visualFlash.dialog.replayWarning") +
        t("visualFlash.dialog.replayConfirm", { confirm }),
      confirmText: confirm,
      action: () => void runVfTask(
        () => api.vfReplayScript({
          file: scriptPath,
          slotA,
          selected: chosen.map((step) => step.index),
          options: {
            wipeData: optWipeData,
            lockBl: optLockBl,
            switchSlotA: optSwitchSlotA,
            autoReboot: optAutoReboot,
            skipCrc: optSkipCrc,
          },
          confirm,
          serial,
        }),
        t("visualFlash.task.replayCount", { count: chosen.length })
      ),
    });
  }, [deviceMode, optAutoReboot, optLockBl, optSwitchSlotA, optSkipCrc, optWipeData, pushLog, runVfTask, scriptPath, scriptSelected, scriptSteps, serial, slotA, t]);

  // ── ADB batch backup (EDL-54): explicit selection or full GPT table, read-only ──

  const backupBatch = useCallback(async () => {
    if (deviceMode !== "adb") {
      pushLog("warn", t("visualFlash.warn.batchNeedAdbRoot"));
      return;
    }
    const folder = await api.folderPick(t("visualFlash.pick.batchDir"));
    if (!folder?.path) return;
    const explicit = selectedRows();
    await runVfTask(
      () => api.vfBackupBatch({
        destDir: folder.path,
        extension,
        exportXml,
        includeFingerprint,
        serial,
        partitions: explicit.length > 0 ? explicit : undefined,
      }),
      explicit.length > 0
        ? t("visualFlash.task.batchBackupCount", { count: explicit.length })
        : t("visualFlash.task.batchBackupAll")
    );
  }, [deviceMode, extension, exportXml, includeFingerprint, pushLog, runVfTask, selectedRows, serial, t]);

  const writeSelected = useCallback(() => {
    if (deviceMode === "none") {
      pushLog("warn", t("visualFlash.warn.connectDevice"));
      return;
    }
    const rows = selectedRows();
    const targets = rows.filter((part) => part.file);
    if (targets.length === 0) {
      pushLog("warn", t("visualFlash.warn.pickPartitionBindImage"));
      return;
    }
    if (targets.length !== rows.length) {
      pushLog("warn", t("visualFlash.warn.ignoredNoImage", { count: rows.length - targets.length }));
    }
    const blocked = targets.filter((part) => !part.writable);
    if (blocked.length > 0) {
      pushLog("error", t("visualFlash.error.keyUnknownWriteBlocked", {
        list: blocked.map((part) => part.name).join(t("common.listSeparator")), 
      }));
      return;
    }
    const names = targets.slice(0, 6).map((part) => part.name).join(t("common.listSeparator"));
    setConfirmState({
      title: t("visualFlash.dialog.writeTitle", { count: targets.length }),
      description: t("visualFlash.dialog.writeDesc", {
        names,
        more: targets.length > 6 ? t("visualFlash.dialog.etcSuffix") : "",
      }),
      confirmText: "FLASH-BOOT",
      confirmLabel: t("visualFlash.confirmLabel.write"),
      action: () => void runVfTask(
        () => api.vfWriteSelected({
          mode: deviceMode === "adb" ? "adb" : "fastboot",
          partitions: targets,
          reboot: autoReboot,
          confirm: "FLASH-BOOT",
          serial,
        }),
        t("visualFlash.task.writeCount", { count: targets.length })
      ),
    });
  }, [autoReboot, deviceMode, pushLog, runVfTask, selectedRows, serial, t]);

  const eraseSelected = useCallback(() => {
    if (deviceMode === "none") {
      pushLog("warn", t("visualFlash.warn.connectDevice"));
      return;
    }
    const targets = selectedRows();
    if (targets.length === 0) {
      pushLog("warn", t("visualFlash.warn.pickErasePartitions"));
      return;
    }
    const blocked = targets.filter((part) => !part.erasable);
    if (blocked.length > 0) {
      pushLog("error", t("visualFlash.error.keyBootUnknownEraseBlocked", {
        list: blocked.map((part) => part.name).join(t("common.listSeparator")), 
      }));
      return;
    }
    const names = targets.slice(0, 6).map((part) => part.name).join(t("common.listSeparator"));
    setConfirmState({
      title: t("visualFlash.dialog.eraseTitle", { count: targets.length }),
      description: t("visualFlash.dialog.eraseDesc", {
        names,
        more: targets.length > 6 ? t("visualFlash.dialog.etcSuffix") : "",
      }),
      confirmText: "ERASE",
      confirmLabel: t("visualFlash.confirmLabel.erase"),
      action: () => void runVfTask(
        () => api.vfEraseSelected({
          mode: deviceMode === "adb" ? "adb" : "fastboot",
          partitions: targets,
          confirm: "ERASE",
          serial,
        }),
        t("visualFlash.task.eraseCount", { count: targets.length })
      ),
    });
  }, [deviceMode, pushLog, runVfTask, selectedRows, serial, t]);

  const stopTask = useCallback(async () => {
    try {
      await api.vfStop();
      pushLog("warn", t("visualFlash.log.stopSignalSent"));
    } catch (error) {
      pushLog("error", t("visualFlash.error.stopFailed", { error: userMessage((error as Error).message) }));
    }
  }, [pushLog, t]);

  const modeLabel = deviceMode === "adb" ? "ADB" : deviceMode === "fastboot" ? "Fastboot" : t("visualFlash.mode.disconnected");
  const modeColor = deviceMode === "none" ? "default" : "success";
  const allReadOnly = partitions.length > 0 && partitions.every((part) => !part.writable);

  return (
    <div className="mx-auto max-w-[1400px] px-6 py-6">
      <div className="mb-4 flex flex-wrap items-start justify-between gap-3">
        <div>
          <h1 className="page-title">{t("visualFlash.title")}</h1>
          <p className="page-subtitle">{t("visualFlash.subtitle")}</p>
        </div>
        <div className="flex flex-wrap items-center justify-end gap-2">
          <Chip color={modeColor} variant="soft" size="md">
            <Usb size={13} className="me-1" />
            {modeLabel}
          </Chip>
          <Button variant="primary" size="md" onPress={() => void refreshDevice()} isDisabled={detecting || busy}>
            <RefreshCw size={15} className={detecting ? "animate-spin" : ""} />
            {t("visualFlash.button.detect")}
          </Button>
        </div>
      </div>

      <div className="mb-4 grid grid-cols-2 gap-3 lg:grid-cols-4">
        <Card>
          <Card.Content className="p-0">
            <div className="text-[11px] uppercase tracking-[0.14em] text-foreground/45">{t("visualFlash.card.connectionMode")}</div>
            <div className="mt-1 text-[14px] font-semibold">{modeLabel}</div>
            <div className="mt-0.5 truncate text-[11.5px] text-foreground/50">{serial || t("visualFlash.status.noDevice")}</div>
          </Card.Content>
        </Card>
        <Card>
          <Card.Content className="p-0">
            <div className="text-[11px] uppercase tracking-[0.14em] text-foreground/45">{t("visualFlash.card.product")}</div>
            <div className="mt-1 truncate text-[14px] font-semibold">{product || "-"}</div>
            <div className="mt-0.5 text-[11.5px] text-foreground/50">{slot ? t("visualFlash.card.slot", { slot }) : t("visualFlash.card.slotUnknown")}</div>
          </Card.Content>
        </Card>
        <Card>
          <Card.Content className="p-0">
            <div className="text-[11px] uppercase tracking-[0.14em] text-foreground/45">Bootloader</div>
            <div className="mt-1 text-[14px] font-semibold">{unlocked || "-"}</div>
            <div className="mt-0.5 text-[11.5px] text-foreground/50">{t("visualFlash.card.bootloaderHint")}</div>
          </Card.Content>
        </Card>
        <Card>
          <Card.Content className="p-0">
            <div className="text-[11px] uppercase tracking-[0.14em] text-foreground/45">{t("visualFlash.card.partitionTable")}</div>
            <div className="mt-1 text-[14px] font-semibold">{partitions.length ? t("visualFlash.card.partitionCount", { count: partitions.length }) : t("visualFlash.card.notRead")}</div>
            <div className="mt-0.5 text-[11.5px] text-foreground/50">
              {deviceMode === "adb" ? t("visualFlash.card.adbGpt") : deviceMode === "fastboot" ? t("visualFlash.card.fastbootGpt") : t("visualFlash.card.connectToRead")}
            </div>
          </Card.Content>
        </Card>
      </div>

      <div className="mt-3 flex flex-col gap-3">
        <Card className="flex min-w-0 flex-col">
          <Card.Header className="flex flex-wrap items-center justify-between gap-2">
            <h2 className="card__title flex items-center gap-2 text-[15px]">
              <Database size={16} className="text-accent" /> {t("visualFlash.card.partitionTable")}
            </h2>
            <div className="flex items-center gap-2">
              <div className="w-44">
                <SearchField value={search} onChange={setSearch} className="w-full">
                  <SearchField.Group>
                    <SearchField.Input placeholder={t("visualFlash.table.searchPlaceholder")} />
                    <SearchField.ClearButton />
                  </SearchField.Group>
                </SearchField>
              </div>
              <Button variant="secondary" size="sm" onPress={() => void readTable()} isDisabled={busy || deviceMode === "none"}>
                <HardDrive size={13} />
                {deviceMode === "fastboot" ? t("visualFlash.table.readFb") : t("visualFlash.table.readAdb")}
              </Button>
            </div>
          </Card.Header>
          <Card.Content className="min-h-[200px] flex-1 overflow-auto">
            {filtered.length === 0 ? (
              <PageEmpty
                icon={<Database size={22} />}
                title={partitions.length === 0 ? t("visualFlash.empty.noTable") : t("visualFlash.empty.noMatch")}
                hint={
                  partitions.length === 0
                    ? deviceMode === "adb"
                      ? t("visualFlash.empty.adbHint")
                      : deviceMode === "fastboot"
                        ? t("visualFlash.empty.fbHint")
                        : t("visualFlash.empty.connectHint")
                    : t("visualFlash.empty.retryKeyword")
                }
              />
            ) : (
              <Table>
                <Table.ScrollContainer>
                  <Table.Content
                    aria-label={t("visualFlash.table.aria")}
                    className="text-[12.5px]"
                    selectionMode="multiple"
                    selectedKeys={selectedKeys}
                    onSelectionChange={setSelectedKeys}
                  >
                    <Table.Header>
                      <Table.Column className="w-10 pe-0">
                        <SelectionCheckbox label={t("visualFlash.table.selectAll")} />
                      </Table.Column>
                      <Table.Column isRowHeader>{t("visualFlash.table.partition")}</Table.Column>
                      <Table.Column>LUN</Table.Column>
                      <Table.Column>{t("visualFlash.table.range")}</Table.Column>
                      <Table.Column>{t("visualFlash.table.size")}</Table.Column>
                      <Table.Column>{t("visualFlash.table.status")}</Table.Column>
                      <Table.Column>{t("visualFlash.table.image")}</Table.Column>
                      <Table.Column>{t("visualFlash.table.action")}</Table.Column>
                    </Table.Header>
                    <Table.Body>
                      {filtered.map((part) => (
                        <Table.Row key={rowKey(part)} id={rowKey(part)}>
                          <Table.Cell className="pe-0">
                            <SelectionCheckbox label={t("visualFlash.table.selectPartition", { name: part.name })} />
                          </Table.Cell>
                          <Table.Cell>
                            <div className="font-medium">{part.name}</div>
                            <div className="text-[11px] text-foreground/45">{part.blockName || "fastboot"}</div>
                          </Table.Cell>
                          <Table.Cell className="text-foreground/60">{part.lun >= 0 ? part.lun : "-"}</Table.Cell>
                          <Table.Cell className="whitespace-nowrap text-foreground/60">
                            {part.start === "-" ? "-" : `${part.start} / ${part.end}`}
                          </Table.Cell>
                          <Table.Cell className="whitespace-nowrap text-foreground/60">{part.size}</Table.Cell>
                          <Table.Cell>
                            <div className="flex flex-wrap gap-1">
                              {part.writable ? <Chip color="success" variant="soft" size="sm">{t("visualFlash.chip.writable")}</Chip> : null}
                              {part.erasable ? <Chip color="warning" variant="soft" size="sm">{t("visualFlash.chip.erasable")}</Chip> : null}
                              {!part.writable && !part.erasable ? <Chip color="default" variant="soft" size="sm">{t("visualFlash.chip.readonly")}</Chip> : null}
                            </div>
                          </Table.Cell>
                          <Table.Cell>
                            <div className="max-w-44 truncate text-foreground/60" title={part.file || t("visualFlash.table.noImageBound")}>
                              {part.file ? fileName(part.file) : "-"}
                            </div>
                          </Table.Cell>
                          <Table.Cell>
                            <Button
                              variant="ghost"
                              size="sm"
                              onPress={() => void bindFile(part)}
                              isDisabled={busy || !part.writable}
                            >
                              <FolderOpen size={13} />
                              {t("visualFlash.button.bind")}
                            </Button>
                          </Table.Cell>
                        </Table.Row>
                      ))}
                    </Table.Body>
                  </Table.Content>
                </Table.ScrollContainer>
              </Table>
            )}
          </Card.Content>
          <Card.Footer className="flex flex-wrap items-center gap-2 border-t border-foreground/10">
            <Button
              variant="primary"
              size="md"
              onPress={writeSelected}
              isDisabled={busy || deviceMode === "none" || allReadOnly}
            >
              <Upload size={13} />
              {t("visualFlash.button.writeSelected")}
            </Button>
            <Button
              variant="tertiary"
              size="md"
              onPress={() => void readSelected()}
              isDisabled={busy || deviceMode !== "adb"}
            >
              <Download size={13} />
              {t("visualFlash.button.readSelected")}
            </Button>
            <Button
              variant="tertiary"
              size="md"
              onPress={() => void backupGpt()}
              isDisabled={busy || deviceMode !== "adb"}
            >
              <ShieldCheck size={13} />
              {t("visualFlash.button.backupGpt")}
            </Button>
            <Button
              variant="tertiary"
              size="md"
              onPress={() => void backupBatch()}
              isDisabled={busy || deviceMode !== "adb"}
            >
              <Download size={13} />
              {t("visualFlash.button.backupBatch")}
            </Button>
            <div className="ml-auto flex items-center gap-2">
              <Button variant="danger" size="md" onPress={eraseSelected} isDisabled={busy || deviceMode === "none"}>
                <Eraser size={13} />
                {t("visualFlash.button.eraseSelected")}
              </Button>
              <Button variant="tertiary" size="md" onPress={() => void stopTask()} isDisabled={!busy}>
                <Square size={13} />
                {t("visualFlash.button.stop")}
              </Button>
            </div>
          </Card.Footer>
        </Card>

        <div className="grid gap-3 lg:grid-cols-3">
          <Card>
            <Card.Header>
              <h2 className="card__title flex items-center gap-2 text-[15px]">
                <Upload size={16} className="text-accent" /> {t("visualFlash.card.readExport")}
              </h2>
            </Card.Header>
            <Card.Content className="flex flex-col gap-3">
              <div>
                <div className="mb-1.5 text-[12.5px] font-medium text-foreground/70">{t("visualFlash.field.imageFormat")}</div>
                <div className="flex gap-1.5">
                  {(["img", "bin"] as const).map((value) => (
                    <Button
                      key={value}
                      variant="ghost"
                      size="sm"
                      onPress={() => setExtension(value)}
                      className={`h-8 rounded-xl border px-3 text-[12.5px] ${
                        extension === value
                          ? "border-accent bg-accent/10 font-medium text-accent"
                          : "border-foreground/15 text-foreground/60 hover:border-accent/40"
                      }`}
                    >
                      .{value}
                    </Button>
                  ))}
                </div>
              </div>
              <SwitchOption
                isSelected={exportXml}
                onChange={setExportXml}
                label={t("visualFlash.option.exportXml")}
                labelClassName="text-[12.5px] text-foreground/70"
              />
              <SwitchOption
                isSelected={includeFingerprint}
                onChange={setIncludeFingerprint}
                label={t("visualFlash.option.fingerprint")}
                labelClassName="text-[12.5px] text-foreground/70"
              />
              <p className="text-[11.5px] leading-relaxed text-foreground/45">
                {t("visualFlash.hint.xml")}
              </p>
            </Card.Content>
          </Card>

          <Card>
            <Card.Header>
              <h2 className="card__title flex items-center gap-2 text-[15px]">
                <ShieldCheck size={16} className="text-accent" /> {t("visualFlash.card.flashOptions")}
              </h2>
            </Card.Header>
            <Card.Content className="flex flex-col gap-3">
              <SwitchOption
                isSelected={autoReboot}
                onChange={setAutoReboot}
                label={t("visualFlash.option.autoReboot")}
                labelClassName="text-[12.5px] text-foreground/70"
              />
              <div className="rounded-xl border border-foreground/10 bg-foreground/[0.03] px-3 py-2.5 text-[11.5px] leading-relaxed text-foreground/55">
                <div className="mb-1 flex items-center gap-1.5 font-medium text-foreground/70">
                  <ShieldCheck size={13} className="text-accent" /> {t("visualFlash.card.fixedGate")}
                </div>
                {t("visualFlash.hint.gate")}
              </div>
              {outputDir ? (
                <div className="rounded-xl border border-success/20 bg-success/5 px-3 py-2 text-[11.5px] text-foreground/65">
                  <div className="font-medium text-success">{t("visualFlash.output.latest")}</div>
                  <div className="mt-0.5 break-all">{outputDir}</div>
                  {xmlFiles.length ? <div className="mt-1 text-foreground/50">{t("visualFlash.output.xmlCount", { count: xmlFiles.length })}</div> : null}
                </div>
              ) : null}
            </Card.Content>
          </Card>

          <Card>
            <Card.Header>
              <h2 className="card__title flex items-center gap-2 text-[15px]">
                <Usb size={16} className="text-accent" /> {t("visualFlash.card.guide")}
              </h2>
            </Card.Header>
            <Card.Content className="space-y-2 text-[11.5px] leading-relaxed text-foreground/55">
              <p>{t("visualFlash.guide.adb")}</p>
              <p>{t("visualFlash.guide.fastboot")}</p>
              <p>{t("visualFlash.guide.readWrite")}</p>
            </Card.Content>
          </Card>
        </div>
      </div>

      <Card className="mt-3">
        <Card.Header className="flex flex-wrap items-center justify-between gap-2">
          <h2 className="card__title flex items-center gap-2 text-[15px]">
            <FilePlay size={16} className="text-accent" /> {t("visualFlash.card.scriptReplay")}
          </h2>
          <div className="flex items-center gap-2">
            <Button
              variant="secondary"
              size="sm"
              onPress={() => void parseScript()}
              isDisabled={busy || scriptLoading}
            >
              <FileText size={13} />
              {t("visualFlash.button.pickScript")}
            </Button>
            <SwitchOption
              isSelected={slotA}
              onChange={changeSlotA}
              label={t("visualFlash.option.slotA")}
              labelClassName="text-[12.5px] text-foreground/70"
            />
          </div>
        </Card.Header>
        <Card.Content className="flex flex-col gap-3">
          {scriptPath ? (
            <div className="max-w-full truncate text-[12px] text-foreground/55" title={scriptPath}>
              {t("visualFlash.script.path", { path: scriptPath })}
            </div>
          ) : (
            <p className="text-[12px] text-foreground/45">
              {t("visualFlash.script.hint")}
            </p>
          )}
          {scriptSteps.length > 0 ? (
            <div className="max-h-72 overflow-auto rounded-xl border border-foreground/10">
              <Table>
                <Table.ScrollContainer>
                  <Table.Content aria-label={t("visualFlash.script.aria")} className="text-[12.5px]">
                    <Table.Header>
                      <Table.Column className="w-10 pe-0">{t("visualFlash.script.colSelect")}</Table.Column>
                      <Table.Column className="w-12">#</Table.Column>
                      <Table.Column>{t("visualFlash.script.colAction")}</Table.Column>
                      <Table.Column>{t("visualFlash.script.colPartition")}</Table.Column>
                      <Table.Column>{t("visualFlash.script.colImage")}</Table.Column>
                      <Table.Column>{t("visualFlash.script.colStatus")}</Table.Column>
                    </Table.Header>
                    <Table.Body>
                      {scriptSteps.map((step) => (
                        <Table.Row key={step.index} id={`script-${step.index}`}>
                          <Table.Cell className="pe-0">
                            <Checkbox
                              aria-label={t("visualFlash.script.selectStep", { index: step.index + 1 })}
                              isSelected={scriptSelected.has(step.index)}
                              onChange={() => toggleScriptStep(step.index)}
                              isDisabled={busy || step.blocked}
                            >
                              <Checkbox.Content>
                                <Checkbox.Control>
                                  <Checkbox.Indicator />
                                </Checkbox.Control>
                              </Checkbox.Content>
                            </Checkbox>
                          </Table.Cell>
                          <Table.Cell className="text-foreground/60">{step.index + 1}</Table.Cell>
                          <Table.Cell className="whitespace-nowrap">{step.action}</Table.Cell>
                          <Table.Cell className="font-medium">{step.partition || "-"}</Table.Cell>
                          <Table.Cell className="max-w-44 truncate text-foreground/60">
                            <div className="truncate" title={step.image || ""}>
                              {step.image ? fileName(step.image) : step.action === "erase" || step.action === "set_active" ? "-" : t("visualFlash.script.imageMissing")}
                            </div>
                          </Table.Cell>
                          <Table.Cell>
                            {step.blocked ? (
                              <Chip color="danger" variant="soft" size="sm">{t("visualFlash.script.blocked")}</Chip>
                            ) : step.crcList ? (
                              <Chip color="default" variant="soft" size="sm">{t("visualFlash.script.crcList")}</Chip>
                            ) : (
                              <Chip color="success" variant="soft" size="sm">{t("visualFlash.script.executable")}</Chip>
                            )}
                            {step.blocked ? (
                              <div className="mt-0.5 text-[11px] text-danger/80">{step.reason}</div>
                            ) : null}
                          </Table.Cell>
                        </Table.Row>
                      ))}
                    </Table.Body>
                  </Table.Content>
                </Table.ScrollContainer>
              </Table>
            </div>
          ) : null}
          <div className="flex flex-wrap items-center gap-x-5 gap-y-3">
            <SwitchOption
              isSelected={optWipeData}
              onChange={setOptWipeData}
              label={t("visualFlash.option.wipeData")}
              labelClassName="text-[12.5px] text-foreground/70"
              fullWidth={false}
            />
            <SwitchOption
              isSelected={optLockBl}
              onChange={setOptLockBl}
              label={t("visualFlash.option.lockBl")}
              labelClassName="text-[12.5px] text-foreground/70"
              fullWidth={false}
            />
            <SwitchOption
              isSelected={optSwitchSlotA}
              onChange={setOptSwitchSlotA}
              label={t("visualFlash.option.switchSlotA")}
              labelClassName="text-[12.5px] text-foreground/70"
              fullWidth={false}
            />
            <SwitchOption
              isSelected={optSkipCrc}
              onChange={setOptSkipCrc}
              label={t("visualFlash.option.skipCrc")}
              labelClassName="text-[12.5px] text-foreground/70"
              fullWidth={false}
            />
            <SwitchOption
              isSelected={optAutoReboot}
              onChange={setOptAutoReboot}
              label={t("visualFlash.option.autoReboot")}
              labelClassName="text-[12.5px] text-foreground/70"
              fullWidth={false}
            />
          </div>
          <div className="rounded-xl border border-foreground/10 bg-foreground/[0.03] px-3 py-2.5 text-[11.5px] leading-relaxed text-foreground/55">
            {t("visualFlash.hint.dmVerity")}
          </div>
          <div className="flex justify-end gap-2">
            <Button
              variant="primary"
              size="sm"
              onPress={replayScript}
              isDisabled={busy || scriptSteps.length === 0 || deviceMode !== "fastboot"}
            >
              <FilePlay size={13} />
              {t("visualFlash.button.replaySteps")}
            </Button>
          </div>
        </Card.Content>
      </Card>

      <Card className="mt-3">
        <Card.Header className="flex items-center justify-between">
          <h2 className="card__title flex items-center gap-2 text-[15px]">
            <RefreshCw size={16} className="text-accent" /> {t("visualFlash.log.title")}
          </h2>
          {busy ? <Spinner size="sm" /> : null}
        </Card.Header>
        <Card.Content className="flex flex-col gap-2">
          {busy || progress > 0 ? (
            <ProgressBar value={progress} color={progress >= 100 ? "success" : "accent"} size="md" />
          ) : null}
          <div ref={logRef} className="max-h-64 min-h-24 overflow-auto rounded-xl border border-foreground/10 bg-foreground/[0.02] p-3 font-mono text-[11.5px] leading-relaxed">
            {logs.length === 0 ? (
              <div className="text-foreground/40">{t("visualFlash.log.empty")}</div>
            ) : (
              logs.map((line, index) => (
                <div key={`${line.ts}-${index}`} className={
                  line.level === "error" ? "text-danger" :
                  line.level === "warn" ? "text-warning" :
                  line.level === "success" ? "text-success" : "text-foreground/60"
                }>
                  <span className="me-2 text-foreground/35">
                    {new Date(line.ts).toLocaleTimeString("zh-CN", { hour12: false })}
                  </span>
                  {line.text}
                </div>
              ))
            )}
          </div>
        </Card.Content>
      </Card>

      <ConfirmDialog spec={confirmState} onClose={() => setConfirmState(null)} />
    </div>
  );
}
