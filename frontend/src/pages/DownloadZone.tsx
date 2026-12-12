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
  label: string;
  src: string;
  icon: typeof HardDrive;
}[] = [
  {
    key: "driver",
    label: "刷机驱动",
    src: "https://gitee.com/smartpaocai/smart-tool/blob/master/download/qudong.json",
    icon: HardDrive,
  },
  {
    key: "root",
    label: "ROOT管理器",
    src: "https://gitee.com/smartpaocai/smart-tool/blob/master/download/rootmanager.json",
    icon: ShieldCheck,
  },
  {
    key: "kernel4",
    label: "4系内核AK3",
    src: "https://gitee.com/smartpaocai/smart-tool/blob/master/download/kernel4.json",
    icon: Cpu,
  },
  {
    key: "oneplusak3",
    label: "一加专用AK3",
    src: "https://gitee.com/smartpaocai/smart-tool/blob/master/download/oneplusak3",
    icon: FolderArchive,
  },
  {
    key: "oujiaak3",
    label: "欧加通用AK3",
    src: "https://gitee.com/smartpaocai/smart-tool/blob/master/download/oujia.json",
    icon: FolderArchive,
  },
  {
    key: "androidak3",
    label: "安卓通用AK3",
    src: "https://gitee.com/smartpaocai/smart-tool/blob/master/download/android.json",
    icon: FolderArchive,
  },
  {
    key: "software",
    label: "实用软件",
    src: "https://gitee.com/smartpaocai/smart-tool/blob/master/download/apk.json",
    icon: Wrench,
  },
  {
    key: "userupload",
    label: "用户上传",
    src: "https://violettool.top/public.json",
    icon: CloudUpload,
  },
];

const LAUNCHERS: { key: "neko" | "ndm"; label: string; note: string; icon: typeof Download }[] = [
  { key: "neko", label: "官方下载器", note: "exe/Neko.exe", icon: Download },
  { key: "ndm", label: "NDM下载器", note: "NDM.exe", icon: DownloadCloud },
];

export default function DownloadZone() {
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
    pushLog("info", `正在获取${cat.label}列表...`);
    try {
      const r = await api.downloadZoneFetchList(cat.key);
      if (seq !== loadSeqRef.current) return;
      if (r?.ok && r.items) {
        setItems(r.items);
        setZoneStatus("ready");
        pushLog("success", `已加载 ${r.items.length} 个${cat.label}条目`);
      } else {
        setZoneStatus("error");
        setLoadError(r?.error || "未解析到任何条目");
        pushLog("warn", r?.error || "列表为空");
        toast.warning(`「${cat.label}」列表为空`, { description: r?.error });
      }
    } catch (e) {
      if (seq !== loadSeqRef.current) return;
      setZoneStatus("error");
      setLoadError((e as Error).message);
      pushLog("error", `获取${cat.label}列表失败：${(e as Error).message}`);
      toast.danger(`「${cat.label}」列表加载失败`, { description: (e as Error).message });
    } finally {
      if (seq === loadSeqRef.current) setLoading(false);
    }
  };

  const openUrl = async (item: ResourceItem) => {
    if (!item.url) {
      pushLog("error", "下载链接为空");
      return;
    }
    try {
      await api.shellOpenExternal(item.url);
      pushLog("info", `已打开链接：${item.url}`);
    } catch (e) {
      pushLog("error", `打开链接失败：${(e as Error).message}`);
      toast.danger("打开链接失败", { description: (e as Error).message });
    }
  };

  const launchExe = async (l: (typeof LAUNCHERS)[number]) => {
    pushLog("info", `正在启动${l.label}...`);
    try {
      const r = await api.downloadZoneLaunchExe(l.key);
      if (r?.ok) {
        pushLog("success", `已启动${l.label}`);
        toast.success(`${l.label}已启动`);
      } else {
        pushLog("error", r?.error || `未找到 ${l.key.toUpperCase()}.exe`);
        toast.warning(r?.error || `未找到 ${l.key.toUpperCase()}.exe`);
      }
    } catch (e) {
      pushLog("error", `${l.label}启动失败：${(e as Error).message}`);
    }
  };

  const openWebsite = async () => {
    try {
      await api.shellOpenExternal("https://violettool.top/upload.html");
    } catch (e) {
      pushLog("error", `打开官网失败：${(e as Error).message}`);
    }
  };

  const filtered = items.filter((it) => it.name.toLowerCase().includes(search.toLowerCase()));

  const zoneChip = loading
    ? { label: "加载中...", color: "accent" as const }
    : zoneStatus === "ready"
      ? { label: "列表已加载", color: "success" as const }
      : zoneStatus === "error"
        ? { label: "列表加载失败", color: "warning" as const }
        : { label: "待选择分类", color: "default" as const };

  return (
    <div className="mx-auto max-w-[1400px] px-6 py-6">
      {/* Header */}
      <div className="mb-4 flex items-start justify-between">
        <div>
          <h1 className="page-title">下载专区</h1>
          <p className="page-subtitle">
            刷机驱动 / ROOT / 内核AK3 / 实用软件等资源汇总（源：Gitee smart-tool 仓库）
          </p>
        </div>
        <div className="flex items-center gap-3">
          <Chip color={zoneChip.color} variant="soft" size="md">
            {zoneChip.label}
          </Chip>
          <Button variant="outline" size="sm" onPress={openWebsite}>
            <ExternalLink size={14} />
            上传资源 violettool.top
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
                    <div className="truncate text-[13.5px] font-semibold">{c.label}</div>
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
                    打开列表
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
            本地下载器
          </span>
          {LAUNCHERS.map((l) => {
            const Icon = l.icon;
            return (
              <Button key={l.key} variant="outline" size="sm" onPress={() => launchExe(l)}>
                <Icon size={14} />
                {l.label}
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
              {active ? `${active.label} · 资源列表` : "资源列表"}
            </h2>
            {active && (
              <div className="w-56"><SearchField value={search} onChange={setSearch} className="w-full"><SearchField.Group><SearchField.Input placeholder="搜索资源名称" /><SearchField.ClearButton /></SearchField.Group></SearchField></div>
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
                title="尚未选择分类"
                hint="选择上方分类磁贴加载资源列表"
                className="h-44 min-h-0"
              />
            ) : filtered.length === 0 ? (
              <div className="flex h-44 flex-col items-center justify-center gap-2 text-center">
                {zoneStatus === "error" ? (
                  <>
                    <TriangleAlert size={22} className="text-warning" />
                    <p className="text-[12.5px] font-medium text-foreground/70">列表加载失败</p>
                    <p className="max-w-md text-[12px] leading-relaxed text-foreground/45">
                      {loadError || "请稍后重试"}
                      {" · 源："}
                      {active.src}
                    </p>
                  </>
                ) : (
                  <>
                    <FolderArchive size={22} className="text-foreground/25" />
                    <p className="text-[12.5px] text-foreground/45">无匹配资源</p>
                  </>
                )}
              </div>
            ) : (
              <Table variant="secondary" aria-label="资源列表">
                <Table.ScrollContainer>
                  <Table.Content aria-label="资源列表" className="text-[12.5px]">
                    <Table.Header>
                      <Table.Column isRowHeader>名称</Table.Column>
                      <Table.Column>来源链接</Table.Column>
                      <Table.Column>操作</Table.Column>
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
                              打开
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
              <span className="text-[12px] text-foreground/45">共 {filtered.length} 项</span>
              <Button variant="outline" size="sm" onPress={() => loadCategory(active)}>
                <RotateCcw size={13} />
                刷新
              </Button>
              <span className="ml-auto text-[11.5px] text-foreground/40">
                「打开」调用系统浏览器下载；上传资源请访问 violettool.top/upload.html
              </span>
            </Card.Footer>
          )}
        </Card>

        {/* Bottom full-width log bar (lightweight) */}
        <div className="shrink-0 rounded-2xl border border-foreground/10 bg-surface">
          <div className="flex items-center justify-between border-b border-foreground/10 px-4 py-2">
            <span className="flex items-center gap-2 text-[13px] font-semibold">
              <FileText size={14} className="text-accent" />
              下载专区日志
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
        </div>
      </div>

      <Toast.Provider placement="bottom end" />
    </div>
  );
}
