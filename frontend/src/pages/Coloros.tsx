import { useCallback, useEffect, useRef, useState } from "react";
import {
  Button,
  Card,
  Chip,
  Input,
  Label,
  ProgressBar,
  Spinner,
  Table,
  TextField,
  Tooltip,
} from "@heroui/react";

import {
  FolderOpen,
  FileText,
  Rocket,
  Search,
  Package,
  Link2,
  Trash2,
  StopCircle,
} from "lucide-react";
import { PageEmpty } from "../components/PageEmpty";
import { api, onHostEvent } from "../lib/api";
import { clampPercent } from "../lib/percent";
import { startDoneWatchdog, DONE_TIMEOUT_MESSAGE, type DoneWatchdog } from "../lib/awaitDone";
import ConfirmDialog, { ConfirmSpec } from "../components/ConfirmDialog";

interface LogLine {
  level: "info" | "success" | "warn" | "error";
  text: string;
  ts: number;
}

// Mirrors DowngradeTool.OnPackagesFound -> downgrade.packages event args.packages.
interface DowngradePackage {
  index: number;
  colorosVersion: string;
  androidVersionDisplay: string;
  otaVersion: string;
  sizeGb: number;
  downloadUrl: string;
}

const APK_DOWNLOAD_URL = "https://wwauy.lanzouv.com/i7s3z3l8dmve";

export default function Coloros() {
  const [downloadDir, setDownloadDir] = useState("");
  const [pushFile, setPushFile] = useState("");
  const [apkPath, setApkPath] = useState("");
  const [packages, setPackages] = useState<DowngradePackage[]>([]);
  const [selectedIndex, setSelectedIndex] = useState<number | null>(null);
  const [running, setRunning] = useState(false);
  const [confirmState, setConfirmState] = useState<ConfirmSpec | null>(null);
  const [progress, setProgress] = useState(0);
  const [progressText, setProgressText] = useState("准备就绪");
  const [logs, setLogs] = useState<LogLine[]>([]);
  const logRef = useRef<HTMLDivElement>(null);
  const watchdogRef = useRef<DoneWatchdog | null>(null);

  const pushLog = useCallback((level: LogLine["level"], text: string) => {
    setLogs((l) => [...l.slice(-499), { level, text, ts: Date.now() }]);
  }, []);

  const onWatchdogTimeout = useCallback(() => {
    watchdogRef.current = null;
    setRunning(false);
    pushLog("warn", DONE_TIMEOUT_MESSAGE);
    void api.downgradeCancel().catch(() => undefined);
  }, [pushLog]);

  const armWatchdog = useCallback(() => {
    watchdogRef.current?.clear();
    watchdogRef.current = startDoneWatchdog("default", onWatchdogTimeout);
  }, [onWatchdogTimeout]);

  const bumpWatchdog = useCallback(() => {
    if (!watchdogRef.current) return;
    watchdogRef.current.clear();
    watchdogRef.current = startDoneWatchdog("default", onWatchdogTimeout);
  }, [onWatchdogTimeout]);

  // Clear the pending watchdog when the page unmounts.
  useEffect(() => () => {
    watchdogRef.current?.clear();
    watchdogRef.current = null;
  }, []);

  useEffect(() => {
    logRef.current?.scrollTo({ top: logRef.current.scrollHeight });
  }, [logs]);

  // Subscribe to host events: downgrade flow logs / progress / downgradable version list.
  useEffect(() => {
    return onHostEvent((ev) => {
      if (ev.method === "log") {
        const e = ev.args as { level?: string; message?: string; channel?: string } | null | undefined;
        if (e?.channel === "downgrade" || !e?.channel) {
          pushLog((e?.level as LogLine["level"]) || "info", e?.message || "");
        }
      }
      if (ev.method === "downgrade.progress") {
        const p = ev.args as { pct?: number; speed?: number; text?: string } | null | undefined;
        if (typeof p?.pct === "number") setProgress(clampPercent(p.pct));
        if (p?.text) setProgressText(p.text);
        bumpWatchdog();
      }
      if (ev.method === "downgrade.packages") {
        const list = (ev.args as { packages?: DowngradePackage[] })?.packages || [];
        setPackages(list);
        setSelectedIndex((prev) =>
          prev != null && list.some((pkg) => pkg.index === prev)
            ? prev
            : list.length > 0
              ? list[0].index
              : null
        );
        pushLog("success", `查询到 ${list.length} 个可降级版本`);
      }
      if (ev.method === "downgrade.done") {
        const d = ev.args as { ok?: boolean; error?: string } | null | undefined;
        watchdogRef.current?.clear();
        watchdogRef.current = null;
        setRunning(false);
        if (d?.ok) {
          setProgress(100);
          setProgressText("流程完成");
          pushLog("success", "降级流程完成");
        } else {
          setProgressText("失败");
          pushLog("error", `流程失败：${d?.error || "未知错误"}`);
        }
      }
    });
  }, [pushLog, bumpWatchdog]);

  // ---------- Config selection ----------
  const pickDir = async () => {
    const r = await api.folderPick("选择下载目录");
    if (r?.path) setDownloadDir(r.path);
  };

  const pickPushFile = async () => {
    const r = await api.filePick("选择本地推送文件", "ZIP/OZIP Files (*.zip;*.ozip)|*.zip;*.ozip|所有文件 (*.*)|*.*");
    if (r?.path) setPushFile(r.path);
  };

  const pickApk = async () => {
    const r = await api.filePick("选择降级助手 APK", "Android APK Files (*.apk)|*.apk|所有文件 (*.*)|*.*");
    if (r?.path) setApkPath(r.path);
  };

  const openApkLink = async () => {
    try {
      await api.shellOpenExternal(APK_DOWNLOAD_URL);
    } catch (e) {
      pushLog("error", `打开下载链接失败：${(e as Error).message}`);
    }
  };

  // ---------- Page-level primary action (DowngradeTool.RunAsync) ----------
  const run = async (queryOnly: boolean) => {
    if (running) return;
    // The actual downgrade flash is destructive: confirmation dialog (backend gates confirm=DOWNGRADE unless queryOnly).
    if (!queryOnly) {
      setConfirmState({
        title: "执行系统降级",
        description:
          `将向设备执行 ColorOS 降级刷写（覆盖系统分区）。\n\n` +
          `⚠️ 降级后系统版本不可自动回退，若降级包与机型不匹配可能导致设备无法开机；\n` +
          `请确认已备份数据、电量充足，且选择了正确的降级包。`,
        confirmText: "DOWNGRADE",
        confirmLabel: "开始降级",
        action: () => doRun(false),
      });
      return;
    }
    await doRun(true);
  };

  const doRun = async (queryOnly: boolean) => {
    if (running) return;
    setRunning(true);
    setProgress(0);
    setProgressText(queryOnly ? "启动查询流程..." : "启动降级流程...");
    pushLog("info", queryOnly ? "启动查询流程..." : "启动降级流程...");
    try {
      await api.downgradeRun({
        port: 8500,
        pkgIndex: selectedIndex ?? 0,
        downloadDir,
        queryOnly,
        pushOnlyFile: pushFile,
        apkPath: apkPath || undefined, // empty lets the backend use its bundled OTA_113.apk
        installApkBeforeQuery: !!apkPath,
        confirm: queryOnly ? "" : "DOWNGRADE",
      });
      // Completion is owned by the backend downgrade.done event.
      if (!queryOnly) {
        armWatchdog();
      }
      pushLog("info", queryOnly ? "查询任务已受理，等待后台完成" : "降级任务已受理，等待后台完成");
    } catch (e) {
      pushLog("error", `流程失败：${(e as Error).message}`);
      setProgressText("失败");
      setRunning(false);
    }
  };

  const copyLink = async (pkg: DowngradePackage) => {
    if (!pkg.downloadUrl) {
      pushLog("warn", "当前降级版本没有可复制的下载链接");
      return;
    }
    try {
      await navigator.clipboard.writeText(pkg.downloadUrl);
      pushLog("success", `已复制 ${pkg.colorosVersion} 的下载链接`);
    } catch {
      pushLog("error", "复制下载链接失败");
    }
  };

  const selected = packages.find((p) => p.index === selectedIndex) || null;

  const onSelectionChange = (keys: "all" | Set<unknown>) => {
    const k = [...keys][0];
    if (k != null) setSelectedIndex(Number(k));
  };

  // Compact config row: input flex-1, browse button right-aligned on the same row.
  const compactField = (
    label: string,
    value: string,
    onChange: (v: string) => void,
    browse: () => void
  ) => (
    <div className="flex items-end gap-2">
      <TextField value={value} onChange={onChange} isReadOnly className="min-w-0 flex-1">
        <Label>{label}</Label>
        <Input placeholder="选择路径" />
      </TextField>
      <Button variant="ghost" size="sm" onPress={browse} className="shrink-0">
        浏览
      </Button>
    </div>
  );

  return (
    <div className="mx-auto flex max-w-[1400px] flex-col gap-4 px-6 py-6">
      {/* Header: title | status chip + page-level primary action */}
      <div className="flex items-start justify-between">
        <div>
          <h1 className="page-title">降级助手</h1>
          <p className="page-subtitle">
            ColorOS / OPPO 版本降级 · 云端版本查询与推送刷入
          </p>
        </div>
        <div className="flex items-center gap-3">
          <Chip color={running ? "warning" : "success"} variant="soft" size="md">
            {running ? "运行中" : "就绪"}
          </Chip>
          {running && (
            <Button
              variant="secondary"
              size="md"
              onPress={() => {
                api.downgradeCancel()
                  .then(() => {
                    pushLog("warn", "已发送停止请求");
                    setProgressText("正在停止…");
                  })
                  .catch((e: Error) => pushLog("error", `停止失败：${e.message}`));
              }}
            >
              <StopCircle size={15} />
              停止
            </Button>
          )}
          <Button variant="secondary" size="md" onPress={() => run(true)} isPending={running}>
            {({ isPending }) => (
              <>
                {isPending ? <Spinner color="current" size="sm" /> : <Search size={15} />}
                {isPending ? "查询中…" : "只查询"}
              </>
            )}
          </Button>
          <Tooltip delay={0} isDisabled={packages.length > 0 || running}>
            <Button
              variant="primary"
              size="md"
              onPress={() => run(false)}
              isPending={running}
              isDisabled={packages.length === 0 && !running}
            >
              {({ isPending }) => (
                <>
                  {isPending ? <Spinner color="current" size="sm" /> : <Rocket size={15} />}
                  {isPending ? "降级中…" : "开始降级"}
                </>
              )}
            </Button>
            <Tooltip.Content><p>请先「只查询」获取云端版本</p></Tooltip.Content>
          </Tooltip>
        </div>
      </div>

      <div className="grid grid-cols-[minmax(0,1fr)_320px] gap-4">
        {/* Main column: downgradable versions */}
        <Card className="flex min-w-0 flex-col">
          <Card.Header className="flex items-center justify-between gap-2">
            <h2 className="card__title flex items-center gap-2 text-[15px]">
              <Package size={16} className="text-accent" /> 可降级版本
            </h2>
            {selected && (
              <Chip color="accent" variant="soft" size="sm">
                已选：{selected.colorosVersion}
              </Chip>
            )}
          </Card.Header>
          <Card.Content className="min-h-0 flex-1 overflow-auto">
            {packages.length === 0 ? (
              <PageEmpty
                icon={<Package size={22} />}
                title="暂无可降级版本"
                hint="点击页头「只查询」获取云端可降级版本"
              />
            ) : (
              <Table aria-label="可降级版本">
                <Table.ScrollContainer>
                  <Table.Content
                    selectionMode="single"
                    className="min-w-[640px] text-[12.5px]"
                    selectedKeys={selectedIndex != null ? [String(selectedIndex)] : []}
                    onSelectionChange={onSelectionChange}
                  >
                    <Table.Header>
                      <Table.Column isRowHeader>#</Table.Column>
                      <Table.Column>ColorOS 版本</Table.Column>
                      <Table.Column>安卓版本</Table.Column>
                      <Table.Column>OTA 版本</Table.Column>
                      <Table.Column>大小</Table.Column>
                      <Table.Column>操作</Table.Column>
                    </Table.Header>
                    <Table.Body items={packages}>
                      {(p) => (
                        <Table.Row id={String(p.index)}>
                          <Table.Cell className="text-foreground/50">{p.index}</Table.Cell>
                          <Table.Cell className="font-medium">{p.colorosVersion}</Table.Cell>
                          <Table.Cell className="text-foreground/60">{p.androidVersionDisplay || "-"}</Table.Cell>
                          <Table.Cell className="text-foreground/60">{p.otaVersion || "-"}</Table.Cell>
                          <Table.Cell className="text-foreground/60">{p.sizeGb ? `${p.sizeGb.toFixed(1)} GB` : "-"}</Table.Cell>
                          <Table.Cell>
                            <Button variant="ghost" size="sm" onPress={() => copyLink(p)}>
                              <Link2 size={13} />
                              下载链接
                            </Button>
                          </Table.Cell>
                        </Table.Row>
                      )}
                    </Table.Body>
                  </Table.Content>
                </Table.ScrollContainer>
              </Table>
            )}
          </Card.Content>
        </Card>

        {/* Right side column: downgrade config (compact form) */}
        <Card>
          <Card.Header>
            <h2 className="card__title flex items-center gap-2 text-[15px]">
              <FolderOpen size={16} className="text-accent" /> 降级配置
            </h2>
          </Card.Header>
          <Card.Content className="flex flex-col gap-3">
            {compactField("下载目录", downloadDir, setDownloadDir, pickDir)}
            {compactField("本地推送文件（可选 ZIP/OZIP）", pushFile, setPushFile, pickPushFile)}
            <div className="flex items-end gap-2">
              <TextField value={apkPath} onChange={setApkPath} isReadOnly className="min-w-0 flex-1">
                <Label>降级助手 APK（默认 OTA_113.apk）</Label>
                <Input placeholder="选择 APK" />
              </TextField>
              <Button variant="ghost" size="sm" onPress={pickApk} className="shrink-0">
                <FileText size={14} />
                浏览
              </Button>
            </div>
            <Button variant="ghost" size="sm" onPress={openApkLink}>
              <Link2 size={14} />
              下载助手 APK
            </Button>
            <p className="border-t border-foreground/10 pt-2 text-[12px] text-foreground/50">
              查询云端版本 → 下载 → 推送助手 APK → 推包完成降级
            </p>
          </Card.Content>
        </Card>
      </div>

      {/* Bottom full-width log bar */}
      <div className="shrink-0 overflow-hidden rounded-2xl border border-foreground/10 bg-foreground/[0.03]">
        <div className="flex items-center justify-between px-3 pt-2">
          <span className="flex items-center gap-2 text-[13px] font-semibold">
            <FileText size={14} className="text-accent" /> 日志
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
          className="mono-log h-44 overflow-y-auto p-3 text-[11.5px] leading-relaxed"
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

      {/* Bottom: progress */}
      <div className="flex items-center gap-4 rounded-2xl border border-foreground/10 bg-surface p-3">
        <div className="flex-1">
          <ProgressBar value={progress} color={progress >= 100 ? "success" : "accent"} size="md" />
        </div>
        <span className="max-w-[220px] truncate text-[12px] font-medium text-foreground/55">
          {progressText}
        </span>
      </div>
      <ConfirmDialog spec={confirmState} onClose={() => setConfirmState(null)} />
    </div>
  );
}
