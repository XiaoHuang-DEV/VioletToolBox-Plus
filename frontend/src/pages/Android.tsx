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
import {
  startDoneWatchdogBudget,
  DoneBuffer,
  OPERATION,
  DONE_TIMEOUT_MESSAGE,
  type DoneWatchdog,
} from "../lib/awaitDone";
import { twrpWatchdogBudget, type TwrpWatchdogOp } from "../lib/twrpWatchdog";
import ConfirmDialog, { ConfirmSpec } from "../components/ConfirmDialog";

interface LogLine {
  level: "info" | "success" | "warn" | "error";
  text: string;
  ts: number;
}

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
  toolsDir: string | null;
}

// Reboot modes (parity with the legacy ExecuteRebootAsync series: adb first, fall back to fastboot when the output contains found).
const REBOOT_MODES: { mode: string; label: string; variant: "primary" | "secondary" | "danger" }[] = [
  { mode: "system", label: "系统", variant: "primary" },
  { mode: "fastboot", label: "Fastboot", variant: "secondary" },
  { mode: "fastbootd", label: "FastbootD", variant: "secondary" },
  { mode: "recovery", label: "Recovery", variant: "secondary" },
  { mode: "edl", label: "9008 (EDL)", variant: "danger" },
];

export default function Android() {
  const [dev, setDev] = useState<DeviceInfo>(EMPTY_DEVICE);
  const [paths, setPaths] = useState<ToolPaths | null>(null);
  const [running, setRunning] = useState(false);
  const [logs, setLogs] = useState<LogLine[]>([]);
  const logRef = useRef<HTMLDivElement>(null);
  // TWRP partition operation state.
  const [twrpParts, setTwrpParts] = useState<string[]>([]);
  const [twrpPart, setTwrpPart] = useState("boot");
  const [twrpBusy, setTwrpBusy] = useState(false);
  const [confirmState, setConfirmState] = useState<ConfirmSpec | null>(null);
  const twrpActiveRef = useRef<number | null>(null);
  const twrpDoneBufferRef = useRef<DoneBuffer<TwrpDoneEvent>>(new DoneBuffer());
  const twrpWatchdogRef = useRef<DoneWatchdog | null>(null);

  const pushLog = useCallback((level: LogLine["level"], text: string) => {
    setLogs((l) => [...l.slice(-499), { level, text, ts: Date.now() }]);
  }, []);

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
        pushLog("success", "TWRP 操作完成");
      } else {
        pushLog("error", d.error || "TWRP 操作失败");
      }
    },
    [pushLog]
  );

  const onTwrpWatchdogTimeout = useCallback(async () => {
    twrpWatchdogRef.current = null;
    twrpActiveRef.current = null;
    setTwrpBusy(false);
    try {
      await api.basicStop();
      pushLog("warn", `已请求停止，完成状态未确认；${DONE_TIMEOUT_MESSAGE}，后台任务可能仍在执行，请在设备侧确认`);
    } catch (e) {
      pushLog("error", `请求停止失败：${(e as Error).message}`);
    }
  }, [pushLog]);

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

  // Tool path bridge (wired up).
  useEffect(() => {
    (async () => {
      try {
        const r = await api.toolPaths();
        setPaths({ adb: r.adb, fastboot: r.fastboot, toolsDir: r.toolsDir ?? null });
      } catch (e) {
        setPaths(null);
        pushLog("warn", `获取工具路径失败：${(e as Error).message}`);
      }
    })();
  }, [pushLog]);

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
      if (!paths) {
        pushLog("warn", "未获取到 adb/fastboot 工具路径");
        return;
      }
      setRunning(true);
      const exe = tool === "adb" ? paths.adb : paths.fastboot;
      pushLog("info", `$ ${tool} ${args.join(" ")}`);
      try {
        const r = await api.exec(exe, args, confirm);
        if (r.out.trim()) pushLog("info", r.out.trim());
        if (r.err.trim()) pushLog("warn", r.err.trim());
        pushLog(r.code === 0 ? "success" : "error", `${label} · 退出码 ${r.code}`);
      } catch (e) {
        pushLog("error", `${label} 失败：${(e as Error).message}`);
      }
      setRunning(false);
    },
    [paths, pushLog]
  );

  const reboot = async (mode: string, label: string) => {
    pushLog("info", `执行重启：${label}`);
    try {
      await api.deviceReboot(mode);
      pushLog("success", `重启指令已下发：${label}`);
    } catch (e) {
      pushLog("error", `重启失败：${(e as Error).message}`);
    }
  };

  // Switch active slot (legacy SwitchSlotButton: read current-slot via getvar, then set_active the other slot).
  const switchSlot = async () => {
    if (!paths) {
      pushLog("warn", "未获取到 adb/fastboot 工具路径");
      return;
    }
    setRunning(true);
    pushLog("info", "$ fastboot getvar current-slot");
    try {
      const r = await api.exec(paths.fastboot, ["getvar", "current-slot"]);
      const output = `${r.out}\n${r.err}`.trim();
      if (output) pushLog("info", output);
      const m = output.match(/current-slot:\s*([ab])/i);
      if (!m) {
        pushLog("warn", "无法解析当前槽位（设备可能为 A/B 槽位或不在 Fastboot 模式）");
        setRunning(false);
        return;
      }
      const target = m[1].toLowerCase() === "a" ? "b" : "a";
      pushLog("info", `$ fastboot set_active ${target}`);
      const w = await api.exec(paths.fastboot, ["set_active", target], "SWITCH-SLOT");
      if (w.out.trim()) pushLog("info", w.out.trim());
      pushLog(w.code === 0 ? "success" : "error", `切换活动槽位 → ${target} · 退出码 ${w.code}`);
    } catch (e) {
      pushLog("error", `切换槽位失败：${(e as Error).message}`);
    }
    setRunning(false);
  };

  // Wipe data (erase sequence from the legacy StartConvertFlash flow).
  const runWipeData = async (eraseConfirm: string, wipeConfirm: string) => {
    if (!paths) {
      pushLog("warn", "未获取到 adb/fastboot 工具路径");
      return;
    }
    const fastboot = paths.fastboot;
    setRunning(true);
    let allOk = true;
    try {
      for (const arg of ["erase frp", "erase metadata", "erase userdata", "-w"]) {
        pushLog("info", `$ fastboot ${arg}`);
        try {
          const confirm = arg === "-w" ? wipeConfirm : eraseConfirm;
          const r = await api.exec(fastboot, arg.split(" "), confirm);
          const out = (r.out + r.err).trim();
          if (r.out.trim()) pushLog("info", r.out.trim());
          if (r.err.trim()) pushLog("warn", r.err.trim());
          const ok = r.code === 0 && !/FAIL|error/i.test(out);
          if (!ok) allOk = false;
          pushLog(ok ? "success" : "error", `fastboot ${arg} · 退出码 ${r.code}`);
        } catch (e) {
          allOk = false;
          pushLog("error", `fastboot ${arg} 失败：${(e as Error).message}`);
        }
      }
    } finally {
      setRunning(false);
    }
    pushLog(allOk ? "warn" : "error", allOk ? "清除数据完成，设备所有用户数据将被抹除" : "擦除序列已执行，请逐条确认上方输出");
  };

  const wipeData = () => {
    if (!paths) {
      pushLog("warn", "未获取到 adb/fastboot 工具路径");
      return;
    }
    setConfirmState({
      title: "清除设备全部数据",
      description:
        "将依次擦除 frp、metadata、userdata，并执行 fastboot -w。\n\n" +
        "⚠️ 设备上的全部用户数据将被永久抹除，无法恢复。\n" +
        "请确认已备份重要数据，并确保连接的是正确设备。",
      confirmText: "WIPE-DATA",
      confirmLabel: "确认清除全部数据",
      action: () => void runWipeData("ERASE", "WIPE-DATA"),
    });
  };

  // Push flashable zip (legacy PushZipToSdcardButton: pushes to /sdcard/).
  const pushZip = async () => {
    const r = await api.filePick("选择要推送的卡刷包", "卡刷包 (*.zip)|*.zip|所有文件 (*.*)|*.*");
    if (r?.path) {
      pushLog("info", `$ adb push <卡刷包> /sdcard/`);
      await run("adb", ["push", r.path, "/sdcard/"], "推送卡刷包", "ADB-TRANSFER");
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
      pushLog("error", `${label} 失败：${(e as Error).message}`);
      setTwrpBusy(false);
      return;
    }
    if (result == null) {
      // Aborted before the host call (e.g. picker dismissed); nothing to wait for.
      setTwrpBusy(false);
      return;
    }
    if (typeof result.operationId !== "number") {
      pushLog("error", `${label} 失败：后端未返回任务标识（契约错误），完成状态无法确认`);
      setTwrpBusy(false);
      return;
    }
    watchTwrp(result.operationId, kind);
  };

  const loadTwrpTable = async () => {
    if (twrpBusy) return;
    setTwrpBusy(true);
    try {
      pushLog("info", "正在读取 TWRP 分区表（需 ROOT / TWRP 环境）...");
      const r = await api.twrpReadTable();
      const parts = r?.partitions ?? [];
      setTwrpParts(parts.map((p) => p.name));
      pushLog("success", `读取到 ${parts.length} 个分区`);
    } catch (e) {
      pushLog("error", `读分区表失败：${(e as Error).message}`);
    } finally {
      setTwrpBusy(false);
    }
  };

  const backupTwrp = () =>
    twrpOp("backup", "回读", async () => {
      const dir = await api.folderPick("选择回读文件保存目录");
      if (!dir?.path) return null;
      pushLog("warn", `正在回读分区 ${twrpPart}（可能耗时较长）...`);
      return api.twrpBackupPartition({ partition: twrpPart, destDir: dir.path });
    });

  const writeTwrp = () =>
    twrpOp("write", "写入", async () => {
      const f = await api.filePick("选择要写入的镜像文件", "镜像文件 (*.img)|*.img|所有文件 (*.*)|*.*");
      if (!f?.path) return;
      const part = twrpPart.trim();
      if (!part) {
        pushLog("error", "请先输入分区名");
        return;
      }
      // Destructive op: boot/recovery-class writes require FLASH-BOOT (mirrors the backend gate).
      setConfirmState({
        title: `写入分区 ${part}`,
        description:
          `将用所选镜像文件覆盖设备分区「${part}」的全部内容。\n\n` +
          `⚠️ 若镜像与该分区不匹配（大小/签名/类型错误），设备可能无法开机。\n` +
          `关键分区（system/super/vendor/GPT/基带等）已被工具锁定拒绝写入。\n\n` +
          `请确认分区名无误，且已回读备份原分区。`,
        confirmText: "FLASH-BOOT",
        action: () =>
          twrpOp("write", "写入", async () => {
            pushLog("warn", `正在写入分区 ${part}（覆盖原内容，请确认已备份）...`);
            return api.twrpWritePartition({ partition: part, file: f.path, confirm: "FLASH-BOOT" });
          }),
      });
    });

  const eraseTwrp = () => {
    const part = twrpPart.trim();
    if (!part) {
      pushLog("error", "请先输入分区名");
      return;
    }
    // Destructive op: the dialog requires typing the partition name (mirrors the backend RequireConfirm gate).
    setConfirmState({
      title: `整分区擦除 ${part}`,
      description:
        `将对设备分区「${part}」执行整分区清零（写入全 0）。\n\n` +
        `⚠️ 此操作不可恢复，分区内所有数据将永久丢失！\n` +
        `关键/引导分区（boot/system/super/GPT 等）已被工具锁定拒绝擦除。\n\n` +
        `请确认分区名无误，且已回读备份。`,
      confirmText: part,
      action: () =>
        twrpOp("erase", "擦除", async () => {
          pushLog("warn", `即将整分区擦除 ${part}，数据不可恢复！`);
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
          <h1 className="page-title">安卓通用</h1>
          <p className="page-subtitle">
            ADB 与 Fastboot 常用命令
          </p>
        </div>
        <div className="flex flex-wrap items-center justify-end gap-2">
          <Chip color={statusColor} variant="soft" size="md">
            {dev.connected ? dev.connectionType : "未连接"}
          </Chip>
          <Chip color={paths ? "success" : "default"} variant="soft" size="md">
            {paths ? "工具路径：就绪" : "工具路径：检测中"}
          </Chip>
          <Button variant="secondary" size="md" onPress={refreshDevice}>
            <RefreshCw size={14} />
            刷新设备
          </Button>
        </div>
      </div>

      <div className="flex flex-col gap-3">
        {/* Main card: device and reboot */}
        <Card>
          <Card.Header>
            <h2 className="card__title flex items-center gap-2 text-[15px]">
              <Smartphone size={16} className="text-accent" /> 设备与重启
            </h2>
          </Card.Header>
          <Card.Content className="flex flex-col gap-3">
            <div className="flex items-center justify-between rounded-xl bg-foreground/[0.03] px-3 py-2">
              <span className="text-[12.5px] text-foreground/60">
                {dev.connected ? `${dev.deviceName || "已连接"} · ${dev.serial}` : "等待设备连接"}
              </span>
            </div>
            <div className="flex flex-wrap gap-2">
              {REBOOT_MODES.map((m) => (
                <Button key={m.mode} variant={m.variant} size="sm" onPress={() => reboot(m.mode, m.label)}>
                  {m.label}
                </Button>
              ))}
            </div>
          </Card.Content>
        </Card>

        {/* Main card: fastboot commands (one command per row, click to run) */}
        <Card>
          <Card.Header>
            <h2 className="card__title flex items-center gap-2 text-[15px]">
              <Zap size={16} className="text-accent" /> Fastboot 命令
            </h2>
          </Card.Header>
          <Card.Content className="flex flex-col gap-1.5">
            {[
              {
                label: "设备检测",
                cmd: "fastboot devices",
                run: () => run("fastboot", ["devices"], "设备检测"),
              },
              {
                label: "查询当前槽位",
                cmd: "fastboot getvar current-slot",
                run: () => run("fastboot", ["getvar", "current-slot"], "当前槽位"),
              },
              { label: "切换活动槽位", cmd: "fastboot set_active a↔b", run: switchSlot },
              {
                label: "查询解锁状态",
                cmd: "fastboot oem device-info",
                run: () => run("fastboot", ["oem", "device-info"], "解锁状态"),
              },
              {
                label: "Fastboot 重启",
                cmd: "fastboot reboot",
                run: () => run("fastboot", ["reboot"], "重启设备"),
              },
            ].map((row) => (
              <div
                key={row.label}
                className="flex items-center justify-between gap-3 rounded-xl border border-foreground/10 px-3 py-2 transition-colors hover:bg-accent/5"
              >
                <div className="min-w-0">
                  <div className="text-[13px] font-medium">{row.label}</div>
                  <div className="truncate font-mono text-[11px] text-foreground/45">{row.cmd}</div>
                </div>
                <Button variant="outline" size="sm" isDisabled={running} onPress={row.run}>
                  <Play size={13} />
                  执行
                </Button>
              </div>
            ))}

            {/* Dangerous actions separated from primary actions */}
            <div className="mt-2 border-t border-foreground/10 pt-2">
              <div className="flex items-center justify-between gap-3 rounded-xl border border-danger/20 px-3 py-2">
                <div className="min-w-0">
                  <div className="flex items-center gap-1.5 text-[13px] font-medium text-danger">
                    <AlertTriangle size={13} /> 清除数据
                  </div>
                  <div className="truncate font-mono text-[11px] text-foreground/45">
                    erase frp / erase metadata / erase userdata / -w
                  </div>
                </div>
                <Button variant="danger" size="sm" isDisabled={running} onPress={wipeData}>
                  <AlertTriangle size={13} />
                  执行
                </Button>
              </div>
            </div>
          </Card.Content>
        </Card>

        {/* Main card: ADB commands */}
        <Card>
          <Card.Header>
            <h2 className="card__title flex items-center gap-2 text-[15px]">
              <Terminal size={16} className="text-accent" /> ADB 命令
            </h2>
          </Card.Header>
          <Card.Content className="flex flex-col gap-1.5">
            {[
              {
                label: "设备列表",
                cmd: "adb devices",
                run: () => run("adb", ["devices"], "设备列表"),
              },
              {
                label: "读分区表",
                cmd: "adb shell ls -l /dev/block/by-name/",
                run: () => run("adb", ["shell", "ls -l /dev/block/by-name/"], "读分区表"),
              },
              {
                label: "推送卡刷包到 /sdcard/",
                cmd: "adb push <zip> /sdcard/",
                run: pushZip,
              },
            ].map((row) => (
              <div
                key={row.label}
                className="flex items-center justify-between gap-3 rounded-xl border border-foreground/10 px-3 py-2 transition-colors hover:bg-accent/5"
              >
                <div className="min-w-0">
                  <div className="text-[13px] font-medium">{row.label}</div>
                  <div className="truncate font-mono text-[11px] text-foreground/45">{row.cmd}</div>
                </div>
                <Button variant="outline" size="sm" isDisabled={running} onPress={row.run}>
                  {row.label.includes("推送") ? <FolderOpen size={13} /> : <Play size={13} />}
                  执行
                </Button>
              </div>
            ))}
          </Card.Content>
        </Card>

        {/* TWRP partition operations: read table / read-back / write / erase */}
        <Card>
          <Card.Header>
            <h2 className="card__title flex items-center gap-2 text-[15px]">
              <Database size={16} className="text-accent" /> TWRP 分区操作
            </h2>
          </Card.Header>
          <Card.Content className="flex flex-col gap-3">
            <div className="flex items-center justify-between gap-3 rounded-xl border border-foreground/10 px-3 py-2">
              <div className="min-w-0">
                <div className="text-[13px] font-medium">读取分区表</div>
                <div className="truncate font-mono text-[11px] text-foreground/45">
                  su -c &apos;ls /dev/block/by-name 与 bootdevice/by-name&apos;
                </div>
              </div>
              <Button variant="outline" size="sm" isDisabled={twrpBusy} onPress={loadTwrpTable}>
                <Database size={13} />
                读表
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
                <Input placeholder="分区名，如 boot" />
              </TextField>
              <div className="flex gap-2">
                <Button variant="outline" size="sm" isDisabled={twrpBusy} onPress={backupTwrp}>
                  <Save size={13} />
                  回读
                </Button>
                <Button variant="outline" size="sm" isDisabled={twrpBusy} onPress={writeTwrp}>
                  <Upload size={13} />
                  写入
                </Button>
                <Button variant="danger" size="sm" isDisabled={twrpBusy} onPress={eraseTwrp}>
                  <Eraser size={13} />
                  擦除
                </Button>
              </div>
            </div>
            <p className="text-[11px] text-foreground/40">
              需在 TWRP Recovery（或已 root 的系统）下使用；擦除为整分区清零，不可恢复，请先回读备份。
            </p>
          </Card.Content>
        </Card>

        {/* Log area: full-width bottom bar */}
        <div className="shrink-0 rounded-2xl border border-foreground/10 bg-surface">
          <div className="flex items-center justify-between border-b border-foreground/10 px-4 py-2.5">
            <span className="flex items-center gap-2 text-[13px] font-medium">
              <FileText size={15} className="text-accent" /> 命令输出
            </span>
            <Tooltip delay={0}><Button
              variant="ghost"
              size="sm"
              isIconOnly
              aria-label="清空日志"
              onPress={() => setLogs([])}
            >
              <Trash2 size={14} />
            </Button><Tooltip.Content><p>清空日志</p></Tooltip.Content></Tooltip>
          </div>
          <div
            ref={logRef}
            className="mono-log min-h-24 max-h-48 overflow-y-auto bg-foreground/[0.03] px-4 py-3 text-[11.5px] leading-relaxed"
          >
            {logs.length === 0 ? (
              <p className="text-foreground/35">命令输出将在此显示</p>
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
