import { useCallback, useEffect, useRef, useState } from "react";
import {
  Alert,
  Button,
  Card,
  Chip,
  Input,
  Label,
  RadioGroup,
  Slider,
  TextField,
  Tooltip,
} from "@heroui/react";

import {
  MonitorUp,
  Play,
  Square,
  SlidersHorizontal,
  Trash2,
  RefreshCw,
  Video,
  Gauge,
  Scaling,
  Monitor,
  AlertTriangle,
  Terminal,
  ArrowLeft,
  Home,
  LayoutGrid,
} from "lucide-react";
import { PageEmpty } from "../components/PageEmpty";
import { RadioOption, SwitchOption } from "../components/Choice";
import { api, onHostEvent } from "../lib/api";
import type { DeviceInfo } from "../lib/api";

interface LogLine {
  level: "info" | "success" | "warn" | "error";
  text: string;
}

// Mirror window size tiers: 90%=972 / 80%=864 / 70%=756 / 60%=648.
const SIZE_OPTIONS: { value: string; label: string; maxSize: number }[] = [
  { value: "972", label: "90% (972)", maxSize: 972 },
  { value: "864", label: "80% (864)", maxSize: 864 },
  { value: "756", label: "70% (756)", maxSize: 756 },
  { value: "648", label: "60% (648)", maxSize: 648 },
  { value: "custom", label: "自定义尺寸", maxSize: 0 },
];

const ORIENTATIONS = [
  { value: "0", label: "默认竖屏" },
  { value: "90", label: "旋转 90°" },
  { value: "180", label: "旋转 180°" },
];

// Custom window-title fields: the backend MirrorTitleBuilder joins selected parts
// in this fixed order. Battery level has no device source, so its value stays empty
// and the part is skipped rather than faked.
const TITLE_FIELDS: { key: string; label: string; value: (d: DeviceInfo) => string }[] = [
  { key: "deviceCode", label: "设备代号", value: (d) => d.deviceCode },
  { key: "androidVersion", label: "安卓版本", value: (d) => d.androidVersion },
  { key: "slot", label: "槽位", value: (d) => d.abPartition },
  { key: "serial", label: "序列号", value: (d) => d.serial },
  { key: "deviceName", label: "型号", value: (d) => d.deviceName },
  { key: "buildInfo", label: "版本信息", value: (d) => d.versionInfo },
  { key: "unlock", label: "解锁状态", value: (d) => d.unlockStatus },
  { key: "batteryTemp", label: "电池温度", value: (d) => (d.batteryTemp > 0 ? `${d.batteryTemp}℃` : "") },
  { key: "batteryLevel", label: "电量", value: () => "" },
  { key: "storage", label: "存储占用", value: (d) => (d.storageUsedPercent > 0 ? `${d.storageUsedPercent}%` : "") },
];

export default function Cast() {
  const [dev, setDev] = useState<DeviceInfo | null>(null);
  const [bitrate, setBitrate] = useState(8); // Legacy default 8 Mbps.
  const [maxFps, setMaxFps] = useState(60); // Legacy default 60 fps.
  const [sizeOption, setSizeOption] = useState("972");
  const [customW, setCustomW] = useState("");
  const [customH, setCustomH] = useState("");
  const [clipboardSync, setClipboardSync] = useState(true); // Legacy: checked = sync, otherwise --no-clipboard-autosync.
  const [stayAwake, setStayAwake] = useState(false);
  const [fullscreen, setFullscreen] = useState(false);
  const [topmost, setTopmost] = useState(false);
  const [orientation, setOrientation] = useState("0");
  const [autoReconnect, setAutoReconnect] = useState(false);
  const [titleFields, setTitleFields] = useState<Set<string>>(new Set());
  const [starting, setStarting] = useState(false);
  const [running, setRunning] = useState(false);
  const [toolsOk, setToolsOk] = useState<boolean | null>(null);
  const [logs, setLogs] = useState<LogLine[]>([]);
  const logRef = useRef<HTMLDivElement>(null);

  const pushLog = useCallback((level: LogLine["level"], text: string) => {
    setLogs((l) => [...l.slice(-499), { level, text }]);
  }, []);

  useEffect(() => {
    logRef.current?.scrollTo({ top: logRef.current.scrollHeight });
  }, [logs]);

  const refresh = useCallback(async () => {
    try {
      const d = await api.deviceRefresh();
      setDev(d);
    } catch {
      setDev(null);
    }
    // Probe whether platform-tools / scrcpy.exe exist (reuse tool.paths).
    try {
      const t = await api.toolPaths();
      setToolsOk(!!t.toolsDir);
    } catch {
      setToolsOk(null);
    }
  }, []);

  useEffect(() => {
    // refresh is shared with the manual refresh button; setState updates device
    // state after the awaited bridge call resolves.
    // eslint-disable-next-line react-hooks/set-state-in-effect
    refresh();
  }, [refresh]);

  // scrcpy output/exit events (C# hosted process; log channel=cast, cast.stopped).
  useEffect(() => {
    return onHostEvent((ev) => {
      if (ev.method === "log") {
        const e = ev.args as { channel?: string; level?: string; message?: string } | null | undefined;
        if (e?.channel === "cast") {
          pushLog((e?.level as LogLine["level"]) || "info", e?.message || "");
        }
      }
      if (ev.method === "cast.stopped") {
        setRunning(false);
        pushLog("info", "scrcpy 进程已退出");
      }
    });
  }, [pushLog]);

  // Argument preview equivalent to legacy BuildScrcpyLaunchArgumentsAsync (the actual call goes through the mirror.start bridge).
  const previewArgs = (serial: string) => {
    const parts: string[] = [];
    if (serial) parts.push(`-s ${serial}`);
    parts.push(`--video-bit-rate ${bitrate}M`);
    parts.push(`--max-fps ${maxFps}`);
    const opt = SIZE_OPTIONS.find((o) => o.value === sizeOption);
    if (opt && opt.maxSize > 0) parts.push(`--max-size ${opt.maxSize}`);
    if (sizeOption === "custom") parts.push(`--window-width ${customW || "?"} --window-height ${customH || "?"}`);
    if (!clipboardSync) parts.push("--no-clipboard-autosync");
    if (stayAwake) parts.push("--stay-awake");
    if (fullscreen) parts.push("--fullscreen");
    if (topmost) parts.push("--always-on-top");
    if (orientation !== "0") parts.push(`--capture-orientation ${orientation}`);
    return parts.join(" ");
  };

  const startMirror = async () => {
    if (starting || running) return;
    if (!dev?.connected || !dev.serial) {
      pushLog("warn", "请先连接设备（ADB）");
      return;
    }
    if (sizeOption === "custom") {
      const w = parseInt(customW, 10);
      const h = parseInt(customH, 10);
      if (!w || !h || w <= 0 || h <= 0) {
        pushLog("error", "自定义投屏宽度和高度必须是大于 0 的整数");
        return;
      }
    }
    setStarting(true);
    pushLog("info", `正在启动 scrcpy 投屏... 目标设备: ${dev.serial}`);
    pushLog("info", `命令预览: scrcpy.exe ${previewArgs(dev.serial)}`);
    try {
      const r = await api.mirrorStart({
        serial: dev.serial,
        bitrateMbps: bitrate,
        maxFps,
        maxSize: SIZE_OPTIONS.find((o) => o.value === sizeOption)?.maxSize ?? 972,
        windowWidth: sizeOption === "custom" ? parseInt(customW, 10) : null,
        windowHeight: sizeOption === "custom" ? parseInt(customH, 10) : null,
        clipboardSync,
        stayAwake,
        fullscreen,
        topmost,
        captureOrientation: parseInt(orientation, 10),
        autoReconnect,
        titleFields: buildTitleFields(),
      });
      if (r?.ok) {
        setRunning(true);
        pushLog("success", "scrcpy 已启动");
      } else {
        pushLog("error", r?.error || "启动失败");
      }
    } catch (e) {
      pushLog("error", `启动投屏失败：${(e as Error).message}`);
    }
    setStarting(false);
  };

  // Virtual navigation keys: dedicated mirror.keyEvent with a backend keycode whitelist.
  const sendKey = async (keycode: number, label: string) => {
    if (!dev?.connected) {
      pushLog("warn", "请先连接设备");
      return;
    }
    try {
      const r = await api.mirrorKeyEvent(keycode);
      if (r?.ok) pushLog("success", `已发送${r.label || label}`);
      else pushLog("error", "按键发送失败");
    } catch (e) {
      pushLog("error", `按键发送失败: ${(e as Error).message}`);
    }
  };

  // Selected device-info parts for the custom window title; empty values are dropped backend-side.
  const buildTitleFields = () => {
    if (!dev || titleFields.size === 0) return undefined;
    return TITLE_FIELDS.filter((f) => titleFields.has(f.key)).map((f) => ({
      key: f.key,
      value: f.value(dev),
    }));
  };

  const toggleAutoReconnect = async (v: boolean) => {
    setAutoReconnect(v);
    try {
      await api.mirrorAutoReconnect(v);
      pushLog("info", v ? "自动重连已开启：scrcpy 退出后将按原参数重启" : "自动重连已关闭");
    } catch (e) {
      pushLog("error", `自动重连设置失败: ${(e as Error).message}`);
    }
  };

  // Stop mirrors the legacy StopMirrorButton_Click: taskkill kills scrcpy*.
  const stopMirror = async () => {
    pushLog("info", "正在停止 scrcpy 投屏...");
    try {
      await api.mirrorAutoReconnect(false);
    } catch {
      /* watchdog already disabled backend-side */
    }
    try {
      // Dedicated stop entry kills the tracked session; the taskkill sweep below stays
      // as a fallback for processes started before this page loaded.
      await api.mirrorStop();
    } catch {
      /* session may already be gone */
    }
    for (const im of ["scrcpy.exe", "scrcpy-server.exe"]) {
      try {
        await api.exec("taskkill", ["/f", "/im", im]);
      } catch {
        /* Ignore when the process is already gone */
      }
    }
    setRunning(false);
    pushLog("success", "scrcpy 投屏已停止");
  };

  const serial = dev?.connected ? dev.serial : "";

  return (
    <div className="mx-auto max-w-[1400px] px-6 py-6">
      {/* Header */}
      <div className="mb-4 flex items-start justify-between">
        <div>
          <h1 className="page-title">投屏</h1>
          <p className="page-subtitle">
            基于 scrcpy 的设备屏幕镜像与控制
          </p>
        </div>
        <div className="flex items-center gap-2.5">
          <Chip
            color={running ? "success" : dev?.connected ? "accent" : "warning"}
            variant="soft"
            size="md"
          >
            {running ? "镜像运行中" : serial ? `已连接 ${serial}` : "未连接设备"}
          </Chip>
          <Button variant="danger" size="sm" onPress={stopMirror} isDisabled={!running}>
            <Square size={14} />
            停止投屏
          </Button>
          <Button variant="secondary" size="sm" onPress={refresh}>
            <RefreshCw size={14} />
            刷新设备
          </Button>
        </div>
      </div>

      {toolsOk === false && (
        <Alert status="warning" className="mb-4">
          <Alert.Indicator>
            <AlertTriangle size={16} />
          </Alert.Indicator>
          <Alert.Content>
            <Alert.Title>未检测到 platform-tools / scrcpy.exe</Alert.Title>
            <Alert.Description>
              请将 platform-tools（含 scrcpy.exe）放入程序目录，否则无法启动投屏。
            </Alert.Description>
          </Alert.Content>
        </Alert>
      )}

      {/* Core area: main controls + right parameter side column */}
      <div className="grid grid-cols-[minmax(0,1fr)_320px] gap-3">
        {/* Main column: mirror controls */}
        <Card className="flex flex-col">
          <Card.Header>
            <h2 className="card__title flex items-center gap-2 text-[15px]">
              <MonitorUp size={16} className="text-accent" /> 镜像控制
            </h2>
          </Card.Header>
          <Card.Content className="flex flex-1 flex-col gap-4">
            <div
              className={`flex items-center gap-2.5 rounded-xl px-3 py-2.5 ${
                running ? "bg-success/10" : "bg-foreground/[0.03]"
              }`}
            >
              <MonitorUp
                size={16}
                className={running ? "text-success" : "text-foreground/35"}
              />
              <p
                className={`text-[13px] font-medium ${
                  running ? "text-success" : "text-foreground/60"
                }`}
              >
                {running
                  ? `镜像运行中 · 目标设备 ${serial}`
                  : "未启动镜像"}
              </p>
            </div>

            <div>
              <div className="mb-1.5 flex items-center gap-1.5 text-[12.5px] text-foreground/60">
                <Terminal size={13} className="text-foreground/45" /> 启动命令预览
              </div>
              <div className="rounded-xl bg-foreground/[0.03] p-3 font-mono text-[11.5px] leading-relaxed text-foreground/65 break-all">
                scrcpy.exe {serial ? previewArgs(serial) : "(连接设备后生成)"}
              </div>
            </div>

            <Button
              variant="primary"
              size="md"
              fullWidth
              onPress={startMirror}
              isPending={starting}
              isDisabled={running || dev?.connectionType !== "ADB"}
            >
              <Play size={15} />
              启动投屏
            </Button>

            <div>
              <div className="mb-1.5 text-[12.5px] text-foreground/60">虚拟按键</div>
              <div className="flex items-center gap-2">
                <Button variant="secondary" size="sm" onPress={() => void sendKey(4, "返回键")} isDisabled={!dev?.connected}>
                  <ArrowLeft size={14} />
                  返回
                </Button>
                <Button variant="secondary" size="sm" onPress={() => void sendKey(3, "主页键")} isDisabled={!dev?.connected}>
                  <Home size={14} />
                  主页
                </Button>
                <Button variant="secondary" size="sm" onPress={() => void sendKey(187, "多任务键")} isDisabled={!dev?.connected}>
                  <LayoutGrid size={14} />
                  多任务
                </Button>
              </div>
            </div>

            <div className="mt-auto rounded-xl bg-foreground/[0.03] p-3 text-[11.5px] leading-relaxed text-foreground/50">
              <p className="mb-1 font-medium text-foreground/65">投屏准备</p>
              <p>· 手机已开启 USB 调试并授权本机</p>
              <p>· 当前连接方式需为 ADB，Fastboot / EDL 模式无法投屏</p>
              <p>· 首次启动 scrcpy 可能需要数秒</p>
            </div>
          </Card.Content>
        </Card>

        {/* Right side column: mirror parameters */}
        <Card>
          <Card.Header>
            <h2 className="card__title flex items-center gap-2 text-[15px]">
              <SlidersHorizontal size={16} className="text-accent" /> 镜像参数
            </h2>
          </Card.Header>
          <Card.Content className="flex flex-col gap-5">
            <div>
              <div className="mb-1.5 flex items-center justify-between text-[12.5px]">
                <span className="flex items-center gap-1.5 text-foreground/70">
                  <Video size={13} className="text-foreground/45" /> 视频码率
                </span>
                <span className="font-medium">{bitrate} Mbps</span>
              </div>
              <Slider
                value={bitrate}
                onChange={(v) => setBitrate(Array.isArray(v) ? v[0] : v)}
                minValue={1}
                maxValue={40}
                step={1}
                aria-label="视频码率"
              />
            </div>

            <div>
              <div className="mb-1.5 flex items-center justify-between text-[12.5px]">
                <span className="flex items-center gap-1.5 text-foreground/70">
                  <Gauge size={13} className="text-foreground/45" /> 最大帧率
                </span>
                <span className="font-medium">{maxFps} FPS</span>
              </div>
              <Slider
                value={maxFps}
                onChange={(v) => setMaxFps(Array.isArray(v) ? v[0] : v)}
                minValue={15}
                maxValue={120}
                step={5}
                aria-label="最大帧率"
              />
            </div>

            <div>
              <div className="mb-1.5 flex items-center gap-1.5 text-[12.5px] text-foreground/70">
                <Scaling size={13} className="text-foreground/45" /> 窗口大小
              </div>
              <RadioGroup
                value={sizeOption}
                onChange={setSizeOption}
                orientation="vertical"
              >
                {SIZE_OPTIONS.map((o) => (
                  <RadioOption key={o.value} value={o.value}>
                    <span className="text-[13px]">{o.label}</span>
                  </RadioOption>
                ))}
              </RadioGroup>
              {sizeOption === "custom" && (
                <div className="mt-2 grid grid-cols-2 gap-2">
                  <TextField value={customW} onChange={setCustomW}>
                    <Label>宽度 px</Label>
                    <Input placeholder="如 720" inputMode="numeric" />
                  </TextField>
                  <TextField value={customH} onChange={setCustomH}>
                    <Label>高度 px</Label>
                    <Input placeholder="如 1280" inputMode="numeric" />
                  </TextField>
                </div>
              )}
            </div>

            <div>
              <div className="mb-1.5 flex items-center gap-1.5 text-[12.5px] text-foreground/70">
                <Monitor size={13} className="text-foreground/45" /> 捕获方向
              </div>
              <RadioGroup value={orientation} onChange={setOrientation} orientation="horizontal">
                {ORIENTATIONS.map((o) => (
                  <RadioOption key={o.value} value={o.value}>
                    <span className="text-[12.5px]">{o.label}</span>
                  </RadioOption>
                ))}
              </RadioGroup>
            </div>

            <div className="flex flex-col gap-2.5">
              {[
                { label: "剪贴板同步", v: clipboardSync, set: setClipboardSync },
                { label: "保持设备常亮 (--stay-awake)", v: stayAwake, set: setStayAwake },
                { label: "全屏启动 (--fullscreen)", v: fullscreen, set: setFullscreen },
                { label: "窗口置顶 (--always-on-top)", v: topmost, set: setTopmost },
              ].map((o) => (
                <SwitchOption
                  key={o.label}
                  label={o.label}
                  labelClassName="text-[12.5px] text-foreground/70"
                  isSelected={o.v}
                  onChange={o.set}
                />
              ))}
              <SwitchOption
                label="自动重连（退出后按原参数重启）"
                labelClassName="text-[12.5px] text-foreground/70"
                isSelected={autoReconnect}
                onChange={(v) => void toggleAutoReconnect(v)}
              />
            </div>

            <div>
              <div className="mb-1.5 text-[12.5px] text-foreground/60">窗口标题字段（勾选组合 --window-title）</div>
              <div className="grid grid-cols-2 gap-1.5">
                {TITLE_FIELDS.map((f) => (
                  <label key={f.key} className="flex items-center gap-1.5 text-[12.5px] text-foreground/70">
                    <input
                      type="checkbox"
                      checked={titleFields.has(f.key)}
                      onChange={() =>
                        setTitleFields((prev) => {
                          const next = new Set(prev);
                          if (next.has(f.key)) next.delete(f.key);
                          else next.add(f.key);
                          return next;
                        })
                      }
                    />
                    {f.label}
                  </label>
                ))}
              </div>
            </div>
          </Card.Content>
        </Card>
      </div>

      {/* Log: full-width bottom bar */}
      <div className="mt-3 shrink-0">
        <div className="mb-1.5 flex items-center justify-between">
          <span className="text-[12.5px] font-medium text-foreground/60">日志</span>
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
          className="mono-log min-h-24 max-h-48 overflow-y-auto rounded-2xl border border-foreground/10 bg-foreground/[0.03] p-3 text-[11.5px] leading-relaxed"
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
