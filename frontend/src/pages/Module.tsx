import { useCallback, useEffect, useMemo, useRef, useState } from "react";
import {
  Button,
  Card,
  Checkbox,
  Chip,
  Input,
  Label,
  ProgressBar,
  TextField,
  Tooltip,
} from "@heroui/react";

import {
  AppWindow,
  Download,
  FileText,
  FolderOpen,
  PackageOpen,
  Shield,
  StopCircle,
  Trash2,
  Upload,
} from "lucide-react";
import { PageEmpty } from "../components/PageEmpty";
import ConfirmDialog, { ConfirmSpec } from "../components/ConfirmDialog";
import { api, onHostEvent } from "../lib/api";
import { clampPercent } from "../lib/percent";
import { startDoneWatchdog, moduleDoneMatchesTag } from "../lib/awaitDone";
import { LongTaskSession } from "../lib/longTaskSession";

interface LogLine {
  level: "info" | "success" | "warn" | "error";
  text: string;
  ts: number;
}

interface ModuleFile {
  path: string;
  name: string;
  selected: boolean;
}

// Hide scheme (labels carried over from the legacy HiddenEnvironmentView)
const SCHEMES = [
  { id: "alpha28", label: "Magisk Alpha方案", desc: "28101~28104" },
  { id: "alpha29", label: "Magisk Alpha方案", desc: "29000~最新" },
  { id: "suki-lkm", label: "SUkiSU LKM方案", desc: "≥4.0（KernelSU适用≥3.0）" },
  { id: "suki-gki", label: "SUkiSU GKI/Built-in方案", desc: "≥3.18" },
];

// Detection apps (labels from the legacy HiddenEnvironmentView quick-install area; selected by default)
const DETECT_APPS = [
  "Momo",
  "密钥认证",
  "Hunter",
  "春秋检测",
  "MT管理器",
  "RURU",
  "紫色放大镜",
  "Luna",
  "应用检测",
];

export default function Module() {
  const [zipPath, setZipPath] = useState("");
  const [schemes, setSchemes] = useState<Record<string, boolean>>({});
  const [extraLsp, setExtraLsp] = useState(false);
  const [rescueModule, setRescueModule] = useState(false);
  const [detectApps, setDetectApps] = useState<Record<string, boolean>>(
    Object.fromEntries(DETECT_APPS.map((a) => [a, true]))
  );
  const [modules, setModules] = useState<ModuleFile[]>([]);
  const [hiddenProgress, setHiddenProgress] = useState(0);
  const [busy, setBusy] = useState(false);
  const [pkgUrl, setPkgUrl] = useState<string | null>(null);
  const [pkgNote, setPkgNote] = useState("");
  const [logs, setLogs] = useState<LogLine[]>([]);
  const logRef = useRef<HTMLDivElement>(null);
  const [confirmState, setConfirmState] = useState<ConfirmSpec | null>(null);
  const busyOperationRef = useRef<string | null>(null);
  const session = useMemo(() => new LongTaskSession(), []);

  const pushLog = useCallback((level: LogLine["level"], text: string) => {
    setLogs((l) => [...l.slice(-499), { level, text, ts: Date.now() }]);
  }, []);

  // If the accepted cancel is never confirmed within the grace window, release
  // the busy gate with an explicit unknown-status message instead of claiming
  // the task was cancelled or completed.
  const releaseAfterUnconfirmedCancel = useCallback(() => {
    session.release();
    busyOperationRef.current = null;
    setBusy(false);
    pushLog("warn", "取消未获确认，后台状态未知");
  }, [pushLog, setBusy, session]);

  const requestModuleCancel = useCallback(async (): Promise<boolean> => {
    try {
      const r = await api.moduleCancel();
      if (r?.ok) {
        session.acceptCancel();
        pushLog("warn", "已请求取消，等待完成回执");
        session.armCancelFallback(60_000, releaseAfterUnconfirmedCancel);
        return true;
      }
    } catch {
      // Fall through to the unknown-status message below.
    }
    // The host reported no accepted cancellation (or the call failed): release
    // every pending timer and the busy gate instead of leaving the page spinning.
    session.rejectCancel();
    busyOperationRef.current = null;
    setBusy(false);
    pushLog("warn", "取消未获确认，后台状态未知");
    return false;
  }, [pushLog, releaseAfterUnconfirmedCancel, setBusy, session]);

  const onWatchdogTimeout = useCallback(async () => {
    await requestModuleCancel();
  }, [requestModuleCancel]);

  const armModuleWatchdog = useCallback(() => {
    session.setWatchdog(startDoneWatchdog("module", onWatchdogTimeout));
  }, [onWatchdogTimeout, session]);

  const bumpModuleWatchdog = useCallback(() => {
    if (!session.acceptsProgress()) return;
    session.refreshWatchdog(() => startDoneWatchdog("module", onWatchdogTimeout));
  }, [onWatchdogTimeout, session]);

  // Clear the pending watchdog and fallback when the page unmounts.
  useEffect(() => () => session.dispose(), [session]);

  useEffect(() => {
    logRef.current?.scrollTo({ top: logRef.current.scrollHeight });
  }, [logs]);

  // Subscribe to low-level events: log(channel=module) live logs, progress hide-ROOT progress, module.done flow end
  useEffect(() => {
    return onHostEvent((ev) => {
      if (ev.method === "log") {
        const e = ev.args as { level?: string; message?: string; channel?: string } | null | undefined;
        if (e?.channel === "module") {
          pushLog((e?.level as LogLine["level"]) || "info", e?.message || "");
        }
      }
      if (ev.method === "progress") {
        const p = ev.args as { percent?: number } | null | undefined;
        if (typeof p?.percent === "number") setHiddenProgress(clampPercent(p.percent));
        bumpModuleWatchdog();
      }
      if (ev.method === "module.done") {
        const d = ev.args as { ok?: boolean; operationId?: number; epoch?: string; error?: string; installed?: number; failed?: number; missing?: number; subOperation?: string } | null | undefined;
        if (d?.subOperation && d.subOperation !== busyOperationRef.current) return;
        const matches =
          typeof d?.operationId === "number"
            ? session.activeId === d.operationId
            : moduleDoneMatchesTag(busyOperationRef.current, d?.subOperation);
        if (!matches) return;
        session.release();
        busyOperationRef.current = null;
        setBusy(false);
        if (d?.ok === false) {
          pushLog("error", `模块流程结束：${d?.error || `安装失败 ${d?.failed ?? 0}，缺失 ${d?.missing ?? 0}`}`);
        } else {
          setHiddenProgress((prev) => (prev > 0 ? 100 : prev));
          pushLog("success", "模块流程结束");
        }
      }
    });
  }, [pushLog, bumpModuleWatchdog, session]);

  // Select the hidden-environment resource package 7z (maps to the legacy SelectHiddenRootZipButton)
  const pickZip = async () => {
    const r = await api.filePick(
      "选择隐藏环境资源包",
      "7z 压缩包 (*.7z)|*.7z|所有文件 (*.*)|*.*"
    );
    if (r?.path) {
      setZipPath(r.path);
      pushLog("success", `隐藏环境资源包：${r.path}`);
    }
  };

  // Manually select module files (maps to the legacy SelectModuleButton; multiple files can be added in sequence)
  const pickModule = async () => {
    const r = await api.filePick(
      "选择模块文件",
      "模块包 (*.zip;*.magisk)|*.zip;*.magisk|所有文件 (*.*)|*.*"
    );
    if (r?.path) {
      const name = r.path.split(/[\\/]/).pop() || r.path;
      setModules((ms) => [...ms, { path: r.path, name, selected: true }]);
      pushLog("info", `已添加模块：${name}`);
    }
  };

  // Start hiding (primary action: 7z unpack -> su prefix mapping -> push -> install 1/2/3/5(+6/9).zip -> reboot)
  const startHiddenRoot = async () => {
    if (!zipPath) {
      pushLog("warn", "请先选择隐藏环境资源包 7z 文件");
      return;
    }
    const schemeIds = Object.keys(schemes).filter((k) => schemes[k]);
    setConfirmState({
      title: "执行隐藏 ROOT 流程",
      description:
        `将解压资源包、向设备推送并安装隐藏环境模块，完成后重启设备。\n\n` +
        `⚠️ 该操作会修改设备系统模块并触发重启，可能导致无法开机；\n` +
        `请确认机型与资源包匹配、已备份数据且电量充足。`,
      confirmText: "HIDDEN-ROOT",
      confirmLabel: "开始隐藏",
      action: async () => {
        busyOperationRef.current = "hidden-root";
        setBusy(true);
        setHiddenProgress(0);
        pushLog("info", "提交隐藏 ROOT 流程…");
        try {
          const r = await api.moduleHiddenRoot({
            zipPath,
            schemes: schemeIds,
            extraLsp,
            rescueModule,
            confirm: "HIDDEN-ROOT",
          });
          if (!r.ok) throw new Error(r.error || "隐藏 ROOT 受理失败");
          if (typeof r.operationId === "number") session.start(r.operationId);
          armModuleWatchdog();
          pushLog("info", "隐藏 ROOT 任务已受理，等待后台流程完成");
        } catch (e) {
          session.release();
          busyOperationRef.current = null;
          pushLog("error", `隐藏 ROOT 失败：${(e as Error).message}`);
          setBusy(false);
        }
      },
    });
  };

  // Download the hidden-environment resource package V6.0 (returns the real Lanzou URL; the page collapses it to small text + an open button)
  const downloadPackage = async () => {
    setBusy(true);
    pushLog("info", "请求隐藏环境资源包 V6.0 地址…");
    try {
      const r = await api.moduleDownloadPackage();
      if (r.ok) {
        if (r.url) {
          setPkgUrl(r.url);
          pushLog("success", `资源包地址：${r.url}`);
        }
        if (r.note) setPkgNote(r.note);
      } else {
        pushLog("error", `获取资源包地址失败：${r.error || "未知错误"}`);
      }
    } catch (e) {
      pushLog("error", `获取资源包地址失败：${(e as Error).message}`);
    }
    setBusy(false);
  };

  const openPkgUrl = async () => {
    if (!pkgUrl) return;
    try {
      await api.shellOpenExternal(pkgUrl);
    } catch (e) {
      pushLog("error", `打开资源包地址失败：${(e as Error).message}`);
    }
  };

  // Quick-install detection apps (search the program directory for real APKs, then adb install -r)
  const installDetectApps = async () => {
    const apps = Object.keys(detectApps).filter((k) => detectApps[k]);
    if (apps.length === 0) {
      pushLog("warn", "请至少勾选一个检测应用");
      return;
    }
    setBusy(true);
    busyOperationRef.current = "detect-apps";
    pushLog("info", `准备安装 ${apps.length} 个检测应用…`);
    try {
      const r = await api.moduleInstallDetectApps(apps);
      if (!r.ok) throw new Error(r.error || "检测应用安装受理失败");
      if (typeof r.operationId === "number") session.start(r.operationId);
      armModuleWatchdog();
      pushLog("info", "检测应用安装任务已受理，等待后台完成");
    } catch (e) {
      session.release();
      busyOperationRef.current = null;
      pushLog("error", `检测应用安装失败：${(e as Error).message}`);
      setBusy(false);
    }
  };

  // Module install (adb push to /data/local/tmp -> su verify -> magisk --install-module)
  const startModuleInstall = () => {
    const selected = modules.filter((m) => m.selected);
    if (selected.length === 0) {
      pushLog("warn", "模块列表为空，请先添加模块文件");
      return;
    }
    setConfirmState({
      title: "安装 Magisk 模块",
      description:
        `将向设备推送并安装 ${selected.length} 个模块，安装过程会调用 su 与 Magisk。\n\n` +
        `⚠️ 模块与当前系统/Magisk 版本不兼容可能导致无法开机；\n` +
        `请确认已备份数据、模块来源可信且电量充足。`,
      confirmText: "MODULE-INSTALL",
      confirmLabel: "开始安装",
      action: async () => {
        setBusy(true);
        busyOperationRef.current = "install";
        pushLog("info", `开始安装 ${selected.length} 个模块，自动识别 ROOT 管理器…`);
        try {
          const r = await api.moduleInstall(
            selected.map((m) => m.path),
            "MODULE-INSTALL"
          );
          if (!r.ok) throw new Error(r.error || "模块安装受理失败");
          if (typeof r.operationId === "number") session.start(r.operationId);
          armModuleWatchdog();
          pushLog("info", "模块安装任务已受理，等待后台完成");
        } catch (e) {
          session.release();
          busyOperationRef.current = null;
          pushLog("error", `模块安装失败：${(e as Error).message}`);
          setBusy(false);
        }
      },
    });
  };

  return (
    <div className="mx-auto max-w-[1400px] px-6 py-6">
      {/* Header: left title + right status chip group */}
      <div className="mb-6 flex items-start justify-between">
        <div>
          <h1 className="page-title">模块专区</h1>
          <p className="page-subtitle">Magisk 与隐藏环境</p>
        </div>
        <div className="flex items-center gap-3">
          <Chip color={zipPath ? "success" : "default"} variant="soft" size="md">
            {zipPath ? "资源包已选择" : "资源包未选择"}
          </Chip>
          <Button
            variant="danger"
            size="md"
            onPress={() => void requestModuleCancel()}
            isDisabled={!busy}
          >
            <StopCircle size={15} />
            取消任务
          </Button>
        </div>
      </div>

      <div className="flex flex-col gap-4">
        {/* Primary card: hide ROOT (core task) */}
        <Card>
          <Card.Header className="flex items-center justify-between gap-2">
            <h2 className="card__title flex items-center gap-2 text-[15px]">
              <Shield size={16} className="text-accent" /> 隐藏ROOT
            </h2>
            <Button variant="primary" size="md" onPress={startHiddenRoot} isDisabled={busy || !zipPath}>
              <Upload size={15} />
              开始隐藏
            </Button>
          </Card.Header>
          <Card.Content className="flex flex-col gap-4">
            {/* Resource directory: browse button and input on the right of the same row */}
            <div className="flex items-center gap-2">
              <TextField value={zipPath} onChange={setZipPath} isReadOnly className="flex-1">
                <Label>资料目录</Label>
                <Input placeholder="请选择隐藏环境资源包7z文件" />
              </TextField>
              <Button variant="ghost" size="sm" onPress={pickZip}>
                <FolderOpen size={14} />
                浏览
              </Button>
            </div>

            {/* Hide scheme: compact 2 columns */}
            <div>
              <div className="mb-2 text-[13px] font-semibold">隐藏方案</div>
              <div className="grid grid-cols-2 gap-x-4 gap-y-1.5">
                {SCHEMES.map((s) => (
                  <Checkbox
                    key={s.id}
                    id={s.id}
                    isSelected={!!schemes[s.id]}
                    onChange={(v) => setSchemes((p) => ({ ...p, [s.id]: v }))}
                  >
                    <Checkbox.Content>
                      <Checkbox.Control>
                        <Checkbox.Indicator />
                      </Checkbox.Control>
                      <span>
                        {s.label}
                        <span className="ml-1.5 text-[11.5px] text-foreground/45">{s.desc}</span>
                      </span>
                    </Checkbox.Content>
                  </Checkbox>
                ))}
              </div>
            </div>

            <div className="flex items-center gap-2">
              <Checkbox id="extra-lsp" isSelected={extraLsp} onChange={setExtraLsp}>
                <Checkbox.Content>
                  <Checkbox.Control>
                    <Checkbox.Indicator />
                  </Checkbox.Control>
                  额外安装LSP
                </Checkbox.Content>
              </Checkbox>
            </div>

            {/* Progress */}
            <div className="flex items-center gap-3">
              <ProgressBar value={hiddenProgress} color="accent" size="sm" className="flex-1" />
              <span className="text-[11.5px] text-foreground/45">
                {hiddenProgress > 0 ? `${hiddenProgress}%` : "等待开始"}
              </span>
            </div>

            <p className="text-[12px] text-foreground/50">
              本功能建议线刷后搭配KernelSU使用，本界面特别鸣谢@王听 @月饼 开发
            </p>

            {/* Download resource package: collapsed to a small-text row */}
            <div className="flex flex-wrap items-center gap-2">
              <Button variant="secondary" size="sm" onPress={downloadPackage} isDisabled={busy}>
                <Download size={14} />
                获取资源包下载地址
              </Button>
            </div>
            {pkgUrl && (
              <div className="flex items-center gap-2 rounded-xl bg-foreground/[0.03] px-3 py-2">
                <Download size={13} className="shrink-0 text-foreground/40" />
                <span
                  className="min-w-0 flex-1 truncate text-[11.5px] text-foreground/55"
                  title={pkgUrl}
                >
                  {pkgUrl}
                </span>
                <Button variant="outline" size="sm" onPress={openPkgUrl}>
                  打开
                </Button>
              </div>
            )}
            {pkgNote && <p className="text-[11.5px] text-foreground/45">{pkgNote}</p>}

            {/* Dangerous/optional items kept separate from the primary action */}
            <div className="mt-1 border-t border-foreground/10 pt-3">
              <Checkbox id="rescue-module" isSelected={rescueModule} onChange={setRescueModule}>
                <Checkbox.Content>
                  <Checkbox.Control>
                    <Checkbox.Indicator />
                  </Checkbox.Control>
                  添加救砖模块（危险：将写入救砖分区，谨慎勾选）
                </Checkbox.Content>
              </Checkbox>
            </div>
          </Card.Content>
        </Card>

        {/* Secondary card: quick install */}
        <Card>
          <Card.Header>
            <h2 className="card__title flex items-center gap-2 text-[15px]">
              <AppWindow size={16} className="text-accent" /> 快捷安装（检测应用）
            </h2>
          </Card.Header>
          <Card.Content className="flex flex-col gap-3">
            <div className="grid grid-cols-3 gap-x-4 gap-y-1.5">
              {DETECT_APPS.map((a) => (
                <Checkbox
                  key={a}
                  id={`detect-${a}`}
                  isSelected={!!detectApps[a]}
                  onChange={(v) => setDetectApps((p) => ({ ...p, [a]: v }))}
                >
                  <Checkbox.Content>
                    <Checkbox.Control>
                      <Checkbox.Indicator />
                    </Checkbox.Control>
                    {a}
                  </Checkbox.Content>
                </Checkbox>
              ))}
            </div>
            <div className="flex justify-end">
              <Button variant="primary" size="md" onPress={installDetectApps} isDisabled={busy}>
                <AppWindow size={15} />
                开始安装
              </Button>
            </div>
          </Card.Content>
        </Card>

        {/* Secondary card: module install */}
        <Card>
          <Card.Header>
            <h2 className="card__title flex items-center gap-2 text-[15px]">
              <PackageOpen size={16} className="text-accent" /> 模块安装
            </h2>
          </Card.Header>
          <Card.Content className="flex flex-col gap-3">
            <div className="flex items-center gap-2">
              <Button variant="secondary" size="sm" onPress={pickModule}>
                <FolderOpen size={14} />
                选择模块
              </Button>
              <Button
                variant="secondary"
                size="sm"
                onPress={() => setModules([])}
                isDisabled={modules.length === 0}
              >
                清空列表
              </Button>
              <span className="ml-auto text-[11.5px] text-foreground/40">
                点击"选择模块"添加 zip（可依次多选）
              </span>
            </div>

            {modules.length === 0 ? (
              <div className="flex min-h-32 flex-col items-center justify-center gap-2 rounded-xl border border-dashed border-foreground/15 text-center">
                <PackageOpen size={22} className="text-foreground/25" />
                <p className="text-[12.5px] text-foreground/45">
                  尚未添加模块 · 点击"选择模块"添加 zip（可依次多选）
                </p>
              </div>
            ) : (
              <div className="flex flex-col gap-1.5">
                {modules.map((m, i) => (
                  <div
                    key={`${m.path}-${i}`}
                    className="flex items-center gap-2.5 rounded-xl border border-foreground/10 bg-surface px-3 py-2 transition-colors hover:bg-accent/5"
                  >
                    <Checkbox
                      id={`mod-${i}`}
                      isSelected={m.selected}
                      onChange={(v) =>
                        setModules((ms) => ms.map((x, j) => (j === i ? { ...x, selected: v } : x)))
                      }
                      aria-label="选择模块"
                    >
                      <Checkbox.Content>
                        <Checkbox.Control>
                          <Checkbox.Indicator />
                        </Checkbox.Control>
                      </Checkbox.Content>
                    </Checkbox>
                    <PackageOpen size={14} className="shrink-0 text-foreground/40" />
                    <span className="min-w-0 flex-1 truncate text-[12.5px]" title={m.path}>
                      {m.name}
                    </span>
                    <Button
                      variant="ghost"
                      size="sm"
                      isIconOnly
                      aria-label="移除"
                      onPress={() => setModules((ms) => ms.filter((_, j) => j !== i))}
                    >
                      <Trash2 size={13} />
                    </Button>
                  </div>
                ))}
              </div>
            )}

            <Button
              variant="primary"
              size="md"
              fullWidth
              onPress={startModuleInstall}
              isDisabled={busy || modules.length === 0}
            >
              <Upload size={15} />
              开始安装模块
            </Button>
          </Card.Content>
        </Card>

        {/* Log area: full-width bottom strip */}
        <div className="shrink-0 rounded-2xl border border-foreground/10 bg-surface">
          <div className="flex items-center justify-between border-b border-foreground/10 px-4 py-2.5">
            <span className="flex items-center gap-2 text-[13px] font-medium">
              <FileText size={15} className="text-accent" /> 执行日志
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
            className="mono-log h-48 overflow-y-auto bg-foreground/[0.03] px-4 py-3 text-[11.5px] leading-relaxed"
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
      <ConfirmDialog spec={confirmState} onClose={() => setConfirmState(null)} />
    </div>
  );
}
