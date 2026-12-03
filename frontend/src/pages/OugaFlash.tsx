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
  Checkbox,
  RadioGroup,
} from "@heroui/react";
import type { Selection } from "@heroui/react";


import {
  RefreshCw,
  Package,
  FolderOpen,
  FileText,
  Search,
  Database,
  Upload,
  Trash2,
  CloudDownload,
  Wrench,
  HardDrive,
  StopCircle,
} from "lucide-react";
import { PageEmpty } from "../components/PageEmpty";
import { CheckboxOption, RadioOption } from "../components/Choice";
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
}

interface OugaDoneEvent {
  ok?: boolean;
  error?: string;
  imagesDir?: string;
  operationId?: number;
  operation?: string;
  epoch?: string;
}

// Flash mode priority: A/B > force flash (Force) > pure FBD > normal (Normal)
type OujiaMode = "Normal" | "Force" | "Ab" | "PureFastbootd";

const EXTRACT_SCHEMES = [
  "boot",
  "init_boot",
  "高通修复FastbootD关键分区",
  "联发科修复FastbootD关键分区",
  "云解包方案-从云端提取线刷文件",
];

export default function OugaFlash() {
  const [packageMode, setPackageMode] = useState<"full" | "aftersales">("full");
  const [validation, setValidation] = useState(true); // Partition-table verify: check image integrity before flashing

  const [binUrl, setBinUrl] = useState("");
  const [scheme, setScheme] = useState(EXTRACT_SCHEMES[0]);
  const [payloadFile, setPayloadFile] = useState("");
  const [imageDir, setImageDir] = useState("");
  const [afterSalesDir, setAfterSalesDir] = useState("");
  const [expectedProduct, setExpectedProduct] = useState("");

  const [clearData, setClearData] = useState(true);
  const [autoReboot, setAutoReboot] = useState(true);
  const [fixSuper, setFixSuper] = useState(false);
  const [pureFbd, setPureFbd] = useState(false);
  const [flashAb, setFlashAb] = useState(false);
  const [fbdMode, setFbdMode] = useState(true); // After-sales package FBD/FB
  const [autoBrick, setAutoBrick] = useState(false);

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

  const applyOugaDone = useCallback(
    (d: OugaDoneEvent) => {
      session.release();
      setBusy(false);
      if (d.ok) {
        setProgress(100);
        pushLog("success", "操作完成");
      } else {
        pushLog("error", d.error || "操作失败");
      }
    },
    [pushLog, setBusy, session]
  );

  // After a cancel request is accepted, the UI stays busy until ouga.done
  // arrives. If the backend never confirms within the grace window, the busy
  // state is released with an explicit unknown-status message; the UI must
  // not claim the task was cancelled or completed.
  const armCancelFallback = useCallback(() => {
    session.armCancelFallback(60_000, () => {
      session.release();
      setBusy(false);
      pushLog("warn", "取消未获确认，后台状态未知");
    });
  }, [pushLog, setBusy, session]);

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
      // Fall through to the unknown-status message below.
    }
    // The backend reported no accepted cancellation (or the call failed). The
    // task state is unknown: release every pending timer and the busy gate, and
    // say so explicitly instead of leaving the page spinning forever.
    session.rejectCancel();
    setBusy(false);
    pushLog("warn", "取消未获确认，后台状态未知");
    return false;
  }, [armCancelFallback, pushLog, setBusy, session]);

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
      // Take the possible racing late event first; anything still buffered
      // belongs to the superseded task and cannot match this waiter, so drop
      // it before arming the watchdog.
      ougaDoneBufferRef.current.clear();
      if (buffered) {
        applyOugaDone(buffered);
      } else {
        armWatchdog();
      }
    },
    [applyOugaDone, armWatchdog, pushLog, setBusy, session]
  );

  useEffect(() => {
    logRef.current?.scrollTo({ top: logRef.current.scrollHeight });
  }, [logs]);

  // Clear the pending watchdog and cancel fallback when the page unmounts.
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

  // Oplus Fastboot device detection (bridge event ouga.detect)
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

  const fmtSize = (n: number) =>
    n >= 1073741824
      ? `${(n / 1073741824).toFixed(1)}GB`
      : n >= 1048576
        ? `${(n / 1048576).toFixed(1)}MB`
        : n >= 1024
          ? `${(n / 1024).toFixed(0)}KB`
          : `${n}B`;

  // Load the full-package unpacked image directory (bridge event ouga.loadImageFolder)
  const pickImageDir = async () => {
    const r = await api.folderPick("选择解包完成的镜像文件夹");
    if (!r?.path) return;
    setImageDir(r.path);
    pushLog("info", `镜像目录：${r.path}`);
    session.release();
    setBusy(true);
    try {
      const res = await api.ougaLoadImageFolder(r.path);
      if (res?.partitions?.length) {
        setPartitions(
          res.partitions.map((p) => ({
            name: p.name,
            file: p.file,
            size: fmtSize(p.size),
          }))
        );
        setSelectedKeys(new Set(res.partitions.filter((p) => p.selected).map((p) => p.name)));
        pushLog("success", `已加载 ${res.partitions.length} 个分区镜像`);
      } else {
        pushLog("warn", "目录中未识别到分区镜像");
      }
    } catch (e) {
      pushLog("error", `镜像目录加载失败：${(e as Error).message}`);
    }
    setBusy(false);
  };

  // Cloud unpack: download/local Payload -> extract partition (bridge event ouga.extractPartition)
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

  // Load the after-sales scattered-package directory (bridge event ouga.loadAfterSalesFolder)
  const pickAfterSalesDir = async () => {
    const r = await api.folderPick("选择售后散包文件夹");
    if (!r?.path) return;
    setAfterSalesDir(r.path);
    pushLog("info", `售后包目录：${r.path}`);
    session.release();
    setBusy(true);
    try {
      const res = await api.ougaLoadAfterSalesFolder(r.path);
      if (res?.partitions?.length) {
        setPartitions(
          res.partitions.map((p) => ({
            name: p.name,
            file: p.file,
            size: fmtSize(p.size),
          }))
        );
        setSelectedKeys(new Set(res.partitions.filter((p) => p.selected).map((p) => p.name)));
        pushLog("success", `已解析售后包 ${res.partitions.length} 个分区`);
      } else {
        pushLog("warn", "售后包解析未识别到分区");
      }
    } catch (e) {
      pushLog("error", `售后包加载失败：${(e as Error).message}`);
    }
    setBusy(false);
  };

  const pickPayload = async () => {
    const r = await api.filePick("选择 Payload.bin 或全量包 Zip", "Payload/Zip (*.bin;*.zip)|*.bin;*.zip|所有文件 (*.*)|*.*");
    if (r?.path) {
      setPayloadFile(r.path);
      pushLog("info", `刷写文件：${r.path}`);
    }
  };

  // Unpack Payload (bridge event ouga.unpackPayload: manifest -> unpack all partitions)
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

  // Normalize the selected partition names from the Table selection (supports "all")
  const selectedNames = () =>
    selectedKeys === "all"
      ? new Set(partitions.map((p) => p.name))
      : new Set([...selectedKeys].map(String));

  const filtered = partitions.filter((p) =>
    p.name.toLowerCase().includes(search.toLowerCase())
  );

  const resolveMode = (): OujiaMode => {
    if (flashAb) return "Ab";
    if (fixSuper) return "Force";
    if (pureFbd) return "PureFastbootd";
    return "Normal";
  };

  // Start flashing (parity with StartFlashButton_Click validation + ExecuteOujiaFlashModeAsync)
  const startFlash = async () => {
    const sel = partitions.filter((p) => selectedNames().has(p.name));
    if (partitions.length === 0) {
      pushLog("error", "分区表为空，请先选择解包完成的镜像文件夹后再开始线刷");
      return;
    }
    if (sel.length === 0) {
      pushLog("error", "分区表中没有已勾选的镜像文件，请先勾选需要刷写的分区");
      return;
    }
    const valid = sel.filter((p) => p.file && !p.file.includes("(缺失)"));
    if (valid.length === 0) {
      pushLog("error", "已勾选分区均无有效镜像文件，请重新选择解包完成的镜像文件夹");
      return;
    }
    if (sel.length > valid.length) {
      const missing = sel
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
          "所选包含引导类分区（abl/xbl/xbl_config/aop/tz/hyp/keymaster/bootloader 等），必须填写机型代号（expectedProduct），已阻断提交"
        );
        return;
      }
      if (!isValidExpectedProduct(productCode)) {
        pushLog("error", `机型代号格式非法：仅允许字母、数字、下划线、短横线，长度 1-64（当前：${productCode}）`);
        return;
      }
    }
    const mode = resolveMode();
    pushLog("info", `线刷模式：${mode}${clearData ? " · 清除数据" : ""}${autoReboot ? " · 自动重启" : ""}`);
    // Destructive operation: confirmation dialog (the backend also enforces confirm=OUGA-FLASH)
    setConfirmState({
      title: "开始欧加线刷",
      description:
        `将向设备线刷 ${valid.length} 个分区镜像（${mode}${clearData ? "，且会清除数据" : ""}）。\n\n` +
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
              dir: packageMode === "aftersales" ? afterSalesDir : imageDir,
              clearData,
              autoReboot,
              partitionTableValidation: packageMode === "full" && validation,
              fbdMode,
              autoBrickRecovery: packageMode === "aftersales" ? autoBrick : undefined,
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

  return (
    <div className="mx-auto flex h-full max-w-[1400px] flex-col px-6 py-6">
      {/* Header */}
      <div className="mb-6 flex items-start justify-between">
        <div>
          <h1 className="page-title">欧加线刷</h1>
          <p className="page-subtitle">一加 / 真我 / OPPO 售后包线刷</p>
        </div>
        <div className="flex items-center gap-2">
          <Chip color={fbSerial ? "success" : "default"} variant="soft" size="md">
            Fastboot：{fbSerial ?? "未检测到"}
          </Chip>
          <Button variant="outline" size="md" onPress={detectDevice} isDisabled={busy}>
            <RefreshCw size={15} />
            检测设备
          </Button>
          <Button
            variant="danger"
            size="md"
            onPress={() => void requestOugaCancel()}
            isDisabled={!busy}
          >
            <StopCircle size={15} />
            取消任务
          </Button>
        </div>
      </div>

      <div className="grid min-h-0 flex-1 grid-cols-[minmax(0,1fr)_320px] items-start gap-4">
        {/* Primary column: flash partition table (core) */}
        <Card className="flex min-w-0 flex-col">
          <Card.Header className="flex items-center justify-between gap-2">
            <h2 className="card__title flex items-center gap-2 text-[15px]">
              <Database size={16} className="text-accent" /> 刷写分区表
            </h2>
            <div className="relative w-52">
              <Search size={14} className="pointer-events-none absolute left-2.5 top-1/2 -translate-y-1/2 text-foreground/40 z-10" />
              <TextField
                value={search}
                onChange={setSearch}
                className="h-8 w-full"
                aria-label="搜索分区名称"
              >
                <Input
                  placeholder="搜索分区名称"
                  className="h-8 pl-8"
                />
              </TextField>
            </div>
          </Card.Header>
          <Card.Content className="min-h-0 flex-1 overflow-auto">
            {filtered.length === 0 ? (
              <PageEmpty
                icon={<HardDrive size={22} />}
                title={partitions.length === 0 ? "未加载分区" : "无匹配分区"}
                hint={
                  partitions.length === 0
                    ? "选择解包完成的镜像文件夹或售后散包文件夹"
                    : "换个关键词试试"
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
                        <Checkbox aria-label="全选" slot="selection" />
                      </Table.Column>
                      <Table.Column isRowHeader>分区名称</Table.Column>
                      <Table.Column>大小</Table.Column>
                      <Table.Column>镜像文件</Table.Column>
                    </Table.Header>
                    <Table.Body>
                      {filtered.map((p) => (
                        <Table.Row key={p.name} id={p.name}>
                          <Table.Cell className="pe-0">
                            <Checkbox aria-label={`选择 ${p.name}`} slot="selection" variant="secondary" />
                          </Table.Cell>
                          <Table.Cell className="font-medium">{p.name}</Table.Cell>
                          <Table.Cell className="text-foreground/60">{p.size}</Table.Cell>
                          <Table.Cell className="max-w-56 truncate text-foreground/60">{p.file || "-"}</Table.Cell>
                        </Table.Row>
                      ))}
                    </Table.Body>
                  </Table.Content>
                </Table.ScrollContainer>
              </Table>
            )}
          </Card.Content>
        </Card>

        {/* Narrow 320px column: package mode and options */}
        <Card className="min-w-0">
          <Card.Header>
            <h2 className="card__title flex items-center gap-2 text-[15px]">
              <Package size={16} className="text-accent" /> 包模式与选项
            </h2>
          </Card.Header>
          <Card.Content className="flex min-w-0 flex-col gap-4">
            <div>
              <Label>模式</Label>
              <RadioGroup
                value={packageMode}
                onChange={(v) => setPackageMode(v as "full" | "aftersales")}
                orientation="horizontal"
                className="mt-1.5 gap-1.5"
              >
                <RadioOption value="full">全量包模式</RadioOption>
                <RadioOption value="aftersales">售后包模式</RadioOption>
              </RadioGroup>
            </div>

            <div>
              <Label>
                分区表校验
              </Label>
              <RadioGroup
                value={validation ? "on" : "off"}
                onChange={(v) => setValidation(v === "on")}
                orientation="horizontal"
                className="mt-1.5 gap-1.5"
              >
                <RadioOption value="on">开</RadioOption>
                <RadioOption value="off">关</RadioOption>
              </RadioGroup>
            </div>

            {packageMode === "full" ? (
              <>
                <div>
                  <Label>
                    快捷云提取
                  </Label>
                  <TextField value={binUrl} onChange={setBinUrl} className="mt-1.5 w-full">
                    <Input placeholder="全量包链接或Payload.bin路径..." />
                  </TextField>
                  <Tooltip delay={0}>
                    <RadioGroup
                      value={scheme}
                      onChange={(v) => setScheme(String(v))}
                      orientation="horizontal"
                      className="mt-2 flex-wrap gap-1.5"
                    >
                      {EXTRACT_SCHEMES.map((s) => (
                        <RadioOption key={s} value={s}>{s}</RadioOption>
                      ))}
                    </RadioGroup>
                  </Tooltip>
                  <Tooltip delay={0}>
                    <span className="mt-2 inline-block">
                      <Button
                        variant="secondary"
                        size="sm"
                        onPress={extractPartition}
                        isDisabled={busy || !binUrl.trim()}
                        aria-label="提取分区（云解包）"
                      >
                        <CloudDownload size={14} />
                        提取分区
                      </Button>
                    </span>
                    <Tooltip.Content><p>从云端或本地 Payload 提取线刷分区（需先填写链接/路径）</p></Tooltip.Content>
                  </Tooltip>
                </div>

                <div>
                  <Label>刷写文件</Label>
                  <div className="mt-1.5 flex min-w-0 gap-2">
                    <TextField value={payloadFile} onChange={setPayloadFile} isReadOnly className="min-w-0 flex-1">
                      <Input placeholder="Payload.bin 或全量包Zip..." />
                    </TextField>
                    <Button variant="secondary" size="sm" className="shrink-0" onPress={pickPayload}>
                      <FolderOpen size={14} />
                      浏览
                    </Button>
                  </div>
                  <Button
                    variant="secondary"
                    size="sm"
                    className="mt-2"
                    onPress={unpackPayload}
                    isDisabled={busy}
                  >
                    <Wrench size={13} />
                    解包Payload
                  </Button>
                </div>

                <div>
                  <Label>解包后的镜像文件夹</Label>
                  <div className="mt-1.5 flex min-w-0 gap-2">
                    <TextField value={imageDir} onChange={setImageDir} isReadOnly className="min-w-0 flex-1">
                      <Input placeholder="解包好的文件夹..." />
                    </TextField>
                    <Button variant="secondary" size="sm" className="shrink-0" onPress={pickImageDir} isDisabled={busy}>
                      <FolderOpen size={14} />
                      浏览
                    </Button>
                  </div>
                </div>
              </>
            ) : (
              <div>
                <Label>售后散包文件夹</Label>
                <div className="mt-1.5 flex min-w-0 gap-2">
                  <TextField value={afterSalesDir} onChange={setAfterSalesDir} isReadOnly className="min-w-0 flex-1">
                    <Input placeholder="选择散包文件夹..." />
                  </TextField>
                  <Button variant="secondary" size="sm" className="shrink-0" onPress={pickAfterSalesDir} isDisabled={busy}>
                    <FolderOpen size={14} />
                    浏览
                  </Button>
                </div>
              </div>
            )}

            <div>
              <Label>机型代号（expectedProduct）</Label>
              <TextField value={expectedProduct} onChange={setExpectedProduct} className="mt-1.5 w-full">
                <Input placeholder="如 casablanca / 一加机型代号" />
              </TextField>
              <p className="mt-1 text-[12px] text-foreground/50">
                含引导类分区（abl/xbl/xbl_config/aop/tz/hyp/keymaster/bootloader 等）的整包必填，需与设备 fastboot getvar product 一致；纯数据分区包可留空。
              </p>
            </div>

            <div className="my-1 h-px bg-foreground/10" />

            <div className="grid grid-cols-2 gap-x-3 gap-y-1.5 text-[12.5px] text-foreground/70">
              <CheckboxOption isSelected={clearData} onChange={setClearData} className="text-[12.5px] text-foreground/70">清除数据</CheckboxOption>
              <CheckboxOption isSelected={autoReboot} onChange={setAutoReboot} className="text-[12.5px] text-foreground/70">自动重启</CheckboxOption>
              {packageMode === "full" && (
                <>
                  <CheckboxOption
                    isSelected={fixSuper}
                    onChange={(v) => { setFixSuper(v); if (v) { setPureFbd(false); setFlashAb(false); } }}
                    className="text-[12.5px] text-foreground/70"
                  >强力线刷</CheckboxOption>
                  <CheckboxOption
                    isSelected={pureFbd}
                    onChange={(v) => { setPureFbd(v); if (v) { setFixSuper(false); setFlashAb(false); } }}
                    className="text-[12.5px] text-foreground/70"
                  >纯FBD模式</CheckboxOption>
                  <CheckboxOption
                    isSelected={flashAb}
                    onChange={(v) => { setFlashAb(v); if (v) { setFixSuper(false); setPureFbd(false); } }}
                    className="text-[12.5px] text-foreground/70"
                  >A/B分区刷入</CheckboxOption>
                </>
              )}
              {packageMode === "aftersales" && (
                <>
                  <CheckboxOption isSelected={fbdMode} onChange={setFbdMode} className="text-[12.5px] text-foreground/70">FBD模式</CheckboxOption>
                  <CheckboxOption isSelected={autoBrick} onChange={setAutoBrick} className="text-[12.5px] text-foreground/70">自动救砖</CheckboxOption>
                </>
              )}
            </div>

            <Button variant="primary" size="md" fullWidth onPress={startFlash} isPending={busy} isDisabled={partitions.length === 0 || !fbSerial}>
              {({ isPending }) => (
                <>
                  {isPending ? <Spinner color="current" size="sm" /> : <Upload size={16} />}
                  {isPending ? "线刷中…" : "开始线刷"}
                </>
              )}
            </Button>
          </Card.Content>
        </Card>
      </div>

      {/* Full-width bottom log strip (fills the remaining height) */}
      <div className="mt-4 flex min-h-40 flex-1 flex-col rounded-2xl border border-foreground/10 bg-foreground/[0.03]">
        <div className="flex items-center gap-3 border-b border-foreground/10 px-4 py-2">
          <FileText size={15} className="text-accent" />
          <span className="text-[13px] font-medium">日志</span>
          <div className="flex-1 px-2">
            <ProgressBar value={progress} color={progress >= 100 ? "success" : "accent"} size="md" />
          </div>
          <span className="text-[12px] font-medium text-foreground/55">
            {busy ? "执行中" : progress >= 100 ? "完成" : "待机"}
          </span>
          <Tooltip delay={0}><Button variant="ghost" size="sm" isIconOnly onPress={() => setLogs([])} aria-label="清空日志">
            <Trash2 size={14} />
          </Button><Tooltip.Content><p>清空日志</p></Tooltip.Content></Tooltip>
        </div>
        <div
          ref={logRef}
          className="mono-log min-h-0 flex-1 overflow-y-auto p-3 text-[11.5px] leading-relaxed"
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
