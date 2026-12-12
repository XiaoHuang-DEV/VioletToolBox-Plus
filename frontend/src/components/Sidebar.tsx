import {
  Home,
  MonitorPlay,
  PlugZap,
  Zap,
  Eye,
  Wrench,
  Cpu,
  ArrowDownToLine,
  HardDrive,
  RefreshCcw,
  AppWindow,
  Smartphone,
  FileArchive,
  FileCode2,
  DatabaseBackup,
  Download,
  CloudDownload,
  ShieldCheck,
  Info,
  ChevronDown,
  Flashlight,
  KeyRound,
} from "lucide-react";
import { useState } from "react";
import { Button } from "@heroui/react";

export interface NavItem {
  key: string;
  label: string;
  icon: React.ReactNode;
  group?: string;
}

export const NAV_ITEMS: NavItem[] = [
  { key: "home", label: "主页", icon: <Home size={17} />, group: "常用" },
  { key: "cast", label: "投屏", icon: <MonitorPlay size={17} />, group: "常用" },
  { key: "ai", label: "Agent 接入", icon: <PlugZap size={17} />, group: "常用" },
  { key: "basic-flash", label: "基本刷入", icon: <Zap size={17} />, group: "刷写功能" },
  { key: "visual-flash", label: "可视刷写", icon: <Eye size={17} />, group: "刷写功能" },
  { key: "ouga-flash", label: "欧加线刷", icon: <Wrench size={17} />, group: "刷写功能" },
  { key: "ouga-tools", label: "欧加工具", icon: <FileCode2 size={17} />, group: "刷写功能" },
  { key: "oplus-edl", label: "欧加 EDL", icon: <Cpu size={17} />, group: "刷写功能" },
  { key: "generic-edl", label: "通用 EDL", icon: <Cpu size={17} />, group: "刷写功能" },
  { key: "coloros", label: "降级助手", icon: <ArrowDownToLine size={17} />, group: "刷写功能" },
  { key: "module", label: "模块专区", icon: <Flashlight size={17} />, group: "实用功能" },
  { key: "download", label: "断点续传", icon: <Download size={17} />, group: "实用功能" },
  { key: "transfer", label: "文件传输", icon: <HardDrive size={17} />, group: "实用功能" },
  { key: "repair", label: "脱机修补", icon: <RefreshCcw size={17} />, group: "实用功能" },
  { key: "root-patch", label: "ROOT 修补", icon: <KeyRound size={17} />, group: "实用功能" },
  { key: "avb-tools", label: "AVB 工具", icon: <ShieldCheck size={17} />, group: "实用功能" },
  { key: "app-mgr", label: "应用管理", icon: <AppWindow size={17} />, group: "实用功能" },
  { key: "android", label: "安卓通用", icon: <Smartphone size={17} />, group: "实用功能" },
  { key: "payload", label: "Payload", icon: <FileArchive size={17} />, group: "实用功能" },
  { key: "backup", label: "备份助手", icon: <DatabaseBackup size={17} />, group: "实用功能" },
  { key: "download-zone", label: "下载专区", icon: <Download size={17} />, group: "刷机资源" },
  { key: "rom", label: "ROM 专区", icon: <CloudDownload size={17} />, group: "刷机资源" },
  { key: "about", label: "关于", icon: <Info size={17} />, group: "关于" },
];

const GROUP_ORDER = ["常用", "刷写功能", "实用功能", "刷机资源", "关于"];

export default function Sidebar({
  active,
  onSelect,
}: {
  active: string;
  onSelect: (key: string) => void;
}) {
  const [collapsed, setCollapsed] = useState<Record<string, boolean>>({
    刷写功能: false,
    实用功能: false,
    刷机资源: false,
  });

  const groups = GROUP_ORDER.map((g) => ({
    name: g,
    items: NAV_ITEMS.filter((i) => i.group === g),
  }));

  const isActive = (key: string) => key === active;

  return (
    <aside className="flex w-[236px] shrink-0 flex-col border-r border-[var(--border)] bg-[var(--surface-secondary)]">
      <nav className="flex-1 overflow-y-auto px-3 py-3">
        <div className="flex flex-col gap-3">
          {groups.map((g) => {
            const expandable = g.items.length > 0;
            const isCollapsed = collapsed[g.name];
            const showItems = !expandable || !isCollapsed;
            return (
              <div key={g.name}>
                <div className="flex items-center justify-between px-2 pb-1.5 pt-1">
                  <span className="nav-section-title">{g.name}</span>
                  {expandable && (
                    <Button
                      isIconOnly
                      variant="ghost"
                      size="sm"
                      className="h-5 w-5 min-w-0 rounded-md p-0 text-foreground/40 hover:bg-foreground/5 hover:text-foreground"
                      onPress={() =>
                        setCollapsed((c) => ({ ...c, [g.name]: !c[g.name] }))
                      }
                      aria-label={isCollapsed ? `展开${g.name}` : `折叠${g.name}`}
                    >
                      <ChevronDown
                        size={13}
                        className={`transition-transform duration-200 ${isCollapsed ? "rotate-180" : ""}`}
                      />
                    </Button>
                  )}
                </div>
                {showItems && (
                  <div className="flex flex-col gap-0.5">
                    {g.items.map((item) => (
                      <Button
                        key={item.key}
                        variant="ghost"
                        fullWidth
                        aria-current={isActive(item.key) ? "page" : undefined}
                        onPress={() => onSelect(item.key)}
                        className={`nav-item flex justify-start gap-2.5 px-2.5 text-[13px] ${
                          isActive(item.key) ? "nav-item--active" : ""
                        }`}
                      >
                        <span className="nav-item__icon">{item.icon}</span>
                        <span className="truncate">{item.label}</span>
                      </Button>
                    ))}
                  </div>
                )}
              </div>
            );
          })}
        </div>
      </nav>
    </aside>
  );
}
