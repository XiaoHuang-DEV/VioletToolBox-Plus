import { useCallback, useEffect, useRef, useState } from "react";
import {
  Button,
  Card,
  Chip,
  ProgressBar,
  TextField,
  Input,
  Label,
  RadioGroup,
} from "@heroui/react";
import { FolderOpen, FileText, FileArchive, Wrench, ShieldCheck, CloudDownload, Scissors, FileCode2, Terminal } from "lucide-react";
import { api, onHostEvent } from "../lib/api";
import { clampPercent } from "../lib/percent";
import ConfirmDialog, { ConfirmSpec } from "../components/ConfirmDialog";
import { RadioOption } from "../components/Choice";

interface LogLine {
  level: "info" | "success" | "warn" | "error";
  text: string;
  ts: number;
}

interface DoneEvent {
  ok?: boolean;
  error?: string;
  operationId?: number;
}

interface FlashScriptRow {
  name: string;
  file: string;
  slot: string;
}

/**
 * Ouga standalone tools: FastbootD repair, ARB fuse check, automatic brick
 * recovery, scattered Super pack, OFP/OPS extraction, segmented Super merge,
 * and flash.bat generation. Destructive entries (FBD repair, brick recovery)
 * carry their own confirm word; the backend re-checks it a second time.
 */
export default function OugaTools() {
  const [logs, setLogs] = useState<LogLine[]>([]);
  const logRef = useRef<HTMLDivElement>(null);
  const [busy, setBusy] = useState(false);
  const [progress, setProgress] = useState(0);
  const [confirmState, setConfirmState] = useState<ConfirmSpec | null>(null);
  const pendingOpRef = useRef<number | null>(null);
  const busyTimerRef = useRef<ReturnType<typeof setTimeout> | null>(null);

  // FBD repair (OUGA-05)
  const [fbdDir, setFbdDir] = useState("");

  // ARB check (OUGA-06)
  const [arbMode, setArbMode] = useState<"device" | "image">("device");
  const [arbImage, setArbImage] = useState("");
  const [arbLines, setArbLines] = useState<string[]>([]);

  // Auto brick (OUGA-12)
  const [brickBrand, setBrickBrand] = useState("");
  const [brickSeries, setBrickSeries] = useState("");
  const [brickDevice, setBrickDevice] = useState("");

  // Standalone super pack (OUGA-15/21)
  const [packDir, setPackDir] = useState("");
  const [packDef, setPackDef] = useState("");

  // OFP / OPS extract (OUGA-16/17/23/24)
  const [ofpFile, setOfpFile] = useState("");
  const [opsFile, setOpsFile] = useState("");
  const [extractOut, setExtractOut] = useState("");

  // Segmented super merge (OUGA-18)
  const [segDir, setSegDir] = useState("");
  const [segOut, setSegOut] = useState("");

  // flash.bat (OUGA-19)
  const [batOut, setBatOut] = useState("");
  const [batSlot, setBatSlot] = useState("");
  const [batRows, setBatRows] = useState<FlashScriptRow[]>([{ name: "", file: "", slot: "" }]);

  const pushLog = useCallback((level: LogLine["level"], text: string) => {
    setLogs((l) => [...l.slice(-499), { level, text, ts: Date.now() }]);
  }, []);

  useEffect(() => {
    logRef.current?.scrollTo({ top: logRef.current.scrollHeight });
  }, [logs]);

  const clearBusyFallback = useCallback(() => {
    if (busyTimerRef.current) {
      clearTimeout(busyTimerRef.current);
      busyTimerRef.current = null;
    }
  }, []);

  const armBusyFallback = useCallback(() => {
    clearBusyFallback();
    // Long ceiling mirrors the bridge long budget; explicit done event governs normally.
    busyTimerRef.current = setTimeout(() => {
      pendingOpRef.current = null;
      setBusy(false);
      pushLog("warn", "任务长时间未收到完成回执，后台状态未知");
    }, 2 * 60 * 60_000);
  }, [clearBusyFallback, pushLog]);

  useEffect(() => {
    return onHostEvent((ev) => {
      if (ev.method === "log") {
        const e = ev.args as { level?: string; message?: string; channel?: string } | null | undefined;
        if (!e?.channel || e.channel === "ouga" || e.channel === "tools" || e.channel === "fastboot") {
          pushLog((e?.level as LogLine["level"]) || "info", e?.message || "");
        }
      }
      if (ev.method === "progress") {
        const p = ev.args as { percent?: number } | null | undefined;
        if (typeof p?.percent === "number") setProgress(clampPercent(p.percent));
      }
      if (ev.method === "ouga.done") {
        const d = ev.args as DoneEvent | null | undefined;
        if (typeof d?.operationId === "number" && pendingOpRef.current === d.operationId) {
          pendingOpRef.current = null;
          clearBusyFallback();
          setBusy(false);
          if (d.ok) pushLog("success", "操作完成");
          else pushLog("error", d.error || "操作失败");
        }
      }
    });
  }, [pushLog, clearBusyFallback]);

  useEffect(() => clearBusyFallback, [clearBusyFallback]);

  const pickFolder = async (title: string, setter: (p: string) => void) => {
    const r = await api.folderPick(title);
    if (r?.path) setter(r.path);
  };

  const pickFile = async (title: string, filter: string, setter: (p: string) => void) => {
    const r = await api.filePick(title, filter);
    if (r?.path) setter(r.path);
  };

  // ── OUGA-05: independent FastbootD repair ──
  const startFixFastbootD = () => {
    if (!fbdDir.trim()) {
      pushLog("warn", "请先选择同版本全量包目录");
      return;
    }
    setConfirmState({
      title: "修复 FastbootD 引导",
      description:
        `将用所选全量包中的关键分区修复 FastbootD 引导（双槽位写入）。\n\n` +
        `⚠️ 必须使用与设备同版本的全量包，跨版本混用可能导致变砖；\n` +
        `刷写过程中请勿断开数据线/断电。`,
      confirmText: "OUGA-FBD-FIX",
      confirmLabel: "开始修复",
      action: () =>
        (async () => {
          setBusy(true);
          setProgress(0);
          try {
            const r = await api.ougaFixFastbootD({ dir: fbdDir.trim(), confirm: "OUGA-FBD-FIX" });
            if (!r?.ok) {
              pushLog("error", r?.error || "修复启动失败");
              setBusy(false);
              return;
            }
            if (typeof r.operationId === "number") {
              pendingOpRef.current = r.operationId;
              armBusyFallback();
              pushLog("info", "修复任务已提交，等待后台完成...");
            } else {
              setBusy(false);
            }
          } catch (e) {
            pushLog("error", `修复失败：${(e as Error).message}`);
            setBusy(false);
          }
        })(),
    });
  };

  // ── OUGA-06: read-only ARB fuse check ──
  const runArbCheck = async () => {
    setBusy(true);
    setArbLines([]);
    try {
      const r = await api.ougaArbCheck({ mode: arbMode, image: arbMode === "image" ? arbImage : undefined });
      if (!r.ok) {
        pushLog("error", r.reason || "ARB 检测失败");
      } else {
        setArbLines(r.lines);
        r.lines.forEach((line) => pushLog(r.risk ? "warn" : "success", line));
      }
    } catch (e) {
      pushLog("error", `ARB 检测失败：${(e as Error).message}`);
    } finally {
      setBusy(false);
    }
  };

  // ── OUGA-12: automatic brick recovery ──
  const startAutoBrick = () => {
    if (!brickBrand.trim() || !brickSeries.trim() || !brickDevice.trim()) {
      pushLog("warn", "自动救砖需要 brand / series / device 机型参数");
      return;
    }
    setConfirmState({
      title: "全自动救砖",
      description:
        `将按 ${brickBrand.trim()}/${brickSeries.trim()}/${brickDevice.trim()} 查询云端售后包，` +
        `下载、解包并刷入设备。\n\n` +
        `⚠️ 全程自动写入设备，固件不匹配可能导致无法开机；\n` +
        `仅使用内置云端接口与 aria2 下载，过程中请勿断开数据线/断电。`,
      confirmText: "OUGA-BRICK",
      confirmLabel: "开始救砖",
      action: () =>
        (async () => {
          setBusy(true);
          setProgress(0);
          try {
            const r = await api.ougaAutoBrick({
              brand: brickBrand.trim(),
              series: brickSeries.trim(),
              device: brickDevice.trim(),
              confirm: "OUGA-BRICK",
            });
            if (!r?.ok) {
              pushLog("error", r?.error || "救砖启动失败");
              setBusy(false);
              return;
            }
            if (typeof r.operationId === "number") {
              pendingOpRef.current = r.operationId;
              armBusyFallback();
              pushLog("info", "救砖任务已提交，等待后台完成...");
            } else {
              setBusy(false);
            }
          } catch (e) {
            pushLog("error", `救砖失败：${(e as Error).message}`);
            setBusy(false);
          }
        })(),
    });
  };

  // ── OUGA-15/21: standalone scattered Super pack ──
  const runSuperPack = async () => {
    if (!packDir.trim()) {
      pushLog("warn", "请选择散包目录");
      return;
    }
    setBusy(true);
    setProgress(0);
    try {
      const r = await api.toolsSuperMerge({
        imagesDir: packDir.trim(),
        superDef: packDef.trim() || undefined,
      });
      if (!r.ok) pushLog("error", r.error || "Super 合并失败");
      else pushLog("success", `super.img 已生成：${r.output}（${r.partitions} 个分区）`);
    } catch (e) {
      pushLog("error", `Super 合并失败：${(e as Error).message}`);
    } finally {
      setBusy(false);
    }
  };

  // ── OUGA-16/23: OFP extract ──
  const runOfpExtract = async () => {
    if (!ofpFile.trim()) {
      pushLog("warn", "请选择 .ofp 文件");
      return;
    }
    setBusy(true);
    setProgress(0);
    try {
      const r = await api.toolsOfpExtract({ file: ofpFile.trim(), outputDir: extractOut.trim() || undefined });
      if (!r.ok) pushLog("error", r.error || "OFP 解包失败");
      else pushLog("success", `OFP 解包完成：${r.outputDir}（${r.count} 个产物，档位 ${r.keyTier ?? "未知"}）`);
    } catch (e) {
      pushLog("error", `OFP 解包失败：${(e as Error).message}`);
    } finally {
      setBusy(false);
    }
  };

  // ── OUGA-17/24: OPS extract ──
  const runOpsExtract = async () => {
    if (!opsFile.trim()) {
      pushLog("warn", "请选择 .ops 文件");
      return;
    }
    setBusy(true);
    setProgress(0);
    try {
      const r = await api.toolsOpsExtract({ file: opsFile.trim(), outputDir: extractOut.trim() || undefined });
      if (!r.ok) pushLog("error", r.error || "OPS 解包失败");
      else pushLog("success", `OPS 解包完成：${r.outputDir}（${r.count} 个产物，${r.mbox}）`);
    } catch (e) {
      pushLog("error", `OPS 解包失败：${(e as Error).message}`);
    } finally {
      setBusy(false);
    }
  };

  // ── OUGA-18: segmented Super merge ──
  const runSegMerge = async () => {
    if (!segOut.trim()) {
      pushLog("warn", "请填写合并输出文件路径");
      return;
    }
    setBusy(true);
    setProgress(0);
    try {
      const r = await api.toolsOfpSuperMerge({ directory: segDir.trim() || undefined, output: segOut.trim() });
      if (!r.ok) pushLog("error", r.error || "分段合并失败");
      else pushLog("success", `分段 Super 合并完成：${r.output}（${r.segmentCount} 段，${r.sourceIsSparse ? "Sparse" : "Raw"}）`);
    } catch (e) {
      pushLog("error", `分段合并失败：${(e as Error).message}`);
    } finally {
      setBusy(false);
    }
  };

  // ── OUGA-19: flash.bat generator ──
  const runFlashScript = async () => {
    const rows = batRows.filter((r) => r.name.trim() && r.file.trim());
    if (rows.length === 0) {
      pushLog("warn", "请至少填写一个分区条目（名称 + 镜像路径）");
      return;
    }
    if (!batOut.trim()) {
      pushLog("warn", "请选择脚本输出目录");
      return;
    }
    setBusy(true);
    try {
      const r = await api.toolsFlashScript({
        outputDir: batOut.trim(),
        setActiveSlot: batSlot.trim() || undefined,
        partitions: rows.map((r) => ({ name: r.name.trim(), file: r.file.trim(), slot: r.slot.trim() || undefined })),
      });
      if (!r.ok) pushLog("error", r.error || "脚本生成失败");
      else pushLog("success", `flash.bat 已生成：${r.scriptPath}（${r.partitions} 个分区）`);
    } catch (e) {
      pushLog("error", `脚本生成失败：${(e as Error).message}`);
    } finally {
      setBusy(false);
    }
  };

  const setRow = (index: number, patch: Partial<FlashScriptRow>) =>
    setBatRows((rows) => rows.map((r, i) => (i === index ? { ...r, ...patch } : r)));

  return (
    <div className="mx-auto flex min-h-full max-w-[1400px] flex-col px-6 py-6">
      <div className="mb-4 flex items-start justify-between">
        <div>
          <h1 className="page-title">欧加工具</h1>
          <p className="page-subtitle">FBD 修复 · ARB 检测 · 救砖 · Super 合并 · 固件解包 · 刷写脚本</p>
        </div>
        <Chip color={busy ? "warning" : "default"} variant="soft" size="md">
          {busy ? "执行中" : "待机"}
        </Chip>
      </div>

      <div className="grid grid-cols-1 gap-3 min-[1120px]:grid-cols-2">
        {/* OUGA-05 */}
        <Card className="flex flex-col">
          <Card.Header><h2 className="card__title flex items-center gap-2 text-[15px]"><Wrench size={16} className="text-accent" /> 修复 FastbootD（OUGA-05）</h2></Card.Header>
          <Card.Content className="flex flex-1 flex-col gap-3">
            <div>
              <Label>同版本全量包目录</Label>
              <div className="mt-1.5 flex gap-2">
                <TextField value={fbdDir} onChange={setFbdDir} isReadOnly className="min-w-0 flex-1">
                  <Input placeholder="解包完成的同版本全量包文件夹..." />
                </TextField>
                <Button variant="secondary" size="sm" className="shrink-0" onPress={() => void pickFolder("选择同版本全量包目录", setFbdDir)}>
                  <FolderOpen size={14} />
                </Button>
              </div>
              <p className="mt-1 text-[12px] text-foreground/50">后端校验 boot/vendor_boot/dtbo/vbmeta/super 等关键分区，缺分区即拒；不得跨版本混用。</p>
            </div>
            <Button variant="primary" className="mt-auto" onPress={startFixFastbootD} isPending={busy} isDisabled={busy}>修复 FBD</Button>
          </Card.Content>
        </Card>

        {/* OUGA-06 */}
        <Card className="flex flex-col">
          <Card.Header><h2 className="card__title flex items-center gap-2 text-[15px]"><ShieldCheck size={16} className="text-accent" /> ARB 熔断检测（OUGA-06，只读）</h2></Card.Header>
          <Card.Content className="flex flex-1 flex-col gap-3">
            <RadioGroup value={arbMode} onChange={(v) => setArbMode(v as "device" | "image")} orientation="horizontal" className="gap-3">
              <RadioOption value="device">设备回读（需 root）</RadioOption>
              <RadioOption value="image">本地镜像解析</RadioOption>
            </RadioGroup>
            {arbMode === "image" && (
              <div>
                <Label>xbl_config 镜像</Label>
                <div className="mt-1.5 flex gap-2">
                  <TextField value={arbImage} onChange={setArbImage} isReadOnly className="min-w-0 flex-1">
                    <Input placeholder="xbl_config 镜像文件..." />
                  </TextField>
                  <Button variant="secondary" size="sm" className="shrink-0" onPress={() => void pickFile("选择 xbl_config 镜像", "镜像 (*.img;*.bin)|*.img;*.bin|所有文件 (*.*)|*.*", setArbImage)}>
                    <FolderOpen size={14} />
                  </Button>
                </div>
              </div>
            )}
            <Button variant="secondary" onPress={() => void runArbCheck()} isPending={busy} isDisabled={busy}>检测 ARB</Button>
            {arbLines.length > 0 && (
              <div className="rounded-lg border border-foreground/10 p-3 text-[12.5px] leading-relaxed">
                {arbLines.map((line, i) => <p key={i}>{line}</p>)}
              </div>
            )}
            <div className="mt-auto flex flex-col gap-2">
              <div className="flex flex-wrap gap-1.5">
                <Chip size="sm" variant="soft" color="default">设备 ARB 索引</Chip>
                <Chip size="sm" variant="soft" color="default">固件 ARB 索引</Chip>
                <Chip size="sm" variant="soft" color="default">熔断风险结论</Chip>
              </div>
              <div className="rounded-xl border border-foreground/10 bg-foreground/[0.02] px-3 py-2.5 text-[11.5px] leading-relaxed text-foreground/50">
                ARB 检测只读，不会写入设备。设备模式需要 ADB + root；本地模式只解析所选 xbl_config 镜像。
              </div>
            </div>
          </Card.Content>
        </Card>

        {/* OUGA-12 */}
        <Card className="flex flex-col">
          <Card.Header><h2 className="card__title flex items-center gap-2 text-[15px]"><CloudDownload size={16} className="text-accent" /> 全自动救砖（OUGA-12）</h2></Card.Header>
          <Card.Content className="flex flex-1 flex-col gap-3">
            <div className="grid grid-cols-3 gap-2">
              <div>
                <Label>brand</Label>
                <Input value={brickBrand} onChange={(e) => setBrickBrand(e.target.value)} placeholder="如 OPPO" />
              </div>
              <div>
                <Label>series</Label>
                <Input value={brickSeries} onChange={(e) => setBrickSeries(e.target.value)} placeholder="如 Find" />
              </div>
              <div>
                <Label>device</Label>
                <Input value={brickDevice} onChange={(e) => setBrickDevice(e.target.value)} placeholder="机型代号" />
              </div>
            </div>
            <p className="text-[12px] text-foreground/50">链路：云端版本列表 → 选最新稳定版 → 下载链接 → aria2 下载 → 解包 → 刷入；不新增外部服务。</p>
            <Button variant="danger" className="mt-auto" onPress={startAutoBrick} isPending={busy} isDisabled={busy}>开始救砖</Button>
          </Card.Content>
        </Card>

        {/* OUGA-15/21 */}
        <Card className="flex flex-col">
          <Card.Header><h2 className="card__title flex items-center gap-2 text-[15px]"><Scissors size={16} className="text-accent" /> 散包 Super 合并（OUGA-15/21）</h2></Card.Header>
          <Card.Content className="flex flex-1 flex-col gap-3">
            <div>
              <Label>散包目录</Label>
              <div className="mt-1.5 flex gap-2">
                <TextField value={packDir} onChange={setPackDir} isReadOnly className="min-w-0 flex-1"><Input placeholder="散包根目录..." /></TextField>
                <Button variant="secondary" size="sm" className="shrink-0" onPress={() => void pickFolder("选择散包目录", setPackDir)}><FolderOpen size={14} /></Button>
              </div>
            </div>
            <div>
              <Label>super_def.json（可留空自动查找）</Label>
              <div className="mt-1.5 flex gap-2">
                <TextField value={packDef} onChange={setPackDef} isReadOnly className="min-w-0 flex-1"><Input placeholder="super_def*.json..." /></TextField>
                <Button variant="secondary" size="sm" className="shrink-0" onPress={() => void pickFile("选择 super_def.json", "JSON (*.json)|*.json|所有文件 (*.*)|*.*", setPackDef)}><FolderOpen size={14} /></Button>
              </div>
            </div>
            <Button variant="secondary" className="mt-auto" onPress={() => void runSuperPack()} isPending={busy} isDisabled={busy}>合并 super.img</Button>
          </Card.Content>
        </Card>

        {/* OUGA-16/23 + 17/24 */}
        <Card className="flex flex-col">
          <Card.Header><h2 className="card__title flex items-center gap-2 text-[15px]"><FileArchive size={16} className="text-accent" /> 固件解包（OUGA-16/17/23/24）</h2></Card.Header>
          <Card.Content className="flex flex-1 flex-col gap-3">
            <div>
              <Label>OFP 文件</Label>
              <div className="mt-1.5 flex gap-2">
                <TextField value={ofpFile} onChange={setOfpFile} isReadOnly className="min-w-0 flex-1"><Input placeholder="*.ofp..." /></TextField>
                <Button variant="secondary" size="sm" className="shrink-0" onPress={() => void pickFile("选择 OFP 文件", "OFP (*.ofp)|*.ofp|所有文件 (*.*)|*.*", setOfpFile)}><FolderOpen size={14} /></Button>
              </div>
            </div>
            <div>
              <Label>OPS 文件</Label>
              <div className="mt-1.5 flex gap-2">
                <TextField value={opsFile} onChange={setOpsFile} isReadOnly className="min-w-0 flex-1"><Input placeholder="*.ops..." /></TextField>
                <Button variant="secondary" size="sm" className="shrink-0" onPress={() => void pickFile("选择 OPS 文件", "OPS (*.ops)|*.ops|所有文件 (*.*)|*.*", setOpsFile)}><FolderOpen size={14} /></Button>
              </div>
            </div>
            <div>
              <Label>输出目录（可留空）</Label>
              <div className="mt-1.5 flex gap-2">
                <TextField value={extractOut} onChange={setExtractOut} isReadOnly className="min-w-0 flex-1"><Input placeholder="解包输出目录..." /></TextField>
                <Button variant="secondary" size="sm" className="shrink-0" onPress={() => void pickFolder("选择解包输出目录", setExtractOut)}><FolderOpen size={14} /></Button>
              </div>
            </div>
            <div className="mt-auto flex gap-2">
              <Button variant="secondary" onPress={() => void runOfpExtract()} isPending={busy} isDisabled={busy} className="flex-1">解包 OFP</Button>
              <Button variant="secondary" onPress={() => void runOpsExtract()} isPending={busy} isDisabled={busy} className="flex-1">解包 OPS</Button>
            </div>
          </Card.Content>
        </Card>

        {/* OUGA-18 */}
        <Card className="flex flex-col">
          <Card.Header><h2 className="card__title flex items-center gap-2 text-[15px]"><Scissors size={16} className="text-accent" /> OFP 分段 Super 合并（OUGA-18）</h2></Card.Header>
          <Card.Content className="flex flex-1 flex-col gap-3">
            <div>
              <Label>分段目录（留空则用输出路径同级搜索）</Label>
              <div className="mt-1.5 flex gap-2">
                <TextField value={segDir} onChange={setSegDir} isReadOnly className="min-w-0 flex-1"><Input placeholder="super.N.hash.img 所在目录..." /></TextField>
                <Button variant="secondary" size="sm" className="shrink-0" onPress={() => void pickFolder("选择分段目录", setSegDir)}><FolderOpen size={14} /></Button>
              </div>
            </div>
            <div>
              <Label>合并输出文件</Label>
              <TextField value={segOut} onChange={setSegOut} className="mt-1.5 w-full"><Input placeholder="...\\super.img" /></TextField>
            </div>
            <Button variant="secondary" className="mt-auto" onPress={() => void runSegMerge()} isPending={busy} isDisabled={busy}>合并分段 Super</Button>
          </Card.Content>
        </Card>

        {/* OUGA-19 */}
        <Card className="col-span-1 min-[1120px]:col-span-2">
          <Card.Header><h2 className="card__title flex items-center gap-2 text-[15px]"><FileCode2 size={16} className="text-accent" /> 生成 flash.bat（OUGA-19，纯本地文件）</h2></Card.Header>
          <Card.Content className="flex flex-col gap-3">
            <div className="grid grid-cols-1 gap-2 text-[12px] text-foreground/60 sm:grid-cols-[minmax(0,1fr)_minmax(0,2fr)_minmax(0,1fr)_auto]">
              <span>分区名</span><span>镜像路径</span><span>槽位(a/b，可空)</span><span className="hidden sm:block"></span>
            </div>
            {batRows.map((row, i) => (
              <div key={i} className="grid grid-cols-1 gap-2 sm:grid-cols-[minmax(0,1fr)_minmax(0,2fr)_minmax(0,1fr)_auto]">
                <TextField value={row.name} onChange={(v) => setRow(i, { name: v })}><Input placeholder="boot" /></TextField>
                <TextField value={row.file} onChange={(v) => setRow(i, { file: v })}><Input placeholder="镜像绝对路径" /></TextField>
                <TextField value={row.slot} onChange={(v) => setRow(i, { slot: v })}><Input placeholder="a / b" /></TextField>
                <Button variant="ghost" size="sm" isIconOnly onPress={() => setBatRows((rows) => rows.filter((_, idx) => idx !== i))} aria-label="删除条目">✕</Button>
              </div>
            ))}
            <div className="flex flex-wrap items-end gap-2">
              <div className="flex flex-col gap-1">
                <span aria-hidden="true" className="h-5" />
                <Button variant="secondary" size="md" onPress={() => setBatRows((rows) => [...rows, { name: "", file: "", slot: "" }])}>添加条目</Button>
              </div>
              <div className="w-40">
                <Label>激活槽位（可空）</Label>
                <Input value={batSlot} onChange={(e) => setBatSlot(e.target.value)} placeholder="a / b" />
              </div>
              <div className="min-w-0 flex-1">
                <Label>输出目录</Label>
                <Input className="w-full" value={batOut} onChange={(e) => setBatOut(e.target.value)} readOnly placeholder="flash.bat 输出目录..." />
              </div>
              <div className="flex flex-col gap-1">
                <span aria-hidden="true" className="h-5" />
                <Button variant="secondary" size="md" isIconOnly aria-label="选择脚本输出目录" onPress={() => void pickFolder("选择脚本输出目录", setBatOut)}><FolderOpen size={14} /></Button>
              </div>
            </div>
            <Button variant="secondary" onPress={() => void runFlashScript()} isPending={busy} isDisabled={busy}>生成 flash.bat</Button>
          </Card.Content>
        </Card>
      </div>

      <div className="mt-3 flex shrink-0 flex-col rounded-2xl border border-foreground/10 bg-foreground/[0.03]">
        <div className="flex items-center gap-3 border-b border-foreground/10 px-4 py-2">
          <FileText size={15} className="text-accent" />
          <span className="text-[13px] font-medium">日志</span>
          <div className="flex-1 px-2"><ProgressBar value={progress} color={progress >= 100 ? "success" : "accent"} size="md" /></div>
          <Button variant="ghost" size="sm" isIconOnly onPress={() => setLogs([])} aria-label="清空日志"><Terminal size={14} /></Button>
        </div>
        <div ref={logRef} className="mono-log min-h-24 max-h-48 overflow-y-auto p-3 text-[11.5px] leading-relaxed">
          {logs.length === 0 ? <p className="text-foreground/40">暂无日志</p> : logs.map((l, i) => (
            <p key={i} className={l.level === "success" ? "text-success" : l.level === "warn" ? "text-warning" : l.level === "error" ? "text-danger" : "text-foreground/70"}>{l.text}</p>
          ))}
        </div>
      </div>
      <ConfirmDialog spec={confirmState} onClose={() => setConfirmState(null)} />
    </div>
  );
}
