import { useCallback, useEffect, useRef, useState } from "react";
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

interface LogLine {
  level: "info" | "success" | "warn" | "error";
  text: string;
  ts: number;
}

const SPLIT_OPTIONS = [1, 2, 4, 8, 16, 32];

export default function Download() {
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

  const [logs, setLogs] = useState<LogLine[]>([]);
  const logRef = useRef<HTMLDivElement>(null);

  const pushLog = useCallback((level: LogLine["level"], text: string) => {
    setLogs((l) => [...l.slice(-499), { level, text, ts: Date.now() }]);
  }, []);

  useEffect(() => {
    logRef.current?.scrollTo({ top: logRef.current.scrollHeight });
  }, [logs]);

  // Probe the aria2c engine (parity with Aria2DownloadService.ResolveExecutablePath).
  useEffect(() => {
    api
      .downloadEngineStatus()
      .then((r) => {
        setEngine(r?.found ? "ready" : "missing");
        if (r?.found && r.path) pushLog("success", `aria2c 引擎就绪：${r.path}`);
        else pushLog("warn", "未找到 aria2c.exe，请确认它已随程序分发");
      })
      .catch(() => {
        setEngine("missing");
        pushLog("error", "引擎状态探测失败");
      });
  }, [pushLog]);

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
          pushLog("success", `SHA-256 校验通过：${e?.actual ?? ""}`);
          toast.success("文件完整性校验通过");
        } else {
          pushLog("error", `SHA-256 校验失败：${e?.error ?? "哈希不匹配"}，请勿使用该文件`);
          toast.danger("文件完整性校验失败", { description: "已拒绝使用下载文件" });
        }
        return;
      }
      if (ev.method === "download.exited") {
        const e = ev.args as { exitCode?: number; ok?: boolean; verified?: boolean } | null | undefined;
        setRunning(false);
        if (e?.ok === true && e?.verified === true) {
          setPercent(100);
          setPaused(false);
          pushLog("success", "下载完成，SHA-256 校验通过。");
          toast.success("下载完成");
        } else if (e?.exitCode === 0) {
          pushLog("error", "下载进程已退出，但文件完整性校验未通过，已拒绝使用该文件。");
          toast.danger("下载文件校验未通过", { description: "请重新下载或更换下载源" });
        } else {
          pushLog(
            "warn",
            `aria2c 退出码：${e?.exitCode ?? "?"}，链接可能已失效，可粘贴新链接后点“换链接续传”。`
          );
          toast.warning(`下载异常退出（码 ${e?.exitCode ?? "?"}），可换链接续传`);
        }
      }
    });
  }, [pushLog]);

  const pickDir = async () => {
    const r = await api.folderPick("选择保存目录");
    if (r?.path) {
      setOutputDir(r.path);
      pushLog("info", `保存目录：${r.path}`);
    }
  };

  const openDir = async () => {
    if (!outputDir) {
      pushLog("warn", "请先选择保存目录");
      return;
    }
    try {
      await api.exec("explorer.exe", [outputDir]);
    } catch (e) {
      pushLog("error", `打开目录失败：${(e as Error).message}`);
    }
  };

  const startDownload = async (targetUrl: string, reason: string) => {
    if (running && !paused) {
      pushLog("warn", "已有下载任务在运行中");
      return;
    }
    const trimmed = targetUrl.trim();
    if (!trimmed) {
      pushLog("warn", "请先输入下载链接");
      return;
    }
    if (!outputDir.trim()) {
      pushLog("warn", "请先选择保存目录");
      return;
    }
    if (!/^[0-9a-fA-F]{64}$/.test(sha256.trim())) {
      pushLog("warn", "请填写 64 位十六进制 SHA-256，下载必须校验完整性");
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

    setRunning(true);
    setPaused(false);
    setPercent(0);
    setSpeed("");
    setEta("");
    pushLog("info", `${reason}：${trimmed}`);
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
        pushLog("error", r.error || "下载启动失败");
        toast.danger(r.error || "下载启动失败");
      } else {
        toast.success("下载已启动", { description: trimmed });
      }
    } catch (e) {
      setRunning(false);
      pushLog("error", `下载启动失败：${(e as Error).message}`);
      toast.danger("下载启动失败", { description: (e as Error).message });
    }
  };

  const onPause = async () => {
    if (!running) {
      pushLog("info", "当前没有运行中的下载任务");
      return;
    }
    pushLog("info", "正在暂停下载...");
    try {
      const r = (await api.downloadPause()) as { ok?: boolean; error?: string };
      if (r?.ok === false) throw new Error(r.error || "下载进程未能停止");
      setPaused(true);
      toast.info("下载已暂停，点“开始下载”可从分片续传");
    } catch (e) {
      pushLog("error", `暂停失败：${(e as Error).message}`);
    }
  };

  const onPrimary = () => {
    if (paused) {
      startDownload(replaceUrl.trim() || url.trim(), "继续下载");
    } else {
      startDownload(url, "开始下载");
    }
  };

  const onReplace = () => {
    if (!replaceUrl.trim()) {
      pushLog("warn", "请先在右侧“续传链接”粘贴新的动态链接");
      return;
    }
    startDownload(replaceUrl, "使用新链接继续");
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
      ? { label: "下载中", color: "success" }
      : taskState === "paused"
        ? { label: "已暂停", color: "warning" }
        : taskState === "done"
          ? { label: "已完成", color: "success" }
          : { label: "待机", color: "default" };

  const primaryLabel = running ? "下载中..." : paused ? "继续下载" : "开始下载";
  const effectiveUrl = paused ? replaceUrl.trim() || url.trim() : url.trim();
  const canStart =
    engine === "ready" &&
    effectiveUrl.length > 0 &&
    outputDir.trim().length > 0 &&
    /^[0-9a-fA-F]{64}$/.test(sha256.trim());

  return (
    <div className="mx-auto max-w-[1400px] px-6 py-6">
      {/* Header */}
      <div className="mb-4 flex items-start justify-between">
        <div>
          <h1 className="page-title">断点续传</h1>
          <p className="page-subtitle">
            aria2c 多线程下载 · 链接失效后可用新动态链接续传
          </p>
        </div>
        <div className="flex items-center gap-3">
          <Chip color={engine === "ready" ? "success" : "warning"} variant="soft" size="md">
            {engine === "ready" ? "aria2c 就绪" : "未找到 aria2c.exe"}
          </Chip>
          <Chip color={stateChip.color} variant="soft" size="md">
            {stateChip.label}
          </Chip>
        </div>
      </div>

      <div className="flex min-h-0 flex-1 flex-col gap-3">
        <div className="grid grid-cols-[minmax(0,1fr)_320px] gap-3">
          {/* Main column: download tasks + current task progress */}
          <div className="flex min-w-0 flex-col gap-3">
            <Card>
              <Card.Header>
                <h2 className="card__title flex items-center gap-2 text-[15px]">
                  <FileDown size={16} className="text-accent" /> 下载任务
                </h2>
              </Card.Header>
              <Card.Content className="flex flex-col gap-4">
                <TextField value={url} onChange={setUrl} className="w-full">
                  <Label>下载链接（URL）</Label>
                  <Input placeholder="https://..." />
                </TextField>

                <TextField value={sha256} onChange={setSha256} className="w-full">
                  <Label>SHA-256（必填，下载完成强制校验，不匹配自动删除）</Label>
                  <Input placeholder="64 位十六进制哈希" />
                </TextField>

                <div>
                  <Label>保存位置（目录或完整文件路径，可指定输出文件名）</Label>
                  <div className="mt-1.5 flex gap-2">
                    <TextField value={outputDir} onChange={setOutputDir} className="min-w-0 flex-1">
                      <Input placeholder="选择目录，或填写完整文件路径" />
                    </TextField>
                    <Button variant="outline" size="sm" onPress={pickDir}>
                      <FolderOpen size={14} />
                      浏览
                    </Button>
                    <Button
                      variant="ghost"
                      size="md"
                      isIconOnly
                      onPress={openDir}
                      aria-label="打开保存目录"
                    >
                      <FolderOutput size={14} />
                    </Button>
                  </div>
                </div>

                <div className="flex items-center gap-2">
                  <Button variant="outline" size="sm" onPress={onPause} isDisabled={!running}>
                    <Pause size={14} />
                    暂停
                  </Button>
                  <Button variant="outline" size="sm" onPress={onReplace} isDisabled={running && !paused}>
                    <ArrowRightLeft size={14} />
                    换链接续传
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
                    <p>未找到 aria2c.exe，请先配置下载引擎</p>
                  </Tooltip.Content>
                </Tooltip>
              </Card.Content>
            </Card>

            {/* Current task progress */}
            <Card>
              <Card.Header>
                <h2 className="card__title flex items-center gap-2 text-[15px]">
                  <Gauge size={16} className="text-accent" /> 当前任务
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
                      {connections > 0 ? `${connections} 连接` : "--"}
                    </span>
                  </span>
                </div>
                <ProgressBar
                  value={percent}
                  color={percent >= 100 ? "success" : "accent"}
                  size="md"
                />
                <p className="truncate text-[12px] text-foreground/45" title={url}>
                  {url || "未开始"}
                </p>
              </Card.Content>
            </Card>
          </div>

          {/* Right side column: advanced config */}
          <Card>
            <Card.Header>
              <h2 className="card__title flex items-center gap-2 text-[15px]">
                <SlidersHorizontal size={16} className="text-accent" /> 高级设置
              </h2>
            </Card.Header>
            <Card.Content className="flex flex-col gap-4">
              <div>
                <Label>续传链接（动态链接失效后替换用）</Label>
                <Input
                  value={replaceUrl}
                  onChange={(e) => setReplaceUrl(e.target.value)}
                  placeholder="可选，换链接续传时使用"
                  className="mt-1.5 w-full"
                />
              </div>

              <div>
                <Label>连接数 split（1-32，默认 16）</Label>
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
                <Label>自定义请求头（每行一条，可选）</Label>
                <TextArea
                  value={headersText}
                  onChange={(e) => setHeadersText(e.target.value)}
                  placeholder={"Referer: https://...\nUser-Agent: ..."}
                  rows={4}
                  className="mt-1.5 w-full resize-none"
                />
              </div>

              <div className="rounded-xl bg-foreground/[0.03] p-3 text-[12px] leading-relaxed text-foreground/55">
                基于 aria2c --continue=true：暂停后点“继续下载”从分片续传；动态链接过期时在此粘贴新链接，再点“换链接续传”。
              </div>
            </Card.Content>
          </Card>
        </div>

        {/* Bottom full-width log bar */}
        <div className="shrink-0 rounded-2xl border border-foreground/10 bg-surface">
          <div className="flex items-center justify-between border-b border-foreground/10 px-4 py-2">
            <span className="flex items-center gap-2 text-[13px] font-semibold">
              <FileText size={14} className="text-accent" />
              下载日志
            </span>
            <Tooltip delay={0}><Button
              variant="ghost"
              size="sm"
              isIconOnly
              onPress={() => setLogs([])}
              aria-label="清空日志"
            >
              <Trash2 size={14} />
            </Button><Tooltip.Content><p>清空日志</p></Tooltip.Content></Tooltip>
          </div>
          <div
            ref={logRef}
            className="mono-log min-h-24 max-h-44 overflow-y-auto bg-foreground/[0.03] p-3 text-[11.5px] leading-relaxed"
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

      <Toast.Provider placement="bottom end" />
    </div>
  );
}
