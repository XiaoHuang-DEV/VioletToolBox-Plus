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
import type { DeviceInfo, ToolStatus } from "../lib/api";
import { validateDeviceRemotePath } from "../lib/devicePath";
import { redactDetail, userMessage } from "../lib/userMessage";
import { useI18n } from "../i18n";
import { useLogLines, type LogLine } from "../lib/useLogLines";
import { ToolInstallNotice } from "../components/ToolInstallNotice";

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
  const { t } = useI18n();
  const [dev, setDev] = useState<DeviceInfo | null>(null);
  const [tools, setTools] = useState<ToolPaths | null>(null);
  const [adbReason, setAdbReason] = useState<string | null>(null);
  const [adbStatus, setAdbStatus] = useState<ToolStatus | null>(null);
  const [mode, setMode] = useState<ListMode>("all");
  const [rows, setRows] = useState<AppRow[]>([]);
  const [selectedPkg, setSelectedPkg] = useState<Set<string>>(new Set());
  const [search, setSearch] = useState("");
  const [page, setPage] = useState(1);
  const [busy, setBusy] = useState(false);
  const [reading, setReading] = useState(false);
  const [confirmState, setConfirmState] = useState<ConfirmSpec | null>(null);
  const [progress, setProgress] = useState(0);
  const { logs, pushLog, clearLogs } = useLogLines();
  const logRef = useRef<HTMLDivElement>(null);
  const readSeqRef = useRef(0);
  const modeRef = useRef<ListMode>("all");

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
    })();
  }, []);

  const loadToolStatus = useCallback(async () => {
    try {
      const status = await api.toolStatuses();
      const adb = status.tools.find((x) => x.name === "adb") ?? null;
      setAdbStatus(adb);
      setTools({ adb: adb?.resolvedPath ?? "" });
      setAdbReason(adb?.missingReason || adb?.hint || null);
    } catch {
      setAdbStatus(null);
      setTools(null);
      setAdbReason(null);
    }
  }, []);

  useEffect(() => {
    // loadToolStatus is shared with the install notice; setState updates run after
    // the awaited bridge call resolves.
    // eslint-disable-next-line react-hooks/set-state-in-effect
    void loadToolStatus();
  }, [loadToolStatus]);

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
      pushLog("error", adbReason || t("appMgr.error.adbMissing"));
      return false;
    }
    if (!dev?.connected) {
      pushLog("warn", t("transfer.log.deviceNotConnected"));
      return false;
    }
    return true;
  };

  // Read the list: run adb shell pm list packages, strip the "package:" prefix line by line.
  const readList = async (nextMode?: ListMode) => {
    const m = nextMode ?? modeRef.current;
    if (!ensureReady()) return;
    const seq = ++readSeqRef.current;
    setReading(true);
    setRows([]);
    setSelectedPkg(new Set());
    pushLog("info", t("appMgr.log.listing"));
    try {
      const args = [...serialArgs(), "shell", "pm", "list", "packages"];
      if (LIST_FLAG[m]) args.push(LIST_FLAG[m]);
      const r = await api.exec(tools!.adb, args);
      if (seq !== readSeqRef.current) return;
      if (r.code !== 0) {
        pushLog("error", t("appMgr.log.listFailed", { code: r.code, output: redactDetail((r.err || r.out).trim()) }));
        return;
      }
      const pkgs = (r.out || "")
        .split(/\r?\n/)
        .map((s) => s.trim())
        .filter(Boolean)
        .map((line) => (line.startsWith("package:") ? line.slice("package:".length) : line))
        .filter((p) => p && !p.includes("Error") && isSafePackageName(p));
      setRows(pkgs.map((pkg) => ({ pkg })));
      pushLog("success", t("appMgr.log.appsRead", { count: pkgs.length }));
      // aapt-arm-pie resolves app name and version (implemented in C#; fall back to the package name on failure).
      if (pkgs.length > 0) {
        pushLog("info", t("appMgr.log.resolvingNames"));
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
          pushLog("success", t("appMgr.log.namesResolved", { count: nameMap.size }));
        } catch (e) {
          if (seq === readSeqRef.current)
            pushLog("warn", t("appMgr.warn.nameResolveUnavailable", { error: userMessage((e as Error).message) }));
        }
      }
    } catch (e) {
      if (seq === readSeqRef.current)
        pushLog("error", t("appMgr.log.listError", { error: userMessage((e as Error).message) }));
    } finally {
      if (seq === readSeqRef.current) setReading(false);
    }
  };

  const onTabChange = (k: string) => {
    if (busy) return;
    const m = k as ListMode;
    modeRef.current = m;
    setMode(m);
    setPage(1);
    setSelectedPkg(new Set());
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
      t("appMgr.pick.apk"),
      t("appMgr.filter.apk")
    );
    if (!picked?.path) return;
    const apkPath = picked.path;
    setBusy(true);
    setProgress(0);
    pushLog("info", t("appMgr.log.installing"));
    try {
      const r = await api.appRootInstall(apkPath);
      if (r?.ok) {
        setProgress(100);
        pushLog("success", t("appMgr.log.installSuccess"));
      } else {
        pushLog("error", t("appMgr.log.installFailed", { error: userMessage(r?.error) || t("appMgr.log.unknownError") }));
      }
    } catch (e) {
      pushLog("error", t("appMgr.log.installError", { error: userMessage((e as Error).message) }));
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
        pushLog("warn", t("appMgr.warn.skipIllegalPkg", { pkg }));
        continue;
      }
      pushLog("info", t("appMgr.log.uninstalling", { index: i + 1, total: picks.length, pkg }));
      try {
        // Controlled shell channel: cmd.exec blocks any install/uninstall-family
        // verb; the backend shell guard accepts `pm uninstall <pkg>` and revalidates
        // the package name there.
        const r = await api.basicAdbExec(`pm uninstall ${pkg}`, { confirm: "ADB-UNINSTALL" });
        if (r.ok && /success/i.test(r.out)) {
          ok++;
          pushLog("success", t("appMgr.log.uninstallSuccess", { pkg }));
          setRows((rs) => rs.filter((x) => x.pkg !== pkg));
          setSelectedPkg((prev) => {
            const next = new Set(prev);
            next.delete(pkg);
            return next;
          });
        } else {
          fail++;
          pushLog("error", t("appMgr.log.uninstallFailed", { pkg, output: redactDetail((r.out || t("appMgr.log.unknownError")).trim()) }));
        }
      } catch (e) {
        fail++;
        pushLog("error", t("appMgr.log.uninstallError", { pkg, error: userMessage((e as Error).message) }));
      }
    }
    pushLog(fail === 0 ? "success" : "warn", t("appMgr.log.uninstallDone", { ok, fail }));
    setBusy(false);
  };

  const requestUninstallSelected = () => {
    if (busy) return;
    if (!ensureReady()) return;
    const picks = selectedRows;
    if (picks.length === 0) {
      pushLog("warn", t("appMgr.warn.pickUninstall"));
      return;
    }
    const lines = picks
      .slice(0, 20)
      .map((r) => (r.appName && r.appName !== r.pkg ? t("appMgr.dialog.appLabel", { name: r.appName, pkg: r.pkg }) : r.pkg))
      .join("\n");
    const overflow = picks.length > 20 ? t("appMgr.dialog.overflow", { count: picks.length }) : "";
    setConfirmState({
      title: t("appMgr.dialog.uninstallTitle", { count: picks.length }),
      description: t("appMgr.dialog.uninstallDesc", { lines, overflow }),
      confirmText: "ADB-UNINSTALL",
      confirmLabel: t("appMgr.confirmLabel.uninstall"),
      action: () => void runUninstall(),
    });
  };

  // Extract APK: pm path locates the device path, then adb pull to the chosen directory.
  const extractSelected = async () => {
    if (busy) return;
    if (!ensureReady()) return;
    const picks = selectedRows;
    if (picks.length === 0) {
      pushLog("warn", t("appMgr.warn.pickExtract"));
      return;
    }
    const dest = await api.folderPick(t("appMgr.pick.saveDir"));
    if (!dest?.path) return;
    setBusy(true);
    setProgress(0);
    for (let i = 0; i < picks.length; i++) {
      const pkg = picks[i].pkg;
      if (!isSafePackageName(pkg)) {
        pushLog("warn", t("appMgr.warn.skipIllegalPkg", { pkg }));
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
          pushLog("error", t("appMgr.error.noApkPath", { pkg }));
          continue;
        }
        if (!validateDeviceRemotePath(deviceApkPath).ok) {
          pushLog("error", t("appMgr.error.illegalApkPath", { path: deviceApkPath }));
          continue;
        }
        pushLog("info", t("appMgr.log.extracting", { index: i + 1, total: picks.length, pkg }));
        const pullR = await api.exec(tools!.adb, [
          ...serialArgs(),
          "pull",
          deviceApkPath,
          dest.path,
        ]);
        if (pullR.code === 0) {
          pushLog("success", t("appMgr.log.extractSuccess", { pkg }));
        } else {
          pushLog("error", t("appMgr.log.extractFailed", { pkg, output: redactDetail((pullR.err || pullR.out).trim()) }));
        }
        setProgress(Math.round(((i + 1) / picks.length) * 100));
      } catch (e) {
        pushLog("error", t("appMgr.log.extractError", { pkg, error: userMessage((e as Error).message) }));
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
      pushLog("warn", t("appMgr.warn.pickLegalPkg"));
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
          t("appMgr.log.batchDone", { label, success: r.success, total: r.total, failed: r.failed })
        );
        r.failedTargets?.forEach((target) => pushLog("error", t("appMgr.log.batchFailedItem", { label, target })));
      }
    } catch (e) {
      pushLog("error", t("appMgr.log.batchError", { label, error: userMessage((e as Error).message) }));
    }
    setBusy(false);
    void readList(modeRef.current);
  };

  const requestFreeze = () => {
    if (busy) return;
    const picks = selectedRows;
    if (picks.length === 0) { pushLog("warn", t("appMgr.warn.pickFreeze")); return; }
    setConfirmState({
      title: t("appMgr.dialog.freezeTitle", { count: picks.length }),
      description: t("appMgr.dialog.freezeDesc", { lines: picks.slice(0, 20).map((r) => r.pkg).join("\n") }),
      confirmText: "APP-FREEZE",
      confirmLabel: t("appMgr.confirmLabel.freeze"),
      action: () => void runBatchOp("freeze", "APP-FREEZE", t("appMgr.batch.freeze")),
    });
  };

  const requestUnfreeze = () => {
    if (busy) return;
    const picks = selectedRows;
    if (picks.length === 0) { pushLog("warn", t("appMgr.warn.pickUnfreeze")); return; }
    setConfirmState({
      title: t("appMgr.dialog.unfreezeTitle", { count: picks.length }),
      description: t("appMgr.dialog.unfreezeDesc", { lines: picks.slice(0, 20).map((r) => r.pkg).join("\n") }),
      confirmText: "APP-UNFREEZE",
      confirmLabel: t("appMgr.confirmLabel.unfreeze"),
      action: () => void runBatchOp("unfreeze", "APP-UNFREEZE", t("appMgr.batch.unfreeze")),
    });
  };

  const requestClearData = () => {
    if (busy) return;
    const picks = selectedRows;
    if (picks.length === 0) { pushLog("warn", t("appMgr.warn.pickClearData")); return; }
    setConfirmState({
      title: t("appMgr.dialog.clearDataTitle", { count: picks.length }),
      description: t("appMgr.dialog.clearDataDesc", { lines: picks.slice(0, 20).map((r) => r.pkg).join("\n") }),
      confirmText: "APP-CLEAR-DATA",
      confirmLabel: t("appMgr.confirmLabel.clearData"),
      action: () => void runBatchOp("clearData", "APP-CLEAR-DATA", t("appMgr.batch.clearData")),
    });
  };

  // MIUI system-updater freeze / restore: fixed package, dedicated methods.
  const requestFreezeMiuiUpdater = () => {
    if (busy) return;
    setConfirmState({
      title: t("appMgr.miui.freezeTitle"),
      description: t("appMgr.miui.freezeDesc"),
      confirmText: "MIUI-UPDATER-FREEZE",
      confirmLabel: t("appMgr.confirmLabel.freeze"),
      action: async () => {
        setBusy(true);
        try {
          const r = await api.appFreezeMiuiUpdater("MIUI-UPDATER-FREEZE");
          pushLog(r?.ok ? "success" : "error", r?.ok
            ? t("appMgr.miui.frozen")
            : t("appMgr.miui.freezeFailed", { detail: r?.detail || t("appMgr.log.unknownError") }));
        } catch (e) {
          pushLog("error", t("appMgr.miui.freezeError", { error: userMessage((e as Error).message) }));
        }
        setBusy(false);
      },
    });
  };

  const requestRestoreMiuiUpdater = () => {
    if (busy) return;
    setConfirmState({
      title: t("appMgr.miui.restoreTitle"),
      description: t("appMgr.miui.restoreDesc"),
      confirmText: "MIUI-UPDATER-RESTORE",
      confirmLabel: t("appMgr.confirmLabel.restore"),
      action: async () => {
        setBusy(true);
        try {
          const r = await api.appRestoreMiuiUpdater("MIUI-UPDATER-RESTORE");
          pushLog(r?.ok ? "success" : "error", r?.ok
            ? t("appMgr.miui.restored")
            : t("appMgr.miui.restoreFailed", { detail: r?.detail || t("appMgr.log.unknownError") }));
        } catch (e) {
          pushLog("error", t("appMgr.miui.restoreError", { error: userMessage((e as Error).message) }));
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
      t("appMgr.pick.apk"),
      t("appMgr.filter.apk")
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
          t("appMgr.log.batchInstallDone", { success: r.success, total: r.total, failed: r.failed })
        );
        r.failedTargets?.forEach((target) => pushLog("error", t("appMgr.log.installFailedItem", { target })));
      }
    } catch (e) {
      pushLog("error", t("appMgr.log.batchInstallError", { error: userMessage((e as Error).message) }));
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
      <div className="mb-4 flex flex-wrap items-start justify-between gap-3">
        <div>
          <h1 className="page-title">{t("appMgr.title")}</h1>
          <p className="page-subtitle">
            {t("appMgr.subtitle")}
          </p>
        </div>
        <div className="flex items-center gap-2.5">
          <Chip color={dev?.connected ? "success" : "warning"} variant="soft" size="md">
            {rows.length > 0
              ? t("appMgr.chip.appsCount", { count: rows.length })
              : dev?.connected
                ? t("appMgr.chip.notRead")
                : t("appMgr.chip.disconnected")}
          </Chip>
        </div>
      </div>

      <ToolInstallNotice
        tool="adb"
        status={adbStatus}
        onInstalled={loadToolStatus}
        onLog={pushLog}
        className="mb-3"
      />

      {/* Main column: app list */}
      <Card className="flex min-h-[420px] flex-col">
        <Card.Header className="flex flex-wrap items-center justify-between gap-3">
          <h2 className="card__title flex items-center gap-2 text-[15px]">
            <Package size={16} className="text-accent" /> {t("appMgr.card.list")}
          </h2>
          <div className="flex flex-wrap items-center gap-3">
            <Tabs
              variant="secondary"
              className={`w-auto shrink-0 ${busy ? "pointer-events-none opacity-60" : ""}`}
              selectedKey={mode}
              onSelectionChange={(k) => onTabChange(String(k))}
            >
              <Tabs.List aria-disabled={busy}>
                <Tabs.Tab id="all" className="whitespace-nowrap">{t("appMgr.tab.all")}</Tabs.Tab>
                <Tabs.Tab id="system" className="whitespace-nowrap">{t("appMgr.tab.system")}</Tabs.Tab>
                <Tabs.Tab id="third" className="whitespace-nowrap">{t("appMgr.tab.third")}</Tabs.Tab>
                <Tabs.Tab id="frozen" className="whitespace-nowrap">{t("appMgr.tab.frozen")}</Tabs.Tab>
              </Tabs.List>
            </Tabs>
            <div className="w-44"><SearchField value={search} onChange={(v: string) => { setSearch(v); setPage(1); }} className="w-full"><SearchField.Group><SearchField.Input placeholder={t("appMgr.search.placeholder")} /><SearchField.ClearButton /></SearchField.Group></SearchField></div>
            <Button variant="secondary" size="sm" onPress={() => void readList()} isPending={reading}>
              <RefreshCw size={14} />
              {t("appMgr.button.readList")}
            </Button>
          </div>
        </Card.Header>

        <Card.Content className="min-h-0 flex-1 overflow-auto">
          {filtered.length === 0 ? (
            <div className="flex h-full min-h-40 flex-col items-center justify-center gap-2 text-center">
              <Package size={22} className="text-foreground/25" />
              <p className="text-[12.5px] text-foreground/45">
                {rows.length === 0 ? t("appMgr.empty.connectRead") : t("appMgr.empty.noMatch")}
              </p>
            </div>
          ) : (
            <Table>
              <Table.ScrollContainer>
                <Table.Content
                  aria-label={t("appMgr.table.aria")}
                  selectionMode="multiple"
                  className="text-[12.5px] min-w-[560px]"
                  selectedKeys={tableSelectedKeys}
                  onSelectionChange={onTableSelectionChange}
                >
                  <Table.Header>
                    <Table.Column isRowHeader>{t("appMgr.table.app")}</Table.Column>
                    <Table.Column className="w-36">{t("appMgr.table.version")}</Table.Column>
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
                              <span className="ml-1.5 text-[11px] text-foreground/35">{t("appMgr.table.nameUnresolved")}</span>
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
                    {t("appMgr.table.pageInfo", { page: safePage, total: totalPages, count: filtered.length })}
                  </span>
                  <Pagination size="sm">
                    <Pagination.Content>
                      <Pagination.Item>
                        <Pagination.Previous
                          isDisabled={safePage === 1}
                          onPress={() => setPage((p) => Math.max(1, p - 1))}
                        >
                          <Pagination.PreviousIcon />
                          <span>{t("appMgr.pagination.prev")}</span>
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
                          <span>{t("appMgr.pagination.next")}</span>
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
            {t("appMgr.button.installApk")}
          </Button>
          <Button variant="secondary" size="sm" onPress={installApks} isDisabled={busy}>
            <Upload size={13} />
            {t("appMgr.button.installApks")}
          </Button>
          <Separator orientation="vertical" className="mx-1 h-5" />
          <Button variant="secondary" size="sm" onPress={requestFreeze} isDisabled={busy || selectedCount === 0}>
            {t("appMgr.button.freezeSelected")}
          </Button>
          <Button variant="secondary" size="sm" onPress={requestUnfreeze} isDisabled={busy || selectedCount === 0}>
            {t("appMgr.button.unfreezeSelected")}
          </Button>
          <Button variant="secondary" size="sm" onPress={requestClearData} isDisabled={busy || selectedCount === 0}>
            {t("appMgr.button.clearData")}
          </Button>
          <Separator orientation="vertical" className="mx-1 h-5" />
          <Button variant="danger" size="sm" onPress={requestUninstallSelected} isDisabled={busy || selectedCount === 0}>
            <Trash2 size={13} />
            {selectedCount > 0
              ? t("appMgr.button.uninstallSelectedCount", { count: selectedCount })
              : t("appMgr.button.uninstallSelected")}
          </Button>
          <Button variant="secondary" size="sm" onPress={extractSelected} isDisabled={busy || selectedCount === 0}>
            <FolderOutput size={13} />
            {t("appMgr.button.extractApk")}
          </Button>
          <div className="flex items-center gap-2">
            <Button variant="ghost" size="sm" onPress={requestFreezeMiuiUpdater} isDisabled={busy}>
              {t("appMgr.button.freezeMiui")}
            </Button>
            <Button variant="ghost" size="sm" onPress={requestRestoreMiuiUpdater} isDisabled={busy}>
              {t("appMgr.button.restoreMiui")}
            </Button>
          </div>
          <span className="ml-auto text-[12px] text-foreground/45">
            {busy ? t("appMgr.status.busy") : t("appMgr.status.selected", { count: selectedCount })}
          </span>
        </Card.Footer>
      </Card>

      {/* Extract progress */}
      <div className="mt-3 flex items-center gap-4 rounded-2xl border border-foreground/10 bg-surface p-3">
        <span className="text-[12px] text-foreground/55">{t("appMgr.progress.label")}</span>
        <div className="flex-1">
          <ProgressBar value={progress} color={progress >= 100 ? "success" : "accent"} size="md" />
        </div>
        <span className="text-[11px] text-foreground/35">{t("appMgr.progress.hint")}</span>
        <span className="text-[12px] font-medium text-foreground/55">
          {progress >= 100 ? t("appMgr.progress.done") : progress > 0 ? `${progress}%` : t("appMgr.progress.idle")}
        </span>
      </div>

      {/* Log: full-width bottom bar */}
      <div className="mt-3 shrink-0">
        <div className="mb-1.5 flex items-center justify-between">
          <span className="text-[12.5px] font-medium text-foreground/60">{t("appMgr.log.title")}</span>
          <Tooltip delay={0}><Button
            variant="ghost"
            size="sm"
            isIconOnly
            onPress={() => clearLogs()}
            aria-label={t("appMgr.log.clearAria")}
          >
            <Trash2 size={13} />
          </Button><Tooltip.Content><p>{t("appMgr.log.clearTooltip")}</p></Tooltip.Content></Tooltip>
        </div>
        <div
          ref={logRef}
          className="mono-log min-h-24 max-h-44 overflow-y-auto rounded-2xl border border-foreground/10 bg-foreground/[0.03] p-3 text-[11.5px] leading-relaxed"
        >
          {logs.length === 0 ? (
            <PageEmpty title={t("appMgr.log.emptyTitle")} hint={t("appMgr.log.emptyHint")} />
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
