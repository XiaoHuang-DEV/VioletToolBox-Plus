import { useCallback, useEffect, useMemo, useRef, useState } from "react";
import {
  Button,
  Card,
  Chip,
  ProgressBar,
  Spinner,
  Table,
  TextField,
  Input,
  Label,
  Tooltip,
  Select,
  ListBox,
} from "@heroui/react";
import type { Selection } from "@heroui/react";

import {
  RefreshCw,
  Package,
  FolderOpen,
  FileText,
  Search,
  Upload,
  Trash2,
  CloudDownload,
  Wrench,
  HardDrive,
  StopCircle,
  ShieldCheck,
  Layers,
  CircleAlert,
  ArrowRight,
} from "lucide-react";
import { PageEmpty } from "../components/PageEmpty";
import { CheckboxOption } from "../components/Choice";
import { SelectionCheckbox } from "../components/SelectionCheckbox";
import { api, onHostEvent } from "../lib/api";
import { clampPercent } from "../lib/percent";
import { startDoneWatchdog, DoneBuffer, OPERATION } from "../lib/awaitDone";
import { LongTaskSession } from "../lib/longTaskSession";
import { ougaRequiresProductBinding, isValidExpectedProduct } from "../lib/ougaProductBinding";
import ConfirmDialog, { ConfirmSpec } from "../components/ConfirmDialog";

interface LogLine {
  level: "info" | "success" | "warn" | "error";
  text: string;
  ts: number;
}

interface PartitionRow {
  name: string;
  file: string;
  size: string;
  bytes: number;
}

interface OugaDoneEvent {
  ok?: boolean;
  error?: string;
  imagesDir?: string;
  operationId?: number;
  operation?: string;
  epoch?: string;
}

type PackageMode = "full" | "aftersales";
type FlashMode = "Normal" | "Force" | "PureFastbootd" | "Ab";
type AfterSalesMode = "fb" | "fbd" | "brick";

const EXTRACT_SCHEMES = [
  "boot",
  "init_boot",
  "高通修复FastbootD关键分区",
  "联发科修复FastbootD关键分区",
  "云解包方案-从云端提取线刷文件",
];

const FULL_MODES: {
  value: FlashMode;
  title: string;
  desc: string;
  icon: typeof Layers;
}[] = [
  {
    value: "Normal",
    title: "常规刷写",
    desc: "按当前槽位写入所选分区，适合日常升级与回退。",
    icon: Upload,
  },
  {
    value: "Force",
    title: "强力线刷",
    desc: "逐分区重建 Super 逻辑分区，写入 A 槽，用于修复无法启动的 Super。",
    icon: Wrench,
  },
  {
    value: "PureFastbootd",
    title: "仅 FBD",
    desc: "只写 FastbootD 可刷分区，并切换到对侧槽位；联发科设备会安全终止。",
    icon: Layers,
  },
  {
    value: "Ab",
    title: "A/B 通刷",
    desc: "同一镜像同时写入 A/B 两槽，再把指定槽位设为活动槽。",
    icon: RefreshCw,
  },
];

function formatSize(n: number): string {
  return n >= 1073741824
    ? `${(n / 1073741824).toFixed(1)}GB`
    : n >= 1048576
      ? `${(n / 1048576).toFixed(1)}MB`
      : n >= 1024
        ? `${(n / 1024).toFixed(0)}KB`
        : `${n}B`;
}

function Step({
  index,
  title,
  hint,
  state,
}: {
  index: string;
  title: string;
  hint: string;
  state: "done" | "active" | "idle";
}) {
  const tone =
    state === "done"
      ? "border-success/30 bg-success/[0.06]"
      : state === "active"
        ? "border-accent/35 bg-accent/[0.06]"
        : "border-foreground/10 bg-surface";
  const badge =
    state === "done"
      ? "bg-success text-white"
      : state === "active"
        ? "bg-accent text-white"
        : "bg-foreground/8 text-foreground/55";
  return (
    <div className={`flex min-w-0 items-start gap-3 rounded-xl border px-3 py-2.5 ${tone}`}>
      <span className={`grid h-6 w-6 shrink-0 place-items-center rounded-full text-[11px] font-semibold ${badge}`}>
        {index}
      </span>
      <span className="min-w-0">
        <span className="block text-[12.5px] font-semibold text-foreground/85">{title}</span>
        <span className="mt-0.5 block truncate text-[11.5px] text-foreground/50">{hint}</span>
      </span>
    </div>
  );
}

function PathPicker({
  label,
  value,
  placeholder,
  buttonLabel = "浏览",
  disabled,
  onPick,
}: {
  label: string;
  value: string;
  placeholder: string;
  buttonLabel?: string;
  disabled?: boolean;
  onPick: () => void;
}) {
  return (
    <div className="min-w-0">
      <Label>{label}</Label>
      <div className="mt-1.5 flex min-w-0 gap-2">
        <TextField value={value} onChange={() => undefined} isReadOnly className="min-w-0 flex-1">
          <Input placeholder={placeholder} />
        </TextField>
        <Button variant="secondary" size="sm" className="shrink-0" onPress={onPick} isDisabled={disabled}>
          <FolderOpen size={14} />
          {buttonLabel}
        </Button>
      </div>
    </div>
  );
}

export default function OugaFlash() {
  const [packageMode, setPackageMode] = useState<PackageMode>("full");
  const [validation, setValidation] = useState(true);

  const [binUrl, setBinUrl] = useState("");
  const [scheme, setScheme] = useState(EXTRACT_SCHEMES[0]);
  const [payloadFile, setPayloadFile] = useState("");
  const [imageDir, setImageDir] = useState("");
  const [afterSalesDir, setAfterSalesDir] = useState("");
  const [expectedProduct, setExpectedProduct] = useState("");

  const [clearData, setClearData] = useState(true);
  const [autoReboot, setAutoReboot] = useState(true);
  const [flashMode, setFlashMode] = useState<FlashMode>("Normal");
  const [abSlot, setAbSlot] = useState<"a" | "b">("a");
  const [aftersalesMode, setAftersalesMode] = useState<AfterSalesMode>("fbd");

  const [partitions, setPartitions] = useState<PartitionRow[]>([]);
  const [search, setSearch] = useState("");
  const [selectedKeys, setSelectedKeys] = useState<Selection>(new Set());
  const [busy, setBusy] = useState(false);
  const [confirmState, setConfirmState] = useState<ConfirmSpec | null>(null);
  const [progress, setProgress] = useState(0);
  const [fbSerial, setFbSerial] = useState<string | null>(null);
  const [logs, setLogs] = useState<LogLine[]>([]);
  const logRef = useRef<HTMLDivElement>(null);
  const session = useMemo(() => new LongTaskSession(), []);
  const ougaDoneBufferRef = useRef<DoneBuffer<OugaDoneEvent>>(new DoneBuffer());

  const pushLog = useCallback((level: LogLine["level"], text: string) => {
    setLogs((l) => [...l.slice(-499), { level, text, ts: Date.now() }]);
  }, []);

  const loadImageFolder = useCallback(
    async (dir: string) => {
      setBusy(true);
      try {
        const res = await api.ougaLoadImageFolder(dir);
        if (res?.partitions?.length) {
          setPartitions(
            res.partitions.map((p) => ({
              name: p.name,
              file: p.file,
              size: formatSize(p.size),
              bytes: p.size,
            }))
          );
          setSelectedKeys(new Set(res.partitions.filter((p) => p.selected).map((p) => p.name)));
          pushLog("success", `已加载 ${res.partitions.length} 个分区镜像`);
        } else {
          setPartitions([]);
          setSelectedKeys(new Set());
          pushLog("warn", "目录中未识别到分区镜像");
        }
      } catch (e) {
        setPartitions([]);
        setSelectedKeys(new Set());
        pushLog("error", `镜像目录加载失败：${(e as Error).message}`);
      } finally {
        setBusy(false);
      }
    },
    [pushLog]
  );

  const applyOugaDone = useCallback(
    (d: OugaDoneEvent) => {
      session.release();
      setBusy(false);
      if (d.ok) {
        setProgress(100);
        pushLog("success", "操作完成");
        if (d.imagesDir) {
          setImageDir(d.imagesDir);
          void loadImageFolder(d.imagesDir);
        }
      } else {
        pushLog("error", d.error || "操作失败");
      }
    },
    [loadImageFolder, pushLog, session]
  );

  const armCancelFallback = useCallback(() => {
    session.armCancelFallback(60_000, () => {
      session.release();
      setBusy(false);
      pushLog("warn", "取消未获确认，后台状态未知");
    });
  }, [pushLog, session]);

  const requestOugaCancel = useCallback(async (): Promise<boolean> => {
    try {
      const r = await api.ougaCancel();
      if (r?.ok) {
        session.acceptCancel();
        pushLog("warn", "已请求取消，等待完成回执");
        armCancelFallback();
        return true;
      }
    } catch {
      /* Fall through to the unknown-status message below. */
    }
    session.rejectCancel();
    setBusy(false);
    pushLog("warn", "取消未获确认，后台状态未知");
    return false;
  }, [armCancelFallback, pushLog, session]);

  const onWatchdogTimeout = useCallback(async () => {
    await requestOugaCancel();
  }, [requestOugaCancel]);

  const armWatchdog = useCallback(() => {
    session.setWatchdog(startDoneWatchdog("ouga", onWatchdogTimeout));
  }, [onWatchdogTimeout, session]);

  const bumpWatchdog = useCallback(() => {
    if (!session.acceptsProgress()) return;
    session.refreshWatchdog(() => startDoneWatchdog("ouga", onWatchdogTimeout));
  }, [onWatchdogTimeout, session]);

  const watchOuga = useCallback(
    (operationId?: number) => {
      if (typeof operationId !== "number") {
        pushLog("error", "后端未返回任务标识，无法确认完成状态");
        setBusy(false);
        return;
      }
      session.start(operationId);
      const buffered = ougaDoneBufferRef.current.take({
        operation: OPERATION.ouga,
        operationId,
      });
      ougaDoneBufferRef.current.clear();
      if (buffered) {
        applyOugaDone(buffered);
      } else {
        armWatchdog();
      }
    },
    [applyOugaDone, armWatchdog, pushLog, session]
  );

  useEffect(() => {
    logRef.current?.scrollTo({ top: logRef.current.scrollHeight });
  }, [logs]);

  useEffect(() => () => session.dispose(), [session]);

  useEffect(() => {
    return onHostEvent((ev) => {
      if (ev.method === "log") {
        const e = ev.args as { level?: string; message?: string; channel?: string } | null | undefined;
        if (!e?.channel || e?.channel === "ouga" || e?.channel === "fastboot") {
          pushLog((e?.level as LogLine["level"]) || "info", e?.message || "");
        }
      }
      if (ev.method === "progress") {
        const p = ev.args as { percent?: number } | null | undefined;
        if (typeof p?.percent === "number") setProgress(clampPercent(p.percent));
        bumpWatchdog();
      }
      if (ev.method === "ouga.done") {
        const d = ev.args as OugaDoneEvent | null | undefined;
        if (typeof d?.operationId !== "number") return;
        if (session.activeId === d.operationId) {
          session.release();
          applyOugaDone(d);
        } else {
          ougaDoneBufferRef.current.store(d);
        }
      }
    });
  }, [applyOugaDone, pushLog, bumpWatchdog, session]);

  const detectDevice = async () => {
    pushLog("info", "正在检测 Fastboot 设备...");
    try {
      const r = await api.ougaDetect();
      if (r?.serials?.length) {
        setFbSerial(r.serials[0]);
        pushLog("success", `已连接 Fastboot 设备：${r.serials[0]}`);
      } else {
        setFbSerial(null);
        pushLog("warn", "未检测到 Fastboot 设备");
      }
    } catch (e) {
      setFbSerial(null);
      pushLog("error", `检测失败：${(e as Error).message}`);
    }
  };

  const resetPartitions = () => {
    setPartitions([]);
    setSelectedKeys(new Set());
    setProgress(0);
  };

  const changePackageMode = (mode: PackageMode) => {
    if (mode === packageMode) return;
    setPackageMode(mode);
    resetPartitions();
    setFlashMode("Normal");
  };

  const pickImageDir = async () => {
    const r = await api.folderPick("选择解包完成的镜像文件夹");
    if (!r?.path) return;
    resetPartitions();
    setImageDir(r.path);
    pushLog("info", `镜像目录：${r.path}`);
    await loadImageFolder(r.path);
  };

  const extractPartition = async () => {
    const src = binUrl.trim();
    if (!src) {
      pushLog("warn", "请先输入全量包链接或 Payload.bin 路径");
      return;
    }
    session.release();
    setBusy(true);
    setProgress(0);
    try {
      pushLog("info", `云解包启动：${src}（方案 ${scheme}）`);
      const r = await api.ougaExtractPartition({ source: src, scheme });
      if (!r.ok) {
        pushLog("error", r.error || "提取提交失败");
        setBusy(false);
      } else {
        pushLog("info", "云解包任务已提交，等待后台完成...");
        watchOuga(r.operationId);
      }
    } catch (e) {
      pushLog("error", `提取失败：${(e as Error).message}`);
      setBusy(false);
    }
  };

  const pickAfterSalesDir = async () => {
    const r = await api.folderPick("选择售后散包文件夹");
    if (!r?.path) return;
    resetPartitions();
    setAfterSalesDir(r.path);
    pushLog("info", `售后包目录：${r.path}`);
    setBusy(true);
    try {
      const res = await api.ougaLoadAfterSalesFolder(r.path);
      if (res?.partitions?.length) {
        setPartitions(
          res.partitions.map((p) => ({
            name: p.name,
            file: p.file,
            size: formatSize(p.size),
            bytes: p.size,
          }))
        );
        setSelectedKeys(new Set(res.partitions.filter((p) => p.selected).map((p) => p.name)));
        pushLog("success", `已解析售后包 ${res.partitions.length} 个分区`);
      } else {
        pushLog("warn", "售后包解析未识别到分区");
      }
    } catch (e) {
      pushLog("error", `售后包加载失败：${(e as Error).message}`);
    } finally {
      setBusy(false);
    }
  };

  const pickPayload = async () => {
    const r = await api.filePick("选择 Payload.bin 或全量包 Zip", "Payload/Zip (*.bin;*.zip)|*.bin;*.zip|所有文件 (*.*)|*.*");
    if (r?.path) {
      setPayloadFile(r.path);
      pushLog("info", `刷写文件：${r.path}`);
    }
  };

  const unpackPayload = async () => {
    if (!payloadFile) {
      pushLog("error", "请先选择 Payload.bin 文件或全量包 Zip");
      return;
    }
    session.release();
    setBusy(true);
    setProgress(0);
    pushLog("info", `开始解包 ${payloadFile.split(/[\\/]/).pop()}（方案：${scheme}）...`);
    try {
      const r = await api.ougaUnpackPayload({ payload: payloadFile, scheme });
      if (!r?.ok) {
        pushLog("error", r?.error || "解包失败");
        setBusy(false);
      } else {
        pushLog("info", "解包任务已提交，等待后台完成...");
        watchOuga(r.operationId);
      }
    } catch (e) {
      pushLog("error", `解包失败：${(e as Error).message}`);
      setBusy(false);
    }
  };

  const handleSelectionChange = (keys: Selection) => setSelectedKeys(keys);

  const selectedRows = useMemo(() => {
    const names = selectedKeys === "all"
      ? new Set(partitions.map((p) => p.name))
      : new Set([...selectedKeys].map(String));
    return partitions.filter((p) => names.has(p.name));
  }, [partitions, selectedKeys]);

  const selectedBytes = useMemo(
    () => selectedRows.reduce((sum, p) => sum + p.bytes, 0),
    [selectedRows]
  );

  const selectionRequiresBinding = useMemo(
    () => ougaRequiresProductBinding(selectedRows.map((p) => p.name)),
    [selectedRows]
  );

  const filtered = useMemo(
    () => partitions.filter((p) => p.name.toLowerCase().includes(search.toLowerCase())),
    [partitions, search]
  );

  const currentDir = packageMode === "aftersales" ? afterSalesDir : imageDir;

  const startFlash = async () => {
    if (partitions.length === 0) {
      pushLog("error", "分区表为空，请先加载分区镜像后再开始线刷");
      return;
    }
    if (selectedRows.length === 0) {
      pushLog("error", "分区表中没有已勾选的镜像文件，请先勾选需要刷写的分区");
      return;
    }
    if (!currentDir.trim()) {
      pushLog("error", packageMode === "aftersales" ? "请先选择售后散包文件夹" : "请先选择解包完成的镜像文件夹");
      return;
    }
    const valid = selectedRows.filter((p) => p.file && !p.file.includes("(缺失)"));
    if (valid.length === 0) {
      pushLog("error", "已勾选分区均无有效镜像文件，请重新选择镜像文件夹");
      return;
    }
    if (selectedRows.length > valid.length) {
      const missing = selectedRows
        .filter((p) => !p.file || p.file.includes("(缺失)"))
        .map((p) => p.name)
        .join("、");
      pushLog("warn", `已跳过无有效镜像的分区：${missing}`);
    }
    const partitionNames = valid.map((p) => p.name);
    const requiresBinding = ougaRequiresProductBinding(partitionNames);
    const productCode = expectedProduct.trim();
    if (requiresBinding) {
      if (!productCode) {
        pushLog(
          "error",
          "所选包含引导链或系统镜像（boot/init_boot/vendor_boot/dtbo/vbmeta/super，以及 abl/xbl/tz 等），必须填写机型代号（expectedProduct），已阻断提交"
        );
        return;
      }
      if (!isValidExpectedProduct(productCode)) {
        pushLog("error", `机型代号格式非法：仅允许字母、数字、下划线、短横线，长度 1-64（当前：${productCode}）`);
        return;
      }
    }
    const mode = packageMode === "full" ? flashMode : "Normal";
    const modeLabel =
      packageMode === "full"
        ? FULL_MODES.find((m) => m.value === flashMode)?.title ?? flashMode
        : aftersalesMode === "fb"
          ? "FB 模式"
          : aftersalesMode === "fbd"
            ? "FBD 模式"
            : "自动救砖";
    pushLog(
      "info",
      `线刷模式：${modeLabel}${clearData ? " · 清除数据" : ""}${autoReboot ? " · 自动重启" : ""}`
    );
    setConfirmState({
      title: "开始欧加线刷",
      description:
        `将向设备线刷 ${valid.length} 个分区镜像（${modeLabel}${clearData ? "，且会清除数据" : ""}）。\n\n` +
        `⚠️ 线刷覆盖关键分区，固件与机型不匹配可能导致设备无法开机；\n` +
        `刷写过程中请勿断开数据线/断电。`,
      confirmText: "OUGA-FLASH",
      confirmLabel: "开始线刷",
      action: () =>
        (async () => {
          session.release();
          setBusy(true);
          setProgress(0);
          try {
            const r = await api.ougaFlashStart({
              mode,
              dir: currentDir,
              clearData,
              autoReboot,
              partitionTableValidation: packageMode === "full" && validation,
              fbdMode: packageMode === "aftersales" && aftersalesMode !== "fb",
              autoBrickRecovery: packageMode === "aftersales" && aftersalesMode === "brick",
              aftersalesMode: packageMode === "aftersales" ? aftersalesMode : undefined,
              abTargetSlot: packageMode === "full" && flashMode === "Ab" ? abSlot : undefined,
              expectedProduct: requiresBinding ? productCode : undefined,
              partitions: valid.map((p) => ({ name: p.name, file: p.file })),
              confirm: "OUGA-FLASH",
            });
            if (!r?.ok) {
              pushLog("error", r?.error || "线刷启动失败");
              setBusy(false);
            } else {
              pushLog("info", "线刷任务已提交，等待后台完成...");
              watchOuga(r.operationId);
            }
          } catch (e) {
            pushLog("error", `线刷失败：${(e as Error).message}`);
            setBusy(false);
          }
        })(),
    });
  };

  const step = partitions.length === 0 ? (currentDir ? 2 : 1) : selectedRows.length === 0 ? 2 : 3;

  return (
    <div className="mx-auto flex min-h-full max-w-[1400px] flex-col px-6 py-6">
      <div className="mb-4 flex flex-wrap items-start justify-between gap-3">
        <div className="min-w-0">
          <h1 className="page-title">欧加线刷</h1>
          <p className="page-subtitle">一加 / 真我 / OPPO 售后包线刷 · 选包、核对分区、设置方式三步完成</p>
        </div>
        <div className="flex flex-wrap items-center gap-2">
          <Chip color={fbSerial ? "success" : "default"} variant="soft" size="md">
            Fastboot：{fbSerial ?? "未检测到"}
          </Chip>
          <Button variant="outline" size="md" onPress={detectDevice} isDisabled={busy}>
            <RefreshCw size={15} />
            检测设备
          </Button>
          {busy ? (
            <Button variant="danger" size="md" onPress={() => void requestOugaCancel()}>
              <StopCircle size={15} />
              取消任务
            </Button>
          ) : null}
        </div>
      </div>

      <div className="mb-3 grid grid-cols-1 gap-2 sm:grid-cols-3">
        <Step
          index="01"
          title="选择刷写包"
          hint={packageMode === "full" ? "全量包 / Payload" : "售后散包目录"}
          state={step > 1 ? "done" : "active"}
        />
        <Step
          index="02"
          title="核对分区"
          hint={partitions.length ? `已加载 ${partitions.length} 个分区` : "加载镜像后勾选刷写项"}
          state={step > 2 ? "done" : step === 2 ? "active" : "idle"}
        />
        <Step
          index="03"
          title="设置并开始"
          hint={`已选 ${selectedRows.length} 项 · ${formatSize(selectedBytes)}`}
          state={step === 3 ? "active" : "idle"}
        />
      </div>

      <Card className="min-w-0">
        <Card.Header className="flex flex-wrap items-start justify-between gap-3">
          <div>
            <h2 className="card__title flex items-center gap-2 text-[15px]">
              <span className="grid h-6 w-6 place-items-center rounded-lg bg-accent/10 text-[11px] font-semibold text-accent">01</span>
              选择刷写包
            </h2>
            <Card.Description>先确定包类型，再选择云解包或本地镜像目录</Card.Description>
          </div>
          <CheckboxOption isSelected={validation} onChange={setValidation} className="text-[12px] text-foreground/60">
            校验镜像完整
          </CheckboxOption>
        </Card.Header>
        <Card.Content className="flex flex-col gap-3">
          <div className="grid gap-2 sm:grid-cols-2">
            {[
              {
                id: "full" as const,
                title: "全量包模式",
                desc: "从 Payload.bin / 全量包 ZIP 提取镜像",
                icon: Package,
              },
              {
                id: "aftersales" as const,
                title: "售后包模式",
                desc: "直接读取售后散包目录中的镜像",
                icon: FolderOpen,
              },
            ].map((item) => {
              const Icon = item.icon;
              const active = packageMode === item.id;
              return (
                <button
                  key={item.id}
                  type="button"
                  aria-pressed={active}
                  onClick={() => changePackageMode(item.id)}
                  className={`flex min-w-0 items-start gap-3 rounded-xl border px-3.5 py-3 text-left transition ${
                    active
                      ? "border-accent/45 bg-accent/[0.06] shadow-[0_0_0_1px_var(--accent-soft)]"
                      : "border-foreground/10 bg-surface hover:border-accent/25 hover:bg-accent/[0.02]"
                  }`}
                >
                  <span
                    className={`grid h-9 w-9 shrink-0 place-items-center rounded-lg ${
                      active ? "bg-accent text-white" : "bg-foreground/5 text-foreground/50"
                    }`}
                  >
                    <Icon size={17} />
                  </span>
                  <span className="min-w-0">
                    <span className="block text-[13px] font-semibold text-foreground/85">{item.title}</span>
                    <span className="mt-0.5 block text-[11.5px] leading-relaxed text-foreground/50">{item.desc}</span>
                  </span>
                </button>
              );
            })}
          </div>

          <div className="grid gap-3 lg:grid-cols-[minmax(0,1.05fr)_minmax(0,0.95fr)]">
            <div className="min-w-0 rounded-xl border border-foreground/10 bg-foreground/[0.015] p-3">
              <div className="flex items-center gap-2">
                <CloudDownload size={15} className="text-accent" />
                <span className="text-[13px] font-semibold">快捷云提取</span>
                <span className="text-[11.5px] text-foreground/40">URL 或本地 Payload</span>
              </div>
              <TextField value={binUrl} onChange={setBinUrl} className="mt-2.5 w-full">
                <Input placeholder="全量包链接或 Payload.bin 路径..." />
              </TextField>
              <div className="mt-2 flex min-w-0 gap-2">
                <Select
                  value={scheme}
                  onChange={(k) => setScheme(String(k ?? EXTRACT_SCHEMES[0]))}
                  aria-label="提取方案"
                  className="min-w-0 flex-1"
                >
                  <Select.Trigger>
                    <Select.Value />
                  </Select.Trigger>
                  <Select.Popover>
                    <ListBox>
                      {EXTRACT_SCHEMES.map((s) => (
                        <ListBox.Item key={s} id={s}>
                          {s}
                        </ListBox.Item>
                      ))}
                    </ListBox>
                  </Select.Popover>
                </Select>
                <Button
                  variant="secondary"
                  size="sm"
                  className="shrink-0"
                  onPress={extractPartition}
                  isDisabled={busy || !binUrl.trim()}
                >
                  <CloudDownload size={14} />
                  提取分区
                </Button>
              </div>
              <div className="mt-2.5 flex flex-col gap-1 rounded-lg border border-dashed border-foreground/10 bg-surface px-2.5 py-2 text-[11px] leading-relaxed text-foreground/45">
                <span className="flex items-center gap-1.5">
                  <CircleAlert size={12} className="shrink-0" />
                  支持直链、123 云盘/百度网盘解析链接与本地 Payload 路径。
                </span>
                <span>提取完成后会自动载入下方分区表，无需再次手动加载。</span>
              </div>
            </div>

            <div className="min-w-0 rounded-xl border border-foreground/10 bg-foreground/[0.015] p-3">
              <div className="flex items-center gap-2">
                <FolderOpen size={15} className="text-accent" />
                <span className="text-[13px] font-semibold">{packageMode === "full" ? "本地镜像" : "售后散包"}</span>
                <span className="text-[11.5px] text-foreground/40">
                  {packageMode === "full" ? "解包完成后加载" : "含 IMAGES / RADIO"}
                </span>
              </div>
              {packageMode === "full" ? (
                <div className="mt-2.5 flex flex-col gap-3">
                  <PathPicker
                    label="Payload / 全量包"
                    value={payloadFile}
                    placeholder="Payload.bin 或全量包 ZIP..."
                    buttonLabel="选择"
                    onPick={pickPayload}
                  />
                  <div className="flex flex-wrap gap-2">
                    <Button variant="secondary" size="sm" onPress={unpackPayload} isDisabled={busy || !payloadFile}>
                      <Wrench size={13} />
                      解包 Payload
                    </Button>
                    <span className="self-center text-[11.5px] text-foreground/40">解包完成后自动载入分区表</span>
                  </div>
                  <PathPicker
                    label="解包后的镜像文件夹"
                    value={imageDir}
                    placeholder="解包好的镜像文件夹..."
                    onPick={pickImageDir}
                    disabled={busy}
                  />
                </div>
              ) : (
                <div className="mt-2.5">
                  <PathPicker
                    label="售后散包文件夹"
                    value={afterSalesDir}
                    placeholder="选择包含 IMAGES / RADIO 的散包文件夹..."
                    onPick={pickAfterSalesDir}
                    disabled={busy}
                  />
                  <p className="mt-2 text-[11.5px] leading-relaxed text-foreground/45">
                    会自动识别分区子目录；若包内存在 super_def*.json，刷写前会先预合并 Super。
                  </p>
                </div>
              )}
            </div>
          </div>
        </Card.Content>
      </Card>

      <Card className="mt-3 min-w-0">
        <Card.Header className="flex flex-wrap items-center justify-between gap-3">
          <div className="min-w-0">
            <h2 className="card__title flex items-center gap-2 text-[15px]">
              <span className="grid h-6 w-6 place-items-center rounded-lg bg-accent/10 text-[11px] font-semibold text-accent">02</span>
              核对刷写分区
            </h2>
            <Card.Description>只刷勾选项；镜像文件必须位于当前包目录内</Card.Description>
          </div>
          <div className="flex flex-wrap items-center gap-2">
            {partitions.length > 0 ? (
              <Chip variant="soft" size="sm" color="accent">
                已选 {selectedRows.length}/{partitions.length}
              </Chip>
            ) : null}
            <div className="relative w-52 max-w-full">
              <Search size={14} className="pointer-events-none absolute left-2.5 top-1/2 z-10 -translate-y-1/2 text-foreground/40" />
              <TextField value={search} onChange={setSearch} className="h-8 w-full" aria-label="搜索分区名称">
                <Input placeholder="搜索分区名称" className="h-8 pl-8" />
              </TextField>
            </div>
          </div>
        </Card.Header>
        <Card.Content className={partitions.length ? "p-0" : "min-h-[210px] p-0"}>
          {filtered.length === 0 ? (
            <PageEmpty
              icon={<HardDrive size={22} />}
              title={partitions.length === 0 ? "未加载分区" : "无匹配分区"}
              hint={
                partitions.length === 0
                  ? packageMode === "full"
                    ? "先在上方选择解包完成的镜像文件夹，或解包 Payload"
                    : "先在上方选择售后散包文件夹"
                  : "换个关键词试试"
              }
              action={
                partitions.length === 0 ? (
                  <Button
                    variant="secondary"
                    size="sm"
                    onPress={packageMode === "full" ? pickImageDir : pickAfterSalesDir}
                    isDisabled={busy}
                  >
                    <FolderOpen size={14} />
                    {packageMode === "full" ? "选择镜像文件夹" : "选择售后散包"}
                  </Button>
                ) : undefined
              }
            />
          ) : (
            <Table>
              <Table.ScrollContainer>
                <Table.Content
                  aria-label="刷写分区表"
                  className="text-[12.5px]"
                  selectionMode="multiple"
                  selectedKeys={selectedKeys}
                  onSelectionChange={handleSelectionChange}
                >
                  <Table.Header>
                    <Table.Column className="w-10 pe-0">
                      <SelectionCheckbox label="全选" />
                    </Table.Column>
                    <Table.Column isRowHeader>分区名称</Table.Column>
                    <Table.Column>大小</Table.Column>
                    <Table.Column>镜像文件</Table.Column>
                  </Table.Header>
                  <Table.Body>
                    {filtered.map((p) => (
                      <Table.Row key={p.name} id={p.name}>
                        <Table.Cell className="pe-0">
                          <SelectionCheckbox label={`选择 ${p.name}`} variant="secondary" />
                        </Table.Cell>
                        <Table.Cell className="font-medium">{p.name}</Table.Cell>
                        <Table.Cell className="whitespace-nowrap text-foreground/60">{p.size}</Table.Cell>
                        <Table.Cell className="max-w-56 truncate text-foreground/60">
                          <span title={p.file}>{p.file || "-"}</span>
                        </Table.Cell>
                      </Table.Row>
                    ))}
                  </Table.Body>
                </Table.Content>
              </Table.ScrollContainer>
            </Table>
          )}
        </Card.Content>
        {partitions.length > 0 ? (
          <Card.Footer className="flex flex-wrap items-center justify-between gap-2 border-t border-foreground/10">
            <span className="text-[12px] text-foreground/50">
              合计 {selectedRows.length} 个分区 · {formatSize(selectedBytes)}
            </span>
            <Button
              variant="ghost"
              size="sm"
              onPress={() => setSelectedKeys(new Set())}
              isDisabled={busy || selectedRows.length === 0}
            >
              清空勾选
            </Button>
          </Card.Footer>
        ) : null}
      </Card>

      <Card className="mt-3 min-w-0">
        <Card.Header className="flex flex-wrap items-start justify-between gap-3">
          <div>
            <h2 className="card__title flex items-center gap-2 text-[15px]">
              <span className="grid h-6 w-6 place-items-center rounded-lg bg-accent/10 text-[11px] font-semibold text-accent">03</span>
              设置并开始
            </h2>
            <Card.Description>刷写模式为单选项；破坏性操作会在提交前再次确认</Card.Description>
          </div>
          <Chip variant="soft" size="sm" color={fbSerial ? "success" : "warning"}>
            {fbSerial ? "设备已就绪" : "请先检测设备"}
          </Chip>
        </Card.Header>
        <Card.Content className="flex flex-col gap-4">
          {packageMode === "full" ? (
            <div>
              <Label>刷写模式</Label>
              <div role="radiogroup" aria-label="刷写模式" className="mt-1.5 grid gap-2 sm:grid-cols-2">
                {FULL_MODES.map((mode) => {
                  const Icon = mode.icon;
                  const active = flashMode === mode.value;
                  return (
                    <button
                      key={mode.value}
                      type="button"
                      role="radio"
                      aria-checked={active}
                      onClick={() => setFlashMode(mode.value)}
                      className={`flex min-w-0 items-start gap-2.5 rounded-xl border px-3 py-2.5 text-left transition ${
                        active
                          ? "border-accent/45 bg-accent/[0.06]"
                          : "border-foreground/10 bg-surface hover:border-accent/25"
                      }`}
                    >
                      <span
                        className={`mt-0.5 grid h-7 w-7 shrink-0 place-items-center rounded-lg ${
                          active ? "bg-accent text-white" : "bg-foreground/5 text-foreground/50"
                        }`}
                      >
                        <Icon size={14} />
                      </span>
                      <span className="min-w-0">
                        <span className="block text-[12.5px] font-semibold text-foreground/85">{mode.title}</span>
                        <span className="mt-0.5 block text-[11.5px] leading-relaxed text-foreground/50">{mode.desc}</span>
                      </span>
                    </button>
                  );
                })}
              </div>
            </div>
          ) : (
            <div>
              <Label>售后包模式</Label>
              <div role="radiogroup" aria-label="售后包模式" className="mt-1.5 grid gap-2 sm:grid-cols-3">
                {[
                  { value: "fb" as const, title: "FB 模式", desc: "留在 Bootloader 直刷" },
                  { value: "fbd" as const, title: "FBD 模式", desc: "重启到 FastbootD 后刷入" },
                  { value: "brick" as const, title: "自动救砖", desc: "云包下载、解包、刷入全流程" },
                ].map((mode) => {
                  const active = aftersalesMode === mode.value;
                  return (
                    <button
                      key={mode.value}
                      type="button"
                      role="radio"
                      aria-checked={active}
                      onClick={() => setAftersalesMode(mode.value)}
                      className={`rounded-xl border px-3 py-2.5 text-left transition ${
                        active
                          ? "border-accent/45 bg-accent/[0.06]"
                          : "border-foreground/10 bg-surface hover:border-accent/25"
                      }`}
                    >
                      <span className="block text-[12.5px] font-semibold text-foreground/85">{mode.title}</span>
                      <span className="mt-0.5 block text-[11.5px] text-foreground/50">{mode.desc}</span>
                    </button>
                  );
                })}
              </div>
            </div>
          )}

          <div className="grid gap-3 lg:grid-cols-[minmax(0,1fr)_minmax(0,1fr)]">
            <div className="rounded-xl border border-foreground/10 bg-foreground/[0.015] p-3">
              <Label>刷写后处理</Label>
              <div className="mt-2 flex flex-wrap gap-x-5 gap-y-2">
                <CheckboxOption isSelected={clearData} onChange={setClearData} className="text-[12.5px] text-foreground/70">
                  清除数据
                </CheckboxOption>
                <CheckboxOption isSelected={autoReboot} onChange={setAutoReboot} className="text-[12.5px] text-foreground/70">
                  自动重启
                </CheckboxOption>
              </div>
              {clearData ? (
                <p className="mt-2 flex items-start gap-1.5 text-[11.5px] leading-relaxed text-warning">
                  <CircleAlert size={13} className="mt-0.5 shrink-0" />
                  将擦除 userdata / metadata / frp，请先备份。
                </p>
              ) : null}
            </div>

            <div className="rounded-xl border border-foreground/10 bg-foreground/[0.015] p-3">
              <Label>机型绑定</Label>
              <TextField value={expectedProduct} onChange={setExpectedProduct} className="mt-2 w-full">
                <Input placeholder={selectionRequiresBinding ? "本次选择必须填写机型代号" : "数据分区包可留空"} />
              </TextField>
              <p className="mt-2 text-[11.5px] leading-relaxed text-foreground/45">
                {selectionRequiresBinding
                  ? "所选包含引导/系统分区，必须与设备 fastboot getvar product 一致。"
                  : "含 boot/vbmeta/super 或 abl/xbl/bootloader 等引导/系统分区时必填，纯用户数据分区包可留空。"}
              </p>
            </div>
          </div>

          {packageMode === "full" && flashMode === "Ab" ? (
            <div className="flex flex-wrap items-center gap-3 rounded-xl border border-accent/20 bg-accent/[0.04] px-3 py-2.5">
              <span className="text-[12.5px] font-medium text-foreground/75">AB 通刷完成后激活槽位</span>
              <div role="radiogroup" aria-label="目标活动槽位" className="flex gap-1.5">
                {(["a", "b"] as const).map((s) => (
                  <button
                    key={s}
                    type="button"
                    role="radio"
                    aria-checked={abSlot === s}
                    onClick={() => setAbSlot(s)}
                    className={`rounded-lg border px-3 py-1 text-[12px] font-semibold transition ${
                      abSlot === s
                        ? "border-accent bg-accent text-white"
                        : "border-foreground/15 bg-surface text-foreground/60"
                    }`}
                  >
                    {s.toUpperCase()} 槽
                  </button>
                ))}
              </div>
              <span className="text-[11.5px] text-foreground/45">两槽都会写入同一镜像，仅活动槽不同。</span>
            </div>
          ) : null}

          <div className="flex flex-col gap-2 border-t border-foreground/10 pt-3">
            <div className="flex flex-wrap items-center justify-between gap-2">
              <span className="text-[12px] text-foreground/50">
                {selectedRows.length > 0
                  ? `准备写入 ${selectedRows.length} 个分区 · ${formatSize(selectedBytes)}`
                  : "尚未勾选分区"}
              </span>
              {!fbSerial ? (
                <span className="flex items-center gap-1.5 text-[12px] text-warning">
                  <CircleAlert size={13} />
                  先点击右上方「检测设备」
                </span>
              ) : null}
            </div>
            <Button
              variant="primary"
              size="md"
              fullWidth
              onPress={startFlash}
              isPending={busy}
              isDisabled={busy || selectedRows.length === 0 || !fbSerial}
            >
              {({ isPending }) => (
                <>
                  {isPending ? <Spinner color="current" size="sm" /> : <Upload size={16} />}
                  {isPending ? "线刷中…" : "开始线刷"}
                </>
              )}
            </Button>
            {busy || progress > 0 ? (
              <ProgressBar value={progress} color={progress >= 100 ? "success" : "accent"} size="sm" />
            ) : null}
          </div>
        </Card.Content>
      </Card>

      <Card className="mt-3 min-w-0">
        <Card.Header>
          <h2 className="card__title flex items-center gap-2 text-[15px]">
            <Wrench size={16} className="text-accent" /> 维护与修复
          </h2>
          <Card.Description>与线刷同一套环境；独立工具放在对应页面，避免重复入口</Card.Description>
        </Card.Header>
        <Card.Content className="grid gap-2 sm:grid-cols-3">
          {[
            {
              title: "修复 FastbootD",
              desc: "用同版本全量包修复 FBD 引导",
              icon: Wrench,
              page: "ouga-tools",
            },
            {
              title: "ARB 熔断检测",
              desc: "读取设备或 xbl_config，只读",
              icon: ShieldCheck,
              page: "ouga-tools",
            },
            {
              title: "Super 真死修复",
              desc: "云端售后包生成空 Super 并刷入",
              icon: HardDrive,
              page: "repair",
            },
          ].map((item) => {
            const Icon = item.icon;
            return (
              <button
                key={item.title}
                type="button"
                onClick={() => {
                  window.location.hash = "/" + item.page;
                }}
                className="group flex min-w-0 items-center gap-2.5 rounded-xl border border-foreground/10 bg-surface px-3 py-2.5 text-left transition hover:border-accent/30 hover:bg-accent/[0.03]"
              >
                <span className="grid h-8 w-8 shrink-0 place-items-center rounded-lg bg-accent/10 text-accent">
                  <Icon size={15} />
                </span>
                <span className="min-w-0 flex-1">
                  <span className="block text-[12.5px] font-medium text-foreground/80">{item.title}</span>
                  <span className="mt-0.5 block truncate text-[11.5px] text-foreground/45">{item.desc}</span>
                </span>
                <ArrowRight size={13} className="shrink-0 text-foreground/25 transition group-hover:text-accent" />
              </button>
            );
          })}
        </Card.Content>
      </Card>

      <div className="mt-3 flex shrink-0 flex-col rounded-2xl border border-foreground/10 bg-foreground/[0.03]">
        <div className="flex items-center gap-3 border-b border-foreground/10 px-4 py-2">
          <FileText size={15} className="text-accent" />
          <span className="text-[13px] font-medium">日志</span>
          <div className="flex-1 px-2">
            {busy || progress > 0 ? (
              <ProgressBar value={progress} color={progress >= 100 ? "success" : "accent"} size="md" />
            ) : null}
          </div>
          <span className="text-[12px] font-medium text-foreground/55">
            {busy ? "执行中" : progress >= 100 ? "完成" : "待机"}
          </span>
          <Tooltip delay={0}>
            <Button variant="ghost" size="sm" isIconOnly onPress={() => setLogs([])} aria-label="清空日志">
              <Trash2 size={14} />
            </Button>
            <Tooltip.Content><p>清空日志</p></Tooltip.Content>
          </Tooltip>
        </div>
        <div ref={logRef} className="mono-log min-h-24 max-h-48 overflow-y-auto p-3 text-[11.5px] leading-relaxed">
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
