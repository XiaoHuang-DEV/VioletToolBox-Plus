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
import { clampPercent } from "../lib/percent";
import { startDoneWatchdog, DONE_TIMEOUT_MESSAGE, type DoneWatchdog } from "../lib/awaitDone";
import { buildXiaomiFlashConfirmToken } from "../lib/xiaomiFlash";
import ConfirmDialog, { ConfirmSpec } from "../components/ConfirmDialog";

interface LogLine {
  level: "info" | "success" | "warn" | "error";
  text: string;
  ts: number;
}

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

const BL_COMMANDS = [
  "fastboot flashing unlock",
  "fastboot oem unlock",
  "fastboot flashing lock",
  "fastboot oem lock",
];

const sleep = (ms: number) => new Promise((r) => setTimeout(r, ms));

export default function BasicFlash() {
  const [tools, setTools] = useState<ToolPaths | null>(null);
  const [toolsReady, setToolsReady] = useState(false);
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
  const [logs, setLogs] = useState<LogLine[]>([]);
  const logRef = useRef<HTMLDivElement>(null);
  const watchdogRef = useRef<DoneWatchdog | null>(null);

  const pushLog = useCallback((level: LogLine["level"], text: string) => {
    setLogs((l) => [...l.slice(-499), { level, text, ts: Date.now() }]);
  }, []);

  const onWatchdogTimeout = useCallback(() => {
    watchdogRef.current = null;
    setBusy(false);
    pushLog("warn", DONE_TIMEOUT_MESSAGE);
    void api.basicStop().catch(() => undefined);
  }, [pushLog, setBusy]);

  const armWatchdog = useCallback(() => {
    watchdogRef.current?.clear();
    watchdogRef.current = startDoneWatchdog("default", onWatchdogTimeout);
  }, [onWatchdogTimeout]);

  const bumpWatchdog = useCallback(() => {
    if (!watchdogRef.current) return;
    watchdogRef.current.clear();
    watchdogRef.current = startDoneWatchdog("default", onWatchdogTimeout);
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
        if (!e?.channel || e?.channel === "fastboot" || e?.channel === "main") {
          pushLog((e?.level as LogLine["level"]) || "info", e?.message || "");
        }
      }
      if (ev.method === "progress") {
        const p = ev.args as { percent?: number } | null | undefined;
        if (typeof p?.percent === "number") setProgress(clampPercent(p.percent));
        bumpWatchdog();
      }
      if (ev.method === "basic.done") {
        const e = ev.args as { ok?: boolean; subOperation?: string; error?: string } | null | undefined;
        if (e?.subOperation === "xiaomi-flash") {
          watchdogRef.current?.clear();
          watchdogRef.current = null;
          setBusy(false);
          pushLog(e.ok ? "success" : "error",
            e.ok ? "小米官方线刷完成" : `小米官方线刷失败：${e.error || "未知错误"}`);
        }
      }
    });
  }, [pushLog, bumpWatchdog]);

  // Resolve tool paths (the shared entry per spec section 4).
  useEffect(() => {
    (async () => {
      try {
        const t = await api.toolPaths();
        if (t?.fastboot) {
          setTools(t);
          setToolsReady(true);
          const shortPath = t.fastboot.split(/[\\/]/).slice(-2).join("/");
          pushLog("success", `工具路径已就绪：${shortPath}`);
        } else {
          setToolsReady(false);
          pushLog("warn", "tool.paths 返回为空：未找到 fastboot.exe");
        }
      } catch (e) {
        setToolsReady(false);
        pushLog("error", `tool.paths 调用失败：${(e as Error).message}`);
      }
    })();
  }, [pushLog]);

  const runFb = useCallback(
    async (args: string[], confirm?: string) => {
      if (!tools?.fastboot) throw new Error("fastboot 路径不可用");
      return api.exec(tools.fastboot, args, confirm);
    },
    [tools]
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
      pushLog("warn", "未获取到 fastboot.exe 路径");
      return;
    }
    setDetecting(true);
    pushLog("info", "正在检测 Fastboot 设备...");
    try {
      const r = await runFb(["devices"]);
      const serials = parseSerials(r.out);
      if (serials.length > 0) {
        setFbSerial(serials[0]);
        pushLog("success", `已连接 Fastboot 设备：${serials[0]}`);
      } else {
        setFbSerial(null);
        pushLog("warn", "未检测到 Fastboot 设备，请确认设备已进入 Fastboot 模式");
      }
    } catch (e) {
      pushLog("error", `检测失败：${(e as Error).message}`);
    }
    setDetecting(false);
  };

  // Wait for a fastboot device (up to 60 seconds).
  const waitForDevice = async (): Promise<string | null> => {
    if (!waitFb) {
      if (fbSerial) return fbSerial;
      pushLog("error", "请先检测到 Fastboot 设备，或勾选「等待FB设备」");
      return null;
    }
    pushLog("info", "等待 Fastboot 设备...最长 60 秒");
    for (let i = 0; i < 60; i++) {
      try {
        const r = await runFb(["devices"]);
        const serials = parseSerials(r.out);
        if (serials.length > 0) {
          setFbSerial(serials[0]);
          pushLog("success", `已连接 ${serials[0]} | 用时 ${i + 1} 秒`);
          await sleep(3000); // Wait for the connection to settle.
          return serials[0];
        }
      } catch {
        /* Retry */
      }
      await sleep(1000);
    }
    pushLog("error", "连接超时：60 秒内未检测到 Fastboot 设备");
    return null;
  };

  // Read the partition table (fastboot getvar all; parity with ReadPartitionTableButton_Click).
  const readTable = async () => {
    if (!toolsReady) {
      pushLog("warn", "未获取到 fastboot 工具路径");
      return;
    }
    setBusy(true);
    pushLog("info", "正在读取分区表 (getvar all)...");
    try {
      const r = await runFb(["getvar", "all"]);
      const rawOut = (r.out + r.err).trim();
      if (r.code !== 0 || /FAIL|error/i.test(rawOut)) {
        throw new Error(rawOut || `getvar all 失败（exit ${r.code}）`);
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
      pushLog("success", `读取分区表成功，共 ${filtered.length} 个分区`);
    } catch (e) {
      pushLog("error", `读取分区表失败：${(e as Error).message}`);
    }
    setBusy(false);
  };

  const pickImage = async () => {
    const r = await api.filePick("选择分区镜像", "镜像文件 (*.img;*.bin)|*.img;*.bin|所有文件 (*.*)|*.*");
    if (r?.path) {
      setImageFile(r.path);
      pushLog("info", `镜像文件：${r.path}`);
    }
  };

  // Standard image flash (parity with FlashBootButton_Click: fastboot flash <partition> <img>).
  const runFlashImage = async (confirm: string) => {
    setBusy(true);
    setProgress(0);
    try {
      const serial = await waitForDevice();
      if (!serial) return;
      pushLog("info", `开始刷入 ${partChoice} <- ${imageFile.split(/[\\/]/).pop()}`);
      const r = await runFb(["flash", partChoice, imageFile], confirm);
      const out = (r.out + r.err).trim();
      if (r.code === 0 && !/FAIL|error/i.test(out)) {
        setProgress(100);
        pushLog("success", `分区 ${partChoice} 刷入完成`);
        if (autoReboot) {
          pushLog("info", "正在重启设备...");
          await runFb(["reboot"]);
          pushLog("success", "已发送重启指令");
        }
      } else {
        pushLog("error", out || `刷入失败（exit ${r.code}）`);
      }
    } catch (e) {
      pushLog("error", `刷入失败：${(e as Error).message}`);
    } finally {
      setBusy(false);
    }
  };

  const flashImage = () => {
    if (!toolsReady) {
      pushLog("warn", "未获取到 fastboot 工具路径");
      return;
    }
    if (!imageFile) {
      pushLog("error", "请先选择镜像文件");
      return;
    }
    setConfirmState({
      title: `刷写分区 ${partChoice}`,
      description:
        `将用「${imageFile.split(/[\\/]/).pop()}」覆盖设备分区「${partChoice}」的内容。\n\n` +
        `⚠️ 镜像与分区不匹配可能导致设备无法开机；关键分区已被工具锁定拒绝写入。\n` +
        `请确认机型、镜像和分区选择无误，并已准备救砖方案。`,
      confirmText: "FLASH-BOOT",
      action: () => void runFlashImage("FLASH-BOOT"),
    });
  };

  // Bootloader unlock/relock command (parity with LockBLButton_Click; the confirmation phrase must be typed before running).
  const runBlCommandConfirmed = async (cmd: string, confirm: string) => {
    setBusy(true);
    pushLog("info", `执行指令：${cmd}`);
    try {
      const serial = await waitForDevice();
      if (!serial) return;
      const arg = cmd.replace(/^fastboot\s+/i, "");
      const r = await runFb([...arg.split(/\s+/)], confirm);
      const out = (r.out + r.err).trim();
      const ok = r.code === 0 && !/FAIL|error/i.test(out);
      pushLog(ok ? "success" : "error", out || (ok ? "指令执行完成" : `指令失败（exit ${r.code}）`));
      if (/unlock/i.test(arg)) pushLog("warn", "若设备弹出确认界面，请按音量下键选择 UNLOCK THE BOOTLOADER 后按电源键确认");
    } catch (e) {
      pushLog("error", `指令执行失败：${(e as Error).message}`);
    } finally {
      setBusy(false);
    }
  };

  const runBlCommand = (cmd: string) => {
    if (!toolsReady) {
      pushLog("warn", "未获取到 fastboot 工具路径");
      return;
    }
    const unlock = /unlock/i.test(cmd);
    const token = unlock ? "BL-UNLOCK" : "BL-LOCK";
    setConfirmState({
      title: unlock ? "解锁 Bootloader" : "回锁 Bootloader",
      description:
        `${unlock ? "解锁" : "回锁"} Bootloader 会改变设备的安全启动状态。\n\n` +
        `⚠️ 操作可能触发设备数据清除或无法开机，请确认设备已备份且电量充足。`,
      confirmText: token,
      confirmLabel: unlock ? "确认解锁" : "确认回锁",
      action: () => void runBlCommandConfirmed(cmd, token),
    });
  };

  const handleSelectionChange = (keys: Selection) => setSelectedKeys(keys);

  const pickPartImage = async (name: string) => {
    const r = await api.filePick(`选择 ${name} 分区镜像`, "镜像文件 (*.img)|*.img|所有文件 (*.*)|*.*");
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
      pushLog("info", `${name} <- ${r.path}`);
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
          pushLog("info", `正在刷入 ${p.name} ...`);
          const r = await runFb(["flash", p.name, p.file], confirm);
          const out = (r.out + r.err).trim();
          if (r.code === 0 && !/FAIL|error/i.test(out)) pushLog("success", `${p.name} 刷入完成`);
          else {
            pushLog("error", `${p.name} 刷写失败，已跳过`);
            if (out) pushLog("error", out.slice(0, 300));
          }
        } catch (e) {
          pushLog("error", `${p.name} 刷写失败：${(e as Error).message}`);
        }
      }
    } finally {
      setBusy(false);
    }
  };

  const writeSelected = () => {
    if (!toolsReady) {
      pushLog("warn", "未获取到 fastboot 工具路径");
      return;
    }
    const sel = partitions.filter((p) => selectedNames().has(p.name) && p.file);
    if (sel.length === 0) {
      pushLog("error", "请先勾选分区并绑定镜像文件");
      return;
    }
    setConfirmState({
      title: `写入 ${sel.length} 个选定分区`,
      description:
        `将依次用绑定的镜像覆盖以下分区：${sel.slice(0, 6).map((p) => p.name).join("、")}${sel.length > 6 ? " 等" : ""}。\n\n` +
        `⚠️ 任一镜像与分区不匹配都可能导致设备无法开机；关键分区会被后端拒绝。\n` +
        `请确认备份、机型和镜像版本无误。`,
      confirmText: "FLASH-BOOT",
      action: () => void runWriteSelected("FLASH-BOOT"),
    });
  };

  // Erase selected (parity with ErasePartitionButton_Click: fastboot erase, includes hard-brick warning).
  const runEraseSelected = async (confirm: string) => {
    const names = partitions.filter((p) => selectedNames().has(p.name)).map((p) => p.name);
    pushLog("warn", `即将擦除 ${names.length} 个分区：${names.slice(0, 5).join("、")}${names.length > 5 ? ` 等 ${names.length} 个` : ""}`);
    pushLog("warn", "擦除分区不等于清理设备，擦除所有分区会导致黑砖，小白请谨慎操作！");
    setBusy(true);
    try {
      for (const name of names) {
        try {
          const r = await runFb(["erase", name], confirm);
          const out = (r.out + r.err).trim();
          const ok = r.code === 0 && !/FAIL|error/i.test(out);
          pushLog(ok ? "success" : "error", `${name} 擦除${ok ? "完成" : "失败"}`);
          if (!ok && out) pushLog("error", out.slice(0, 300));
        } catch (e) {
          pushLog("error", `${name} 擦除失败：${(e as Error).message}`);
        }
      }
    } finally {
      setBusy(false);
    }
  };

  const eraseSelected = () => {
    if (!toolsReady) {
      pushLog("warn", "未获取到 fastboot 工具路径");
      return;
    }
    const names = partitions.filter((p) => selectedNames().has(p.name)).map((p) => p.name);
    if (names.length === 0) {
      pushLog("error", "请先勾选要擦除的分区");
      return;
    }
    setConfirmState({
      title: `擦除 ${names.length} 个选定分区`,
      description:
        `将清空以下分区：${names.slice(0, 6).join("、")}${names.length > 6 ? " 等" : ""}。\n\n` +
        `⚠️ 擦除不可恢复，部分分区被擦除后设备将无法开机。\n` +
        `关键/引导分区会被后端直接拒绝，请确认选择无误。`,
      confirmText: "ERASE",
      confirmLabel: "确认擦除",
      action: () => void runEraseSelected("ERASE"),
    });
  };

  // Format device (factory reset; parity with FormatDeviceButton_Click: erase metadata, erase userdata, reboot).
  const runFormatDevice = async (confirm: string) => {
    setBusy(true);
    try {
      for (const step of ["erase metadata", "erase userdata"] as const) {
        pushLog("info", `正在执行 fastboot ${step} ...`);
        const r = await runFb(step.split(" "), confirm);
        if (r.code !== 0 || /FAIL|error/i.test(r.out + r.err)) {
          pushLog("error", `${step} 失败`);
          return;
        }
      }
      pushLog("success", "数据清除完成，正在重启设备...");
      await runFb(["reboot"]);
      pushLog("success", "已发送重启指令");
    } catch (e) {
      pushLog("error", `格式化失败：${(e as Error).message}`);
    } finally {
      setBusy(false);
    }
  };

  const formatDevice = () => {
    if (!toolsReady) {
      pushLog("warn", "未获取到 fastboot 工具路径");
      return;
    }
    setConfirmState({
      title: "清除设备数据（双清）",
      description:
        "将依次擦除 metadata 与 userdata 分区，并重启设备。\n\n" +
        "⚠️ 设备上的全部用户数据将被抹除且不可恢复，请先完成备份。",
      confirmText: "ERASE",
      confirmLabel: "确认清除数据",
      action: () => void runFormatDevice("ERASE"),
    });
  };

  // Erase Google lock (parity with EraseGoogleLockButton_Click: erase frp, reboot).
  const runEraseFrp = async (confirm: string) => {
    setBusy(true);
    try {
      pushLog("info", "正在擦除 FRP 分区...");
      const r = await runFb(["erase", "frp"], confirm);
      if (r.code !== 0 || /FAIL|error/i.test(r.out + r.err)) {
        pushLog("error", "FRP 分区擦除失败");
      } else {
        pushLog("success", "FRP 擦除完成，正在重启设备...");
        await runFb(["reboot"]);
      }
    } catch (e) {
      pushLog("error", `擦除谷歌锁失败：${(e as Error).message}`);
    } finally {
      setBusy(false);
    }
  };

  const eraseFrp = () => {
    if (!toolsReady) {
      pushLog("warn", "未获取到 fastboot 工具路径");
      return;
    }
    setConfirmState({
      title: "擦除 FRP 分区",
      description:
        "将擦除设备的 FRP（恢复出厂保护）分区，并重启设备。\n\n" +
        "⚠️ 该操作通常用于移除谷歌锁，但会改变设备安全状态，请确认设备归属和授权情况。",
      confirmText: "ERASE",
      confirmLabel: "确认擦除 FRP",
      action: () => void runEraseFrp("ERASE"),
    });
  };

  // ══ Basic flash extras: partition read-back / GPT backup / Xiaomi flash / ADB maintenance ══
  const readBackPartition = async () => {
    const keys = selectedKeys === "all" ? partitions.map((p) => p.name) : [...selectedKeys];
    if (keys.length === 0) {
      pushLog("warn", "请先在分区表中选中要回读的分区");
      return;
    }
    const partName = keys[0] as string;
    const r = await api.folderPick("选择回读镜像保存目录");
    if (!r?.path) return;
    try {
      const res = await api.basicReadPartition(partName, r.path);
      if (!res.ok) pushLog("error", res.error || "回读提交失败");
      else pushLog("info", `已提交回读 ${partName} -> ${r.path}（进度见日志）`);
    } catch (e) {
      pushLog("error", `回读失败：${(e as Error).message}`);
    }
  };

  const backupGpt = async () => {
    const r = await api.folderPick("选择 GPT 备份保存目录");
    if (!r?.path) return;
    try {
      const res = await api.basicBackupGpt(r.path);
      if (!res.ok) pushLog("error", res.error || "备份提交失败");
      else pushLog("info", `已提交 GPT 备份 -> ${r.path}/gpt.bin（回退时另含 gpt_backup.bin，进度见日志）`);
    } catch (e) {
      pushLog("error", `备份 GPT 失败：${(e as Error).message}`);
    }
  };

  const stopBasicTask = async () => {
    try {
      const res = await api.basicStop();
      if (res.ok) {
        setBusy(false);
        pushLog("warn", res.message || "已发送停止信号");
      } else {
        pushLog("info", res.error || "没有正在执行的基础任务");
      }
    } catch (e) {
      pushLog("error", `停止失败：${(e as Error).message}`);
    }
  };

  const runXiaomiFlash = async () => {
    if (!romDir) {
      pushLog("warn", "请先选择刷机包目录");
      return;
    }
    if (!expectedProduct.trim()) {
      pushLog("warn", "请填写期望机型代号，防止刷错机型");
      return;
    }
    const clearData = wipeFlash || wipeLockBl;
    const lockBl = wipeLockBl;
    const confirmToken = buildXiaomiFlashConfirmToken(clearData, lockBl, skipArbCheck);
    // Destructive op: confirmation dialog (backend also gates confirm; relock and the ARB override use additional phrases).
    setConfirmState({
      title: "小米官方线刷",
      description:
        `将向设备刷写刷机包目录下的全部镜像（${clearData ? "并清除数据" : "保留数据"}${lockBl ? "，回锁 Bootloader" : ""}）。\n\n` +
        `⚠️ 整机线刷覆盖关键分区，刷机包与机型不匹配可能导致设备无法开机；\n刷写过程中请勿断开数据线/断电。` +
        (skipArbCheck
          ? "\n⚠️ 已勾选跳过 anti-rollback 版本核对：将绕过 ARB 降级保护，属人工担责的救砖操作。"
          : ""),
      confirmText: confirmToken,
      confirmLabel: "开始线刷",
      action: () =>
        (async () => {
          setBusy(true);
          if (skipArbCheck) pushLog("warn", "已人工确认跳过 ARB 核对");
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
              pushLog("error", res.error || "线刷启动失败");
            } else {
              armWatchdog();
              pushLog("info", `小米官方线刷已启动（${clearData ? "清除数据" : "保留数据"}${lockBl ? "+回锁BL" : ""}），最终结果以「线刷完成」事件为准`);
            }
          } catch (e) {
            setBusy(false);
            pushLog("error", `线刷失败：${(e as Error).message}`);
          }
        })(),
    });
  };

  const runFixAdb = async () => {
    try {
      const r = await api.basicFixAdb();
      pushLog(r.ok ? "success" : "error", r.out || "ADB 服务已重启");
    } catch (e) {
      pushLog("error", `修复 ADB 失败：${(e as Error).message}`);
    }
  };

  const runForceUsb = async (confirm: string) => {
    try {
      const r = await api.basicForceUsbSettings(confirm);
      pushLog(r.ok ? "success" : "error", r.out || "USB 安全设置命令已执行");
    } catch (e) {
      pushLog("error", `强开小米 USB 失败：${(e as Error).message}`);
    }
  };

  const openForceUsb = () => {
    setConfirmState({
      title: "强开小米 USB 调试设置",
      description:
        "将在已授权 ADB 设备上执行 root 级写入：开启「开发选项」、关闭「USB 小米调试」，" +
        "并把持久 USB 配置切换为 MTP+ADB。\n\n" +
        "⚠️ 该操作会改写设备的 USB 与全局调试配置，写入项在重启后仍可能保留；请确认设备归属与授权。",
      confirmText: "BASIC-USB-CONFIG",
      confirmLabel: "确认执行",
      action: () => void runForceUsb("BASIC-USB-CONFIG"),
    });
  };

  const runReadDdr = async () => {
    try {
      const r = await api.basicReadDdr();
      pushLog(r.ok ? "success" : "warn", r.out || "未读取到 DDR 信息");
    } catch (e) {
      pushLog("error", `读取 DDR 失败：${(e as Error).message}`);
    }
  };

  const runSwitchMtp = async (confirm: string) => {
    try {
      const r = await api.basicSwitchMtp(confirm);
      pushLog(r.ok ? "success" : "error", r.out || "已切换 MTP+ADB");
    } catch (e) {
      pushLog("error", `切换文件传输失败：${(e as Error).message}`);
    }
  };

  const openSwitchMtp = () => {
    setConfirmState({
      title: "切换为 MTP 文件传输",
      description:
        "将在已授权 ADB 设备上写入持久 USB 配置（setprop persist.sys.usb.config mtp,adb），" +
        "把设备 USB 模式切换为 MTP+ADB。\n\n" +
        "⚠️ 该操作会改写设备持久 USB 配置，部分机型切换后需要重新插拔数据线生效。",
      confirmText: "BASIC-USB-CONFIG",
      confirmLabel: "确认切换",
      action: () => void runSwitchMtp("BASIC-USB-CONFIG"),
    });
  };

  // ══ Force-enable modem debug port ══
  const runEnableDiagPort = async (confirm: string) => {
    pushLog("info", "正在强开基带调试端口（需要 root 权限）...");
    try {
      const r = await api.basicEnableDiagPort(confirm);
      pushLog(r.ok ? "success" : "error", r.out || "命令已执行，重插 USB 后生效");
    } catch (e) {
      pushLog("error", `强开基带调试端口失败：${(e as Error).message}`);
    }
  };

  const openEnableDiagPort = () => {
    setConfirmState({
      title: "强开基带调试端口",
      description:
        "将在已授权且可 root 的设备上写入基带 USB 配置（sys / persist.sys / persist.vendor.usb.config = diag,adb），" +
        "打开基带诊断（diag）调试端口。\n\n" +
        "⚠️ 该操作会改写设备 USB 与基带调试配置；调试端口属于敏感入口，请确认设备归属与用途。切换后需重插 USB 生效。",
      confirmText: "BASIC-USB-CONFIG",
      confirmLabel: "确认开启",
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
          <h1 className="page-title">基本刷入</h1>
          <p className="page-subtitle">分区镜像刷入与 Bootloader 操作</p>
        </div>
        <div className="flex flex-wrap items-center justify-end gap-2">
          <Chip color={fbSerial ? "success" : "default"} variant="soft" size="md">
            Fastboot：{fbSerial ?? "未检测到"}
          </Chip>
          <Chip color={toolsReady ? "success" : "warning"} variant="soft" size="md">
            工具路径：{toolsReady ? "已就绪" : "未就绪"}
          </Chip>
          <Button variant="primary" size="md" onPress={detectFastboot} isDisabled={detecting}>
            <RefreshCw size={15} className={detecting ? "animate-spin" : ""} />
            检测设备
          </Button>
        </div>
      </div>

      <div className="grid grid-cols-[minmax(0,1fr)_320px] items-start gap-3">
        {/* Main column: core flash + partition table */}
        <div className="flex min-w-0 flex-col gap-3">
          {/* Standard image flash (core card) */}
          <Card>
            <Card.Header>
              <h2 className="card__title flex items-center gap-2 text-[15px]">
                <Zap size={16} className="text-accent" /> 常规镜像刷入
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
                <Label>镜像文件</Label>
                <div className="mt-1.5 flex gap-2">
                  <TextField value={imageFile} onChange={setImageFile} isReadOnly className="flex-1">
                    <Input placeholder="请选择需要刷入的文件..." />
                  </TextField>
                  <Button variant="secondary" size="md" onPress={pickImage}>
                    <FolderOpen size={14} />
                    浏览
                  </Button>
                </div>
              </div>
              <div className="flex items-center gap-5 text-[12.5px] text-foreground/70">
                <CheckboxOption isSelected={autoReboot} onChange={setAutoReboot} className="text-[12.5px] text-foreground/70">自动重启</CheckboxOption>
                <CheckboxOption isSelected={waitFb} onChange={setWaitFb} className="text-[12.5px] text-foreground/70">等待FB设备(60s)</CheckboxOption>
              </div>
              <Button variant="primary" size="md" fullWidth onPress={flashImage} isPending={busy} isDisabled={!imageFile || busy}>
                {({ isPending }) => (
                  <>
                    {isPending ? <Spinner color="current" size="sm" /> : <Upload size={16} />}
                    {isPending ? "刷入中…" : "开始刷入"}
                  </>
                )}
              </Button>
            </Card.Content>
          </Card>

          {/* Partition table */}
          <Card className="flex min-h-0 min-w-0 flex-1 flex-col">
            <Card.Header className="flex items-center justify-between gap-2">
              <h2 className="card__title flex items-center gap-2 text-[15px]">
                <Database size={16} className="text-accent" /> 分区表
              </h2>
              <div className="flex items-center gap-2">
                <div className="w-44"><SearchField value={search} onChange={setSearch} className="w-full"><SearchField.Group><SearchField.Input placeholder="搜索分区名称" /><SearchField.ClearButton /></SearchField.Group></SearchField></div>
                <Button variant="secondary" size="sm" onPress={readTable} isDisabled={busy}>
                  <Cpu size={13} />
                  读分区表[FB]
                </Button>
              </div>
            </Card.Header>
            <Card.Content className="min-h-0 flex-1 overflow-auto">
              {filtered.length === 0 ? (
                <PageEmpty
                  icon={<Database size={22} />}
                  title={partitions.length === 0 ? "未读取到分区" : "无匹配分区"}
                  hint={
                    partitions.length === 0
                      ? "连接 Fastboot 设备后点击「读分区表[FB]」"
                      : "换个关键词试试"
                  }
                />
              ) : (
                <Table>
                  <Table.ScrollContainer>
                    <Table.Content
                      aria-label="分区表"
                      className="text-[12.5px]"
                      selectionMode="multiple"
                      selectedKeys={selectedKeys}
                      onSelectionChange={handleSelectionChange}
                    >
                      <Table.Header>
                        <Table.Column className="w-10 pe-0">
                          <SelectionCheckbox label="全选" />
                        </Table.Column>
                        <Table.Column isRowHeader>分区名称</Table.Column>
                        <Table.Column>类型</Table.Column>
                        <Table.Column>大小</Table.Column>
                        <Table.Column>镜像文件</Table.Column>
                        <Table.Column>操作</Table.Column>
                      </Table.Header>
                      <Table.Body>
                        {filtered.map((p) => (
                          <Table.Row key={p.name} id={p.name}>
                            <Table.Cell className="pe-0">
                              <SelectionCheckbox label={`选择 ${p.name}`} variant="secondary" />
                            </Table.Cell>
                            <Table.Cell className="font-medium">{p.name}</Table.Cell>
                            <Table.Cell className="text-foreground/60">{p.type}</Table.Cell>
                            <Table.Cell className="text-foreground/60">{p.size}</Table.Cell>
                            <Table.Cell className="max-w-44 truncate text-foreground/60">{p.file || "-"}</Table.Cell>
                            <Table.Cell>
                              <Button variant="ghost" size="sm" onPress={() => pickPartImage(p.name)}>
                                <FolderOpen size={13} />
                                绑定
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
                写入选定
              </Button>
              <Button
                variant="tertiary"
                size="md"
                onPress={readBackPartition}
                isDisabled={busy}
              >
                <Square size={13} />
                回读分区
              </Button>
              <Button
                variant="tertiary"
                size="md"
                onPress={backupGpt}
                isDisabled={busy}
              >
                <Database size={13} />
                备份GPT
              </Button>
              <div className="ml-auto flex items-center gap-2">
                <Button variant="danger" size="md" onPress={eraseSelected} isDisabled={busy}>
                  <Eraser size={13} />
                  擦除选定
                </Button>
                <Button
                  variant="tertiary"
                  size="md"
                  onPress={stopBasicTask}
                >
                  <Square size={13} />
                  停止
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
                <Lock size={16} className="text-accent" /> Bootloader 操作
              </h2>
            </Card.Header>
            <Card.Content className="flex flex-col gap-2">
              <p className="text-[12px] text-foreground/50">点击指令即执行，解锁需设备端确认</p>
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
                <HardDrive size={16} className="text-accent" /> 小米官方线刷
              </h2>
            </Card.Header>
            <Card.Content className="flex flex-col gap-3">
              <div>
                <Label>刷机包目录（解压好的线刷包）</Label>
                <div className="mt-1.5 flex gap-2">
                  <TextField value={romDir} onChange={setRomDir} isReadOnly className="flex-1">
                    <Input placeholder="选择解压好的刷机包..." />
                  </TextField>
                  <Button
                    variant="secondary"
                    size="sm"
                    onPress={async () => {
                      const r = await api.folderPick("选择刷机包目录");
                      if (r?.path) setRomDir(r.path);
                    }}
                  >
                    <FolderOpen size={13} />
                    浏览
                  </Button>
                </div>
              </div>
              <div>
                <Label>期望机型代号（必填，与设备 getvar product 比对）</Label>
                <TextField
                  value={expectedProduct}
                  onChange={setExpectedProduct}
                  className="mt-1.5"
                >
                  <Input placeholder="例如 fuxi / nuwa" />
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
                  <RadioOption value="wipe">清除数据刷机</RadioOption>
                  <RadioOption value="keep">保留数据刷机</RadioOption>
                  <RadioOption value="lock">清除数据并回锁BL</RadioOption>
                </RadioGroup>
              </div>
              <div className="flex flex-col gap-1.5">
                <CheckboxOption isSelected={skipArbCheck} onChange={setSkipArbCheck} className="text-[12.5px] text-foreground/70">
                  跳过 anti-rollback 版本核对
                </CheckboxOption>
                <p className="text-[12px] text-foreground/50">
                  勾选后绕过 ARB 版本降级保护，仅用于 anti 版本元数据缺失且已人工确认的救砖场景；不勾选时，缺元数据的引导包会被后端拒绝。
                </p>
              </div>
              <Button
                variant="primary"
                size="sm"
                onPress={runXiaomiFlash}
                isDisabled={busy || !romDir}
              >
                <HardDrive size={14} />
                开始线刷
              </Button>
            </Card.Content>
          </Card>

          {/* Extras */}
          <Accordion defaultExpandedKeys={["ext"]} className="rounded-2xl border border-foreground/10 bg-surface">
            <Accordion.Item key="ext">
              <Accordion.Heading>
                <Accordion.Trigger>
                  <span className="flex items-center gap-2 text-[15px]">
                    <Wrench size={16} className="text-accent" /> 扩展功能
                  </span>
                  <Accordion.Indicator>
                    <ChevronDown size={16} />
                  </Accordion.Indicator>
                </Accordion.Trigger>
              </Accordion.Heading>
              <Accordion.Panel>
                <Accordion.Body>
                  <div className="grid grid-cols-2 gap-2 pt-1">
                    <Button variant="secondary" size="sm" onPress={formatDevice} isDisabled={busy}>
                      <Eraser size={13} />
                      格式化设备【双清】
                    </Button>
                    <Button variant="secondary" size="sm" onPress={eraseFrp} isDisabled={busy}>
                      <Trash2 size={13} />
                      擦除谷歌锁
                    </Button>
                    <Button
                      variant="tertiary"
                      size="sm"
                      onPress={runFixAdb}
                    >
                      <CircleDashed size={13} />
                      修复ADB异常
                    </Button>
                    <Button
                      variant="tertiary"
                      size="sm"
                      onPress={openForceUsb}
                    >
                      <CircleDashed size={13} />
                      强开小米USB
                    </Button>
                    <Button
                      variant="tertiary"
                      size="sm"
                      onPress={runReadDdr}
                    >
                      <CircleDashed size={13} />
                      读一加DDR版本
                    </Button>
                    <Button
                      variant="tertiary"
                      size="sm"
                      onPress={openSwitchMtp}
                    >
                      <CircleDashed size={13} />
                      切换文件传输
                    </Button>
                    <Button
                      variant="tertiary"
                      size="sm"
                      onPress={openEnableDiagPort}
                    >
                      <CircleDashed size={13} />
                      强开基带调试端口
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
          <span className="text-[13px] font-medium">日志</span>
          <div className="flex-1 px-2">
            <ProgressBar value={progress} color={progress >= 100 ? "success" : "accent"} size="md" />
          </div>
          <span className="text-[12px] font-medium text-foreground/55">
            {busy ? "执行中" : progress >= 100 ? "完成" : "待机"}
          </span>
          <Tooltip delay={0}><Button variant="ghost" size="sm" isIconOnly onPress={() => setLogs([])} aria-label="清空日志">
            <Trash2 size={14} />
          </Button><Tooltip.Content><p>清空日志</p></Tooltip.Content></Tooltip>
        </div>
        <div
          ref={logRef}
          className="mono-log min-h-24 max-h-48 overflow-y-auto p-3 text-[11.5px] leading-relaxed"
        >
          {logs.length === 0 ? (
            <PageEmpty title="暂无日志" hint="操作日志将在此显示" />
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
