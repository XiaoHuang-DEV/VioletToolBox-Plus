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
import ConfirmDialog, { ConfirmSpec } from "../components/ConfirmDialog";
import { api, onHostEvent, type RomLinkOption } from "../lib/api";
import { useHostPlatform } from "../lib/hostPlatform";
import { userMessage } from "../lib/userMessage";
import { useI18n, type I18nKey } from "../i18n";
import {
  startDoneWatchdogBudget,
  DoneBuffer,
  doneTimeoutMessage,
  type DoneWatchdog,
} from "../lib/awaitDone";
import { useLogLines } from "../lib/useLogLines";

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

const ROUTE_LABEL_KEYS: Record<string, I18nKey> = {
  line1: "rom.route.line1",
  line2: "rom.route.line2",
};

const isXiaomiBrand = (value?: string | null) =>
  !!value && XIAOMI_BRANDS.some((b) => b.toLowerCase() === value.toLowerCase());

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
// afterSales series map: OPPO/Realme/OnePlus/Xiaomi/Redmi/Meizu (Meizu via compact index);
// full package: OPPO/OnePlus/Realme/Xiaomi/Redmi, with Meizu resolved through its compact entry.
const PACKAGE_TYPES: { value: PackageType; labelKey: I18nKey }[] = [
  { value: "full", labelKey: "rom.package.full" },
  { value: "afterSales", labelKey: "rom.package.afterSales" },
];

const BRAND_OPTIONS: Record<PackageType, string[]> = {
  full: ["OPPO", "OnePlus", "Realme", "Xiaomi", "Redmi", "魅族"], // i18n-ignore: backend brand protocol values sent to the ROM API; kept verbatim
  afterSales: ["OPPO", "OnePlus", "Realme", "Xiaomi", "Redmi", "魅族"], // i18n-ignore: backend brand protocol values sent to the ROM API; kept verbatim
};


export default function Rom() {
  const { t } = useI18n();
  const platform = useHostPlatform();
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
  const [networkRepair, setNetworkRepair] = useState<ConfirmSpec | null>(null);

  const [result, setResult] = useState<RomDownloadResult | null>(null);
  const { logs, pushLog, clearLogs } = useLogLines();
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

  // DNS repair runs elevated, so the confirm dialog maps one-to-one to the
  // backend RequireConfirm gate; the helper only reports an exit code.
  const applyNetworkRepair = useCallback(async () => {
    pushLog("info", t("rom.log.networkRepairStart"));
    try {
      const r = await api.romRepairNetwork("NETWORK-REPAIR");
      if (r?.ok) {
        pushLog("success", t("rom.log.networkRepairDone"));
        if (r.probe) pushLog("success", t("rom.log.networkProbeOk", { host: "violettool.top", address: r.probe }));
        else pushLog("warn", t("rom.log.networkProbeFailed", { host: "violettool.top" }));
        toast.success(t("rom.toast.networkRepairDone"));
        return;
      }
      const message = r?.error || t("rom.log.unknownError");
      pushLog("error", t("rom.log.networkRepairFailed", { error: message }));
      toast.danger(t("rom.toast.networkRepairFailed", { error: message }));
    } catch (e) {
      const message = (e as Error).message;
      pushLog("error", t("rom.log.networkRepairFailed", { error: message }));
      toast.danger(t("rom.toast.networkRepairFailed", { error: message }));
    }
  }, [pushLog, t]);

  const confirmNetworkRepair = useCallback(() => {
    setNetworkRepair({
      title: t("rom.network.confirmTitle"),
      description: t("rom.network.confirmDesc"),
      confirmText: "NETWORK-REPAIR",
      confirmLabel: t("rom.network.button"),
      action: () => {
        void applyNetworkRepair();
      },
    });
  }, [applyNetworkRepair, t]);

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
        pushLog("success", t("rom.log.extractDone"));
        toast.success(t("rom.toast.extractDone"));
      } else {
        setExtractResult(null);
        pushLog("error", t("rom.log.extractFailed", { error: userMessage(d.error) || t("rom.log.unknownError") }));
        toast.danger(t("rom.toast.extractFailed"));
      }
    },
    [pushLog, t]
  );

  // Missing done backstop: release the gate, warn that status is unknown, and
  // ask the backend to cancel so a stalled task does not keep running.
  const onExtractWatchdogTimeout = useCallback(() => {
    watchdogRef.current = null;
    extractOpRef.current = null;
    setExtracting(false);
    pushLog("warn", doneTimeoutMessage());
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
        pushLog("info", t("rom.log.seriesLoaded", { brand: b, count: (r || []).length }));
      } catch (e) {
        if (seq !== seriesSeqRef.current) return;
        setSeriesList([]);
        pushLog("warn", t("rom.log.seriesLoadFailed", { error: userMessage((e as Error).message) }));
      } finally {
        if (seq === seriesSeqRef.current) setLoadingSeries(false);
      }
    },
    [pushLog, t]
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
        pushLog("info", t("rom.log.devicesLoaded", { count: (r || []).length }));
      } catch (e) {
        if (seq !== devicesSeqRef.current) return;
        setDeviceList([]);
        pushLog("warn", t("rom.log.devicesLoadFailed", { error: userMessage((e as Error).message) }));
      } finally {
        if (seq === devicesSeqRef.current) setLoadingDevices(false);
      }
    },
    [pushLog, t]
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
        pushLog("info", t("rom.log.versionsLoaded", { count: (r || []).length }));
      } catch (e) {
        if (seq !== versionsSeqRef.current) return;
        setVersionList([]);
        pushLog("warn", t("rom.log.versionsLoadFailed", { error: userMessage((e as Error).message) }));
      } finally {
        if (seq === versionsSeqRef.current) setLoadingVersions(false);
      }
    },
    [pushLog, t]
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
    setLoadingSeries(false);
    setLoadingDevices(false);
    setLoadingVersions(false);
    resolveSeqRef.current++;
    seriesSeqRef.current++;
    devicesSeqRef.current++;
    versionsSeqRef.current++;
    const pkgType = PACKAGE_TYPES.find((p) => p.value === pkg);
    pushLog("info", t("rom.log.packageSwitched", { label: pkgType ? t(pkgType.labelKey) : pkg }));
  };

  const onBrandChange = (b: string) => {
    setBrand(b);
    setSeries(null);
    setDevice(null);
    setVersion(null);
    setSeriesList([]);
    setDeviceList([]);
    setVersionList([]);
    setResult(null);
    setLoadingDevices(false);
    setLoadingVersions(false);
    resolveSeqRef.current++;
    devicesSeqRef.current++;
    versionsSeqRef.current++;
    loadSeries(packageType, b);
  };

  const onSeriesChange = (s: string) => {
    setSeries(s);
    setDevice(null);
    setVersion(null);
    setDeviceList([]);
    setVersionList([]);
    setResult(null);
    setLoadingVersions(false);
    resolveSeqRef.current++;
    versionsSeqRef.current++;
    if (brand) {
      loadDevices(packageType, brand, s);
    } else {
      devicesSeqRef.current++;
      setLoadingDevices(false);
    }
  };

  const onDeviceChange = (d: string) => {
    setDevice(d);
    setVersion(null);
    setVersionList([]);
    setResult(null);
    resolveSeqRef.current++;
    if (brand && series) {
      loadVersions(packageType, brand, series, d);
    } else {
      versionsSeqRef.current++;
      setLoadingVersions(false);
    }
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
    devicesSeqRef.current++;
    versionsSeqRef.current++;
    setLoadingDevices(false);
    setLoadingVersions(false);
    pushLog("info", t("rom.log.crumbBrand"));
  };
  const jumpToSeries = () => {
    setDevice(null);
    setVersion(null);
    setVersionList([]);
    setResult(null);
    resolveSeqRef.current++;
    versionsSeqRef.current++;
    setLoadingVersions(false);
    pushLog("info", t("rom.log.crumbSeries"));
  };
  const jumpToDevice = () => {
    setVersion(null);
    setResult(null);
    resolveSeqRef.current++;
    pushLog("info", t("rom.log.crumbDevice"));
  };

  // Resolve download links (maps to legacy FetchRomApiDownloadLinksAsync: POST /downloadLink)
  const resolveLinks = async () => {
    if (resolving) return;
    if (!brand || !series || !device || !version) {
      pushLog("warn", t("rom.warn.pickAll"));
      return;
    }
    const seq = ++resolveSeqRef.current;
    setResolving(true);
    pushLog("info", t("rom.log.requestingLinks", { brand, series, device, version }));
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
        pushLog("success", t("rom.log.linksResolved", { count }));
        toast.success(t("rom.toast.linksResolved", { count }));
      } else {
        pushLog("warn", t("rom.warn.noLinks"));
      }
    } catch (e) {
      if (seq !== resolveSeqRef.current) return;
      setResult(null);
      pushLog("error", t("rom.log.resolveFailed", { error: userMessage((e as Error).message) }));
      toast.danger(t("rom.toast.resolveFailed", { error: userMessage((e as Error).message) }));
    } finally {
      if (seq === resolveSeqRef.current) setResolving(false);
    }
  };

  const copyLink = async (link: string) => {
    try {
      await navigator.clipboard.writeText(link);
      pushLog("success", t("rom.log.linkCopied"));
      toast.success(t("rom.toast.linkCopied"));
    } catch {
      pushLog("warn", t("rom.warn.clipboardUnavailable"));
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
        recommended ? t("rom.log.primaryCopied") : t("rom.log.secondaryCopied")
      );
      toast.success(t("rom.toast.primaryCopied"));
    } catch {
      pushLog("warn", t("rom.warn.clipboardUnavailable"));
    }
  };

  const openExternal = async (url: string) => {
    try {
      await api.shellOpenExternal(url);
    } catch {
      pushLog("warn", t("rom.warn.noBrowser"));
    }
  };

  // Launch the external downloader (maps to legacy LaunchNekoDownloader / LaunchNdmDownloader)
  const launchDownloader = async (name: "neko" | "ndm") => {
    const label = t(name === "neko" ? "rom.button.downloaderPrimary" : "rom.button.downloaderBackup");
    try {
      const r = await api.romLaunchDownloader(name);
      if (r?.ok) {
        pushLog("success", t("rom.log.launched", { label }));
      } else {
        pushLog("error", t("rom.log.launchFailed", { label, error: userMessage(r?.error) || t("rom.error.programNotFound") }));
      }
    } catch (e) {
      pushLog("error", t("rom.log.launchFailed", { label, error: userMessage((e as Error).message) }));
    }
  };

  // Lenovo SN/MTM lookup; <paramref name="mtmOverride"/> lets a preset selection
  // query immediately without waiting for the controlled state to settle.
  const queryLenovo = async (mtmOverride?: string) => {
    if (lenovoLoading) return;
    const sn = lenovoSn.trim();
    const mtm = (mtmOverride ?? lenovoMtm).trim();
    if (!sn && !mtm) {
      pushLog("warn", t("rom.warn.pickSnMtm"));
      return;
    }
    const seq = ++lenovoSeqRef.current;
    setLenovoLoading(true);
    pushLog("info", t("rom.log.lenovoQuery", { sn: sn || "-", mtm: mtm || "-" }));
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
        pushLog("success", t("rom.log.lenovoFound", { count: (r.items || []).length }));
        toast.success(t("rom.toast.lenovoFound", { count: (r.items || []).length }));
      } else {
        setLenovoResult(null);
        pushLog("error", t("rom.log.lenovoFailed", { error: userMessage(r?.error) || t("rom.log.unknownError") }));
        toast.danger(t("rom.toast.lenovoFailed"));
      }
    } catch (e) {
      if (seq !== lenovoSeqRef.current) return;
      setLenovoResult(null);
      pushLog("error", t("rom.log.lenovoFailed", { error: userMessage((e as Error).message) }));
      toast.danger(t("rom.toast.lenovoFailed"));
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
      pushLog("success", t("rom.log.passwordCopied"));
      toast.success(t("rom.toast.passwordCopied"));
    } catch {
      pushLog("warn", t("rom.warn.clipboardUnavailable"));
    }
  };

  // ROM-12: fetch the remote package link and extract one partition image.
  const startExtract = async () => {
    if (extracting) return;
    if (!ready) {
      pushLog("warn", t("rom.warn.pickBrandSeriesDevice"));
      return;
    }
    if (!extractDir.trim()) {
      pushLog("warn", t("rom.warn.pickSaveDir"));
      return;
    }
    setExtracting(true);
    setExtractProgress(0);
    setExtractResult(null);
    pushLog("info", t("rom.log.extractStart", { partition: extractPartition }));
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
        pushLog("error", t("rom.log.extractStartFailed", { error: userMessage(r?.error) || t("rom.log.unknownError") }));
        toast.danger(t("rom.toast.extractStartFailed"));
      }
    } catch (e) {
      watchdogRef.current?.clear();
      watchdogRef.current = null;
      setExtracting(false);
      pushLog("error", t("rom.log.extractStartFailed", { error: userMessage((e as Error).message) }));
      toast.danger(t("rom.toast.extractStartFailed"));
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
        pushLog("warn", t("rom.log.cancelRequested"));
      } else {
        const detail = userMessage((r as { error?: string; message?: string } | null)?.error || (r as { error?: string; message?: string } | null)?.message);
        pushLog("warn", detail ? `${t("rom.warn.cancelFailed")} (${detail})` : t("rom.warn.cancelFailed"));
      }
    } catch {
      // The cancel invoke itself failed: release the local gate instead of holding
      // it until the watchdog times out; the backend task still settles and the
      // done event (or the watchdog backstop) owns the final release.
      watchdogRef.current?.clear();
      watchdogRef.current = null;
      extractOpRef.current = null;
      setExtracting(false);
      pushLog("warn", t("rom.warn.cancelFailed"));
    }
  };

  const pickExtractDir = async () => {
    const r = await api.folderPick(t("rom.pick.saveDir"));
    if (r?.path) {
      setExtractDir(r.path);
      pushLog("info", t("rom.log.saveDir"));
    }
  };

  const brands = BRAND_OPTIONS[packageType];
  const ready = Boolean(brand && series && device && version);

  const routeLabel = (route: string) => {
    const key = ROUTE_LABEL_KEYS[route.trim().toLowerCase()];
    return key ? t(key) : route;
  };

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
    { key: "brand", text: brand ?? t("rom.crumb.selectBrand"), selected: Boolean(brand), current: deepest === "brand", press: jumpToBrand },
    { key: "series", text: series ?? t("rom.crumb.selectSeries"), selected: Boolean(series), current: deepest === "series", press: jumpToSeries },
    { key: "device", text: device ?? t("rom.crumb.selectDevice"), selected: Boolean(device), current: deepest === "device", press: jumpToDevice },
    { key: "version", text: version ?? t("rom.crumb.selectVersion"), selected: Boolean(version), current: deepest === "version" },
  ];

  const statusText = resolving
    ? t("rom.status.resolving")
    : result
      ? t("rom.status.linksResolved", { count: result.links.length })
      : t("rom.status.pickConditions");

  return (
    <div className="mx-auto max-w-[1400px] px-6 py-6">
      {/* Header */}
      <div className="mb-4 flex flex-wrap items-start justify-between gap-3">
        <div>
          <h1 className="page-title">{t("rom.title")}</h1>
          <p className="page-subtitle">
            {t("rom.subtitle")}
          </p>
        </div>
        <div className="flex items-center gap-3">
          <Chip color="default" variant="soft" size="md">
            {t("rom.card.dataSource")}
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
            {t("rom.button.refreshSeries")}
          </Button>
        </div>
      </div>

      <div className="flex flex-col gap-3">
        <div className="grid grid-cols-1 gap-3 min-[1120px]:grid-cols-[minmax(0,1fr)_320px]">
          {/* Primary column: core actions */}
          <div className="flex min-w-0 flex-col gap-3">
            {/* Filter conditions */}
            <Card>
              <Card.Header>
                <h2 className="card__title flex items-center gap-2 text-[15px]">
                  <Filter size={16} className="text-accent" /> {t("rom.card.filters")}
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
                    label={t("rom.label.packageType")}
                    value={packageType}
                    onChange={onPackageTypeChange}
                    options={PACKAGE_TYPES.map((p) => [p.value, t(p.labelKey)] as [string, string])}
                  />
                  <RomSelect
                    label={t("rom.label.brand")}
                    value={brand}
                    onChange={onBrandChange}
                    options={brands.map((b) => [b, b] as [string, string])}
                    placeholder={t("rom.placeholder.selectBrand")}
                  />
                  <RomSelect
                    label={t("rom.label.series")}
                    value={series}
                    onChange={onSeriesChange}
                    options={seriesList.map((s) => [s, s] as [string, string])}
                    placeholder={brand ? t("rom.placeholder.selectSeries") : t("rom.placeholder.pickBrandFirst")}
                    disabled={!brand || loadingSeries}
                    loading={loadingSeries}
                  />
                  <RomSelect
                    label={t("rom.label.device")}
                    value={device}
                    onChange={onDeviceChange}
                    options={deviceList.map((d) => [d, d] as [string, string])}
                    placeholder={series ? t("rom.placeholder.selectDevice") : t("rom.placeholder.pickSeriesFirst")}
                    disabled={!series || loadingDevices}
                    loading={loadingDevices}
                  />
                  <RomSelect
                    label={t("rom.label.version")}
                    value={version}
                    onChange={setVersion}
                    options={versionList.map((v) => [v, v] as [string, string])}
                    placeholder={device ? t("rom.placeholder.selectVersion") : t("rom.placeholder.pickDeviceFirst")}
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
                  {t("rom.button.resolve")}
                </Button>
              </Card.Content>
            </Card>

            {/* Download link results */}
            <Card className="flex flex-1 flex-col">
              <Card.Header className="flex items-center justify-between gap-2">
                <h2 className="card__title flex items-center gap-2 text-[15px]">
                  <Link2 size={16} className="text-accent" /> {t("rom.card.links")}
                </h2>
                <div className="flex items-center gap-3">
                  {isXiaomiBrand(brand) && result && result.links.length > 0 && (
                    <Button variant="outline" size="sm" onPress={copyPrimaryLink}>
                      <Copy size={13} />
                      {t("rom.button.copyPrimary")}
                    </Button>
                  )}
                  {result?.resolveRoute && (
                    <span className="text-[12px] text-foreground/50">
                      {t("rom.card.resolveRoute", { route: routeLabel(result.resolveRoute) })}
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
                        ? t("rom.empty.readyHint")
                        : t("rom.empty.pickAllHint")}
                    </p>
                    <Button
                      variant="outline"
                      size="sm"
                      isDisabled={!ready || resolving}
                      onPress={resolveLinks}
                    >
                      <Download size={13} />
                      {t("rom.button.resolve")}
                    </Button>
                  </div>
                )}

                {result && result.links.length > 0 && (
                  <div className="flex flex-col gap-2">
                    {result.links.map((link, i) => {
                      const option = optionForLink(result.linkOptions, link);
                      const label =
                        option?.label.trim() || (isXiaomiBrand(brand) ? t("rom.link.fallbackLine2") : "");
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
                              {t("rom.link.primary")}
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
                            {t("rom.button.open")}
                          </Button>
                          <Button
                            variant="ghost"
                            size="sm"
                            isIconOnly
                            onPress={() => copyLink(link)}
                            aria-label={t("rom.aria.copyLink")}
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
                            {t("rom.requestHeaders.title", { count: Object.keys(result.requestHeaders).length })}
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
                  <ExternalLink size={16} className="text-accent" /> {t("rom.card.downloader")}
                </h2>
              </Card.Header>
              <Card.Content className="flex flex-col gap-2">
                <Button
                  variant="outline"
                  size="sm"
                  onPress={() => launchDownloader("neko")}
                >
                  <ExternalLink size={13} />
                  {t("rom.button.downloaderPrimary")}
                </Button>
                <Button
                  variant="outline"
                  size="sm"
                  onPress={() => launchDownloader("ndm")}
                >
                  <ExternalLink size={13} />
                  {t("rom.button.downloaderBackup")}
                </Button>
                <p className="text-[11.5px] leading-relaxed text-foreground/50">{t("rom.hint.downloaderEither")}</p>
              </Card.Content>
            </Card>

            <Card>
              <Card.Header>
                <h2 className="card__title flex items-center gap-2 text-[15px]">
                  <Globe size={16} className="text-accent" /> {t("rom.card.lenovo")}
                </h2>
              </Card.Header>
              <Card.Content className="flex flex-col gap-3">
                {presets.length > 0 && (
                  <RomSelect
                    label={t("rom.label.preset")}
                    value={presetLabel}
                    onChange={onPresetChange}
                    options={presets.map((p) => [p.label, p.label] as [string, string])}
                    placeholder={t("rom.placeholder.preset")}
                  />
                )}
                <TextField value={lenovoSn} onChange={setLenovoSn}>
                  <Label>{t("rom.label.sn")}</Label>
                  <Input placeholder={t("rom.placeholder.sn")} />
                </TextField>
                <TextField value={lenovoMtm} onChange={setLenovoMtm}>
                  <Label>{t("rom.label.mtm")}</Label>
                  <Input placeholder={t("rom.placeholder.mtm")} />
                </TextField>
                <Button
                  variant="secondary"
                  size="sm"
                  isPending={lenovoLoading}
                  isDisabled={lenovoLoading}
                  onPress={() => queryLenovo()}
                >
                  <Search size={14} />
                  {t("rom.button.query")}
                </Button>

                {lenovoResult && (
                  <div className="flex flex-col gap-2">
                    {lenovoResult.machine && (
                      <p className="text-[12px] text-foreground/55">
                        {t("rom.lenovo.machine", { machine: lenovoResult.machine })}
                      </p>
                    )}
                    {lenovoResult.items.length === 0 ? (
                      <p className="text-[12.5px] text-foreground/45">
                        {t("rom.lenovo.empty")}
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
                              <span className="text-foreground/55">{t("rom.lenovo.passwordLabel")}</span>
                              <span className="font-mono text-accent">{it.password}</span>
                              <Button
                                variant="ghost"
                                size="sm"
                                isIconOnly
                                onPress={() => copyPassword(it.password!)}
                                aria-label={t("rom.aria.copyPassword")}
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
                            {t("rom.button.openLink")}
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
                  <FileDown size={16} className="text-accent" /> {t("rom.card.extract")}
                </h2>
              </Card.Header>
              <Card.Content className="flex flex-col gap-3">
                <div className="flex flex-col gap-3">
                  <RomSelect
                    label={t("rom.label.extractPartition")}
                    value={extractPartition}
                    onChange={setExtractPartition}
                    options={EXTRACT_PARTITIONS.map((p) => [p, p] as [string, string])}
                  />
                  <TextField value={extractDir} onChange={setExtractDir}>
                    <Label>{t("rom.label.saveDir")}</Label>
                    <Input placeholder={t("rom.placeholder.saveDir")} />
                  </TextField>
                </div>
                <div className="flex items-center gap-2">
                  <Button variant="outline" size="sm" onPress={pickExtractDir}>
                    <FolderOpen size={13} />
                    {t("rom.button.browse")}
                  </Button>
                  <Button
                    variant="primary"
                    size="sm"
                    isPending={extracting}
                    isDisabled={!ready || extracting}
                    onPress={startExtract}
                  >
                    <FileDown size={13} />
                    {t("rom.label.extractPartition")}
                  </Button>
                  {extracting && (
                    <Button variant="ghost" size="sm" onPress={cancelExtract}>
                      {t("common.cancel")}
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
                    {t("rom.extract.saved", { path: extractResult })}
                  </p>
                )}
                <p className="text-[11.5px] leading-relaxed text-foreground/45">
                  {t("rom.extract.hint")}
                </p>
              </Card.Content>
            </Card>
          </div>
        </div>

        {/* Notice bar */}
        <div className="rounded-2xl border border-foreground/10 bg-surface p-3 text-[12px] leading-relaxed text-foreground/50">
          <span className="font-semibold text-foreground/70">{t("rom.notice.title")}</span>
          {t("rom.notice.body")}
        </div>

        {/* ROM-16: network troubleshooting — manual hint plus an elevated DNS repair action */}
        {platform === "windows" && (
          <div className="rounded-2xl border border-amber-500/20 bg-amber-500/5 p-3 text-[12px] leading-relaxed text-amber-700 dark:text-amber-400">
            <span className="font-semibold">{t("rom.network.title")}</span>
            {t("rom.network.body")}
            <div className="mt-2">
              <Button
                variant="outline"
                size="sm"
                onPress={confirmNetworkRepair}
              >
                <Globe size={13} />
                {t("rom.network.button")}
              </Button>
            </div>
          </div>
        )}

        {/* Log strip (full-width bottom) */}
        <Card className="shrink-0">
          <Card.Header className="flex items-center justify-between">
            <h2 className="card__title flex items-center gap-2 text-[15px]">
              <FileText size={16} className="text-accent" /> {t("rom.log.title")}
            </h2>
            <Tooltip delay={0}><Button
              variant="ghost"
              size="sm"
              isIconOnly
              onPress={() => clearLogs()}
              aria-label={t("rom.log.clearAria")}
            >
              <Trash2 size={14} />
            </Button><Tooltip.Content><p>{t("rom.log.clearTooltip")}</p></Tooltip.Content></Tooltip>
          </Card.Header>
          <Card.Content className="p-0">
            <div
              ref={logRef}
              className="mono-log min-h-24 max-h-44 overflow-y-auto bg-foreground/[0.03] p-3 text-[11.5px] leading-relaxed"
            >
              {logs.length === 0 ? (
                <PageEmpty title={t("rom.log.emptyTitle")} hint={t("rom.log.emptyHint")} />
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

      <ConfirmDialog spec={networkRepair} onClose={() => setNetworkRepair(null)} />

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
