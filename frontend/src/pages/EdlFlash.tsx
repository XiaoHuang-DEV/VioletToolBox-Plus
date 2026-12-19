import { useCallback, useEffect, useMemo, useRef, useState } from "react";
import type { Selection } from "@heroui/react";
import {
  Button,
  Card,
  Chip,
  Input,
  Label,
  ProgressBar,
  Table,
  TextField,
  Tooltip,
  SearchField,
  AlertDialog,
  Select,
  ListBox,
} from "@heroui/react";



import {
  FolderOpen,
  FileBox,
  FileText,
  KeyRound,
  Cpu,
  Upload,
  Search,
  Database,
  Save,
  PenLine,
  Eraser,
  Square,
  Play,
  Trash2,
  RotateCcw,
  LockOpen,
  Wrench,
  ShieldCheck,
  GitBranch,
  Info,
  Bug,
  ChevronDown,
  RefreshCw,
  CloudDownload,
} from "lucide-react";
import { PageEmpty } from "../components/PageEmpty";
import { CheckboxOption } from "../components/Choice";
import { SelectionCheckbox } from "../components/SelectionCheckbox";
import { api, onHostEvent } from "../lib/api";
import { userMessage } from "../lib/userMessage";
import { clampPercent } from "../lib/percent";
import {
  startDoneWatchdog,
  startDoneWatchdogBudget,
  DoneBuffer,
  doneTimeoutMessage,
  type DoneWatchdog,
} from "../lib/awaitDone";
import { ougaRequiresProductBinding } from "../lib/ougaProductBinding";
import ConfirmDialog, { ConfirmSpec } from "../components/ConfirmDialog";
import { useI18n, type I18nKey, type InterpolateParams } from "../i18n";
import { useLogLines, type LogLine } from "../lib/useLogLines";

interface EdlDoneEvent {
  ok: boolean;
  error?: string;
  operationId?: number;
  epoch?: string;
}

interface CloudLoaderOption {
  displayName: string;
  brandName: string;
  folderName: string;
  downloadUrl: string;
  requiresOplusPackage: boolean;
  sortOrder: number;
  loaderType: string;
  firehoseProfile: string;
  authType: string;
}

const cloudLoaderKey = (o: CloudLoaderOption) => `${o.brandName}/${o.folderName}/${o.displayName}`;

interface PartitionRow {
  name: string;
  lun: string;
  start: string;
  end: string;
  size: string;
  file: string;
  selected: boolean;
}

const fileName = (path: string) => path.split(/[\\/]/).pop() || path;
const parentDir = (path: string) => path.replace(/[\\/][^\\/]*$/, "");
type EdlVariant = "generic" | "oplus";

interface EdlVariantProfile {
  requiresSignature: boolean;
  digestOptional: boolean;
  showsStorage: boolean;
  showsSlotChip: boolean;
  showsSkipPatch: boolean;
  showsGptTools: boolean;
  showsSlotTools: boolean;
  showsVersionInfo: boolean;
  showsBugReport: boolean;
  showsInlineLunFormat: boolean;
  showsGenericLunFooter: boolean;
}

// The two EDL routes share the partition engine but keep their flow rules
// explicit here instead of scattering string comparisons through the page.
const EDL_PROFILES: Record<EdlVariant, EdlVariantProfile> = {
  oplus: {
    requiresSignature: true,
    digestOptional: false,
    showsStorage: false,
    showsSlotChip: false,
    showsSkipPatch: false,
    showsGptTools: false,
    showsSlotTools: false,
    showsVersionInfo: false,
    showsBugReport: false,
    showsInlineLunFormat: true,
    showsGenericLunFooter: false,
  },
  generic: {
    requiresSignature: false,
    digestOptional: true,
    showsStorage: true,
    showsSlotChip: true,
    showsSkipPatch: true,
    showsGptTools: true,
    showsSlotTools: true,
    showsVersionInfo: true,
    showsBugReport: true,
    showsInlineLunFormat: false,
    showsGenericLunFooter: true,
  },
};


export default function EdlFlashPage({
  title,
  subtitle,
  variant = "oplus",
}: {
  title?: string;
  subtitle?: string;
  variant?: EdlVariant;
}) {
  const { t } = useI18n();
  const profile = EDL_PROFILES[variant];
  const [devprg, setDevprg] = useState("");
  const [digest, setDigest] = useState("");
  const [sig, setSig] = useState("");
  const [romFolder, setRomFolder] = useState("");
  const [rawXmls, setRawXmls] = useState<string[]>([]);
  const [port, setPort] = useState<string | null>(null);
  const [portBusy, setPortBusy] = useState(false);
  const [flashing, setFlashing] = useState(false);
  const [opBusy, setOpBusy] = useState(false);
  const [progress, setProgress] = useState(0);
  const [search, setSearch] = useState("");
  const [partitions, setPartitions] = useState<PartitionRow[]>([]);
  const [lunInput, setLunInput] = useState("");
  const [slotOpen, setSlotOpen] = useState(false);
  const [slotTarget, setSlotTarget] = useState<"a" | "b">("a");
  const [currentSlot, setCurrentSlot] = useState<string | null>(null);
  const [versionTitle, setVersionTitle] = useState<string | null>(null);
  const [versionRows, setVersionRows] = useState<{ name: string; value: string }[]>([]);
  const [autoReboot, setAutoReboot] = useState(false);
  const [storage, setStorage] = useState<"ufs" | "emmc">("ufs");
  const [exportXml, setExportXml] = useState(true);
  const [protectLun5, setProtectLun5] = useState(true);
  const [formatDataAfter, setFormatDataAfter] = useState(false);
  const [skipPatch, setSkipPatch] = useState(false);
  const [expectedProduct, setExpectedProduct] = useState("");
  const [cloudLoaders, setCloudLoaders] = useState<CloudLoaderOption[]>([]);
  const [cloudCatalogBusy, setCloudCatalogBusy] = useState(false);
  const [cloudSelected, setCloudSelected] = useState("");
  const [cloudDownloading, setCloudDownloading] = useState(false);
  const [cloudProgress, setCloudProgress] = useState(0);
  // ── OCDT local tools (offline, no device) ──
  const [ocdtOpen, setOcdtOpen] = useState(false);
  const [ocdtInput, setOcdtInput] = useState("");
  const [ocdtResult, setOcdtResult] = useState<{
    version: number;
    dataOffset: number;
    dataLength: number;
    projectIds: number[];
    projectIdsMatch: boolean;
    projectIdEmpty: boolean;
    variant: string;
    fileType: string;
    matchedDevice: string | null;
    mtkNeedsOsig: boolean;
    hasOsig: boolean;
    osigVersion: number | null;
    osigDeviceId: string;
    osigMd5: string;
    hasTdcoCopy: boolean;
    hasRsaSignature: boolean;
    hasBackupOsig: boolean;
  } | null>(null);
  const [genProjId, setGenProjId] = useState("");
  const [genSize, setGenSize] = useState<"8mb" | "128kb">("128kb");
  const [genVariant, setGenVariant] = useState("standard");
  const [genStrId, setGenStrId] = useState("");
  const [genOsigFile, setGenOsigFile] = useState("");
  const [genDir, setGenDir] = useState("");
  const [confirmState, setConfirmState] = useState<ConfirmSpec | null>(null);
  const { logs, pushLog, clearLogs } = useLogLines();
  const logRef = useRef<HTMLDivElement>(null);
  const edlDoneRef = useRef<{ id: number; epoch?: string; resolve: (ev: EdlDoneEvent) => void } | null>(null);
  const edlDoneBufferRef = useRef<DoneBuffer<EdlDoneEvent>>(new DoneBuffer());
  const watchdogRef = useRef<DoneWatchdog | null>(null);
  const activeOperationRef = useRef<number | null>(null);
  const rejectDoneRef = useRef<((err: Error) => void) | null>(null);

  const onWatchdogTimeout = useCallback(() => {
    watchdogRef.current = null;
    pushLog("warn", doneTimeoutMessage());
    void api.edlStop().catch(() => undefined);
    rejectDoneRef.current?.(new Error(doneTimeoutMessage()));
  }, [pushLog]);

  const armWatchdog = useCallback(() => {
    watchdogRef.current?.clear();
    watchdogRef.current = startDoneWatchdog("edl", onWatchdogTimeout);
  }, [onWatchdogTimeout]);

  const bumpWatchdog = useCallback(() => {
    watchdogRef.current?.bump();
  }, []);

  // Long EDL operations are acknowledged when the backend emits edl.done,
  // not when the bridge accepts the task. Each task id is matched so a late done
  // event from a cancelled task cannot resolve the current operation.
  const runEdlTask = useCallback(
    async (
      startKey: I18nKey,
      successKey: I18nKey,
      failKey: I18nKey,
      submit: () => Promise<unknown>,
      startParams?: InterpolateParams
    ) => {
      setOpBusy(true);
      pushLog("info", t(startKey, startParams));
      let resolveDone!: (ev: EdlDoneEvent) => void;
      let rejectDone!: (err: Error) => void;
      const done = new Promise<EdlDoneEvent>((resolve, reject) => {
        resolveDone = resolve;
        rejectDone = reject;
      });
      let operationId: number | undefined;
      let operationEpoch: string | undefined;
      rejectDoneRef.current = rejectDone;
      try {
        const ack = (await submit()) as { operationId?: number; epoch?: string } | undefined;
        operationId = ack?.operationId;
        operationEpoch = ack?.epoch;
        if (typeof operationId !== "number") {
          throw new Error(t("edlFlash.error.noOpId"));
        }
        const identity = { operationId, epoch: operationEpoch };
        activeOperationRef.current = operationId;
        const buffered = edlDoneBufferRef.current.take(identity);
        // Drop leftovers from the superseded task before waiting on this one.
        edlDoneBufferRef.current.clear();
        if (buffered) {
          resolveDone(buffered);
        } else {
          edlDoneRef.current = { id: operationId, epoch: operationEpoch, resolve: resolveDone };
          armWatchdog();
        }
        const result = await done;
        if (!result.ok) throw new Error(result.error || t("edlFlash.error.taskFailed"));
        pushLog("success", t(successKey));
      } catch (e) {
        console.error(e);
        pushLog("error", t(failKey));
      } finally {
        watchdogRef.current?.clear();
        watchdogRef.current = null;
        activeOperationRef.current = null;
        rejectDoneRef.current = null;
        if (operationId !== undefined) {
          edlDoneBufferRef.current.remove({ operationId, epoch: operationEpoch });
          if (edlDoneRef.current?.id === operationId) edlDoneRef.current = null;
        }
        setOpBusy(false);
      }
    },
    [pushLog, armWatchdog, t]
  );

  // Clear the pending watchdog when the page unmounts.
  useEffect(() => () => {
    watchdogRef.current?.clear();
    watchdogRef.current = null;
  }, []);

  useEffect(() => {
    logRef.current?.scrollTo({ top: logRef.current.scrollHeight });
  }, [logs]);

  useEffect(() => {
    return onHostEvent((ev) => {
      if (ev.method === "log") {
        const e = ev.args as { level?: string; message?: string; channel?: string } | null | undefined;
        if (e?.channel === "edl" || !e?.channel) {
          const message = e?.message || "";
          if (message.startsWith("__EDL_VERSION_ROW__|")) {
            const [, name = "", value = ""] = message.split("|");
            setVersionRows((rows) => [
              ...rows.filter((row) => row.name !== name),
              { name, value },
            ]);
            pushLog("info", t("edlFlash.log.versionRow", { name, value }));
            return;
          }
          if (message.startsWith("__EDL_VERSION_HEADER__|")) {
            setVersionTitle(message.split("|")[1] || "");
            return;
          }
          if (message.startsWith("__EDL_SLOT__|")) {
            setCurrentSlot(message.split("|")[1]?.toUpperCase() || null);
            pushLog("success", t("edlFlash.log.currentSlot", { slot: message.split("|")[1]?.toUpperCase() || "" }));
            return;
          }
          if (message === "__EDL_VERSION_DONE__") {
            pushLog("success", t("edlFlash.log.versionDone"));
            return;
          }
          pushLog((e?.level as LogLine["level"]) || "info", message);
        }
      }
      if (ev.method === "edlCloudProgress") {
        const p = ev.args as { percent?: number } | null | undefined;
        if (typeof p?.percent === "number") setCloudProgress(clampPercent(p.percent));
        return;
      }
      if (ev.method === "progress") {
        const p = ev.args as { percent?: number; operationId?: number } | null | undefined;
        if (typeof p?.operationId === "number" &&
            activeOperationRef.current !== null &&
            p.operationId !== activeOperationRef.current) {
          return;
        }
        if (typeof p?.percent === "number") {
          setProgress(clampPercent(p.percent));
          bumpWatchdog();
        }
      }
      if (ev.method === "edl.done") {
        const result = ev.args as EdlDoneEvent | null | undefined;
        if (typeof result?.operationId !== "number") return;
        const current = edlDoneRef.current;
        const epochMatches = !current?.epoch || !result.epoch || current.epoch === result.epoch;
        if (current?.id === result.operationId && epochMatches) {
          edlDoneRef.current = null;
          current.resolve(result);
        } else {
          edlDoneBufferRef.current.store(result);
        }
      }
    });
  }, [pushLog, bumpWatchdog, t]);

  const pickFile = async (
    setter: (v: string) => void,
    title: string,
    filter: string
  ) => {
    const r = await api.filePick(title, filter);
    if (r?.path) setter(r.path);
  };

  const loadCloudLoaders = useCallback(async () => {
    setCloudCatalogBusy(true);
    try {
      const r = await api.edlCloudLoaders();
      const loaders = r?.loaders ?? [];
      setCloudLoaders(loaders);
      setCloudSelected((prev) =>
        prev && loaders.some((l) => cloudLoaderKey(l) === prev) ? prev : ""
      );
      if (loaders.length > 0) {
        pushLog("info", t("edlFlash.cloud.catalogLoaded", { count: loaders.length }));
      } else {
        pushLog("warn", t("edlFlash.cloud.empty"));
      }
    } catch (e) {
      pushLog("error", t("edlFlash.cloud.catalogFailed", { error: userMessage((e as Error).message) }));
    } finally {
      setCloudCatalogBusy(false);
    }
  }, [pushLog, t]);

  useEffect(() => {
    // Loading the cloud catalog toggles the local busy state and log after mount.
    // eslint-disable-next-line react-hooks/set-state-in-effect
    void loadCloudLoaders();
  }, [loadCloudLoaders]);

  const applyCloudLoader = async () => {
    const loader = cloudLoaders.find((l) => cloudLoaderKey(l) === cloudSelected);
    if (!loader) {
      pushLog("warn", t("edlFlash.cloud.needSelect"));
      return;
    }
    setCloudDownloading(true);
    setCloudProgress(0);
    pushLog("info", t("edlFlash.cloud.downloading", { name: loader.displayName }));
    try {
      const r = await api.edlCloudDownload(loader);
      if (r?.programmer) {
        setDevprg(r.programmer);
        setDigest(r.digest || "");
        setSig(r.sig || "");
      }
      pushLog("success", t("edlFlash.cloud.downloaded", { name: loader.displayName }));
    } catch (e) {
      pushLog("error", t("edlFlash.cloud.loadFailedDetail", { error: userMessage((e as Error).message) }));
    } finally {
      setCloudDownloading(false);
      setCloudProgress(0);
    }
  };

  const runRebootToEdl = async () => {
    if (!port) {
      pushLog("warn", t("edlFlash.warn.noPort"));
      return;
    }
    setOpBusy(true);
    try {
      const r = await api.edlRebootToEdl(port, storage);
      if (!r?.ok) pushLog("error", userMessage(r?.error) || t("edlFlash.error.rebootSendFailed"));
    } catch (e) {
      pushLog("error", t("edlFlash.error.rebootEdl", { error: userMessage((e as Error).message) }));
    }
    setOpBusy(false);
  };

  const runOcdtAnalyze = async () => {
    if (!ocdtInput) {
      pushLog("warn", t("edlFlash.warn.pickOcdt"));
      return;
    }
    try {
      const r = await api.edlOcdtAnalyze(ocdtInput);
      if (r?.ok && r.analysis) {
        setOcdtResult(r.analysis);
        pushLog(
          "success",
          t("edlFlash.log.ocdtAnalyzed", {
            fileType: r.analysis.fileType,
            list: r.analysis.projectIds.join(", "),
            variant: r.analysis.variant,
          })
        );
      } else {
        pushLog("error", userMessage(r?.error) || t("edlFlash.error.analyzeFailed"));
      }
    } catch (e) {
      pushLog("error", t("edlFlash.error.analyzeFailedDetail", { error: userMessage((e as Error).message) }));
    }
  };

  const runOcdtGenerate = async () => {
    const projId = Number.parseInt(genProjId, 10);
    if (!projId || projId < 1 || projId > 65535) {
      pushLog("warn", t("edlFlash.warn.projIdRange"));
      return;
    }
    if (!genDir) {
      pushLog("warn", t("edlFlash.warn.pickOutputDir"));
      return;
    }
    try {
      const r = await api.edlOcdtGenerate({
        projId,
        size: genSize,
        variant: genVariant,
        strId: genStrId.trim() || undefined,
        osigFile: genOsigFile || undefined,
        destDir: genDir,
      });
      if (r?.ok) pushLog("success", t("edlFlash.log.ocdtGenerated"));
      else pushLog("error", userMessage(r?.error) || t("edlFlash.error.generateFailed"));
    } catch (e) {
      pushLog("error", t("edlFlash.error.generateFailedDetail", { error: userMessage((e as Error).message) }));
    }
  };

  const runExportLogs = async () => {
    const dir = await api.folderPick(t("edlFlash.pick.logDir"));
    if (!dir?.path) return;
    try {
      const r = await api.edlExportLogs(dir.path);
      if (r?.ok)
        pushLog(
          "success",
          t("edlFlash.log.exported")
        );
      else pushLog("error", userMessage(r?.error) || t("edlFlash.error.exportFailed"));
    } catch (e) {
      pushLog("error", t("edlFlash.error.exportFailedDetail", { error: userMessage((e as Error).message) }));
    }
  };

  const detectPort = async () => {
    setPortBusy(true);
    pushLog("info", t("edlFlash.log.detectingPort"));
    try {
      const r = await api.invoke<{ port: string | null; error?: string } | null>("edl.detect");
      if (r?.port) {
        setPort(r.port);
        pushLog("success", t("edlFlash.log.portFound", { port: r.port }));
      } else {
        setPort(null);
        pushLog("warn", userMessage(r?.error) || t("edlFlash.warn.portNotFound"));
      }
    } catch (e) {
      pushLog("error", t("edlFlash.error.detectFailed", { error: userMessage((e as Error).message) }));
    }
    setPortBusy(false);
  };

  const enterFirehose = async () => {
    if (!port) {
      pushLog("warn", t("edlFlash.warn.enterPort"));
      return;
    }
    if (!devprg) {
      pushLog("warn", t("edlFlash.warn.pickDevprg"));
      return;
    }
    if (profile.requiresSignature && !digest) {
      pushLog("warn", t("edlFlash.warn.pickDigest"));
      return;
    }
    if (profile.requiresSignature && !sig) {
      pushLog("warn", t("edlFlash.warn.pickSig"));
      return;
    }
    setFlashing(true);
    setProgress(0);
    let rejectTimeout: ((error: Error) => void) | undefined;
    const timedOut = new Promise<never>((_, reject) => {
      rejectTimeout = reject;
    });
    const watchdog = startDoneWatchdogBudget(300_000, () => {
      pushLog("warn", t("edlFlash.warn.firehoseTimeout"));
      void api.edlStop().catch(() => undefined);
      rejectTimeout?.(new Error(t("edlFlash.error.firehoseTimeout")));
    });
    try {
      const request = api.invoke<{ ok: boolean; error?: string }>("edl.enterFirehose", {
        port,
        devprg,
        digest: digest || null,
        sig: profile.requiresSignature ? sig : null,
        requireDigest: profile.requiresSignature,
        verify: profile.requiresSignature,
        storage,
      });
      // edl.enterFirehose is a long op: the bridge can keep the request pending
      // for hours after a stopped session, which would hold the busy state far
      // past the watchdog. Race it so the timeout releases the page, and keep
      // the request's own failure handled in case it settles later.
      request.catch(() => undefined);
      const r = await Promise.race([request, timedOut]);
      if (r.ok) {
        pushLog("success", t("edlFlash.log.firehoseReady"));
      } else {
        pushLog("error", userMessage(r.error) || t("edlFlash.error.enterFirehoseFailed"));
      }
    } catch (e) {
      pushLog("error", t("edlFlash.error.enterFirehoseFailedDetail", { error: userMessage((e as Error).message) }));
    } finally {
      watchdog.clear();
      setFlashing(false);
    }
  };

  const loadEncryptedRom = async () => {
    const picked = await api.filePick(
      t("edlFlash.pick.romFile"),
      t("edlFlash.filter.romFile")
    );
    if (!picked?.path) return;
    setPartitions([]);
    setRawXmls([]);
    setExpectedProduct("");
    setOpBusy(true);
    pushLog("info", t("edlFlash.log.decrypting"));
    try {
      const r = await api.vfLoadRomFile(picked.path);
      setRomFolder(r.imagesPath || r.romPath);
      setRawXmls((r.xmlFiles || []).map((x) => x.path));
      pushLog(
        "success",
        t("edlFlash.log.romLoaded", { count: r.xmlFiles?.length ?? 0 })
      );
    } catch (e) {
      pushLog("error", t("edlFlash.error.romDecryptFailed", { error: userMessage((e as Error).message) }));
    } finally {
      setOpBusy(false);
    }
  };

  const loadXml = async () => {
    const r = await api.filePickMany(
      t("edlFlash.pick.flashFiles"),
      t("edlFlash.filter.flashFiles")
    );
    if (!r?.paths?.length) return;

    const paths = Array.from(new Set(r.paths));
    const dirs = new Set(paths.map(parentDir));
    if (dirs.size > 1) {
      pushLog("warn", t("edlFlash.warn.sameDir"));
      return;
    }

    const dir = parentDir(paths[0]);
    // A package selection is atomic: never let the previous table survive
    // against the new XML set or its images directory.
    setPartitions([]);
    setRawXmls(paths);
    setRomFolder(dir);
    setExpectedProduct("");
    pushLog(
      "success",
      t("edlFlash.log.filesSelected", {
        count: paths.length,
        multi: paths.length > 1 ? t("edlFlash.log.multiXml") : "",
      })
    );
    if (paths.length > 1) {
      pushLog("info", paths.map(fileName).join(t("common.listSeparator")));
    }

    try {
      const parsed = await api.invoke<PartitionRow[]>("edl.parseXml", { paths });
      setPartitions(
        (parsed || []).map((p) => ({ ...p, selected: p.selected ?? false }))
      );
      pushLog("info", t("edlFlash.log.parsedPartitions", { count: parsed?.length ?? 0 }));
    } catch (e) {
      setPartitions([]);
      pushLog("error", t("edlFlash.error.parseFailed", { error: userMessage((e as Error).message) }));
    }
  };

  const filtered = useMemo(
    () => partitions.filter((p) => p.name.toLowerCase().includes(search.toLowerCase())),
    [partitions, search]
  );

  // Two-way bridge between the controlled Table selection (Set<Key> | "all") and existing partitions[].selected.
  const selectedKeys: Selection = useMemo(() => {
    if (filtered.length === 0) return new Set<string>();
    if (filtered.every((p) => p.selected)) return "all";
    return new Set(filtered.filter((p) => p.selected).map((p) => p.name));
  }, [filtered]);

  const handleSelectionChange = (keys: Selection) => {
    const visible = new Set(filtered.map((p) => p.name));
    setPartitions((ps) =>
      ps.map((p) =>
        !visible.has(p.name)
          ? p
          : keys === "all"
            ? { ...p, selected: true }
            : { ...p, selected: keys.has(p.name) }
      )
    );
  };

  const selectedCount = partitions.filter((p) => p.selected).length;

  const requirePort = (): string | null => {
    if (!port) {
      pushLog("warn", t("edlFlash.warn.enterPort"));
      return null;
    }
    return port;
  };

  // Read table (edl.readTable): reuse the existing partition Table render path and keep the selection.
  const readTable = async () => {
    const p = requirePort();
    if (!p) return;
    setOpBusy(true);
    pushLog("info", t("edlFlash.log.readingTable"));
    try {
      const rows = (await api.edlReadTable(p, storage)) ?? [];
      setPartitions((ps) =>
        rows.map((r) => {
          const prev = ps.find((x) => x.name === r.name);
          return { ...r, file: prev?.file ?? "", selected: prev?.selected ?? false };
        })
      );
      pushLog("success", t("edlFlash.log.tableRead", { count: rows.length }));
    } catch (e) {
      pushLog("error", t("edlFlash.error.tableReadFailed", { error: userMessage((e as Error).message) }));
    }
    setOpBusy(false);
  };

  // Backup selected (edl.backupPartitions; exportXml controlled by the UI switch).
  const backupSelected = async () => {
    const p = requirePort();
    if (!p) return;
    const sel = partitions.filter((x) => x.selected);
    if (sel.length === 0) {
      pushLog("warn", t("edlFlash.warn.pickBackupPartitions"));
      return;
    }
    const dir = await api.folderPick(t("edlFlash.pick.backupDir"));
    if (!dir?.path) return;
    await runEdlTask(
      "edlFlash.log.backupStart",
      "edlFlash.log.backupDone",
      "edlFlash.log.backupFailed",
      () =>
        api.edlBackupPartitions({
          port: p,
          partitions: sel,
          destDir: dir.path,
          exportXml,
          storage,
        }),
      { count: sel.length }
    );
  };

  // Flash selected (edl.flashSelected; protectLun5/autoReboot passed through to the backend; skipPatch applies to whole-package flash only).
  const flashSelected = async () => {
    const p = requirePort();
    if (!p) return;
    const sel = partitions.filter((x) => x.selected);
    if (sel.length === 0) {
      pushLog("warn", t("edlFlash.warn.pickFlashPartitions"));
      return;
    }
    // Destructive op: confirmation dialog (backend also gates confirm=FLASH-BOOT;
    // formatDataAfter additionally requires ERASE, joined by +).
    const flashList = sel
      .slice(0, 8)
      .map((x) => `  · ${x.name}`)
      .join("\n");
    const flashMore =
      sel.length > 8 ? t("edlFlash.dialog.flashDescMore", { count: sel.length }) : "";
    const flashPhrase = formatDataAfter ? "FLASH-BOOT+ERASE" : "FLASH-BOOT";
    const requiresBinding = ougaRequiresProductBinding(sel.map((x) => x.name)) || rawXmls.length > 0;
    const productCode = expectedProduct.trim();
    if (requiresBinding && !productCode) {
      pushLog("error", t("edlFlash.error.expectedProductRequired"));
      return;
    }
    // Static preflight first: never open the destructive confirm dialog when the
    // selected images, LBA bounds, confirm word or package manifest are invalid.
    setOpBusy(true);
    try {
      const pre = await api.edlFlashPreflight({
        port: p,
        partitions: sel,
        imagesPath: romFolder || undefined,
        options: { protectLun5, autoReboot, formatDataAfter },
        storage,
        confirm: flashPhrase,
      });
      const errors = pre?.errors ?? [];
      if (!pre?.ok || pre.ready !== true || errors.length > 0) {
        pushLog("error", t("edlFlash.log.preflightFailed"));
        for (const err of errors) pushLog("error", err);
        if (!pre?.ok || !errors.length) pushLog("error", t("edlFlash.error.preflightNotReady"));
        return;
      }
      for (const warning of pre.warnings ?? []) pushLog("warn", warning);
    } catch (e) {
      pushLog("error", t("edlFlash.error.preflightFailedDetail", { error: userMessage((e as Error).message) }));
      return;
    } finally {
      setOpBusy(false);
    }
    setConfirmState({
      title: t("edlFlash.dialog.flashTitle", {
        count: sel.length,
        suffix: formatDataAfter ? t("edlFlash.dialog.flashFormatSuffix") : "",
      }),
      description:
        t("edlFlash.dialog.flashDescHead", { list: flashList }) +
        flashMore +
        "\n\n" +
        (formatDataAfter
          ? t("edlFlash.dialog.flashFormatWarn")
          : t("edlFlash.dialog.flashNormalWarn")) +
        t("edlFlash.dialog.flashCritical") +
        t("edlFlash.dialog.flashConfirmHint", { phrase: flashPhrase }),
      confirmText: flashPhrase,
      action: () =>
        runEdlTask(
          "edlFlash.log.flashStart",
          "edlFlash.log.flashDone",
          "edlFlash.log.flashFailed",
          () =>
            api.edlFlashSelected({
              port: p,
              partitions: sel,
              imagesPath: romFolder || undefined,
              options: { protectLun5, autoReboot, formatDataAfter },
              expectedProduct: requiresBinding ? productCode : undefined,
              storage,
              confirm: flashPhrase,
            }),
          { count: sel.length }
        ),
    });
  };

  // Erase selected (edl.erasePartitions, dangerous).
  const eraseSelected = async () => {
    const p = requirePort();
    if (!p) return;
    const sel = partitions.filter((x) => x.selected);
    if (sel.length === 0) {
      pushLog("warn", t("edlFlash.warn.pickErasePartitions"));
      return;
    }
    // Destructive op: confirmation dialog (backend also gates confirm=ERASE; locked critical partitions are rejected).
    const eraseList = sel
      .slice(0, 8)
      .map((x) => `  · ${x.name}`)
      .join("\n");
    const eraseMore =
      sel.length > 8 ? t("edlFlash.dialog.eraseDescMore", { count: sel.length }) : "";
    setConfirmState({
      title: t("edlFlash.dialog.eraseTitle", { count: sel.length }),
      description:
        t("edlFlash.dialog.eraseDescHead", { list: eraseList }) +
        eraseMore +
        "\n\n" +
        t("edlFlash.dialog.eraseWarn") +
        t("edlFlash.dialog.eraseCritical"),
      confirmText: "ERASE",
      action: () =>
        (async () => {
          pushLog(
            "warn",
            t("edlFlash.log.eraseWarn", {
              count: sel.length,
              list: sel.slice(0, 5).map((x) => x.name).join(t("common.listSeparator")), 
              tail: sel.length > 5 ? t("edlFlash.log.andMore") : "",
            })
          );
          await runEdlTask(
            "edlFlash.log.eraseStart",
            "edlFlash.log.eraseDone",
            "edlFlash.log.eraseFailed",
            () =>
              api.edlErasePartitions({ port: p, partitions: sel, storage, confirm: "ERASE" }),
            { count: sel.length }
          );
        })(),
    });
  };

  // Stop (edl.stop).
  const stopEdl = async () => {
    pushLog("info", t("edlFlash.log.stopping"));
    try {
      await api.edlStop();
      pushLog("success", t("edlFlash.log.stopped"));
    } catch (e) {
      pushLog("error", t("edlFlash.error.stopFailed", { error: userMessage((e as Error).message) }));
    }
  };

  // Flash whole package (edl.flashRom).
  const flashRom = async () => {
    const p = requirePort();
    if (!p) return;
    if (!devprg) {
      pushLog("warn", t("edlFlash.warn.pickDevprg"));
      return;
    }
    if (profile.requiresSignature && !digest) {
      pushLog("warn", t("edlFlash.warn.pickDigest"));
      return;
    }
    if (profile.requiresSignature && !sig) {
      pushLog("warn", t("edlFlash.warn.pickSig"));
      return;
    }
    const sel = partitions.filter((x) => x.selected);
    if (sel.length === 0) {
      pushLog("warn", t("edlFlash.warn.pickFlashPartitions"));
      return;
    }
    const requiresBinding = ougaRequiresProductBinding(sel.map((x) => x.name)) || rawXmls.length > 0;
    const productCode = expectedProduct.trim();
    if (requiresBinding && !productCode) {
      pushLog("error", t("edlFlash.error.expectedProductRequired"));
      return;
    }
    // Destructive op: confirmation dialog (backend also gates confirm=FLASH-ROM).
    setConfirmState({
      title: t("edlFlash.dialog.flashRomTitle"),
      description: t("edlFlash.dialog.flashRomDesc", { count: sel.length }),
      confirmText: "FLASH-ROM",
      confirmLabel: t("edlFlash.dialog.flashRomConfirm"),
      action: () =>
        (async () => {
          setProgress(0);
          await runEdlTask(
            "edlFlash.log.flashRomStart",
            "edlFlash.log.flashRomDone",
            "edlFlash.log.flashRomFailed",
            () =>
              api.edlFlashRom({
                port: p,
                devprg,
                digest: digest || "",
                sig: profile.requiresSignature ? sig : "",
                requireDigest: profile.requiresSignature,
                verify: profile.requiresSignature,
                storage,
                partitions: sel,
                options: { protectLun5, skipPatch, autoReboot },
                imagesPath: romFolder || undefined,
                expectedProduct: requiresBinding ? productCode : undefined,
                xmls: rawXmls.map((path) => ({ name: fileName(path), path })),
                confirm: "FLASH-ROM",
              }),
            { count: sel.length }
          );
        })(),
    });
  };

  // Factory reset (edl.factoryReset, dangerous).
  const factoryReset = async () => {
    const p = requirePort();
    if (!p) return;
    // Destructive op: confirmation dialog (backend also gates confirm=RESET).
    setConfirmState({
      title: t("edlFlash.dialog.resetTitle"),
      description: t("edlFlash.dialog.resetDesc"),
      confirmText: "RESET",
      action: () =>
        (async () => {
          pushLog("warn", t("edlFlash.log.resetWarn"));
          await runEdlTask(
            "edlFlash.log.resetStart",
            "edlFlash.log.resetDone",
            "edlFlash.log.resetFailed",
            () => api.edlFactoryReset(p, "RESET", storage)
          );
        })(),
    });
  };

  // Backup GPT (edl.backupGpt).
  const backupGpt = async () => {
    const p = requirePort();
    if (!p) return;
    const dir = await api.folderPick(t("edlFlash.pick.gptDir"));
    if (!dir?.path) return;
    await runEdlTask(
      "edlFlash.log.gptBackupStart",
      "edlFlash.log.gptBackupDone",
      "edlFlash.log.gptBackupFailed",
      () => api.edlBackupGpt({ port: p, destDir: dir.path, storage })
    );
  };

  // Backup modem fingerprint (edl.backupModemFingerprint).
  const backupModem = async () => {
    const p = requirePort();
    if (!p) return;
    const dir = await api.folderPick(t("edlFlash.pick.modemDir"));
    if (!dir?.path) return;
    await runEdlTask(
      "edlFlash.log.modemBackupStart",
      "edlFlash.log.modemBackupDone",
      "edlFlash.log.modemBackupFailed",
      () => api.edlBackupModemFingerprint({ port: p, destDir: dir.path, storage })
    );
  };

  // Force OEM unlock (edl.forceOem, dangerous).
  const forceOem = async () => {
    const p = requirePort();
    if (!p) return;
    // Destructive op: confirmation dialog (backend also gates confirm=CONFIRM-UNLOCK).
    setConfirmState({
      title: t("edlFlash.dialog.oemTitle"),
      description: t("edlFlash.dialog.oemDesc"),
      confirmText: "CONFIRM-UNLOCK",
      action: () =>
        (async () => {
          pushLog("warn", t("edlFlash.log.oemWarn"));
          await runEdlTask(
            "edlFlash.log.oemStart",
            "edlFlash.log.oemDone",
            "edlFlash.log.oemFailed",
            () => api.edlForceOem(p, "CONFIRM-UNLOCK", storage)
          );
        })(),
    });
  };

  // Format LUN (edl.formatLun, dangerous).
  const formatLun = async () => {
    const p = requirePort();
    if (!p) return;
    const lun = lunInput.trim();
    if (!/^\d+$/.test(lun)) {
      pushLog("warn", t("edlFlash.warn.lunInvalid"));
      return;
    }
    // Destructive op: confirmation dialog (backend also gates confirm=FORMAT-LUN<n>).
    setConfirmState({
      title: t("edlFlash.dialog.lunTitle", { lun }),
      description: t("edlFlash.dialog.lunDesc", { lun }),
      confirmText: `FORMAT-LUN${lun}`,
      action: () =>
        (async () => {
          pushLog("warn", t("edlFlash.log.lunWarn", { lun }));
          await runEdlTask(
            "edlFlash.log.lunStart",
            "edlFlash.log.lunDone",
            "edlFlash.log.lunFailed",
            () =>
              api.edlFormatLun({ port: p, lun, storage, confirm: `FORMAT-LUN${lun}` }),
            { lun }
          );
        })(),
    });
  };

  // Write GPT (filter only PrimaryGPT/BackupGPT entries from the rawprogram XML).
  const writeGpt = async () => {
    const p = requirePort();
    if (!p) return;
    if (rawXmls.length === 0) {
      pushLog("warn", t("edlFlash.warn.pickXml"));
      return;
    }
    if (!romFolder) {
      pushLog("warn", t("edlFlash.warn.pickRomDir"));
      return;
    }
    setConfirmState({
      title: t("edlFlash.dialog.writeGptTitle"),
      description: t("edlFlash.dialog.writeGptDesc"),
      confirmText: "WRITE-GPT",
      confirmLabel: t("edlFlash.dialog.writeGptConfirm"),
      action: () =>
        runEdlTask(
          "edlFlash.log.writeGptStart",
          "edlFlash.log.writeGptDone",
          "edlFlash.log.writeGptFailed",
          () =>
            api.edlWriteGpt({
              port: p,
              xmls: rawXmls.map((path) => ({ name: fileName(path), path })),
              imagesPath: romFolder,
              confirm: "WRITE-GPT",
              storage,
            })
        ),
    });
  };

  // Slot management: read / switch A/B slots.
  const readSlot = async () => {
    const p = requirePort();
    if (!p) return;
    await runEdlTask(
      "edlFlash.log.slotReadStart",
      "edlFlash.log.slotReadDone",
      "edlFlash.log.slotReadFailed",
      () => api.edlSlotRead({ port: p, storage })
    );
  };

  const switchSlot = async () => {
    const p = requirePort();
    if (!p) return;
    setSlotOpen(false);
    const slot = slotTarget.toUpperCase();
    setConfirmState({
      title: t("edlFlash.dialog.switchSlotTitle", { slot }),
      description: t("edlFlash.dialog.switchSlotDesc", { slot }),
      confirmText: "SWITCH-SLOT",
      confirmLabel: t("edlFlash.dialog.switchSlotConfirm", { slot }),
      action: () =>
        runEdlTask(
          "edlFlash.log.slotSwitchStart",
          "edlFlash.log.slotSwitchDone",
          "edlFlash.log.slotSwitchFailed",
          () =>
            api.edlSlotSwitch({
              port: p,
              target: slotTarget,
              confirm: "SWITCH-SLOT",
              storage,
            }),
          { slot }
        ),
    });
  };

  // Read device version info (build.prop).
  const readVersionInfo = async () => {
    const p = requirePort();
    if (!p) return;
    setVersionRows([]);
    setVersionTitle(null);
    await runEdlTask(
      "edlFlash.log.versionReadStart",
      "edlFlash.log.versionDone",
      "edlFlash.log.versionReadFailed",
      () => api.edlReadVersionInfo({ port: p, storage })
    );
  };

  const openBugReport = async () => {
    try {
      await api.invoke("shell.openExternal", {
        url: "https://github.com/Smart-Paocai/VioletToolBox/issues",
      });
      pushLog("info", t("edlFlash.log.bugReportOpened"));
    } catch (e) {
      pushLog("error", t("edlFlash.error.bugReportOpenFailed", { error: userMessage((e as Error).message) }));
    }
  };

  return (
    <div className="mx-auto flex min-h-full max-w-[1400px] flex-col px-6 py-6">
      {/* Header */}
      <div className="mb-4 flex flex-wrap items-start justify-between gap-3">
        <div>
          <h1 className="page-title">{title ?? t("edlFlash.title")}</h1>
          <p className="page-subtitle">
            {subtitle ?? t("edlFlash.subtitle")}
          </p>
        </div>
        <div className="flex flex-wrap items-center justify-end gap-2">
          <Chip color={port ? "success" : "default"} variant="soft" size="md">
            {port ? t("edlFlash.chip.port", { port }) : t("edlFlash.chip.portNone")}
          </Chip>
          {profile.showsSlotChip && currentSlot && (
            <Chip color="accent" variant="soft" size="md">
              {t("edlFlash.chip.currentSlot", { slot: currentSlot })}
            </Chip>
          )}
          <Button variant="outline" size="md" onPress={detectPort} isDisabled={portBusy}>
            <Search size={15} className={portBusy ? "animate-spin" : ""} />
            {t("edlFlash.button.detectPort")}
          </Button>
        </div>
      </div>

      <div className="grid grid-cols-1 gap-3 min-[1120px]:grid-cols-[320px_minmax(0,1fr)]">
        {/* Left side column: Firehose config (≤320px) */}
        <Card className="order-1">
          <Card.Header>
            <h2 className="card__title flex items-center gap-2 text-[15px]">
              <Cpu size={16} className="text-accent" /> {t("edlFlash.card.firehose")}
            </h2>
          </Card.Header>
          <Card.Content className="flex flex-col gap-4">
            <div>
              <Label>{t("edlFlash.cloud.title")}</Label>
              <div className="mt-1.5 flex gap-2">
                <Select
                  className="min-w-0 flex-1"
                  value={cloudSelected}
                  onChange={(k) => setCloudSelected(String(k ?? ""))}
                  placeholder={t("edlFlash.cloud.placeholder")}
                  fullWidth
                >
                  <Select.Trigger>
                    <Select.Value />
                  </Select.Trigger>
                  <Select.Popover>
                    <ListBox>
                      {cloudLoaders.map((l) => (
                        <ListBox.Item key={cloudLoaderKey(l)} id={cloudLoaderKey(l)}>
                          {l.displayName}
                        </ListBox.Item>
                      ))}
                    </ListBox>
                  </Select.Popover>
                </Select>
                <Button
                  variant="secondary"
                  size="sm"
                  className="shrink-0"
                  onPress={() => void loadCloudLoaders()}
                  isDisabled={cloudCatalogBusy || cloudDownloading}
                >
                  <RefreshCw size={13} className={cloudCatalogBusy ? "animate-spin" : ""} />
                  {t("edlFlash.cloud.refresh")}
                </Button>
              </div>
              <div className="mt-2 flex gap-2">
                <Button
                  variant="secondary"
                  size="sm"
                  fullWidth
                  onPress={() => void applyCloudLoader()}
                  isDisabled={!cloudSelected || cloudCatalogBusy || cloudDownloading}
                  isPending={cloudDownloading}
                >
                  <CloudDownload size={13} />
                  {t("edlFlash.cloud.buttonLoad")}
                </Button>
              </div>
              {cloudCatalogBusy && (
                <p className="mt-1 text-[11px] text-foreground/50">{t("edlFlash.cloud.loading")}</p>
              )}
              {!cloudCatalogBusy && cloudLoaders.length === 0 && (
                <p className="mt-1 text-[11px] text-foreground/50">{t("edlFlash.cloud.empty")}</p>
              )}
              {cloudDownloading && (
                <ProgressBar
                  value={cloudProgress}
                  color="accent"
                  size="sm"
                  aria-label={t("edlFlash.cloud.buttonLoad")}
                  className="mt-2"
                />
              )}
              <p className="mt-1 text-[11px] text-foreground/50">{t("edlFlash.cloud.hint")}</p>
            </div>
            <div>
              <Label>{t("edlFlash.label.devprg")}</Label>
              <div className="mt-1.5 flex gap-2">
                <TextField value={devprg} onChange={setDevprg} isReadOnly className="min-w-0 flex-1">
                  <Input placeholder={t("edlFlash.placeholder.devprg")} />
                </TextField>
                <Button
                  variant="secondary"
                  size="sm"
                  className="shrink-0"
                  onPress={() =>
                    pickFile(
                      setDevprg,
                      t("edlFlash.pick.devprg"),
                      t("edlFlash.filter.devprg")
                    )
                  }
                >
                  <FileText size={13} />
                  {t("edlFlash.button.browse")}
                </Button>
              </div>
              <p className="mt-1 text-[11px] text-foreground/50">
                {t("edlFlash.hint.devprg")}
              </p>
            </div>
            <div>
              <Label>
                {profile.digestOptional
                  ? t("edlFlash.label.digestOptional")
                  : t("edlFlash.label.digestRequired")}
              </Label>
              <div className="mt-1.5 flex gap-2">
                <TextField value={digest} onChange={setDigest} isReadOnly className="flex-1">
                  <Input
                    placeholder={
                      profile.digestOptional
                        ? t("edlFlash.placeholder.digestOptional")
                        : t("edlFlash.placeholder.digestRequired")
                    }
                  />
                </TextField>
                <Button
                  variant="secondary"
                  size="sm"
                  className="shrink-0"
                  onPress={() =>
                    pickFile(
                      setDigest,
                      t("edlFlash.pick.digest"),
                      t("edlFlash.filter.digest")
                    )
                  }
                >
                  <KeyRound size={13} />
                  {t("edlFlash.button.browse")}
                </Button>
              </div>
            </div>
            {profile.requiresSignature && (
              <div>
                <Label>{t("edlFlash.label.sig")}</Label>
                <div className="mt-1.5 flex gap-2">
                  <TextField value={sig} onChange={setSig} isReadOnly className="flex-1">
                    <Input placeholder={t("edlFlash.placeholder.sig")} />
                  </TextField>
                  <Button
                    variant="secondary"
                    size="sm"
                    className="shrink-0"
                    onPress={() =>
                      pickFile(setSig, t("edlFlash.pick.sig"), t("edlFlash.filter.sig"))
                    }
                  >
                    <ShieldCheck size={13} />
                    {t("edlFlash.button.browse")}
                  </Button>
                </div>
                <p className="mt-1 text-[11px] text-foreground/50">
                  {t("edlFlash.hint.sig")}
                </p>
              </div>
            )}

            {profile.showsStorage && (
              <div>
                <Label>{t("edlFlash.label.storage")}</Label>
                <Select
                  className="mt-1.5"
                  value={storage}
                  onChange={(key) => setStorage(String(key) === "emmc" ? "emmc" : "ufs")}
                  fullWidth
                >
                  <Select.Trigger>
                    <Select.Value />
                  </Select.Trigger>
                  <Select.Popover>
                    <ListBox>
                      <ListBox.Item id="ufs">UFS</ListBox.Item>
                      <ListBox.Item id="emmc">eMMC</ListBox.Item>
                    </ListBox>
                  </Select.Popover>
                </Select>
              </div>
            )}

            <Button
              variant="primary"
              fullWidth
              onPress={enterFirehose}
              isDisabled={
                flashing ||
                !devprg ||
                !port ||
                (profile.requiresSignature && (!digest || !sig))
              }
            >
              <Upload size={15} />
              {t("edlFlash.button.enterFirehose")}
            </Button>

            <Button
              variant="secondary"
              fullWidth
              onPress={runRebootToEdl}
              isDisabled={opBusy || !port}
            >
              <RotateCcw size={14} />
              {t("edlFlash.button.rebootEdl")}
            </Button>

            <div className="my-1 h-px bg-foreground/10" />

            <div className="text-[13px] font-semibold">{t("edlFlash.section.rom")}</div>
            <div>
              <Label>{t("edlFlash.label.romFolder")}</Label>
              <div className="mt-1.5 flex flex-col gap-2">
                <div className="flex gap-2">
                  <TextField value={romFolder} onChange={setRomFolder} isReadOnly className="min-w-0 flex-1">
                    <Input placeholder={t("edlFlash.placeholder.romFolder")} />
                  </TextField>
                  <Button
                    variant="secondary"
                    size="sm"
                    className="shrink-0"
                    onPress={async () => {
                      const r = await api.folderPick(t("edlFlash.pick.romFolder"));
                      if (r?.path) {
                        // A different folder invalidates both the parsed XML list and its table.
                        setPartitions([]);
                        setRawXmls([]);
                        setExpectedProduct("");
                        setRomFolder(r.path);
                        pushLog("success", t("edlFlash.log.romDir"));
                      }
                    }}
                  >
                    <FolderOpen size={13} />
                    {t("edlFlash.button.browse")}
                  </Button>
                </div>
                <Button variant="secondary" size="sm" onPress={loadEncryptedRom} isDisabled={opBusy} fullWidth>
                  <FileBox size={13} />
                  {t("edlFlash.button.loadOfpOps")}
                </Button>
              </div>
            </div>
            <div>
              <Label>{t("edlFlash.label.flashFiles")}</Label>
              <div className="mt-1.5 flex gap-2">
                <TextField
                  value={
                    rawXmls.length === 0
                      ? ""
                      : rawXmls.length === 1
                        ? rawXmls[0]
                        : t("edlFlash.field.xmlMany", { dir: parentDir(rawXmls[0]), count: rawXmls.length })
                  }
                  onChange={() => undefined}
                  isReadOnly
                  className="min-w-0 flex-1"
                >
                  <Input placeholder={t("edlFlash.placeholder.flashFiles")} />
                </TextField>
                <Button variant="secondary" size="sm" className="shrink-0" onPress={loadXml}>
                  <Database size={13} />
                  {t("edlFlash.button.choose")}
                </Button>
              </div>
              {rawXmls.length > 1 && (
                <div className="mt-1 text-[11px] text-foreground/55">
                  {t("edlFlash.field.selectedFiles", {
                    count: rawXmls.length,
                    list: rawXmls.map(fileName).join(t("common.listSeparator")), 
                  })}
                </div>
              )}
            </div>
            <div>
              <Label>{t("edlFlash.label.expectedProduct")}</Label>
              <TextField value={expectedProduct} onChange={setExpectedProduct} className="mt-1.5 w-full">
                <Input placeholder={t("edlFlash.placeholder.expectedProduct")} />
              </TextField>
              <p className="mt-1 text-[12px] text-foreground/50">
                {t("edlFlash.hint.expectedProduct")}
              </p>
            </div>
          </Card.Content>
        </Card>

        {/* OCDT local tools: offline analyze / generate, no device access */}
        <Card className="order-3 col-span-1 flex flex-col min-[1120px]:col-span-2">
          <Card.Header className="flex items-center justify-between gap-2">
            <h2 className="card__title flex items-center gap-2 text-[15px]">
              <Cpu size={16} className="text-accent" /> {t("edlFlash.card.ocdt")}
            </h2>
            <Button
              variant="ghost"
              size="sm"
              onPress={() => setOcdtOpen((open) => !open)}
              aria-expanded={ocdtOpen}
            >
              <ChevronDown size={15} className={`transition-transform ${ocdtOpen ? "rotate-180" : ""}`} />
              {ocdtOpen ? t("edlFlash.button.collapse") : t("edlFlash.button.expand")}
            </Button>
          </Card.Header>
          {ocdtOpen && (
          <Card.Content className="flex flex-1 flex-col gap-3">
            <div>
              <Label>{t("edlFlash.label.ocdtAnalyze")}</Label>
              <div className="mt-1.5 flex gap-2">
                <TextField value={ocdtInput} onChange={setOcdtInput} isReadOnly className="min-w-0 flex-1">
                  <Input placeholder={t("edlFlash.placeholder.ocdt")} />
                </TextField>
                <Button variant="secondary" size="sm" className="shrink-0" onPress={() => pickFile(setOcdtInput, t("edlFlash.pick.ocdt"), t("edlFlash.filter.ocdt"))}>
                  <FileText size={13} />
                  {t("edlFlash.button.browse")}
                </Button>
                <Button variant="primary" size="md" onPress={runOcdtAnalyze} isDisabled={!ocdtInput}>
                  <Search size={13} />
                  {t("edlFlash.button.analyze")}
                </Button>
              </div>
              {ocdtResult ? (
                <div className="mt-2 grid grid-cols-2 gap-x-4 gap-y-0.5 rounded-xl border border-foreground/10 bg-foreground/[0.03] p-3 text-[12px] text-foreground/70">
                  <div>{t("edlFlash.ocdt.fileType", { value: ocdtResult.fileType })}</div>
                  <div>{t("edlFlash.ocdt.variant", { value: ocdtResult.variant })}</div>
                  <div>{t("edlFlash.ocdt.projId", { list: ocdtResult.projectIds.join(", ") })}</div>
                  <div>
                    {t("edlFlash.ocdt.projectMatch", {
                      result: ocdtResult.projectIdsMatch ? t("edlFlash.ocdt.yes") : t("edlFlash.ocdt.no"),
                    })}
                  </div>
                  {ocdtResult.matchedDevice && (
                    <div>{t("edlFlash.ocdt.matchedDevice", { value: ocdtResult.matchedDevice })}</div>
                  )}
                  <div>
                    {t("edlFlash.ocdt.osig", {
                      value: ocdtResult.hasOsig
                        ? t("edlFlash.ocdt.osigPresent", { version: ocdtResult.osigVersion ?? "?" })
                        : t("edlFlash.ocdt.osigAbsent"),
                    })}
                  </div>
                  {ocdtResult.mtkNeedsOsig && (
                    <div className="col-span-2 text-amber-500">{t("edlFlash.ocdt.mtkNeedsOsig")}</div>
                  )}
                </div>
              ) : (
                <div className="mt-2 flex min-h-[320px] flex-col items-center justify-center gap-1.5 rounded-xl border border-dashed border-foreground/15 bg-foreground/[0.015] px-4 text-center">
                  <Info size={20} className="text-foreground/25" />
                  <p className="text-[12px] font-medium text-foreground/55">{t("edlFlash.ocdt.emptyTitle")}</p>
                  <p className="text-[11.5px] leading-relaxed text-foreground/40">
                    {t("edlFlash.ocdt.emptyHint")}
                  </p>
                </div>
              )}
            </div>

            <div className="my-1 h-px bg-foreground/10" />

            <div>
              <Label>{t("edlFlash.label.ocdtGen")}</Label>
              <div className="mt-1.5 grid grid-cols-2 gap-2">
                <TextField value={genProjId} onChange={setGenProjId}>
                  <Input placeholder={t("edlFlash.placeholder.projIdNum")} inputMode="numeric" />
                </TextField>
                <Select value={genSize} onChange={(k) => setGenSize(String(k) === "8mb" ? "8mb" : "128kb")} fullWidth>
                  <Select.Trigger>
                    <Select.Value />
                  </Select.Trigger>
                  <Select.Popover>
                    <ListBox>
                      <ListBox.Item id="128kb">{t("edlFlash.genSize.128kb")}</ListBox.Item>
                      <ListBox.Item id="8mb">{t("edlFlash.genSize.8mb")}</ListBox.Item>
                    </ListBox>
                  </Select.Popover>
                </Select>
                <Select value={genVariant} onChange={(k) => setGenVariant(String(k))} fullWidth>
                  <Select.Trigger>
                    <Select.Value />
                  </Select.Trigger>
                  <Select.Popover>
                    <ListBox>
                      <ListBox.Item id="standard">{t("edlFlash.variant.standard")}</ListBox.Item>
                      <ListBox.Item id="fill02">{t("edlFlash.variant.fill02")}</ListBox.Item>
                      <ListBox.Item id="geyixue_fill">{t("edlFlash.variant.geyixueFill")}</ListBox.Item>
                      <ListBox.Item id="mixed_projid">{t("edlFlash.variant.mixedProjectId")}</ListBox.Item>
                    </ListBox>
                  </Select.Popover>
                </Select>
                <TextField value={genStrId} onChange={setGenStrId}>
                  <Input placeholder={t("edlFlash.placeholder.strId")} />
                </TextField>
                <TextField value={genOsigFile} onChange={setGenOsigFile} isReadOnly>
                  <Input placeholder={t("edlFlash.placeholder.osigBackup")} />
                </TextField>
                <Button variant="secondary" size="sm" className="shrink-0" onPress={() => pickFile(setGenOsigFile, t("edlFlash.pick.osig"), t("edlFlash.filter.osig"))}>
                  <FileBox size={13} />
                  {t("edlFlash.button.pickOsig")}
                </Button>
              </div>
              <div className="mt-2 flex gap-2">
                <TextField value={genDir} onChange={setGenDir} isReadOnly className="min-w-0 flex-1">
                  <Input placeholder={t("edlFlash.placeholder.outputDir")} />
                </TextField>
                <Button variant="secondary" size="sm" className="shrink-0" onPress={async () => {
                  const d = await api.folderPick(t("edlFlash.pick.ocdtOut"));
                  if (d?.path) setGenDir(d.path);
                }}>
                  <FolderOpen size={13} />
                  {t("edlFlash.button.browse")}
                </Button>
                <Button variant="primary" size="md" onPress={runOcdtGenerate} isDisabled={!genProjId || !genDir}>
                  <Save size={13} />
                  {t("edlFlash.button.generate")}
                </Button>
              </div>
              <div className="rounded-xl border border-foreground/10 bg-foreground/[0.02] p-3 text-[11.5px] leading-relaxed text-foreground/50">
                <span className="font-medium text-foreground/65">{t("edlFlash.ocdt.genHintLabel")}</span>
                {t("edlFlash.ocdt.genHint")}
              </div>
            </div>

            <div className="mt-auto rounded-xl border border-foreground/10 bg-foreground/[0.02] px-3 py-2.5 text-[11.5px] leading-relaxed text-foreground/50">
              <p className="mb-0.5 flex items-center gap-1.5 font-medium text-foreground/65">
                <Info size={13} className="text-accent" /> {t("edlFlash.ocdt.offlineTitle")}
              </p>
              {t("edlFlash.ocdt.offlineHint")}
            </div>
          </Card.Content>
          )}
        </Card>

        {/* Main column: partition table and extras */}
        <div className="order-2 flex min-w-0 flex-col gap-3">
        <Card className="flex min-h-0 flex-1 flex-col">
          <Card.Header className="flex items-center justify-between gap-2">
            <h2 className="card__title flex items-center gap-2 text-[15px]">
              <Database size={16} className="text-accent" /> {t("edlFlash.card.partitions")}
            </h2>
            <div className="w-52"><SearchField value={search} onChange={setSearch} className="w-full"><SearchField.Group><SearchField.Input placeholder={t("edlFlash.searchPlaceholder")} /><SearchField.ClearButton /></SearchField.Group></SearchField></div>
          </Card.Header>
          <Card.Content className="min-h-0 flex-1 overflow-auto">
            {filtered.length === 0 ? (
              <PageEmpty
                icon={<Database size={22} />}
                title={partitions.length === 0 ? t("edlFlash.empty.noPartitions") : t("edlFlash.empty.noMatch")}
                hint={partitions.length === 0 ? t("edlFlash.empty.noPartitionsHint") : t("edlFlash.empty.noMatchHint")}
              />
            ) : (
              <Table aria-label={t("edlFlash.table.aria")}>
                <Table.ScrollContainer>
                  <Table.Content
                    aria-label={t("edlFlash.table.ariaEdl")}
                    selectionMode="multiple"
                    selectedKeys={selectedKeys}
                    onSelectionChange={handleSelectionChange}
                    className="text-[12.5px]"
                  >
                    <Table.Header>
                      <Table.Column className="w-8 pe-0">
                        <SelectionCheckbox label={t("edlFlash.table.selectAll")} />
                      </Table.Column>
                      <Table.Column isRowHeader>{t("edlFlash.table.name")}</Table.Column>
                      <Table.Column>LUN</Table.Column>
                      <Table.Column>{t("edlFlash.table.start")}</Table.Column>
                      <Table.Column>{t("edlFlash.table.size")}</Table.Column>
                      <Table.Column>{t("edlFlash.table.file")}</Table.Column>
                    </Table.Header>
                    <Table.Body>
                      {filtered.map((p) => (
                        <Table.Row key={p.name} id={p.name} className="text-[12.5px]">
                          <Table.Cell className="pe-0">
                            <SelectionCheckbox label={t("edlFlash.row.select", { name: p.name })} variant="secondary" />
                          </Table.Cell>
                          <Table.Cell className="font-medium">{p.name}</Table.Cell>
                          <Table.Cell className="text-foreground/60">{p.lun}</Table.Cell>
                          <Table.Cell className="text-foreground/60">{p.start}</Table.Cell>
                          <Table.Cell className="text-foreground/60">{p.size}</Table.Cell>
                          <Table.Cell>
                            <div className="flex max-w-48 items-center gap-1">
                              <span className="min-w-0 flex-1 truncate text-foreground/60" title={p.file}>
                                {p.file || t("edlFlash.file.unset")}
                              </span>
                              <Tooltip delay={0}>
                                <Button
                                  variant="ghost"
                                  size="sm"
                                  isIconOnly
                                  aria-label={t("edlFlash.row.pickImageAria", { name: p.name })}
                                  isDisabled={opBusy}
                                  onPress={async () => {
                                    const r = await api.filePick(
                                      t("edlFlash.pick.image", { name: p.name }),
                                      t("edlFlash.filter.image")
                                    );
                                    if (r?.path) {
                                      setPartitions((ps) =>
                                        ps.map((x) => (x.name === p.name ? { ...x, file: r.path } : x))
                                      );
                                    }
                                  }}
                                >
                                  <FolderOpen size={12} />
                                </Button>
                                <Tooltip.Content><p>{t("edlFlash.tooltip.pickImage")}</p></Tooltip.Content>
                              </Tooltip>
                            </div>
                          </Table.Cell>
                        </Table.Row>
                      ))}
                    </Table.Body>
                  </Table.Content>
                </Table.ScrollContainer>
              </Table>
            )}
          </Card.Content>
          <Card.Footer className="flex flex-col gap-3 border-t border-foreground/10">
            <div className="flex flex-wrap items-center gap-2.5">
              <span className="text-[12px] text-foreground/50">{t("edlFlash.footer.selected", { count: selectedCount })}</span>
              <Button variant="secondary" size="sm" onPress={readTable} isDisabled={opBusy}>
                <Database size={13} />
                {t("edlFlash.button.readTable")}
              </Button>
              <Button variant="secondary" size="sm" onPress={backupSelected} isDisabled={opBusy}>
                <Save size={13} />
                {t("edlFlash.button.backupSelected")}
              </Button>
              <Button variant="primary" size="sm" onPress={flashSelected} isDisabled={opBusy}>
                <PenLine size={13} />
                {t("edlFlash.button.flashSelected")}
              </Button>
              <div className="h-5 w-px shrink-0 bg-foreground/15" />
              <Button variant="danger" size="sm" onPress={eraseSelected} isDisabled={opBusy}>
                <Eraser size={13} />
                {t("edlFlash.button.eraseSelected")}
              </Button>
              <Button variant="ghost" size="sm" onPress={stopEdl}>
                <Square size={13} />
                {t("edlFlash.button.stop")}
              </Button>
              <CheckboxOption
                isSelected={exportXml}
                onChange={setExportXml}
                className="text-[12px] text-foreground/65"
              >
                {t("edlFlash.checkbox.exportXml")}
              </CheckboxOption>
              <CheckboxOption
                isSelected={protectLun5}
                onChange={setProtectLun5}
                className="text-[12px] text-foreground/65"
              >
                {t("edlFlash.checkbox.protectLun5")}
              </CheckboxOption>
              <CheckboxOption
                isSelected={formatDataAfter}
                onChange={setFormatDataAfter}
                className="text-[12px] text-foreground/65"
              >
                {t("edlFlash.checkbox.formatAfter")}
              </CheckboxOption>
              {profile.showsSkipPatch && (
                <>
                  <CheckboxOption
                    isSelected={skipPatch}
                    onChange={setSkipPatch}
                    className="text-[12px] text-foreground/65"
                  >
                    {t("edlFlash.checkbox.skipPatch")}
                  </CheckboxOption>
                  <CheckboxOption
                    isSelected={autoReboot}
                    onChange={setAutoReboot}
                    className="text-[12px] text-foreground/65"
                  >
                    {t("edlFlash.checkbox.autoReboot")}
                  </CheckboxOption>
                </>
              )}
            </div>
          </Card.Footer>
        </Card>

        {/* Extras (EDL tools, 3-column grid) */}
        <Card>
          <Card.Header>
            <h2 className="card__title flex items-center gap-2 text-[15px]">
              <Wrench size={16} className="text-accent" /> {t("edlFlash.card.extras")}
            </h2>
          </Card.Header>
          <Card.Content className="grid grid-cols-2 gap-2.5 min-[1120px]:grid-cols-3">
            <Button variant="danger" size="sm" className="h-auto min-w-0 justify-center whitespace-normal py-1.5 leading-snug" onPress={factoryReset} isDisabled={opBusy}>
              <RotateCcw size={13} />
              {t("edlFlash.button.factoryReset")}
            </Button>
            {profile.showsGptTools && (
              <Button
                variant="secondary"
                size="sm"
                className="h-auto min-w-0 justify-center whitespace-normal py-1.5 leading-snug"
                onPress={writeGpt}
                isDisabled={opBusy || rawXmls.length === 0 || !romFolder}
              >
                <ShieldCheck size={13} />
                {t("edlFlash.button.writeGpt")}
              </Button>
            )}
            <Button variant="secondary" size="sm" className="h-auto min-w-0 justify-center whitespace-normal py-1.5 leading-snug" onPress={backupGpt} isDisabled={opBusy}>
              <Save size={13} />
              {t("edlFlash.button.backupGpt")}
            </Button>
            <Button variant="secondary" size="sm" className="h-auto min-w-0 justify-center whitespace-normal py-1.5 leading-snug" onPress={backupModem} isDisabled={opBusy}>
              <Save size={13} />
              {t("edlFlash.button.backupModem")}
            </Button>
            <Button variant="outline" size="sm" className="h-auto min-w-0 justify-center whitespace-normal py-1.5 leading-snug" onPress={forceOem} isDisabled={opBusy}>
              <LockOpen size={13} />
              {t("edlFlash.button.forceOem")}
            </Button>
            {profile.showsSlotTools && (
              <Button
                variant="outline"
                size="sm"
                className="h-auto min-w-0 justify-center whitespace-normal py-1.5 leading-snug"
                onPress={() => setSlotOpen(true)}
                isDisabled={opBusy}
              >
                <GitBranch size={13} />
                {t("edlFlash.button.slotManage")}
              </Button>
            )}
            {profile.showsVersionInfo && (
              <Button
                variant="outline"
                size="sm"
                className="h-auto min-w-0 justify-center whitespace-normal py-1.5 leading-snug"
                onPress={readVersionInfo}
                isDisabled={opBusy}
              >
                <Info size={13} />
                {t("edlFlash.button.readVersion")}
              </Button>
            )}
            {profile.showsBugReport && (
              <Button variant="ghost" size="sm" className="h-auto min-w-0 justify-center whitespace-normal py-1.5 leading-snug" onPress={openBugReport}>
                <Bug size={13} />
                {t("edlFlash.button.bugReport")}
              </Button>
            )}
            <Button variant="outline" size="sm" className="h-auto min-w-0 justify-center whitespace-normal py-1.5 leading-snug" onPress={runExportLogs}>
              <FileText size={13} />
              {t("edlFlash.button.exportLogs")}
            </Button>
            {profile.showsInlineLunFormat && (
              <div className="col-span-2 flex min-w-0 flex-wrap items-center gap-2.5 min-[1120px]:col-span-1">
                <TextField className="w-16" value={lunInput} onChange={(v) => setLunInput(v)}>
                  <Input placeholder="LUN" aria-label={t("edlFlash.aria.lun")} />
                </TextField>
                <Button variant="danger" size="sm" onPress={formatLun} isDisabled={opBusy}>
                  <RotateCcw size={13} />
                  {t("edlFlash.button.formatLun")}
                </Button>
              </div>
            )}
            {profile.showsVersionInfo && versionTitle && (
              <div className="col-span-2 rounded-xl border border-foreground/10 bg-foreground/[0.03] p-3 min-[1120px]:col-span-3">
                <div className="mb-1 flex items-center gap-2 text-[12.5px] font-medium">
                  <Info size={13} className="text-accent" />
                  {versionTitle}
                </div>
                <div className="grid grid-cols-2 gap-x-4 gap-y-0.5 text-[11.5px] text-foreground/65">
                  {versionRows.map((row) => (
                    <div key={row.name} className="min-w-0 truncate" title={t("edlFlash.versionRow.titleAttr", { name: row.name, value: row.value })}>
                      <span className="text-foreground/45">{t("edlFlash.versionRow.nameColon", { name: row.name })}</span>
                      {row.value}
                    </div>
                  ))}
                </div>
              </div>
            )}
          </Card.Content>
          {profile.showsGenericLunFooter && (
            <Card.Footer className="flex flex-wrap items-center justify-start gap-2 border-t border-foreground/10">
              <span className="text-[12px] text-foreground/50">{t("edlFlash.footer.formatLun")}</span>
              <TextField className="w-20" value={lunInput} onChange={(v) => setLunInput(v)}>
                <Input placeholder="LUN" aria-label={t("edlFlash.aria.lun")} />
              </TextField>
              <Button variant="danger" size="sm" onPress={formatLun} isDisabled={opBusy}>
                <RotateCcw size={13} />
                {t("edlFlash.button.format")}
              </Button>
            </Card.Footer>
          )}
        </Card>

        <Button
          variant="primary"
          size="md"
          fullWidth
          onPress={flashRom}
          isDisabled={
            opBusy ||
            !port ||
            !devprg ||
            (profile.requiresSignature && (!digest || !sig)) ||
            selectedCount === 0
          }
        >
          <Play size={16} />
          {t("edlFlash.button.startFlash")}
        </Button>
        </div>
      </div>

      {/* Bottom full-width log bar (compact when idle, scrolls after the cap) */}
      <div className="mt-3 flex shrink-0 flex-col rounded-2xl border border-foreground/10 bg-foreground/[0.03]">
        <div className="flex items-center gap-3 border-b border-foreground/10 px-4 py-2">
          <FileText size={15} className="text-accent" />
          <span className="text-[13px] font-medium">{t("edlFlash.log.title")}</span>
          <div className="flex-1 px-2">
            <ProgressBar value={progress} color={progress >= 100 ? "success" : "accent"} size="md" />
          </div>
          <span className="text-[12px] font-medium text-foreground/55">
            {progress >= 100
              ? t("edlFlash.progress.done")
              : progress > 0
                ? t("edlFlash.progress.busy", { percent: progress.toFixed(0) })
                : t("edlFlash.progress.idle")}
          </span>
          <Tooltip delay={0}><Button variant="ghost" size="sm" isIconOnly onPress={() => clearLogs()} aria-label={t("edlFlash.log.clearAria")}>
            <Trash2 size={14} />
          </Button><Tooltip.Content><p>{t("edlFlash.log.clearTooltip")}</p></Tooltip.Content></Tooltip>
        </div>
        <div
          ref={logRef}
          className="mono-log min-h-24 max-h-48 overflow-y-auto p-3 text-[11.5px] leading-relaxed"
        >
          {logs.length === 0 ? (
            <PageEmpty title={t("edlFlash.log.emptyTitle")} hint={t("edlFlash.log.emptyHint")} />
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
      <AlertDialog.Root isOpen={slotOpen} onOpenChange={(open) => setSlotOpen(open)}>
        <AlertDialog.Trigger />
        <AlertDialog.Backdrop>
          <AlertDialog.Container className="fixed inset-0 z-50">
            <AlertDialog.Dialog>
              <AlertDialog.Header>
                <AlertDialog.Heading>{t("edlFlash.slot.dialogTitle")}</AlertDialog.Heading>
              </AlertDialog.Header>
              <AlertDialog.Body>
                <p className="text-[13px] leading-relaxed text-foreground/70">
                  {t("edlFlash.slot.body")}
                </p>
                <div className="mt-3 text-[12.5px] text-foreground/60">
                  {t("edlFlash.slot.current", { slot: currentSlot ?? t("edlFlash.slot.unread") })}
                </div>
                <div className="mt-3">
                  <Label>{t("edlFlash.slot.targetLabel")}</Label>
                  <Select
                    className="mt-1.5"
                    value={slotTarget}
                    onChange={(key) => setSlotTarget(String(key) === "b" ? "b" : "a")}
                    fullWidth
                  >
                    <Select.Trigger>
                      <Select.Value />
                    </Select.Trigger>
                    <Select.Popover>
                      <ListBox>
                        <ListBox.Item id="a">{t("edlFlash.slot.a")}</ListBox.Item>
                        <ListBox.Item id="b">{t("edlFlash.slot.b")}</ListBox.Item>
                      </ListBox>
                    </Select.Popover>
                  </Select>
                </div>
              </AlertDialog.Body>
              <AlertDialog.Footer>
                <Button variant="ghost" onPress={() => setSlotOpen(false)}>
                  {t("common.cancel")}
                </Button>
                <Button variant="secondary" onPress={readSlot} isDisabled={opBusy || !port}>
                  {t("edlFlash.slot.read")}
                </Button>
                <Button variant="primary" onPress={switchSlot} isDisabled={opBusy || !port}>
                  {t("edlFlash.slot.switchTo", { slot: slotTarget.toUpperCase() })}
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

