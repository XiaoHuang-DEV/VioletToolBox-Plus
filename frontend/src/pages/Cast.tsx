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
  Camera,
} from "lucide-react";
import { PageEmpty } from "../components/PageEmpty";
import { RadioOption, SwitchOption } from "../components/Choice";
import { api, onHostEvent } from "../lib/api";
import type { DeviceInfo } from "../lib/api";
import { useI18n, type I18nKey } from "../i18n";

interface LogLine {
  level: "info" | "success" | "warn" | "error";
  text: string;
}

// Mirror window size tiers: 90%=972 / 80%=864 / 70%=756 / 60%=648.
const SIZE_OPTIONS: { value: string; label?: string; labelKey?: I18nKey; maxSize: number }[] = [
  { value: "972", label: "90% (972)", maxSize: 972 },
  { value: "864", label: "80% (864)", maxSize: 864 },
  { value: "756", label: "70% (756)", maxSize: 756 },
  { value: "648", label: "60% (648)", maxSize: 648 },
  { value: "custom", labelKey: "cast.size.custom", maxSize: 0 },
];

const ORIENTATIONS: { value: string; labelKey: I18nKey }[] = [
  { value: "0", labelKey: "cast.orientation.default" },
  { value: "90", labelKey: "cast.orientation.rot90" },
  { value: "180", labelKey: "cast.orientation.rot180" },
];

// Custom window-title fields: the backend MirrorTitleBuilder joins selected parts
// in this fixed order. Battery level has no device source, so its value stays empty
// and the part is skipped rather than faked.
const TITLE_FIELDS: { key: string; labelKey: I18nKey; value: (d: DeviceInfo) => string }[] = [
  { key: "deviceCode", labelKey: "cast.field.deviceCode", value: (d) => d.deviceCode },
  { key: "androidVersion", labelKey: "cast.field.androidVersion", value: (d) => d.androidVersion },
  { key: "slot", labelKey: "cast.field.slot", value: (d) => d.abPartition },
  { key: "serial", labelKey: "cast.field.serial", value: (d) => d.serial },
  { key: "deviceName", labelKey: "cast.field.deviceName", value: (d) => d.deviceName },
  { key: "buildInfo", labelKey: "cast.field.buildInfo", value: (d) => d.versionInfo },
  { key: "unlock", labelKey: "cast.field.unlock", value: (d) => d.unlockStatus },
  { key: "batteryTemp", labelKey: "cast.field.batteryTemp", value: (d) => (d.batteryTemp > 0 ? `${d.batteryTemp}℃` : "") },
  { key: "batteryLevel", labelKey: "cast.field.batteryLevel", value: () => "" },
  { key: "storage", labelKey: "cast.field.storage", value: (d) => (d.storageUsedPercent > 0 ? `${d.storageUsedPercent}%` : "") },
];

export default function Cast() {
  const { t } = useI18n();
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
  const [shooting, setShooting] = useState(false);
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
    // Probe whether platform-tools / scrcpy.exe exist. The EDL Tools folder is a
    // separate, user-supplied directory, so older hosts without a scrcpy field
    // fall back to it only as a last resort.
    try {
      const t = await api.toolPaths();
      setToolsOk(t.scrcpy === undefined ? !!t.toolsDir : !!t.scrcpy);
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
        pushLog("info", t("cast.log.stopped"));
      }
    });
  }, [pushLog, t]);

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
      pushLog("warn", t("cast.log.needDevice"));
      return;
    }
    if (sizeOption === "custom") {
      const w = parseInt(customW, 10);
      const h = parseInt(customH, 10);
      if (!w || !h || w <= 0 || h <= 0) {
        pushLog("error", t("cast.log.customSizeInvalid"));
        return;
      }
    }
    setStarting(true);
    pushLog("info", t("cast.log.starting", { serial: dev.serial }));
    pushLog("info", t("cast.log.commandPreview", { args: previewArgs(dev.serial) }));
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
        pushLog("success", t("cast.log.started"));
      } else {
        pushLog("error", r?.error || t("cast.log.startFailed"));
      }
    } catch (e) {
      pushLog("error", t("cast.log.startMirrorFailed", { error: (e as Error).message }));
    }
    setStarting(false);
  };

  // Virtual navigation keys: dedicated mirror.keyEvent with a backend keycode whitelist.
  const sendKey = async (keycode: number, label: string) => {
    if (!dev?.connected) {
      pushLog("warn", t("cast.log.needDeviceSimple"));
      return;
    }
    try {
      const r = await api.mirrorKeyEvent(keycode);
      if (r?.ok) pushLog("success", t("cast.log.keySent", { key: r.label || label }));
      else pushLog("error", t("cast.log.keyFailed"));
    } catch (e) {
      pushLog("error", t("cast.log.keyFailedDetail", { error: (e as Error).message }));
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
      pushLog("info", v ? t("cast.log.reconnectOn") : t("cast.log.reconnectOff"));
    } catch (e) {
      pushLog("error", t("cast.log.reconnectFailed", { error: (e as Error).message }));
    }
  };

  // One-shot capture: the backend writes the PNG under Pictures\VioletToolBox and
  // reports the absolute path, so the log line is the only place the user sees it.
  const takeScreenshot = async () => {
    if (!dev?.connected || !dev.serial) {
      pushLog("warn", t("cast.log.needDeviceSimple"));
      return;
    }
    setShooting(true);
    pushLog("info", t("cast.log.screenshotting", { serial: dev.serial }));
    try {
      const r = await api.mirrorScreenshot(dev.serial);
      if (r?.ok && r.path) pushLog("success", t("cast.log.screenshotSaved", { path: r.path }));
      else pushLog("error", t("cast.log.screenshotFailed", { error: r?.error || t("cast.log.unknownError") }));
    } catch (e) {
      pushLog("error", t("cast.log.screenshotFailed", { error: (e as Error).message }));
    } finally {
      setShooting(false);
    }
  };

  // Stop mirrors the legacy StopMirrorButton_Click: taskkill kills scrcpy*.
  const stopMirror = async () => {
    pushLog("info", t("cast.log.stopping"));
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
    pushLog("success", t("cast.log.stoppedOk"));
  };

  const serial = dev?.connected ? dev.serial : "";

  return (
    <div className="mx-auto max-w-[1400px] px-6 py-6">
      {/* Header */}
      <div className="mb-4 flex items-start justify-between">
        <div>
          <h1 className="page-title">{t("cast.title")}</h1>
          <p className="page-subtitle">
            {t("cast.subtitle")}
          </p>
        </div>
        <div className="flex items-center gap-2.5">
          <Chip
            color={running ? "success" : dev?.connected ? "accent" : "warning"}
            variant="soft"
            size="md"
          >
            {running
              ? t("cast.chip.running")
              : serial
                ? t("cast.chip.connected", { serial })
                : t("cast.chip.disconnected")}
          </Chip>
          <Button variant="danger" size="sm" onPress={stopMirror} isDisabled={!running}>
            <Square size={14} />
            {t("cast.button.stop")}
          </Button>
          <Button
            variant="secondary"
            size="sm"
            onPress={takeScreenshot}
            isDisabled={!dev?.connected || shooting}
          >
            <Camera size={14} />
            {t("cast.button.screenshot")}
          </Button>
          <Button variant="secondary" size="sm" onPress={refresh}>
            <RefreshCw size={14} />
            {t("cast.button.refresh")}
          </Button>
        </div>
      </div>

      {toolsOk === false && (
        <Alert status="warning" className="mb-4">
          <Alert.Indicator>
            <AlertTriangle size={16} />
          </Alert.Indicator>
          <Alert.Content>
            <Alert.Title>{t("cast.alert.toolsMissingTitle")}</Alert.Title>
            <Alert.Description>
              {t("cast.alert.toolsMissingDesc")}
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
              <MonitorUp size={16} className="text-accent" /> {t("cast.card.control")}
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
                  ? t("cast.status.running", { serial })
                  : t("cast.status.idle")}
              </p>
            </div>

            <div>
              <div className="mb-1.5 flex items-center gap-1.5 text-[12.5px] text-foreground/60">
                <Terminal size={13} className="text-foreground/45" /> {t("cast.label.preview")}
              </div>
              <div className="rounded-xl bg-foreground/[0.03] p-3 font-mono text-[11.5px] leading-relaxed text-foreground/65 break-all">
                scrcpy.exe {serial ? previewArgs(serial) : t("cast.preview.afterConnect")}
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
              {t("cast.button.start")}
            </Button>

            <div>
              <div className="mb-1.5 text-[12.5px] text-foreground/60">{t("cast.label.virtualKeys")}</div>
              <div className="flex items-center gap-2">
                <Button variant="secondary" size="sm" onPress={() => void sendKey(4, t("cast.key.backLabel"))} isDisabled={!dev?.connected}>
                  <ArrowLeft size={14} />
                  {t("cast.key.back")}
                </Button>
                <Button variant="secondary" size="sm" onPress={() => void sendKey(3, t("cast.key.homeLabel"))} isDisabled={!dev?.connected}>
                  <Home size={14} />
                  {t("cast.key.home")}
                </Button>
                <Button variant="secondary" size="sm" onPress={() => void sendKey(187, t("cast.key.recentsLabel"))} isDisabled={!dev?.connected}>
                  <LayoutGrid size={14} />
                  {t("cast.key.recents")}
                </Button>
              </div>
            </div>

            <div className="mt-auto rounded-xl bg-foreground/[0.03] p-3 text-[11.5px] leading-relaxed text-foreground/50">
              <p className="mb-1 font-medium text-foreground/65">{t("cast.prep.title")}</p>
              <p>{t("cast.prep.step1")}</p>
              <p>{t("cast.prep.step2")}</p>
              <p>{t("cast.prep.step3")}</p>
            </div>
          </Card.Content>
        </Card>

        {/* Right side column: mirror parameters */}
        <Card>
          <Card.Header>
            <h2 className="card__title flex items-center gap-2 text-[15px]">
              <SlidersHorizontal size={16} className="text-accent" /> {t("cast.card.params")}
            </h2>
          </Card.Header>
          <Card.Content className="flex flex-col gap-5">
            <div>
              <div className="mb-1.5 flex items-center justify-between text-[12.5px]">
                <span className="flex items-center gap-1.5 text-foreground/70">
                  <Video size={13} className="text-foreground/45" /> {t("cast.label.bitrate")}
                </span>
                <span className="font-medium">{bitrate} Mbps</span>
              </div>
              <Slider
                value={bitrate}
                onChange={(v) => setBitrate(Array.isArray(v) ? v[0] : v)}
                minValue={1}
                maxValue={40}
                step={1}
                aria-label={t("cast.label.bitrate")}
              />
            </div>

            <div>
              <div className="mb-1.5 flex items-center justify-between text-[12.5px]">
                <span className="flex items-center gap-1.5 text-foreground/70">
                  <Gauge size={13} className="text-foreground/45" /> {t("cast.label.fps")}
                </span>
                <span className="font-medium">{maxFps} FPS</span>
              </div>
              <Slider
                value={maxFps}
                onChange={(v) => setMaxFps(Array.isArray(v) ? v[0] : v)}
                minValue={15}
                maxValue={120}
                step={5}
                aria-label={t("cast.label.fps")}
              />
            </div>

            <div>
              <div className="mb-1.5 flex items-center gap-1.5 text-[12.5px] text-foreground/70">
                <Scaling size={13} className="text-foreground/45" /> {t("cast.label.windowSize")}
              </div>
              <RadioGroup
                value={sizeOption}
                onChange={setSizeOption}
                orientation="vertical"
              >
                {SIZE_OPTIONS.map((o) => (
                  <RadioOption key={o.value} value={o.value}>
                    <span className="text-[13px]">{o.label ?? t(o.labelKey!)}</span>
                  </RadioOption>
                ))}
              </RadioGroup>
              {sizeOption === "custom" && (
                <div className="mt-2 grid grid-cols-2 gap-2">
                  <TextField value={customW} onChange={setCustomW}>
                    <Label>{t("cast.label.width")}</Label>
                    <Input placeholder={t("cast.placeholder.width")} inputMode="numeric" />
                  </TextField>
                  <TextField value={customH} onChange={setCustomH}>
                    <Label>{t("cast.label.height")}</Label>
                    <Input placeholder={t("cast.placeholder.height")} inputMode="numeric" />
                  </TextField>
                </div>
              )}
            </div>

            <div>
              <div className="mb-1.5 flex items-center gap-1.5 text-[12.5px] text-foreground/70">
                <Monitor size={13} className="text-foreground/45" /> {t("cast.label.capture")}
              </div>
              <RadioGroup value={orientation} onChange={setOrientation} orientation="horizontal">
                {ORIENTATIONS.map((o) => (
                  <RadioOption key={o.value} value={o.value}>
                    <span className="text-[12.5px]">{t(o.labelKey)}</span>
                  </RadioOption>
                ))}
              </RadioGroup>
            </div>

            <div className="flex flex-col gap-2.5">
              {[
                { labelKey: "cast.option.clipboard", v: clipboardSync, set: setClipboardSync },
                { labelKey: "cast.option.stayAwake", v: stayAwake, set: setStayAwake },
                { labelKey: "cast.option.fullscreen", v: fullscreen, set: setFullscreen },
                { labelKey: "cast.option.topmost", v: topmost, set: setTopmost },
              ].map((o) => (
                <SwitchOption
                  key={o.labelKey}
                  label={t(o.labelKey as I18nKey)}
                  labelClassName="text-[12.5px] text-foreground/70"
                  isSelected={o.v}
                  onChange={o.set}
                />
              ))}
              <SwitchOption
                label={t("cast.option.autoReconnect")}
                labelClassName="text-[12.5px] text-foreground/70"
                isSelected={autoReconnect}
                onChange={(v) => void toggleAutoReconnect(v)}
              />
            </div>

            <div>
              <div className="mb-1.5 text-[12.5px] text-foreground/60">{t("cast.label.titleFields")}</div>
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
                    {t(f.labelKey)}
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
          <span className="text-[12.5px] font-medium text-foreground/60">{t("cast.log.title")}</span>
          <Tooltip delay={0}><Button
            variant="ghost"
            size="sm"
            isIconOnly
            onPress={() => setLogs([])}
            aria-label={t("cast.log.clearAria")}
          >
            <Trash2 size={13} />
          </Button><Tooltip.Content><p>{t("cast.log.clearTooltip")}</p></Tooltip.Content></Tooltip>
        </div>
        <div
          ref={logRef}
          className="mono-log min-h-24 max-h-48 overflow-y-auto rounded-2xl border border-foreground/10 bg-foreground/[0.03] p-3 text-[11.5px] leading-relaxed"
        >
          {logs.length === 0 ? (
            <PageEmpty title={t("cast.log.emptyTitle")} hint={t("cast.log.emptyHint")} />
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
