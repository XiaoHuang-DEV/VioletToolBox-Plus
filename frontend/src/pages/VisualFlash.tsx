import { useCallback, useEffect, useMemo, useRef, useState } from "react";
import {
  Button,
  Card,
  Checkbox,
  Chip,
  ProgressBar,
  SearchField,
  Spinner,
  Table,
} from "@heroui/react";
import type { Selection } from "@heroui/react";
import {
  Database,
  Download,
  Eraser,
  FolderOpen,
  HardDrive,
  RefreshCw,
  ShieldCheck,
  Square,
  Upload,
  Usb,
} from "lucide-react";
import { PageEmpty } from "../components/PageEmpty";
import { SwitchOption } from "../components/Choice";
import ConfirmDialog, { type ConfirmSpec } from "../components/ConfirmDialog";
import { api, onHostEvent } from "../lib/api";
import type { VfDoneEvent, VfMode, VfPartition } from "../lib/api";
import {
  DoneBuffer,
  DONE_TIMEOUT_MESSAGE,
  OPERATION,
  startDoneWatchdog,
  type DoneWatchdog,
} from "../lib/awaitDone";
import { clampPercent } from "../lib/percent";

interface LogLine {
  level: "info" | "success" | "warn" | "error";
  text: string;
  ts: number;
}

interface VfWaiter {
  id: number;
  epoch?: string;
  resolve: (event: VfDoneEvent) => void;
  reject: (error: Error) => void;
}

const rowKey = (part: VfPartition) => `${part.lun}:${part.name}`;
const fileName = (path: string) => path.split(/[\\/]/).pop() || path;

export default function VisualFlash() {
  const [deviceMode, setDeviceMode] = useState<VfMode>("none");
  const [serial, setSerial] = useState("");
  const [product, setProduct] = useState("");
  const [slot, setSlot] = useState("");
  const [unlocked, setUnlocked] = useState("");
  const [detecting, setDetecting] = useState(false);
  const [busy, setBusy] = useState(false);
  const [partitions, setPartitions] = useState<VfPartition[]>([]);
  const [selectedKeys, setSelectedKeys] = useState<Selection>(new Set());
  const [search, setSearch] = useState("");
  const [logs, setLogs] = useState<LogLine[]>([]);
  const [progress, setProgress] = useState(0);
  const [outputDir, setOutputDir] = useState("");
  const [xmlFiles, setXmlFiles] = useState<string[]>([]);
  const [extension, setExtension] = useState<"img" | "bin">("img");
  const [exportXml, setExportXml] = useState(true);
  const [autoReboot, setAutoReboot] = useState(false);
  const [confirmState, setConfirmState] = useState<ConfirmSpec | null>(null);

  const logRef = useRef<HTMLDivElement>(null);
  const waiterRef = useRef<VfWaiter | null>(null);
  const doneBufferRef = useRef(new DoneBuffer<VfDoneEvent>());
  const activeOperationRef = useRef<number | null>(null);
  const watchdogRef = useRef<DoneWatchdog | null>(null);

  const pushLog = useCallback((level: LogLine["level"], text: string) => {
    setLogs((current) => [...current.slice(-499), { level, text, ts: Date.now() }]);
  }, []);

  const stopWatchdog = useCallback(() => {
    watchdogRef.current?.clear();
    watchdogRef.current = null;
  }, []);

  useEffect(() => {
    logRef.current?.scrollTo({ top: logRef.current.scrollHeight });
  }, [logs]);

  useEffect(() => () => {
    stopWatchdog();
    waiterRef.current?.reject(new Error("页面已离开，任务状态未确认"));
    waiterRef.current = null;
  }, [stopWatchdog]);

  const handleDone = useCallback((event: VfDoneEvent) => {
    stopWatchdog();
    activeOperationRef.current = null;
    setBusy(false);
    if (!event.ok) {
      if (event.error === "已取消") pushLog("warn", "可视刷写任务已取消");
      else pushLog("error", `可视刷写失败：${event.error || "未知错误"}`);
      return;
    }
    if (event.subOperation === "read") {
      pushLog("success", `回读完成${event.files?.length ? `，共 ${event.files.length} 个文件` : ""}`);
    } else if (event.subOperation === "backup-gpt") {
      pushLog("success", "GPT 备份完成");
    } else if (event.subOperation === "write") {
      pushLog("success", "选定分区写入完成");
    } else if (event.subOperation === "erase") {
      pushLog("success", "选定分区擦除完成");
    } else {
      pushLog("success", "操作完成");
    }
    if (event.outputDir) {
      setOutputDir(event.outputDir);
      pushLog("info", `输出目录：${event.outputDir}`);
    }
    if (event.xmlFiles?.length) {
      setXmlFiles(event.xmlFiles);
      pushLog("info", `已生成 XML：${event.xmlFiles.map(fileName).join("、")}`);
    }
    setProgress(100);
  }, [pushLog, stopWatchdog]);

  const runVfTask = useCallback(async (
    action: () => Promise<{ ok: boolean; operationId?: number }>,
    successLabel: string
  ) => {
    if (busy) return;
    setBusy(true);
    setProgress(0);
    setOutputDir("");
    setXmlFiles([]);
    let operationId: number | undefined;
    let watchdog: DoneWatchdog | undefined;
    try {
      pushLog("info", `${successLabel}：提交任务...`);
      const ack = await action();
      operationId = ack?.operationId;
      if (!ack?.ok || typeof operationId !== "number") {
        throw new Error("后端未返回任务标识，无法确认完成状态");
      }

      const identity = { operation: OPERATION.vf, operationId };
      activeOperationRef.current = operationId;
      const buffered = doneBufferRef.current.take(identity);
      if (buffered) {
        handleDone(buffered);
        return;
      }

      const done = new Promise<VfDoneEvent>((resolveDone, rejectDone) => {
        waiterRef.current = { id: operationId as number, resolve: resolveDone, reject: rejectDone };
      });
      watchdog = startDoneWatchdog("vf", () => {
        pushLog("warn", DONE_TIMEOUT_MESSAGE);
        void api.vfStop().catch(() => undefined);
        const waiter = waiterRef.current;
        waiterRef.current = null;
        waiter?.reject(new Error(DONE_TIMEOUT_MESSAGE));
        setBusy(false);
        activeOperationRef.current = null;
      });
      watchdogRef.current = watchdog;
      const event = await done;
      handleDone(event);
    } catch (error) {
      stopWatchdog();
      setBusy(false);
      activeOperationRef.current = null;
      pushLog("error", `${successLabel}失败：${(error as Error).message}`);
    } finally {
      watchdog?.clear();
      if (watchdogRef.current === watchdog) watchdogRef.current = null;
      if (operationId !== undefined) {
        doneBufferRef.current.remove({ operation: OPERATION.vf, operationId });
        if (waiterRef.current?.id === operationId) waiterRef.current = null;
      }
      setBusy(false);
    }
  }, [busy, handleDone, pushLog, stopWatchdog]);

  useEffect(() => {
    return onHostEvent((event) => {
      if (event.method === "log") {
        const payload = event.args as { level?: string; message?: string; channel?: string } | null | undefined;
        if (payload?.channel === "vf") {
          pushLog((payload.level as LogLine["level"]) || "info", payload.message || "");
        }
      } else if (event.method === "progress") {
        const payload = event.args as { percent?: number; operationId?: number } | null | undefined;
        if (typeof payload?.operationId === "number" &&
            activeOperationRef.current !== null &&
            payload.operationId !== activeOperationRef.current) {
          return;
        }
        if (typeof payload?.percent === "number") {
          setProgress(clampPercent(payload.percent));
          watchdogRef.current?.bump();
        }
      } else if (event.method === "vf.done") {
        const result = event.args as VfDoneEvent;
        if (typeof result.operationId !== "number") return;
        const current = waiterRef.current;
        const epochMatches = !current?.epoch || !result.epoch || current.epoch === result.epoch;
        if (current?.id === result.operationId && epochMatches) {
          waiterRef.current = null;
          current.resolve(result);
        } else {
          doneBufferRef.current.store(result);
        }
      }
    });
  }, [pushLog]);

  const resetTable = useCallback(() => {
    setPartitions([]);
    setSelectedKeys(new Set());
    setProgress(0);
    setOutputDir("");
    setXmlFiles([]);
  }, []);

  const refreshDevice = useCallback(async () => {
    setDetecting(true);
    try {
      const result = await api.vfDetect();
      const nextMode = result.mode;
      if (nextMode !== deviceMode || (result.serial || "") !== serial) resetTable();
      setDeviceMode(nextMode);
      setSerial(result.serial || "");
      setProduct(result.product || result.model || "");
      setSlot(result.slot || "");
      setUnlocked(result.unlocked || "");
      if (nextMode === "none") pushLog("warn", result.message || "未检测到设备");
      else pushLog("success", `${nextMode === "adb" ? "ADB" : "Fastboot"} 设备已连接：${result.serial}${result.product ? ` / ${result.product}` : ""}`);
    } catch (error) {
      pushLog("error", `设备检测失败：${(error as Error).message}`);
    } finally {
      setDetecting(false);
    }
  }, [deviceMode, pushLog, resetTable, serial]);

  useEffect(() => {
    // eslint-disable-next-line react-hooks/set-state-in-effect
    void refreshDevice();
    // Detection only runs on mount; the refresh button handles later reconnects.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  const filtered = useMemo(() => {
    const query = search.trim().toLowerCase();
    if (!query) return partitions;
    return partitions.filter((part) =>
      part.name.toLowerCase().includes(query) ||
      String(part.lun).includes(query) ||
      part.size.toLowerCase().includes(query)
    );
  }, [partitions, search]);

  const selectedRows = useCallback(() => {
    const keys = selectedKeys === "all"
      ? new Set(partitions.map(rowKey))
      : new Set([...selectedKeys].map(String));
    return partitions.filter((part) => keys.has(rowKey(part)));
  }, [partitions, selectedKeys]);

  const readTable = useCallback(async () => {
    if (busy) return;
    if (deviceMode === "none") {
      pushLog("warn", "请先连接 ADB 或 Fastboot 设备");
      return;
    }
    setBusy(true);
    setProgress(0);
    try {
      pushLog("info", deviceMode === "adb" ? "读取 ADB 物理 GPT..." : "读取 Fastboot 分区表...");
      const result = await api.vfReadTable(deviceMode);
      setPartitions(result.partitions || []);
      setSelectedKeys(new Set());
      setSerial(result.serial || serial);
      setProduct(result.product || product);
      pushLog("success", `读取到 ${result.partitions?.length ?? 0} 个分区`);
    } catch (error) {
      pushLog("error", `读分区表失败：${(error as Error).message}`);
    } finally {
      setBusy(false);
    }
  }, [busy, deviceMode, product, pushLog, serial]);

  const bindFile = useCallback(async (part: VfPartition) => {
    const picked = await api.filePick(
      `选择 ${part.name} 分区镜像`,
      "镜像文件 (*.img;*.bin)|*.img;*.bin|所有文件 (*.*)|*.*"
    );
    if (!picked?.path) return;
    setPartitions((current) => current.map((item) =>
      item.name === part.name && item.lun === part.lun ? { ...item, file: picked.path } : item
    ));
    setSelectedKeys((current) => {
      const keys = current === "all" ? new Set(partitions.map(rowKey)) : new Set([...current].map(String));
      keys.add(rowKey(part));
      return keys;
    });
    pushLog("info", `${part.name} <- ${picked.path}`);
  }, [partitions, pushLog]);

  const readSelected = useCallback(async () => {
    if (deviceMode !== "adb") {
      pushLog("warn", "回读分区需要设备处于 ADB 模式，并已授予 root 权限");
      return;
    }
    const selected = selectedRows();
    if (selected.length === 0) {
      pushLog("warn", "请先勾选要回读的分区");
      return;
    }
    const folder = await api.folderPick("选择回读输出目录");
    if (!folder?.path) return;
    await runVfTask(
      () => api.vfReadPartitions({
        destDir: folder.path,
        extension,
        exportXml,
        serial,
        partitions: selected,
      }),
      `回读 ${selected.length} 个分区`
    );
  }, [deviceMode, exportXml, extension, pushLog, runVfTask, selectedRows, serial]);

  const backupGpt = useCallback(async () => {
    if (deviceMode !== "adb") {
      pushLog("warn", "GPT 备份需要 ADB + root");
      return;
    }
    const folder = await api.folderPick("选择 GPT 备份目录");
    if (!folder?.path) return;
    await runVfTask(
      () => api.vfBackupGpt({ destDir: folder.path, exportXml, serial }),
      "备份 GPT"
    );
  }, [deviceMode, exportXml, pushLog, runVfTask, serial]);

  const writeSelected = useCallback(() => {
    if (deviceMode === "none") {
      pushLog("warn", "请先连接设备");
      return;
    }
    const rows = selectedRows();
    const targets = rows.filter((part) => part.file);
    if (targets.length === 0) {
      pushLog("warn", "请先勾选分区并绑定镜像文件");
      return;
    }
    if (targets.length !== rows.length) {
      pushLog("warn", `已忽略 ${rows.length - targets.length} 个没有镜像文件的分区`);
    }
    const blocked = targets.filter((part) => !part.writable);
    if (blocked.length > 0) {
      pushLog("error", `关键/未知分区不能写入：${blocked.map((part) => part.name).join("、")}`);
      return;
    }
    setConfirmState({
      title: `写入 ${targets.length} 个选定分区`,
      description:
        `将依次用绑定镜像覆盖：${targets.slice(0, 6).map((part) => part.name).join("、")}${targets.length > 6 ? " 等" : ""}。\n\n` +
        `⚠️ 镜像与分区不匹配可能导致设备无法开机；写入前会重新读取设备 GPT 并核对 LUN/LBA/容量。\n` +
        `关键分区、未知分区和数据分区已被门禁拒绝。`,
      confirmText: "FLASH-BOOT",
      confirmLabel: "确认写入",
      action: () => void runVfTask(
        () => api.vfWriteSelected({
          mode: deviceMode === "adb" ? "adb" : "fastboot",
          partitions: targets,
          reboot: autoReboot,
          confirm: "FLASH-BOOT",
          serial,
        }),
        `写入 ${targets.length} 个分区`
      ),
    });
  }, [autoReboot, deviceMode, pushLog, runVfTask, selectedRows, serial]);

  const eraseSelected = useCallback(() => {
    if (deviceMode === "none") {
      pushLog("warn", "请先连接设备");
      return;
    }
    const targets = selectedRows();
    if (targets.length === 0) {
      pushLog("warn", "请先勾选要擦除的分区");
      return;
    }
    const blocked = targets.filter((part) => !part.erasable);
    if (blocked.length > 0) {
      pushLog("error", `关键/引导/未知分区不能擦除：${blocked.map((part) => part.name).join("、")}`);
      return;
    }
    setConfirmState({
      title: `擦除 ${targets.length} 个选定分区`,
      description:
        `将清空以下分区：${targets.slice(0, 6).map((part) => part.name).join("、")}${targets.length > 6 ? " 等" : ""}。\n\n` +
        `⚠️ 擦除不可恢复，部分分区被擦除后设备将无法开机。\n` +
        `关键、引导和未知分区会被后端直接拒绝；请确认选择无误。`,
      confirmText: "ERASE",
      confirmLabel: "确认擦除",
      action: () => void runVfTask(
        () => api.vfEraseSelected({
          mode: deviceMode === "adb" ? "adb" : "fastboot",
          partitions: targets,
          confirm: "ERASE",
          serial,
        }),
        `擦除 ${targets.length} 个分区`
      ),
    });
  }, [deviceMode, pushLog, runVfTask, selectedRows, serial]);

  const stopTask = useCallback(async () => {
    try {
      await api.vfStop();
      pushLog("warn", "已发送停止信号；当前设备写入会完整落盘后再停止");
    } catch (error) {
      pushLog("error", `停止失败：${(error as Error).message}`);
    }
  }, [pushLog]);

  const modeLabel = deviceMode === "adb" ? "ADB" : deviceMode === "fastboot" ? "Fastboot" : "未连接";
  const modeColor = deviceMode === "none" ? "default" : "success";
  const allReadOnly = partitions.length > 0 && partitions.every((part) => !part.writable);

  return (
    <>
      <div className="mb-5 flex items-start justify-between gap-4">
        <div>
          <h1 className="page-title">可视刷写</h1>
          <p className="page-subtitle">ADB / Fastboot 分区表 · 回读 / 写入 / 擦除 · GPT 与 XML 备份</p>
        </div>
        <div className="flex items-center gap-2">
          <Chip color={modeColor} variant="soft" size="md">
            <Usb size={13} className="me-1" />
            {modeLabel}
          </Chip>
          <Button variant="primary" size="md" onPress={() => void refreshDevice()} isDisabled={detecting || busy}>
            <RefreshCw size={15} className={detecting ? "animate-spin" : ""} />
            检测设备
          </Button>
        </div>
      </div>

      <div className="mb-4 grid grid-cols-2 gap-3 lg:grid-cols-4">
        <Card>
          <Card.Content className="px-4 py-3">
            <div className="text-[11px] uppercase tracking-[0.14em] text-foreground/45">连接模式</div>
            <div className="mt-1 text-[14px] font-semibold">{modeLabel}</div>
            <div className="mt-0.5 truncate text-[11.5px] text-foreground/50">{serial || "未检测到设备"}</div>
          </Card.Content>
        </Card>
        <Card>
          <Card.Content className="px-4 py-3">
            <div className="text-[11px] uppercase tracking-[0.14em] text-foreground/45">机型 / 项目</div>
            <div className="mt-1 truncate text-[14px] font-semibold">{product || "-"}</div>
            <div className="mt-0.5 text-[11.5px] text-foreground/50">{slot ? `槽位 ${slot}` : "槽位未知"}</div>
          </Card.Content>
        </Card>
        <Card>
          <Card.Content className="px-4 py-3">
            <div className="text-[11px] uppercase tracking-[0.14em] text-foreground/45">Bootloader</div>
            <div className="mt-1 text-[14px] font-semibold">{unlocked || "-"}</div>
            <div className="mt-0.5 text-[11.5px] text-foreground/50">写入前会复核安全门禁</div>
          </Card.Content>
        </Card>
        <Card>
          <Card.Content className="px-4 py-3">
            <div className="text-[11px] uppercase tracking-[0.14em] text-foreground/45">分区表</div>
            <div className="mt-1 text-[14px] font-semibold">{partitions.length ? `${partitions.length} 个分区` : "尚未读取"}</div>
            <div className="mt-0.5 text-[11.5px] text-foreground/50">
              {deviceMode === "adb" ? "物理 GPT + CRC 校验" : deviceMode === "fastboot" ? "getvar all" : "连接后可读取"}
            </div>
          </Card.Content>
        </Card>
      </div>

      <div className="grid grid-cols-1 items-start gap-4 xl:grid-cols-[minmax(0,1fr)_360px]">
        <Card className="flex min-w-0 flex-col">
          <Card.Header className="flex flex-wrap items-center justify-between gap-2">
            <h2 className="card__title flex items-center gap-2 text-[15px]">
              <Database size={16} className="text-accent" /> 分区表
            </h2>
            <div className="flex items-center gap-2">
              <div className="w-44">
                <SearchField value={search} onChange={setSearch} className="w-full">
                  <SearchField.Group>
                    <SearchField.Input placeholder="搜索分区 / LUN / 大小" />
                    <SearchField.ClearButton />
                  </SearchField.Group>
                </SearchField>
              </div>
              <Button variant="secondary" size="sm" onPress={() => void readTable()} isDisabled={busy || deviceMode === "none"}>
                <HardDrive size={13} />
                {deviceMode === "fastboot" ? "读分区表[FB]" : "读分区表[ADB]"}
              </Button>
            </div>
          </Card.Header>
          <Card.Content className="min-h-[420px] overflow-auto">
            {filtered.length === 0 ? (
              <PageEmpty
                icon={<Database size={22} />}
                title={partitions.length === 0 ? "尚未读取分区表" : "无匹配分区"}
                hint={
                  partitions.length === 0
                    ? deviceMode === "adb"
                      ? "ADB + root 下点击「读分区表[ADB]」，读取物理 GPT"
                      : deviceMode === "fastboot"
                        ? "点击「读分区表[FB]」读取 getvar all"
                        : "先连接 ADB 或 Fastboot 设备"
                    : "换个关键词试试"
                }
              />
            ) : (
              <Table>
                <Table.ScrollContainer>
                  <Table.Content
                    aria-label="可视刷写分区表"
                    className="text-[12.5px]"
                    selectionMode="multiple"
                    selectedKeys={selectedKeys}
                    onSelectionChange={setSelectedKeys}
                  >
                    <Table.Header>
                      <Table.Column className="w-10 pe-0">
                        <Checkbox slot="selection" aria-label="全选" />
                      </Table.Column>
                      <Table.Column isRowHeader>分区</Table.Column>
                      <Table.Column>LUN</Table.Column>
                      <Table.Column>起始 / 结束</Table.Column>
                      <Table.Column>容量</Table.Column>
                      <Table.Column>状态</Table.Column>
                      <Table.Column>镜像文件</Table.Column>
                      <Table.Column>操作</Table.Column>
                    </Table.Header>
                    <Table.Body>
                      {filtered.map((part) => (
                        <Table.Row key={rowKey(part)} id={rowKey(part)}>
                          <Table.Cell className="pe-0">
                            <Checkbox slot="selection" aria-label={`选择 ${part.name}`} />
                          </Table.Cell>
                          <Table.Cell>
                            <div className="font-medium">{part.name}</div>
                            <div className="text-[11px] text-foreground/45">{part.blockName || "fastboot"}</div>
                          </Table.Cell>
                          <Table.Cell className="text-foreground/60">{part.lun >= 0 ? part.lun : "-"}</Table.Cell>
                          <Table.Cell className="whitespace-nowrap text-foreground/60">
                            {part.start === "-" ? "-" : `${part.start} / ${part.end}`}
                          </Table.Cell>
                          <Table.Cell className="whitespace-nowrap text-foreground/60">{part.size}</Table.Cell>
                          <Table.Cell>
                            <div className="flex flex-wrap gap-1">
                              {part.writable ? <Chip color="success" variant="soft" size="sm">可写</Chip> : null}
                              {part.erasable ? <Chip color="warning" variant="soft" size="sm">可擦</Chip> : null}
                              {!part.writable && !part.erasable ? <Chip color="default" variant="soft" size="sm">只读</Chip> : null}
                            </div>
                          </Table.Cell>
                          <Table.Cell>
                            <div className="max-w-44 truncate text-foreground/60" title={part.file || "未绑定镜像"}>
                              {part.file ? fileName(part.file) : "-"}
                            </div>
                          </Table.Cell>
                          <Table.Cell>
                            <Button
                              variant="ghost"
                              size="sm"
                              onPress={() => void bindFile(part)}
                              isDisabled={busy || !part.writable}
                            >
                              <FolderOpen size={13} />
                              绑定
                            </Button>
                          </Table.Cell>
                        </Table.Row>
                      ))}
                    </Table.Body>
                  </Table.Content>
                </Table.ScrollContainer>
              </Table>
            )}
          </Card.Content>
          <Card.Footer className="flex flex-wrap items-center gap-2 border-t border-foreground/10">
            <Button
              variant="primary"
              size="sm"
              className="flex-1"
              onPress={writeSelected}
              isDisabled={busy || deviceMode === "none" || allReadOnly}
            >
              <Upload size={13} />
              写入选定
            </Button>
            <Button
              variant="tertiary"
              size="sm"
              className="flex-1"
              onPress={() => void readSelected()}
              isDisabled={busy || deviceMode !== "adb"}
            >
              <Download size={13} />
              回读选定
            </Button>
            <Button
              variant="tertiary"
              size="sm"
              className="flex-1"
              onPress={() => void backupGpt()}
              isDisabled={busy || deviceMode !== "adb"}
            >
              <ShieldCheck size={13} />
              备份 GPT
            </Button>
            <Button variant="danger" size="sm" className="flex-1" onPress={eraseSelected} isDisabled={busy || deviceMode === "none"}>
              <Eraser size={13} />
              擦除选定
            </Button>
            <Button variant="tertiary" size="sm" onPress={() => void stopTask()} isDisabled={!busy}>
              <Square size={13} />
              停止
            </Button>
          </Card.Footer>
        </Card>

        <div className="flex flex-col gap-4">
          <Card>
            <Card.Header>
              <h2 className="card__title flex items-center gap-2 text-[15px]">
                <Upload size={16} className="text-accent" /> 回读与导出
              </h2>
            </Card.Header>
            <Card.Content className="flex flex-col gap-3">
              <div>
                <div className="mb-1.5 text-[12.5px] font-medium text-foreground/70">镜像格式</div>
                <div className="flex gap-1.5">
                  {(["img", "bin"] as const).map((value) => (
                    <Button
                      key={value}
                      variant="ghost"
                      size="sm"
                      onPress={() => setExtension(value)}
                      className={`h-8 rounded-xl border px-3 text-[12.5px] ${
                        extension === value
                          ? "border-accent bg-accent/10 font-medium text-accent"
                          : "border-foreground/15 text-foreground/60 hover:border-accent/40"
                      }`}
                    >
                      .{value}
                    </Button>
                  ))}
                </div>
              </div>
              <SwitchOption
                isSelected={exportXml}
                onChange={setExportXml}
                label="回读后生成 rawprogram XML"
                labelClassName="text-[12.5px] text-foreground/70"
              />
              <p className="text-[11.5px] leading-relaxed text-foreground/45">
                XML 只会引用与 GPT 容量逐字节一致的回读文件；GPT 主/备条目会同时导出。
              </p>
            </Card.Content>
          </Card>

          <Card>
            <Card.Header>
              <h2 className="card__title flex items-center gap-2 text-[15px]">
                <ShieldCheck size={16} className="text-accent" /> 刷写选项
              </h2>
            </Card.Header>
            <Card.Content className="flex flex-col gap-3">
              <SwitchOption
                isSelected={autoReboot}
                onChange={setAutoReboot}
                label="完成后自动重启"
                labelClassName="text-[12.5px] text-foreground/70"
              />
              <div className="rounded-xl border border-foreground/10 bg-foreground/[0.03] px-3 py-2.5 text-[11.5px] leading-relaxed text-foreground/55">
                <div className="mb-1 flex items-center gap-1.5 font-medium text-foreground/70">
                  <ShieldCheck size={13} className="text-accent" /> 固定安全门禁
                </div>
                写入和擦除会在后端复核 GPT；关键分区、未知分区、引导类和数据分区按既有规则拒绝。确认词在提交后再次校验。
              </div>
              {outputDir ? (
                <div className="rounded-xl border border-success/20 bg-success/5 px-3 py-2 text-[11.5px] text-foreground/65">
                  <div className="font-medium text-success">最近输出</div>
                  <div className="mt-0.5 break-all">{outputDir}</div>
                  {xmlFiles.length ? <div className="mt-1 text-foreground/50">{xmlFiles.length} 个 XML</div> : null}
                </div>
              ) : null}
            </Card.Content>
          </Card>

          <Card>
            <Card.Header>
              <h2 className="card__title flex items-center gap-2 text-[15px]">
                <Usb size={16} className="text-accent" /> 使用说明
              </h2>
            </Card.Header>
            <Card.Content className="space-y-2 text-[11.5px] leading-relaxed text-foreground/55">
              <p>ADB：读取物理 GPT，适合回读、GPT/XML 备份和分区写入；需要 root。</p>
              <p>Fastboot：读取 getvar 分区表，适合写擦 boot / recovery / init_boot 等受控分区。</p>
              <p>回读使用 dd + adb pull；写入会先推送并核对远端大小；取消在完整落盘后生效。</p>
            </Card.Content>
          </Card>
        </div>
      </div>

      <Card className="mt-4">
        <Card.Header className="flex items-center justify-between">
          <h2 className="card__title flex items-center gap-2 text-[15px]">
            <RefreshCw size={16} className="text-accent" /> 运行日志
          </h2>
          {busy ? <Spinner size="sm" /> : null}
        </Card.Header>
        <Card.Content className="flex flex-col gap-2">
          {busy || progress > 0 ? (
            <ProgressBar value={progress} color={progress >= 100 ? "success" : "accent"} size="md" />
          ) : null}
          <div ref={logRef} className="max-h-64 min-h-32 overflow-auto rounded-xl border border-foreground/10 bg-foreground/[0.02] p-3 font-mono text-[11.5px] leading-relaxed">
            {logs.length === 0 ? (
              <div className="text-foreground/40">操作日志会显示在这里。</div>
            ) : (
              logs.map((line, index) => (
                <div key={`${line.ts}-${index}`} className={
                  line.level === "error" ? "text-danger" :
                  line.level === "warn" ? "text-warning" :
                  line.level === "success" ? "text-success" : "text-foreground/60"
                }>
                  <span className="me-2 text-foreground/35">
                    {new Date(line.ts).toLocaleTimeString("zh-CN", { hour12: false })}
                  </span>
                  {line.text}
                </div>
              ))
            )}
          </div>
        </Card.Content>
      </Card>

      <ConfirmDialog spec={confirmState} onClose={() => setConfirmState(null)} />
    </>
  );
}
