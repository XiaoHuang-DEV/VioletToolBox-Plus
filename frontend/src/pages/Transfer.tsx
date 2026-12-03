import { useCallback, useEffect, useRef, useState } from "react";
import {
  Button,
  Card,
  Chip,
  Input,
  Label,
  ProgressBar,
  Spinner,
  TextField,
  Tooltip,
} from "@heroui/react";

import {
  ArrowDownToLine,
  ArrowUpFromLine,
  FileUp,
  FileDown,
  FolderOpen,
  Folder,
  Trash2,
  RefreshCw,
  Gauge,
  Activity,
} from "lucide-react";
import { PageEmpty } from "../components/PageEmpty";
import { api, onHostEvent } from "../lib/api";
import type { DeviceInfo } from "../lib/api";
import { clampPercent } from "../lib/percent";
import { startDoneWatchdog, DONE_TIMEOUT_MESSAGE, type DoneWatchdog } from "../lib/awaitDone";
import { validateDeviceRemotePath } from "../lib/devicePath";

interface LogLine {
  level: "info" | "success" | "warn" | "error";
  text: string;
}

export default function Transfer() {
  const [dev, setDev] = useState<DeviceInfo | null>(null);
  const [localFile, setLocalFile] = useState("");
  const [localFolder, setLocalFolder] = useState("");
  const [pushRemote, setPushRemote] = useState("/sdcard/");
  const [pullRemote, setPullRemote] = useState("/sdcard/");
  const [pullLocalDir, setPullLocalDir] = useState("");
  const [busy, setBusy] = useState(false);
  const [progress, setProgress] = useState(0);
  const [speed, setSpeed] = useState("");
  const [logs, setLogs] = useState<LogLine[]>([]);
  const logRef = useRef<HTMLDivElement>(null);
  const watchdogRef = useRef<DoneWatchdog | null>(null);

  const pushLog = useCallback((level: LogLine["level"], text: string) => {
    setLogs((l) => [...l.slice(-499), { level, text }]);
  }, []);

  const armTransferWatchdog = useCallback(() => {
    watchdogRef.current?.clear();
    watchdogRef.current = startDoneWatchdog("default", () => {
      watchdogRef.current = null;
      setBusy(false);
      setSpeed("");
      pushLog("warn", DONE_TIMEOUT_MESSAGE);
    });
  }, [pushLog]);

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

  const refresh = useCallback(async () => {
    try {
      setDev(await api.deviceRefresh());
    } catch {
      setDev(null);
    }
  }, []);

  useEffect(() => {
    // refresh is shared with the manual refresh button; setState updates device
    // state after the awaited bridge call resolves.
    // eslint-disable-next-line react-hooks/set-state-in-effect
    refresh();
  }, [refresh]);

  // Long-task events: file.progress live progress/rate; transfer.done terminal state; log channel=transfer
  useEffect(() => {
    return onHostEvent((ev) => {
      if (ev.method === "file.progress") {
        const p = ev.args as { percent?: number; speed?: string };
        if (typeof p?.percent === "number") setProgress(clampPercent(p.percent));
        if (typeof p?.speed === "string") setSpeed(p.speed);
      }
      if (ev.method === "transfer.done") {
        const d = ev.args as { ok?: boolean; error?: string };
        watchdogRef.current?.clear();
        watchdogRef.current = null;
        setBusy(false);
        setSpeed("");
        if (d?.ok) {
          setProgress(100);
          pushLog("success", "传输完成");
        } else {
          pushLog("error", `传输失败: ${d?.error || "未知错误"}`);
        }
      }
      if (ev.method === "log") {
        const e = ev.args as { channel?: string; level?: string; message?: string };
        if (e?.channel === "transfer") {
          pushLog((e.level as LogLine["level"]) || "info", e.message || "");
        }
      }
    });
  }, [pushLog]);

  const ensureReady = (): boolean => {
    if (!dev?.connected) {
      pushLog("warn", "设备未连接，请先连接 ADB 设备");
      return false;
    }
    return true;
  };

  // Push: transfer.push long task (adb push; C# redirects stdout and parses [NN%])
  const doPush = async () => {
    if (busy) return;
    const source = localFile || localFolder;
    if (!source) {
      pushLog("warn", "请先选择要推送的本地文件或文件夹");
      return;
    }
    const target = pushRemote.trim();
    const targetCheck = validateDeviceRemotePath(target);
    if (!targetCheck.ok) {
      pushLog("warn", targetCheck.reason || "设备目标路径不合法");
      return;
    }
    if (!ensureReady()) return;

    setBusy(true);
    setProgress(0);
    setSpeed("");
    pushLog("info", `开始推送 [源] ${source}`);
    pushLog("info", `开始推送 [目标] ${target}`);
    try {
      const r = await api.transferPush(source, target);
      if (!r?.ok) {
        setBusy(false);
        pushLog("error", `启动推送失败: ${r?.error || "未知错误"}`);
      } else {
        armTransferWatchdog();
      }
    } catch (e) {
      setBusy(false);
      pushLog("error", `推送异常: ${(e as Error).message}`);
    }
  };

  // Pull: transfer.pull long task
  const doPull = async () => {
    if (busy) return;
    const source = pullRemote.trim();
    const sourceCheck = validateDeviceRemotePath(source);
    if (!sourceCheck.ok) {
      pushLog("warn", sourceCheck.reason || "设备源路径不合法");
      return;
    }
    if (!pullLocalDir) {
      pushLog("warn", "请选择本地保存文件夹");
      return;
    }
    if (!ensureReady()) return;

    setBusy(true);
    setProgress(0);
    setSpeed("");
    pushLog("info", `开始拉取 [源] ${source}`);
    pushLog("info", `开始拉取 [目标] ${pullLocalDir}`);
    try {
      const r = await api.transferPull(source, pullLocalDir);
      if (!r?.ok) {
        setBusy(false);
        pushLog("error", `启动拉取失败: ${r?.error || "未知错误"}`);
      } else {
        armTransferWatchdog();
      }
    } catch (e) {
      setBusy(false);
      pushLog("error", `拉取异常: ${(e as Error).message}`);
    }
  };

  return (
    <div className="mx-auto max-w-[1400px] px-6 py-6">
      {/* Header */}
      <div className="mb-6 flex items-start justify-between">
        <div>
          <h1 className="page-title">文件传输</h1>
          <p className="page-subtitle">
            adb push / pull 电脑与设备互传文件
          </p>
        </div>
        <div className="flex items-center gap-2.5">
          <Chip color={busy ? "accent" : dev?.connected ? "success" : "warning"} variant="soft" size="md">
            {busy ? "传输中" : dev?.connected ? `设备 ${dev.serial}` : "未连接"}
          </Chip>
          <Button variant="secondary" size="sm" onPress={refresh}>
            <RefreshCw size={14} />
            刷新
          </Button>
        </div>
      </div>

      {/* Main action area: push / pull two cards */}
      <div className="grid grid-cols-2 gap-4">
        {/* Push to device */}
        <Card>
          <Card.Header>
            <h2 className="card__title flex items-center gap-2 text-[15px]">
              <ArrowUpFromLine size={16} className="text-accent" /> 推送到设备 (push)
            </h2>
          </Card.Header>
          <Card.Content className="flex flex-col gap-4">
            <div>
              <Label>本地文件 / 文件夹</Label>
              <div className="mt-1 flex items-center gap-2">
                <TextField value={localFile || localFolder} onChange={() => {}} isReadOnly className="flex-1">
                  <Input placeholder="选择要推送的文件" />
                </TextField>
                <Button
                  variant="ghost"
                  size="sm"
                  onPress={async () => {
                    const r = await api.filePick("选择要传输到手机的文件", "所有文件 (*.*)|*.*");
                    if (r?.path) {
                      setLocalFile(r.path);
                      setLocalFolder("");
                      pushLog("info", `本地文件: ${r.path}`);
                    }
                  }}
                >
                  <FileUp size={14} />
                  选文件
                </Button>
                <Button
                  variant="ghost"
                  size="sm"
                  onPress={async () => {
                    const r = await api.folderPick("选择要推送的文件夹");
                    if (r?.path) {
                      setLocalFolder(r.path);
                      setLocalFile("");
                      pushLog("info", `本地文件夹: ${r.path}`);
                    }
                  }}
                >
                  <FolderOpen size={14} />
                  选文件夹
                </Button>
              </div>
              {(localFolder || localFile) && (
                <div className="mt-1.5 flex items-center gap-1.5 rounded-xl bg-accent/5 px-2.5 py-1.5 text-[12px] text-foreground/65">
                  <Folder size={12} className="text-accent" />
                  {localFolder || localFile}
                </div>
              )}
            </div>

            <TextField value={pushRemote} onChange={setPushRemote} className="w-full">
              <Label>设备目标路径（目录）</Label>
              <Input placeholder="/sdcard/Download/" />
            </TextField>

            <Button
              variant="primary"
              size="md"
              fullWidth
              onPress={doPush}
              isPending={busy}
              isDisabled={!(localFile || localFolder) || busy}
            >
              {({ isPending }) => (
                <>
                  {isPending ? <Spinner color="current" size="sm" /> : <FileUp size={15} />}
                  {isPending ? "推送中…" : "开始推送"}
                </>
              )}
            </Button>
          </Card.Content>
        </Card>

        {/* Pull from device */}
        <Card>
          <Card.Header>
            <h2 className="card__title flex items-center gap-2 text-[15px]">
              <ArrowDownToLine size={16} className="text-accent" />
              从设备拉取 (pull)
            </h2>
          </Card.Header>
          <Card.Content className="flex flex-col gap-4">
            <TextField value={pullRemote} onChange={setPullRemote} className="w-full">
              <Label>设备文件 / 目录路径</Label>
              <Input placeholder="/sdcard/screenshot.png" />
            </TextField>

            <div>
              <Label>本地保存文件夹</Label>
              <div className="mt-1 flex items-center gap-2">
                <TextField value={pullLocalDir} onChange={setPullLocalDir} isReadOnly className="flex-1">
                  <Input placeholder="选择保存目录" />
                </TextField>
                <Button
                  variant="ghost"
                  size="sm"
                  onPress={async () => {
                    const r = await api.folderPick("选择本地保存文件夹");
                    if (r?.path) {
                      setPullLocalDir(r.path);
                      pushLog("info", `保存到: ${r.path}`);
                    }
                  }}
                >
                  <FolderOpen size={14} />
                  浏览
                </Button>
              </div>
            </div>

            <Button
              variant="primary"
              size="md"
              fullWidth
              onPress={doPull}
              isPending={busy}
              isDisabled={!pullRemote.trim() || !pullLocalDir || busy}
            >
              {({ isPending }) => (
                <>
                  {isPending ? <Spinner color="current" size="sm" /> : <FileDown size={15} />}
                  {isPending ? "拉取中…" : "开始拉取"}
                </>
              )}
            </Button>
          </Card.Content>
        </Card>
      </div>

      {/* Progress bar */}
      <div className="mt-4 flex items-center gap-4 rounded-2xl border border-foreground/10 bg-surface p-3">
        <Activity size={15} className="shrink-0 text-accent" />
        <span className="shrink-0 text-[12px] text-foreground/55">传输进度</span>
        <div className="flex-1">
          <ProgressBar value={progress} color={progress >= 100 && !busy ? "success" : "accent"} size="md" />
        </div>
        {speed && (
          <span className="flex items-center gap-1 text-[12px] font-medium text-foreground/55">
            <Gauge size={13} />
            {speed}
          </span>
        )}
        <span className="shrink-0 text-[12px] font-medium text-foreground/55">
          {busy ? `${progress.toFixed(0)}%` : progress >= 100 ? "完成" : "待机"}
        </span>
      </div>

      {/* Log: full-width bottom strip */}
      <div className="mt-4 shrink-0">
        <div className="mb-1.5 flex items-center justify-between">
          <span className="text-[12.5px] font-medium text-foreground/60">传输日志</span>
          <Tooltip delay={0}><Button
            variant="ghost"
            size="sm"
            isIconOnly
            onPress={() => setLogs([])}
            aria-label="清空日志"
          >
            <Trash2 size={13} />
          </Button><Tooltip.Content><p>清空日志</p></Tooltip.Content></Tooltip>
        </div>
        <div
          ref={logRef}
          className="mono-log h-48 overflow-y-auto rounded-2xl border border-foreground/10 bg-foreground/[0.03] p-3 text-[11.5px] leading-relaxed"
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
    </div>
  );
}
