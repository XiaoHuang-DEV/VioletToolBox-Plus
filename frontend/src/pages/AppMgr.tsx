import { useCallback, useEffect, useRef, useState } from "react";
import {
  Button,
  Card,
  Chip,
  Pagination,
  ProgressBar,
  Separator,
  Table,
  Tabs,
  Tooltip,
  SearchField,
} from "@heroui/react";



import {
  Package,
  RefreshCw,
  Upload,
  Trash2,
  FolderOutput,
} from "lucide-react";
import { PageEmpty } from "../components/PageEmpty";
import ConfirmDialog, { ConfirmSpec } from "../components/ConfirmDialog";
import { api, onHostEvent } from "../lib/api";
import type { DeviceInfo } from "../lib/api";
import { validateDeviceRemotePath } from "../lib/devicePath";

interface LogLine {
  level: "info" | "success" | "warn" | "error";
  text: string;
}

interface AppRow {
  pkg: string;
  appName?: string;
  version?: string;
}

const isSafePackageName = (value: string) =>
  value.length > 0 &&
  value.length <= 255 &&
  /^[A-Za-z0-9_]+(?:\.[A-Za-z0-9_]+)*$/.test(value);

interface ToolPaths {
  adb: string;
  fastboot: string;
  toolsDir: string | null;
}

type ListMode = "all" | "system" | "third" | "frozen";

// Package list flags: -s = system, -3 = third-party, -d = disabled (frozen).
const LIST_FLAG: Record<ListMode, string> = {
  all: "",
  system: "-s",
  third: "-3",
  frozen: "-d",
};

const PAGE_SIZE = 20;

export default function AppMgr() {
  const [dev, setDev] = useState<DeviceInfo | null>(null);
  const [tools, setTools] = useState<ToolPaths | null>(null);
  const [mode, setMode] = useState<ListMode>("all");
  const [rows, setRows] = useState<AppRow[]>([]);
  const [selectedPkg, setSelectedPkg] = useState<Set<string>>(new Set());
  const [search, setSearch] = useState("");
  const [page, setPage] = useState(1);
  const [busy, setBusy] = useState(false);
  const [reading, setReading] = useState(false);
  const [confirmState, setConfirmState] = useState<ConfirmSpec | null>(null);
  const [progress, setProgress] = useState(0);
  const [logs, setLogs] = useState<LogLine[]>([]);
  const logRef = useRef<HTMLDivElement>(null);
  const readSeqRef = useRef(0);

  const pushLog = useCallback((level: LogLine["level"], text: string) => {
    setLogs((l) => [...l.slice(-499), { level, text }]);
  }, []);

  useEffect(() => {
    logRef.current?.scrollTo({ top: logRef.current.scrollHeight });
  }, [logs]);

  useEffect(() => {
    (async () => {
      try {
        setDev(await api.deviceRefresh());
      } catch {
        setDev(null);
      }
      try {
        setTools(await api.toolPaths());
      } catch {
        setTools(null);
      }
    })();
  }, []);

  useEffect(() => {
    return onHostEvent((ev) => {
      if (ev.method === "log") {
        const e = ev.args as { channel?: string; level?: string; message?: string } | null | undefined;
        if (e?.channel === "appmgr") {
          pushLog((e?.level as LogLine["level"]) || "info", e?.message || "");
        }
      }
    });
  }, [pushLog]);

  const serialArgs = (): string[] => (dev?.serial ? ["-s", dev.serial] : []);

  const ensureReady = (): boolean => {
    if (!tools?.adb) {
      pushLog("error", "未找到 adb 工具（platform-tools）");
      return false;
    }
    if (!dev?.connected) {
      pushLog("warn", "设备未连接，请先连接 ADB 设备");
      return false;
    }
    return true;
  };

  // Read the list: run adb shell pm list packages, strip the "package:" prefix line by line.
  const readList = async (nextMode?: ListMode) => {
    const m = nextMode ?? mode;
    if (!ensureReady()) return;
    const seq = ++readSeqRef.current;
    setReading(true);
    setRows([]);
    pushLog("info", `正在读取应用列表 (pm list packages ${LIST_FLAG[m]})...`);
    try {
      const args = [...serialArgs(), "shell", "pm", "list", "packages"];
      if (LIST_FLAG[m]) args.push(LIST_FLAG[m]);
      const r = await api.exec(tools!.adb, args);
      if (seq !== readSeqRef.current) return;
      if (r.code !== 0) {
        pushLog("error", `读取列表失败 (exit ${r.code}): ${(r.err || r.out).trim()}`);
        return;
      }
      const pkgs = (r.out || "")
        .split(/\r?\n/)
        .map((s) => s.trim())
        .filter(Boolean)
        .map((line) => (line.startsWith("package:") ? line.slice("package:".length) : line))
        .filter((p) => p && !p.includes("Error") && isSafePackageName(p));
      setRows(pkgs.map((pkg) => ({ pkg })));
      pushLog("success", `读取到 ${pkgs.length} 个应用`);
      // aapt-arm-pie resolves app name and version (implemented in C#; fall back to the package name on failure).
      if (pkgs.length > 0) {
        pushLog("info", "正在解析应用名称与版本…");
        try {
          const resolved = await api.appResolveNames(pkgs);
          if (seq !== readSeqRef.current) return;
          const nameMap = new Map(
            (resolved || []).map((r) => [r.pkg, { appName: r.appName, version: r.version }])
          );
          setRows((rs) =>
            rs.map((x) => {
              const n = nameMap.get(x.pkg);
              return n ? { ...x, appName: n.appName, version: n.version } : x;
            })
          );
          pushLog("success", `已解析 ${nameMap.size} 个应用的名称/版本`);
        } catch (e) {
          if (seq === readSeqRef.current)
            pushLog("warn", `名称解析不可用，显示包名: ${(e as Error).message}`);
        }
      }
    } catch (e) {
      if (seq === readSeqRef.current)
        pushLog("error", `读取列表异常: ${(e as Error).message}`);
    } finally {
      if (seq === readSeqRef.current) setReading(false);
    }
  };

  const onTabChange = (k: string) => {
    const m = k as ListMode;
    setMode(m);
    setPage(1);
    void readList(m);
  };

  // Data layer: search filter (match app name + package name), then paginate (pageSize=20).
  const filtered = rows.filter((r) => {
    const q = search.toLowerCase();
    return (
      r.pkg.toLowerCase().includes(q) ||
      (r.appName || "").toLowerCase().includes(q)
    );
  });
  const totalPages = Math.max(1, Math.ceil(filtered.length / PAGE_SIZE));
  const safePage = Math.min(page, totalPages);
  const pageRows = filtered.slice((safePage - 1) * PAGE_SIZE, safePage * PAGE_SIZE);

  // Table selection: selectedKeys holds only current-page rows; the selected set accumulates across pages keyed by package name.
  const tableSelectedKeys = new Set(
    pageRows.filter((r) => selectedPkg.has(r.pkg)).map((r) => r.pkg)
  );

  const onTableSelectionChange = (keys: "all" | Set<unknown>) => {
    setSelectedPkg((prev) => {
      const next = new Set(prev);
      const pageKeys = pageRows.map((r) => r.pkg);
      pageKeys.forEach((k) => next.delete(k));
      if (keys === "all") {
        pageKeys.forEach((k) => next.add(k));
      } else {
        keys.forEach((k) => next.add(String(k)));
      }
      return next;
    });
  };

  const selectedCount = selectedPkg.size;
  const selectedRows = rows.filter((r) => selectedPkg.has(r.pkg));

  // Install APK: dedicated app.rootInstall channel (backend verifies file exists, .apk extension and confirmation phrase).
  const installApk = async () => {
    if (busy) return;
    if (!ensureReady()) return;
    const picked = await api.filePick(
      "选择 APK 安装包",
      "APK 安装包 (*.apk;*.apk.*)|*.apk;*.apk.*|所有文件 (*.*)|*.*"
    );
    if (!picked?.path) return;
    const apkPath = picked.path;
    setBusy(true);
    setProgress(0);
    pushLog("info", `正在安装: ${apkPath}`);
    try {
      const r = await api.appRootInstall(apkPath);
      if (r?.ok) {
        setProgress(100);
        pushLog("success", `安装成功: ${apkPath}`);
      } else {
        pushLog("error", `安装失败: ${r?.error || "未知错误"}`);
      }
    } catch (e) {
      pushLog("error", `安装异常: ${(e as Error).message}`);
    }
    setBusy(false);
  };

  // Uninstall selected: after the dialog, run pm uninstall one by one; the backend shell guard re-checks the package name per command.
  const runUninstall = async () => {
    if (busy) return;
    const picks = selectedRows;
    setBusy(true);
    let ok = 0;
    let fail = 0;
    for (let i = 0; i < picks.length; i++) {
      const pkg = picks[i].pkg;
      if (!isSafePackageName(pkg)) {
        pushLog("warn", `跳过非法包名: ${pkg}`);
        continue;
      }
      pushLog("info", `正在卸载 (${i + 1}/${picks.length}): ${pkg}`);
      try {
        // Controlled shell channel: cmd.exec blocks any install/uninstall-family
        // verb; the backend shell guard accepts `pm uninstall <pkg>` and revalidates
        // the package name there.
        const r = await api.basicAdbExec(`pm uninstall ${pkg}`, { confirm: "ADB-UNINSTALL" });
        if (r.ok && /success/i.test(r.out)) {
          ok++;
          pushLog("success", `卸载成功: ${pkg}`);
          setRows((rs) => rs.filter((x) => x.pkg !== pkg));
          setSelectedPkg((prev) => {
            const next = new Set(prev);
            next.delete(pkg);
            return next;
          });
        } else {
          fail++;
          pushLog("error", `卸载失败: ${pkg} - ${(r.out || "未知错误").trim()}`);
        }
      } catch (e) {
        fail++;
        pushLog("error", `卸载异常: ${pkg} - ${(e as Error).message}`);
      }
    }
    pushLog(fail === 0 ? "success" : "warn", `卸载完成：成功 ${ok}，失败 ${fail}`);
    setBusy(false);
  };

  const requestUninstallSelected = () => {
    if (busy) return;
    if (!ensureReady()) return;
    const picks = selectedRows;
    if (picks.length === 0) {
      pushLog("warn", "请在列表中勾选需要卸载的应用");
      return;
    }
    const lines = picks
      .slice(0, 20)
      .map((r) => (r.appName && r.appName !== r.pkg ? `${r.appName}（${r.pkg}）` : r.pkg))
      .join("\n");
    const overflow = picks.length > 20 ? `\n… 等共 ${picks.length} 个应用` : "";
    setConfirmState({
      title: `卸载所选应用（${picks.length} 个）`,
      description:
        `将通过 adb shell pm uninstall 卸载以下应用，卸载后其应用数据将被移除且不可恢复：\n\n` +
        `${lines}${overflow}\n\n` +
        `⚠️ 请确认已备份应用数据，且当前连接的是目标设备；包名由后端 shell 守卫再次校验。`,
      confirmText: "ADB-UNINSTALL",
      confirmLabel: "确认卸载",
      action: () => void runUninstall(),
    });
  };

  // Extract APK: pm path locates the device path, then adb pull to the chosen directory.
  const extractSelected = async () => {
    if (busy) return;
    if (!ensureReady()) return;
    const picks = selectedRows;
    if (picks.length === 0) {
      pushLog("warn", "请勾选要提取的应用");
      return;
    }
    const dest = await api.folderPick("选择 APK 保存目录");
    if (!dest?.path) return;
    setBusy(true);
    setProgress(0);
    for (let i = 0; i < picks.length; i++) {
      const pkg = picks[i].pkg;
      if (!isSafePackageName(pkg)) {
        pushLog("warn", `跳过非法包名: ${pkg}`);
        continue;
      }
      try {
        const pathR = await api.exec(tools!.adb, [
          ...serialArgs(),
          "shell",
          "pm",
          "path",
          pkg,
        ]);
        const deviceApkPath = (pathR.out || "")
          .split(/\r?\n/)
          .map((s) => s.trim())
          .find((l) => l.startsWith("package:"))
          ?.slice("package:".length);
        if (!deviceApkPath) {
          pushLog("error", `未找到安装包路径: ${pkg}`);
          continue;
        }
        if (!validateDeviceRemotePath(deviceApkPath).ok) {
          pushLog("error", `设备返回的 APK 路径非法，已拒绝拉取: ${deviceApkPath}`);
          continue;
        }
        pushLog("info", `提取 (${i + 1}/${picks.length}): ${pkg} → ${dest.path}`);
        const pullR = await api.exec(tools!.adb, [
          ...serialArgs(),
          "pull",
          deviceApkPath,
          dest.path,
        ]);
        if (pullR.code === 0) {
          pushLog("success", `提取成功: ${pkg}`);
        } else {
          pushLog("error", `提取失败: ${pkg} - ${(pullR.err || pullR.out).trim()}`);
        }
        setProgress(Math.round(((i + 1) / picks.length) * 100));
      } catch (e) {
        pushLog("error", `提取异常: ${pkg} - ${(e as Error).message}`);
      }
    }
    setBusy(false);
  };

  // ── Dedicated app-management batch operations (backend validates package names
  // and enforces the per-operation confirm word; no generic shell write access) ──
  const runBatchOp = async (
    op: "freeze" | "unfreeze" | "clearData",
    confirm: string,
    label: string
  ) => {
    if (busy) return;
    const picks = selectedRows.filter((r) => isSafePackageName(r.pkg));
    if (picks.length === 0) {
      pushLog("warn", "请勾选合法包名的应用");
      return;
    }
    setBusy(true);
    setProgress(0);
    try {
      const call =
        op === "freeze" ? api.appFreeze : op === "unfreeze" ? api.appUnfreeze : api.appClearData;
      const r = await call(picks.map((p) => p.pkg), confirm);
      if (r) {
        pushLog(
          r.failed === 0 ? "success" : "warn",
          `${label}完成：成功 ${r.success}/${r.total}，失败 ${r.failed}`
        );
        r.failedTargets?.forEach((t) => pushLog("error", `${label}失败: ${t}`));
      }
    } catch (e) {
      pushLog("error", `${label}异常: ${(e as Error).message}`);
    }
    setBusy(false);
    void readList();
  };

  const requestFreeze = () => {
    if (busy) return;
    const picks = selectedRows;
    if (picks.length === 0) { pushLog("warn", "请勾选要冻结的应用"); return; }
    setConfirmState({
      title: `冻结所选应用（${picks.length} 个）`,
      description:
        `将通过 pm disable-user 冻结以下应用，冻结后不可启动，可解冻恢复：\n\n` +
        `${picks.slice(0, 20).map((r) => r.pkg).join("\n")}\n\n` +
        `包名由后端专用方法再次校验，确认词：APP-FREEZE。`,
      confirmText: "APP-FREEZE",
      confirmLabel: "确认冻结",
      action: () => void runBatchOp("freeze", "APP-FREEZE", "冻结"),
    });
  };

  const requestUnfreeze = () => {
    if (busy) return;
    const picks = selectedRows;
    if (picks.length === 0) { pushLog("warn", "请勾选要解冻的应用"); return; }
    setConfirmState({
      title: `解冻所选应用（${picks.length} 个）`,
      description:
        `将通过 pm enable 解冻以下应用：\n\n` +
        `${picks.slice(0, 20).map((r) => r.pkg).join("\n")}\n\n` +
        `包名由后端专用方法再次校验，确认词：APP-UNFREEZE。`,
      confirmText: "APP-UNFREEZE",
      confirmLabel: "确认解冻",
      action: () => void runBatchOp("unfreeze", "APP-UNFREEZE", "解冻"),
    });
  };

  const requestClearData = () => {
    if (busy) return;
    const picks = selectedRows;
    if (picks.length === 0) { pushLog("warn", "请勾选要清除数据的应用"); return; }
    setConfirmState({
      title: `清除应用数据（${picks.length} 个）`,
      description:
        `将通过 pm clear 清除以下应用的全部数据，此操作不可恢复：\n\n` +
        `${picks.slice(0, 20).map((r) => r.pkg).join("\n")}\n\n` +
        `⚠️ 请确认已备份重要数据；包名由后端专用方法再次校验，确认词：APP-CLEAR-DATA。`,
      confirmText: "APP-CLEAR-DATA",
      confirmLabel: "确认清除",
      action: () => void runBatchOp("clearData", "APP-CLEAR-DATA", "清除数据"),
    });
  };

  // MIUI system-updater freeze / restore: fixed package, dedicated methods.
  const requestFreezeMiuiUpdater = () => {
    if (busy) return;
    setConfirmState({
      title: "冻结小米系统更新",
      description:
        `将通过 pm uninstall -k --user 0 停用 com.android.updater，OTA 不再提示与下载；` +
        `应用数据保留，可通过「恢复系统更新」还原。\n\n确认词：MIUI-UPDATER-FREEZE。`,
      confirmText: "MIUI-UPDATER-FREEZE",
      confirmLabel: "确认冻结",
      action: async () => {
        setBusy(true);
        try {
          const r = await api.appFreezeMiuiUpdater("MIUI-UPDATER-FREEZE");
          pushLog(r?.ok ? "success" : "error", r?.ok ? "小米系统更新已冻结" : `冻结失败: ${r?.detail || "未知错误"}`);
        } catch (e) {
          pushLog("error", `冻结系统更新异常: ${(e as Error).message}`);
        }
        setBusy(false);
      },
    });
  };

  const requestRestoreMiuiUpdater = () => {
    if (busy) return;
    setConfirmState({
      title: "恢复小米系统更新",
      description:
        `将通过 cmd package install-existing 还原 com.android.updater。\n\n确认词：MIUI-UPDATER-RESTORE。`,
      confirmText: "MIUI-UPDATER-RESTORE",
      confirmLabel: "确认恢复",
      action: async () => {
        setBusy(true);
        try {
          const r = await api.appRestoreMiuiUpdater("MIUI-UPDATER-RESTORE");
          pushLog(r?.ok ? "success" : "error", r?.ok ? "小米系统更新已恢复" : `恢复失败: ${r?.detail || "未知错误"}`);
        } catch (e) {
          pushLog("error", `恢复系统更新异常: ${(e as Error).message}`);
        }
        setBusy(false);
      },
    });
  };

  // Batch APK install: multi-select, root probe once, root silent install with
  // adb install fallback; per-item success/failure summary.
  const installApks = async () => {
    if (busy) return;
    if (!ensureReady()) return;
    const picked = await api.filePickMany(
      "选择 APK 安装包",
      "APK 安装包 (*.apk;*.apk.*)|*.apk;*.apk.*|所有文件 (*.*)|*.*"
    );
    const files = picked?.paths ?? [];
    if (files.length === 0) return;
    setBusy(true);
    setProgress(0);
    try {
      const r = await api.appInstallApks(files, "INSTALL-ROOT");
      if (r) {
        pushLog(
          r.failed === 0 ? "success" : "warn",
          `批量安装完成：成功 ${r.success}/${r.total}，失败 ${r.failed}`
        );
        r.failedTargets?.forEach((t) => pushLog("error", `安装失败: ${t}`));
      }
    } catch (e) {
      pushLog("error", `批量安装异常: ${(e as Error).message}`);
    }
    setBusy(false);
  };

  // Pagination window (first/last page + current ±1, collapsed with ellipsis).
  const pageItems: (number | "e1" | "e2")[] = (() => {
    if (totalPages <= 7) {
      return Array.from({ length: totalPages }, (_, i) => i + 1);
    }
    if (safePage <= 4) return [1, 2, 3, 4, 5, "e1", totalPages];
    if (safePage >= totalPages - 3)
      return [1, "e1", totalPages - 4, totalPages - 3, totalPages - 2, totalPages - 1, totalPages];
    return [1, "e1", safePage - 1, safePage, safePage + 1, "e2", totalPages];
  })();

  return (
    <div className="mx-auto max-w-[1400px] px-6 py-6">
      {/* Header */}
      <div className="mb-4 flex items-start justify-between">
        <div>
          <h1 className="page-title">应用管理</h1>
          <p className="page-subtitle">
            已安装应用列表、APK 安装、卸载与提取
          </p>
        </div>
        <div className="flex items-center gap-2.5">
          <Chip color={dev?.connected ? "success" : "warning"} variant="soft" size="md">
            {rows.length > 0 ? `${rows.length} 个应用` : dev?.connected ? "未读取列表" : "未连接"}
          </Chip>
        </div>
      </div>

      {/* Main column: app list */}
      <Card className="flex min-h-[420px] flex-col">
        <Card.Header className="flex flex-wrap items-center justify-between gap-3">
          <h2 className="card__title flex items-center gap-2 text-[15px]">
            <Package size={16} className="text-accent" /> 应用列表
          </h2>
          <div className="flex flex-wrap items-center gap-3">
            <Tabs variant="secondary" className="w-auto shrink-0" selectedKey={mode} onSelectionChange={(k) => onTabChange(String(k))}>
              <Tabs.List>
                <Tabs.Tab id="all" className="whitespace-nowrap">全部</Tabs.Tab>
                <Tabs.Tab id="system" className="whitespace-nowrap">系统</Tabs.Tab>
                <Tabs.Tab id="third" className="whitespace-nowrap">第三方</Tabs.Tab>
                <Tabs.Tab id="frozen" className="whitespace-nowrap">已冻结</Tabs.Tab>
              </Tabs.List>
            </Tabs>
            <div className="w-44"><SearchField value={search} onChange={(v: string) => { setSearch(v); setPage(1); }} className="w-full"><SearchField.Group><SearchField.Input placeholder="搜索应用名 / 包名" /><SearchField.ClearButton /></SearchField.Group></SearchField></div>
            <Button variant="secondary" size="sm" onPress={() => void readList()} isPending={reading}>
              <RefreshCw size={14} />
              读取列表
            </Button>
          </div>
        </Card.Header>

        <Card.Content className="min-h-0 flex-1 overflow-auto">
          {filtered.length === 0 ? (
            <div className="flex h-full min-h-40 flex-col items-center justify-center gap-2 text-center">
              <Package size={22} className="text-foreground/25" />
              <p className="text-[12.5px] text-foreground/45">
                {rows.length === 0 ? "连接设备后点击「读取列表」" : "无匹配应用"}
              </p>
            </div>
          ) : (
            <Table>
              <Table.ScrollContainer>
                <Table.Content
                  aria-label="应用列表"
                  selectionMode="multiple"
                  className="text-[12.5px] min-w-[560px]"
                  selectedKeys={tableSelectedKeys}
                  onSelectionChange={onTableSelectionChange}
                >
                  <Table.Header>
                    <Table.Column isRowHeader>应用</Table.Column>
                    <Table.Column className="w-36">版本</Table.Column>
                  </Table.Header>
                  <Table.Body>
                    {pageRows.map((r) => (
                      <Table.Row key={r.pkg} id={r.pkg}>
                        <Table.Cell>
                          {r.appName && r.appName !== r.pkg ? (
                            <>
                              <div className="font-medium">{r.appName}</div>
                              <div className="mt-0.5 text-[11.5px] text-foreground/45">{r.pkg}</div>
                            </>
                          ) : (
                            <div>
                              <span className="text-foreground/55">{r.pkg}</span>
                              <span className="ml-1.5 text-[11px] text-foreground/35">名称未解析</span>
                            </div>
                          )}
                        </Table.Cell>
                        <Table.Cell className="text-foreground/60">{r.version || "-"}</Table.Cell>
                      </Table.Row>
                    ))}
                  </Table.Body>
                </Table.Content>
              </Table.ScrollContainer>
              {totalPages > 1 && (
                <Table.Footer className="flex items-center justify-between gap-3 px-3 py-2">
                  <span className="text-[12px] text-foreground/45">
                    第 {safePage}/{totalPages} 页 · 共 {filtered.length} 个
                  </span>
                  <Pagination size="sm">
                    <Pagination.Content>
                      <Pagination.Item>
                        <Pagination.Previous
                          isDisabled={safePage === 1}
                          onPress={() => setPage((p) => Math.max(1, p - 1))}
                        >
                          <Pagination.PreviousIcon />
                          <span>上一页</span>
                        </Pagination.Previous>
                      </Pagination.Item>
                      {pageItems.map((p) =>
                        p === "e1" || p === "e2" ? (
                          <Pagination.Item key={p}>
                            <Pagination.Ellipsis />
                          </Pagination.Item>
                        ) : (
                          <Pagination.Item key={p}>
                            <Pagination.Link
                              isActive={p === safePage}
                              onPress={() => setPage(p)}
                            >
                              {p}
                            </Pagination.Link>
                          </Pagination.Item>
                        )
                      )}
                      <Pagination.Item>
                        <Pagination.Next
                          isDisabled={safePage === totalPages}
                          onPress={() => setPage((p) => Math.min(totalPages, p + 1))}
                        >
                          <span>下一页</span>
                          <Pagination.NextIcon />
                        </Pagination.Next>
                      </Pagination.Item>
                    </Pagination.Content>
                  </Pagination>
                </Table.Footer>
              )}
            </Table>
          )}
        </Card.Content>

        <Card.Footer className="flex flex-wrap items-center gap-2 border-t border-foreground/10">
          <Button variant="primary" size="sm" onPress={installApk} isDisabled={busy}>
            <Upload size={13} />
            安装 APK
          </Button>
          <Button variant="secondary" size="sm" onPress={installApks} isDisabled={busy}>
            <Upload size={13} />
            批量安装 APK
          </Button>
          <Separator orientation="vertical" className="mx-1 h-5" />
          <Button variant="secondary" size="sm" onPress={requestFreeze} isDisabled={busy || selectedCount === 0}>
            冻结所选
          </Button>
          <Button variant="secondary" size="sm" onPress={requestUnfreeze} isDisabled={busy || selectedCount === 0}>
            解冻所选
          </Button>
          <Button variant="secondary" size="sm" onPress={requestClearData} isDisabled={busy || selectedCount === 0}>
            清除数据
          </Button>
          <Separator orientation="vertical" className="mx-1 h-5" />
          <Button variant="danger" size="sm" onPress={requestUninstallSelected} isDisabled={busy || selectedCount === 0}>
            <Trash2 size={13} />
            卸载所选{selectedCount > 0 ? ` (${selectedCount})` : ""}
          </Button>
          <Button variant="secondary" size="sm" onPress={extractSelected} isDisabled={busy || selectedCount === 0}>
            <FolderOutput size={13} />
            提取 APK
          </Button>
          <div className="flex items-center gap-2">
            <Button variant="ghost" size="sm" onPress={requestFreezeMiuiUpdater} isDisabled={busy}>
              冻结系统更新
            </Button>
            <Button variant="ghost" size="sm" onPress={requestRestoreMiuiUpdater} isDisabled={busy}>
              恢复系统更新
            </Button>
          </div>
          <span className="ml-auto text-[12px] text-foreground/45">
            {busy ? "执行中…" : `已选 ${selectedCount} 项`}
          </span>
        </Card.Footer>
      </Card>

      {/* Extract progress */}
      <div className="mt-3 flex items-center gap-4 rounded-2xl border border-foreground/10 bg-surface p-3">
        <span className="text-[12px] text-foreground/55">提取进度</span>
        <div className="flex-1">
          <ProgressBar value={progress} color={progress >= 100 ? "success" : "accent"} size="md" />
        </div>
        <span className="text-[11px] text-foreground/35">按提取件数计</span>
        <span className="text-[12px] font-medium text-foreground/55">
          {progress >= 100 ? "完成" : progress > 0 ? `${progress}%` : "待机"}
        </span>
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
          className="mono-log min-h-24 max-h-44 overflow-y-auto rounded-2xl border border-foreground/10 bg-foreground/[0.03] p-3 text-[11.5px] leading-relaxed"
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
