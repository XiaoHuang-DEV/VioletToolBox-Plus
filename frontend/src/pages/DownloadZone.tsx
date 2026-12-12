import { useCallback, useEffect, useRef, useState } from "react";
import {
  Button,
  Card,
  Chip,
  Table,
  Toast,
  toast,
  Tooltip,
  SearchField,
  Skeleton,
} from "@heroui/react";



import {
  HardDrive,
  ShieldCheck,
  Cpu,
  FolderArchive,
  Wrench,
  CloudUpload,
  Download,
  DownloadCloud,
  ExternalLink,
  FileText,
  Trash2,
  RotateCcw,
  TriangleAlert,
  Rocket,
} from "lucide-react";
import { PageEmpty } from "../components/PageEmpty";
import { api, onHostEvent } from "../lib/api";
import { userMessage } from "../lib/userMessage";
import { useI18n, type I18nKey } from "../i18n";

interface LogLine {
  level: "info" | "success" | "warn" | "error";
  text: string;
}

interface ResourceItem {
  name: string;
  url: string;
}

// Data source.
const CATEGORIES: {
  key: string;
  labelKey: I18nKey;
  src: string;
  icon: typeof HardDrive;
}[] = [
  {
    key: "driver",
    labelKey: "downloadZone.category.driver",
    src: "https://gitee.com/smartpaocai/smart-tool/blob/master/download/qudong.json",
    icon: HardDrive,
  },
  {
    key: "root",
    labelKey: "downloadZone.category.root",
    src: "https://gitee.com/smartpaocai/smart-tool/blob/master/download/rootmanager.json",
    icon: ShieldCheck,
  },
  {
    key: "kernel4",
    labelKey: "downloadZone.category.kernel4",
    src: "https://gitee.com/smartpaocai/smart-tool/blob/master/download/kernel4.json",
    icon: Cpu,
  },
  {
    key: "oneplusak3",
    labelKey: "downloadZone.category.oneplusAk3",
    src: "https://gitee.com/smartpaocai/smart-tool/blob/master/download/oneplusak3",
    icon: FolderArchive,
  },
  {
    key: "oujiaak3",
    labelKey: "downloadZone.category.oujiaAk3",
    src: "https://gitee.com/smartpaocai/smart-tool/blob/master/download/oujia.json",
    icon: FolderArchive,
  },
  {
    key: "androidak3",
    labelKey: "downloadZone.category.androidAk3",
    src: "https://gitee.com/smartpaocai/smart-tool/blob/master/download/android.json",
    icon: FolderArchive,
  },
  {
    key: "software",
    labelKey: "downloadZone.category.software",
    src: "https://gitee.com/smartpaocai/smart-tool/blob/master/download/apk.json",
    icon: Wrench,
  },
  {
    key: "userupload",
    labelKey: "downloadZone.category.userUpload",
    src: "https://violettool.top/public.json",
    icon: CloudUpload,
  },
];

const LAUNCHERS: { key: "neko" | "ndm"; labelKey: I18nKey; note: string; icon: typeof Download }[] = [
  { key: "neko", labelKey: "downloadZone.launcher.neko", note: "exe/Neko.exe", icon: Download },
  { key: "ndm", labelKey: "downloadZone.launcher.ndm", note: "NDM.exe", icon: DownloadCloud },
];

export default function DownloadZone() {
  const { t } = useI18n();
  const [active, setActive] = useState<(typeof CATEGORIES)[number] | null>(null);
  const [items, setItems] = useState<ResourceItem[]>([]);
  const [loading, setLoading] = useState(false);
  const [search, setSearch] = useState("");
  const [zoneStatus, setZoneStatus] = useState<"idle" | "ready" | "error">("idle");
  const [loadError, setLoadError] = useState("");
  const [logs, setLogs] = useState<LogLine[]>([]);
  const logRef = useRef<HTMLDivElement>(null);
  const loadSeqRef = useRef(0);

  const pushLog = useCallback((level: LogLine["level"], text: string) => {
    setLogs((l) => [...l.slice(-199), { level, text }]);
  }, []);

  useEffect(() => {
    logRef.current?.scrollTo({ top: logRef.current.scrollHeight });
  }, [logs]);

  useEffect(() => {
    return onHostEvent((ev) => {
      if (ev.method === "log") {
        const e = ev.args as { level?: string; message?: string; channel?: string } | null | undefined;
        if (e?.channel && e?.channel !== "download") return;
        pushLog((e?.level as LogLine["level"]) || "info", e?.message || "");
      }
    });
  }, [pushLog]);

  const loadCategory = async (cat: (typeof CATEGORIES)[number]) => {
    const seq = ++loadSeqRef.current;
    setActive(cat);
    setItems([]);
    setLoadError("");
    setLoading(true);
    pushLog("info", t("downloadZone.log.fetching", { label: t(cat.labelKey) }));
    try {
      const r = await api.downloadZoneFetchList(cat.key);
      if (seq !== loadSeqRef.current) return;
      if (r?.ok && r.items) {
        setItems(r.items);
        setZoneStatus("ready");
        pushLog("success", t("downloadZone.log.loaded", { count: r.items.length, label: t(cat.labelKey) }));
      } else {
        setZoneStatus("error");
        setLoadError(userMessage(r?.error) || t("downloadZone.log.noEntries"));
        pushLog("warn", userMessage(r?.error) || t("downloadZone.log.listEmpty"));
        toast.warning(t("downloadZone.toast.listEmpty", { label: t(cat.labelKey) }), { description: userMessage(r?.error) || undefined });
      }
    } catch (e) {
      if (seq !== loadSeqRef.current) return;
      setZoneStatus("error");
      setLoadError(userMessage((e as Error).message));
      pushLog("error", t("downloadZone.log.fetchFailed", { label: t(cat.labelKey), error: userMessage((e as Error).message) }));
      toast.danger(t("downloadZone.toast.fetchFailed", { label: t(cat.labelKey) }), { description: userMessage((e as Error).message) });
    } finally {
      if (seq === loadSeqRef.current) setLoading(false);
    }
  };

  const openUrl = async (item: ResourceItem) => {
    if (!item.url) {
      pushLog("error", t("downloadZone.log.emptyUrl"));
      return;
    }
    try {
      await api.shellOpenExternal(item.url);
      pushLog("info", t("downloadZone.log.opened", { url: item.url }));
    } catch (e) {
      pushLog("error", t("downloadZone.log.openFailed", { error: userMessage((e as Error).message) }));
      toast.danger(t("downloadZone.toast.openFailed"), { description: userMessage((e as Error).message) });
    }
  };

  const launchExe = async (l: (typeof LAUNCHERS)[number]) => {
    pushLog("info", t("downloadZone.log.launching", { label: t(l.labelKey) }));
    try {
      const r = await api.downloadZoneLaunchExe(l.key);
      if (r?.ok) {
        pushLog("success", t("downloadZone.log.launched", { label: t(l.labelKey) }));
        toast.success(t("downloadZone.toast.launched", { label: t(l.labelKey) }));
      } else {
        pushLog("error", userMessage(r?.error) || t("downloadZone.log.exeMissing"));
        toast.warning(userMessage(r?.error) || t("downloadZone.log.exeMissing"));
      }
    } catch (e) {
      pushLog("error", t("downloadZone.log.launchFailed", { label: t(l.labelKey), error: userMessage((e as Error).message) }));
    }
  };

  const openWebsite = async () => {
    try {
      await api.shellOpenExternal("https://violettool.top/upload.html");
    } catch (e) {
      pushLog("error", t("downloadZone.log.openSiteFailed", { error: userMessage((e as Error).message) }));
    }
  };

  const filtered = items.filter((it) => it.name.toLowerCase().includes(search.toLowerCase()));

  const zoneChip = loading
    ? { label: t("downloadZone.chip.loading"), color: "accent" as const }
    : zoneStatus === "ready"
      ? { label: t("downloadZone.chip.loaded"), color: "success" as const }
      : zoneStatus === "error"
        ? { label: t("downloadZone.chip.loadFailed"), color: "warning" as const }
        : { label: t("downloadZone.chip.pickCategory"), color: "default" as const };

  return (
    <div className="mx-auto max-w-[1400px] px-6 py-6">
      {/* Header */}
      <div className="mb-4 flex items-start justify-between">
        <div>
          <h1 className="page-title">{t("downloadZone.title")}</h1>
          <p className="page-subtitle">
            {t("downloadZone.subtitle")}
          </p>
        </div>
        <div className="flex items-center gap-3">
          <Chip color={zoneChip.color} variant="soft" size="md">
            {zoneChip.label}
          </Chip>
          <Button variant="outline" size="sm" onPress={openWebsite}>
            <ExternalLink size={14} />
            {t("downloadZone.button.upload")}
          </Button>
        </div>
      </div>

      <div className="flex min-h-0 flex-1 flex-col gap-3">
        {/* Main column: category tile equal-width grid (responsive: 2 columns narrow, 4 wide) */}
        <div className="grid grid-cols-2 gap-3 md:grid-cols-3 xl:grid-cols-4">
          {CATEGORIES.map((c) => {
            const Icon = c.icon;
            const isActive = active?.key === c.key;
            return (
              <Card key={c.key} className={`transition-colors hover:bg-accent/5 ${isActive ? "bg-accent/10" : ""}`}>
                <Card.Content className="flex flex-col items-center gap-2.5 text-center">
                  <div className="flex h-11 w-11 shrink-0 items-center justify-center rounded-2xl bg-accent/10 text-accent">
                    <Icon size={20} strokeWidth={1.6} />
                  </div>
                  <div className="w-full min-w-0">
                    <div className="truncate text-[13.5px] font-semibold">{t(c.labelKey)}</div>
                    <div className="mt-0.5 truncate text-[11px] text-foreground/45" title={c.src}>
                      {c.src}
                    </div>
                  </div>
                </Card.Content>
                <Card.Footer className="pt-0">
                  <Button
                    variant={isActive ? "primary" : "outline"}
                    size="sm"
                    fullWidth
                    onPress={() => loadCategory(c)}
                    isDisabled={loading}
                  >
                    <FolderArchive size={13} />
                    {t("downloadZone.button.openList")}
                  </Button>
                </Card.Footer>
              </Card>
            );
          })}
        </div>

        {/* Local launcher: one outline sm row */}
        <div className="flex items-center gap-2 rounded-2xl border border-foreground/10 bg-surface px-4 py-2.5">
          <span className="flex items-center gap-1.5 text-[12.5px] text-foreground/55">
            <Rocket size={14} className="text-accent" />
            {t("downloadZone.local.launchers")}
          </span>
          {LAUNCHERS.map((l) => {
            const Icon = l.icon;
            return (
              <Button key={l.key} variant="outline" size="sm" onPress={() => launchExe(l)}>
                <Icon size={14} />
                {t(l.labelKey)}
                <span className="text-foreground/40">({l.note})</span>
              </Button>
            );
          })}
        </div>

        {/* Resource list card */}
        <Card className="flex min-w-0 flex-col">
          <Card.Header className="flex items-center justify-between gap-2">
            <h2 className="card__title flex items-center gap-2 text-[15px]">
              <FolderArchive size={16} className="text-accent" />
              {active ? t("downloadZone.list.titleActive", { label: t(active.labelKey) }) : t("downloadZone.list.title")}
            </h2>
            {active && (
              <div className="w-56"><SearchField value={search} onChange={setSearch} className="w-full"><SearchField.Group><SearchField.Input placeholder={t("downloadZone.search.placeholder")} /><SearchField.ClearButton /></SearchField.Group></SearchField></div>
            )}
          </Card.Header>
          <Card.Content className="min-h-44 flex-1">
            {loading ? (
              <div className="flex flex-col gap-3">
                <Skeleton className="rounded-xl"><div className="h-12 w-full rounded-xl" /></Skeleton>
                <Skeleton className="rounded-xl"><div className="h-12 w-full rounded-xl" /></Skeleton>
                <Skeleton className="rounded-xl"><div className="h-12 w-full rounded-xl" /></Skeleton>
                <Skeleton className="rounded-xl"><div className="h-8 w-2/3 rounded-xl" /></Skeleton>
              </div>
            ) : !active ? (
              <PageEmpty
                icon={<FolderArchive size={22} />}
                title={t("downloadZone.empty.pickTitle")}
                hint={t("downloadZone.empty.pickHint")}
                className="h-44 min-h-0"
              />
            ) : filtered.length === 0 ? (
              <div className="flex h-44 flex-col items-center justify-center gap-2 text-center">
                {zoneStatus === "error" ? (
                  <>
                    <TriangleAlert size={22} className="text-warning" />
                    <p className="text-[12.5px] font-medium text-foreground/70">{t("downloadZone.error.loadFailed")}</p>
                    <p className="max-w-md text-[12px] leading-relaxed text-foreground/45">
                      {loadError || t("downloadZone.error.retry")}
                      {" · "}
                      {t("downloadZone.error.source")}
                      {active.src}
                    </p>
                  </>
                ) : (
                  <>
                    <FolderArchive size={22} className="text-foreground/25" />
                    <p className="text-[12.5px] text-foreground/45">{t("downloadZone.empty.noMatch")}</p>
                  </>
                )}
              </div>
            ) : (
              <Table variant="secondary" aria-label={t("downloadZone.list.aria")}>
                <Table.ScrollContainer>
                  <Table.Content aria-label={t("downloadZone.list.aria")} className="text-[12.5px]">
                    <Table.Header>
                      <Table.Column isRowHeader>{t("downloadZone.table.name")}</Table.Column>
                      <Table.Column>{t("downloadZone.table.source")}</Table.Column>
                      <Table.Column>{t("downloadZone.table.action")}</Table.Column>
                    </Table.Header>
                    <Table.Body>
                      {filtered.map((it, i) => (
                        <Table.Row key={`${it.name}-${i}`}>
                          <Table.Cell>
                            <span title={it.name} className="block max-w-72 truncate font-medium">
                              {it.name}
                            </span>
                          </Table.Cell>
                          <Table.Cell>
                            <span
                              title={it.url}
                              className="block max-w-72 truncate text-foreground/55"
                            >
                              {it.url}
                            </span>
                          </Table.Cell>
                          <Table.Cell>
                            <Button variant="outline" size="sm" onPress={() => openUrl(it)}>
                              <ExternalLink size={13} />
                              {t("downloadZone.button.open")}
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
          {active && (
            <Card.Footer className="flex items-center gap-2 border-t border-foreground/10">
              <span className="text-[12px] text-foreground/45">{t("downloadZone.list.count", { count: filtered.length })}</span>
              <Button variant="outline" size="sm" onPress={() => loadCategory(active)}>
                <RotateCcw size={13} />
                {t("downloadZone.button.refresh")}
              </Button>
              <span className="ml-auto text-[11.5px] text-foreground/40">
                {t("downloadZone.list.footerNote")}
              </span>
            </Card.Footer>
          )}
        </Card>

        {/* Bottom full-width log bar (lightweight) */}
        <div className="shrink-0 rounded-2xl border border-foreground/10 bg-surface">
          <div className="flex items-center justify-between border-b border-foreground/10 px-4 py-2">
            <span className="flex items-center gap-2 text-[13px] font-semibold">
              <FileText size={14} className="text-accent" />
              {t("downloadZone.log.title")}
            </span>
            <Tooltip delay={0}><Button
              variant="ghost"
              size="sm"
              isIconOnly
              onPress={() => setLogs([])}
              aria-label={t("downloadZone.log.clearAria")}
            >
              <Trash2 size={14} />
            </Button><Tooltip.Content><p>{t("downloadZone.log.clearTooltip")}</p></Tooltip.Content></Tooltip>
          </div>
          <div
            ref={logRef}
            className="mono-log min-h-24 max-h-44 overflow-y-auto bg-foreground/[0.03] p-3 text-[11.5px] leading-relaxed"
          >
            {logs.length === 0 ? (
              <PageEmpty title={t("downloadZone.log.emptyTitle")} hint={t("downloadZone.log.emptyHint")} />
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
      </div>

      <Toast.Provider placement="bottom end" />
    </div>
  );
}
