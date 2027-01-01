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
import { userMessage } from "../lib/userMessage";
import { startDoneWatchdog, DoneBuffer, OPERATION } from "../lib/awaitDone";
import { LongTaskSession } from "../lib/longTaskSession";
import { ougaRequiresProductBinding, isValidExpectedProduct } from "../lib/ougaProductBinding";
import ConfirmDialog, { ConfirmSpec } from "../components/ConfirmDialog";
import { useI18n, type I18nKey } from "../i18n";
import { useLogLines, type LogLine } from "../lib/useLogLines";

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

// Raw scheme identifiers are backend contract values sent to ogaExtractPartition;
// keep them verbatim and localize only the display labels below.
const EXTRACT_SCHEMES = [
  "boot",
  "init_boot",
  "高通修复FastbootD关键分区", // i18n-ignore: backend scheme identifier
  "联发科修复FastbootD关键分区", // i18n-ignore: backend scheme identifier
  "云解包方案-从云端提取线刷文件", // i18n-ignore: backend scheme identifier
];

const SCHEME_LABELS: Record<string, I18nKey> = {
  "高通修复FastbootD关键分区": "ougaFlash.scheme.snapdragon", // i18n-ignore: backend scheme identifier key
  "联发科修复FastbootD关键分区": "ougaFlash.scheme.mediatek", // i18n-ignore: backend scheme identifier key
  "云解包方案-从云端提取线刷文件": "ougaFlash.scheme.cloud", // i18n-ignore: backend scheme identifier key
};

const FULL_MODES: {
  value: FlashMode;
  titleKey: I18nKey;
  descKey: I18nKey;
  icon: typeof Layers;
}[] = [
  {
    value: "Normal",
    titleKey: "ougaFlash.mode.normal.title",
    descKey: "ougaFlash.mode.normal.desc",
    icon: Upload,
  },
  {
    value: "Force",
    titleKey: "ougaFlash.mode.force.title",
    descKey: "ougaFlash.mode.force.desc",
    icon: Wrench,
  },
  {
    value: "PureFastbootd",
    titleKey: "ougaFlash.mode.fbd.title",
    descKey: "ougaFlash.mode.fbd.desc",
    icon: Layers,
  },
  {
    value: "Ab",
    titleKey: "ougaFlash.mode.ab.title",
    descKey: "ougaFlash.mode.ab.desc",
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
  buttonLabel,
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
  const { t } = useI18n();
  return (
    <div className="min-w-0">
      <Label>{label}</Label>
      <div className="mt-1.5 flex min-w-0 gap-2">
        <TextField value={value} onChange={() => undefined} isReadOnly className="min-w-0 flex-1">
          <Input placeholder={placeholder} />
        </TextField>
        <Button variant="secondary" size="sm" className="shrink-0" onPress={onPick} isDisabled={disabled}>
          <FolderOpen size={14} />
          {buttonLabel ?? t("ougaFlash.button.browse")}
        </Button>
      </div>
    </div>
  );
}

export default function OugaFlash() {
  const { t } = useI18n();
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
  // Cloud extraction has its own stop control inside the card: the page-level
  // cancel button sits in the header and is easy to miss once the user scrolls
  // down to the extraction card.
  const [extracting, setExtracting] = useState(false);
  const [stopPending, setStopPending] = useState(false);
  const [confirmState, setConfirmState] = useState<ConfirmSpec | null>(null);
  const [progress, setProgress] = useState(0);
  const [fbSerial, setFbSerial] = useState<string | null>(null);
  const { logs, pushLog, clearLogs } = useLogLines();
  const logRef = useRef<HTMLDivElement>(null);
  const session = useMemo(() => new LongTaskSession(), []);
  const ougaDoneBufferRef = useRef<DoneBuffer<OugaDoneEvent>>(new DoneBuffer());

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
          pushLog("success", t("ougaFlash.log.loadedPartitions", { count: res.partitions.length }));
        } else {
          setPartitions([]);
          setSelectedKeys(new Set());
          pushLog("warn", t("ougaFlash.warn.noImages"));
        }
      } catch (e) {
        setPartitions([]);
        setSelectedKeys(new Set());
        pushLog("error", t("ougaFlash.error.imageDirLoadFailed", { error: userMessage((e as Error).message) }));
      } finally {
        setBusy(false);
      }
    },
    [pushLog, t]
  );

  const applyOugaDone = useCallback(
    (d: OugaDoneEvent) => {
      session.release();
      setBusy(false);
      setExtracting(false);
      setStopPending(false);
      if (d.ok) {
        setProgress(100);
        pushLog("success", t("ougaFlash.log.done"));
        if (d.imagesDir) {
          setExpectedProduct("");
          setImageDir(d.imagesDir);
          void loadImageFolder(d.imagesDir);
        }
      } else {
        pushLog("error", userMessage(d.error) || t("ougaFlash.error.failed"));
      }
    },
    [loadImageFolder, pushLog, session, t]
  );

  const armCancelFallback = useCallback(() => {
    session.armCancelFallback(60_000, () => {
      session.release();
      setBusy(false);
      setExtracting(false);
      setStopPending(false);
      pushLog("warn", t("ougaFlash.warn.cancelUnknown"));
    });
  }, [pushLog, session, t]);

  const requestOugaCancel = useCallback(async (): Promise<boolean> => {
    try {
      const r = await api.ougaCancel();
      if (r?.ok) {
        session.acceptCancel();
        setStopPending(true);
        pushLog("warn", t("ougaFlash.info.cancelRequested"));
        armCancelFallback();
        return true;
      }
    } catch {
      /* Fall through to the unknown-status message below. */
    }
    session.rejectCancel();
    setBusy(false);
    setExtracting(false);
    setStopPending(false);
    pushLog("warn", t("ougaFlash.warn.cancelUnknown"));
    return false;
  }, [armCancelFallback, pushLog, session, t]);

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
        pushLog("error", t("ougaFlash.error.noOpId"));
        setBusy(false);
        setExtracting(false);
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
    [applyOugaDone, armWatchdog, pushLog, session, t]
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
    pushLog("info", t("ougaFlash.log.detecting"));
    try {
      const r = await api.ougaDetect();
      if (r?.serials?.length) {
        setFbSerial(r.serials[0]);
        pushLog("success", t("ougaFlash.log.fbConnected", { serial: r.serials[0] }));
      } else {
        setFbSerial(null);
        pushLog("warn", t("ougaFlash.warn.noFb"));
      }
    } catch (e) {
      setFbSerial(null);
      pushLog("error", t("ougaFlash.error.detectFailed", { error: userMessage((e as Error).message) }));
    }
  };

  const resetPartitions = () => {
    setPartitions([]);
    setSelectedKeys(new Set());
    setProgress(0);
    setExpectedProduct("");
  };

  const changePackageMode = (mode: PackageMode) => {
    if (mode === packageMode) return;
    setPackageMode(mode);
    resetPartitions();
    setFlashMode("Normal");
  };

  const pickImageDir = async () => {
    const r = await api.folderPick(t("ougaFlash.pick.imageDir"));
    if (!r?.path) return;
    resetPartitions();
    setImageDir(r.path);
    pushLog("info", t("ougaFlash.log.imageDir"));
    await loadImageFolder(r.path);
  };

  const extractPartition = async () => {
    const src = binUrl.trim();
    if (!src) {
      pushLog("warn", t("ougaFlash.warn.pickSource"));
      return;
    }
    session.release();
    setBusy(true);
    setProgress(0);
    setExtracting(true);
    setStopPending(false);
    try {
      pushLog("info", t("ougaFlash.log.cloudExtractStart", { scheme }));
      const r = await api.ougaExtractPartition({ source: src, scheme });
      if (!r.ok) {
        pushLog("error", userMessage(r.error) || t("ougaFlash.error.extractSubmitFailed"));
        setBusy(false);
        setExtracting(false);
      } else {
        pushLog("info", t("ougaFlash.info.extractSubmitted"));
        watchOuga(r.operationId);
      }
    } catch (e) {
      pushLog("error", t("ougaFlash.error.extractFailed", { error: userMessage((e as Error).message) }));
      setBusy(false);
      setExtracting(false);
    }
  };

  const pickAfterSalesDir = async () => {
    const r = await api.folderPick(t("ougaFlash.pick.aftersalesDir"));
    if (!r?.path) return;
    resetPartitions();
    setAfterSalesDir(r.path);
    pushLog("info", t("ougaFlash.log.aftersalesDir"));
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
        pushLog("success", t("ougaFlash.log.aftersalesParsed", { count: res.partitions.length }));
      } else {
        pushLog("warn", t("ougaFlash.warn.aftersalesNoPartitions"));
      }
    } catch (e) {
      pushLog("error", t("ougaFlash.error.aftersalesLoadFailed", { error: userMessage((e as Error).message) }));
    } finally {
      setBusy(false);
    }
  };

  const pickPayload = async () => {
    const r = await api.filePick(t("ougaFlash.pick.payload"), t("ougaFlash.filter.payload"));
    if (r?.path) {
      setPayloadFile(r.path);
      pushLog("info", t("ougaFlash.log.payloadPicked"));
    }
  };

  const unpackPayload = async () => {
    if (!payloadFile) {
      pushLog("error", t("ougaFlash.error.pickPayload"));
      return;
    }
    session.release();
    setBusy(true);
    setProgress(0);
    pushLog(
      "info",
      t("ougaFlash.log.unpackStart", { file: payloadFile.split(/[\\/]/).pop(), scheme })
    );
    try {
      const r = await api.ougaUnpackPayload({ payload: payloadFile, scheme });
      if (!r?.ok) {
        pushLog("error", userMessage(r?.error) || t("ougaFlash.error.unpackFailed"));
        setBusy(false);
      } else {
        pushLog("info", t("ougaFlash.info.unpackSubmitted"));
        watchOuga(r.operationId);
      }
    } catch (e) {
      pushLog("error", t("ougaFlash.error.unpackFailedDetail", { error: userMessage((e as Error).message) }));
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
      pushLog("error", t("ougaFlash.error.emptyTable"));
      return;
    }
    if (selectedRows.length === 0) {
      pushLog("error", t("ougaFlash.error.noSelection"));
      return;
    }
    if (!currentDir.trim()) {
      pushLog(
        "error",
        packageMode === "aftersales"
          ? t("ougaFlash.error.pickAftersalesDir")
          : t("ougaFlash.error.pickImageDir")
      );
      return;
    }
    const valid = selectedRows.filter((p) => p.file && !p.file.includes("(缺失)")); // i18n-ignore: backend missing-image marker string
    if (valid.length === 0) {
      pushLog("error", t("ougaFlash.error.noValidImage"));
      return;
    }
    if (selectedRows.length > valid.length) {
      const missing = selectedRows
        .filter((p) => !p.file || p.file.includes("(缺失)")) // i18n-ignore: backend missing-image marker string
        .map((p) => p.name)
        .join(t("common.listSeparator"));
      pushLog("warn", t("ougaFlash.warn.skippedMissing", { missing }));
    }
    const partitionNames = valid.map((p) => p.name);
    const requiresBinding = ougaRequiresProductBinding(partitionNames);
    const productCode = expectedProduct.trim();
    if (requiresBinding) {
      if (!productCode) {
        pushLog("error", t("ougaFlash.error.bindingRequired"));
        return;
      }
      if (!isValidExpectedProduct(productCode)) {
        pushLog("error", t("ougaFlash.error.bindingInvalid", { code: productCode }));
        return;
      }
    }
    const mode = packageMode === "full" ? flashMode : "Normal";
    const modeLabel =
      packageMode === "full"
        ? (() => {
            const found = FULL_MODES.find((m) => m.value === flashMode);
            return found ? t(found.titleKey) : flashMode;
          })()
        : aftersalesMode === "fb"
          ? t("ougaFlash.aftersales.fb")
          : aftersalesMode === "fbd"
            ? t("ougaFlash.aftersales.fbd")
            : t("ougaFlash.aftersales.brick");
    pushLog(
      "info",
      t("ougaFlash.log.modeLine", { modeLabel }) +
        (clearData ? t("ougaFlash.log.clearDataSuffix") : "") +
        (autoReboot ? t("ougaFlash.log.autoRebootSuffix") : "")
    );
    setConfirmState({
      title: t("ougaFlash.dialog.flashTitle"),
      description: t("ougaFlash.dialog.flashDesc", {
        count: valid.length,
        modeLabel,
        clearSuffix: clearData ? t("ougaFlash.dialog.clearSuffix") : "",
      }),
      confirmText: "OUGA-FLASH",
      confirmLabel: t("ougaFlash.dialog.startLabel"),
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
              pushLog("error", userMessage(r?.error) || t("ougaFlash.error.flashStartFailed"));
              setBusy(false);
            } else {
              pushLog("info", t("ougaFlash.info.flashSubmitted"));
              watchOuga(r.operationId);
            }
          } catch (e) {
            pushLog("error", t("ougaFlash.error.flashFailed", { error: userMessage((e as Error).message) }));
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
          <h1 className="page-title">{t("ougaFlash.title")}</h1>
          <p className="page-subtitle">{t("ougaFlash.subtitle")}</p>
        </div>
        <div className="flex flex-wrap items-center gap-2">
          <Chip color={fbSerial ? "success" : "default"} variant="soft" size="md">
            {fbSerial ? t("ougaFlash.chip.fastboot", { serial: fbSerial }) : t("ougaFlash.chip.fastbootNone")}
          </Chip>
          <Button variant="outline" size="md" onPress={detectDevice} isDisabled={busy}>
            <RefreshCw size={15} />
            {t("ougaFlash.button.detect")}
          </Button>
          {busy ? (
            <Button variant="danger" size="md" onPress={() => void requestOugaCancel()}>
              <StopCircle size={15} />
              {t("ougaFlash.button.cancelTask")}
            </Button>
          ) : null}
        </div>
      </div>

      <div className="mb-3 grid grid-cols-1 gap-2 sm:grid-cols-3">
        <Step
          index="01"
          title={t("ougaFlash.step.pickPackage.title")}
          hint={
            packageMode === "full"
              ? t("ougaFlash.step.pickPackage.hintFull")
              : t("ougaFlash.step.pickPackage.hintAftersales")
          }
          state={step > 1 ? "done" : "active"}
        />
        <Step
          index="02"
          title={t("ougaFlash.step.review.title")}
          hint={
            partitions.length
              ? t("ougaFlash.step.review.hintLoaded", { count: partitions.length })
              : t("ougaFlash.step.review.hintIdle")
          }
          state={step > 2 ? "done" : step === 2 ? "active" : "idle"}
        />
        <Step
          index="03"
          title={t("ougaFlash.step.setup.title")}
          hint={t("ougaFlash.step.setup.hint", { count: selectedRows.length, size: formatSize(selectedBytes) })}
          state={step === 3 ? "active" : "idle"}
        />
      </div>

      <Card className="min-w-0">
        <Card.Header className="flex flex-wrap items-start justify-between gap-3">
          <div>
            <h2 className="card__title flex items-center gap-2 text-[15px]">
              <span className="grid h-6 w-6 place-items-center rounded-lg bg-accent/10 text-[11px] font-semibold text-accent">01</span>
              {t("ougaFlash.card.pick.title")}
            </h2>
            <Card.Description>{t("ougaFlash.card.pick.desc")}</Card.Description>
          </div>
          <CheckboxOption isSelected={validation} onChange={setValidation} className="text-[12px] text-foreground/60">
            {t("ougaFlash.checkbox.validate")}
          </CheckboxOption>
        </Card.Header>
        <Card.Content className="flex flex-col gap-3">
          <div className="grid gap-2 sm:grid-cols-2">
            {[
              {
                id: "full" as const,
                titleKey: "ougaFlash.mode.full.title" as I18nKey,
                descKey: "ougaFlash.mode.full.desc" as I18nKey,
                icon: Package,
              },
              {
                id: "aftersales" as const,
                titleKey: "ougaFlash.mode.aftersales.title" as I18nKey,
                descKey: "ougaFlash.mode.aftersales.desc" as I18nKey,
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
                    <span className="block text-[13px] font-semibold text-foreground/85">{t(item.titleKey)}</span>
                    <span className="mt-0.5 block text-[11.5px] leading-relaxed text-foreground/50">{t(item.descKey)}</span>
                  </span>
                </button>
              );
            })}
          </div>

          <div className="grid gap-3 lg:grid-cols-[minmax(0,1.05fr)_minmax(0,0.95fr)]">
            <div className="min-w-0 rounded-xl border border-foreground/10 bg-foreground/[0.015] p-3">
              <div className="flex items-center gap-2">
                <CloudDownload size={15} className="text-accent" />
                <span className="text-[13px] font-semibold">{t("ougaFlash.cloud.title")}</span>
                <span className="text-[11.5px] text-foreground/40">{t("ougaFlash.cloud.subtitle")}</span>
              </div>
              <TextField value={binUrl} onChange={setBinUrl} className="mt-2.5 w-full">
                <Input placeholder={t("ougaFlash.cloud.placeholder")} />
              </TextField>
              <div className="mt-2 flex min-w-0 gap-2">
                <Select
                  value={scheme}
                  onChange={(k) => setScheme(String(k ?? EXTRACT_SCHEMES[0]))}
                  aria-label={t("ougaFlash.cloud.schemeAria")}
                  className="min-w-0 flex-1"
                >
                  <Select.Trigger>
                    <Select.Value />
                  </Select.Trigger>
                  <Select.Popover>
                    <ListBox>
                      {EXTRACT_SCHEMES.map((s) => (
                        <ListBox.Item key={s} id={s}>
                          {SCHEME_LABELS[s] ? t(SCHEME_LABELS[s]) : s}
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
                  {t("ougaFlash.button.extract")}
                </Button>
              </div>
              {extracting ? (
                <div className="mt-2 flex flex-col gap-1.5 rounded-lg border border-accent/25 bg-accent/[0.04] px-2.5 py-2">
                  <div className="flex items-center justify-between gap-2">
                    <span className="text-[11.5px] text-foreground/60">
                      {stopPending ? t("ougaFlash.cloud.stopping") : t("ougaFlash.cloud.running")}
                    </span>
                    <Button
                      variant="danger"
                      size="sm"
                      className="shrink-0"
                      onPress={() => void requestOugaCancel()}
                      isDisabled={stopPending}
                    >
                      <StopCircle size={13} />
                      {t("ougaFlash.cloud.stop")}
                    </Button>
                  </div>
                  <ProgressBar value={progress} color={progress >= 100 ? "success" : "accent"} size="sm" />
                </div>
              ) : null}
              <div className="mt-2.5 flex flex-col gap-1 rounded-lg border border-dashed border-foreground/10 bg-surface px-2.5 py-2 text-[11px] leading-relaxed text-foreground/45">
                <span className="flex items-center gap-1.5">
                  <CircleAlert size={12} className="shrink-0" />
                  {t("ougaFlash.cloud.hint1")}
                </span>
                <span>{t("ougaFlash.cloud.hint2")}</span>
              </div>
            </div>

            <div className="min-w-0 rounded-xl border border-foreground/10 bg-foreground/[0.015] p-3">
              <div className="flex items-center gap-2">
                <FolderOpen size={15} className="text-accent" />
                <span className="text-[13px] font-semibold">
                  {packageMode === "full"
                    ? t("ougaFlash.local.titleFull")
                    : t("ougaFlash.local.titleAftersales")}
                </span>
                <span className="text-[11.5px] text-foreground/40">
                  {packageMode === "full"
                    ? t("ougaFlash.local.subtitleFull")
                    : t("ougaFlash.local.subtitleAftersales")}
                </span>
              </div>
              {packageMode === "full" ? (
                <div className="mt-2.5 flex flex-col gap-3">
                  <PathPicker
                    label={t("ougaFlash.local.payloadLabel")}
                    value={payloadFile}
                    placeholder={t("ougaFlash.local.payloadPlaceholder")}
                    buttonLabel={t("ougaFlash.button.choose")}
                    onPick={pickPayload}
                  />
                  <div className="flex flex-wrap gap-2">
                    <Button variant="secondary" size="sm" onPress={unpackPayload} isDisabled={busy || !payloadFile}>
                      <Wrench size={13} />
                      {t("ougaFlash.button.unpack")}
                    </Button>
                    <span className="self-center text-[11.5px] text-foreground/40">
                      {t("ougaFlash.local.unpackHint")}
                    </span>
                  </div>
                  <PathPicker
                    label={t("ougaFlash.local.imageDirLabel")}
                    value={imageDir}
                    placeholder={t("ougaFlash.local.imageDirPlaceholder")}
                    onPick={pickImageDir}
                    disabled={busy}
                  />
                </div>
              ) : (
                <div className="mt-2.5">
                  <PathPicker
                    label={t("ougaFlash.local.aftersalesLabel")}
                    value={afterSalesDir}
                    placeholder={t("ougaFlash.local.aftersalesPlaceholder")}
                    onPick={pickAfterSalesDir}
                    disabled={busy}
                  />
                  <p className="mt-2 text-[11.5px] leading-relaxed text-foreground/45">
                    {t("ougaFlash.local.aftersalesHint")}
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
              {t("ougaFlash.card.review.title")}
            </h2>
            <Card.Description>{t("ougaFlash.card.review.desc")}</Card.Description>
          </div>
          <div className="flex flex-wrap items-center gap-2">
            {partitions.length > 0 ? (
              <Chip variant="soft" size="sm" color="accent">
                {t("ougaFlash.chip.selected", { count: selectedRows.length, total: partitions.length })}
              </Chip>
            ) : null}
            <div className="relative w-52 max-w-full">
              <Search size={14} className="pointer-events-none absolute left-2.5 top-1/2 z-10 -translate-y-1/2 text-foreground/40" />
              <TextField value={search} onChange={setSearch} className="h-8 w-full" aria-label={t("ougaFlash.search.aria")}>
                <Input placeholder={t("ougaFlash.search.placeholder")} className="h-8 pl-8" />
              </TextField>
            </div>
          </div>
        </Card.Header>
        <Card.Content className={partitions.length ? "p-0" : "min-h-[210px] p-0"}>
          {filtered.length === 0 ? (
            <PageEmpty
              icon={<HardDrive size={22} />}
              title={partitions.length === 0 ? t("ougaFlash.empty.noPartitions") : t("ougaFlash.empty.noMatch")}
              hint={
                partitions.length === 0
                  ? packageMode === "full"
                    ? t("ougaFlash.empty.hintFull")
                    : t("ougaFlash.empty.hintAftersales")
                  : t("ougaFlash.empty.hintNoMatch")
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
                    {packageMode === "full"
                      ? t("ougaFlash.button.pickImageDir")
                      : t("ougaFlash.button.pickAftersales")}
                  </Button>
                ) : undefined
              }
            />
          ) : (
            <Table>
              <Table.ScrollContainer>
                <Table.Content
                  aria-label={t("ougaFlash.table.aria")}
                  className="text-[12.5px]"
                  selectionMode="multiple"
                  selectedKeys={selectedKeys}
                  onSelectionChange={handleSelectionChange}
                >
                  <Table.Header>
                    <Table.Column className="w-10 pe-0">
                      <SelectionCheckbox label={t("ougaFlash.table.selectAll")} />
                    </Table.Column>
                    <Table.Column isRowHeader>{t("ougaFlash.table.name")}</Table.Column>
                    <Table.Column>{t("ougaFlash.table.size")}</Table.Column>
                    <Table.Column>{t("ougaFlash.table.image")}</Table.Column>
                  </Table.Header>
                  <Table.Body>
                    {filtered.map((p) => (
                      <Table.Row key={p.name} id={p.name}>
                        <Table.Cell className="pe-0">
                          <SelectionCheckbox label={t("ougaFlash.row.select", { name: p.name })} variant="secondary" />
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
              {t("ougaFlash.footer.total", { count: selectedRows.length, size: formatSize(selectedBytes) })}
            </span>
            <Button
              variant="ghost"
              size="sm"
              onPress={() => setSelectedKeys(new Set())}
              isDisabled={busy || selectedRows.length === 0}
            >
              {t("ougaFlash.button.clearSelection")}
            </Button>
          </Card.Footer>
        ) : null}
      </Card>

      <Card className="mt-3 min-w-0">
        <Card.Header className="flex flex-wrap items-start justify-between gap-3">
          <div>
            <h2 className="card__title flex items-center gap-2 text-[15px]">
              <span className="grid h-6 w-6 place-items-center rounded-lg bg-accent/10 text-[11px] font-semibold text-accent">03</span>
              {t("ougaFlash.card.setup.title")}
            </h2>
            <Card.Description>{t("ougaFlash.card.setup.desc")}</Card.Description>
          </div>
          <Chip variant="soft" size="sm" color={fbSerial ? "success" : "warning"}>
            {fbSerial ? t("ougaFlash.chip.ready") : t("ougaFlash.chip.notReady")}
          </Chip>
        </Card.Header>
        <Card.Content className="flex flex-col gap-4">
          {packageMode === "full" ? (
            <div>
              <Label>{t("ougaFlash.label.flashMode")}</Label>
              <div role="radiogroup" aria-label={t("ougaFlash.flashModeAria")} className="mt-1.5 grid gap-2 sm:grid-cols-2">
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
                        <span className="block text-[12.5px] font-semibold text-foreground/85">{t(mode.titleKey)}</span>
                        <span className="mt-0.5 block text-[11.5px] leading-relaxed text-foreground/50">{t(mode.descKey)}</span>
                      </span>
                    </button>
                  );
                })}
              </div>
            </div>
          ) : (
            <div>
              <Label>{t("ougaFlash.label.aftersalesMode")}</Label>
              <div role="radiogroup" aria-label={t("ougaFlash.aftersalesAria")} className="mt-1.5 grid gap-2 sm:grid-cols-3">
                {[
                  {
                    value: "fb" as const,
                    titleKey: "ougaFlash.aftersales.fb" as I18nKey,
                    descKey: "ougaFlash.aftersales.fbDesc" as I18nKey,
                  },
                  {
                    value: "fbd" as const,
                    titleKey: "ougaFlash.aftersales.fbd" as I18nKey,
                    descKey: "ougaFlash.aftersales.fbdDesc" as I18nKey,
                  },
                  {
                    value: "brick" as const,
                    titleKey: "ougaFlash.aftersales.brick" as I18nKey,
                    descKey: "ougaFlash.aftersales.brickDesc" as I18nKey,
                  },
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
                      <span className="block text-[12.5px] font-semibold text-foreground/85">{t(mode.titleKey)}</span>
                      <span className="mt-0.5 block text-[11.5px] text-foreground/50">{t(mode.descKey)}</span>
                    </button>
                  );
                })}
              </div>
            </div>
          )}

          <div className="grid gap-3 lg:grid-cols-[minmax(0,1fr)_minmax(0,1fr)]">
            <div className="rounded-xl border border-foreground/10 bg-foreground/[0.015] p-3">
              <Label>{t("ougaFlash.label.postProcess")}</Label>
              <div className="mt-2 flex flex-wrap gap-x-5 gap-y-2">
                <CheckboxOption isSelected={clearData} onChange={setClearData} className="text-[12.5px] text-foreground/70">
                  {t("ougaFlash.checkbox.clearData")}
                </CheckboxOption>
                <CheckboxOption isSelected={autoReboot} onChange={setAutoReboot} className="text-[12.5px] text-foreground/70">
                  {t("ougaFlash.checkbox.autoReboot")}
                </CheckboxOption>
              </div>
              {clearData ? (
                <p className="mt-2 flex items-start gap-1.5 text-[11.5px] leading-relaxed text-warning">
                  <CircleAlert size={13} className="mt-0.5 shrink-0" />
                  {t("ougaFlash.warn.clearData")}
                </p>
              ) : null}
            </div>

            <div className="rounded-xl border border-foreground/10 bg-foreground/[0.015] p-3">
              <Label>{t("ougaFlash.label.productBinding")}</Label>
              <TextField value={expectedProduct} onChange={setExpectedProduct} className="mt-2 w-full">
                <Input
                  placeholder={
                    selectionRequiresBinding
                      ? t("ougaFlash.placeholder.bindingRequired")
                      : t("ougaFlash.placeholder.bindingOptional")
                  }
                />
              </TextField>
              <p className="mt-2 text-[11.5px] leading-relaxed text-foreground/45">
                {selectionRequiresBinding
                  ? t("ougaFlash.binding.requiredHint")
                  : t("ougaFlash.binding.optionalHint")}
              </p>
            </div>
          </div>

          {packageMode === "full" && flashMode === "Ab" ? (
            <div className="flex flex-wrap items-center gap-3 rounded-xl border border-accent/20 bg-accent/[0.04] px-3 py-2.5">
              <span className="text-[12.5px] font-medium text-foreground/75">{t("ougaFlash.ab.banner")}</span>
              <div role="radiogroup" aria-label={t("ougaFlash.ab.aria")} className="flex gap-1.5">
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
                    {t("ougaFlash.ab.slotLabel", { slot: s.toUpperCase() })}
                  </button>
                ))}
              </div>
              <span className="text-[11.5px] text-foreground/45">{t("ougaFlash.ab.hint")}</span>
            </div>
          ) : null}

          <div className="flex flex-col gap-2 border-t border-foreground/10 pt-3">
            <div className="flex flex-wrap items-center justify-between gap-2">
              <span className="text-[12px] text-foreground/50">
                {selectedRows.length > 0
                  ? t("ougaFlash.footer.ready", { count: selectedRows.length, size: formatSize(selectedBytes) })
                  : t("ougaFlash.footer.none")}
              </span>
              {!fbSerial ? (
                <span className="flex items-center gap-1.5 text-[12px] text-warning">
                  <CircleAlert size={13} />
                  {t("ougaFlash.warn.detectFirst")}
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
                  {isPending ? t("ougaFlash.button.flashing") : t("ougaFlash.button.startFlash")}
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
            <Wrench size={16} className="text-accent" /> {t("ougaFlash.tools.title")}
          </h2>
          <Card.Description>{t("ougaFlash.tools.desc")}</Card.Description>
        </Card.Header>
        <Card.Content className="grid gap-2 sm:grid-cols-3">
          {[
            {
              titleKey: "ougaFlash.tools.fixFbd.title" as I18nKey,
              descKey: "ougaFlash.tools.fixFbd.desc" as I18nKey,
              icon: Wrench,
              page: "ouga-tools",
            },
            {
              titleKey: "ougaFlash.tools.arb.title" as I18nKey,
              descKey: "ougaFlash.tools.arb.desc" as I18nKey,
              icon: ShieldCheck,
              page: "ouga-tools",
            },
            {
              titleKey: "ougaFlash.tools.super.title" as I18nKey,
              descKey: "ougaFlash.tools.super.desc" as I18nKey,
              icon: HardDrive,
              page: "repair",
            },
          ].map((item) => {
            const Icon = item.icon;
            return (
              <button
                key={item.titleKey}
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
                  <span className="block text-[12.5px] font-medium text-foreground/80">{t(item.titleKey)}</span>
                  <span className="mt-0.5 block text-[11.5px] leading-snug text-foreground/45">{t(item.descKey)}</span>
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
          <span className="text-[13px] font-medium">{t("ougaFlash.log.title")}</span>
          <div className="flex-1 px-2">
            {busy || progress > 0 ? (
              <ProgressBar value={progress} color={progress >= 100 ? "success" : "accent"} size="md" />
            ) : null}
          </div>
          <span className="text-[12px] font-medium text-foreground/55">
            {busy ? t("ougaFlash.progress.busy") : progress >= 100 ? t("ougaFlash.progress.done") : t("ougaFlash.progress.idle")}
          </span>
          <Tooltip delay={0}>
            <Button variant="ghost" size="sm" isIconOnly onPress={() => clearLogs()} aria-label={t("ougaFlash.log.clearAria")}>
              <Trash2 size={14} />
            </Button>
            <Tooltip.Content><p>{t("ougaFlash.log.clearTooltip")}</p></Tooltip.Content>
          </Tooltip>
        </div>
        <div ref={logRef} className="mono-log min-h-24 max-h-48 overflow-y-auto p-3 text-[11.5px] leading-relaxed">
          {logs.length === 0 ? (
            <PageEmpty title={t("ougaFlash.log.emptyTitle")} hint={t("ougaFlash.log.emptyHint")} />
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
