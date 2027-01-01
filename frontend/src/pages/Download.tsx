import { useEffect, useRef, useState } from "react";
import {
  Button,
  Card,
  Chip,
  Input,
  Label,
  ProgressBar,
  Radio,
  RadioGroup,
  TextField,
  Toast,
  toast,
  Tooltip,
  TextArea,
} from "@heroui/react";


import {
  FolderOpen,
  FolderOutput,
  Play,
  Pause,
  ArrowRightLeft,
  FileDown,
  FileText,
  Trash2,
  Network,
  Timer,
  Gauge,
  SlidersHorizontal,
} from "lucide-react";
import { PageEmpty } from "../components/PageEmpty";
import { api, onHostEvent } from "../lib/api";
import { clampPercent } from "../lib/percent";
import { userMessage } from "../lib/userMessage";
import { useI18n } from "../i18n";
import { useLogLines, type LogLine } from "../lib/useLogLines";

const SPLIT_OPTIONS = [1, 2, 4, 8, 16, 32];

export default function Download() {
  const { t } = useI18n();
  const [url, setUrl] = useState("");
  const [replaceUrl, setReplaceUrl] = useState("");
  const [outputDir, setOutputDir] = useState("");
  const [headersText, setHeadersText] = useState("");
  const [sha256, setSha256] = useState("");
  const [split, setSplit] = useState(16);

  const [running, setRunning] = useState(false);
  const [paused, setPaused] = useState(false);
  const [percent, setPercent] = useState(0);
  const [speed, setSpeed] = useState("");
  const [eta, setEta] = useState("");
  const [connections, setConnections] = useState(0);
  const [engine, setEngine] = useState<"ready" | "missing">("missing");

  const { logs, pushLog, clearLogs } = useLogLines();
  const logRef = useRef<HTMLDivElement>(null);
  const completedOkRef = useRef(false);

  useEffect(() => {
    logRef.current?.scrollTo({ top: logRef.current.scrollHeight });
  }, [logs]);

  // Probe the aria2c engine (parity with Aria2DownloadService.ResolveExecutablePath).
  useEffect(() => {
    api
      .downloadEngineStatus()
      .then((r) => {
        setEngine(r?.found ? "ready" : "missing");
        if (r?.found) pushLog("success", t("download.log.engineReady"));
        else pushLog("warn", t("download.log.engineMissing"));
      })
      .catch(() => {
        setEngine("missing");
        pushLog("error", t("download.log.engineProbeFailed"));
      });
  }, [pushLog, t]);

  // Download event stream: download.progress / download.log / download.exited.
  useEffect(() => {
    return onHostEvent((ev) => {
      if (ev.method === "download.progress") {
        const p = ev.args as {
          percent?: number;
          speed?: string;
          eta?: string;
          connections?: number;
        } | null | undefined;
        if (typeof p?.percent === "number") setPercent(clampPercent(p.percent));
        if (typeof p?.speed === "string") setSpeed(p.speed);
        if (typeof p?.eta === "string") setEta(p.eta);
        if (typeof p?.connections === "number") setConnections(p.connections);
        return;
      }
      if (ev.method === "download.log") {
        const e = ev.args as { level?: string; message?: string; channel?: string } | null | undefined;
        if (e?.channel && e?.channel !== "download") return;
        pushLog((e?.level as LogLine["level"]) || "info", e?.message || "");
        return;
      }
      if (ev.method === "download.verified") {
        const e = ev.args as { ok?: boolean; expected?: string; actual?: string; path?: string; error?: string } | null | undefined;
        if (e?.ok) {
          pushLog("success", t("download.log.shaOk", { hash: e?.actual ?? "" }));
          toast.success(t("download.toast.shaOk"));
        } else {
          console.error(e?.error);
          pushLog("error", t("download.log.shaFailed"));
          toast.danger(t("download.toast.shaFailed"), { description: t("download.toast.shaFailedDesc") });
        }
        return;
      }
      if (ev.method === "download.exited") {
        const e = ev.args as { exitCode?: number; ok?: boolean; verified?: boolean; paused?: boolean } | null | undefined;
        setRunning(false);
        if (e?.paused === true) {
          setPaused(true);
          pushLog("info", t("download.log.paused"));
          return;
        }
        if (e?.ok === true && e?.verified === true) {
          completedOkRef.current = true;
          setPercent(100);
          setPaused(false);
          pushLog("success", t("download.log.done"));
          toast.success(t("download.toast.done"));
        } else if (e?.exitCode === 0) {
          pushLog("error", t("download.log.verifyRejected"));
          toast.danger(t("download.toast.verifyRejected"), { description: t("download.toast.verifyRejectedDesc") });
        } else {
          pushLog(
            "warn",
            t("download.log.exited")
          );
          toast.warning(t("download.toast.exited", { code: e?.exitCode ?? "?" }));
        }
      }
    });
  }, [pushLog, t]);

  const pickDir = async () => {
    const r = await api.folderPick(t("download.pick.saveDirTitle"));
    if (r?.path) {
      setOutputDir(r.path);
      pushLog("info", t("download.log.saveDir"));
    }
  };

  const openDir = async () => {
    if (!outputDir) {
      pushLog("warn", t("download.log.pickSaveDirFirst"));
      return;
    }
    try {
      await api.exec("explorer.exe", [outputDir]);
    } catch (e) {
      console.error(e);
      pushLog("error", t("download.log.openDirFailed"));
    }
  };

  const startDownload = async (targetUrl: string, reason: string) => {
    if (running && !paused) {
      pushLog("warn", t("download.log.busy"));
      return;
    }
    const trimmed = targetUrl.trim();
    if (!trimmed) {
      pushLog("warn", t("download.log.needUrl"));
      return;
    }
    if (!outputDir.trim()) {
      pushLog("warn", t("download.log.pickSaveDirFirst"));
      return;
    }
    if (!/^[0-9a-fA-F]{64}$/.test(sha256.trim())) {
      pushLog("warn", t("download.log.needSha"));
      return;
    }
    const headers = headersText
      .split(/\r?\n/)
      .map((s) => s.trim())
      .filter((s) => s.length > 0);

    // ROM-38: the save location may be a directory or a full file path with an
    // explicit output name; a trailing file extension marks the file-path form.
    const trimmedPath = outputDir.trim();
    const looksLikeFilePath = /[\\/][^\\/]+\.[A-Za-z0-9]+$/.test(trimmedPath) ||
      /^[^\\/]+\.[A-Za-z0-9]+$/.test(trimmedPath);
    const pathArgs = looksLikeFilePath
      ? { outputPath: trimmedPath }
      : { outputDir: trimmedPath };

    completedOkRef.current = false;
    setRunning(true);
    setPaused(false);
    setPercent(0);
    setSpeed("");
    setEta("");
    setConnections(0);
    pushLog("info", t("download.log.reason", { reason, url: trimmed }));
    try {
      const r = await api.downloadStart({
        url: trimmed,
        ...pathArgs,
        split,
        headers,
        sha256: sha256.trim(),
      });
      if (r && !r.ok) {
        setRunning(false);
        pushLog("error", userMessage(r.error) || t("download.log.startFailed"));
        toast.danger(userMessage(r.error) || t("download.log.startFailed"));
      } else {
        toast.success(t("download.toast.started"), { description: trimmed });
      }
    } catch (e) {
      setRunning(false);
      console.error(e);
      pushLog("error", t("download.log.startFailedDetail"));
      toast.danger(t("download.log.startFailed"), { description: userMessage((e as Error).message) });
    }
  };

  const onPause = async () => {
    if (!running) {
      pushLog("info", t("download.log.noTask"));
      return;
    }
    pushLog("info", t("download.log.pausing"));
    try {
      const r = (await api.downloadPause()) as { ok?: boolean; error?: string };
      if (r?.ok === false) throw new Error(r.error || t("download.log.pauseStopFailed"));
      if (completedOkRef.current) return;
      setPaused(true);
      toast.info(t("download.toast.paused"));
    } catch (e) {
      console.error(e);
      pushLog("error", t("download.log.pauseFailed"));
    }
  };

  const onPrimary = () => {
    if (paused) {
      startDownload(replaceUrl.trim() || url.trim(), t("download.primary.resume"));
    } else {
      startDownload(url, t("download.primary.start"));
    }
  };

  const onReplace = () => {
    if (!replaceUrl.trim()) {
      pushLog("warn", t("download.log.needReplaceUrl"));
      return;
    }
    startDownload(replaceUrl, t("download.log.reasonNewLink"));
  };

  const taskState: "idle" | "running" | "paused" | "done" = running
    ? paused
      ? "paused"
      : "running"
    : percent >= 100
      ? "done"
      : "idle";

  const stateChip: { label: string; color: "default" | "success" | "warning" } =
    taskState === "running"
      ? { label: t("download.chip.running"), color: "success" }
      : taskState === "paused"
        ? { label: t("download.chip.paused"), color: "warning" }
        : taskState === "done"
          ? { label: t("download.chip.done"), color: "success" }
          : { label: t("download.chip.idle"), color: "default" };

  const primaryLabel = running
    ? t("download.primary.running")
    : paused
      ? t("download.primary.resume")
      : t("download.primary.start");
  const effectiveUrl = paused ? replaceUrl.trim() || url.trim() : url.trim();
  const canStart =
    engine === "ready" &&
    effectiveUrl.length > 0 &&
    outputDir.trim().length > 0 &&
    /^[0-9a-fA-F]{64}$/.test(sha256.trim());

  return (
    <div className="mx-auto max-w-[1400px] px-6 py-6">
      {/* Header */}
      <div className="mb-4 flex flex-wrap items-start justify-between gap-3">
        <div>
          <h1 className="page-title">{t("download.title")}</h1>
          <p className="page-subtitle">
            {t("download.subtitle")}
          </p>
        </div>
        <div className="flex items-center gap-3">
          <Chip color={engine === "ready" ? "success" : "warning"} variant="soft" size="md">
            {engine === "ready" ? t("download.chip.ready") : t("download.chip.missing")}
          </Chip>
          <Chip color={stateChip.color} variant="soft" size="md">
            {stateChip.label}
          </Chip>
        </div>
      </div>

      <div className="flex min-h-0 flex-1 flex-col gap-3">
        <div className="grid grid-cols-1 gap-3 min-[1120px]:grid-cols-[minmax(0,1fr)_320px]">
          {/* Main column: download tasks + current task progress */}
          <div className="flex min-w-0 flex-col gap-3">
            <Card>
              <Card.Header>
                <h2 className="card__title flex items-center gap-2 text-[15px]">
                  <FileDown size={16} className="text-accent" /> {t("download.card.tasks")}
                </h2>
              </Card.Header>
              <Card.Content className="flex flex-col gap-4">
                <TextField value={url} onChange={setUrl} className="w-full">
                  <Label>{t("download.label.url")}</Label>
                  <Input placeholder="https://..." />
                </TextField>

                <TextField value={sha256} onChange={setSha256} className="w-full">
                  <Label>{t("download.label.sha256")}</Label>
                  <Input placeholder={t("download.placeholder.sha256")} />
                </TextField>

                <div>
                  <Label>{t("download.label.saveLocation")}</Label>
                  <div className="mt-1.5 flex gap-2">
                    <TextField value={outputDir} onChange={setOutputDir} className="min-w-0 flex-1">
                      <Input placeholder={t("download.placeholder.saveLocation")} />
                    </TextField>
                    <Button variant="outline" size="sm" onPress={pickDir}>
                      <FolderOpen size={14} />
                      {t("download.button.browse")}
                    </Button>
                    <Button
                      variant="ghost"
                      size="md"
                      isIconOnly
                      onPress={openDir}
                      aria-label={t("download.aria.openDir")}
                    >
                      <FolderOutput size={14} />
                    </Button>
                  </div>
                </div>

                <div className="flex items-center gap-2">
                  <Button variant="outline" size="sm" onPress={onPause} isDisabled={!running}>
                    <Pause size={14} />
                    {t("download.button.pause")}
                  </Button>
                  <Button variant="outline" size="sm" onPress={onReplace} isDisabled={running && !paused}>
                    <ArrowRightLeft size={14} />
                    {t("download.button.replaceLink")}
                  </Button>
                </div>

                <Tooltip delay={0}>
                  <Button
                    variant="primary"
                    size="md"
                    fullWidth
                    onPress={onPrimary}
                    isDisabled={running || !canStart}
                  >
                    <Play size={15} />
                    {primaryLabel}
                  </Button>
                  <Tooltip.Content>
                    <p>{t("download.tooltip.engineMissing")}</p>
                  </Tooltip.Content>
                </Tooltip>
              </Card.Content>
            </Card>

            {/* Current task progress */}
            <Card>
              <Card.Header>
                <h2 className="card__title flex items-center gap-2 text-[15px]">
                  <Gauge size={16} className="text-accent" /> {t("download.card.current")}
                </h2>
              </Card.Header>
              <Card.Content className="flex flex-col gap-3">
                <div className="flex items-baseline justify-between">
                  <span className="page-title">{percent.toFixed(0)}%</span>
                  <span className="flex items-center gap-3 text-[12px] text-foreground/55">
                    <span className="flex items-center gap-1">
                      <Gauge size={13} />
                      {speed || "--"}
                    </span>
                    <span className="flex items-center gap-1">
                      <Timer size={13} />
                      {eta || "--"}
                    </span>
                    <span className="flex items-center gap-1">
                      <Network size={13} />
                      {connections > 0 ? t("download.connections", { count: connections }) : "--"}
                    </span>
                  </span>
                </div>
                <ProgressBar
                  value={percent}
                  color={percent >= 100 ? "success" : "accent"}
                  size="md"
                />
                <p className="truncate text-[12px] text-foreground/45" title={url}>
                  {url || t("download.current.empty")}
                </p>
              </Card.Content>
            </Card>
          </div>

          {/* Right side column: advanced config */}
          <Card>
            <Card.Header>
              <h2 className="card__title flex items-center gap-2 text-[15px]">
                <SlidersHorizontal size={16} className="text-accent" /> {t("download.card.advanced")}
              </h2>
            </Card.Header>
            <Card.Content className="flex flex-col gap-4">
              <div>
                <Label>{t("download.label.replaceUrl")}</Label>
                <Input
                  value={replaceUrl}
                  onChange={(e) => setReplaceUrl(e.target.value)}
                  placeholder={t("download.placeholder.replaceUrl")}
                  className="mt-1.5 w-full"
                />
              </div>

              <div>
                <Label>{t("download.label.split")}</Label>
                <RadioGroup
                  value={String(split)}
                  onChange={(v) => setSplit(Number(v))}
                  orientation="horizontal"
                  className="mt-1.5 gap-4"
                >
                  {SPLIT_OPTIONS.map((n) => (
                    <Radio key={n} value={String(n)} className="text-[12.5px]">
                      <Radio.Content>
                        <Radio.Control>
                          <Radio.Indicator />
                        </Radio.Control>
                        {n}
                      </Radio.Content>
                    </Radio>
                  ))}
                </RadioGroup>
              </div>

              <div>
                <Label>{t("download.label.headers")}</Label>
                <TextArea
                  value={headersText}
                  onChange={(e) => setHeadersText(e.target.value)}
                  placeholder={"Referer: https://...\nUser-Agent: ..."}
                  rows={4}
                  className="mt-1.5 w-full resize-none"
                />
              </div>

              <div className="rounded-xl bg-foreground/[0.03] p-3 text-[12px] leading-relaxed text-foreground/55">
                {t("download.advanced.note")}
              </div>
            </Card.Content>
          </Card>
        </div>

        {/* Bottom full-width log bar */}
        <div className="shrink-0 rounded-2xl border border-foreground/10 bg-surface">
          <div className="flex items-center justify-between border-b border-foreground/10 px-4 py-2">
            <span className="flex items-center gap-2 text-[13px] font-semibold">
              <FileText size={14} className="text-accent" />
              {t("download.log.title")}
            </span>
            <Tooltip delay={0}><Button
              variant="ghost"
              size="sm"
              isIconOnly
              onPress={() => clearLogs()}
              aria-label={t("download.log.clearAria")}
            >
              <Trash2 size={14} />
            </Button><Tooltip.Content><p>{t("download.log.clearTooltip")}</p></Tooltip.Content></Tooltip>
          </div>
          <div
            ref={logRef}
            className="mono-log min-h-24 max-h-44 overflow-y-auto bg-foreground/[0.03] p-3 text-[11.5px] leading-relaxed"
          >
            {logs.length === 0 ? (
              <PageEmpty title={t("download.log.emptyTitle")} hint={t("download.log.emptyHint")} />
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

      <Toast.Provider placement="bottom end" />
    </div>
  );
}
