import { useCallback, useEffect, useRef, useState } from "react";
import {
  Button,
  Card,
  Chip,
  Input,
  Label,
  ProgressBar,
  Table,
  Tabs,
  TextField,
  ToastProvider,
  ToastQueue,
  Tooltip,
} from "@heroui/react";
import type { ToastContentValue } from "@heroui/react";


import {
  Images,
  Video,
  BookUser,
  FolderOpen,
  FolderDown,
  Trash2,
  RefreshCw,
  Smartphone,
  CheckSquare,
  Square,
  FileText,
  PhoneIncoming,
} from "lucide-react";
import { PageEmpty } from "../components/PageEmpty";
import { api, DeviceInfo, EMPTY_DEVICE } from "../lib/api";
import type { ToolStatus } from "../lib/api";
import { useI18n } from "../i18n";
import { parseContactQueryLine } from "../lib/contacts";
import { sanitizeDeviceFileName } from "../lib/devicePath";
import { redactDetail, userMessage } from "../lib/userMessage";
import { useLogLines } from "../lib/useLogLines";
import { ToolInstallNotice } from "../components/ToolInstallNotice";

/* ===== Backup endpoint constants ===== */
/** Photo source directory (PhonePhotoPath) */
const PHOTO_DIR = "/sdcard/DCIM/Camera/";
/** Photo extensions (GetPhonePhotoFiles; Raw subdirectory excluded) */
const PHOTO_EXTS = [".jpg", ".jpeg", ".png"];
/** Video source directory list (PhoneVideoPaths) */
const VIDEO_DIRS = [
  "/sdcard/DCIM/Camera/",
  "/sdcard/Movies/",
  "/sdcard/Videos/",
  "/sdcard/Pictures/Screenshots/",
  "/sdcard/Movies/ScreenRecord/",
  "/sdcard/Download/",
];
/** Video extensions (GetPhoneVideoFiles) */
const VIDEO_EXTS = [".mp4", ".avi", ".mov", ".mkv", ".3gp", ".webm"];

/** Device-returned names must be a single filename, never a path. */
const isSafeDeviceFileName = (name: string) =>
  name.length > 0 &&
  name.length <= 255 &&
  !/[\\/]/.test(name) &&
  !name.includes("..") &&
  !/[\u0000-\u001f:]/.test(name);

/** Contacts query URI (GenerateVcfOnPhone) */
const CONTACTS_QUERY = [
  "shell",
  "content",
  "query",
  "--uri",
  "content://com.android.contacts/data/phones",
  "--projection",
  "display_name:data1",
];

type Mode = "photos" | "videos" | "contacts";

interface FileItem {
  /** Full path on the device (photos: directory + file name; videos: already a full path) */
  phonePath: string;
  /** Local saved file name */
  name: string;
  selected: boolean;
}

interface ContactRow {
  name: string;
  phone: string;
}

function hasExt(name: string, exts: string[]) {
  const n = name.toLowerCase();
  return isSafeDeviceFileName(name) && exts.some((e) => n.endsWith(e));
}

// 4-slot concurrency gate for photo thumbnails: the fs.preview channel pulls one
// base64 payload at a time; the queue bounds parallel fetches and releases slots
// in order. Unmounted thumbs still release their slot when the promise settles.
interface PreviewTask {
  cancelled: boolean;
  start: () => void;
}
const previewQueue: PreviewTask[] = [];
let previewActive = 0;

function pumpPreviewQueue() {
  while (previewActive < 4 && previewQueue.length > 0) {
    const task = previewQueue.shift();
    if (!task || task.cancelled) continue;
    previewActive++;
    task.start();
  }
}

function acquirePreviewSlot(run: (release: () => void) => void): () => void {
  let released = false;
  const release = () => {
    if (released) return;
    released = true;
    previewActive = Math.max(0, previewActive - 1);
    pumpPreviewQueue();
  };
  const task: PreviewTask = {
    cancelled: false,
    start: () => run(release),
  };
  if (previewActive < 4) {
    previewActive++;
    task.start();
  } else {
    previewQueue.push(task);
  }
  return () => {
    task.cancelled = true;
  };
}

/** Lazy thumbnail for one photo; cancels on unmount/tab switch. */
function PhotoThumb({ item }: { item: FileItem }) {
  const [url, setUrl] = useState<string | null>(null);
  const [failed, setFailed] = useState(false);

  useEffect(() => {
    let cancelled = false;
    const cancelQueued = acquirePreviewSlot((release) => {
      if (cancelled) {
        release();
        return;
      }
      api
        .fsPreview(item.phonePath)
        .then((r) => {
          release();
          if (cancelled) return;
          if (r.ok && r.data && r.mime) setUrl(`data:${r.mime};base64,${r.data}`);
          else setFailed(true);
        })
        .catch(() => {
          release();
          if (!cancelled) setFailed(true);
        });
    });
    return () => {
      cancelled = true;
      cancelQueued();
    };
  }, [item.phonePath]);

  if (url) {
    return <img src={url} alt={item.name} className="h-16 w-full rounded-lg object-cover" />;
  }
  if (failed) return <FileText size={20} className="text-foreground/35" />;
  return <div className="h-16 w-full animate-pulse rounded-lg bg-foreground/10" />;
}

export default function Backup() {
  const { t } = useI18n();
  const [dev, setDev] = useState<DeviceInfo>(EMPTY_DEVICE);
  const [adbPath, setAdbPath] = useState<string | null>(null);
  const [adbPending, setAdbPending] = useState(false);
  const [adbStatus, setAdbStatus] = useState<ToolStatus | null>(null);
  const [mode, setMode] = useState<Mode>("photos");
  const kindLabel = (m: Mode = mode) => t(m === "photos" ? "backup.kind.photos" : "backup.kind.videos");
  const listSeqRef = useRef(0);
  const [files, setFiles] = useState<FileItem[]>([]);
  const [loadingList, setLoadingList] = useState(false);
  const [destDir, setDestDir] = useState("");
  const [running, setRunning] = useState(false);
  const [done, setDone] = useState(0);
  const [total, setTotal] = useState(0);
  const [contacts, setContacts] = useState<ContactRow[]>([]);
  const [vcfPath, setVcfPath] = useState("");
  const { logs, pushLog, clearLogs } = useLogLines();
  const logRef = useRef<HTMLDivElement>(null);

  /* ===== Page-level toast queue (mounted under the page-root ToastProvider) ===== */
  const [toastQueue] = useState(() => new ToastQueue<ToastContentValue>());
  const toastOk = useCallback((title: string, description?: string) => {
    toastQueue.add({ title, description, variant: "success" }, { timeout: 3500 });
  }, [toastQueue]);
  const toastDanger = useCallback((title: string, description?: string) => {
    toastQueue.add({ title, description, variant: "danger" }, { timeout: 5000 });
  }, [toastQueue]);

  useEffect(() => {
    logRef.current?.scrollTo({ top: logRef.current.scrollHeight });
  }, [logs]);

  useEffect(() => {
    api
      .deviceRefresh()
      .then(setDev)
      .catch(() => setDev(EMPTY_DEVICE));
  }, []);

  /** Resolve the adb path through the tool status catalog and record the status entry */
  const loadAdbStatus = useCallback(
    async (log: boolean): Promise<string | null> => {
      setAdbPending(true);
      try {
        const status = await api.toolStatuses();
        const adb = status.tools.find((x) => x.name === "adb") ?? null;
        setAdbStatus(adb);
        if (adb?.available && adb.resolvedPath) {
          setAdbPath(adb.resolvedPath);
          if (log) pushLog("success", t("backup.log.adbFound"));
          return adb.resolvedPath;
        }
        setAdbPath(null);
        if (log) pushLog("warn", adb?.missingReason || adb?.hint || t("backup.log.adbMissing"));
        return null;
      } catch (e) {
        setAdbStatus(null);
        if (log) pushLog("error", t("backup.log.adbResolveFailed", { error: userMessage((e as Error).message) }));
        return null;
      } finally {
        setAdbPending(false);
      }
    },
    [pushLog, t]
  );

  /** Probe adb once on mount so a missing tool shows its reason before any action */
  useEffect(() => {
    // loadAdbStatus is shared with the install notice and ensureAdb; setState updates
    // adb state after the awaited bridge call resolves.
    // eslint-disable-next-line react-hooks/set-state-in-effect
    void loadAdbStatus(false);
  }, [loadAdbStatus]);

  const ensureAdb = useCallback(async (): Promise<string | null> => {
    if (adbPath) return adbPath;
    return loadAdbStatus(true);
  }, [adbPath, loadAdbStatus]);

  /* ===== Photo/video file list (adb shell ls) ===== */
  const loadList = async () => {
    const requestMode = mode;
    const seq = ++listSeqRef.current;
    const adb = await ensureAdb();
    if (seq !== listSeqRef.current) return;
    if (!adb) return;
    setLoadingList(true);
    setFiles([]);
    const items: FileItem[] = [];
    try {
      if (requestMode === "photos") {
        pushLog("info", t("backup.log.listing", { dir: PHOTO_DIR }));
        const r = await api.exec(adb, ["shell", "ls", PHOTO_DIR]);
        if (seq !== listSeqRef.current) return;
        // A nonzero ls exit (missing directory, denial, busy device) must not be
        // flattened into the "no files found" warning the videos branch guards.
        if (r.code !== 0) {
          pushLog("error", t("backup.log.listFailed", { error: redactDetail((r.err || r.out || t("backup.log.unknownError")).trim()) }));
        } else {
          for (const line of (r.out || "").split(/\r?\n/)) {
            const name = line.trim();
            if (!name) continue;
            if (name.toLowerCase() === "raw") continue;
            if (hasExt(name, PHOTO_EXTS)) items.push({ phonePath: PHOTO_DIR + name, name, selected: false });
          }
        }
      } else {
        for (const dir of VIDEO_DIRS) {
          try {
            pushLog("info", t("backup.log.listing", { dir }));
            const r = await api.exec(adb, ["shell", "ls", dir]);
            if (seq !== listSeqRef.current) return;
            if (r.code !== 0 || (r.out || "").includes("No such file")) continue;
            for (const line of (r.out || "").split(/\r?\n/)) {
              const name = line.trim();
              if (!name || !hasExt(name, VIDEO_EXTS)) continue;
              items.push({ phonePath: dir + name, name, selected: false });
            }
          } catch {
            /* Continue after a single directory failure */
          }
        }
      }
      if (seq !== listSeqRef.current) return;
      setFiles(items);
      pushLog(
        items.length ? "success" : "warn",
        items.length
          ? t("backup.log.listed", { count: items.length, kind: kindLabel(requestMode) })
          : t("backup.log.noneFound")
      );
    } catch (e) {
      if (seq === listSeqRef.current) {
        pushLog("error", t("backup.log.listFailed", { error: userMessage((e as Error).message) }));
      }
    } finally {
      if (seq === listSeqRef.current) setLoadingList(false);
    }
  };

  const switchMode = (next: Mode) => {
    if (next === mode) return;
    listSeqRef.current++;
    setMode(next);
    setFiles([]);
    setLoadingList(false);
  };

  const setAll = (v: boolean) => setFiles((fs) => fs.map((f) => ({ ...f, selected: v })));

  /* ===== Backup execution (adb pull one file at a time) ===== */
  const startBackup = async () => {
    const selected = files.filter((f) => f.selected);
    if (selected.length === 0) {
      pushLog("warn", t("backup.log.pickBackupFirst", { kind: kindLabel() }));
      return;
    }
    let targetDir = destDir;
    if (!targetDir) {
      const r = await api.folderPick(t("backup.pick.saveTitle", { kind: kindLabel() }));
      if (!r?.path) return;
      targetDir = r.path;
      setDestDir(targetDir);
    }
    const adb = await ensureAdb();
    if (!adb) return;

    setRunning(true);
    setDone(0);
    setTotal(selected.length);
    let okCount = 0;
    const fails: string[] = [];
    pushLog("info", t("backup.log.backupStart", { count: selected.length }));

    for (const f of selected) {
      const localPath = `${targetDir.replace(/[\\/]+$/, "")}\\${f.name}`;
      try {
        const r = await api.exec(adb, ["pull", f.phonePath, localPath]);
        if (r.code === 0) {
          okCount++;
          pushLog("success", `✓ ${f.name}`);
        } else {
          fails.push(f.name);
          pushLog("error", t("backup.log.itemFailed", { name: f.name, error: redactDetail((r.err || r.out || t("backup.log.unknownError")).trim()) }));
        }
      } catch (e) {
        fails.push(f.name);
        pushLog("error", t("backup.log.itemFailed", { name: f.name, error: userMessage((e as Error).message) }));
      }
      setDone((d) => d + 1);
    }

    pushLog(
      fails.length === 0 ? "success" : "warn",
      t("backup.log.backupDone", { ok: okCount, failed: fails.length })
    );
    if (fails.length === 0) {
      toastOk(t("backup.toast.backupDone", { ok: okCount }));
    } else {
      toastDanger(t("backup.toast.backupPartial", { ok: okCount, failed: fails.length }), targetDir);
    }
    setRunning(false);
  };

  /* ===== Contacts: read entries (adb content query) ===== */
  const readContacts = async () => {
    const adb = await ensureAdb();
    if (!adb) return;
    setRunning(true);
    pushLog("info", t("backup.log.readingContacts"));
    try {
      const r = await api.exec(adb, CONTACTS_QUERY);
      if (r.code !== 0) {
        setContacts([]);
        pushLog(
          "error",
          t("backup.log.contactsReadFailed", {
            error: redactDetail((r.err || r.out || "").trim()) || t("backup.log.unknownError"),
          })
        );
      } else {
        const rows: ContactRow[] = [];
        for (const line of (r.out || "").split(/\r?\n/)) {
          const parsed = parseContactQueryLine(line);
          if (parsed) rows.push(parsed);
        }
        setContacts(rows);
        pushLog(rows.length ? "success" : "warn", t("backup.log.contactsRead", { count: rows.length }));
      }
    } catch (e) {
      pushLog("error", t("backup.log.contactsReadFailed", { error: userMessage((e as Error).message) }));
    }
    setRunning(false);
  };

  /* ===== Contacts restore: pick the VCF file ===== */
  const pickVcf = async () => {
    const r = await api.filePick(t("backup.pick.vcfTitle"), t("backup.filter.vcf"));
    if (r?.path) {
      setVcfPath(r.path);
      pushLog("info", t("backup.log.pickedVcf"));
    }
  };

  /* ===== Contacts restore: adb push the VCF to /sdcard/ ===== */
  const uploadVcf = async () => {
    if (!vcfPath) {
      pushLog("warn", t("backup.log.pickVcfFirst"));
      return;
    }
    const adb = await ensureAdb();
    if (!adb) return;
    const rawName = vcfPath.split(/[\\/]/).pop() || "contacts.vcf";
    const fileName = sanitizeDeviceFileName(rawName);
    if (fileName !== rawName) {
      pushLog("warn", t("backup.log.fileNameFallback"));
    }
    setRunning(true);
    pushLog("info", t("backup.log.uploading", { fileName }));
    try {
      const up = await api.exec(adb, ["push", vcfPath, `/sdcard/${fileName}`], "ADB-TRANSFER");
      if (up.code === 0 && !(up.err || "").includes("error")) {
        pushLog("success", t("backup.log.vcfUploaded", { fileName }));
      } else {
        pushLog("error", t("backup.log.uploadFailed", { error: redactDetail((up.err || up.out || t("backup.log.unknownError")).trim()) }));
      }
    } catch (e) {
      pushLog("error", t("backup.log.uploadFailed", { error: userMessage((e as Error).message) }));
    }
    setRunning(false);
  };

  /* ===== Contacts VCF export (content query builds the VCF, push/pull, then parse VCARD count) ===== */
  const exportVcf = async () => {
    const r = await api.folderPick(t("backup.pick.vcfSaveTitle"));
    if (!r?.path) return;
    const savePath = `${r.path.replace(/[\\/]+$/, "")}\\contacts.vcf`;
    setRunning(true);
    pushLog("info", t("backup.log.exporting"));
    try {
      const res = await api.contactsExportVcf(savePath);
      if (res.ok) {
        pushLog("success", t("backup.log.exportDone", { count: res.count }));
        toastOk(t("backup.toast.exportDone", { count: res.count }), savePath);
      } else {
        pushLog("error", t("backup.log.exportFailed", { error: userMessage(res.error) || t("backup.log.unknownError") }));
        toastDanger(t("backup.toast.exportFailed"), userMessage(res.error) || t("backup.log.unknownError"));
      }
    } catch (e) {
      pushLog("error", t("backup.log.exportFailed", { error: userMessage((e as Error).message) }));
      toastDanger(t("backup.toast.exportFailed"), userMessage((e as Error).message));
    }
    setRunning(false);
  };

  const selectedCount = files.filter((f) => f.selected).length;
  const percent = total > 0 ? (done / total) * 100 : 0;
  const adbChip: "default" | "success" | "warning" = adbPath
    ? "success"
    : adbPending
      ? "warning"
      : "default";

  return (
    <>
    <div className="mx-auto max-w-[1400px] px-6 py-6">
      {/* Header: title on the left, status group on the right */}
      <div className="mb-4 flex flex-wrap items-start justify-between gap-3">
        <div>
          <h1 className="page-title">{t("backup.title")}</h1>
          <p className="page-subtitle">
            {t("backup.subtitle")}
          </p>
        </div>
        <div className="flex items-center gap-2">
          <Chip color={dev.connected ? "success" : "default"} variant="soft" size="md">
            <Smartphone size={13} className="mr-1" />
            {dev.connected ? dev.serial || t("backup.chip.connected") : t("backup.chip.disconnected")}
          </Chip>
          <Chip color={adbChip} variant="soft" size="md">
            {adbPath ? t("backup.chip.ready") : t("backup.chip.notConfigured")}
          </Chip>
        </div>
      </div>

      <ToolInstallNotice
        tool="adb"
        status={adbStatus}
        onInstalled={() => { void loadAdbStatus(true); }}
        onLog={pushLog}
        className="mb-4"
      />

      <div className="flex min-h-0 flex-col gap-3">
        <div className="grid grid-cols-1 gap-3 min-[1120px]:grid-cols-[minmax(0,1fr)_320px]">
          {/* ===== Main column: core content (tabs + list) ===== */}
          <Card className="flex min-w-0 flex-col">
            <Card.Header className="flex-col items-stretch gap-3">
              <Tabs variant="secondary" selectedKey={mode} onSelectionChange={(k) => switchMode(k as Mode)}>
                <Tabs.List aria-label={t("backup.tabs.aria")} className="flex flex-wrap gap-x-1">
                  <Tabs.Tab id="photos" className="whitespace-nowrap">
                    <Images size={14} className="mr-1.5 shrink-0" />
                    {t("backup.tabs.photos")}
                  </Tabs.Tab>
                  <Tabs.Tab id="videos" className="whitespace-nowrap">
                    <Video size={14} className="mr-1.5 shrink-0" />
                    {t("backup.tabs.videos")}
                  </Tabs.Tab>
                  <Tabs.Tab id="contacts" className="whitespace-nowrap">
                    <BookUser size={14} className="mr-1.5 shrink-0" />
                    {t("backup.tabs.contacts")}
                  </Tabs.Tab>
                </Tabs.List>
              </Tabs>
              {/* Secondary toolbar: right-aligned on the same row as its content */}
              <div className="flex flex-wrap items-center gap-2">
                {mode !== "contacts" ? (
                  <>
                    <Button variant="secondary" size="sm" className="shrink-0 whitespace-nowrap" onPress={() => void loadList()} isDisabled={loadingList || running}>
                      <RefreshCw size={13} className={loadingList ? "animate-spin" : ""} />
                      {t("backup.button.loadList")}
                    </Button>
                    <Button variant="tertiary" size="sm" className="shrink-0 whitespace-nowrap" onPress={() => setAll(true)} isDisabled={files.length === 0}>
                      <CheckSquare size={13} />
                      {t("backup.button.selectAll")}
                    </Button>
                    <Button variant="tertiary" size="sm" className="shrink-0 whitespace-nowrap" onPress={() => setAll(false)} isDisabled={files.length === 0}>
                      <Square size={13} />
                      {t("backup.button.clear")}
                    </Button>
                    <Chip color="accent" variant="soft" size="sm" className="ml-auto shrink-0 whitespace-nowrap">
                      {t("backup.chip.selected", { selected: selectedCount, total: files.length })}
                    </Chip>
                  </>
                ) : (
                  <>
                    <Button variant="secondary" size="sm" onPress={readContacts} isDisabled={running}>
                      <RefreshCw size={13} />
                      {t("backup.button.readContacts")}
                    </Button>
                  </>
                )}
              </div>
            </Card.Header>

            <Card.Content className="min-h-0 flex-1">
              {mode !== "contacts" ? (
                files.length === 0 ? (
                  <div className="flex h-full min-h-44 flex-col items-center justify-center gap-2 text-center">
                    {mode === "photos" ? (
                      <Images size={22} className="text-foreground/25" />
                    ) : (
                      <Video size={22} className="text-foreground/25" />
                    )}
                    <p className="text-[12.5px] text-foreground/45">
                      {t("backup.empty.loadHint", { kind: kindLabel() })}
                    </p>
                  </div>
                ) : mode === "photos" ? (
                  <div className="grid grid-cols-3 gap-2 sm:grid-cols-4 md:grid-cols-6">
                    {files.map((f) => (
                      <button
                        key={f.phonePath}
                        type="button"
                        onClick={() =>
                          setFiles((fs) =>
                            fs.map((x) => (x.phonePath === f.phonePath ? { ...x, selected: !x.selected } : x))
                          )
                        }
                        className={[
                          "flex flex-col items-center gap-1 rounded-xl border p-2 text-center transition-colors",
                          f.selected
                            ? "border-accent bg-accent/5"
                            : "border-foreground/10 hover:border-foreground/20",
                        ].join(" ")}
                      >
                        <PhotoThumb item={f} />
                        <span className="w-full truncate text-[11px] text-foreground/70" title={f.name}>
                          {f.name}
                        </span>
                        <span className="text-[10px] text-foreground/40">{f.selected ? t("backup.grid.selected") : " "}</span>
                      </button>
                    ))}
                  </div>
                ) : (
                  <Table className="text-[12.5px]">
                    <Table.ScrollContainer className="overflow-auto">
                      <Table.Content
                        aria-label={t("backup.videoListAria")}
                        selectionMode="multiple"
                        selectedKeys={new Set(files.filter((f) => f.selected).map((f) => f.phonePath))}
                        onSelectionChange={(keys) => {
                          const s =
                            keys === "all"
                              ? new Set(files.map((f) => f.phonePath))
                              : new Set(keys as Iterable<string>);
                          setFiles((fs) => fs.map((f) => ({ ...f, selected: s.has(f.phonePath) })));
                        }}
                      >
                        <Table.Header>
                          <Table.Column id="name">{t("backup.table.fileName")}</Table.Column>
                          <Table.Column id="dir">{t("backup.table.sourceDir")}</Table.Column>
                        </Table.Header>
                        <Table.Body>
                          {files.map((f) => (
                            <Table.Row key={f.phonePath} id={f.phonePath}>
                              <Table.Cell>{f.name}</Table.Cell>
                              <Table.Cell>{f.phonePath.replace(f.name, "")}</Table.Cell>
                            </Table.Row>
                          ))}
                        </Table.Body>
                      </Table.Content>
                    </Table.ScrollContainer>
                  </Table>
                )
              ) : contacts.length === 0 ? (
                <div className="flex h-full min-h-44 flex-col items-center justify-center gap-2 text-center">
                  <BookUser size={22} className="text-foreground/25" />
                  <p className="text-[12.5px] text-foreground/45">
                    {t("backup.contactsEmptyHint")}
                  </p>
                </div>
              ) : (
                <Table className="text-[12.5px]">
                  <Table.ScrollContainer className="overflow-auto">
                    <Table.Content aria-label={t("backup.contactsListAria")}>
                      <Table.Header>
                        <Table.Column id="name">{t("backup.table.name")}</Table.Column>
                        <Table.Column id="phone">{t("backup.table.phone")}</Table.Column>
                      </Table.Header>
                      <Table.Body>
                        {contacts.map((c, i) => (
                          <Table.Row key={i} id={String(i)}>
                            <Table.Cell>{c.name}</Table.Cell>
                            <Table.Cell>{c.phone}</Table.Cell>
                          </Table.Row>
                        ))}
                      </Table.Body>
                    </Table.Content>
                  </Table.ScrollContainer>
                </Table>
              )}
            </Card.Content>
          </Card>

          {/* ===== Side column: auxiliary/config area (≤320px) ===== */}
          <Card>
            <Card.Header>
              <h2 className="card__title flex items-center gap-2 text-[15px]">
                {mode === "photos" ? (
                  <Images size={16} className="text-accent" />
                ) : mode === "videos" ? (
                  <Video size={16} className="text-accent" />
                ) : (
                  <BookUser size={16} className="text-accent" />
                )}
                {mode === "photos"
                  ? t("backup.card.photos")
                  : mode === "videos"
                    ? t("backup.card.videos")
                    : t("backup.card.contacts")}
              </h2>
            </Card.Header>
            <Card.Content className="flex flex-1 flex-col gap-4">
              {mode !== "contacts" ? (
                <>
                  <p className="text-[12px] text-foreground/50">
                    {mode === "photos"
                      ? t("backup.source.photos", { dir: PHOTO_DIR })
                      : t("backup.source.videos")}
                  </p>
                  {/* Target directory: input flex-1, browse button right-aligned on the same row */}
                  <div className="flex items-end gap-2">
                    <TextField value={destDir} onChange={setDestDir} isReadOnly className="min-w-0 flex-1">
                      <Label>{t("backup.field.saveLabel")}</Label>
                      <Input placeholder={t("backup.field.savePlaceholder")} />
                    </TextField>
                    <Button
                      variant="outline"
                      size="sm"
                      onPress={async () => {
                        const r = await api.folderPick(t("backup.pick.saveTitle", { kind: kindLabel() }));
                        if (r?.path) {
                          setDestDir(r.path);
                          pushLog("info", t("backup.log.saveDir"));
                        }
                      }}
                    >
                      <FolderOpen size={14} />
                      {t("backup.button.browse")}
                    </Button>
                  </div>
                  {/* Primary action: primary md fullWidth, at card bottom */}
                  <Button
                    variant="primary"
                    size="md"
                    fullWidth
                    onPress={startBackup}
                    isDisabled={running || files.length === 0}
                  >
                    <FolderDown size={15} />
                    {t("backup.button.backupSelected", { kind: kindLabel(), count: selectedCount })}
                  </Button>
                </>
              ) : (
                <>
                  <p className="text-[12px] text-foreground/50">
                    {t("backup.contactsHelp")}
                  </p>
                  {/* Restore: VCF input + pick button right-aligned on the same row */}
                  <div className="flex items-end gap-2">
                    <TextField value={vcfPath} onChange={setVcfPath} isReadOnly className="min-w-0 flex-1">
                      <Label>{t("backup.field.vcfLabel")}</Label>
                      <Input placeholder={t("backup.field.vcfPlaceholder")} />
                    </TextField>
                    <Button variant="outline" size="sm" onPress={pickVcf} aria-label={t("backup.button.vcfAria")}>
                      <FolderOpen size={14} />
                      {t("backup.button.browse")}
                    </Button>
                  </div>
                  <Button variant="secondary" size="sm" fullWidth onPress={uploadVcf} isDisabled={running}>
                    <PhoneIncoming size={14} />
                    {t("backup.button.uploadVcf")}
                  </Button>
                  {/* Primary action: export VCF */}
                  <Button variant="primary" size="md" fullWidth onPress={exportVcf} isDisabled={running}>
                    <FolderDown size={15} />
                    {t("backup.button.exportVcf")}
                  </Button>
                </>
              )}
              <div className="mt-auto rounded-xl border border-foreground/10 bg-foreground/[0.02] p-3 text-[11.5px] leading-relaxed text-foreground/45">
                {mode === "contacts"
                  ? t("backup.hint.contacts")
                  : t("backup.hint.files")}
              </div>
            </Card.Content>
          </Card>
        </div>

        {/* ===== Bottom full-width log bar (progress embedded in the header) ===== */}
        <div className="shrink-0 rounded-2xl border border-foreground/10 bg-surface">
          <div className="flex items-center gap-3 border-b border-foreground/10 px-3 py-2">
            <FileText size={14} className="text-accent" />
            <span className="text-[13px] font-medium">{t("backup.log.title")}</span>
            <div className="flex flex-1 items-center gap-2">
              <ProgressBar
                value={percent}
                color={total > 0 && done >= total ? "success" : "accent"}
                size="sm"
                className="flex-1"
              />
              <span className="w-24 text-right text-[11px] text-foreground/55">
                {total > 0
                  ? done >= total
                    ? t("backup.progress.done", { done, total })
                    : `${done}/${total}`
                  : running
                    ? t("backup.progress.busy")
                    : t("backup.progress.idle")}
              </span>
            </div>
            <Tooltip delay={0}><Button
              variant="ghost"
              size="sm"
              isIconOnly
              onPress={() => clearLogs()}
              aria-label={t("backup.log.clearAria")}
            >
              <Trash2 size={14} />
            </Button><Tooltip.Content><p>{t("backup.log.clearTooltip")}</p></Tooltip.Content></Tooltip>
          </div>
          <div
            ref={logRef}
            className="mono-log min-h-24 max-h-44 overflow-y-auto rounded-b-2xl bg-foreground/[0.03] p-3 text-[11.5px] leading-relaxed"
          >
            {logs.length === 0 ? (
              <PageEmpty title={t("backup.log.emptyTitle")} hint={t("backup.log.emptyHint")} />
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
    </div>
    <ToastProvider placement="top" queue={toastQueue} />
    </>
  );
}
