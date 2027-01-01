import { useCallback, useEffect, useRef, useState } from "react";
import {
  Button,
  Card,
  Chip,
  Tooltip,
  TextField,
  Input,
} from "@heroui/react";

import {
  AlertTriangle,
  Database,
  Eraser,
  FileText,
  FolderOpen,
  Play,
  RefreshCw,
  Save,
  Smartphone,
  Terminal,
  Trash2,
  Upload,
  Zap,
} from "lucide-react";
import { api, onHostEvent, DeviceInfo, EMPTY_DEVICE } from "../lib/api";
import type { ToolStatus } from "../lib/api";
import { redactDetail, userMessage } from "../lib/userMessage";
import {
  startDoneWatchdogBudget,
  DoneBuffer,
  OPERATION,
  doneTimeoutMessage,
  type DoneWatchdog,
} from "../lib/awaitDone";
import { twrpWatchdogBudget, type TwrpWatchdogOp } from "../lib/twrpWatchdog";
import ConfirmDialog, { ConfirmSpec } from "../components/ConfirmDialog";
import { useI18n, type I18nKey } from "../i18n";
import { useLogLines } from "../lib/useLogLines";
import { ToolInstallNotice } from "../components/ToolInstallNotice";

interface TwrpDoneEvent {
  ok?: boolean;
  error?: string;
  operationId?: number;
  operation?: string;
  epoch?: string;
}

interface ToolPaths {
  adb: string;
  fastboot: string;
}

// Reboot modes (parity with the legacy ExecuteRebootAsync series: adb first, fall back to fastboot when the output contains found).
const REBOOT_MODES: { mode: string; labelKey: I18nKey; variant: "primary" | "secondary" | "danger" }[] = [
  { mode: "system", labelKey: "android.reboot.system", variant: "primary" },
  { mode: "fastboot", labelKey: "android.reboot.fastboot", variant: "secondary" },
  { mode: "fastbootd", labelKey: "android.reboot.fastbootd", variant: "secondary" },
  { mode: "recovery", labelKey: "android.reboot.recovery", variant: "secondary" },
  { mode: "edl", labelKey: "android.reboot.edl", variant: "danger" },
];

export default function Android() {
  const { t } = useI18n();
  const [dev, setDev] = useState<DeviceInfo>(EMPTY_DEVICE);
  const [paths, setPaths] = useState<ToolPaths | null>(null);
  const [toolReasons, setToolReasons] = useState<Record<string, string | null>>({});
  const [adbStatus, setAdbStatus] = useState<ToolStatus | null>(null);
  const [fastbootStatus, setFastbootStatus] = useState<ToolStatus | null>(null);
  const [running, setRunning] = useState(false);
  const { logs, pushLog, clearLogs } = useLogLines();
  const logRef = useRef<HTMLDivElement>(null);
  // TWRP partition operation state.
  const [twrpParts, setTwrpParts] = useState<string[]>([]);
  const [twrpPart, setTwrpPart] = useState("boot");
  const [twrpBusy, setTwrpBusy] = useState(false);
  const [confirmState, setConfirmState] = useState<ConfirmSpec | null>(null);
  const twrpActiveRef = useRef<number | null>(null);
  const twrpDoneBufferRef = useRef<DoneBuffer<TwrpDoneEvent>>(new DoneBuffer());
  const twrpWatchdogRef = useRef<DoneWatchdog | null>(null);

  useEffect(() => {
    logRef.current?.scrollTo({ top: logRef.current.scrollHeight });
  }, [logs]);

  const applyTwrpDone = useCallback(
    (d: TwrpDoneEvent) => {
      twrpWatchdogRef.current?.clear();
      twrpWatchdogRef.current = null;
      twrpActiveRef.current = null;
      setTwrpBusy(false);
      if (d.ok) {
        pushLog("success", t("android.twrp.done"));
      } else {
        pushLog("error", userMessage(d.error) || t("android.twrp.failed"));
      }
    },
    [pushLog, t]
  );

  const onTwrpWatchdogTimeout = useCallback(async () => {
    twrpWatchdogRef.current = null;
    twrpActiveRef.current = null;
    setTwrpBusy(false);
    try {
      await api.basicStop();
      pushLog("warn", t("android.twrp.stopRequested", { message: doneTimeoutMessage() }));
    } catch (e) {
      pushLog("error", t("android.error.stopFailed", { error: userMessage((e as Error).message) }));
    }
  }, [pushLog, t]);

  const watchTwrp = useCallback(
    (operationId: number, op: TwrpWatchdogOp) => {
      const buffered = twrpDoneBufferRef.current.take({
        operation: OPERATION.twrp,
        operationId,
      });
      if (buffered) {
        applyTwrpDone(buffered);
        return;
      }
      // Drop leftovers from the superseded task before arming the watchdog.
      twrpDoneBufferRef.current.clear();
      twrpActiveRef.current = operationId;
      twrpWatchdogRef.current?.clear();
      twrpWatchdogRef.current = startDoneWatchdogBudget(
        twrpWatchdogBudget(op),
        onTwrpWatchdogTimeout
      );
    },
    [applyTwrpDone, onTwrpWatchdogTimeout]
  );

  // Match a late twrp.done event to the active operation by operationId; events
  // arriving before the waiter subscribes are buffered until a matching id starts.
  useEffect(
    () =>
      onHostEvent((ev) => {
        if (ev.method !== "twrp.done") return;
        const d = ev.args as TwrpDoneEvent | null | undefined;
        if (typeof d?.operationId !== "number") return;
        if (twrpActiveRef.current === d.operationId) {
          twrpActiveRef.current = null;
          applyTwrpDone(d);
        } else {
          twrpDoneBufferRef.current.store(d);
        }
      }),
    [applyTwrpDone]
  );

  // Clear the watchdog when the page unmounts.
  useEffect(
    () => () => {
      twrpWatchdogRef.current?.clear();
      twrpWatchdogRef.current = null;
    },
    []
  );

  // Tool status catalog: resolve adb/fastboot paths and keep the structured
  // missing reason so a missing binary shows the backend guidance instead of
  // a generic command failure.
  const loadToolStatus = useCallback(async () => {
    try {
      const status = await api.toolStatuses();
      const adb = status.tools.find((x) => x.name === "adb") ?? null;
      const fastboot = status.tools.find((x) => x.name === "fastboot") ?? null;
      setAdbStatus(adb);
      setFastbootStatus(fastboot);
      setPaths({ adb: adb?.resolvedPath ?? "", fastboot: fastboot?.resolvedPath ?? "" });
      setToolReasons({
        adb: adb?.missingReason || adb?.hint || null,
        fastboot: fastboot?.missingReason || fastboot?.hint || null,
      });
    } catch (e) {
      setPaths(null);
      setAdbStatus(null);
      setFastbootStatus(null);
      pushLog("warn", t("android.error.toolPathsFailed", { error: userMessage((e as Error).message) }));
    }
  }, [pushLog, t]);

  useEffect(() => {
    // loadToolStatus is shared with the install notices; setState updates run after
    // the awaited bridge call resolves.
    // eslint-disable-next-line react-hooks/set-state-in-effect
    void loadToolStatus();
  }, [loadToolStatus]);

  const refreshDevice = useCallback(async () => {
    try {
      setDev(await api.deviceRefresh());
    } catch {
      setDev(EMPTY_DEVICE);
    }
  }, []);

  useEffect(() => {
    // refreshDevice is shared with the manual refresh button; setState calls
    // run after the awaited bridge call resolves, not during render.
    // eslint-disable-next-line react-hooks/set-state-in-effect
    refreshDevice();
  }, [refreshDevice]);

  // Generic command dispatch: cmd.exec runs the absolute adb/fastboot binary directly.
  const run = useCallback(
    async (tool: "adb" | "fastboot", args: string[], label: string, confirm?: string) => {
      const exe = tool === "adb" ? paths?.adb : paths?.fastboot;
      if (!exe) {
        pushLog("warn", toolReasons[tool] || t("android.warn.noToolPath"));
        return;
      }
      setRunning(true);
      try {
        const r = await api.exec(exe, args, confirm);
        if (r.code !== 0) {
          const detail = redactDetail([r.err, r.out].filter((part) => part.trim()).join("\n"));
          if (detail) pushLog("warn", detail);
        }
        pushLog(r.code === 0 ? "success" : "error", t("android.log.exitCode", { label }));
      } catch (e) {
        pushLog("error", t("android.error.labelFailed", { label, error: userMessage((e as Error).message) }));
      }
      setRunning(false);
    },
    [paths, toolReasons, pushLog, t]
  );

  const reboot = async (mode: string, label: string) => {
    pushLog("info", t("android.log.rebootStart", { label }));
    try {
      await api.deviceReboot(mode);
      pushLog("success", t("android.log.rebootSent", { label }));
    } catch (e) {
      pushLog("error", t("android.error.rebootFailed", { error: userMessage((e as Error).message) }));
    }
  };

  // Switch active slot (legacy SwitchSlotButton: read current-slot via getvar, then set_active the other slot).
  const switchSlot = async () => {
    if (!paths?.fastboot) {
      pushLog("warn", toolReasons.fastboot || t("android.warn.noToolPath"));
      return;
    }
    setRunning(true);
    try {
      const fastboot = paths.fastboot;
      const r = await api.exec(fastboot, ["getvar", "current-slot"]);
      const output = `${r.out}\n${r.err}`.trim();
      const m = output.match(/current-slot:\s*([ab])/i);
      if (!m) {
        const detail = redactDetail([r.err, r.out].filter((part) => part.trim()).join("\n"));
        if (detail) pushLog("warn", detail);
        pushLog("warn", t("android.slot.unparseable"));
        setRunning(false);
        return;
      }
      const target = m[1].toLowerCase() === "a" ? "b" : "a";
      const w = await api.exec(fastboot, ["set_active", target], "SWITCH-SLOT");
      if (w.code !== 0) {
        const writeDetail = redactDetail([w.err, w.out].filter((part) => part.trim()).join("\n"));
        if (writeDetail) pushLog("warn", writeDetail);
      }
      pushLog(w.code === 0 ? "success" : "error", t("android.slot.switched", { target }));
    } catch (e) {
      pushLog("error", t("android.slot.failed", { error: userMessage((e as Error).message) }));
    }
    setRunning(false);
  };

  // Wipe data (erase sequence from the legacy StartConvertFlash flow).
  const runWipeData = async (eraseConfirm: string, wipeConfirm: string) => {
    if (!paths?.fastboot) {
      pushLog("warn", toolReasons.fastboot || t("android.warn.noToolPath"));
      return;
    }
    const fastboot = paths.fastboot;
    setRunning(true);
    let allOk = true;
    try {
      for (const arg of ["erase frp", "erase metadata", "erase userdata", "-w"]) {
        try {
          const confirm = arg === "-w" ? wipeConfirm : eraseConfirm;
          const r = await api.exec(fastboot, arg.split(" "), confirm);
          const out = (r.out + r.err).trim();
          const ok = r.code === 0 && !/FAIL|error/i.test(out);
          if (!ok) allOk = false;
          const detail = redactDetail([r.err, r.out].filter((part) => part.trim()).join("\n"));
          if (!ok && detail) pushLog("warn", detail);
          pushLog(ok ? "success" : "error", t("android.log.fastbootExit"));
        } catch (e) {
          allOk = false;
          pushLog("error", t("android.error.fastbootArgFailed", { arg, error: userMessage((e as Error).message) }));
        }
      }
    } finally {
      setRunning(false);
    }
    pushLog(allOk ? "warn" : "error", allOk ? t("android.wipe.done") : t("android.wipe.ran"));
  };

  const wipeData = () => {
    if (!paths?.fastboot) {
      pushLog("warn", toolReasons.fastboot || t("android.warn.noToolPath"));
      return;
    }
    setConfirmState({
      title: t("android.wipe.dialogTitle"),
      description: t("android.wipe.dialogDesc"),
      confirmText: "WIPE-DATA",
      confirmLabel: t("android.wipe.confirmLabel"),
      action: () => void runWipeData("ERASE", "WIPE-DATA"),
    });
  };

  // Push flashable zip (legacy PushZipToSdcardButton: pushes to /sdcard/).
  const pushZip = async () => {
    const r = await api.filePick(t("android.pick.zipTitle"), t("android.filter.zip"));
    if (r?.path) {
      pushLog("info", t("android.log.pushZipCmd"));
      await run("adb", ["push", r.path, "/sdcard/"], t("android.runLabel.pushZip"), "ADB-TRANSFER");
    }
  };

  // ── TWRP partition operations (read table / read-write-erase partitions) ──
  type TwrpStartResult = { operationId?: number } | null | undefined;

  const twrpOp = async (kind: TwrpWatchdogOp, label: string, run: () => Promise<TwrpStartResult>) => {
    if (twrpBusy) return;
    setTwrpBusy(true);
    let result: TwrpStartResult;
    try {
      result = await run();
    } catch (e) {
      pushLog("error", t("android.error.labelFailed", { label, error: userMessage((e as Error).message) }));
      setTwrpBusy(false);
      return;
    }
    if (result == null) {
      // Aborted before the host call (e.g. picker dismissed); nothing to wait for.
      setTwrpBusy(false);
      return;
    }
    if (typeof result.operationId !== "number") {
      pushLog("error", t("android.error.noTaskId", { label }));
      setTwrpBusy(false);
      return;
    }
    watchTwrp(result.operationId, kind);
  };

  const loadTwrpTable = async () => {
    if (twrpBusy) return;
    setTwrpBusy(true);
    try {
      pushLog("info", t("android.twrp.readingTable"));
      const r = await api.twrpReadTable();
      const parts = r?.partitions ?? [];
      setTwrpParts(parts.map((p) => p.name));
      pushLog("success", t("android.twrp.tableCount", { count: parts.length }));
    } catch (e) {
      pushLog("error", t("android.twrp.tableFailed", { error: userMessage((e as Error).message) }));
    } finally {
      setTwrpBusy(false);
    }
  };

  const backupTwrp = () =>
    twrpOp("backup", t("android.twrp.labelBackup"), async () => {
      const dir = await api.folderPick(t("android.pick.backupDir"));
      if (!dir?.path) return null;
      pushLog("warn", t("android.twrp.backupStart", { partition: twrpPart }));
      return api.twrpBackupPartition({ partition: twrpPart, destDir: dir.path });
    });

  const writeTwrp = () =>
    twrpOp("write", t("android.twrp.labelWrite"), async () => {
      const f = await api.filePick(t("android.pick.writeImage"), t("android.filter.image"));
      if (!f?.path) return;
      const part = twrpPart.trim();
      if (!part) {
        pushLog("error", t("android.twrp.pickPartFirst"));
        return;
      }
      // Destructive op: boot/recovery-class writes require FLASH-BOOT (mirrors the backend gate).
      setConfirmState({
        title: t("android.twrp.writeTitle", { part }),
        description: t("android.twrp.writeDesc", { part }),
        confirmText: "FLASH-BOOT",
        action: () =>
          twrpOp("write", t("android.twrp.labelWrite"), async () => {
            pushLog("warn", t("android.twrp.writeStart", { part }));
            return api.twrpWritePartition({ partition: part, file: f.path, confirm: "FLASH-BOOT" });
          }),
      });
    });

  const eraseTwrp = () => {
    const part = twrpPart.trim();
    if (!part) {
      pushLog("error", t("android.twrp.pickPartFirst"));
      return;
    }
    // Destructive op: the dialog requires typing the partition name (mirrors the backend RequireConfirm gate).
    setConfirmState({
      title: t("android.twrp.eraseTitle", { part }),
      description: t("android.twrp.eraseDesc", { part }),
      confirmText: part,
      action: () =>
        twrpOp("erase", t("android.twrp.labelErase"), async () => {
          pushLog("warn", t("android.twrp.eraseWarn", { part }));
          return api.twrpErasePartition(part, part);
        }),
    });
  };

  const statusColor: "default" | "success" | "warning" = !dev.connected
    ? "default"
    : dev.connectionType === "EDL"
      ? "warning"
      : "success";

  return (
    <div className="mx-auto max-w-[1400px] px-6 py-6">
      {/* Header: title on the left, status chips and page-level actions on the right */}
      <div className="mb-4 flex flex-wrap items-start justify-between gap-3">
        <div>
          <h1 className="page-title">{t("nav.android")}</h1>
          <p className="page-subtitle">
            {t("android.subtitle")}
          </p>
        </div>
        <div className="flex flex-wrap items-center justify-end gap-2">
          <Chip color={statusColor} variant="soft" size="md">
            {dev.connected ? dev.connectionType : t("android.chip.disconnected")}
          </Chip>
          <Chip color={paths && (paths.adb || paths.fastboot) ? "success" : "default"} variant="soft" size="md">
            {paths && (paths.adb || paths.fastboot) ? t("android.chip.ready") : t("android.chip.checking")}
          </Chip>
          <Button variant="secondary" size="md" onPress={refreshDevice}>
            <RefreshCw size={14} />
            {t("android.button.refresh")}
          </Button>
        </div>
      </div>

      <ToolInstallNotice
        tool="adb"
        status={adbStatus}
        onInstalled={loadToolStatus}
        onLog={pushLog}
        className="mb-3"
      />
      <ToolInstallNotice
        tool="fastboot"
        status={fastbootStatus}
        onInstalled={loadToolStatus}
        onLog={pushLog}
        className="mb-3"
      />

      <div className="flex flex-col gap-3">
        {/* Main card: device and reboot */}
        <Card>
          <Card.Header>
            <h2 className="card__title flex items-center gap-2 text-[15px]">
              <Smartphone size={16} className="text-accent" /> {t("android.card.device")}
            </h2>
          </Card.Header>
          <Card.Content className="flex flex-col gap-3">
            <div className="flex items-center justify-between rounded-xl bg-foreground/[0.03] px-3 py-2">
              <span className="text-[12.5px] text-foreground/60">
                {dev.connected ? `${dev.deviceName || t("android.device.connected")} · ${dev.serial}` : t("android.device.waiting")}
              </span>
            </div>
            <div className="flex flex-wrap gap-2">
              {REBOOT_MODES.map((m) => (
                <Button key={m.mode} variant={m.variant} size="sm" onPress={() => reboot(m.mode, t(m.labelKey))}>
                  {t(m.labelKey)}
                </Button>
              ))}
            </div>
          </Card.Content>
        </Card>

        {/* Main card: fastboot actions, one action per row, click to run */}
        <Card>
          <Card.Header>
            <h2 className="card__title flex items-center gap-2 text-[15px]">
              <Zap size={16} className="text-accent" /> {t("android.card.fastboot")}
            </h2>
          </Card.Header>
          <Card.Content className="flex flex-col gap-1.5">
            {([
              {
                label: t("android.cmd.devices"),
                push: false,
                run: () => run("fastboot", ["devices"], t("android.cmd.devicesLog")),
              },
              {
                label: t("android.cmd.getvar"),
                push: false,
                run: () => run("fastboot", ["getvar", "current-slot"], t("android.cmd.currentSlot")),
              },
              { label: t("android.cmd.switchSlot"), push: false, run: switchSlot },
              {
                label: t("android.cmd.unlock"),
                push: false,
                run: () => run("fastboot", ["oem", "device-info"], t("android.cmd.unlockStatus")),
              },
              {
                label: t("android.cmd.reboot"),
                push: false,
                run: () => run("fastboot", ["reboot"], t("android.cmd.rebootLabel")),
              },
            ] as { label: string; push: boolean; run: () => void }[]).map((row) => (
              <div
                key={row.label}
                className="flex items-center justify-between gap-3 rounded-xl border border-foreground/10 px-3 py-2 transition-colors hover:bg-accent/5"
              >
                <div className="min-w-0">
                  <div className="text-[13px] font-medium">{row.label}</div>
                </div>
                <Button variant="outline" size="sm" isDisabled={running} onPress={row.run}>
                  <Play size={13} />
                  {t("android.button.run")}
                </Button>
              </div>
            ))}

            {/* Dangerous actions separated from primary actions */}
            <div className="mt-2 border-t border-foreground/10 pt-2">
              <div className="flex items-center justify-between gap-3 rounded-xl border border-danger/20 px-3 py-2">
                <div className="min-w-0">
                  <div className="flex items-center gap-1.5 text-[13px] font-medium text-danger">
                    <AlertTriangle size={13} /> {t("android.wipe.title")}
                  </div>
                </div>
                <Button variant="danger" size="sm" isDisabled={running} onPress={wipeData}>
                  <AlertTriangle size={13} />
                  {t("android.button.run")}
                </Button>
              </div>
            </div>
          </Card.Content>
        </Card>

        {/* Main card: ADB actions */}
        <Card>
          <Card.Header>
            <h2 className="card__title flex items-center gap-2 text-[15px]">
              <Terminal size={16} className="text-accent" /> {t("android.card.adb")}
            </h2>
          </Card.Header>
          <Card.Content className="flex flex-col gap-1.5">
            {([
              {
                label: t("android.cmd.adbDevices"),
                push: false,
                run: () => run("adb", ["devices"], t("android.cmd.adbDevicesLog")),
              },
              {
                label: t("android.cmd.listParts"),
                push: false,
                run: () => run("adb", ["shell", "ls -l /dev/block/by-name/"], t("android.cmd.listPartsLog")),
              },
              {
                label: t("android.cmd.pushZip"),
                push: true,
                run: pushZip,
              },
            ] as { label: string; push: boolean; run: () => void }[]).map((row) => (
              <div
                key={row.label}
                className="flex items-center justify-between gap-3 rounded-xl border border-foreground/10 px-3 py-2 transition-colors hover:bg-accent/5"
              >
                <div className="min-w-0">
                  <div className="text-[13px] font-medium">{row.label}</div>
                </div>
                <Button variant="outline" size="sm" isDisabled={running} onPress={row.run}>
                  {row.push ? <FolderOpen size={13} /> : <Play size={13} />}
                  {t("android.button.run")}
                </Button>
              </div>
            ))}
          </Card.Content>
        </Card>

        {/* TWRP partition operations: read table / read-back / write / erase */}
        <Card>
          <Card.Header>
            <h2 className="card__title flex items-center gap-2 text-[15px]">
              <Database size={16} className="text-accent" /> {t("android.card.twrp")}
            </h2>
          </Card.Header>
          <Card.Content className="flex flex-col gap-3">
            <div className="flex items-center justify-between gap-3 rounded-xl border border-foreground/10 px-3 py-2">
              <div className="min-w-0">
                <div className="text-[13px] font-medium">{t("android.twrp.readTable")}</div>
              </div>
              <Button variant="outline" size="sm" isDisabled={twrpBusy} onPress={loadTwrpTable}>
                <Database size={13} />
                {t("android.twrp.buttonReadTable")}
              </Button>
            </div>
            {twrpParts.length > 0 && (
              <div className="flex flex-wrap gap-1.5 rounded-xl border border-foreground/10 bg-foreground/[0.03] p-2.5">
                {twrpParts.map((n) => (
                  <Chip
                    key={n}
                    size="sm"
                    variant="soft"
                    color={n === twrpPart ? "accent" : "default"}
                    className={n === twrpPart ? "bg-accent" : "cursor-pointer"}
                    onClick={() => setTwrpPart(n)}
                  >
                    {n}
                  </Chip>
                ))}
              </div>
            )}
            <div className="flex items-end gap-2">
              <TextField className="flex-1" value={twrpPart} onChange={(v) => setTwrpPart(v)}>
                <Input placeholder={t("android.twrp.partPlaceholder")} />
              </TextField>
              <div className="flex gap-2">
                <Button variant="outline" size="sm" isDisabled={twrpBusy} onPress={backupTwrp}>
                  <Save size={13} />
                  {t("android.twrp.labelBackup")}
                </Button>
                <Button variant="outline" size="sm" isDisabled={twrpBusy} onPress={writeTwrp}>
                  <Upload size={13} />
                  {t("android.twrp.labelWrite")}
                </Button>
                <Button variant="danger" size="sm" isDisabled={twrpBusy} onPress={eraseTwrp}>
                  <Eraser size={13} />
                  {t("android.twrp.labelErase")}
                </Button>
              </div>
            </div>
            <p className="text-[11px] text-foreground/40">
              {t("android.twrp.hint")}
            </p>
          </Card.Content>
        </Card>

        {/* Log area: full-width bottom bar */}
        <div className="shrink-0 rounded-2xl border border-foreground/10 bg-surface">
          <div className="flex items-center justify-between border-b border-foreground/10 px-4 py-2.5">
            <span className="flex items-center gap-2 text-[13px] font-medium">
              <FileText size={15} className="text-accent" /> {t("android.log.title")}
            </span>
            <Tooltip delay={0}><Button
              variant="ghost"
              size="sm"
              isIconOnly
              aria-label={t("android.log.clearAria")}
              onPress={() => clearLogs()}
            >
              <Trash2 size={14} />
            </Button><Tooltip.Content><p>{t("android.log.clearTooltip")}</p></Tooltip.Content></Tooltip>
          </div>
          <div
            ref={logRef}
            className="mono-log min-h-24 max-h-48 overflow-y-auto bg-foreground/[0.03] px-4 py-3 text-[11.5px] leading-relaxed"
          >
            {logs.length === 0 ? (
              <p className="text-foreground/35">{t("android.log.emptyHint")}</p>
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
