import { useCallback, useEffect, useRef, useState } from "react";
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
  Checkbox,
} from "@heroui/react";
import type { Selection } from "@heroui/react";


import {
  Layers,
  PackageOpen,
  FileArchive,
  FolderOpen,
  FileText,
  Search,
  ScanLine,
  FolderDown,
  Square,
  Trash2,
  Info,
} from "lucide-react";
import { PageEmpty } from "../components/PageEmpty";
import { CheckboxOption } from "../components/Choice";
import { api, onHostEvent } from "../lib/api";
import { clampPercent } from "../lib/percent";
import {
  startDoneWatchdog,
  DoneBuffer,
  OPERATION,
  DONE_TIMEOUT_MESSAGE,
  type DoneWatchdog,
} from "../lib/awaitDone";

interface LogLine {
  level: "info" | "success" | "warn" | "error";
  text: string;
}

interface PayloadDoneEvent {
  ok?: boolean;
  message?: string;
  error?: string;
  outDir?: string;
  operationId?: number;
  operation?: string;
  epoch?: string;
}

interface PayloadPartition {
  name: string;
  sizeReadable: string;
  selected: boolean;
}

interface PayloadMetadata {
  model?: string;
  productName?: string;
  androidVersion?: string;
  versionName?: string;
  securityPatch?: string;
}

type PageStatus = "待机" | "读取中" | "提取中" | "完成" | "已停止" | "失败" | "准备就绪";

const INPUT_PLACEHOLDER = "payload.bin 路径或 OTA 下载链接，无需解压直接提取";
const OUTPUT_PLACEHOLDER = "请选择解包后文件的保存路径文件夹...";

export default function Payload() {
  const [input, setInput] = useState("");
  const [outDir, setOutDir] = useState("");
  const [partitions, setPartitions] = useState<PayloadPartition[]>([]);
  const [metadata, setMetadata] = useState<PayloadMetadata | null>(null);
  const [search, setSearch] = useState("");
  const [status, setStatus] = useState<PageStatus>("待机");
  const [parsing, setParsing] = useState(false);
  const [extracting, setExtracting] = useState(false);
  const [progress, setProgress] = useState(0);
  const [speed, setSpeed] = useState("");
  const [logs, setLogs] = useState<LogLine[]>([]);
  const logRef = useRef<HTMLDivElement>(null);
  const activePayloadRef = useRef<number | null>(null);
  const payloadDoneBufferRef = useRef<DoneBuffer<PayloadDoneEvent>>(new DoneBuffer());
  const watchdogRef = useRef<DoneWatchdog | null>(null);

  const busy = parsing || extracting;

  const pushLog = useCallback((level: LogLine["level"], text: string) => {
    setLogs((l) => [...l.slice(-499), { level, text }]);
  }, []);

  const applyPayloadDone = useCallback(
    (d: PayloadDoneEvent) => {
      watchdogRef.current?.clear();
      watchdogRef.current = null;
      activePayloadRef.current = null;
      if (d.ok === false) {
        setExtracting(false);
        setStatus("失败");
        pushLog("error", `提取失败：${d.error || d.message || "未知错误"}`);
        return;
      }
      if (d.ok === true) {
        setExtracting(false);
        setProgress(100);
        setStatus("完成");
        if (d.outDir) setOutDir(d.outDir);
        pushLog("success", d.message || `所有选中分区提取完成${d.outDir ? ` → ${d.outDir}` : ""}`);
      }
    },
    [pushLog, setExtracting, setOutDir, setProgress, setStatus]
  );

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

  useEffect(() => {
    return onHostEvent((ev) => {
      if (ev.method === "log") {
        const e = ev.args as { level?: string; message?: string; channel?: string };
        if (e?.channel === "payload" || !e?.channel) {
          pushLog((e.level as LogLine["level"]) || "info", e.message || "");
        }
      }
      if (ev.method === "progress") {
        const p = ev.args as { percent?: number; speed?: string; elapsed?: string };
        if (typeof p?.percent === "number") setProgress(clampPercent(p.percent));
        if (typeof p?.speed === "string") setSpeed(p.speed);
      }
      if (ev.method === "payload.done") {
        const d = ev.args as PayloadDoneEvent;
        if (typeof d?.operationId !== "number") return;
        if (activePayloadRef.current === d.operationId) {
          activePayloadRef.current = null;
          applyPayloadDone(d);
        } else {
          payloadDoneBufferRef.current.store(d);
        }
      }
    });
  }, [applyPayloadDone, pushLog]);

  const pickInput = async () => {
    const r = await api.filePick(
      "选择 payload.bin 或 OTA ZIP",
      "payload.bin/zip (*.bin;*.zip)|*.bin;*.zip|所有文件 (*.*)|*.*"
    );
    if (r?.path) {
      setInput(r.path);
      pushLog("success", `已选择文件：${r.path}`);
    }
  };

  const pickOutput = async () => {
    const r = await api.folderPick("选择输出文件夹");
    if (r?.path) {
      setOutDir(r.path);
      pushLog("success", `输出目录：${r.path}`);
    }
  };

  const readInfo = async () => {
    if (!input.trim()) {
      pushLog("warn", "请输入路径或 URL（也可点击浏览选择 payload.bin / OTA ZIP）");
      return;
    }
    setParsing(true);
    setProgress(0);
    setSpeed("");
    setStatus("读取中");
    setPartitions([]);
    setMetadata(null);
    pushLog("info", "正在读取包信息...");
    try {
      const r = await api.payloadParse(input.trim());
      if (!r.ok) {
        throw new Error(r.error || "读取失败");
      }
      const list = r.partitions ?? [];
      setPartitions(list.map((p) => ({ ...p, selected: true })));
      setMetadata(r.metadata ?? null);
      pushLog(
        "success",
        r.isGenericZip
          ? `检测到通用 ZIP 包，共 ${list.length} 个文件条目`
          : `读取完成: 共 ${list.length} 个分区`
      );
      const m = r.metadata;
      if (m && (m.productName || m.androidVersion || m.versionName || m.securityPatch)) {
        if (m.model) pushLog("info", `手机机型：${m.model}`);
        if (m.productName) pushLog("info", `设备代号：${m.productName}`);
        if (m.androidVersion) pushLog("info", `安卓版本：${m.androidVersion}`);
        if (m.versionName) pushLog("info", `版本信息：${m.versionName}`);
        if (m.securityPatch) pushLog("info", `安全补丁：${m.securityPatch}`);
      } else {
        pushLog("info", "未解析到版本信息[跳过解析]");
      }
      setStatus("准备就绪");
    } catch (e) {
      pushLog("error", `读取信息失败：${(e as Error).message}`);
      setStatus("失败");
    }
    setParsing(false);
  };

  const extract = async () => {
    if (partitions.length === 0) {
      pushLog("warn", "请先点击“读取信息”");
      return;
    }
    const names = partitions.filter((p) => p.selected).map((p) => p.name);
    if (names.length === 0) {
      pushLog("warn", "请选择要导出的分区");
      return;
    }
    if (!outDir.trim()) {
      pushLog("info", "未选择输出目录，将使用默认 output 目录");
    }
    activePayloadRef.current = null;
    setExtracting(true);
    setProgress(0);
    setSpeed("");
    setStatus("提取中");
    try {
      const ack = await api.payloadExtract({
        input: input.trim(),
        outDir: outDir.trim() || undefined,
        names,
      });
      if (!ack?.ok) throw new Error(ack?.error || "提取任务提交失败");
      if (typeof ack.operationId !== "number") {
        throw new Error("后端未返回任务标识，无法确认完成状态");
      }
      activePayloadRef.current = ack.operationId;
      const buffered = payloadDoneBufferRef.current.take({
        operation: OPERATION.payload,
        operationId: ack.operationId,
      });
      // Drop leftovers from the superseded task before arming the watchdog.
      payloadDoneBufferRef.current.clear();
      if (buffered) {
        activePayloadRef.current = null;
        applyPayloadDone(buffered);
      } else {
        watchdogRef.current?.clear();
        watchdogRef.current = startDoneWatchdog("payload", () => {
          watchdogRef.current = null;
          activePayloadRef.current = null;
          setExtracting(false);
          setStatus("失败");
          pushLog("warn", DONE_TIMEOUT_MESSAGE);
          void api.payloadCancel().catch(() => undefined);
        });
      }
      pushLog("info", "提取任务已提交，等待后台完成...");
    } catch (e) {
      setExtracting(false);
      pushLog("error", `提取镜像失败：${(e as Error).message}`);
      setStatus("失败");
    }
  };

  const stop = async () => {
    try {
      await api.payloadCancel();
      pushLog("warn", "已发送停止请求");
    } catch (e) {
      pushLog("error", `停止失败：${(e as Error).message}`);
    }
  };

  const filtered = partitions.filter((p) =>
    p.name.toLowerCase().includes(search.trim().toLowerCase())
  );

  const selectedCount = partitions.filter((p) => p.selected).length;
  const allSelected = partitions.length > 0 && selectedCount === partitions.length;

  const selectedKeys: Selection =
    partitions.length > 0 && selectedCount === partitions.length
      ? "all"
      : new Set(partitions.filter((p) => p.selected).map((p) => p.name));

  const toggleAll = () =>
    setPartitions((ps) => ps.map((p) => ({ ...p, selected: !allSelected })));

  const onSelectionChange = (keys: Selection) =>
    setPartitions((ps) =>
      ps.map((p) => ({
        ...p,
        selected: keys === "all" ? true : (keys as Set<string>).has(p.name),
      }))
    );

  const statusColor: "default" | "success" | "warning" | "danger" =
    status === "提取中" || status === "读取中"
      ? "warning"
      : status === "完成"
        ? "success"
        : status === "失败"
          ? "danger"
          : "default";

  const metaRows: [string, string][] = metadata
    ? [
        ["手机机型", metadata.model || "-"],
        ["设备代号", metadata.productName || "-"],
        ["安卓版本", metadata.androidVersion || "-"],
        ["版本信息", metadata.versionName || "-"],
        ["安全补丁", metadata.securityPatch || "-"],
      ]
    : [];

  return (
    <div className="mx-auto max-w-[1400px] px-6 py-6">
      {/* Header */}
      <div className="mb-6 flex items-start justify-between">
        <div>
          <h1 className="page-title">Payload</h1>
          <p className="page-subtitle">
            payload.bin 分区提取 · 本地/云端 payload.bin 提取镜像
          </p>
        </div>
        <Chip color={statusColor} variant="soft" size="md">
          {status}
        </Chip>
      </div>

      <div className="flex min-h-0 flex-1 flex-col gap-4">
        <div className="grid grid-cols-[minmax(0,1fr)_320px] gap-4">
          {/* Primary column: partition list (main action area) */}
          <Card className="flex min-w-0 flex-col">
            <Card.Header className="flex items-center justify-between gap-2">
              <div className="flex items-center gap-3">
                <h2 className="card__title flex items-center gap-2 text-[15px]">
                  <Layers size={16} className="text-accent" /> 分区列表
                </h2>
                <CheckboxOption isSelected={allSelected} onChange={toggleAll} aria-label="选择" className="gap-1.5 text-[12px] text-foreground/60">
                  全选
                </CheckboxOption>
                <span className="text-[12px] text-foreground/45">
                  已选 {selectedCount} / {partitions.length}
                </span>
              </div>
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
                  icon={<PackageOpen size={22} />}
                  title={partitions.length === 0 ? "未读取到分区" : "无匹配条目"}
                  hint={
                    partitions.length === 0
                      ? "选择包源后点击「读取信息」"
                      : "换个关键词试试"
                  }
                />
              ) : (
                <Table>
                  <Table.ScrollContainer className="overflow-y-auto">
                    <Table.Content
                      aria-label="分区列表"
                      className="text-[12.5px]"
                      selectedKeys={selectedKeys}
                      selectionMode="multiple"
                      onSelectionChange={onSelectionChange}
                    >
                      <Table.Header>
                        <Table.Column className="w-10 pe-0" aria-label="选择" />
                        <Table.Column isRowHeader>名称</Table.Column>
                        <Table.Column>大小</Table.Column>
                      </Table.Header>
                      <Table.Body>
                        {filtered.map((p) => (
                          <Table.Row key={p.name} id={p.name} className="text-[12.5px]">
                            <Table.Cell className="pe-0">
                              <Checkbox aria-label={`选择 ${p.name}`} slot="selection">
                                <Checkbox.Content>
                                  <Checkbox.Control>
                                    <Checkbox.Indicator />
                                  </Checkbox.Control>
                                </Checkbox.Content>
                              </Checkbox>
                            </Table.Cell>
                            <Table.Cell className="font-medium">{p.name}</Table.Cell>
                            <Table.Cell className="text-foreground/60">{p.sizeReadable}</Table.Cell>
                          </Table.Row>
                        ))}
                      </Table.Body>
                    </Table.Content>
                  </Table.ScrollContainer>
                </Table>
              )}
            </Card.Content>
            <Card.Footer className="flex items-center gap-4 border-t border-foreground/10">
              <Button variant="danger" size="sm" onPress={stop} isDisabled={!busy}>
                <Square size={13} />
                停止
              </Button>
              <Button
                variant="primary"
                size="md"
                className="ml-auto"
                onPress={extract}
                isPending={extracting}
                isDisabled={busy || partitions.length === 0}
              >
                <FolderDown size={15} />
                提取选定
              </Button>
            </Card.Footer>
          </Card>

          {/* Right column: package source and output (≤320px configuration narrow column) */}
          <Card>
            <Card.Header>
              <h2 className="card__title flex items-center gap-2 text-[15px]">
                <PackageOpen size={16} className="text-accent" /> 包源与输出
              </h2>
            </Card.Header>
            <Card.Content className="flex flex-col gap-4">
              <div className="flex items-end gap-2">
                <TextField value={input} onChange={setInput} className="min-w-0 flex-1">
                  <Label>包源：路径或 OTA URL</Label>
                  <Input placeholder={INPUT_PLACEHOLDER} />
                </TextField>
                <Button variant="ghost" size="sm" onPress={pickInput} className="shrink-0">
                  <FileArchive size={14} />
                  浏览
                </Button>
              </div>

              <div className="flex items-end gap-2">
                <TextField value={outDir} onChange={setOutDir} isReadOnly className="min-w-0 flex-1">
                  <Label>解包输出目录</Label>
                  <Input placeholder={OUTPUT_PLACEHOLDER} />
                </TextField>
                <Button variant="ghost" size="sm" onPress={pickOutput} className="shrink-0">
                  <FolderOpen size={14} />
                  选择
                </Button>
              </div>

              <Button
                variant="secondary"
                size="md"
                fullWidth
                onPress={readInfo}
                isPending={parsing}
                isDisabled={busy}
              >
                <ScanLine size={15} />
                读取信息
              </Button>

              {metaRows.length > 0 && (
                <div className="rounded-2xl border border-foreground/10 bg-surface p-3">
                  <div className="mb-1.5 flex items-center gap-1.5 text-[12.5px] font-semibold">
                    <Info size={13} className="text-accent" /> 版本信息
                  </div>
                  {metaRows.map(([k, v]) => (
                    <div
                      key={k}
                      className="flex items-baseline justify-between border-b border-foreground/5 py-1 last:border-0"
                    >
                      <span className="text-[11.5px] text-foreground/50">{k}</span>
                      <span className="max-w-[60%] truncate text-[11.5px] font-medium">{v}</span>
                    </div>
                  ))}
                </div>
              )}
            </Card.Content>
          </Card>
        </div>

        {/* Full-width bottom log strip */}
        <Card className="shrink-0">
          <Card.Header className="flex items-center gap-4">
            <h2 className="card__title flex items-center gap-2 text-[15px]">
              <FileText size={16} className="text-accent" /> 日志
            </h2>
            <div className="flex min-w-0 flex-1 items-center gap-3">
              <ProgressBar
                value={progress}
                color={progress >= 100 ? "success" : "accent"}
                size="sm"
                className="min-w-24 flex-1"
              />
              <span className="shrink-0 text-[12px] font-medium text-foreground/55">
                {progress > 0 ? `${progress.toFixed(0)}%` : "待机"}
              </span>
              {speed && <span className="shrink-0 text-[12px] text-foreground/45">{speed}</span>}
            </div>
            <Tooltip delay={0}><Button
              variant="ghost"
              size="sm"
              isIconOnly
              onPress={() => setLogs([])}
              aria-label="清空日志"
            >
              <Trash2 size={14} />
            </Button><Tooltip.Content><p>清空日志</p></Tooltip.Content></Tooltip>
          </Card.Header>
          <Card.Content className="p-0">
            <div
              ref={logRef}
              className="mono-log h-48 overflow-y-auto rounded-b-2xl border-t border-foreground/10 bg-foreground/[0.03] p-3 text-[11.5px] leading-relaxed"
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
          </Card.Content>
        </Card>
      </div>
    </div>
  );
}
