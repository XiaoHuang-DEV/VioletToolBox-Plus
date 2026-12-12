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
} from "lucide-react";
import { PageEmpty } from "../components/PageEmpty";
import { CheckboxOption } from "../components/Choice";
import { SelectionCheckbox } from "../components/SelectionCheckbox";
import { api, onHostEvent } from "../lib/api";
import { clampPercent } from "../lib/percent";
import {
  startDoneWatchdog,
  startDoneWatchdogBudget,
  DoneBuffer,
  DONE_TIMEOUT_MESSAGE,
  type DoneWatchdog,
} from "../lib/awaitDone";
import { ougaRequiresProductBinding } from "../lib/ougaProductBinding";
import ConfirmDialog, { ConfirmSpec } from "../components/ConfirmDialog";

interface LogLine {
  level: "info" | "success" | "warn" | "error";
  text: string;
  ts: number;
}

interface EdlDoneEvent {
  ok: boolean;
  error?: string;
  operationId?: number;
  epoch?: string;
}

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
  title = "EDL刷写",
  subtitle = "9008 Firehose 分区读写与刷写",
  variant = "oplus",
}: {
  title?: string;
  subtitle?: string;
  variant?: EdlVariant;
}) {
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
  const [logs, setLogs] = useState<LogLine[]>([]);
  const logRef = useRef<HTMLDivElement>(null);
  const edlDoneRef = useRef<{ id: number; epoch?: string; resolve: (ev: EdlDoneEvent) => void } | null>(null);
  const edlDoneBufferRef = useRef<DoneBuffer<EdlDoneEvent>>(new DoneBuffer());
  const watchdogRef = useRef<DoneWatchdog | null>(null);
  const activeOperationRef = useRef<number | null>(null);
  const rejectDoneRef = useRef<((err: Error) => void) | null>(null);

  const pushLog = useCallback((level: LogLine["level"], text: string) => {
    setLogs((l) => [...l.slice(-499), { level, text, ts: Date.now() }]);
  }, []);

  const onWatchdogTimeout = useCallback(() => {
    watchdogRef.current = null;
    pushLog("warn", DONE_TIMEOUT_MESSAGE);
    void api.edlStop().catch(() => undefined);
    rejectDoneRef.current?.(new Error(DONE_TIMEOUT_MESSAGE));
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
    async (startText: string, successText: string, submit: () => Promise<unknown>) => {
      setOpBusy(true);
      pushLog("info", startText);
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
          throw new Error("后端未返回任务标识，无法确认完成状态");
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
        if (!result.ok) throw new Error(result.error || "后台任务失败");
        pushLog("success", successText);
      } catch (e) {
        pushLog("error", `${successText.replace(/完成$/, "")}失败：${(e as Error).message}`);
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
    [pushLog, armWatchdog]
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
            pushLog("info", `${name}：${value}`);
            return;
          }
          if (message.startsWith("__EDL_VERSION_HEADER__|")) {
            setVersionTitle(message.split("|")[1] || "");
            return;
          }
          if (message.startsWith("__EDL_SLOT__|")) {
            setCurrentSlot(message.split("|")[1]?.toUpperCase() || null);
            pushLog("success", `当前槽位：${message.split("|")[1]?.toUpperCase() || ""}`);
            return;
          }
          if (message === "__EDL_VERSION_DONE__") {
            pushLog("success", "版本信息读取完成");
            return;
          }
          pushLog((e?.level as LogLine["level"]) || "info", message);
        }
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
  }, [pushLog, bumpWatchdog]);

  const pickFile = async (
    setter: (v: string) => void,
    title: string,
    filter: string
  ) => {
    const r = await api.filePick(title, filter);
    if (r?.path) setter(r.path);
  };

  const runRebootToEdl = async () => {
    if (!port) {
      pushLog("warn", "请先检测 9008 端口");
      return;
    }
    setOpBusy(true);
    try {
      const r = await api.edlRebootToEdl(port, storage);
      if (!r?.ok) pushLog("error", r?.error || "重启命令发送失败");
    } catch (e) {
      pushLog("error", `重启到 EDL 失败：${(e as Error).message}`);
    }
    setOpBusy(false);
  };

  const runOcdtAnalyze = async () => {
    if (!ocdtInput) {
      pushLog("warn", "请先选择 OCDT 文件");
      return;
    }
    try {
      const r = await api.edlOcdtAnalyze(ocdtInput);
      if (r?.ok && r.analysis) {
        setOcdtResult(r.analysis);
        pushLog(
          "success",
          `分析完成：${r.analysis.fileType}，projId=[${r.analysis.projectIds.join(", ")}]，变体 ${r.analysis.variant}`
        );
      } else {
        pushLog("error", r?.error || "分析失败");
      }
    } catch (e) {
      pushLog("error", `分析失败：${(e as Error).message}`);
    }
  };

  const runOcdtGenerate = async () => {
    const projId = Number.parseInt(genProjId, 10);
    if (!projId || projId < 1 || projId > 65535) {
      pushLog("warn", "请填写 1–65535 的数字项目号");
      return;
    }
    if (!genDir) {
      pushLog("warn", "请选择输出目录");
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
      if (r?.ok) pushLog("success", `已生成 OCDT：${r.outputPath}`);
      else pushLog("error", r?.error || "生成失败");
    } catch (e) {
      pushLog("error", `生成失败：${(e as Error).message}`);
    }
  };

  const runExportLogs = async () => {
    const dir = await api.folderPick("选择日志保存目录");
    if (!dir?.path) return;
    try {
      const r = await api.edlExportLogs(dir.path);
      if (r?.ok)
        pushLog("success", `会话日志已打包：${r.outputPath}（界面 ${r.uiLines} 行 / 通信 ${r.commLines} 行）`);
      else pushLog("error", r?.error || "导出失败");
    } catch (e) {
      pushLog("error", `导出失败：${(e as Error).message}`);
    }
  };

  const detectPort = async () => {
    setPortBusy(true);
    pushLog("info", "正在检测 9008 端口...");
    try {
      const r = await api.invoke<{ port: string | null; error?: string } | null>("edl.detect");
      if (r?.port) {
        setPort(r.port);
        pushLog("success", `检测到 9008 端口：${r.port}`);
      } else {
        setPort(null);
        pushLog("warn", r?.error || "未检测到 9008 端口");
      }
    } catch (e) {
      pushLog("error", `检测失败：${(e as Error).message}`);
    }
    setPortBusy(false);
  };

  const enterFirehose = async () => {
    if (!port) {
      pushLog("warn", "请先检测并进入 9008 端口");
      return;
    }
    if (!devprg) {
      pushLog("warn", "请选择设备编程器 devprg*.mbn 文件");
      return;
    }
    if (profile.requiresSignature && !digest) {
      pushLog("warn", "请先选择摘要文件 *.bin（必选）");
      return;
    }
    if (profile.requiresSignature && !sig) {
      pushLog("warn", "请先选择签名文件 Sig *.bin（必选）");
      return;
    }
    setFlashing(true);
    setProgress(0);
    let rejectTimeout: ((error: Error) => void) | undefined;
    const timedOut = new Promise<never>((_, reject) => {
      rejectTimeout = reject;
    });
    const watchdog = startDoneWatchdogBudget(300_000, () => {
      pushLog("warn", "进入 Firehose 超时，正在发送停止信号");
      void api.edlStop().catch(() => undefined);
      rejectTimeout?.(new Error("5 分钟内未建立 Firehose 会话，已发送停止信号"));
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
        pushLog("success", "Firehose 会话已建立");
      } else {
        pushLog("error", r.error || "进入 Firehose 失败");
      }
    } catch (e) {
      pushLog("error", `进入 Firehose 失败：${(e as Error).message}`);
    } finally {
      watchdog.clear();
      setFlashing(false);
    }
  };

  const loadEncryptedRom = async () => {
    const picked = await api.filePick(
      "选择 OFP 或 OPS 加密 ROM 文件",
      "ROM 文件 (*.ofp;*.ops)|*.ofp;*.ops|所有文件 (*.*)|*.*"
    );
    if (!picked?.path) return;
    setPartitions([]);
    setOpBusy(true);
    pushLog("info", `正在解密解压 ROM 包：${picked.path} ...`);
    try {
      const r = await api.vfLoadRomFile(picked.path);
      setRomFolder(r.imagesPath || r.romPath);
      setRawXmls((r.xmlFiles || []).map((x) => x.path));
      pushLog("success", `ROM 包已加载：${r.romPath}（${r.xmlFiles?.length ?? 0} 个 rawprogram XML）`);
    } catch (e) {
      pushLog("error", `ROM 解密解压失败：${(e as Error).message}`);
    } finally {
      setOpBusy(false);
    }
  };

  const loadXml = async () => {
    const r = await api.filePickMany(
      "选择刷写文件（rawprogram XML，可多选）",
      "RawProgram XML (rawprogram*.xml)|rawprogram*.xml|所有 XML (*.xml)|*.xml|所有文件 (*.*)|*.*"
    );
    if (!r?.paths?.length) return;

    const paths = Array.from(new Set(r.paths));
    const dirs = new Set(paths.map(parentDir));
    if (dirs.size > 1) {
      pushLog("warn", "刷写文件必须位于同一目录，请重新选择");
      return;
    }

    const dir = parentDir(paths[0]);
    // A package selection is atomic: never let the previous table survive
    // against the new XML set or its images directory.
    setPartitions([]);
    setRawXmls(paths);
    setRomFolder(dir);
    pushLog("success", `已选择 ${paths.length} 个刷写文件${paths.length > 1 ? "（多 XML）" : ""}`);
    if (paths.length > 1) {
      pushLog("info", paths.map(fileName).join("、"));
    }

    try {
      const parsed = await api.invoke<PartitionRow[]>("edl.parseXml", { paths });
      setPartitions(
        (parsed || []).map((p) => ({ ...p, selected: p.selected ?? false }))
      );
      pushLog("info", `解析到 ${parsed?.length ?? 0} 个分区`);
    } catch (e) {
      setPartitions([]);
      pushLog("error", `分区解析失败：${(e as Error).message}`);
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
      pushLog("warn", "请先检测并进入 9008 端口");
      return null;
    }
    return port;
  };

  // Read table (edl.readTable): reuse the existing partition Table render path and keep the selection.
  const readTable = async () => {
    const p = requirePort();
    if (!p) return;
    setOpBusy(true);
    pushLog("info", "正在读取分区表...");
    try {
      const rows = (await api.edlReadTable(p, storage)) ?? [];
      setPartitions((ps) =>
        rows.map((r) => {
          const prev = ps.find((x) => x.name === r.name);
          return { ...r, file: prev?.file ?? "", selected: prev?.selected ?? false };
        })
      );
      pushLog("success", `读取分区表成功，共 ${rows.length} 个分区`);
    } catch (e) {
      pushLog("error", `读取分区表失败：${(e as Error).message}`);
    }
    setOpBusy(false);
  };

  // Backup selected (edl.backupPartitions; exportXml controlled by the UI switch).
  const backupSelected = async () => {
    const p = requirePort();
    if (!p) return;
    const sel = partitions.filter((x) => x.selected);
    if (sel.length === 0) {
      pushLog("warn", "请先勾选要备份的分区");
      return;
    }
    const dir = await api.folderPick("选择备份输出目录");
    if (!dir?.path) return;
    await runEdlTask(`正在备份 ${sel.length} 个分区到 ${dir.path} ...`, "分区备份完成", () =>
      api.edlBackupPartitions({
        port: p,
        partitions: sel,
        destDir: dir.path,
        exportXml,
        storage,
      })
    );
  };

  // Flash selected (edl.flashSelected; protectLun5/autoReboot passed through to the backend; skipPatch applies to whole-package flash only).
  const flashSelected = async () => {
    const p = requirePort();
    if (!p) return;
    const sel = partitions.filter((x) => x.selected);
    if (sel.length === 0) {
      pushLog("warn", "请先勾选要刷入的分区");
      return;
    }
    // Destructive op: confirmation dialog (backend also gates confirm=FLASH-BOOT;
    // formatDataAfter additionally requires ERASE, joined by +).
    setConfirmState({
      title: `刷入 ${sel.length} 个选定分区${formatDataAfter ? "（刷后格式化）" : ""}`,
      description:
        `将向设备刷写以下分区镜像：\n${sel.slice(0, 8).map((x) => `  · ${x.name}`).join("\n")}${sel.length > 8 ? `\n  · ... 等共 ${sel.length} 个` : ""}\n\n` +
        (formatDataAfter
          ? `⚠️ 已勾选「完成后格式化数据分区」：刷写成功后将擦除 userdata/metadata/frp，不可恢复。\n`
          : `⚠️ 刷写覆盖分区内容，镜像不匹配可能导致设备无法开机。\n`) +
        `关键分区（system/super/vendor/GPT/基带等）会被工具拒绝刷写；\n` +
        `boot/recovery 等引导类分区允许刷写，确认词为 ${formatDataAfter ? "FLASH-BOOT+ERASE" : "FLASH-BOOT"}，请核对上方分区列表后再确认。`,
      confirmText: formatDataAfter ? "FLASH-BOOT+ERASE" : "FLASH-BOOT",
      action: () =>
        runEdlTask(`正在刷入 ${sel.length} 个选定分区...`, "选定分区刷入完成", () =>
          api.edlFlashSelected({
            port: p,
            partitions: sel,
            imagesPath: romFolder || undefined,
            options: { protectLun5, autoReboot, formatDataAfter },
            storage,
            confirm: formatDataAfter ? "FLASH-BOOT+ERASE" : "FLASH-BOOT",
          })
        ),
    });
  };

  // Erase selected (edl.erasePartitions, dangerous).
  const eraseSelected = async () => {
    const p = requirePort();
    if (!p) return;
    const sel = partitions.filter((x) => x.selected);
    if (sel.length === 0) {
      pushLog("warn", "请先勾选要擦除的分区");
      return;
    }
    // Destructive op: confirmation dialog (backend also gates confirm=ERASE; locked critical partitions are rejected).
    setConfirmState({
      title: `擦除 ${sel.length} 个选定分区`,
      description:
        `将擦除以下分区：\n${sel.slice(0, 8).map((x) => `  · ${x.name}`).join("\n")}${sel.length > 8 ? `\n  · ... 等共 ${sel.length} 个` : ""}\n\n` +
        `⚠️ 擦除后数据不可恢复，擦除不当会导致黑砖！\n` +
        `关键/引导分区（boot/system/super/GPT 等）已被工具锁定拒绝擦除。`,
      confirmText: "ERASE",
      action: () =>
        (async () => {
          pushLog("warn", `即将擦除 ${sel.length} 个分区：${sel.slice(0, 5).map((x) => x.name).join("、")}${sel.length > 5 ? ` 等` : ""}，擦除不当会导致黑砖！`);
          await runEdlTask(`正在擦除 ${sel.length} 个选定分区...`, "分区擦除完成", () =>
            api.edlErasePartitions({ port: p, partitions: sel, storage, confirm: "ERASE" })
          );
        })(),
    });
  };

  // Stop (edl.stop).
  const stopEdl = async () => {
    pushLog("info", "正在停止当前任务...");
    try {
      await api.edlStop();
      pushLog("success", "已发送停止信号");
    } catch (e) {
      pushLog("error", `停止失败：${(e as Error).message}`);
    }
  };

  // Flash whole package (edl.flashRom).
  const flashRom = async () => {
    const p = requirePort();
    if (!p) return;
    if (!devprg) {
      pushLog("warn", "请选择设备编程器 devprg*.mbn 文件");
      return;
    }
    if (profile.requiresSignature && !digest) {
      pushLog("warn", "请先选择摘要文件 *.bin（必选）");
      return;
    }
    if (profile.requiresSignature && !sig) {
      pushLog("warn", "请先选择签名文件 Sig *.bin（必选）");
      return;
    }
    const sel = partitions.filter((x) => x.selected);
    if (sel.length === 0) {
      pushLog("warn", "请先勾选要刷入的分区");
      return;
    }
    const requiresBinding = ougaRequiresProductBinding(sel.map((x) => x.name)) || rawXmls.length > 0;
    const productCode = expectedProduct.trim();
    if (requiresBinding && !productCode) {
      pushLog(
        "error",
        "所选包含 rawprogram XML 或引导/系统分区，必须填写机型/项目号（expectedProduct），已阻断提交"
      );
      return;
    }
    // Destructive op: confirmation dialog (backend also gates confirm=FLASH-ROM).
    setConfirmState({
      title: "整包刷写 ROM",
      description:
        `将按 rawprogram 定义整包刷写 ${sel.length} 个分区（含可能覆盖 GPT/引导/系统等关键分区）。\n\n` +
        `⚠️ 整包刷写是救砖级操作，会覆盖设备大部分分区；\n` +
        `固件与机型不匹配可能导致设备无法开机，请确认固件正确且电量充足。`,
      confirmText: "FLASH-ROM",
      confirmLabel: "开始整包刷写",
      action: () =>
        (async () => {
          setProgress(0);
          await runEdlTask(`开始整包刷写（${sel.length} 个选定分区）...`, "整包刷写完成", () =>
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
            })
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
      title: "恢复出厂设置",
      description:
        `将擦除 userdata / metadata / frp 分区并重启设备。\n\n` +
        `⚠️ 设备内所有用户数据（应用、照片、文件、账号等）将永久丢失，不可恢复！`,
      confirmText: "RESET",
      action: () =>
        (async () => {
          pushLog("warn", "即将擦除 userdata/metadata/frp 并重启设备，数据将全部丢失！");
          await runEdlTask("正在执行恢复出厂设置...", "恢复出厂设置完成", () =>
            api.edlFactoryReset(p, "RESET", storage)
          );
        })(),
    });
  };

  // Backup GPT (edl.backupGpt).
  const backupGpt = async () => {
    const p = requirePort();
    if (!p) return;
    const dir = await api.folderPick("选择 GPT 备份目录");
    if (!dir?.path) return;
    await runEdlTask("正在备份 GPT 分区...", "GPT 备份完成", () =>
      api.edlBackupGpt({ port: p, destDir: dir.path, storage })
    );
  };

  // Backup modem fingerprint (edl.backupModemFingerprint).
  const backupModem = async () => {
    const p = requirePort();
    if (!p) return;
    const dir = await api.folderPick("选择基带指纹备份目录");
    if (!dir?.path) return;
    await runEdlTask("正在备份基带指纹（modemst1/modemst2）...", "基带指纹备份完成", () =>
      api.edlBackupModemFingerprint({ port: p, destDir: dir.path, storage })
    );
  };

  // Force OEM unlock (edl.forceOem, dangerous).
  const forceOem = async () => {
    const p = requirePort();
    if (!p) return;
    // Destructive op: confirmation dialog (backend also gates confirm=CONFIRM-UNLOCK).
    setConfirmState({
      title: "强开 OEM 解锁",
      description:
        `将擦除设备的 frp 分区以强制解除 OEM 锁定。\n\n` +
        `⚠️ 擦除 frp 后设备将失去 FRP 防找回保护，且部分机型可能影响保修/云服务功能；\n` +
        `此操作不可逆。`,
      confirmText: "CONFIRM-UNLOCK",
      action: () =>
        (async () => {
          pushLog("warn", "即将擦除 frp 分区以强开 OEM 解锁");
          await runEdlTask("正在强开 OEM ...", "强开 OEM 完成", () =>
            api.edlForceOem(p, "CONFIRM-UNLOCK", storage)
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
      pushLog("warn", "请输入有效的 LUN 编号（如 0 / 5）");
      return;
    }
    // Destructive op: confirmation dialog (backend also gates confirm=FORMAT-LUN<n>).
    setConfirmState({
      title: `格式化 LUN${lun}`,
      description:
        `将对设备的 LUN${lun} 执行格式化：清零该 LUN 内分区头部并擦除主备 GPT。\n\n` +
        `⚠️ 此操作不可恢复！格式化后该 LUN 上的所有分区与数据将永久丢失；\n` +
        `通常仅用于救砖/清空场景，请确认目标 LUN 正确且已提前备份。`,
      confirmText: `FORMAT-LUN${lun}`,
      action: () =>
        (async () => {
          pushLog("warn", `即将格式化 LUN${lun}：清零分区头部并擦除主备 GPT，数据不可恢复！`);
          await runEdlTask(`正在格式化 LUN${lun} ...`, `LUN${lun} 格式化完成`, () =>
            api.edlFormatLun({ port: p, lun, storage, confirm: `FORMAT-LUN${lun}` })
          );
        })(),
    });
  };

  // Write GPT (filter only PrimaryGPT/BackupGPT entries from the rawprogram XML).
  const writeGpt = async () => {
    const p = requirePort();
    if (!p) return;
    if (rawXmls.length === 0) {
      pushLog("warn", "请先选择刷写文件（rawprogram XML）");
      return;
    }
    if (!romFolder) {
      pushLog("warn", "请先选择镜像所在目录 / ROM 文件夹");
      return;
    }
    setConfirmState({
      title: "写入 GPT 分区表",
      description:
        "将从 rawprogram XML 中筛选 PrimaryGPT / BackupGPT 条目并写回设备。\n\n" +
        "⚠️ GPT 是分区表本身，写入错误会导致设备无法识别分区甚至无法开机；\n" +
        "请确认 XML 与机型、LUN 完全匹配，并已提前备份原 GPT。",
      confirmText: "WRITE-GPT",
      confirmLabel: "写入 GPT",
      action: () =>
        runEdlTask("正在写入 GPT 分区表...", "GPT 写入完成", () =>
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
    await runEdlTask("正在读取当前槽位...", "槽位读取完成", () =>
      api.edlSlotRead({ port: p, storage })
    );
  };

  const switchSlot = async () => {
    const p = requirePort();
    if (!p) return;
    setSlotOpen(false);
    setConfirmState({
      title: `切换启动槽位到 ${slotTarget.toUpperCase()}`,
      description:
        `将修改 GPT 中 boot_a / boot_b 等 A/B 分区的槽位标记，并设置启动槽位为 ${slotTarget.toUpperCase()}。\n\n` +
        "⚠️ 目标槽位中的系统必须完整可用，否则设备可能无法开机；\n" +
        "切换前请确认另一槽位已正确刷入并可启动。",
      confirmText: "SWITCH-SLOT",
      confirmLabel: `切换到 ${slotTarget.toUpperCase()}`,
      action: () =>
        runEdlTask(
          `正在切换槽位到 ${slotTarget.toUpperCase()} ...`,
          "槽位切换完成",
          () =>
            api.edlSlotSwitch({
              port: p,
              target: slotTarget,
              confirm: "SWITCH-SLOT",
              storage,
            })
        ),
    });
  };

  // Read device version info (build.prop).
  const readVersionInfo = async () => {
    const p = requirePort();
    if (!p) return;
    setVersionRows([]);
    setVersionTitle(null);
    await runEdlTask("正在读取设备版本信息...", "版本信息读取完成", () =>
      api.edlReadVersionInfo({ port: p, storage })
    );
  };

  const openBugReport = async () => {
    try {
      await api.invoke("shell.openExternal", {
        url: "https://github.com/Smart-Paocai/VioletToolBox/issues",
      });
      pushLog("info", "已打开 BUG 反馈页面，请附上日志与机型信息");
    } catch (e) {
      pushLog("error", `打开反馈页面失败：${(e as Error).message}`);
    }
  };

  return (
    <div className="mx-auto flex min-h-full max-w-[1400px] flex-col px-6 py-6">
      {/* Header */}
      <div className="mb-4 flex flex-wrap items-start justify-between gap-3">
        <div>
          <h1 className="page-title">{title}</h1>
          <p className="page-subtitle">
            {subtitle}
          </p>
        </div>
        <div className="flex flex-wrap items-center justify-end gap-2">
          <Chip color={port ? "success" : "default"} variant="soft" size="md">
            {port ? `9008端口：${port}` : "9008端口：未检测到"}
          </Chip>
          {profile.showsSlotChip && currentSlot && (
            <Chip color="accent" variant="soft" size="md">
              当前槽位：{currentSlot}
            </Chip>
          )}
          <Button variant="outline" size="md" onPress={detectPort} isDisabled={portBusy}>
            <Search size={15} className={portBusy ? "animate-spin" : ""} />
            检测端口
          </Button>
        </div>
      </div>

      <div className="grid grid-cols-[320px_minmax(0,1fr)] gap-3">
        {/* Left side column: Firehose config (≤320px) */}
        <Card className="order-1">
          <Card.Header>
            <h2 className="card__title flex items-center gap-2 text-[15px]">
              <Cpu size={16} className="text-accent" /> 进入 Firehose 模式
            </h2>
          </Card.Header>
          <Card.Content className="flex flex-col gap-4">
            <div>
              <Label>设备编程器 devprg*.mbn / *.melf（必选）</Label>
              <div className="mt-1.5 flex gap-2">
                <TextField value={devprg} onChange={setDevprg} isReadOnly className="flex-1">
                  <Input placeholder="选择 devprg / melf 文件" />
                </TextField>
                <Button
                  variant="secondary"
                  size="sm"
                  className="shrink-0"
                  onPress={() =>
                    pickFile(
                      setDevprg,
                      "选择设备编程器",
                      "Firehose 编程器 (*.mbn;*.melf;*.elf)|*.mbn;*.melf;*.elf|所有文件 (*.*)|*.*"
                    )
                  }
                >
                  <FileText size={13} />
                  浏览
                </Button>
              </div>
              <p className="mt-1 text-[11px] text-foreground/50">
                编程器仅支持本地文件或内置 loader，云端编程器目录不提供。
              </p>
            </div>
            <div>
              <Label>摘要文件 Digest *.bin / *.elf{profile.digestOptional ? "（可选）" : "（必选）"}</Label>
              <div className="mt-1.5 flex gap-2">
                <TextField value={digest} onChange={setDigest} isReadOnly className="flex-1">
                  <Input placeholder={profile.digestOptional ? "原版流程可跳过" : "必须选择摘要文件"} />
                </TextField>
                <Button
                  variant="secondary"
                  size="sm"
                  className="shrink-0"
                  onPress={() =>
                    pickFile(
                      setDigest,
                      "选择摘要文件",
                      "摘要文件 (*.bin;*.elf)|*.bin;*.elf|所有文件 (*.*)|*.*"
                    )
                  }
                >
                  <KeyRound size={13} />
                  浏览
                </Button>
              </div>
            </div>
            {profile.requiresSignature && (
              <div>
                <Label>签名文件 Sig *.bin（必选）</Label>
                <div className="mt-1.5 flex gap-2">
                  <TextField value={sig} onChange={setSig} isReadOnly className="flex-1">
                    <Input placeholder="必须选择签名文件" />
                  </TextField>
                  <Button
                    variant="secondary"
                    size="sm"
                    className="shrink-0"
                    onPress={() =>
                      pickFile(setSig, "选择签名文件", "BIN 文件 (*.bin)|*.bin|所有文件 (*.*)|*.*")
                    }
                  >
                    <ShieldCheck size={13} />
                    浏览
                  </Button>
                </div>
                <p className="mt-1 text-[11px] text-foreground/50">
                  欧加 EDL 进入 Firehose 必须同时提供编程器、摘要、签名三个文件，缺一不可。
                </p>
              </div>
            )}

            {profile.showsStorage && (
              <div>
                <Label>存储器类型</Label>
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
              进入 Firehose
            </Button>

            <Button
              variant="secondary"
              fullWidth
              onPress={runRebootToEdl}
              isDisabled={opBusy || !port}
            >
              <RotateCcw size={14} />
              重启到 EDL
            </Button>

            <div className="my-1 h-px bg-foreground/10" />

            <div className="text-[13px] font-semibold">ROM 包</div>
            <div>
              <Label>ROM 文件夹 / OFP / OPS</Label>
              <div className="mt-1.5 flex flex-col gap-2">
                <div className="flex gap-2">
                  <TextField value={romFolder} onChange={setRomFolder} isReadOnly className="min-w-0 flex-1">
                    <Input placeholder="选择 ROM 目录" />
                  </TextField>
                  <Button
                    variant="secondary"
                    size="sm"
                    className="shrink-0"
                    onPress={async () => {
                      const r = await api.folderPick("选择 ROM 文件夹");
                      if (r?.path) {
                        setRomFolder(r.path);
                        pushLog("success", `ROM 目录：${r.path}`);
                      }
                    }}
                  >
                    <FolderOpen size={13} />
                    浏览
                  </Button>
                </div>
                <Button variant="secondary" size="sm" onPress={loadEncryptedRom} isDisabled={opBusy} fullWidth>
                  <FileBox size={13} />
                  解密加载 OFP / OPS
                </Button>
              </div>
            </div>
            <div>
              <Label>刷写文件（rawprogram XML，可多选）</Label>
              <div className="mt-1.5 flex gap-2">
                <TextField
                  value={
                    rawXmls.length === 0
                      ? ""
                      : rawXmls.length === 1
                        ? rawXmls[0]
                        : `${parentDir(rawXmls[0])}（${rawXmls.length} 个 XML）`
                  }
                  onChange={() => undefined}
                  isReadOnly
                  className="min-w-0 flex-1"
                >
                  <Input placeholder="点击选择，可多选" />
                </TextField>
                <Button variant="secondary" size="sm" className="shrink-0" onPress={loadXml}>
                  <Database size={13} />
                  选择
                </Button>
              </div>
              {rawXmls.length > 1 && (
                <div className="mt-1 text-[11px] text-foreground/55">
                  已选 {rawXmls.length} 个文件：{rawXmls.map(fileName).join("、")}
                </div>
              )}
            </div>
            <div>
              <Label>机型/项目号（expectedProduct）</Label>
              <TextField value={expectedProduct} onChange={setExpectedProduct} className="mt-1.5 w-full">
                <Input placeholder="如 casablanca / 项目代号" />
              </TextField>
              <p className="mt-1 text-[12px] text-foreground/50">
                含 boot/init_boot/vendor_boot/dtbo/vbmeta/super 或 abl/xbl/tz/bootloader 等引导/系统分区的整包必填，用于与包内/设备项目号比对；仅纯用户数据分区包（userdata/metadata/cache 等）可留空。
              </p>
            </div>
          </Card.Content>
        </Card>

        {/* OCDT local tools: offline analyze / generate, no device access */}
        <Card className="order-3 col-span-2 flex flex-col">
          <Card.Header className="flex items-center justify-between gap-2">
            <h2 className="card__title flex items-center gap-2 text-[15px]">
              <Cpu size={16} className="text-accent" /> OCDT 工具（离线，可选）
            </h2>
            <Button
              variant="ghost"
              size="sm"
              onPress={() => setOcdtOpen((open) => !open)}
              aria-expanded={ocdtOpen}
            >
              <ChevronDown size={15} className={`transition-transform ${ocdtOpen ? "rotate-180" : ""}`} />
              {ocdtOpen ? "收起" : "展开"}
            </Button>
          </Card.Header>
          {ocdtOpen && (
          <Card.Content className="flex flex-1 flex-col gap-3">
            <div>
              <Label>分析 OCDT / TDCO 镜像</Label>
              <div className="mt-1.5 flex gap-2">
                <TextField value={ocdtInput} onChange={setOcdtInput} isReadOnly className="min-w-0 flex-1">
                  <Input placeholder="选择 OCDT 镜像文件" />
                </TextField>
                <Button variant="secondary" size="sm" className="shrink-0" onPress={() => pickFile(setOcdtInput, "选择 OCDT 镜像", "OCDT 文件 (*.img;*.bin;*.ocdt)|*.img;*.bin;*.ocdt|所有文件 (*.*)|*.*")}>
                  <FileText size={13} />
                  浏览
                </Button>
                <Button variant="primary" size="md" onPress={runOcdtAnalyze} isDisabled={!ocdtInput}>
                  <Search size={13} />
                  分析
                </Button>
              </div>
              {ocdtResult ? (
                <div className="mt-2 grid grid-cols-2 gap-x-4 gap-y-0.5 rounded-xl border border-foreground/10 bg-foreground/[0.03] p-3 text-[12px] text-foreground/70">
                  <div>文件类型：{ocdtResult.fileType}</div>
                  <div>变体：{ocdtResult.variant}</div>
                  <div>projId：[{ocdtResult.projectIds.join(", ")}]</div>
                  <div>项目号一致：{ocdtResult.projectIdsMatch ? "是" : "否"}</div>
                  {ocdtResult.matchedDevice && <div>匹配机型：{ocdtResult.matchedDevice}</div>}
                  <div>OSIG：{ocdtResult.hasOsig ? `有（Version=${ocdtResult.osigVersion ?? "?"}）` : "无"}</div>
                  {ocdtResult.mtkNeedsOsig && <div className="col-span-2 text-amber-500">旧款 MTK，需要有效 OSIG 签名</div>}
                </div>
              ) : (
                <div className="mt-2 flex min-h-[320px] flex-col items-center justify-center gap-1.5 rounded-xl border border-dashed border-foreground/15 bg-foreground/[0.015] px-4 text-center">
                  <Info size={20} className="text-foreground/25" />
                  <p className="text-[12px] font-medium text-foreground/55">尚未分析 OCDT 镜像</p>
                  <p className="text-[11.5px] leading-relaxed text-foreground/40">
                    选择镜像后点击「分析」，文件类型、项目号与 OSIG 信息会显示在这里。
                  </p>
                </div>
              )}
            </div>

            <div className="my-1 h-px bg-foreground/10" />

            <div>
              <Label>生成 OCDT 镜像（本地写入，不访问设备）</Label>
              <div className="mt-1.5 grid grid-cols-2 gap-2">
                <TextField value={genProjId} onChange={setGenProjId}>
                  <Input placeholder="数字项目号 1–65535" inputMode="numeric" />
                </TextField>
                <Select value={genSize} onChange={(k) => setGenSize(String(k) === "8mb" ? "8mb" : "128kb")} fullWidth>
                  <Select.Trigger>
                    <Select.Value />
                  </Select.Trigger>
                  <Select.Popover>
                    <ListBox>
                      <ListBox.Item id="128kb">128KB 高通</ListBox.Item>
                      <ListBox.Item id="8mb">8MB MTK</ListBox.Item>
                    </ListBox>
                  </Select.Popover>
                </Select>
                <Select value={genVariant} onChange={(k) => setGenVariant(String(k))} fullWidth>
                  <Select.Trigger>
                    <Select.Value />
                  </Select.Trigger>
                  <Select.Popover>
                    <ListBox>
                      <ListBox.Item id="standard">standard</ListBox.Item>
                      <ListBox.Item id="fill02">fill02</ListBox.Item>
                      <ListBox.Item id="geyixue_fill">geyixue_fill</ListBox.Item>
                      <ListBox.Item id="mixed_projid">mixed_projid</ListBox.Item>
                    </ListBox>
                  </Select.Popover>
                </Select>
                <TextField value={genStrId} onChange={setGenStrId}>
                  <Input placeholder="字符串项目号（可选，如 LE2100）" />
                </TextField>
                <TextField value={genOsigFile} onChange={setGenOsigFile} isReadOnly>
                  <Input placeholder="OSIG 备份文件（可选）" />
                </TextField>
                <Button variant="secondary" size="sm" className="shrink-0" onPress={() => pickFile(setGenOsigFile, "选择 OSIG 备份", "OSIG 文件 (*.bin;*.img)|*.bin;*.img|所有文件 (*.*)|*.*")}>
                  <FileBox size={13} />
                  选 OSIG
                </Button>
              </div>
              <div className="mt-2 flex gap-2">
                <TextField value={genDir} onChange={setGenDir} isReadOnly className="min-w-0 flex-1">
                  <Input placeholder="选择输出目录" />
                </TextField>
                <Button variant="secondary" size="sm" className="shrink-0" onPress={async () => {
                  const d = await api.folderPick("选择 OCDT 输出目录");
                  if (d?.path) setGenDir(d.path);
                }}>
                  <FolderOpen size={13} />
                  浏览
                </Button>
                <Button variant="primary" size="md" onPress={runOcdtGenerate} isDisabled={!genProjId || !genDir}>
                  <Save size={13} />
                  生成
                </Button>
              </div>
              <div className="rounded-xl border border-foreground/10 bg-foreground/[0.02] p-3 text-[11.5px] leading-relaxed text-foreground/50">
                <span className="font-medium text-foreground/65">参数提示：</span>
                数字项目号需与机型匹配（1–65535）；字符串项目号用于部分机型的额外标识；OSIG 备份参与签名校验，缺失时按标准镜像处理。
              </div>
            </div>

            <div className="mt-auto rounded-xl border border-foreground/10 bg-foreground/[0.02] px-3 py-2.5 text-[11.5px] leading-relaxed text-foreground/50">
              <p className="mb-0.5 flex items-center gap-1.5 font-medium text-foreground/65">
                <Info size={13} className="text-accent" /> 离线处理
              </p>
              OCDT 分析与生成只读写本地文件，不会访问 9008 设备；生成后的镜像由 Firehose 流程写入。
            </div>
          </Card.Content>
          )}
        </Card>

        {/* Main column: partition table and extras */}
        <div className="order-2 flex min-w-0 flex-col gap-3">
        <Card className="flex min-h-0 flex-1 flex-col">
          <Card.Header className="flex items-center justify-between gap-2">
            <h2 className="card__title flex items-center gap-2 text-[15px]">
              <Database size={16} className="text-accent" /> 分区表
            </h2>
            <div className="w-52"><SearchField value={search} onChange={setSearch} className="w-full"><SearchField.Group><SearchField.Input placeholder="搜索分区名称" /><SearchField.ClearButton /></SearchField.Group></SearchField></div>
          </Card.Header>
          <Card.Content className="min-h-0 flex-1 overflow-auto">
            {filtered.length === 0 ? (
              <PageEmpty
                icon={<Database size={22} />}
                title={partitions.length === 0 ? "未读取到分区" : "无匹配分区"}
                hint={partitions.length === 0 ? "连接 9008 设备后点击「读分区表」加载" : "换个关键词试试"}
              />
            ) : (
              <Table aria-label="分区表">
                <Table.ScrollContainer>
                  <Table.Content
                    aria-label="EDL 分区表"
                    selectionMode="multiple"
                    selectedKeys={selectedKeys}
                    onSelectionChange={handleSelectionChange}
                    className="text-[12.5px]"
                  >
                    <Table.Header>
                      <Table.Column className="w-8 pe-0">
                        <SelectionCheckbox label="全选分区" />
                      </Table.Column>
                      <Table.Column isRowHeader>名称</Table.Column>
                      <Table.Column>LUN</Table.Column>
                      <Table.Column>起始</Table.Column>
                      <Table.Column>大小</Table.Column>
                      <Table.Column>文件</Table.Column>
                    </Table.Header>
                    <Table.Body>
                      {filtered.map((p) => (
                        <Table.Row key={p.name} id={p.name} className="text-[12.5px]">
                          <Table.Cell className="pe-0">
                            <SelectionCheckbox label={`选择 ${p.name}`} variant="secondary" />
                          </Table.Cell>
                          <Table.Cell className="font-medium">{p.name}</Table.Cell>
                          <Table.Cell className="text-foreground/60">{p.lun}</Table.Cell>
                          <Table.Cell className="text-foreground/60">{p.start}</Table.Cell>
                          <Table.Cell className="text-foreground/60">{p.size}</Table.Cell>
                          <Table.Cell>
                            <div className="flex max-w-48 items-center gap-1">
                              <span className="min-w-0 flex-1 truncate text-foreground/60" title={p.file}>
                                {p.file || "未选择"}
                              </span>
                              <Tooltip delay={0}>
                                <Button
                                  variant="ghost"
                                  size="sm"
                                  isIconOnly
                                  aria-label={`选择 ${p.name} 镜像`}
                                  isDisabled={opBusy}
                                  onPress={async () => {
                                    const r = await api.filePick(
                                      `选择 ${p.name} 镜像`,
                                      "镜像文件 (*.img;*.bin)|*.img;*.bin|所有文件 (*.*)|*.*"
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
                                <Tooltip.Content><p>选择镜像</p></Tooltip.Content>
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
              <span className="text-[12px] text-foreground/50">已选 {selectedCount}</span>
              <Button variant="secondary" size="sm" onPress={readTable} isDisabled={opBusy}>
                <Database size={13} />
                读分区表
              </Button>
              <Button variant="secondary" size="sm" onPress={backupSelected} isDisabled={opBusy}>
                <Save size={13} />
                备份选定
              </Button>
              <Button variant="primary" size="sm" onPress={flashSelected} isDisabled={opBusy}>
                <PenLine size={13} />
                写入选定
              </Button>
              <div className="h-5 w-px shrink-0 bg-foreground/15" />
              <Button variant="danger" size="sm" onPress={eraseSelected} isDisabled={opBusy}>
                <Eraser size={13} />
                擦除选定
              </Button>
              <Button variant="ghost" size="sm" onPress={stopEdl}>
                <Square size={13} />
                停止
              </Button>
              <CheckboxOption
                isSelected={exportXml}
                onChange={setExportXml}
                className="text-[12px] text-foreground/65"
              >
                备份导出 XML
              </CheckboxOption>
              <CheckboxOption
                isSelected={protectLun5}
                onChange={setProtectLun5}
                className="text-[12px] text-foreground/65"
              >
                保护 userdata（LUN5）
              </CheckboxOption>
              <CheckboxOption
                isSelected={formatDataAfter}
                onChange={setFormatDataAfter}
                className="text-[12px] text-foreground/65"
              >
                完成后格式化数据分区（ERASE）
              </CheckboxOption>
              {profile.showsSkipPatch && (
                <>
                  <CheckboxOption
                    isSelected={skipPatch}
                    onChange={setSkipPatch}
                    className="text-[12px] text-foreground/65"
                  >
                    跳过 Patch XML（高级）
                  </CheckboxOption>
                  <CheckboxOption
                    isSelected={autoReboot}
                    onChange={setAutoReboot}
                    className="text-[12px] text-foreground/65"
                  >
                    自动重启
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
              <Wrench size={16} className="text-accent" /> 扩展功能
            </h2>
          </Card.Header>
          <Card.Content className="grid grid-cols-3 gap-2.5">
            <Button variant="danger" size="sm" className="justify-center" onPress={factoryReset} isDisabled={opBusy}>
              <RotateCcw size={13} />
              恢复出厂设置
            </Button>
            {profile.showsGptTools && (
              <Button
                variant="secondary"
                size="sm"
                className="justify-center"
                onPress={writeGpt}
                isDisabled={opBusy || rawXmls.length === 0 || !romFolder}
              >
                <ShieldCheck size={13} />
                写入GPT
              </Button>
            )}
            <Button variant="secondary" size="sm" className="justify-center" onPress={backupGpt} isDisabled={opBusy}>
              <Save size={13} />
              备份 GPT
            </Button>
            <Button variant="secondary" size="sm" className="justify-center" onPress={backupModem} isDisabled={opBusy}>
              <Save size={13} />
              备份基带指纹
            </Button>
            <Button variant="outline" size="sm" className="justify-center" onPress={forceOem} isDisabled={opBusy}>
              <LockOpen size={13} />
              强开 OEM
            </Button>
            {profile.showsSlotTools && (
              <Button
                variant="outline"
                size="sm"
                className="justify-center"
                onPress={() => setSlotOpen(true)}
                isDisabled={opBusy}
              >
                <GitBranch size={13} />
                槽位管理
              </Button>
            )}
            {profile.showsVersionInfo && (
              <Button
                variant="outline"
                size="sm"
                className="justify-center"
                onPress={readVersionInfo}
                isDisabled={opBusy}
              >
                <Info size={13} />
                读版本信息
              </Button>
            )}
            {profile.showsBugReport && (
              <Button variant="ghost" size="sm" className="justify-center" onPress={openBugReport}>
                <Bug size={13} />
                BUG反馈
              </Button>
            )}
            <Button variant="outline" size="sm" className="justify-center" onPress={runExportLogs}>
              <FileText size={13} />
              导出会话日志
            </Button>
            {profile.showsInlineLunFormat && (
              <div className="flex items-center gap-2.5">
                <TextField className="w-16" value={lunInput} onChange={(v) => setLunInput(v)}>
                  <Input placeholder="LUN" aria-label="LUN 编号" />
                </TextField>
                <Button variant="danger" size="sm" onPress={formatLun} isDisabled={opBusy}>
                  <RotateCcw size={13} />
                  格式化LUN
                </Button>
              </div>
            )}
            {profile.showsVersionInfo && versionTitle && (
              <div className="col-span-3 rounded-xl border border-foreground/10 bg-foreground/[0.03] p-3">
                <div className="mb-1 flex items-center gap-2 text-[12.5px] font-medium">
                  <Info size={13} className="text-accent" />
                  {versionTitle}
                </div>
                <div className="grid grid-cols-2 gap-x-4 gap-y-0.5 text-[11.5px] text-foreground/65">
                  {versionRows.map((row) => (
                    <div key={row.name} className="min-w-0 truncate" title={`${row.name}：${row.value}`}>
                      <span className="text-foreground/45">{row.name}：</span>
                      {row.value}
                    </div>
                  ))}
                </div>
              </div>
            )}
          </Card.Content>
          {profile.showsGenericLunFooter && (
            <Card.Footer className="flex flex-wrap items-center justify-start gap-2 border-t border-foreground/10">
              <span className="text-[12px] text-foreground/50">格式化 LUN</span>
              <TextField className="w-20" value={lunInput} onChange={(v) => setLunInput(v)}>
                <Input placeholder="LUN" aria-label="LUN 编号" />
              </TextField>
              <Button variant="danger" size="sm" onPress={formatLun} isDisabled={opBusy}>
                <RotateCcw size={13} />
                格式化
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
          开始刷入
        </Button>
        </div>
      </div>

      {/* Bottom full-width log bar (compact when idle, scrolls after the cap) */}
      <div className="mt-3 flex shrink-0 flex-col rounded-2xl border border-foreground/10 bg-foreground/[0.03]">
        <div className="flex items-center gap-3 border-b border-foreground/10 px-4 py-2">
          <FileText size={15} className="text-accent" />
          <span className="text-[13px] font-medium">日志</span>
          <div className="flex-1 px-2">
            <ProgressBar value={progress} color={progress >= 100 ? "success" : "accent"} size="md" />
          </div>
          <span className="text-[12px] font-medium text-foreground/55">
            {progress >= 100 ? "完成" : progress > 0 ? `进行中 ${progress.toFixed(0)}%` : "待机"}
          </span>
          <Tooltip delay={0}><Button variant="ghost" size="sm" isIconOnly onPress={() => setLogs([])} aria-label="清空日志">
            <Trash2 size={14} />
          </Button><Tooltip.Content><p>清空日志</p></Tooltip.Content></Tooltip>
        </div>
        <div
          ref={logRef}
          className="mono-log min-h-24 max-h-48 overflow-y-auto p-3 text-[11.5px] leading-relaxed"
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
      <AlertDialog.Root isOpen={slotOpen} onOpenChange={(open) => setSlotOpen(open)}>
        <AlertDialog.Trigger />
        <AlertDialog.Backdrop>
          <AlertDialog.Container className="fixed inset-0 z-50">
            <AlertDialog.Dialog>
              <AlertDialog.Header>
                <AlertDialog.Heading>槽位管理</AlertDialog.Heading>
              </AlertDialog.Header>
              <AlertDialog.Body>
                <p className="text-[13px] leading-relaxed text-foreground/70">
                  读取或切换设备的 A/B 启动槽位。切换会修改 GPT 中的槽位标记，
                  请确认目标槽位内的系统完整可用。
                </p>
                <div className="mt-3 text-[12.5px] text-foreground/60">
                  当前槽位：{currentSlot ?? "未读取"}
                </div>
                <div className="mt-3">
                  <Label>目标槽位</Label>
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
                        <ListBox.Item id="a">槽位 A</ListBox.Item>
                        <ListBox.Item id="b">槽位 B</ListBox.Item>
                      </ListBox>
                    </Select.Popover>
                  </Select>
                </div>
              </AlertDialog.Body>
              <AlertDialog.Footer>
                <Button variant="ghost" onPress={() => setSlotOpen(false)}>
                  取消
                </Button>
                <Button variant="secondary" onPress={readSlot} isDisabled={opBusy || !port}>
                  读取当前槽位
                </Button>
                <Button variant="primary" onPress={switchSlot} isDisabled={opBusy || !port}>
                  切换到 {slotTarget.toUpperCase()}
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

