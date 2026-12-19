import { useCallback, useEffect, useRef, useState } from "react";
import {
  AlertDialog,
  Button,
  Card,
  Chip,
  Input,
  Label,
  ProgressBar,
  RadioGroup,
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
  FileText,
  Trash2,
  RefreshCw,
  Gauge,
  Square,
  Activity,
  ChevronLeft,
  FilePlus2,
  FolderPlus,
} from "lucide-react";
import { PageEmpty } from "../components/PageEmpty";
import ConfirmDialog, { ConfirmSpec } from "../components/ConfirmDialog";
import { CheckboxOption, RadioOption } from "../components/Choice";
import { api, onHostEvent } from "../lib/api";
import type { DeviceInfo } from "../lib/api";
import { useI18n } from "../i18n";
import { clampPercent } from "../lib/percent";
import { userMessage } from "../lib/userMessage";
import { startDoneWatchdog, doneTimeoutMessage, type DoneWatchdog } from "../lib/awaitDone";
import { validateDeviceRemotePath } from "../lib/devicePath";
import {
  FS_LOCATION_PRESET,
  parentOfPath,
  sortEntries,
  validateEntryName,
  type FsEntry,
  type FsLocation,
} from "../lib/fs";
import { useLogLines, type LogLine } from "../lib/useLogLines";

interface PreviewState {
  status: "idle" | "loading" | "ready" | "error";
  url?: string;
  message?: string;
}

// Device previews are adb reads. A directory with hundreds of images must not
// start one read per tile at once, so visible tiles share a small queue.
const PREVIEW_CONCURRENCY = 3;
let activePreviews = 0;
const previewWaiters: Array<() => void> = [];
function acquirePreviewSlot(): Promise<() => void> {
  return new Promise((resolve) => {
    const grant = () => {
      activePreviews++;
      let released = false;
      resolve(() => {
        if (released) return;
        released = true;
        activePreviews--;
        previewWaiters.shift()?.();
      });
    };
    if (activePreviews < PREVIEW_CONCURRENCY) grant();
    else previewWaiters.push(grant);
  });
}

/** Lazy image preview for one entry; the host returns a bounded base64 payload. */
function PreviewTile({ entry }: { entry: FsEntry }) {
  const { t } = useI18n();
  const [state, setState] = useState<PreviewState>({ status: "idle" });
  const [visible, setVisible] = useState(false);
  const hostRef = useRef<HTMLSpanElement | null>(null);

  useEffect(() => {
    if (!entry.previewable) return;
    const host = hostRef.current;
    if (!host || typeof IntersectionObserver === "undefined") {
      setVisible(true);
      return;
    }
    const observer = new IntersectionObserver(
      (records) => {
        if (records.some((record) => record.isIntersecting)) {
          setVisible(true);
          observer.disconnect();
        }
      },
      { rootMargin: "160px" }
    );
    observer.observe(host);
    return () => observer.disconnect();
  }, [entry.previewable]);

  useEffect(() => {
    if (!entry.previewable || !visible) return;
    let cancelled = false;
    let release: (() => void) | null = null;
    // eslint-disable-next-line react-hooks/set-state-in-effect
    setState({ status: "loading" });
    void (async () => {
      release = await acquirePreviewSlot();
      if (cancelled) {
        release();
        return;
      }
      try {
        const r = await api.fsPreview(entry.path);
        if (cancelled) return;
        if (r.ok && r.data && r.mime) {
          setState({ status: "ready", url: `data:${r.mime};base64,${r.data}` });
        } else {
          setState({
            status: "error",
            message: r.reason === "too-large" ? t("transfer.preview.tooLarge") : userMessage(r.message) || t("transfer.preview.failed"),
          });
        }
      } catch (e) {
        if (!cancelled) setState({ status: "error", message: userMessage((e as Error).message) });
      } finally {
        release?.();
      }
    })();
    return () => {
      cancelled = true;
      release?.();
    };
  }, [entry.path, entry.previewable, visible, t]);

  if (entry.isDir) {
    return <Folder size={22} className="shrink-0 text-accent" />;
  }
  if (!entry.previewable) {
    return <FileText size={22} className="shrink-0 text-foreground/40" />;
  }
  return (
    <span ref={hostRef} className="inline-flex">
      {state.status === "ready" && state.url ? (
        <img src={state.url} alt={entry.name} className="h-11 w-11 rounded-lg object-cover" />
      ) : state.status === "loading" ? (
        <Spinner size="sm" />
      ) : state.status === "error" ? (
        <Tooltip delay={0}>
          <FileText size={22} className="shrink-0 text-foreground/40" />
          <Tooltip.Content><p>{state.message || t("transfer.preview.failed")}</p></Tooltip.Content>
        </Tooltip>
      ) : (
        <FileText size={22} className="shrink-0 text-foreground/40" />
      )}
    </span>
  );
}

export default function Transfer() {
  const { t } = useI18n();
  const [dev, setDev] = useState<DeviceInfo | null>(null);
  const [localFile, setLocalFile] = useState("");
  const [localFolder, setLocalFolder] = useState("");
  const [pushRemote, setPushRemote] = useState("/sdcard/");
  const [pullRemote, setPullRemote] = useState("/sdcard/");
  const [pullLocalDir, setPullLocalDir] = useState("");
  const [busy, setBusy] = useState(false);
  const [progress, setProgress] = useState(0);
  const [speed, setSpeed] = useState("");
  const { logs, pushLog, clearLogs } = useLogLines();
  const logRef = useRef<HTMLDivElement>(null);
  const watchdogRef = useRef<DoneWatchdog | null>(null);

  // ── Device file browser state ──
  const [fsLocation, setFsLocation] = useState<FsLocation>("storage");
  const [fsPath, setFsPath] = useState(FS_LOCATION_PRESET.storage.path);
  const [entries, setEntries] = useState<FsEntry[]>([]);
  const [fsBusy, setFsBusy] = useState(false);
  const [fsRootOk, setFsRootOk] = useState<boolean | null>(null);
  const [selectedPath, setSelectedPath] = useState<string | null>(null);
  const [fsMessage, setFsMessage] = useState("");
  const [createState, setCreateState] = useState<{ kind: "file" | "dir"; name: string } | null>(null);
  const [confirmState, setConfirmState] = useState<ConfirmSpec | null>(null);
  // Batch push: picked local files queued for one pushMany run.
  const [batchFiles, setBatchFiles] = useState<{ local: string; remote?: string }[]>([]);
  // Batch pull: device file paths ticked in the browser grid.
  const [pullSelected, setPullSelected] = useState<Set<string>>(new Set());

  const armTransferWatchdog = useCallback(() => {
    watchdogRef.current?.clear();
    watchdogRef.current = startDoneWatchdog("default", () => {
      watchdogRef.current = null;
      setBusy(false);
      setSpeed("");
      pushLog("warn", `${doneTimeoutMessage()}${t("transfer.watchdogSuffix")}`);
    });
  }, [pushLog, t]);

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

  // Cancel: the bridge signals the running task and that task alone emits the
  // terminal transfer.done event, so no local state is cleared here.
  const cancelTransfer = async () => {
    try {
      const r = await api.transferCancel();
      pushLog("warn", r?.cancelled ? t("transfer.cancel.sent") : t("transfer.cancel.none"));
    } catch (e) {
      pushLog("error", t("transfer.cancel.failed", { error: userMessage((e as Error).message) }));
    }
  };

  // Long-task events: file.progress live progress/rate; transfer.done terminal state; log channel=transfer
  useEffect(() => {
    return onHostEvent((ev) => {
      if (ev.method === "file.progress") {
        const p = ev.args as { percent?: number; speed?: string };
        if (typeof p?.percent === "number") {
          setProgress(clampPercent(p.percent));
          watchdogRef.current?.bump();
        }
        if (typeof p?.speed === "string") setSpeed(p.speed);
      }
      if (ev.method === "transfer.done") {
        const d = ev.args as {
          ok?: boolean;
          error?: string;
          report?: { total: number; success: number; failed: number; failedTargets?: string[] };
        };
        watchdogRef.current?.clear();
        watchdogRef.current = null;
        setBusy(false);
        setSpeed("");
        setProgress(0);
        if (d?.report) {
          pushLog(
            d.report.failed === 0 ? "success" : "warn",
            t("transfer.log.batchDone", {
              success: d.report.success,
              total: d.report.total,
              failed: d.report.failed,
            })
          );
          if (d.report.failedTargets?.length) {
            pushLog("warn", t("transfer.log.failedItems", { items: d.report.failedTargets.join(t("common.listSeparator")) }));
          }
        }
        if (d?.ok) {
          setProgress(100);
          if (!d?.report) pushLog("success", t("transfer.log.transferDone"));
        } else {
          console.error(d?.error);
          pushLog("error", userMessage(d?.error) || t("transfer.log.transferFailed"));
        }
      }
      if (ev.method === "log") {
        const e = ev.args as { channel?: string; level?: string; message?: string };
        if (e?.channel === "transfer") {
          pushLog((e.level as LogLine["level"]) || "info", e.message || "");
        }
      }
    });
  }, [pushLog, t]);

  const ensureReady = (): boolean => {
    if (!dev?.connected) {
      pushLog("warn", t("transfer.log.deviceNotConnected"));
      return false;
    }
    return true;
  };

  // ── Device file browser ──

  const reloadBrowser = useCallback(async (location: FsLocation, path: string) => {
    const preset = FS_LOCATION_PRESET[location];
    setFsBusy(true);
    setFsMessage("");
    try {
      if (preset.root) {
        const probe = await api.fsRootProbe();
        setFsRootOk(probe.root);
      } else {
        setFsRootOk(null);
      }
      const r = await api.fsList(path, preset.root);
      if (r.ok) {
        setEntries(r.items ?? []);
        setSelectedPath(null);
        setPullSelected(new Set());
      } else {
        setEntries([]);
        setSelectedPath(null);
        setFsMessage(userMessage(r.message) || t("transfer.msg.dirReadFailed"));
      }
    } catch (e) {
      setEntries([]);
      setSelectedPath(null);
      setFsMessage(userMessage((e as Error).message));
    } finally {
      setFsBusy(false);
    }
  }, [t]);

  // The device probe resolves after the first render; load the initial
  // directory once a device is available and reload after a reconnect.
  const browserViewRef = useRef({ location: fsLocation, path: fsPath });
  useEffect(() => {
    browserViewRef.current = { location: fsLocation, path: fsPath };
  }, [fsLocation, fsPath]);

  const wasConnectedRef = useRef(false);
  useEffect(() => {
    if (dev?.connected && !wasConnectedRef.current) {
      const view = browserViewRef.current;
      void reloadBrowser(view.location, view.path);
    }
    wasConnectedRef.current = !!dev?.connected;
  }, [dev?.connected, reloadBrowser]);

  const refreshBrowser = () => {
    void reloadBrowser(fsLocation, fsPath);
  };

  const onLocationChange = (loc: string) => {
    const location = loc as FsLocation;
    const preset = FS_LOCATION_PRESET[location];
    setFsLocation(location);
    setFsPath(preset.path);
    void reloadBrowser(location, preset.path);
  };

  const openEntry = (entry: FsEntry) => {
    if (!entry.isDir) return;
    setFsPath(entry.path);
    void reloadBrowser(fsLocation, entry.path);
  };

  const goBack = () => {
    const parent = parentOfPath(fsPath);
    setFsPath(parent);
    void reloadBrowser(fsLocation, parent);
  };

  const selectedEntry = entries.find((e) => e.path === selectedPath) ?? null;

  const submitCreate = async () => {
    if (!createState) return;
    const check = validateEntryName(createState.name);
    if (!check.ok) {
      setFsMessage(check.reason || t("transfer.msg.nameInvalid"));
      return;
    }
    const preset = FS_LOCATION_PRESET[fsLocation];
    setFsBusy(true);
    try {
      const r = await api.fsCreate(fsPath, createState.name, createState.kind, preset.root);
      if (r.ok) {
        setCreateState(null);
        void reloadBrowser(fsLocation, fsPath);
      } else {
        setFsMessage(userMessage(r.message) || t("transfer.msg.createFailed"));
      }
    } catch (e) {
      setFsMessage(userMessage((e as Error).message));
    } finally {
      setFsBusy(false);
    }
  };

  const runDelete = async (entry: FsEntry) => {
    const preset = FS_LOCATION_PRESET[fsLocation];
    setFsBusy(true);
    try {
      const r = await api.fsDelete(parentOfPath(entry.path), entry.name, entry.isDir, preset.root);
      if (r.ok) {
        void reloadBrowser(fsLocation, fsPath);
      } else {
        setFsMessage(userMessage(r.message) || t("transfer.msg.deleteFailed"));
      }
    } catch (e) {
      setFsMessage(userMessage((e as Error).message));
    } finally {
      setFsBusy(false);
    }
  };

  const requestDelete = () => {
    if (!selectedEntry) {
      setFsMessage(t("transfer.msg.pickDeleteFirst"));
      return;
    }
    const entry = selectedEntry;
    setConfirmState({
      title: t("transfer.dialog.deleteTitle", {
        kind: entry.isDir ? t("transfer.browser.entryDir") : t("transfer.browser.entryFile"),
        name: entry.name,
      }),
      description: entry.isDir
        ? t("transfer.dialog.deleteDirDesc", { path: entry.path })
        : t("transfer.dialog.deleteFileDesc", { path: entry.path }),
      confirmText: "FS-DELETE",
      confirmLabel: t("transfer.dialog.confirmDelete"),
      action: () => void runDelete(entry),
    });
  };

  // Batch push: filePickMany -> transfer.pushMany long task with per-item progress
  // and a success/failure summary in transfer.done.
  const pickBatchFiles = async () => {
    const r = await api.filePickMany(t("transfer.pick.batchPushTitle"), t("transfer.filter.all"));
    if (r?.paths?.length) {
      setBatchFiles(r.paths.map((p) => ({ local: p })));
      setLocalFile("");
      setLocalFolder("");
      pushLog("info", t("transfer.log.pickedBatch", { count: r.paths.length }));
    }
  };

  // Push: transfer.push long task (adb push; C# redirects stdout and parses [NN%])
  const doPush = async () => {
    if (busy) return;
    const target = pushRemote.trim();
    const targetCheck = validateDeviceRemotePath(target);
    if (!targetCheck.ok) {
      pushLog("warn", targetCheck.reason || t("transfer.log.targetPathInvalid"));
      return;
    }
    if (!ensureReady()) return;

    if (batchFiles.length > 0) {
      setBusy(true);
      setProgress(0);
      setSpeed("");
      pushLog("info", t("transfer.log.batchPushStart", { count: batchFiles.length, target }));
      try {
        const r = await api.transferPushMany(batchFiles, target);
        if (!r?.ok) {
          setBusy(false);
          console.error(r?.error);
          pushLog("error", t("transfer.log.batchPushStartFailed"));
        } else {
          armTransferWatchdog();
        }
      } catch (e) {
        setBusy(false);
        console.error(e);
        pushLog("error", t("transfer.log.batchPushError"));
      }
      return;
    }

    const source = localFile || localFolder;
    if (!source) {
      pushLog("warn", t("transfer.log.pickSourceFirst"));
      return;
    }

    setBusy(true);
    setProgress(0);
    setSpeed("");
    pushLog("info", t("transfer.log.pushSource"));
    pushLog("info", t("transfer.log.pushTarget", { target }));
    try {
      const r = await api.transferPush(source, target);
      if (!r?.ok) {
        setBusy(false);
        console.error(r?.error);
        pushLog("error", t("transfer.log.pushStartFailed"));
      } else {
        armTransferWatchdog();
      }
    } catch (e) {
      setBusy(false);
      console.error(e);
      pushLog("error", t("transfer.log.pushError"));
    }
  };

  // Batch pull: ticked device files -> transfer.pullMany into the chosen local dir.
  const doBatchPull = async () => {
    if (busy) return;
    if (pullSelected.size === 0) {
      setFsMessage(t("transfer.msg.pickDownloadFirst"));
      return;
    }
    if (!pullLocalDir) {
      pushLog("warn", t("transfer.log.pickSaveDir"));
      return;
    }
    if (!ensureReady()) return;

    setBusy(true);
    setProgress(0);
    setSpeed("");
    pushLog("info", t("transfer.log.batchPullStart", { count: pullSelected.size }));
    try {
      const r = await api.transferPullMany([...pullSelected], pullLocalDir);
      if (!r?.ok) {
        setBusy(false);
        console.error(r?.error);
        pushLog("error", t("transfer.log.batchPullStartFailed"));
      } else {
        armTransferWatchdog();
      }
    } catch (e) {
      setBusy(false);
      console.error(e);
      pushLog("error", t("transfer.log.batchPullError"));
    }
  };

  const togglePullSelected = (path: string) => {
    setPullSelected((prev) => {
      const next = new Set(prev);
      if (next.has(path)) next.delete(path);
      else next.add(path);
      return next;
    });
  };

  // Pull: transfer.pull long task
  const doPull = async () => {
    if (busy) return;
    const source = pullRemote.trim();
    const sourceCheck = validateDeviceRemotePath(source);
    if (!sourceCheck.ok) {
      pushLog("warn", sourceCheck.reason || t("transfer.log.sourcePathInvalid"));
      return;
    }
    if (!pullLocalDir) {
      pushLog("warn", t("transfer.log.pickSaveDir"));
      return;
    }
    if (!ensureReady()) return;

    setBusy(true);
    setProgress(0);
    setSpeed("");
    pushLog("info", t("transfer.log.pullSource", { source }));
    pushLog("info", t("transfer.log.pullTarget"));
    try {
      const r = await api.transferPull(source, pullLocalDir);
      if (!r?.ok) {
        setBusy(false);
        console.error(r?.error);
        pushLog("error", t("transfer.log.pullStartFailed"));
      } else {
        armTransferWatchdog();
      }
    } catch (e) {
      setBusy(false);
      console.error(e);
      pushLog("error", t("transfer.log.pullError"));
    }
  };

  const sortedEntries = sortEntries(entries);

  return (
    <div className="mx-auto max-w-[1400px] px-6 py-6">
      {/* Header */}
      <div className="mb-4 flex flex-wrap items-start justify-between gap-3">
        <div>
          <h1 className="page-title">{t("transfer.title")}</h1>
          <p className="page-subtitle">
            {t("transfer.subtitle")}
          </p>
        </div>
        <div className="flex items-center gap-2.5">
          <Chip color={busy ? "accent" : dev?.connected ? "success" : "warning"} variant="soft" size="md">
            {busy
              ? t("transfer.chip.busy")
              : dev?.connected
                ? t("transfer.chip.device", { serial: dev.serial })
                : t("transfer.chip.disconnected")}
          </Chip>
          <Button variant="secondary" size="sm" onPress={refresh}>
            <RefreshCw size={14} />
            {t("transfer.button.refresh")}
          </Button>
        </div>
      </div>

      {/* Device file browser */}
      <Card className="mb-4">
        <Card.Header className="flex flex-wrap items-center justify-between gap-3">
          <h2 className="card__title flex items-center gap-2 text-[15px]">
            <FolderOpen size={16} className="text-accent" /> {t("transfer.browser.title")}
          </h2>
          <div className="flex flex-wrap items-center gap-3">
            <RadioGroup
              value={fsLocation}
              onChange={onLocationChange}
              orientation="horizontal"
              aria-label={t("transfer.browser.ariaLocation")}
            >
              {(Object.keys(FS_LOCATION_PRESET) as FsLocation[]).map((key) => (
                <RadioOption key={key} value={key}>
                  {t(FS_LOCATION_PRESET[key].labelKey)}
                </RadioOption>
              ))}
            </RadioGroup>
            <Button variant="ghost" size="sm" onPress={goBack} isDisabled={fsPath === "/"}>
              <ChevronLeft size={14} />
              {t("transfer.browser.back")}
            </Button>
            <Button variant="ghost" size="sm" onPress={refreshBrowser} isPending={fsBusy}>
              <RefreshCw size={14} />
              {t("transfer.button.refresh")}
            </Button>
          </div>
        </Card.Header>
        <Card.Content className="flex flex-col gap-3">
          <div className="flex items-center gap-2 text-[12px] text-foreground/55">
            <span className="mono-log">{fsPath}</span>
            {fsLocation === "root" && (
              <Chip color={fsRootOk === false ? "danger" : "success"} variant="soft" size="sm">
                {fsRootOk === false ? t("transfer.browser.rootNotGranted") : t("transfer.browser.rootMode")}
              </Chip>
            )}
          </div>

          <div className="flex flex-wrap items-center gap-2">
            <Button
              variant="secondary"
              size="sm"
              isDisabled={fsBusy}
              onPress={() => setCreateState({ kind: "file", name: "" })}
            >
              <FilePlus2 size={13} />
              {t("transfer.browser.newFile")}
            </Button>
            <Button
              variant="secondary"
              size="sm"
              isDisabled={fsBusy}
              onPress={() => setCreateState({ kind: "dir", name: "" })}
            >
              <FolderPlus size={13} />
              {t("transfer.browser.newDir")}
            </Button>
            <Button
              variant="danger"
              size="sm"
              className="min-w-0 max-w-[260px]"
              isDisabled={fsBusy || !selectedEntry}
              onPress={requestDelete}
            >
              <Trash2 size={13} className="shrink-0" />
              <span className="truncate">
                {selectedEntry
                  ? t("transfer.browser.deleteNamed", { name: selectedEntry.name })
                  : t("transfer.browser.delete")}
              </span>
            </Button>
            <Button
              variant="secondary"
              size="sm"
              isDisabled={fsBusy || pullSelected.size === 0 || busy}
              onPress={doBatchPull}
            >
              <FileDown size={13} />
              {pullSelected.size > 0
                ? t("transfer.browser.batchDownloadCount", { count: pullSelected.size })
                : t("transfer.browser.batchDownload")}
            </Button>
          </div>

          {fsMessage && (
            <p className="text-[12.5px] text-warning">{fsMessage}</p>
          )}

          {sortedEntries.length === 0 ? (
            <div className="flex h-40 flex-col items-center justify-center gap-2 text-center">
              <FolderOpen size={22} className="text-foreground/25" />
              <p className="text-[12.5px] text-foreground/45">
                {fsBusy
                  ? t("transfer.browser.emptyLoading")
                  : dev?.connected
                    ? t("transfer.browser.emptyEmpty")
                    : t("transfer.browser.emptyDisconnected")}
              </p>
            </div>
          ) : (
            <div className="grid grid-cols-2 gap-2 sm:grid-cols-3 md:grid-cols-4 lg:grid-cols-6">
              {sortedEntries.map((entry) => (
                <div
                  key={entry.path}
                  role="button"
                  tabIndex={0}
                  onClick={() => setSelectedPath(entry.path)}
                  onDoubleClick={() => openEntry(entry)}
                  onKeyDown={(e) => {
                    if (e.key === "Enter" || e.key === " ") {
                      e.preventDefault();
                      setSelectedPath(entry.path);
                    }
                  }}
                  className={[
                    "relative flex cursor-pointer flex-col items-center gap-1.5 rounded-xl border p-3 text-center transition-colors",
                    selectedPath === entry.path
                      ? "border-accent bg-accent/5"
                      : "border-foreground/10 hover:border-foreground/20",
                  ].join(" ")}
                >
                  {!entry.isDir && (
                    <span
                      className="absolute right-1.5 top-1.5 z-10"
                      onClick={(e) => e.stopPropagation()}
                      onDoubleClick={(e) => e.stopPropagation()}
                      onKeyDown={(e) => e.stopPropagation()}
                    >
                      <CheckboxOption
                        aria-label={t("transfer.browser.ariaBatchDownload", { name: entry.name })}
                        isSelected={pullSelected.has(entry.path)}
                        onChange={() => togglePullSelected(entry.path)}
                      >
                        <span className="sr-only">{t("transfer.browser.ariaBatchDownload", { name: entry.name })}</span>
                      </CheckboxOption>
                    </span>
                  )}
                  <PreviewTile entry={entry} />
                  <span className="w-full truncate text-[12px] text-foreground/80" title={entry.name}>
                    {entry.name}
                  </span>
                  <span className="text-[11px] text-foreground/40">
                    {entry.isDir ? t("transfer.browser.entryDir") : entry.ext || t("transfer.browser.entryFile")}
                  </span>
                </div>
              ))}
            </div>
          )}
        </Card.Content>
      </Card>

      {/* Main action area: push / pull two cards */}
      <div className="grid grid-cols-2 gap-3">
        {/* Push to device */}
        <Card>
          <Card.Header>
            <h2 className="card__title flex items-center gap-2 text-[15px]">
              <ArrowUpFromLine size={16} className="text-accent" /> {t("transfer.push.title")}
            </h2>
          </Card.Header>
          <Card.Content className="flex flex-col gap-4">
            <div>
              <Label>{t("transfer.push.localLabel")}</Label>
              <TextField value={localFile || localFolder} onChange={() => {}} isReadOnly className="mt-1 w-full">
                <Input placeholder={t("transfer.push.localPlaceholder")} />
              </TextField>
              <div className="mt-1.5 flex flex-wrap items-center gap-1">
                <Button
                  variant="ghost"
                  size="sm"
                  onPress={async () => {
                    const r = await api.filePick(t("transfer.pick.pushFileTitle"), t("transfer.filter.all"));
                    if (r?.path) {
                      setLocalFile(r.path);
                      setLocalFolder("");
                      setBatchFiles([]);
                      pushLog("info", t("transfer.log.localFile"));
                    }
                  }}
                >
                  <FileUp size={14} />
                  {t("transfer.push.pickFile")}
                </Button>
                <Button
                  variant="ghost"
                  size="sm"
                  onPress={async () => {
                    const r = await api.folderPick(t("transfer.pick.pushDirTitle"));
                    if (r?.path) {
                      setLocalFolder(r.path);
                      setLocalFile("");
                      setBatchFiles([]);
                      pushLog("info", t("transfer.log.localDir"));
                    }
                  }}
                >
                  <FolderOpen size={14} />
                  {t("transfer.push.pickDir")}
                </Button>
                <Button variant="ghost" size="sm" onPress={pickBatchFiles}>
                  <FileUp size={14} />
                  {t("transfer.push.pickBatch")}
                </Button>
              </div>
              {batchFiles.length > 0 && (
                <div className="mt-1.5 flex items-center gap-1.5 rounded-xl bg-accent/5 px-2.5 py-1.5 text-[12px] text-foreground/65">
                  <FileUp size={12} className="text-accent" />
                  {t("transfer.push.batchSelected", { count: batchFiles.length })}
                  <Button variant="ghost" size="sm" onPress={() => setBatchFiles([])}>
                    {t("transfer.push.clear")}
                  </Button>
                </div>
              )}
              {(localFolder || localFile) && (
                <div className="mt-1.5 flex items-center gap-1.5 rounded-xl bg-accent/5 px-2.5 py-1.5 text-[12px] text-foreground/65">
                  <Folder size={12} className="text-accent" />
                  {localFolder || localFile}
                </div>
              )}
            </div>

            <TextField value={pushRemote} onChange={setPushRemote} className="w-full">
              <Label>{t("transfer.push.remoteLabel")}</Label>
              <Input placeholder="/sdcard/Download/" />
            </TextField>

            <Button
              variant="primary"
              size="md"
              fullWidth
              onPress={doPush}
              isPending={busy}
              isDisabled={!(localFile || localFolder || batchFiles.length > 0) || busy}
            >
              {({ isPending }) => (
                <>
                  {isPending ? <Spinner color="current" size="sm" /> : <FileUp size={15} />}
                  {isPending ? t("transfer.push.pushing") : t("transfer.push.start")}
                </>
              )}
            </Button>
          </Card.Content>
        </Card>

        {/* Pull from device */}
        <Card>
          <Card.Header>
            <h2 className="card__title flex items-center gap-2 text-[15px]">
              <ArrowDownToLine size={16} className="text-accent" /> {t("transfer.pull.title")}
            </h2>
          </Card.Header>
          <Card.Content className="flex flex-col gap-4">
            <TextField value={pullRemote} onChange={setPullRemote} className="w-full">
              <Label>{t("transfer.pull.remoteLabel")}</Label>
              <Input placeholder="/sdcard/screenshot.png" />
            </TextField>

            <div>
              <Label>{t("transfer.pull.saveLabel")}</Label>
              <div className="mt-1 flex items-center gap-2">
                <TextField value={pullLocalDir} onChange={setPullLocalDir} isReadOnly className="flex-1">
                  <Input placeholder={t("transfer.pull.savePlaceholder")} />
                </TextField>
                <Button
                  variant="ghost"
                  size="sm"
                  onPress={async () => {
                    const r = await api.folderPick(t("transfer.pick.saveDirTitle"));
                    if (r?.path) {
                      setPullLocalDir(r.path);
                      pushLog("info", t("transfer.log.savedTo"));
                    }
                  }}
                >
                  <FolderOpen size={14} />
                  {t("transfer.pull.browse")}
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
                  {isPending ? t("transfer.pull.pulling") : t("transfer.pull.start")}
                </>
              )}
            </Button>
          </Card.Content>
        </Card>
      </div>

      {/* Progress bar */}
      <div className="mt-3 flex items-center gap-4 rounded-2xl border border-foreground/10 bg-surface p-3">
        <Activity size={15} className="shrink-0 text-accent" />
        <span className="shrink-0 text-[12px] text-foreground/55">{t("transfer.progress.label")}</span>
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
          {busy ? `${progress.toFixed(0)}%` : progress >= 100 ? t("transfer.progress.done") : t("transfer.progress.idle")}
        </span>
        {busy && (
          <Button variant="secondary" size="sm" className="shrink-0" onPress={() => void cancelTransfer()}>
            <Square size={12} />
            {t("transfer.cancel.action")}
          </Button>
        )}
      </div>

      {/* Log: full-width bottom strip */}
      <div className="mt-3 shrink-0">
        <div className="mb-1.5 flex items-center justify-between">
          <span className="text-[12.5px] font-medium text-foreground/60">{t("transfer.log.title")}</span>
          <Tooltip delay={0}><Button
            variant="ghost"
            size="sm"
            isIconOnly
            onPress={() => clearLogs()}
            aria-label={t("transfer.log.clearAria")}
          >
            <Trash2 size={13} />
          </Button><Tooltip.Content><p>{t("transfer.log.clearTooltip")}</p></Tooltip.Content></Tooltip>
        </div>
        <div
          ref={logRef}
          className="mono-log min-h-24 max-h-48 overflow-y-auto rounded-2xl border border-foreground/10 bg-foreground/[0.03] p-3 text-[11.5px] leading-relaxed"
        >
          {logs.length === 0 ? (
            <PageEmpty title={t("transfer.log.emptyTitle")} hint={t("transfer.log.emptyHint")} />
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

      {/* Create entry dialog */}
      <AlertDialog.Root isOpen={!!createState} onOpenChange={(open) => { if (!open) setCreateState(null); }}>
        <AlertDialog.Trigger />
        <AlertDialog.Backdrop>
          <AlertDialog.Container className="fixed inset-0 z-50">
            <AlertDialog.Dialog>
              <AlertDialog.Header>
                <AlertDialog.Heading>
                  {t("transfer.dialog.newKind", {
                    kind: createState?.kind === "dir" ? t("transfer.browser.entryDir") : t("transfer.browser.entryFile"),
                  })}
                </AlertDialog.Heading>
              </AlertDialog.Header>
              <AlertDialog.Body>
                <p className="mb-2 text-[12.5px] text-foreground/60">
                  {t("transfer.dialog.location")}<span className="mono-log">{fsPath}</span>
                </p>
                <Input
                  value={createState?.name ?? ""}
                  onChange={(e) => setCreateState((s) => (s ? { ...s, name: e.target.value } : s))}
                  placeholder={t("transfer.dialog.namePlaceholder")}
                  aria-label={t("transfer.dialog.nameAria")}
                  autoFocus
                />
                {fsMessage && <p className="mt-2 text-[12px] text-warning">{fsMessage}</p>}
              </AlertDialog.Body>
              <AlertDialog.Footer>
                <Button variant="secondary" onPress={() => setCreateState(null)}>
                  {t("transfer.dialog.cancel")}
                </Button>
                <Button
                  variant="primary"
                  isDisabled={!createState?.name.trim() || fsBusy}
                  onPress={submitCreate}
                >
                  {t("transfer.dialog.confirmCreate")}
                </Button>
              </AlertDialog.Footer>
            </AlertDialog.Dialog>
          </AlertDialog.Container>
        </AlertDialog.Backdrop>
      </AlertDialog.Root>

      <ConfirmDialog spec={confirmState} onClose={() => setConfirmState(null)} />
    </div>
  );
}
