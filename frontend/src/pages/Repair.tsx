import { useCallback, useEffect, useRef, useState } from "react";
import {
  Alert,
  Button,
  Card,
  Chip,
  Label,
  ListBox,
  ProgressBar,
  Select,
  Spinner,
  Tooltip,
} from "@heroui/react";

import {
  Wrench,
  CloudDownload,
  RefreshCw,
  FileText,
  Trash2,
  AlertTriangle,
  MonitorSmartphone,
  Check,
  X,
  Activity,
} from "lucide-react";
import { PageEmpty } from "../components/PageEmpty";
import { api, onHostEvent } from "../lib/api";
import { clampPercent } from "../lib/percent";
import { startDoneWatchdog, DONE_TIMEOUT_MESSAGE, type DoneWatchdog } from "../lib/awaitDone";

interface LogLine {
  level: "info" | "success" | "warn" | "error";
  text: string;
}

interface BrandOption {
  label: string;
  apiName: string;
}

// Supported brand list
const BRANDS: BrandOption[] = [
  { label: "一加", apiName: "OnePlus" },
  { label: "真我", apiName: "Realme" },
];

export default function Repair() {
  const [brand, setBrand] = useState(BRANDS[0].apiName);
  const [series, setSeries] = useState("");
  const [device, setDevice] = useState("");
  const [seriesList, setSeriesList] = useState<string[]>([]);
  const [deviceList, setDeviceList] = useState<string[]>([]);
  const [catalogBusy, setCatalogBusy] = useState(false);
  const [running, setRunning] = useState(false);
  const [progress, setProgress] = useState(0);
  const [statusText, setStatusText] = useState("等待选择机型");
  const [fastbootReady, setFastbootReady] = useState<boolean | null>(null);
  const [confirmReq, setConfirmReq] = useState<{ requestId: number; message: string } | null>(null);
  const [logs, setLogs] = useState<LogLine[]>([]);
  const logRef = useRef<HTMLDivElement>(null);
  const watchdogRef = useRef<DoneWatchdog | null>(null);
  const catalogSeqRef = useRef(0);

  const busy = catalogBusy || running;

  const pushLog = useCallback((level: LogLine["level"], text: string) => {
    setLogs((l) => [...l.slice(-499), { level, text }]);
  }, []);

  const onWatchdogTimeout = useCallback(() => {
    watchdogRef.current = null;
    setRunning(false);
    pushLog("warn", DONE_TIMEOUT_MESSAGE);
    api.repairStop().catch((e) => pushLog("error", `停止修复任务失败：${(e as Error).message}`));
  }, [pushLog]);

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
        if (e?.channel === "repair" || !e?.channel) {
          pushLog((e?.level as LogLine["level"]) || "info", e?.message || "");
        }
      }
      if (ev.method === "progress") {
        const p = ev.args as { percent?: number } | null | undefined;
        if (typeof p?.percent === "number") setProgress(clampPercent(p.percent));
      }
      if (ev.method === "repair.confirm") {
        const c = ev.args as { requestId?: number; message?: string } | null | undefined;
        if (typeof c?.requestId === "number") {
          setConfirmReq({
            requestId: c.requestId,
            message: c.message || "设备 Super 容量与云端定义不一致，请确认所选机型后继续",
          });
          pushLog("warn", c.message || "Super 容量不一致，等待用户确认");
        }
      }
      if (ev.method === "repair.done") {
        const d = ev.args as { ok?: boolean; error?: string; outputPath?: string } | null | undefined;
        watchdogRef.current?.clear();
        watchdogRef.current = null;
        setRunning(false);
        if (d?.ok) {
          setProgress(100);
          setStatusText("重置 Super 完成 · 请务必搭配强力线刷功能使用");
          pushLog(
            "success",
            "[Success] 重置 Super 完成，您现在可以正常线刷了！！！请务必搭配强力线刷功能使用！！！"
          );
        } else {
          setStatusText("Super 修复未完成 · 设备未写入或写入失败");
          pushLog("error", `[Error] ${d?.error || "修复已取消或失败"}`);
        }
      }
    });
  }, [pushLog]);

  // Check the fastboot tool path (the offline patch flow depends on the Bootloader Fastboot precheck)
  useEffect(() => {
    (async () => {
      try {
        const r = await api.toolPaths();
        const ok = !!r?.fastboot;
        setFastbootReady(ok);
        pushLog(ok ? "success" : "warn", ok ? `fastboot 工具：${r.fastboot}` : "未定位到 fastboot 可执行文件");
      } catch {
        setFastbootReady(false);
        pushLog("warn", "fastboot 工具路径不可用");
      }
    })();
  }, [pushLog]);

  const loadDevices = useCallback(
    async (b: string, s: string) => {
      const seq = ++catalogSeqRef.current;
      if (!s) {
        if (seq === catalogSeqRef.current) {
          setDeviceList([]);
          setDevice("");
        }
        return;
      }
      setCatalogBusy(true);
      setStatusText("正在加载机型...");
      pushLog("info", `正在加载 ${b} / ${s} 机型...`);
      try {
        const list = await api.repairCatalogDevices(b, s);
        if (seq !== catalogSeqRef.current) return;
        setDeviceList(list ?? []);
        setDevice((list ?? [])[0] ?? "");
        setStatusText((list ?? []).length > 0 ? `已加载 ${list.length} 个机型` : "云端没有该系列的售后包机型");
      } catch (e) {
        if (seq !== catalogSeqRef.current) return;
        pushLog("error", `云端机型列表加载失败：${(e as Error).message}`);
        setStatusText("云端机型列表加载失败");
      } finally {
        if (seq === catalogSeqRef.current) setCatalogBusy(false);
      }
    },
    [pushLog]
  );

  const loadSeriesAndDevices = useCallback(
    async (b: string) => {
      const seq = ++catalogSeqRef.current;
      setCatalogBusy(true);
      setSeriesList([]);
      setDeviceList([]);
      setSeries("");
      setDevice("");
      setStatusText("正在加载售后包系列...");
      pushLog("info", "正在加载售后包系列...");
      try {
        const list = await api.repairCatalogSeries(b);
        if (seq !== catalogSeqRef.current) return;
        setSeriesList(list ?? []);
        const s = (list ?? [])[0] ?? "";
        setSeries(s);
        setStatusText(s ? `正在加载 ${s} 机型...` : `云端没有该品牌售后包系列`);
        if (s) await loadDevices(b, s);
      } catch (e) {
        if (seq !== catalogSeqRef.current) return;
        pushLog("error", `云端售后包系列加载失败：${(e as Error).message}`);
        setStatusText("云端售后包列表加载失败");
      } finally {
        if (seq === catalogSeqRef.current) setCatalogBusy(false);
      }
    },
    [loadDevices, pushLog]
  );

  useEffect(() => {
    // loadSeriesAndDevices is shared with the manual reload button; setState
    // updates series/device state after the awaited bridge call resolves.
    // eslint-disable-next-line react-hooks/set-state-in-effect
    loadSeriesAndDevices(brand);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [brand]);

  const onSeriesChange = (v: string) => {
    setSeries(v);
    if (!busy) loadDevices(brand, v);
  };

  const startRepair = async () => {
    if (!brand || !series || !device) {
      setStatusText("请先选择品牌、系列和机型");
      pushLog("warn", "请先选择品牌、系列和机型");
      return;
    }
    const brandLabel = BRANDS.find((b) => b.apiName === brand)?.label ?? brand;
    setRunning(true);
    setProgress(0);
    setStatusText("正在查询最新售后包...");
    pushLog("info", `[Cloud] ${brandLabel} / ${series} / ${device} · 正在查询最新售后包`);
    try {
      const r = await api.repairRun({ brand, series, device });
      if (!r.ok) throw new Error(r.error || "修复任务受理失败");
      watchdogRef.current?.clear();
      watchdogRef.current = startDoneWatchdog("repair", onWatchdogTimeout);
      // The backend runs the long task asynchronously; repair.done owns the final state.
      setStatusText("修复任务已启动 · 等待后台流程完成");
      pushLog("info", "[Task] 修复任务已受理，等待后台执行与完成事件");
    } catch (e) {
      pushLog("error", `[Error] ${(e as Error).message}`);
      setStatusText("Super 修复失败 · 未通过安全校验时不会刷写");
      setRunning(false);
    }
  };

  const resolveConfirm = async (allow: boolean) => {
    if (!confirmReq) return;
    const req = confirmReq;
    try {
      const r = (await api.repairConfirmResolve(req.requestId, allow)) as { ok?: boolean; error?: string };
      if (r?.ok === false) throw new Error(r.error || "确认请求已失效");
      setConfirmReq(null);
      pushLog(allow ? "warn" : "info", allow ? "用户已确认机型无误，继续修复" : "用户取消，设备未发生写入");
    } catch (e) {
      // Keep the dialog open so the user can retry instead of leaving the backend waiting.
      pushLog("error", `确认失败：${(e as Error).message}`);
    }
  };

  const canRepair = !busy && !!brand && !!series && !!device;

  return (
    <div className="mx-auto max-w-[1400px] px-6 py-6">
      {/* Header */}
      <div className="mb-6 flex items-start justify-between">
        <div>
          <h1 className="page-title">脱机修补</h1>
          <p className="page-subtitle">
            Super 真死修复 · 云端售后包提取空 Super 并刷入 Bootloader Fastboot
          </p>
        </div>
        <div className="flex items-center gap-3">
          <Chip
            color={fastbootReady == null ? "default" : fastbootReady ? "success" : "warning"}
            variant="soft"
            size="md"
          >
            <MonitorSmartphone size={13} className="mr-1" />
            {fastbootReady == null
              ? "fastboot 检测中"
              : fastbootReady
                ? "fastboot 就绪"
                : "fastboot 未就绪"}
          </Chip>
          <Button
            variant="secondary"
            size="sm"
            onPress={() => loadSeriesAndDevices(brand)}
            isDisabled={busy}
            isPending={catalogBusy}
          >
            <RefreshCw size={14} />
            刷新列表
          </Button>
        </div>
      </div>

      <div className="flex min-h-0 flex-1 flex-col gap-4">
        <div className="grid grid-cols-[minmax(0,1fr)_320px] gap-4">
          {/* Primary column: device model selection and repair actions */}
          <Card>
            <Card.Header className="flex flex-wrap items-center justify-between gap-2">
              <h2 className="card__title flex items-center gap-2 text-[15px]">
                <Wrench size={16} className="text-accent" /> 售后包机型
              </h2>
              <p className="text-[12px] text-foreground/50">
                查最新售后包 → 提取 Super 定义 → Fastboot 预检 → 生成并刷入空 super
              </p>
            </Card.Header>
            <Card.Content className="flex flex-col gap-5">
              {/* Three-level model selection: three selects on the same row */}
              <div className="grid grid-cols-3 gap-3">
                <div className="flex min-w-0 flex-col gap-1.5">
                  <Label>品牌</Label>
                  <Select
                    value={brand}
                    onChange={(k) => setBrand(String(k ?? ""))}
                    isDisabled={busy}
                    fullWidth
                    className="text-[12.5px]"
                  >
                    <Select.Trigger>
                      <Select.Value />
                    </Select.Trigger>
                    <Select.Popover>
                      <ListBox>
                        {BRANDS.map((b) => (
                          <ListBox.Item key={b.apiName} id={b.apiName}>
                            {b.label}
                          </ListBox.Item>
                        ))}
                      </ListBox>
                    </Select.Popover>
                  </Select>
                </div>
                <div className="flex min-w-0 flex-col gap-1.5">
                  <Label>售后包系列</Label>
                  <Select
                    value={series}
                    onChange={(k) => onSeriesChange(String(k ?? ""))}
                    placeholder={catalogBusy ? "加载中…" : seriesList.length === 0 ? "无系列" : "选择系列"}
                    isDisabled={busy || seriesList.length === 0}
                    fullWidth
                    className="text-[12.5px]"
                  >
                    <Select.Trigger>
                      <Select.Value />
                    </Select.Trigger>
                    <Select.Popover>
                      <ListBox>
                        {seriesList.map((s) => (
                          <ListBox.Item key={s} id={s}>
                            {s}
                          </ListBox.Item>
                        ))}
                      </ListBox>
                    </Select.Popover>
                  </Select>
                </div>
                <div className="flex min-w-0 flex-col gap-1.5">
                  <Label>机型</Label>
                  <Select
                    value={device}
                    onChange={(k) => setDevice(String(k ?? ""))}
                    placeholder={catalogBusy ? "加载中…" : deviceList.length === 0 ? "无机型" : "选择机型"}
                    isDisabled={busy || deviceList.length === 0}
                    fullWidth
                    className="text-[12.5px]"
                  >
                    <Select.Trigger>
                      <Select.Value />
                    </Select.Trigger>
                    <Select.Popover>
                      <ListBox>
                        {deviceList.map((d) => (
                          <ListBox.Item key={d} id={d}>
                            {d}
                          </ListBox.Item>
                        ))}
                      </ListBox>
                    </Select.Popover>
                  </Select>
                </div>
              </div>

              {/* Super size mismatch danger confirmation (shown on demand) */}
              {confirmReq && (
                <Alert status="warning">
                  <Alert.Indicator>
                    <AlertTriangle size={15} />
                  </Alert.Indicator>
                  <Alert.Content>
                    <Alert.Title>Super 容量不一致</Alert.Title>
                    <Alert.Description>{confirmReq.message}</Alert.Description>
                    <div className="mt-2.5 flex gap-2">
                      <Button variant="primary" size="sm" onPress={() => resolveConfirm(true)}>
                        <Check size={13} />
                        确认机型无误，继续
                      </Button>
                      <Button variant="secondary" size="sm" onPress={() => resolveConfirm(false)}>
                        <X size={13} />
                        取消
                      </Button>
                    </div>
                  </Alert.Content>
                </Alert>
              )}

              {/* Primary action: fullWidth at the card bottom */}
              <Button
                variant="primary"
                size="md"
                fullWidth
                onPress={startRepair}
                isPending={running}
                isDisabled={!canRepair}
              >
                {({ isPending }) => (
                  <>
                    {isPending ? <Spinner color="current" size="sm" /> : <CloudDownload size={15} />}
                    {isPending ? "修复中…" : "开始 Super 修复"}
                  </>
                )}
              </Button>
            </Card.Content>
          </Card>

          {/* Right column: status (≤320px narrow column) */}
          <Card>
            <Card.Header>
              <h2 className="card__title flex items-center gap-2 text-[15px]">
                <Activity size={16} className="text-accent" /> 修复状态
              </h2>
            </Card.Header>
            <Card.Content className="flex flex-col gap-3">
              <Chip
                color={running ? "warning" : progress >= 100 ? "success" : "default"}
                variant="soft"
                size="md"
              >
                {running ? "修复中" : progress >= 100 ? "完成" : "待机"}
              </Chip>
              <p className="text-[12.5px] text-foreground/60">{statusText}</p>
              <div className="border-t border-foreground/10 pt-3 text-[11.5px] leading-relaxed text-foreground/45">
                空 super 镜像输出至：
                桌面 / Violet_SuperFix / VioletFix_super.&lt;nvId&gt;.img
              </div>
            </Card.Content>
          </Card>
        </div>

        {/* Full-width bottom log strip */}
        <Card className="shrink-0">
          <Card.Header className="flex items-center gap-4">
            <h2 className="card__title flex items-center gap-2 text-[15px]">
              <FileText size={16} className="text-accent" /> 修复日志
            </h2>
            <div className="flex min-w-0 flex-1 items-center gap-3">
              <ProgressBar
                value={progress}
                color={progress >= 100 ? "success" : "accent"}
                size="sm"
                className="min-w-24 flex-1"
              />
              <span className="shrink-0 text-[12px] font-medium text-foreground/55">
                {running ? `修复中 ${progress.toFixed(0)}%` : progress >= 100 ? "完成" : "待机"}
              </span>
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
