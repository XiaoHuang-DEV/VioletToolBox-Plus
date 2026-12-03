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
  SearchField,
} from "@heroui/react";


import {
  FolderOpen,
  FileBox,
  FileText,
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
  CheckSquare,
  SquareDashed,
} from "lucide-react";
import { PageEmpty } from "../components/PageEmpty";
import { SwitchOption } from "../components/Choice";
import { api, onHostEvent } from "../lib/api";
import { clampPercent } from "../lib/percent";
import {
  startDoneWatchdog,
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

interface PartitionRow {
  name: string;
  lun: string;
  start: string;
  end: string;
  size: string;
  file: string;
}

interface XmlFileItem {
  name: string;
  path: string;
  selected: boolean;
}

interface EdlDoneEvent {
  ok: boolean;
  error?: string;
  operationId?: number;
}

export default function VisualFlash() {
  const [devprg, setDevprg] = useState("");
  const [digest, setDigest] = useState("");

  const [romPath, setRomPath] = useState("");
  const [romKind, setRomKind] = useState<"unknown" | "official" | "thirdparty">("unknown");
  const [xmlFiles, setXmlFiles] = useState<XmlFileItem[]>([]);
  const [imagesPath, setImagesPath] = useState("");
  const [expectedProduct, setExpectedProduct] = useState("");

  const [port, setPort] = useState<string | null>(null);
  const [portBusy, setPortBusy] = useState(false);
  const [busy, setBusy] = useState(false);
  const [progress, setProgress] = useState(0);
  const [confirmState, setConfirmState] = useState<ConfirmSpec | null>(null);
  const [search, setSearch] = useState("");
  const [partitions, setPartitions] = useState<PartitionRow[]>([]);
  const [selectedKeys, setSelectedKeys] = useState<Set<string>>(new Set());
  const [logs, setLogs] = useState<LogLine[]>([]);
  const logRef = useRef<HTMLDivElement>(null);
  const edlDoneRef = useRef<{ id: number; resolve: (ev: EdlDoneEvent) => void } | null>(null);
  const edlDoneBufferRef = useRef<DoneBuffer<EdlDoneEvent>>(new DoneBuffer());

  const [opts, setOpts] = useState({
    protectLun5: true,
    skipPatch: false,
    autoReboot: false,
    exportXml: false,
  });

  const pushLog = useCallback((level: LogLine["level"], text: string) => {
    setLogs((l) => [...l.slice(-499), { level, text, ts: Date.now() }]);
  }, []);

  const runEdlTask = useCallback(
    async (startText: string, successText: string, submit: () => Promise<unknown>) => {
      setBusy(true);
      pushLog("info", startText);
      let resolveDone!: (ev: EdlDoneEvent) => void;
      let rejectDone!: (err: Error) => void;
      const done = new Promise<EdlDoneEvent>((resolve, reject) => {
        resolveDone = resolve;
        rejectDone = reject;
      });
      let operationId: number | undefined;
      let watchdog: DoneWatchdog | undefined;
      try {
        const ack = (await submit()) as { operationId?: number } | undefined;
        operationId = ack?.operationId;
        if (typeof operationId !== "number") {
          throw new Error("后端未返回任务标识，无法确认完成状态");
        }
        const buffered = edlDoneBufferRef.current.take({ operationId });
        // Drop leftovers from the superseded task before waiting on this one.
        edlDoneBufferRef.current.clear();
        if (buffered) {
          resolveDone(buffered);
        } else {
          edlDoneRef.current = { id: operationId, resolve: resolveDone };
          watchdog = startDoneWatchdog("edl", () => {
            pushLog("warn", DONE_TIMEOUT_MESSAGE);
            void api.edlStop().catch(() => undefined);
            rejectDone(new Error(DONE_TIMEOUT_MESSAGE));
          });
        }
        const result = await done;
        if (!result.ok) throw new Error(result.error || "后台任务失败");
        pushLog("success", successText);
      } catch (e) {
        pushLog("error", `${successText.replace(/完成$/, "")}失败：${(e as Error).message}`);
      } finally {
        watchdog?.clear();
        if (operationId !== undefined) {
          edlDoneBufferRef.current.remove({ operationId });
          if (edlDoneRef.current?.id === operationId) edlDoneRef.current = null;
        }
        setBusy(false);
      }
    },
    [pushLog]
  );

  useEffect(() => {
    logRef.current?.scrollTo({ top: logRef.current.scrollHeight });
  }, [logs]);

  useEffect(() => {
    return onHostEvent((ev) => {
      if (ev.method === "log") {
        const e = ev.args as { level?: string; message?: string; channel?: string };
        if (e?.channel === "edl" || !e?.channel) {
          pushLog((e.level as LogLine["level"]) || "info", e.message || "");
        }
      }
      if (ev.method === "progress") {
        const p = ev.args as { percent?: number };
        if (typeof p?.percent === "number") setProgress(clampPercent(p.percent));
      }
      if (ev.method === "edl.done") {
        const result = ev.args as EdlDoneEvent;
        if (typeof result.operationId !== "number") return;
        if (edlDoneRef.current?.id === result.operationId) {
          const resolve = edlDoneRef.current.resolve;
          edlDoneRef.current = null;
          resolve(result);
        } else {
          edlDoneBufferRef.current.store(result);
        }
      }
    });
  }, [pushLog]);

  const pickFile = async (
    setter: (v: string) => void,
    title: string,
    filter: string
  ) => {
    const r = await api.filePick(title, filter);
    if (r?.path) setter(r.path);
  };

  const requirePort = (): string | null => {
    if (!port) {
      pushLog("warn", "请先检测 9008 端口");
      return null;
    }
    return port;
  };

  // ---------- Port detection (header status group) ----------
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

  // ---------- Enter Firehose (left side column primary button) ----------
  const enterFirehose = async () => {
    if (!requirePort()) return;
    if (!devprg) {
      pushLog("warn", "请先选择设备编程器 devprg*.mbn 文件");
      return;
    }
    setBusy(true);
    setProgress(0);
    try {
      const r = await api.invoke<{ ok: boolean; error?: string }>("edl.enterFirehose", {
        port,
        devprg,
        digest: digest || null,
      });
      if (r.ok) {
        pushLog("success", "Firehose 会话已建立");
      } else {
        pushLog("error", r.error || "进入 Firehose 失败");
      }
    } catch (e) {
      pushLog("error", `进入 Firehose 失败：${(e as Error).message}`);
    }
    setBusy(false);
  };

  // ---------- ROM package loading ----------
  const loadRomResult = (r: {
    romPath: string;
    imagesPath: string;
    isThirdParty: boolean;
    xmlFiles: { name: string; path: string }[];
  }) => {
    setRomPath(r.romPath);
    setRomKind(r.isThirdParty ? "thirdparty" : "official");
    setXmlFiles((r.xmlFiles || []).map((x) => ({ ...x, selected: false })));
    setImagesPath(r.imagesPath || "");
    pushLog(
      "success",
      `ROM 包已加载：${r.romPath}（${r.isThirdParty ? "第三方包" : "官方包"}，${r.xmlFiles?.length ?? 0} 个 rawprogram XML）`
    );
  };

  const pickRomFolder = async () => {
    const r = await api.folderPick("选择 ROM 文件夹");
    if (!r?.path) return;
    setBusy(true);
    pushLog("info", `正在识别 ROM 目录：${r.path} ...`);
    try {
      const res = await api.vfLoadRomFolder(r.path);
      loadRomResult(res);
      // The folder path always reports isThirdParty=false and classification is off, so official/third-party badges are hidden.
      setRomKind("unknown");
    } catch (e) {
      pushLog("error", `ROM 目录识别失败：${(e as Error).message}`);
    }
    setBusy(false);
  };

  const pickRomFile = async () => {
    const r = await api.filePick("选择 OFP 或 OPS 加密 ROM 文件", "ROM 文件 (*.ofp;*.ops)|*.ofp;*.ops|所有文件 (*.*)|*.*");
    if (!r?.path) return;
    setBusy(true);
    pushLog("info", `正在解密解压 ROM 包：${r.path} ...`);
    try {
      const res = await api.vfLoadRomFile(r.path);
      loadRomResult(res);
    } catch (e) {
      pushLog("error", `ROM 解密解压失败：${(e as Error).message}`);
    }
    setBusy(false);
  };

  const setXmlSelected = (path: string, selected: boolean) =>
    setXmlFiles((xs) => xs.map((x) => (x.path === path ? { ...x, selected } : x)));

  // ---------- Partition table preview ----------
  const loadXmlPreview = async () => {
    const r = await api.filePick("选择 rawprogram XML 文件", "XML 文件 (*.xml)|*.xml");
    if (!r?.path) return;
    pushLog("info", `解析分区表：${r.path}`);
    try {
      const parsed = await api.invoke<PartitionRow[]>("edl.parseXml", { path: r.path });
      setPartitions(parsed || []);
      setSelectedKeys(new Set());
      pushLog("success", `解析到 ${parsed?.length ?? 0} 个分区`);
    } catch (e) {
      pushLog("error", `分区解析失败：${(e as Error).message}`);
    }
  };

  const selectedPartitions = () => partitions.filter((p) => selectedKeys.has(p.name));

  // ---------- Partition operations (real EdlService long tasks) ----------
  const readTable = async () => {
    const p = requirePort();
    if (!p) return;
    setBusy(true);
    pushLog("info", "等待 EDL 端口，读取设备分区表...");
    try {
      const parts = await api.edlReadTable(p);
      setPartitions(parts || []);
      setSelectedKeys(new Set());
      pushLog("success", `读取到 ${parts?.length ?? 0} 个分区`);
    } catch (e) {
      pushLog("error", `读取分区表失败：${(e as Error).message}`);
    }
    setBusy(false);
  };

  const backupSelected = async () => {
    const p = requirePort();
    if (!p) return;
    const sel = selectedPartitions();
    if (sel.length === 0) {
      pushLog("warn", "未选择任何分区");
      return;
    }
    const dest = await api.folderPick("选择备份输出文件夹");
    if (!dest?.path) return;
    await runEdlTask(`开始备份 ${sel.length} 个选定分区 -> ${dest.path} ...`, "备份完成", () =>
      api.edlBackupPartitions({
        port: p,
        partitions: sel,
        destDir: dest.path,
        exportXml: opts.exportXml,
      })
    );
  };

  const flashSelected = async () => {
    const p = requirePort();
    if (!p) return;
    const sel = selectedPartitions();
    if (sel.length === 0) {
      pushLog("warn", "未选择任何分区");
      return;
    }
    // Destructive op: confirmation dialog (backend also gates confirm=FLASH-BOOT).
    setConfirmState({
      title: `刷入 ${sel.length} 个选定分区`,
      description:
        `将向设备刷写以下分区镜像：\n${sel.slice(0, 8).map((x) => `  · ${x.name}`).join("\n")}${sel.length > 8 ? `\n  · ... 等共 ${sel.length} 个` : ""}\n\n` +
        `⚠️ 刷写覆盖分区内容，镜像不匹配可能导致设备无法开机。\n关键分区已被工具锁定拒绝刷写。`,
      confirmText: "FLASH-BOOT",
      action: () =>
        runEdlTask(`开始刷写 ${sel.length} 个选定分区...`, "刷写完成", () =>
          api.edlFlashSelected({
            port: p,
            partitions: sel,
            imagesPath: imagesPath || undefined,
            options: {
              protectLun5: opts.protectLun5,
              skipPatch: opts.skipPatch,
              autoReboot: opts.autoReboot,
            },
            confirm: "FLASH-BOOT",
          })
        ),
    });
  };

  const eraseSelected = async () => {
    const p = requirePort();
    if (!p) return;
    const sel = selectedPartitions();
    if (sel.length === 0) {
      pushLog("warn", "未选择任何分区");
      return;
    }
    // Destructive op: confirmation dialog (backend also gates confirm=ERASE; locked critical partitions are rejected).
    setConfirmState({
      title: `擦除 ${sel.length} 个选定分区`,
      description:
        `将擦除以下分区：\n${sel.slice(0, 8).map((x) => `  · ${x.name}`).join("\n")}${sel.length > 8 ? `\n  · ... 等共 ${sel.length} 个` : ""}\n\n` +
        `⚠️ 擦除后数据不可恢复，擦除不当会导致黑砖！\n关键/引导分区已被工具锁定拒绝擦除。`,
      confirmText: "ERASE",
      action: () =>
        (async () => {
          pushLog("warn", `开始擦除 ${sel.length} 个选定分区（不可恢复）...`);
          await runEdlTask(`正在擦除 ${sel.length} 个选定分区...`, "擦除完成", () =>
            api.edlErasePartitions({ port: p, partitions: sel, confirm: "ERASE" })
          );
        })(),
    });
  };

  const startFlash = async () => {
    if (!devprg || !digest) {
      pushLog("warn", "开始刷入需先加载 DevPrg 和 Digest 文件（必选）");
      return;
    }
    const sel = selectedPartitions();
    if (sel.length === 0) {
      pushLog("warn", "未选择任何分区");
      return;
    }
    const requiresBinding = ougaRequiresProductBinding(sel.map((x) => x.name));
    const productCode = expectedProduct.trim();
    if (requiresBinding && !productCode) {
      pushLog(
        "error",
        "所选包含引导类分区（abl/xbl/xbl_config/aop/tz/hyp/keymaster/bootloader 等），必须填写机型/项目号（expectedProduct），已阻断提交"
      );
      return;
    }
    // Destructive op: confirmation dialog (backend also gates confirm=FLASH-ROM).
    setConfirmState({
      title: "开始完整刷入流程",
      description:
        `将进入 Firehose 并执行完整刷写：GPT -> 普通分区 -> Patch XML（${sel.length} 个分区）。\n\n` +
        `⚠️ 完整刷写会覆盖关键分区，固件与机型不匹配可能导致设备无法开机；\n刷写过程中请勿断开数据线/断电。`,
      confirmText: "FLASH-ROM",
      confirmLabel: "开始刷入",
      action: () =>
        (async () => {
          setProgress(0);
          await runEdlTask(
            "开始完整刷入流程（进入 Firehose -> GPT -> 普通分区 -> Patch XML）...",
            "所有操作完成",
            () =>
              api.edlFlashRom({
                devprg,
                digest,
                partitions: sel,
                options: {
                  protectLun5: opts.protectLun5,
                  skipPatch: opts.skipPatch,
                  autoReboot: opts.autoReboot,
                },
                xmls: xmlFiles.filter((x) => x.selected).map((x) => ({ name: x.name, path: x.path })),
                imagesPath: imagesPath || undefined,
                expectedProduct: requiresBinding ? productCode : undefined,
                confirm: "FLASH-ROM",
              })
          );
        })(),
    });
  };

  const stopTask = async () => {
    try {
      await api.edlStop();
      pushLog("info", "正在停止当前操作...");
    } catch (e) {
      pushLog("warn", `停止信号发送失败：${(e as Error).message}`);
    }
  };

  const filtered = partitions.filter((p) =>
    p.name.toLowerCase().includes(search.toLowerCase())
  );

  const onSelectionChange = (keys: "all" | Set<unknown>) =>
    setSelectedKeys(
      keys === "all" ? new Set(partitions.map((p) => p.name)) : new Set([...keys].map(String))
    );

  // Compact config row: input flex-1, browse button right-aligned on the same row.
  const compactField = (
    label: string,
    value: string,
    onChange: (v: string) => void,
    browse: () => void
  ) => (
    <div className="flex items-end gap-2">
      <TextField value={value} onChange={onChange} isReadOnly className="min-w-0 flex-1">
        <Label>{label}</Label>
        <Input placeholder="选择文件" />
      </TextField>
      <Button variant="ghost" size="sm" onPress={browse} className="shrink-0">
        浏览
      </Button>
    </div>
  );

  return (
    <div className="mx-auto flex max-w-[1400px] flex-col gap-4 px-6 py-6">
      {/* Header: title | status group + detected port */}
      <div className="flex items-start justify-between">
        <div>
          <h1 className="page-title">可视刷写</h1>
          <p className="page-subtitle">
            Firehose 可视化分区读写 · 备份 · 擦除 · ROM 刷入
          </p>
        </div>
        <div className="flex items-center gap-3">
          <Chip color={port ? "success" : "default"} variant="soft" size="md">
            {port ? `9008端口：${port}` : "9008端口：未检测到"}
          </Chip>
          <Button variant="secondary" size="sm" onPress={detectPort} isDisabled={portBusy}>
            <Search size={14} />
            检测端口
          </Button>
        </div>
      </div>

      <div className="grid grid-cols-[320px_minmax(0,1fr)] gap-4">
        {/* Left side column: Firehose config + ROM package */}
        <Card>
          <Card.Header>
            <h2 className="card__title flex items-center gap-2 text-[15px]">
              <Cpu size={16} className="text-accent" /> 刷写配置
            </h2>
          </Card.Header>
          <Card.Content className="flex flex-col gap-3">
            {compactField(
              "devprg*.mbn 设备编程器",
              devprg,
              setDevprg,
              () => pickFile(setDevprg, "选择设备编程器", "MBM 文件 (*.mbn)|*.mbn|所有文件 (*.*)|*.*")
            )}
            {compactField(
              "摘要 *.bin（必选）",
              digest,
              setDigest,
              () => pickFile(setDigest, "选择摘要文件", "BIN 文件 (*.bin)|*.bin|所有文件 (*.*)|*.*")
            )}

            <Button variant="primary" fullWidth size="md" onPress={enterFirehose} isDisabled={busy || !devprg || !port}>
              <Upload size={15} />
              进入 Firehose
            </Button>

            <div className="my-1 h-px bg-foreground/10" />

            <div className="flex items-center justify-between">
              <span className="text-[13px] font-semibold">ROM 包</span>
              {romPath && romKind !== "unknown" && (
                <span className="text-[12px] text-foreground/50">
                  {romKind === "thirdparty" ? "第三方包" : "官方包"}
                </span>
              )}
            </div>
            <div className="flex gap-2">
              <Button variant="secondary" size="sm" className="flex-1" onPress={pickRomFolder}>
                <FolderOpen size={13} />
                ROM 文件夹
              </Button>
              <Button variant="secondary" size="sm" className="flex-1" onPress={pickRomFile}>
                <FileBox size={13} />
                OFP / OPS
              </Button>
            </div>
            <TextField value={romPath} onChange={setRomPath} isReadOnly>
              <Label>ROM 路径</Label>
              <Input placeholder="未加载" />
            </TextField>

            <div>
              <div className="mb-1.5 flex items-center justify-between">
                <span className="text-[12.5px] font-medium text-foreground/70">
                  rawprogram XML（{xmlFiles.length}）
                </span>
                <div className="flex gap-1">
                  <Button
                    variant="ghost"
                    size="sm"
                    onPress={() => setXmlFiles((xs) => xs.map((x) => ({ ...x, selected: true })))}
                  >
                    <CheckSquare size={12} />
                    全选
                  </Button>
                  <Button
                    variant="ghost"
                    size="sm"
                    onPress={() => setXmlFiles((xs) => xs.map((x) => ({ ...x, selected: false })))}
                  >
                    <SquareDashed size={12} />
                    全不选
                  </Button>
                </div>
              </div>
              <div className="max-h-32 overflow-auto rounded-xl border border-foreground/10 p-2">
                {xmlFiles.length === 0 ? (
                  <p className="py-2 text-center text-[12px] text-foreground/35">加载 ROM 包后显示</p>
                ) : (
                  xmlFiles.map((x) => (
                    <Checkbox
                      key={x.path}
                      isSelected={x.selected}
                      onChange={() => setXmlSelected(x.path, !x.selected)}
                      aria-label="选择应用"
                      className="w-full gap-2 rounded-lg px-1.5 py-1 text-[12px] hover:bg-accent/5"
                    >
                      <Checkbox.Content>
                        <Checkbox.Control>
                          <Checkbox.Indicator />
                        </Checkbox.Control>
                        <span className="truncate text-foreground/75">{x.name}</span>
                      </Checkbox.Content>
                    </Checkbox>
                  ))
                )}
              </div>
            </div>

            <Button variant="ghost" size="sm" onPress={loadXmlPreview}>
              <Database size={13} />
              加载 XML 预览分区表
            </Button>

            <div>
              <Label>机型/项目号（expectedProduct）</Label>
              <TextField value={expectedProduct} onChange={setExpectedProduct} className="mt-1.5 w-full">
                <Input placeholder="如 casablanca / 项目代号" />
              </TextField>
              <p className="mt-1 text-[12px] text-foreground/50">
                含引导类分区（abl/xbl/xbl_config/aop/tz/hyp/keymaster/bootloader 等）的整包必填，用于与包内/设备项目号比对；纯数据分区包（仅 super/userdata 等）可留空。
              </p>
            </div>

            <div className="my-1 h-px bg-foreground/10" />

            <div className="flex flex-col gap-2">
              {(
                [
                  { key: "protectLun5", label: "保护 LUN5（跳过用户数据区）", pending: false },
                  { key: "skipPatch", label: "跳过 Patch XML", pending: false },
                  { key: "autoReboot", label: "刷后自动重启", pending: false },
                  { key: "exportXml", label: "备份后导出 rawprogram XML", pending: false },
                ] as const
              ).map((o) => (
                <Tooltip key={o.key} delay={0} isDisabled={!o.pending}>
                  <div>
                    <SwitchOption
                      label={o.label}
                      labelClassName={
                        o.pending
                          ? "text-[12px] text-foreground/35"
                          : "text-[12px] text-foreground/70"
                      }
                      isSelected={opts[o.key]}
                      onChange={(v) => setOpts((s) => ({ ...s, [o.key]: v }))}
                      isDisabled={o.pending}
                    />
                  </div>
                  <Tooltip.Content><p>当前版本后端未生效</p></Tooltip.Content>
                </Tooltip>
              ))}
            </div>
          </Card.Content>
        </Card>

        {/* Main column: partition table (core area) */}
        <Card className="flex min-w-0 flex-col">
          <Card.Header className="flex items-center justify-between gap-2">
            <h2 className="card__title flex items-center gap-2 text-[15px]">
              <Database size={16} className="text-accent" /> 分区表
              <Chip color="default" variant="soft" size="sm">
                已选 {selectedPartitions().length} 个
              </Chip>
            </h2>
            <div className="w-52"><SearchField value={search} onChange={setSearch} className="w-full"><SearchField.Group><SearchField.Input placeholder="搜索分区名称" /><SearchField.ClearButton /></SearchField.Group></SearchField></div>
          </Card.Header>
          <Card.Content className="min-h-0 flex-1 overflow-auto">
            {filtered.length === 0 ? (
              <PageEmpty
                icon={<Database size={22} />}
                title={partitions.length === 0 ? "未读取到分区" : "无匹配分区"}
                hint={
                  partitions.length === 0
                    ? "加载 XML 预览或连接设备读取分区表"
                    : "换个关键词试试"
                }
              />
            ) : (
              <Table aria-label="分区表">
                <Table.ScrollContainer>
                  <Table.Content
                    selectionMode="multiple"
                    className="min-w-[640px] text-[12.5px]"
                    selectedKeys={selectedKeys}
                    onSelectionChange={onSelectionChange}
                  >
                    <Table.Header>
                      <Table.Column isRowHeader>名称</Table.Column>
                      <Table.Column>LUN</Table.Column>
                      <Table.Column>起始</Table.Column>
                      <Table.Column>大小</Table.Column>
                      <Table.Column>文件</Table.Column>
                    </Table.Header>
                    <Table.Body items={filtered}>
                      {(p) => (
                        <Table.Row id={p.name}>
                          <Table.Cell className="font-medium">{p.name}</Table.Cell>
                          <Table.Cell className="text-foreground/60">{p.lun}</Table.Cell>
                          <Table.Cell className="text-foreground/60">{p.start}</Table.Cell>
                          <Table.Cell className="text-foreground/60">{p.size}</Table.Cell>
                          <Table.Cell className="max-w-40 truncate text-foreground/60">{p.file}</Table.Cell>
                        </Table.Row>
                      )}
                    </Table.Body>
                  </Table.Content>
                </Table.ScrollContainer>
              </Table>
            )}
          </Card.Content>
          <Card.Footer className="flex flex-col gap-2 border-t border-foreground/10">
            <div className="flex flex-wrap items-center gap-2">
              <Button variant="secondary" size="sm" onPress={readTable} isDisabled={busy}>
                <Database size={13} />
                读分区表
              </Button>
              <Button variant="secondary" size="sm" onPress={backupSelected} isDisabled={busy}>
                <Save size={13} />
                备份选定
              </Button>
              <Button variant="primary" size="sm" onPress={flashSelected} isDisabled={busy}>
                <PenLine size={13} />
                写入选定
              </Button>
              {/* Dangerous actions separated from primary actions: divider + pushed to the end of the group */}
              <div className="mx-1 h-5 w-px bg-foreground/15" />
              <Button variant="danger" size="sm" onPress={eraseSelected} isDisabled={busy}>
                <Eraser size={13} />
                擦除选定
              </Button>
              <Button variant="ghost" size="sm" onPress={stopTask}>
                <Square size={13} />
                停止
              </Button>
            </div>
            <div className="h-px bg-foreground/10" />
            <Button variant="primary" size="md" fullWidth onPress={startFlash} isDisabled={busy || !port}>
              <Play size={15} />
              开始刷入
            </Button>
          </Card.Footer>
        </Card>
      </div>

      {/* Bottom full-width log bar */}
      <div className="shrink-0 overflow-hidden rounded-2xl border border-foreground/10 bg-foreground/[0.03]">
        <div className="flex items-center justify-between px-3 pt-2">
          <span className="flex items-center gap-2 text-[13px] font-semibold">
            <FileText size={14} className="text-accent" /> 日志
          </span>
          <Tooltip delay={0}><Button
            variant="ghost"
            size="sm"
            isIconOnly
            onPress={() => setLogs([])}
            aria-label="清空日志"
          >
            <Trash2 size={14} />
          </Button><Tooltip.Content><p>清空日志</p></Tooltip.Content></Tooltip>
        </div>
        <div
          ref={logRef}
          className="mono-log h-44 overflow-y-auto p-3 text-[11.5px] leading-relaxed"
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

      {/* Bottom: progress */}
      <div className="flex items-center gap-4 rounded-2xl border border-foreground/10 bg-surface p-3">
        <div className="flex-1">
          <ProgressBar value={progress} color={progress >= 100 ? "success" : "accent"} size="md" />
        </div>
        <span className="text-[12px] font-medium text-foreground/55">
          {busy ? "执行中..." : progress >= 100 ? "完成" : progress > 0 ? `进行中 ${progress.toFixed(0)}%` : "待机"}
        </span>
      </div>
      <ConfirmDialog spec={confirmState} onClose={() => setConfirmState(null)} />
    </div>
  );
}
