import { useCallback, useEffect, useRef, useState } from "react";
import {
  Breadcrumbs,
  Button,
  Card,
  Chip,
  Input,
  Label,
  ListBox,
  ProgressBar,
  Select,
  Spinner,
  TextField,
  Toast,
  toast,
  Tooltip,
} from "@heroui/react";

import {
  Copy,
  Download,
  ExternalLink,
  FileDown,
  FileText,
  Filter,
  FolderOpen,
  Globe,
  Link2,
  RefreshCw,
  Search,
  Trash2,
} from "lucide-react";
import { PageEmpty } from "../components/PageEmpty";
import { api, onHostEvent, type RomLinkOption } from "../lib/api";
import {
  startDoneWatchdogBudget,
  DoneBuffer,
  DONE_TIMEOUT_MESSAGE,
  type DoneWatchdog,
} from "../lib/awaitDone";

interface LogLine {
  level: "info" | "success" | "warn" | "error";
  text: string;
}

interface RomExtractDoneEvent {
  ok?: boolean;
  imagePath?: string;
  error?: string;
  operationId?: number;
  operation?: string;
  epoch?: string;
}

/**
 * Remote partition extraction downloads the whole cloud package before slicing
 * one image out, so it is network-bound rather than CPU-bound like the local
 * raw-extraction categories (module/payload/repair, 10 min). The budget matches
 * the 20-min tier used by the other network-bound long tasks (edl/ouga/vf) and
 * restarts on every progress bump so a slow link cannot be killed early.
 */
const ROM_EXTRACT_WATCHDOG_BUDGET_MS = 20 * 60_000;

interface RomDownloadResult {
  links: string[];
  requestHeaders: Record<string, string>;
  resolveRoute: string;
  linkOptions: RomLinkOption[];
}

type PackageType = "full" | "afterSales";

const XIAOMI_BRANDS = ["Xiaomi", "Redmi"];

const EXTRACT_PARTITIONS = ["boot", "init_boot", "dtbo", "recovery", "vendor_boot"];

const ROUTE_LABELS: Record<string, string> = {
  line1: "线路1（官方）",
  line2: "线路2（备用）",
};

const isXiaomiBrand = (value?: string | null) =>
  !!value && XIAOMI_BRANDS.some((b) => b.toLowerCase() === value.toLowerCase());

const resolveRouteLabel = (route: string) =>
  ROUTE_LABELS[route.trim().toLowerCase()] ?? route;

function optionForLink(options: RomLinkOption[], link: string): RomLinkOption | undefined {
  const target = link.trim().toLowerCase();
  return options.find((o) => o.url.trim().toLowerCase() === target);
}

function primaryLinkOf(links: string[], options: RomLinkOption[]): string | null {
  const primary = options.find((o) => o.isPrimary && o.url.trim().length > 0);
  if (
    primary &&
    links.some((l) => l.trim().toLowerCase() === primary.url.trim().toLowerCase())
  ) {
    return primary.url;
  }
  return links[0] ?? null;
}

// Mapping from package type to brand sets, aligned with upstream RomDownload.cs
// afterSales series map: OPPO/Realme/OnePlus/Xiaomi/Redmi/魅族 (魅族 via compact index);
// full package: OPPO/OnePlus/Realme/Xiaomi/Redmi, with 魅族 resolved through its compact entry.
const PACKAGE_TYPES: { value: PackageType; label: string }[] = [
  { value: "full", label: "全量包" },
  { value: "afterSales", label: "售后包" },
];

const BRAND_OPTIONS: Record<PackageType, string[]> = {
  full: ["OPPO", "OnePlus", "Realme", "Xiaomi", "Redmi", "魅族"],
  afterSales: ["OPPO", "OnePlus", "Realme", "Xiaomi", "Redmi", "魅族"],
};

// Legacy ROM backend default address (overridable via env: VIOLET_ROM_API_BASE)
const ROM_API_BASE = "https://violettool.top/rom-api";

export default function Rom() {
  const [packageType, setPackageType] = useState<PackageType>("full");
  const [brand, setBrand] = useState<string | null>(null);
  const [series, setSeries] = useState<string | null>(null);
  const [device, setDevice] = useState<string | null>(null);
  const [version, setVersion] = useState<string | null>(null);

  const [seriesList, setSeriesList] = useState<string[]>([]);
  const [deviceList, setDeviceList] = useState<string[]>([]);
  const [versionList, setVersionList] = useState<string[]>([]);

  const [loadingSeries, setLoadingSeries] = useState(false);
  const [loadingDevices, setLoadingDevices] = useState(false);
  const [loadingVersions, setLoadingVersions] = useState(false);
  const [resolving, setResolving] = useState(false);

  const [result, setResult] = useState<RomDownloadResult | null>(null);
  const [logs, setLogs] = useState<LogLine[]>([]);
  const logRef = useRef<HTMLDivElement>(null);

  const [lenovoSn, setLenovoSn] = useState("");
  const [lenovoMtm, setLenovoMtm] = useState("");
  const [lenovoLoading, setLenovoLoading] = useState(false);
  const [lenovoResult, setLenovoResult] = useState<{
    items: { name: string; url: string; note: string; password?: string; matchedMtm?: string }[];
    machine?: string;
    resolvedMtm?: string;
  } | null>(null);
  const [presets, setPresets] = useState<{ label: string; mtm: string }[]>([]);
  const [presetLabel, setPresetLabel] = useState<string | null>(null);

  const [extractPartition, setExtractPartition] = useState("boot");
  const [extractDir, setExtractDir] = useState("");
  const [extracting, setExtracting] = useState(false);
  const [extractProgress, setExtractProgress] = useState(0);
  const [extractResult, setExtractResult] = useState<string | null>(null);
  const extractOpRef = useRef<number | null>(null);
  const extractDoneBufferRef = useRef<DoneBuffer<RomExtractDoneEvent>>(new DoneBuffer());
  const watchdogRef = useRef<DoneWatchdog | null>(null);

  const seriesSeqRef = useRef(0);
  const devicesSeqRef = useRef(0);
  const versionsSeqRef = useRef(0);
  const resolveSeqRef = useRef(0);
  const lenovoSeqRef = useRef(0);

  const pushLog = useCallback((level: LogLine["level"], text: string) => {
    setLogs((l) => [...l.slice(-499), { level, text }]);
  }, []);

  // Settle the extract gate for a matched done event: stop the watchdog, clear
  // the tracked operation, and release the button regardless of ok/failure.
  const applyExtractDone = useCallback(
    (d: RomExtractDoneEvent) => {
      watchdogRef.current?.clear();
      watchdogRef.current = null;
      extractOpRef.current = null;
      setExtracting(false);
      if (d.ok) {
        setExtractResult(d.imagePath ?? null);
        setExtractProgress(100);
        pushLog("success", `分区提取完成：${d.imagePath ?? ""}`);
        toast.success("分区提取完成");
      } else {
        setExtractResult(null);
        pushLog("error", `分区提取失败：${d.error || "未知错误"}`);
        toast.danger("分区提取失败");
      }
    },
    [pushLog]
  );

  // Missing done backstop: release the gate, warn that status is unknown, and
  // ask the backend to cancel so a stalled task does not keep running.
  const onExtractWatchdogTimeout = useCallback(() => {
    watchdogRef.current = null;
    extractOpRef.current = null;
    setExtracting(false);
    pushLog("warn", DONE_TIMEOUT_MESSAGE);
    void api.romExtractCancel().catch(() => undefined);
  }, [pushLog]);

  // Invalidate any in-flight submit request when the page unmounts.
  useEffect(() => () => {
    resolveSeqRef.current++;
    lenovoSeqRef.current++;
    watchdogRef.current?.clear();
    watchdogRef.current = null;
  }, []);

  // ROM-17: load the Lenovo preset model -> MTM table once on mount.
  useEffect(() => {
    let cancelled = false;
    api.romLenovoPresets().then((r) => {
      if (!cancelled && r?.ok) setPresets(r.presets ?? []);
    }).catch(() => undefined);
    return () => {
      cancelled = true;
    };
  }, []);

  // ROM-12: remote partition extraction progress / done events.
  useEffect(() => {
    return onHostEvent((ev) => {
      if (ev.method === "romExtract.progress") {
        const p = ev.args as { percent?: number; operationId?: number };
        if (typeof p?.percent === "number") {
          setExtractProgress(Math.min(100, Math.max(0, p.percent)));
          watchdogRef.current?.bump();
        }
      }
      if (ev.method === "romExtract.done") {
        const d = ev.args as RomExtractDoneEvent;
        if (typeof d?.operationId !== "number") return;
        if (extractOpRef.current === d.operationId) {
          applyExtractDone(d);
        } else {
          // Late event arriving before the waiter subscribes: buffer it so the
          // next submission can match instead of losing the completion.
          extractDoneBufferRef.current.store(d);
        }
      }
    });
  }, [applyExtractDone, pushLog]);

  useEffect(() => {
    logRef.current?.scrollTo({ top: logRef.current.scrollHeight });
  }, [logs]);

  // Load series (maps to legacy FetchRomApiSeriesAsync: GET /series?packageType=&brand=)
  const loadSeries = useCallback(
    async (pkg: PackageType, b: string) => {
      const seq = ++seriesSeqRef.current;
      setLoadingSeries(true);
      try {
        const r = await api.romSeries(pkg, b);
        if (seq !== seriesSeqRef.current) return;
        setSeriesList(r || []);
        pushLog("info", `已加载 ${b} 系列 ${(r || []).length} 个`);
      } catch (e) {
        if (seq !== seriesSeqRef.current) return;
        setSeriesList([]);
        pushLog("warn", `系列列表加载失败：${(e as Error).message}`);
      } finally {
        if (seq === seriesSeqRef.current) setLoadingSeries(false);
      }
    },
    [pushLog]
  );

  // Load devices (maps to legacy FetchRomApiDevicesAsync: GET /devices?packageType=&brand=&series=)
  const loadDevices = useCallback(
    async (pkg: PackageType, b: string, s: string) => {
      const seq = ++devicesSeqRef.current;
      setLoadingDevices(true);
      try {
        const r = await api.romDevices(pkg, b, s);
        if (seq !== devicesSeqRef.current) return;
        setDeviceList(r || []);
        pushLog("info", `已加载机型 ${(r || []).length} 个`);
      } catch (e) {
        if (seq !== devicesSeqRef.current) return;
        setDeviceList([]);
        pushLog("warn", `机型列表加载失败：${(e as Error).message}`);
      } finally {
        if (seq === devicesSeqRef.current) setLoadingDevices(false);
      }
    },
    [pushLog]
  );

  // Load versions (maps to legacy FetchRomApiVersionsAsync: GET /versions?... )
  const loadVersions = useCallback(
    async (pkg: PackageType, b: string, s: string, d: string) => {
      const seq = ++versionsSeqRef.current;
      setLoadingVersions(true);
      try {
        const r = await api.romVersions(pkg, b, s, d);
        if (seq !== versionsSeqRef.current) return;
        setVersionList(r || []);
        pushLog("info", `已加载版本 ${(r || []).length} 个`);
      } catch (e) {
        if (seq !== versionsSeqRef.current) return;
        setVersionList([]);
        pushLog("warn", `版本列表加载失败：${(e as Error).message}`);
      } finally {
        if (seq === versionsSeqRef.current) setLoadingVersions(false);
      }
    },
    [pushLog]
  );

  const onPackageTypeChange = (v: string) => {
    const pkg = v as PackageType;
    setPackageType(pkg);
    setBrand(null);
    setSeries(null);
    setDevice(null);
    setVersion(null);
    setSeriesList([]);
    setDeviceList([]);
    setVersionList([]);
    setResult(null);
    resolveSeqRef.current++;
    pushLog("info", `包类型切换为：${PACKAGE_TYPES.find((p) => p.value === pkg)?.label}`);
  };

  const onBrandChange = (b: string) => {
    setBrand(b);
    setSeries(null);
    setDevice(null);
    setVersion(null);
    setDeviceList([]);
    setVersionList([]);
    setResult(null);
    resolveSeqRef.current++;
    loadSeries(packageType, b);
  };

  const onSeriesChange = (s: string) => {
    setSeries(s);
    setDevice(null);
    setVersion(null);
    setVersionList([]);
    setResult(null);
    resolveSeqRef.current++;
    if (brand) loadDevices(packageType, brand, s);
  };

  const onDeviceChange = (d: string) => {
    setDevice(d);
    setVersion(null);
    setResult(null);
    resolveSeqRef.current++;
    if (brand && series) loadVersions(packageType, brand, series, d);
  };

  // Breadcrumb jump-back: clicking a selected level clears the lower-level selection and results
  const jumpToBrand = () => {
    setSeries(null);
    setDevice(null);
    setVersion(null);
    setDeviceList([]);
    setVersionList([]);
    setResult(null);
    resolveSeqRef.current++;
    pushLog("info", "面包屑回跳：回到品牌层级");
  };
  const jumpToSeries = () => {
    setDevice(null);
    setVersion(null);
    setVersionList([]);
    setResult(null);
    resolveSeqRef.current++;
    pushLog("info", "面包屑回跳：回到系列层级");
  };
  const jumpToDevice = () => {
    setVersion(null);
    setResult(null);
    resolveSeqRef.current++;
    pushLog("info", "面包屑回跳：回到机型层级");
  };

  // Resolve download links (maps to legacy FetchRomApiDownloadLinksAsync: POST /downloadLink)
  const resolveLinks = async () => {
    if (resolving) return;
    if (!brand || !series || !device || !version) {
      pushLog("warn", "请先完整选择 包类型 / 品牌 / 系列 / 机型 / 版本");
      return;
    }
    const seq = ++resolveSeqRef.current;
    setResolving(true);
    pushLog("info", `正在请求下载链接：${brand} · ${series} · ${device} · ${version}`);
    try {
      const r = await api.romDownloadLink({
        packageType,
        brand,
        series,
        device,
        version,
      });
      if (seq !== resolveSeqRef.current) return;
      setResult({
        links: r?.links ?? [],
        requestHeaders: r?.requestHeaders ?? {},
        resolveRoute: r?.resolveRoute ?? "",
        linkOptions: r?.linkOptions ?? [],
      });
      const count = r?.links?.length ?? 0;
      if (count > 0) {
        pushLog("success", `解析到 ${count} 条下载链接`);
        toast.success(`已解析 ${count} 条下载链接`);
      } else {
        pushLog("warn", "后端未返回下载链接");
      }
    } catch (e) {
      if (seq !== resolveSeqRef.current) return;
      setResult(null);
      pushLog("error", `下载链接解析失败：${(e as Error).message}`);
      toast.danger(`下载链接解析失败：${(e as Error).message}`);
    } finally {
      if (seq === resolveSeqRef.current) setResolving(false);
    }
  };

  const copyLink = async (link: string) => {
    try {
      await navigator.clipboard.writeText(link);
      pushLog("success", "链接已复制到剪贴板");
      toast.success("链接已复制到剪贴板");
    } catch {
      pushLog("warn", "剪贴板不可用，请手动选择复制");
    }
  };

  const copyPrimaryLink = async () => {
    if (!result || result.links.length === 0) return;
    const primary = primaryLinkOf(result.links, result.linkOptions);
    if (!primary) return;
    const recommended = result.linkOptions.some(
      (o) => o.isPrimary && o.url.trim().toLowerCase() === primary.trim().toLowerCase()
    );
    try {
      await navigator.clipboard.writeText(primary);
      pushLog(
        "success",
        recommended
          ? "已复制线路一链接到剪贴板，请复制链接到下载器下载"
          : "已复制线路二链接到剪贴板，请复制链接到下载器下载"
      );
      toast.success("主链已复制到剪贴板");
    } catch {
      pushLog("warn", "剪贴板不可用，请手动选择复制");
    }
  };

  const openExternal = async (url: string) => {
    try {
      await api.shellOpenExternal(url);
    } catch {
      pushLog("warn", "无法唤起外部浏览器");
    }
  };

  // Launch the external downloader (maps to legacy LaunchNekoDownloader / LaunchNdmDownloader)
  const launchDownloader = async (name: "neko" | "ndm") => {
    const label = name === "neko" ? "NekoDownloader" : "NdmDownloader";
    try {
      const r = await api.romLaunchDownloader(name);
      if (r?.ok) {
        pushLog("success", `已启动 ${label}`);
      } else {
        pushLog("error", `${label} 启动失败：${r?.error || "未找到程序"}`);
      }
    } catch (e) {
      pushLog("error", `${label} 启动失败：${(e as Error).message}`);
    }
  };

  // Lenovo SN/MTM lookup; <paramref name="mtmOverride"/> lets a preset selection
  // query immediately without waiting for the controlled state to settle.
  const queryLenovo = async (mtmOverride?: string) => {
    if (lenovoLoading) return;
    const sn = lenovoSn.trim();
    const mtm = (mtmOverride ?? lenovoMtm).trim();
    if (!sn && !mtm) {
      pushLog("warn", "请输入 SN 序列号或 MTM 机型编号");
      return;
    }
    const seq = ++lenovoSeqRef.current;
    setLenovoLoading(true);
    pushLog("info", `Lenovo 查询：SN=${sn || "-"} MTM=${mtm || "-"}`);
    try {
      const r = await api.romLenovoQuery({
        sn: sn || undefined,
        mtm: mtm || undefined,
      });
      if (seq !== lenovoSeqRef.current) return;
      if (r?.ok) {
        setLenovoResult({
          items: r.items || [],
          machine: r.machine,
          resolvedMtm: r.resolvedMtm,
        });
        pushLog("success", `Lenovo 查询返回 ${(r.items || []).length} 条刷机包信息`);
        toast.success(`查询到 ${(r.items || []).length} 条刷机包信息`);
      } else {
        setLenovoResult(null);
        pushLog("error", `Lenovo 查询失败：${r?.error || "未知错误"}`);
        toast.danger("Lenovo 查询失败");
      }
    } catch (e) {
      if (seq !== lenovoSeqRef.current) return;
      setLenovoResult(null);
      pushLog("error", `Lenovo 查询失败：${(e as Error).message}`);
      toast.danger("Lenovo 查询失败");
    } finally {
      if (seq === lenovoSeqRef.current) setLenovoLoading(false);
    }
  };

  // ROM-17: preset model selection writes the mapped MTM and queries at once.
  const onPresetChange = (label: string) => {
    const preset = presets.find((p) => p.label === label);
    setPresetLabel(label || null);
    if (!preset) return;
    setLenovoMtm(preset.mtm);
    setLenovoSn("");
    void queryLenovo(preset.mtm);
  };

  const copyPassword = async (password: string) => {
    try {
      await navigator.clipboard.writeText(password);
      pushLog("success", "解压密码已复制到剪贴板");
      toast.success("解压密码已复制");
    } catch {
      pushLog("warn", "剪贴板不可用，请手动选择复制");
    }
  };

  // ROM-12: fetch the remote package link and extract one partition image.
  const startExtract = async () => {
    if (extracting) return;
    if (!ready) {
      pushLog("warn", "请先完整选择 品牌 / 系列 / 机型 / 版本");
      return;
    }
    if (!extractDir.trim()) {
      pushLog("warn", "请选择本地保存目录");
      return;
    }
    setExtracting(true);
    setExtractProgress(0);
    setExtractResult(null);
    pushLog("info", `开始提取分区 ${extractPartition}，保存到 ${extractDir.trim()}`);
    try {
      const r = await api.romExtractPartition({
        packageType,
        brand: brand!,
        series: series!,
        device: device!,
        version: version!,
        partition: extractPartition,
        saveDir: extractDir.trim(),
      });
      if (r?.ok && typeof r.operationId === "number") {
        const buffered = extractDoneBufferRef.current.take({ operationId: r.operationId });
        // Drop leftovers from the superseded task before arming the watchdog.
        extractDoneBufferRef.current.clear();
        if (buffered) {
          applyExtractDone(buffered);
        } else {
          extractOpRef.current = r.operationId;
          watchdogRef.current?.clear();
          watchdogRef.current = startDoneWatchdogBudget(
            ROM_EXTRACT_WATCHDOG_BUDGET_MS,
            onExtractWatchdogTimeout
          );
        }
      } else {
        watchdogRef.current?.clear();
        watchdogRef.current = null;
        setExtracting(false);
        pushLog("error", `提取启动失败：${r?.error || "未知错误"}`);
        toast.danger("提取启动失败");
      }
    } catch (e) {
      watchdogRef.current?.clear();
      watchdogRef.current = null;
      setExtracting(false);
      pushLog("error", `提取启动失败：${(e as Error).message}`);
      toast.danger("提取启动失败");
    }
  };

  const cancelExtract = async () => {
    try {
      const r = await api.romExtractCancel();
      // Accepted cancellation releases the local gate immediately; the backend
      // still sends romExtract.done when it settles, which the buffer absorbs.
      if (r?.ok) {
        watchdogRef.current?.clear();
        watchdogRef.current = null;
        extractOpRef.current = null;
        setExtracting(false);
      }
      pushLog("warn", "已请求取消分区提取");
    } catch {
      pushLog("warn", "取消请求失败");
    }
  };

  const pickExtractDir = async () => {
    const r = await api.folderPick("选择分区镜像保存目录");
    if (r?.path) {
      setExtractDir(r.path);
      pushLog("info", `保存目录：${r.path}`);
    }
  };

  const brands = BRAND_OPTIONS[packageType];
  const ready = Boolean(brand && series && device && version);

  // Breadcrumb levels: brand -> series -> device -> version; the deepest selected level is the current item
  const deepest: string = version
    ? "version"
    : device
      ? "device"
      : series
        ? "series"
        : brand
          ? "brand"
          : "none";
  const crumbs: {
    key: string;
    text: string;
    selected: boolean;
    current: boolean;
    press?: () => void;
  }[] = [
    { key: "brand", text: brand ?? "选择品牌", selected: Boolean(brand), current: deepest === "brand", press: jumpToBrand },
    { key: "series", text: series ?? "选择系列", selected: Boolean(series), current: deepest === "series", press: jumpToSeries },
    { key: "device", text: device ?? "选择机型", selected: Boolean(device), current: deepest === "device", press: jumpToDevice },
    { key: "version", text: version ?? "选择版本", selected: Boolean(version), current: deepest === "version" },
  ];

  const statusText = resolving
    ? "解析中"
    : result
      ? `已解析 ${result.links.length} 条链接`
      : "待选择条件";

  return (
    <div className="mx-auto max-w-[1400px] px-6 py-6">
      {/* Header */}
      <div className="mb-4 flex items-start justify-between">
        <div>
          <h1 className="page-title">ROM 专区</h1>
          <p className="page-subtitle">
            官方 ROM 检索与下载链接解析
          </p>
        </div>
        <div className="flex items-center gap-3">
          <Chip color="default" variant="soft" size="md">
            数据源：{ROM_API_BASE}
          </Chip>
          <Chip
            color={resolving ? "accent" : result ? "success" : "default"}
            variant="soft"
            size="md"
          >
            {statusText}
          </Chip>
          <Button
            variant="outline"
            size="sm"
            isDisabled={!brand}
            onPress={() => brand && loadSeries(packageType, brand)}
          >
            <RefreshCw size={14} />
            刷新系列
          </Button>
        </div>
      </div>

      <div className="flex flex-col gap-3">
        <div className="grid grid-cols-[minmax(0,1fr)_320px] gap-3">
          {/* Primary column: core actions */}
          <div className="flex min-w-0 flex-col gap-3">
            {/* Filter conditions */}
            <Card>
              <Card.Header>
                <h2 className="card__title flex items-center gap-2 text-[15px]">
                  <Filter size={16} className="text-accent" /> 筛选条件
                </h2>
              </Card.Header>
              <Card.Content className="flex flex-col gap-4">
                <Breadcrumbs className="text-[12.5px]">
                  {/* The breadcrumb press handlers are event handlers that bump the
                      race-guard ref only on user click; the ref is never read
                      during render. The handlers are stored on crumbs above. */}
                  {/* eslint-disable-next-line react-hooks/refs */}
                  {crumbs.map((c) => (
                    <Breadcrumbs.Item
                      key={c.key}
                      onPress={c.selected && !c.current ? c.press : undefined}
                      className={
                        !c.selected
                          ? "[&_.breadcrumbs__link]:text-foreground/35"
                          : c.current
                            ? "[&_.breadcrumbs__link]:font-semibold [&_.breadcrumbs__link]:text-accent"
                            : "[&_.breadcrumbs__link]:font-medium [&_.breadcrumbs__link]:hover:underline"
                      }
                    >
                      {c.text}
                    </Breadcrumbs.Item>
                  ))}
                </Breadcrumbs>
                <div className="grid grid-cols-3 gap-3">
                  <RomSelect
                    label="包类型"
                    value={packageType}
                    onChange={onPackageTypeChange}
                    options={PACKAGE_TYPES.map((p) => [p.value, p.label] as [string, string])}
                  />
                  <RomSelect
                    label="品牌"
                    value={brand}
                    onChange={onBrandChange}
                    options={brands.map((b) => [b, b] as [string, string])}
                    placeholder="选择品牌"
                  />
                  <RomSelect
                    label="系列"
                    value={series}
                    onChange={onSeriesChange}
                    options={seriesList.map((s) => [s, s] as [string, string])}
                    placeholder={brand ? "选择系列" : "先选品牌"}
                    disabled={!brand || loadingSeries}
                    loading={loadingSeries}
                  />
                  <RomSelect
                    label="机型"
                    value={device}
                    onChange={onDeviceChange}
                    options={deviceList.map((d) => [d, d] as [string, string])}
                    placeholder={series ? "选择机型" : "先选系列"}
                    disabled={!series || loadingDevices}
                    loading={loadingDevices}
                  />
                  <RomSelect
                    label="版本"
                    value={version}
                    onChange={setVersion}
                    options={versionList.map((v) => [v, v] as [string, string])}
                    placeholder={device ? "选择版本" : "先选机型"}
                    disabled={!device || loadingVersions}
                    loading={loadingVersions}
                  />
                </div>
                <Button
                  variant="primary"
                  size="md"
                  fullWidth
                  isPending={resolving}
                  isDisabled={!ready || resolving}
                  onPress={resolveLinks}
                >
                  <Download size={15} />
                  解析下载链接
                </Button>
              </Card.Content>
            </Card>

            {/* Download link results */}
            <Card className="flex flex-1 flex-col">
              <Card.Header className="flex items-center justify-between gap-2">
                <h2 className="card__title flex items-center gap-2 text-[15px]">
                  <Link2 size={16} className="text-accent" /> 下载链接
                </h2>
                <div className="flex items-center gap-3">
                  {isXiaomiBrand(brand) && result && result.links.length > 0 && (
                    <Button variant="outline" size="sm" onPress={copyPrimaryLink}>
                      <Copy size={13} />
                      复制主链
                    </Button>
                  )}
                  {result?.resolveRoute && (
                    <span className="text-[12px] text-foreground/50">
                      解析路线：{resolveRouteLabel(result.resolveRoute)}
                    </span>
                  )}
                </div>
              </Card.Header>
              <Card.Content className="flex flex-1 flex-col">
                {(!result || result.links.length === 0) && (
                  <div className="flex flex-1 flex-col items-center justify-center gap-2 py-10 text-center">
                    <Link2 size={22} className="text-foreground/25" />
                    <p className="text-[12.5px] text-foreground/45">
                      {ready
                        ? "条件已齐备，点击按钮获取直链"
                        : "完整选择 品牌 / 系列 / 机型 / 版本后解析下载链接"}
                    </p>
                    <Button
                      variant="outline"
                      size="sm"
                      isDisabled={!ready || resolving}
                      onPress={resolveLinks}
                    >
                      <Download size={13} />
                      解析下载链接
                    </Button>
                  </div>
                )}

                {result && result.links.length > 0 && (
                  <div className="flex flex-col gap-2">
                    {result.links.map((link, i) => {
                      const option = optionForLink(result.linkOptions, link);
                      const label =
                        option?.label.trim() || (isXiaomiBrand(brand) ? "线路二" : "");
                      return (
                        <div
                          key={i}
                          className="flex items-center gap-2 rounded-xl border border-foreground/10 bg-surface px-3 py-2 transition-colors hover:bg-accent/5"
                        >
                          {label && (
                            <span className="shrink-0 rounded-md bg-accent/10 px-1.5 py-0.5 text-[11px] font-medium text-accent">
                              {label}
                            </span>
                          )}
                          {option?.isPrimary && (
                            <span className="shrink-0 rounded-md bg-success/10 px-1.5 py-0.5 text-[11px] font-medium text-success">
                              主链
                            </span>
                          )}
                          <span className="min-w-0 flex-1 truncate font-mono text-[12px] text-foreground/75">
                            {link}
                          </span>
                          <Button
                            variant="outline"
                            size="sm"
                            onPress={() => openExternal(link)}
                          >
                            <ExternalLink size={13} />
                            打开
                          </Button>
                          <Button
                            variant="ghost"
                            size="sm"
                            isIconOnly
                            onPress={() => copyLink(link)}
                            aria-label="复制链接"
                          >
                            <Copy size={13} />
                          </Button>
                        </div>
                      );
                    })}

                    {result.requestHeaders &&
                      Object.keys(result.requestHeaders).length > 0 && (
                        <div className="mt-2 rounded-xl bg-foreground/[0.03] p-3">
                          <div className="mb-1.5 text-[12px] font-semibold text-foreground/60">
                            请求头（下载时需携带，共{" "}
                            {Object.keys(result.requestHeaders).length} 项）
                          </div>
                          {Object.entries(result.requestHeaders).map(([k, v]) => (
                            <div
                              key={k}
                              className="flex items-baseline gap-2 border-b border-foreground/5 py-1 text-[11.5px]"
                            >
                              <span className="shrink-0 font-medium text-accent">
                                {k}
                              </span>
                              <span className="min-w-0 truncate text-foreground/60">
                                {v}
                              </span>
                            </div>
                          ))}
                        </div>
                      )}
                  </div>
                )}
              </Card.Content>
            </Card>

          </div>

          {/* Narrow column: auxiliary area */}
          <div className="flex flex-col gap-3">
            <Card>
              <Card.Header>
                <h2 className="card__title flex items-center gap-2 text-[15px]">
                  <ExternalLink size={16} className="text-accent" /> 外部下载器
                </h2>
              </Card.Header>
              <Card.Content className="flex flex-col gap-2">
                <Button
                  variant="outline"
                  size="sm"
                  onPress={() => launchDownloader("neko")}
                >
                  <ExternalLink size={13} />
                  NekoDownloader
                </Button>
                <Button
                  variant="outline"
                  size="sm"
                  onPress={() => launchDownloader("ndm")}
                >
                  <ExternalLink size={13} />
                  NdmDownloader
                </Button>
              </Card.Content>
            </Card>

            <Card>
              <Card.Header>
                <h2 className="card__title flex items-center gap-2 text-[15px]">
                  <Globe size={16} className="text-accent" /> Lenovo SN/MTM 查询
                </h2>
              </Card.Header>
              <Card.Content className="flex flex-col gap-3">
                {presets.length > 0 && (
                  <RomSelect
                    label="预设机型（选中即查询）"
                    value={presetLabel}
                    onChange={onPresetChange}
                    options={presets.map((p) => [p.label, p.label] as [string, string])}
                    placeholder="Y700 二代 / 三代 / 四代 / 五代"
                  />
                )}
                <TextField value={lenovoSn} onChange={setLenovoSn}>
                  <Label>SN 序列号</Label>
                  <Input placeholder="输入主机 SN" />
                </TextField>
                <TextField value={lenovoMtm} onChange={setLenovoMtm}>
                  <Label>MTM 机型编号</Label>
                  <Input placeholder="输入 MTM" />
                </TextField>
                <Button
                  variant="secondary"
                  size="sm"
                  isPending={lenovoLoading}
                  isDisabled={lenovoLoading}
                  onPress={() => queryLenovo()}
                >
                  <Search size={14} />
                  查询
                </Button>

                {lenovoResult && (
                  <div className="flex flex-col gap-2">
                    {lenovoResult.machine && (
                      <p className="text-[12px] text-foreground/55">
                        机型：{lenovoResult.machine}
                      </p>
                    )}
                    {lenovoResult.items.length === 0 ? (
                      <p className="text-[12.5px] text-foreground/45">
                        未查询到刷机包信息
                      </p>
                    ) : (
                      lenovoResult.items.map((it, i) => (
                        <div
                          key={i}
                          className="flex flex-wrap items-center gap-1.5 rounded-xl border border-foreground/10 px-3 py-2 transition-colors hover:bg-accent/5"
                        >
                          <span className="text-[12.5px] font-medium">{it.name}</span>
                          {it.note && (
                            <span className="w-full text-[11px] text-foreground/45">
                              {it.note}
                            </span>
                          )}
                          {it.password && (
                            <span className="flex w-full items-center gap-1.5 text-[11.5px]">
                              <span className="text-foreground/55">解压密码：</span>
                              <span className="font-mono text-accent">{it.password}</span>
                              <Button
                                variant="ghost"
                                size="sm"
                                isIconOnly
                                onPress={() => copyPassword(it.password!)}
                                aria-label="复制解压密码"
                              >
                                <Copy size={12} />
                              </Button>
                            </span>
                          )}
                          <Button
                            variant="ghost"
                            size="sm"
                            onPress={() => openExternal(it.url)}
                            className="ml-auto h-auto min-w-0 p-0 text-[11.5px] text-accent hover:text-accent hover:underline"
                          >
                            打开链接
                          </Button>
                        </div>
                      ))
                    )}
                  </div>
                )}
              </Card.Content>
            </Card>

            {/* ROM-12: remote full-package partition extraction */}
            <Card>
              <Card.Header>
                <h2 className="card__title flex items-center gap-2 text-[15px]">
                  <FileDown size={16} className="text-accent" /> 分区直出
                </h2>
              </Card.Header>
              <Card.Content className="flex flex-col gap-3">
                <div className="flex flex-col gap-3">
                  <RomSelect
                    label="提取分区"
                    value={extractPartition}
                    onChange={setExtractPartition}
                    options={EXTRACT_PARTITIONS.map((p) => [p, p] as [string, string])}
                  />
                  <TextField value={extractDir} onChange={setExtractDir}>
                    <Label>保存目录</Label>
                    <Input placeholder="选择本地保存目录" />
                  </TextField>
                </div>
                <div className="flex items-center gap-2">
                  <Button variant="outline" size="sm" onPress={pickExtractDir}>
                    <FolderOpen size={13} />
                    浏览
                  </Button>
                  <Button
                    variant="primary"
                    size="sm"
                    isPending={extracting}
                    isDisabled={!ready || extracting}
                    onPress={startExtract}
                  >
                    <FileDown size={13} />
                    提取分区
                  </Button>
                  {extracting && (
                    <Button variant="ghost" size="sm" onPress={cancelExtract}>
                      取消
                    </Button>
                  )}
                </div>
                {extracting && (
                  <ProgressBar
                    value={extractProgress}
                    color={extractProgress >= 100 ? "success" : "accent"}
                    size="md"
                  />
                )}
                {extractResult && (
                  <p className="truncate font-mono text-[12px] text-success" title={extractResult}>
                    已保存：{extractResult}
                  </p>
                )}
                <p className="text-[11.5px] leading-relaxed text-foreground/45">
                  从云端全量包远程读取并提取 boot / init_boot / dtbo / recovery /
                  vendor_boot 镜像，无需整包下载；保存目录受路径策略约束。
                </p>
              </Card.Content>
            </Card>
          </div>
        </div>

        {/* Notice bar */}
        <div className="rounded-2xl border border-foreground/10 bg-surface p-3 text-[12px] leading-relaxed text-foreground/50">
          <span className="font-semibold text-foreground/70">说明：</span>
          ROM 列表来自远程 ROM API（{ROM_API_BASE}，环境变量
          VIOLET_ROM_API_BASE 可覆盖），包类型分全量包 / 售后包，覆盖 OPPO /
          OnePlus / Realme / Xiaomi / Redmi / 魅族；OPPO / OnePlus / Realme
          自动经 C16 本地动态服务解析直链（失败回退原链），魅族固件自动跟随
          flyme 重定向解析；Lenovo 查询使用官方配置查询接口（SN /
          MTM），结果链接由系统浏览器打开。
        </div>

        {/* ROM-16: network troubleshooting hint only; no privilege-escalation DNS script, no backend method */}
        <div className="rounded-2xl border border-amber-500/20 bg-amber-500/5 p-3 text-[12px] leading-relaxed text-amber-700 dark:text-amber-400">
          <span className="font-semibold">网络异常：</span>
          请手动修改 DNS 并刷新缓存后重试，本页不提供提权改 DNS 的脚本或接口。
        </div>

        {/* Log strip (full-width bottom) */}
        <Card className="shrink-0">
          <Card.Header className="flex items-center justify-between">
            <h2 className="card__title flex items-center gap-2 text-[15px]">
              <FileText size={16} className="text-accent" /> 日志
            </h2>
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
              className="mono-log min-h-24 max-h-44 overflow-y-auto bg-foreground/[0.03] p-3 text-[11.5px] leading-relaxed"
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

      {/* Toast notification area (defaults to the global toastQueue; bottom-positioned and auto-dismissed) */}
      <Toast.Provider />
    </div>
  );
}

interface RomSelectProps {
  label: string;
  value: string | null;
  onChange: (v: string) => void;
  options: [string, string][];
  placeholder?: string;
  disabled?: boolean;
  loading?: boolean;
}

function RomSelect({
  label,
  value,
  onChange,
  options,
  placeholder,
  disabled,
  loading,
}: RomSelectProps) {
  return (
    <div className="min-w-0">
      <div className="mb-1.5 flex items-center justify-between text-[12px] font-medium text-foreground/60">
        <span>{label}</span>
        {loading && <Spinner size="sm" />}
      </div>
      <Select
        value={value}
        onChange={(k) => onChange(String(k ?? ""))}
        placeholder={placeholder}
        isDisabled={disabled}
        fullWidth
      >
        <Select.Trigger>
          <Select.Value />
        </Select.Trigger>
        <Select.Popover>
          <ListBox>
            {options.map(([id, text]) => (
              <ListBox.Item key={id} id={id}>
                {text}
              </ListBox.Item>
            ))}
          </ListBox>
        </Select.Popover>
      </Select>
    </div>
  );
}
