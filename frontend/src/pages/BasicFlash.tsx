import { useCallback, useEffect, useRef, useState } from "react";
import {
  Button,
  Card,
  Chip,
  ProgressBar,
  Spinner,
  Table,
  TextField,
  Input,
  Label,
  Tooltip,
  RadioGroup,
  SearchField,
  Accordion,
} from "@heroui/react";
import type { Selection } from "@heroui/react";




import {
  RefreshCw,
  Zap,
  Lock,
  HardDrive,
  Database,
  FileText,
  Eraser,
  FolderOpen,
  Upload,
  Square,
  Trash2,
  Wrench,
  Cpu,
  CircleDashed,
  ChevronDown,
} from "lucide-react";
import { PageEmpty } from "../components/PageEmpty";
import { CheckboxOption, RadioOption } from "../components/Choice";
import { SelectionCheckbox } from "../components/SelectionCheckbox";
import { api, onHostEvent } from "../lib/api";
import type { ToolStatus } from "../lib/api";
import { clampPercent } from "../lib/percent";
import { redactDetail } from "../lib/userMessage";
import { userMessage } from "../lib/userMessage";
import { startDoneWatchdogBudget, doneTimeoutMessage, type DoneWatchdog } from "../lib/awaitDone";
import { buildXiaomiFlashConfirmToken } from "../lib/xiaomiFlash";
import ConfirmDialog, { ConfirmSpec } from "../components/ConfirmDialog";
import { useI18n } from "../i18n";
import { useLogLines, type LogLine } from "../lib/useLogLines";
import { ToolInstallNotice } from "../components/ToolInstallNotice";

interface PartitionRow {
  name: string;
  size: string;
  type: string;
  file: string;
}

interface ToolPaths {
  adb: string;
  fastboot: string;
  toolsDir: string | null;
}

const FLASH_PARTITIONS = ["boot", "init_boot", "vendor_boot", "recovery"];

// The official Xiaomi flash emits no progress events; its only heartbeat is the
// per-step log line on channel "basic". A 5-minute fixed budget would expire
// between two large partition writes, so the backstop uses the 20-minute tier
// shared by the other network/flash long tasks and refreshes on each log line.
const XIAOMI_FLASH_WATCHDOG_BUDGET_MS = 20 * 60_000;

const BL_COMMANDS = [
  "fastboot flashing unlock",
  "fastboot oem unlock",
  "fastboot flashing lock",
  "fastboot oem lock",
];

const sleep = (ms: number) => new Promise((r) => setTimeout(r, ms));

export default function BasicFlash() {
  const { t } = useI18n();
  const [tools, setTools] = useState<ToolPaths | null>(null);
  const [toolsReady, setToolsReady] = useState(false);
  const [fastbootStatus, setFastbootStatus] = useState<ToolStatus | null>(null);
  const [fbSerial, setFbSerial] = useState<string | null>(null);
  const [detecting, setDetecting] = useState(false);
  const [busy, setBusy] = useState(false);
  const [confirmState, setConfirmState] = useState<ConfirmSpec | null>(null);
  const [progress, setProgress] = useState(0);

  const [partChoice, setPartChoice] = useState("boot");
  const [imageFile, setImageFile] = useState("");
  const [autoReboot, setAutoReboot] = useState(true);
  const [waitFb, setWaitFb] = useState(true);

  const [romDir, setRomDir] = useState("");
  const [expectedProduct, setExpectedProduct] = useState("");
  const [wipeFlash, setWipeFlash] = useState(true);
  const [keepData, setKeepData] = useState(false);
  const [wipeLockBl, setWipeLockBl] = useState(false);
  const [skipArbCheck, setSkipArbCheck] = useState(false);

  const [partitions, setPartitions] = useState<PartitionRow[]>([]);
  const [search, setSearch] = useState("");
  const [selectedKeys, setSelectedKeys] = useState<Selection>(new Set());
  const { logs, pushLog, clearLogs } = useLogLines();
  const logRef = useRef<HTMLDivElement>(null);
  const watchdogRef = useRef<DoneWatchdog | null>(null);

  const onWatchdogTimeout = useCallback(() => {
    watchdogRef.current = null;
    setBusy(false);
    pushLog("warn", doneTimeoutMessage());
    void api.basicStop().catch(() => undefined);
  }, [pushLog, setBusy]);

  const armWatchdog = useCallback(() => {
    watchdogRef.current?.clear();
    watchdogRef.current = startDoneWatchdogBudget(XIAOMI_FLASH_WATCHDOG_BUDGET_MS, onWatchdogTimeout);
  }, [onWatchdogTimeout]);

  const bumpWatchdog = useCallback(() => {
    if (!watchdogRef.current) return;
    watchdogRef.current.clear();
    watchdogRef.current = startDoneWatchdogBudget(XIAOMI_FLASH_WATCHDOG_BUDGET_MS, onWatchdogTimeout);
  }, [onWatchdogTimeout]);

  useEffect(() => {
    logRef.current?.scrollTo({ top: logRef.current.scrollHeight });
  }, [logs]);

  // Clear the pending watchdog when the page unmounts.
  useEffect(() => () => {
    watchdogRef.current?.clear();
    watchdogRef.current = null;
  }, []);

  // Host log events (bridge log on channel=fastboot).
  useEffect(() => {
    return onHostEvent((ev) => {
      if (ev.method === "log") {
        const e = ev.args as { level?: string; message?: string; channel?: string } | null | undefined;
        if (!e?.channel || e?.channel === "fastboot" || e?.channel === "main" || e?.channel === "basic") {
          pushLog((e?.level as LogLine["level"]) || "info", e?.message || "");
          // The official flash reports life through basic-channel log lines rather
          // than progress events, so each line refreshes the watchdog budget.
          if (e?.channel === "basic") bumpWatchdog();
        }
      }
      if (ev.method === "progress") {
        const p = ev.args as { percent?: number } | null | undefined;
        if (typeof p?.percent === "number") setProgress(clampPercent(p.percent));
        bumpWatchdog();
      }
      if (ev.method === "basic.done") {
        const e = ev.args as { ok?: boolean; subOperation?: string; error?: string; partition?: string; path?: string; backupPath?: string } | null | undefined;
        if (e?.subOperation === "read-partition" || e?.subOperation === "backup-gpt") {
          watchdogRef.current?.clear();
          watchdogRef.current = null;
          setBusy(false);
          if (e.ok) {
            pushLog("success", e.subOperation === "read-partition" ? t("basicFlash.log.readBackDone") : t("basicFlash.log.gptBackupDone"));
          } else if (e.subOperation === "read-partition") {
            pushLog("error", t("basicFlash.error.readBackFailed", { error: userMessage(e.error) || t("basicFlash.error.unknown") }));
          } else {
            pushLog("error", t("basicFlash.error.gptBackupFailed", { error: userMessage(e.error) || t("basicFlash.error.unknown") }));
          }
          return;
        }
        if (e?.subOperation === "xiaomi-flash") {
          watchdogRef.current?.clear();
          watchdogRef.current = null;
          setBusy(false);
          pushLog(e.ok ? "success" : "error",
            e.ok
              ? t("basicFlash.log.xiaomiFlashDone")
              : t("basicFlash.log.xiaomiFlashFailed", { error: userMessage(e.error) || t("basicFlash.error.unknown") }));
        }
      }
    });
  }, [pushLog, bumpWatchdog, t]);

  // Resolve tool paths through the shared status catalog so a missing fastboot
  // binary surfaces its backend reason instead of a generic component warning.
  const loadToolStatus = useCallback(async () => {
    try {
      const status = await api.toolStatuses();
      const fastboot = status.tools.find((x) => x.name === "fastboot") ?? null;
      const adb = status.tools.find((x) => x.name === "adb");
      setFastbootStatus(fastboot);
      if (fastboot?.available && fastboot.resolvedPath) {
        setTools({ adb: adb?.resolvedPath ?? "", fastboot: fastboot.resolvedPath, toolsDir: null });
        setToolsReady(true);
        pushLog("success", t("basicFlash.log.toolReady"));
      } else {
        setToolsReady(false);
        pushLog("warn", fastboot?.missingReason || fastboot?.hint || t("basicFlash.warn.toolPathsEmpty"));
      }
    } catch (e) {
      setToolsReady(false);
      setFastbootStatus(null);
      pushLog("error", t("basicFlash.error.toolPathsFailed", { error: userMessage((e as Error).message) }));
    }
  }, [pushLog, t]);

  useEffect(() => {
    // loadToolStatus is shared with the install notice; setState updates tool state
    // after the awaited bridge call resolves.
    // eslint-disable-next-line react-hooks/set-state-in-effect
    void loadToolStatus();
  }, [loadToolStatus]);

  const runFb = useCallback(
    async (args: string[], confirm?: string) => {
      if (!tools?.fastboot) throw new Error(t("basicFlash.error.fastbootUnavailable"));
      return api.exec(tools.fastboot, args, confirm);
    },
    [tools, t]
  );

  const parseSerials = (out: string): string[] => {
    const rows: string[] = [];
    for (const line of out.split(/\r?\n/)) {
      const m = line.trim().match(/^(\S+)\s+fastboot$/i);
      if (m) rows.push(m[1]);
    }
    return rows;
  };

  // Detect a fastboot device.
  const detectFastboot = async () => {
    if (!toolsReady) {
      pushLog("warn", t("basicFlash.warn.noFastbootExe"));
      return;
    }
    setDetecting(true);
    pushLog("info", t("basicFlash.log.detecting"));
    try {
      const r = await runFb(["devices"]);
      const serials = parseSerials(r.out);
      if (serials.length > 0) {
        setFbSerial(serials[0]);
        pushLog("success", t("basicFlash.log.deviceConnected", { serial: serials[0] }));
      } else {
        setFbSerial(null);
        pushLog("warn", t("basicFlash.warn.noDevice"));
      }
    } catch (e) {
      pushLog("error", t("basicFlash.error.detectFailed", { error: userMessage((e as Error).message) }));
    }
    setDetecting(false);
  };

  // Wait for a fastboot device (up to 60 seconds).
  const waitForDevice = async (): Promise<string | null> => {
    if (!waitFb) {
      if (fbSerial) return fbSerial;
      pushLog("error", t("basicFlash.error.waitDeviceHint"));
      return null;
    }
    pushLog("info", t("basicFlash.log.waitingDevice"));
    for (let i = 0; i < 60; i++) {
      try {
        const r = await runFb(["devices"]);
        const serials = parseSerials(r.out);
        if (serials.length > 0) {
          setFbSerial(serials[0]);
          pushLog("success", t("basicFlash.log.connectedIn", { serial: serials[0], seconds: i + 1 }));
          await sleep(3000); // Wait for the connection to settle.
          return serials[0];
        }
      } catch {
        /* Retry */
      }
      await sleep(1000);
    }
    pushLog("error", t("basicFlash.error.waitTimeout"));
    return null;
  };

  // Read the partition table (fastboot getvar all; parity with ReadPartitionTableButton_Click).
  const readTable = async () => {
    if (!toolsReady) {
      pushLog("warn", t("basicFlash.warn.noToolPath"));
      return;
    }
    setBusy(true);
    pushLog("info", t("basicFlash.log.readingTable"));
    try {
      const r = await runFb(["getvar", "all"]);
      const rawOut = (r.out + r.err).trim();
      if (r.code !== 0 || /FAIL|error/i.test(rawOut)) {
        throw new Error(rawOut || t("basicFlash.error.getvarFailed", { code: r.code }));
      }
      const rows: PartitionRow[] = [];
      const typeByName: Record<string, string> = {};
      for (const raw of r.out.split(/\r?\n/)) {
        const line = raw.replace(/^\(bootloader\)\s*/i, "");
        const mSize = line.match(/^partition-size:([^:]+):\s*(.+)$/);
        if (mSize) rows.push({ name: mSize[1].trim(), size: mSize[2].trim(), type: "", file: "" });
        const mType = line.match(/^partition-type:([^:]+):\s*(.+)$/);
        if (mType) typeByName[mType[1].trim()] = mType[2].trim();
      }
      const filtered = rows.filter(
        (p) =>
          !p.name.toLowerCase().includes("slot") &&
          !["sda", "sdb", "sdc", "sdd", "sde", "sdf"].includes(p.name.toLowerCase())
      );
      setPartitions(
        filtered.map((p) => ({ ...p, type: typeByName[p.name] || "--" }))
      );
      setSelectedKeys(new Set());
      pushLog("success", t("basicFlash.log.tableReadDone", { count: filtered.length }));
    } catch (e) {
      pushLog("error", t("basicFlash.error.readTableFailed", { error: userMessage(redactDetail((e as Error).message)) || t("basicFlash.error.unknown") }));
    }
    setBusy(false);
  };

  const pickImage = async () => {
    const r = await api.filePick(t("basicFlash.pick.imageTitle"), t("basicFlash.filter.image"));
    if (r?.path) {
      setImageFile(r.path);
      pushLog("info", t("basicFlash.log.imagePicked"));
    }
  };

  // Standard image flash (parity with FlashBootButton_Click: fastboot flash <partition> <img>).
  const runFlashImage = async (confirm: string) => {
    setBusy(true);
    setProgress(0);
    try {
      const serial = await waitForDevice();
      if (!serial) return;
      pushLog("info", t("basicFlash.log.flashStart", { partition: partChoice, file: imageFile.split(/[\\/]/).pop() ?? "" }));
      const r = await runFb(["flash", partChoice, imageFile], confirm);
      const out = (r.out + r.err).trim();
      if (r.code === 0 && !/FAIL|error/i.test(out)) {
        setProgress(100);
        pushLog("success", t("basicFlash.log.partitionFlashed", { partition: partChoice }));
        if (autoReboot) {
          pushLog("info", t("basicFlash.log.rebooting"));
          await runFb(["reboot"]);
          pushLog("success", t("basicFlash.log.rebootSent"));
        }
      } else {
        pushLog("error", redactDetail(out) || t("basicFlash.error.flashFailedExit", { code: r.code }));
      }
    } catch (e) {
      pushLog("error", t("basicFlash.error.flashFailed", { error: userMessage((e as Error).message) }));
    } finally {
      setBusy(false);
    }
  };

  const flashImage = () => {
    if (!toolsReady) {
      pushLog("warn", t("basicFlash.warn.noToolPath"));
      return;
    }
    if (!imageFile) {
      pushLog("error", t("basicFlash.error.pickImageFirst"));
      return;
    }
    setConfirmState({
      title: t("basicFlash.dialog.flashTitle", { partition: partChoice }),
      description: t("basicFlash.dialog.flashDesc", {
        file: imageFile.split(/[\\/]/).pop() ?? "",
        partition: partChoice,
      }),
      confirmText: "FLASH-BOOT",
      action: () => void runFlashImage("FLASH-BOOT"),
    });
  };

  // Bootloader unlock/relock command (parity with LockBLButton_Click; the confirmation phrase must be typed before running).
  const runBlCommandConfirmed = async (cmd: string, confirm: string) => {
    setBusy(true);
    pushLog("info", t("basicFlash.log.runningCommand"));
    try {
      const serial = await waitForDevice();
      if (!serial) return;
      const arg = cmd.replace(/^fastboot\s+/i, "");
      const r = await runFb([...arg.split(/\s+/)], confirm);
      const out = (r.out + r.err).trim();
      const ok = r.code === 0 && !/FAIL|error/i.test(out);
      pushLog(ok ? "success" : "error", redactDetail(out) || (ok ? t("basicFlash.log.commandDone") : t("basicFlash.error.commandFailedExit", { code: r.code })));
      if (/unlock/i.test(arg)) pushLog("warn", t("basicFlash.warn.unlockPrompt"));
    } catch (e) {
      pushLog("error", t("basicFlash.error.commandFailed", { error: userMessage((e as Error).message) }));
    } finally {
      setBusy(false);
    }
  };

  const runBlCommand = (cmd: string) => {
    if (!toolsReady) {
      pushLog("warn", t("basicFlash.warn.noToolPath"));
      return;
    }
    const unlock = /unlock/i.test(cmd);
    const token = unlock ? "BL-UNLOCK" : "BL-LOCK";
    setConfirmState({
      title: unlock ? t("basicFlash.dialog.unlockTitle") : t("basicFlash.dialog.relockTitle"),
      description: unlock ? t("basicFlash.dialog.unlockDesc") : t("basicFlash.dialog.relockDesc"),
      confirmText: token,
      confirmLabel: unlock ? t("basicFlash.confirmLabel.unlock") : t("basicFlash.confirmLabel.relock"),
      action: () => void runBlCommandConfirmed(cmd, token),
    });
  };

  const handleSelectionChange = (keys: Selection) => setSelectedKeys(keys);

  const pickPartImage = async (name: string) => {
    const r = await api.filePick(t("basicFlash.pick.partImageTitle", { name }), t("basicFlash.filter.imageSimple"));
    if (r?.path) {
      setPartitions((ps) => ps.map((x) => (x.name === name ? { ...x, file: r.path } : x)));
      setSelectedKeys((prev) => {
        const cur =
          prev === "all"
            ? new Set(partitions.map((p) => p.name))
            : new Set([...prev].map(String));
        cur.add(name);
        return cur;
      });
      pushLog("info", t("basicFlash.log.imageBound", { name }));
    }
  };

  // Normalize the selected partition names from the Table selection (accepts "all").
  const selectedNames = () =>
    selectedKeys === "all"
      ? new Set(partitions.map((p) => p.name))
      : new Set([...selectedKeys].map(String));

  // Flash selected (parity with WritePartitionsUsingFastboot: fastboot flash per partition, skip on failure).
  const runWriteSelected = async (confirm: string) => {
    const sel = partitions.filter((p) => selectedNames().has(p.name) && p.file);
    setBusy(true);
    try {
      for (const p of sel) {
        try {
          pushLog("info", t("basicFlash.log.flashingPartition", { name: p.name }));
          const r = await runFb(["flash", p.name, p.file], confirm);
          const out = (r.out + r.err).trim();
          if (r.code === 0 && !/FAIL|error/i.test(out)) pushLog("success", t("basicFlash.log.partitionDone", { name: p.name }));
          else {
            pushLog("error", t("basicFlash.log.partitionFailedSkip", { name: p.name }));
            if (out) pushLog("error", redactDetail(out).slice(0, 300));
          }
        } catch (e) {
          pushLog("error", t("basicFlash.error.partitionFlashFailed", { name: p.name, error: userMessage((e as Error).message) }));
        }
      }
    } finally {
      setBusy(false);
    }
  };

  const writeSelected = () => {
    if (!toolsReady) {
      pushLog("warn", t("basicFlash.warn.noToolPath"));
      return;
    }
    const sel = partitions.filter((p) => selectedNames().has(p.name) && p.file);
    if (sel.length === 0) {
      pushLog("error", t("basicFlash.error.pickPartAndImage"));
      return;
    }
    const writeList = sel.slice(0, 6).map((p) => p.name).join(t("common.listSeparator")) + (sel.length > 6 ? t("basicFlash.list.more") : "");
    setConfirmState({
      title: t("basicFlash.dialog.writeTitle", { count: sel.length }),
      description: t("basicFlash.dialog.writeDesc", { list: writeList }),
      confirmText: "FLASH-BOOT",
      action: () => void runWriteSelected("FLASH-BOOT"),
    });
  };

  // Erase selected (parity with ErasePartitionButton_Click: fastboot erase, includes hard-brick warning).
  const runEraseSelected = async (confirm: string) => {
    const names = partitions.filter((p) => selectedNames().has(p.name)).map((p) => p.name);
    const eraseList = names.slice(0, 5).join(t("common.listSeparator"));
    pushLog(
      "warn",
      names.length > 5
        ? t("basicFlash.log.eraseAboutMore", { count: names.length, list: eraseList })
        : t("basicFlash.log.eraseAbout", { count: names.length, list: eraseList })
    );
    pushLog("warn", t("basicFlash.warn.eraseWarning"));
    setBusy(true);
    try {
      for (const name of names) {
        try {
          const r = await runFb(["erase", name], confirm);
          const out = (r.out + r.err).trim();
          const ok = r.code === 0 && !/FAIL|error/i.test(out);
          pushLog(ok ? "success" : "error", ok ? t("basicFlash.log.eraseDone", { name }) : t("basicFlash.log.eraseFailed", { name }));
          if (!ok && out) pushLog("error", redactDetail(out).slice(0, 300));
        } catch (e) {
          pushLog("error", t("basicFlash.error.eraseFailed", { name, error: userMessage((e as Error).message) }));
        }
      }
    } finally {
      setBusy(false);
    }
  };

  const eraseSelected = () => {
    if (!toolsReady) {
      pushLog("warn", t("basicFlash.warn.noToolPath"));
      return;
    }
    const names = partitions.filter((p) => selectedNames().has(p.name)).map((p) => p.name);
    if (names.length === 0) {
      pushLog("error", t("basicFlash.error.pickEraseFirst"));
      return;
    }
    const eraseDialogList = names.slice(0, 6).join(t("common.listSeparator")) + (names.length > 6 ? t("basicFlash.list.more") : "");
    setConfirmState({
      title: t("basicFlash.dialog.eraseTitle", { count: names.length }),
      description: t("basicFlash.dialog.eraseDesc", { list: eraseDialogList }),
      confirmText: "ERASE",
      confirmLabel: t("basicFlash.confirmLabel.erase"),
      action: () => void runEraseSelected("ERASE"),
    });
  };

  // Format device (factory reset; parity with FormatDeviceButton_Click: erase metadata, erase userdata, reboot).
  const runFormatDevice = async (confirm: string) => {
    setBusy(true);
    try {
      for (const step of ["erase metadata", "erase userdata"] as const) {
        pushLog("info", t("basicFlash.log.runningStep"));
        const r = await runFb(step.split(" "), confirm);
        if (r.code !== 0 || /FAIL|error/i.test(r.out + r.err)) {
          pushLog("error", t("basicFlash.error.stepFailed", { step }));
          return;
        }
      }
      pushLog("success", t("basicFlash.log.formatDone"));
      await runFb(["reboot"]);
      pushLog("success", t("basicFlash.log.rebootSent"));
    } catch (e) {
      pushLog("error", t("basicFlash.error.formatFailed", { error: userMessage((e as Error).message) }));
    } finally {
      setBusy(false);
    }
  };

  const formatDevice = () => {
    if (!toolsReady) {
      pushLog("warn", t("basicFlash.warn.noToolPath"));
      return;
    }
    setConfirmState({
      title: t("basicFlash.dialog.formatTitle"),
      description: t("basicFlash.dialog.formatDesc"),
      confirmText: "ERASE",
      confirmLabel: t("basicFlash.confirmLabel.format"),
      action: () => void runFormatDevice("ERASE"),
    });
  };

  // Erase Google lock (parity with EraseGoogleLockButton_Click: erase frp, reboot).
  const runEraseFrp = async (confirm: string) => {
    setBusy(true);
    try {
      pushLog("info", t("basicFlash.log.erasingFrp"));
      const r = await runFb(["erase", "frp"], confirm);
      if (r.code !== 0 || /FAIL|error/i.test(r.out + r.err)) {
        pushLog("error", t("basicFlash.error.frpEraseFailed"));
      } else {
        pushLog("success", t("basicFlash.log.frpDone"));
        await runFb(["reboot"]);
      }
    } catch (e) {
      pushLog("error", t("basicFlash.error.googleLockFailed", { error: userMessage((e as Error).message) }));
    } finally {
      setBusy(false);
    }
  };

  const eraseFrp = () => {
    if (!toolsReady) {
      pushLog("warn", t("basicFlash.warn.noToolPath"));
      return;
    }
    setConfirmState({
      title: t("basicFlash.dialog.frpTitle"),
      description: t("basicFlash.dialog.frpDesc"),
      confirmText: "ERASE",
      confirmLabel: t("basicFlash.confirmLabel.frp"),
      action: () => void runEraseFrp("ERASE"),
    });
  };

  // ══ Basic flash extras: partition read-back / GPT backup / Xiaomi flash / ADB maintenance ══
  const readBackPartition = async () => {
    const keys = selectedKeys === "all" ? partitions.map((p) => p.name) : [...selectedKeys];
    if (keys.length !== 1) {
      pushLog("warn", t("basicFlash.error.pickReadBackFirst"));
      return;
    }
    const partName = keys[0] as string;
    const r = await api.folderPick(t("basicFlash.pick.readBackDir"));
    if (!r?.path) return;
    setBusy(true);
    try {
      const res = await api.basicReadPartition(partName, r.path);
      if (!res.ok) {
        setBusy(false);
        pushLog("error", userMessage(res.error) || t("basicFlash.error.readBackSubmitFailed"));
      } else {
        armWatchdog();
        pushLog("info", t("basicFlash.log.readBackSubmitted", { partition: partName }));
      }
    } catch (e) {
      setBusy(false);
      pushLog("error", t("basicFlash.error.readBackFailed", { error: userMessage((e as Error).message) }));
    }
  };

  const backupGpt = async () => {
    const r = await api.folderPick(t("basicFlash.pick.gptDir"));
    if (!r?.path) return;
    setBusy(true);
    try {
      const res = await api.basicBackupGpt(r.path);
      if (!res.ok) {
        setBusy(false);
        pushLog("error", userMessage(res.error) || t("basicFlash.error.gptSubmitFailed"));
      } else {
        armWatchdog();
        pushLog("info", t("basicFlash.log.gptSubmitted"));
      }
    } catch (e) {
      setBusy(false);
      pushLog("error", t("basicFlash.error.gptBackupFailed", { error: userMessage((e as Error).message) }));
    }
  };

  const stopBasicTask = async () => {
    try {
      const res = await api.basicStop();
      if (res.ok) {
        watchdogRef.current?.clear();
        watchdogRef.current = null;
        setBusy(false);
        pushLog("warn", userMessage(res.message) || t("basicFlash.log.stopSent"));
      } else {
        pushLog("info", userMessage(res.error) || t("basicFlash.log.noActiveTask"));
      }
    } catch (e) {
      pushLog("error", t("basicFlash.error.stopFailed", { error: userMessage((e as Error).message) }));
    }
  };

  const runXiaomiFlash = async () => {
    if (!romDir) {
      pushLog("warn", t("basicFlash.error.pickRomDirFirst"));
      return;
    }
    if (!expectedProduct.trim()) {
      pushLog("warn", t("basicFlash.error.pickProductFirst"));
      return;
    }
    const clearData = wipeFlash || wipeLockBl;
    const lockBl = wipeLockBl;
    const confirmToken = buildXiaomiFlashConfirmToken(clearData, lockBl, skipArbCheck);
    // Destructive op: confirmation dialog (backend also gates confirm; relock and the ARB override use additional phrases).
    const dataMode = clearData ? t("basicFlash.dialog.dataClear") : t("basicFlash.dialog.dataKeep");
    const lockBlSuffix = lockBl ? t("basicFlash.dialog.lockBlSuffix") : "";
    setConfirmState({
      title: t("basicFlash.dialog.xiaomiTitle"),
      description:
        t("basicFlash.dialog.xiaomiDesc", { dataMode, lockBl: lockBlSuffix }) +
        (skipArbCheck ? t("basicFlash.dialog.arbSkipWarn") : ""),
      confirmText: confirmToken,
      confirmLabel: t("basicFlash.confirmLabel.xiaomiFlash"),
      action: () =>
        (async () => {
          setBusy(true);
          if (skipArbCheck) pushLog("warn", t("basicFlash.log.arbSkipped"));
          try {
            const res = await api.basicXiaomiFlash({
              dir: romDir,
              clearData,
              lockBl,
              confirm: confirmToken,
              expectedProduct: expectedProduct.trim(),
            });
            if (!res.ok) {
              setBusy(false);
              pushLog("error", userMessage(res.error) || t("basicFlash.error.xiaomiStartFailed"));
            } else {
              armWatchdog();
              const startedDataMode = clearData ? t("basicFlash.log.dataClear") : t("basicFlash.log.dataKeep");
              const startedLockBl = lockBl ? t("basicFlash.log.lockBlSuffix") : "";
              pushLog("info", t("basicFlash.log.xiaomiStarted", { dataMode: startedDataMode, lockBl: startedLockBl }));
            }
          } catch (e) {
            setBusy(false);
            pushLog("error", t("basicFlash.error.xiaomiFlashFailed", { error: userMessage((e as Error).message) }));
          }
        })(),
    });
  };

  const runFixAdb = async () => {
    try {
      const r = await api.basicFixAdb();
      pushLog(r.ok ? "success" : "error", r.out || t("basicFlash.log.adbRestarted"));
    } catch (e) {
      pushLog("error", t("basicFlash.error.adbFixFailed", { error: userMessage((e as Error).message) }));
    }
  };

  const runForceUsb = async (confirm: string) => {
    try {
      const r = await api.basicForceUsbSettings(confirm);
      pushLog(r.ok ? "success" : "error", r.out || t("basicFlash.log.usbSettingsDone"));
    } catch (e) {
      pushLog("error", t("basicFlash.error.forceUsbFailed", { error: userMessage((e as Error).message) }));
    }
  };

  const openForceUsb = () => {
    setConfirmState({
      title: t("basicFlash.dialog.forceUsbTitle"),
      description: t("basicFlash.dialog.forceUsbDesc"),
      confirmText: "BASIC-USB-CONFIG",
      confirmLabel: t("common.confirm"),
      action: () => void runForceUsb("BASIC-USB-CONFIG"),
    });
  };

  const runReadDdr = async () => {
    try {
      const r = await api.basicReadDdr();
      pushLog(r.ok ? "success" : "warn", r.out || t("basicFlash.log.noDdr"));
    } catch (e) {
      pushLog("error", t("basicFlash.error.ddrReadFailed", { error: userMessage((e as Error).message) }));
    }
  };

  const runSwitchMtp = async (confirm: string) => {
    try {
      const r = await api.basicSwitchMtp(confirm);
      pushLog(r.ok ? "success" : "error", r.out || t("basicFlash.log.mtpSwitched"));
    } catch (e) {
      pushLog("error", t("basicFlash.error.mtpSwitchFailed", { error: userMessage((e as Error).message) }));
    }
  };

  const openSwitchMtp = () => {
    setConfirmState({
      title: t("basicFlash.dialog.mtpTitle"),
      description: t("basicFlash.dialog.mtpDesc"),
      confirmText: "BASIC-USB-CONFIG",
      confirmLabel: t("basicFlash.confirmLabel.switchMtp"),
      action: () => void runSwitchMtp("BASIC-USB-CONFIG"),
    });
  };

  // ══ Force-enable modem debug port ══
  const runEnableDiagPort = async (confirm: string) => {
    pushLog("info", t("basicFlash.log.enablingDiag"));
    try {
      const r = await api.basicEnableDiagPort(confirm);
      pushLog(r.ok ? "success" : "error", r.out || t("basicFlash.log.diagDone"));
    } catch (e) {
      pushLog("error", t("basicFlash.error.diagFailed", { error: userMessage((e as Error).message) }));
    }
  };

  const openEnableDiagPort = () => {
    setConfirmState({
      title: t("basicFlash.dialog.diagTitle"),
      description: t("basicFlash.dialog.diagDesc"),
      confirmText: "BASIC-USB-CONFIG",
      confirmLabel: t("basicFlash.confirmLabel.enableDiag"),
      action: () => void runEnableDiagPort("BASIC-USB-CONFIG"),
    });
  };

  const filtered = partitions.filter((p) =>
    p.name.toLowerCase().includes(search.toLowerCase())
  );

  return (
    <div className="mx-auto max-w-[1400px] px-6 py-6">
      {/* Header */}
      <div className="mb-4 flex flex-wrap items-start justify-between gap-3">
        <div>
          <h1 className="page-title">{t("nav.basicFlash")}</h1>
          <p className="page-subtitle">{t("basicFlash.subtitle")}</p>
        </div>
        <div className="flex flex-wrap items-center justify-end gap-2">
          <Chip color={fbSerial ? "success" : "default"} variant="soft" size="md">
            {t("basicFlash.chip.fastboot", { serial: fbSerial ?? t("basicFlash.chip.notDetected") })}
          </Chip>
          <Chip color={toolsReady ? "success" : "warning"} variant="soft" size="md">
            {toolsReady ? t("basicFlash.chip.toolsReady") : t("basicFlash.chip.toolsNotReady")}
          </Chip>
          <Button variant="primary" size="md" onPress={detectFastboot} isDisabled={detecting}>
            <RefreshCw size={15} className={detecting ? "animate-spin" : ""} />
            {t("basicFlash.button.detect")}
          </Button>
        </div>
      </div>

      <ToolInstallNotice
        tool="fastboot"
        status={fastbootStatus}
        onInstalled={loadToolStatus}
        onLog={pushLog}
        className="mb-4"
      />

      <div className="grid grid-cols-1 items-start gap-3 min-[1120px]:grid-cols-[minmax(0,1fr)_320px]">
        {/* Main column: core flash + partition table */}
        <div className="flex min-w-0 flex-col gap-3">
          {/* Standard image flash (core card) */}
          <Card>
            <Card.Header>
              <h2 className="card__title flex items-center gap-2 text-[15px]">
                <Zap size={16} className="text-accent" /> {t("basicFlash.card.standardFlash")}
              </h2>
            </Card.Header>
            <Card.Content className="flex flex-col gap-3">
              <div className="flex flex-wrap gap-1.5">
                {FLASH_PARTITIONS.map((p) => (
                  <Button
                    key={p}
                    variant="ghost"
                    size="sm"
                    onPress={() => setPartChoice(p)}
                    className={`h-8 rounded-xl border px-3 text-[12.5px] ${
                      partChoice === p
                        ? "border-accent bg-accent/10 font-medium text-accent"
                        : "border-foreground/15 text-foreground/60 hover:border-accent/40"
                    }`}
                  >
                    {p}
                  </Button>
                ))}
              </div>
              <div>
                <Label>{t("basicFlash.label.image")}</Label>
                <div className="mt-1.5 flex gap-2">
                  <TextField value={imageFile} onChange={setImageFile} isReadOnly className="flex-1">
                    <Input placeholder={t("basicFlash.placeholder.image")} />
                  </TextField>
                  <Button variant="secondary" size="md" onPress={pickImage}>
                    <FolderOpen size={14} />
                    {t("basicFlash.button.browse")}
                  </Button>
                </div>
              </div>
              <div className="flex items-center gap-5 text-[12.5px] text-foreground/70">
                <CheckboxOption isSelected={autoReboot} onChange={setAutoReboot} className="text-[12.5px] text-foreground/70">{t("basicFlash.checkbox.autoReboot")}</CheckboxOption>
                <CheckboxOption isSelected={waitFb} onChange={setWaitFb} className="text-[12.5px] text-foreground/70">{t("basicFlash.checkbox.waitFb")}</CheckboxOption>
              </div>
              <Button variant="primary" size="md" fullWidth onPress={flashImage} isPending={busy} isDisabled={!imageFile || busy}>
                {({ isPending }) => (
                  <>
                    {isPending ? <Spinner color="current" size="sm" /> : <Upload size={16} />}
                    {isPending ? t("basicFlash.button.flashing") : t("basicFlash.button.flashStart")}
                  </>
                )}
              </Button>
            </Card.Content>
          </Card>

          {/* Partition table */}
          <Card className="flex min-h-0 min-w-0 flex-1 flex-col">
            <Card.Header className="flex flex-wrap items-center justify-between gap-2">
              <h2 className="card__title flex shrink-0 items-center gap-2 whitespace-nowrap text-[15px]">
                <Database size={16} className="text-accent" /> {t("basicFlash.card.partitionTable")}
              </h2>
              <div className="flex flex-wrap items-center gap-2">
                <div className="w-44 min-w-[140px] max-w-full"><SearchField value={search} onChange={setSearch} className="w-full"><SearchField.Group><SearchField.Input placeholder={t("basicFlash.placeholder.searchPart")} /><SearchField.ClearButton /></SearchField.Group></SearchField></div>
                <Button variant="secondary" size="sm" className="shrink-0 whitespace-nowrap" onPress={readTable} isDisabled={busy}>
                  <Cpu size={13} />
                  {t("basicFlash.button.readTable")}
                </Button>
              </div>
            </Card.Header>
            <Card.Content className="min-h-0 flex-1 overflow-auto">
              {filtered.length === 0 ? (
                <PageEmpty
                  icon={<Database size={22} />}
                  title={partitions.length === 0 ? t("basicFlash.empty.noPartitions") : t("basicFlash.empty.noMatch")}
                  hint={
                    partitions.length === 0
                      ? t("basicFlash.empty.hintPick")
                      : t("basicFlash.empty.hintRetry")
                  }
                />
              ) : (
                <Table>
                  <Table.ScrollContainer>
                    <Table.Content
                      aria-label={t("basicFlash.card.partitionTable")}
                      className="text-[12.5px]"
                      selectionMode="multiple"
                      selectedKeys={selectedKeys}
                      onSelectionChange={handleSelectionChange}
                    >
                      <Table.Header>
                        <Table.Column className="w-10 pe-0">
                          <SelectionCheckbox label={t("basicFlash.table.selectAll")} />
                        </Table.Column>
                        <Table.Column isRowHeader>{t("basicFlash.table.name")}</Table.Column>
                        <Table.Column>{t("basicFlash.table.type")}</Table.Column>
                        <Table.Column>{t("basicFlash.table.size")}</Table.Column>
                        <Table.Column>{t("basicFlash.table.file")}</Table.Column>
                        <Table.Column>{t("basicFlash.table.action")}</Table.Column>
                      </Table.Header>
                      <Table.Body>
                        {filtered.map((p) => (
                          <Table.Row key={p.name} id={p.name}>
                            <Table.Cell className="pe-0">
                              <SelectionCheckbox label={t("basicFlash.row.selectAria", { name: p.name })} variant="secondary" />
                            </Table.Cell>
                            <Table.Cell className="font-medium">{p.name}</Table.Cell>
                            <Table.Cell className="text-foreground/60">{p.type}</Table.Cell>
                            <Table.Cell className="text-foreground/60">{p.size}</Table.Cell>
                            <Table.Cell className="max-w-44 truncate text-foreground/60">{p.file || "-"}</Table.Cell>
                            <Table.Cell>
                              <Button variant="ghost" size="sm" onPress={() => pickPartImage(p.name)}>
                                <FolderOpen size={13} />
                                {t("basicFlash.button.bind")}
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
              <Button variant="primary" size="md" onPress={writeSelected} isDisabled={busy}>
                <Upload size={13} />
                {t("basicFlash.button.writeSelected")}
              </Button>
              <Button
                variant="tertiary"
                size="md"
                onPress={readBackPartition}
                isDisabled={busy}
              >
                <Square size={13} />
                {t("basicFlash.button.readBack")}
              </Button>
              <Button
                variant="tertiary"
                size="md"
                onPress={backupGpt}
                isDisabled={busy}
              >
                <Database size={13} />
                {t("basicFlash.button.backupGpt")}
              </Button>
              <div className="ml-auto flex items-center gap-2">
                <Button variant="danger" size="md" onPress={eraseSelected} isDisabled={busy}>
                  <Eraser size={13} />
                  {t("basicFlash.button.eraseSelected")}
                </Button>
                <Button
                  variant="tertiary"
                  size="md"
                  onPress={stopBasicTask}
                >
                  <Square size={13} />
                  {t("basicFlash.button.stop")}
                </Button>
              </div>
            </Card.Footer>
          </Card>
        </div>

        {/* 320px side column: config */}
        <div className="flex flex-col gap-3">
          {/* Bootloader actions (commands clickable one by one) */}
          <Card>
            <Card.Header>
              <h2 className="card__title flex items-center gap-2 text-[15px]">
                <Lock size={16} className="text-accent" /> {t("basicFlash.card.bootloader")}
              </h2>
            </Card.Header>
            <Card.Content className="flex flex-col gap-2">
              <p className="text-[12px] text-foreground/50">{t("basicFlash.card.bootloaderHint")}</p>
              {BL_COMMANDS.map((c) => (
                <Button
                  key={c}
                  variant="outline"
                  size="sm"
                  className="w-full justify-start font-mono text-[12px]"
                  onPress={() => runBlCommand(c)}
                  isDisabled={busy}
                >
                  <Lock size={13} />
                  {c}
                </Button>
              ))}
            </Card.Content>
          </Card>

          {/* Official Xiaomi flash */}
          <Card>
            <Card.Header>
              <h2 className="card__title flex items-center gap-2 text-[15px]">
                <HardDrive size={16} className="text-accent" /> {t("basicFlash.card.xiaomi")}
              </h2>
            </Card.Header>
            <Card.Content className="flex flex-col gap-3">
              <div>
                <Label>{t("basicFlash.label.romDir")}</Label>
                <div className="mt-1.5 flex gap-2">
                  <TextField value={romDir} onChange={setRomDir} isReadOnly className="flex-1">
                    <Input placeholder={t("basicFlash.placeholder.romDir")} />
                  </TextField>
                  <Button
                    variant="secondary"
                    size="sm"
                    onPress={async () => {
                      const r = await api.folderPick(t("basicFlash.pick.romDir"));
                      if (r?.path) setRomDir(r.path);
                    }}
                  >
                    <FolderOpen size={13} />
                    {t("basicFlash.button.browse")}
                  </Button>
                </div>
              </div>
              <div>
                <Label>{t("basicFlash.label.product")}</Label>
                <TextField
                  value={expectedProduct}
                  onChange={setExpectedProduct}
                  className="mt-1.5"
                >
                  <Input placeholder={t("basicFlash.placeholder.productExample")} />
                </TextField>
              </div>
              <div className="flex flex-col gap-1.5 text-[12.5px] text-foreground/70">
                <RadioGroup
                  value={wipeLockBl ? "lock" : keepData ? "keep" : "wipe"}
                  onChange={(mode) => {
                    setWipeFlash(mode === "wipe");
                    setKeepData(mode === "keep");
                    setWipeLockBl(mode === "lock");
                  }}
                  orientation="vertical"
                >
                  <RadioOption value="wipe">{t("basicFlash.radio.wipe")}</RadioOption>
                  <RadioOption value="keep">{t("basicFlash.radio.keep")}</RadioOption>
                  <RadioOption value="lock">{t("basicFlash.radio.lockBl")}</RadioOption>
                </RadioGroup>
              </div>
              <div className="flex flex-col gap-1.5">
                <CheckboxOption isSelected={skipArbCheck} onChange={setSkipArbCheck} className="text-[12.5px] text-foreground/70">
                  {t("basicFlash.checkbox.skipArb")}
                </CheckboxOption>
                <p className="text-[12px] text-foreground/50">
                  {t("basicFlash.hint.skipArb")}
                </p>
              </div>
              <Button
                variant="primary"
                size="sm"
                onPress={runXiaomiFlash}
                isDisabled={busy || !romDir}
              >
                <HardDrive size={14} />
                {t("basicFlash.confirmLabel.xiaomiFlash")}
              </Button>
            </Card.Content>
          </Card>

          {/* Extras */}
          <Accordion defaultExpandedKeys={["ext"]} className="rounded-2xl border border-foreground/10 bg-surface">
            <Accordion.Item key="ext">
              <Accordion.Heading>
                <Accordion.Trigger>
                  <span className="flex items-center gap-2 text-[15px]">
                    <Wrench size={16} className="text-accent" /> {t("basicFlash.card.extras")}
                  </span>
                  <Accordion.Indicator>
                    <ChevronDown size={16} />
                  </Accordion.Indicator>
                </Accordion.Trigger>
              </Accordion.Heading>
              <Accordion.Panel>
                <Accordion.Body>
                  <div className="grid grid-cols-2 gap-2 pt-1">
                    <Button variant="secondary" size="sm" className="h-auto min-w-0 whitespace-normal py-1.5 leading-snug" onPress={formatDevice} isDisabled={busy}>
                      <Eraser size={13} />
                      {t("basicFlash.button.formatDevice")}
                    </Button>
                    <Button variant="secondary" size="sm" className="h-auto min-w-0 whitespace-normal py-1.5 leading-snug" onPress={eraseFrp} isDisabled={busy}>
                      <Trash2 size={13} />
                      {t("basicFlash.button.eraseFrp")}
                    </Button>
                    <Button
                      variant="tertiary"
                      size="sm"
                      className="h-auto min-w-0 whitespace-normal py-1.5 leading-snug"
                      onPress={runFixAdb}
                    >
                      <CircleDashed size={13} />
                      {t("basicFlash.button.fixAdb")}
                    </Button>
                    <Button
                      variant="tertiary"
                      size="sm"
                      className="h-auto min-w-0 whitespace-normal py-1.5 leading-snug"
                      onPress={openForceUsb}
                    >
                      <CircleDashed size={13} />
                      {t("basicFlash.button.forceUsb")}
                    </Button>
                    <Button
                      variant="tertiary"
                      size="sm"
                      className="h-auto min-w-0 whitespace-normal py-1.5 leading-snug"
                      onPress={runReadDdr}
                    >
                      <CircleDashed size={13} />
                      {t("basicFlash.button.readDdr")}
                    </Button>
                    <Button
                      variant="tertiary"
                      size="sm"
                      className="h-auto min-w-0 whitespace-normal py-1.5 leading-snug"
                      onPress={openSwitchMtp}
                    >
                      <CircleDashed size={13} />
                      {t("basicFlash.button.switchMtp")}
                    </Button>
                    <Button
                      variant="tertiary"
                      size="sm"
                      className="h-auto min-w-0 whitespace-normal py-1.5 leading-snug"
                      onPress={openEnableDiagPort}
                    >
                      <CircleDashed size={13} />
                      {t("basicFlash.dialog.diagTitle")}
                    </Button>
                  </div>
                </Accordion.Body>
              </Accordion.Panel>
            </Accordion.Item>
          </Accordion>
        </div>
      </div>

      {/* Bottom full-width log bar */}
      <div className="mt-3 shrink-0 rounded-2xl border border-foreground/10 bg-foreground/[0.03]">
        <div className="flex items-center gap-3 border-b border-foreground/10 px-4 py-2">
          <FileText size={15} className="text-accent" />
          <span className="text-[13px] font-medium">{t("basicFlash.log.title")}</span>
          <div className="flex-1 px-2">
            <ProgressBar value={progress} color={progress >= 100 ? "success" : "accent"} size="md" />
          </div>
          <span className="text-[12px] font-medium text-foreground/55">
            {busy ? t("basicFlash.status.busy") : progress >= 100 ? t("basicFlash.status.done") : t("basicFlash.status.idle")}
          </span>
          <Tooltip delay={0}><Button variant="ghost" size="sm" isIconOnly onPress={() => clearLogs()} aria-label={t("basicFlash.log.clearAria")}>
            <Trash2 size={14} />
          </Button><Tooltip.Content><p>{t("basicFlash.log.clearTooltip")}</p></Tooltip.Content></Tooltip>
        </div>
        <div
          ref={logRef}
          className="mono-log min-h-24 max-h-48 overflow-y-auto p-3 text-[11.5px] leading-relaxed"
        >
          {logs.length === 0 ? (
            <PageEmpty title={t("basicFlash.log.emptyTitle")} hint={t("basicFlash.log.emptyHint")} />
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
