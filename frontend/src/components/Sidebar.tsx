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
import { useI18n, type I18nKey } from "../i18n";

interface NavItem {
  key: string;
  /** Dictionary key for the visible label; resolved at render so the language switch applies. */
  labelKey: I18nKey;
  icon: React.ReactNode;
  /** Dictionary key for the section this item belongs to. */
  groupKey: I18nKey;
}

const NAV_ITEMS: NavItem[] = [
  { key: "home", labelKey: "nav.home", icon: <Home size={17} />, groupKey: "nav.group.common" },
  { key: "cast", labelKey: "nav.cast", icon: <MonitorPlay size={17} />, groupKey: "nav.group.common" },
  { key: "ai", labelKey: "nav.ai", icon: <PlugZap size={17} />, groupKey: "nav.group.common" },
  { key: "basic-flash", labelKey: "nav.basicFlash", icon: <Zap size={17} />, groupKey: "nav.group.flash" },
  { key: "visual-flash", labelKey: "nav.visualFlash", icon: <Eye size={17} />, groupKey: "nav.group.flash" },
  { key: "ouga-flash", labelKey: "nav.ougaFlash", icon: <Wrench size={17} />, groupKey: "nav.group.flash" },
  { key: "ouga-tools", labelKey: "nav.ougaTools", icon: <FileCode2 size={17} />, groupKey: "nav.group.flash" },
  { key: "oplus-edl", labelKey: "nav.oplusEdl", icon: <Cpu size={17} />, groupKey: "nav.group.flash" },
  { key: "generic-edl", labelKey: "nav.genericEdl", icon: <Cpu size={17} />, groupKey: "nav.group.flash" },
  { key: "coloros", labelKey: "nav.coloros", icon: <ArrowDownToLine size={17} />, groupKey: "nav.group.flash" },
  { key: "module", labelKey: "nav.module", icon: <Flashlight size={17} />, groupKey: "nav.group.tools" },
  { key: "download", labelKey: "nav.download", icon: <Download size={17} />, groupKey: "nav.group.tools" },
  { key: "transfer", labelKey: "nav.transfer", icon: <HardDrive size={17} />, groupKey: "nav.group.tools" },
  { key: "repair", labelKey: "nav.repair", icon: <RefreshCcw size={17} />, groupKey: "nav.group.tools" },
  { key: "root-patch", labelKey: "nav.rootPatch", icon: <KeyRound size={17} />, groupKey: "nav.group.tools" },
  { key: "avb-tools", labelKey: "nav.avbTools", icon: <ShieldCheck size={17} />, groupKey: "nav.group.tools" },
  { key: "app-mgr", labelKey: "nav.appMgr", icon: <AppWindow size={17} />, groupKey: "nav.group.tools" },
  { key: "android", labelKey: "nav.android", icon: <Smartphone size={17} />, groupKey: "nav.group.tools" },
  { key: "payload", labelKey: "nav.payload", icon: <FileArchive size={17} />, groupKey: "nav.group.tools" },
  { key: "backup", labelKey: "nav.backup", icon: <DatabaseBackup size={17} />, groupKey: "nav.group.tools" },
  { key: "download-zone", labelKey: "nav.downloadZone", icon: <Download size={17} />, groupKey: "nav.group.resources" },
  { key: "rom", labelKey: "nav.rom", icon: <CloudDownload size={17} />, groupKey: "nav.group.resources" },
  { key: "about", labelKey: "nav.about", icon: <Info size={17} />, groupKey: "nav.group.about" },
];

const GROUP_ORDER: I18nKey[] = [
  "nav.group.common",
  "nav.group.flash",
  "nav.group.tools",
  "nav.group.resources",
  "nav.group.about",
];

export default function Sidebar({
  active,
  onSelect,
  onPrefetch,
}: {
  active: string;
  onSelect: (key: string) => void;
  onPrefetch?: (key: string) => void;
}) {
  const { t } = useI18n();
  const [collapsed, setCollapsed] = useState<Record<string, boolean>>({
    "nav.group.flash": false,
    "nav.group.tools": false,
    "nav.group.resources": false,
  });

  const groups = GROUP_ORDER.map((groupKey) => ({
    groupKey,
    items: NAV_ITEMS.filter((i) => i.groupKey === groupKey),
  }));

  const isActive = (key: string) => key === active;

  return (
    <aside className="flex w-[236px] shrink-0 flex-col border-r border-[var(--border)] bg-[var(--surface-secondary)]">
      <nav className="flex-1 overflow-y-auto px-3 py-3">
        <div className="flex flex-col gap-3">
          {groups.map((g) => {
            const expandable = g.items.length > 0;
            const isCollapsed = collapsed[g.groupKey];
            const showItems = !expandable || !isCollapsed;
            return (
              <div key={g.groupKey}>
                <div className="flex items-center justify-between px-2 pb-1.5 pt-1">
                  <span className="nav-section-title">{t(g.groupKey)}</span>
                  {expandable && (
                    <Button
                      isIconOnly
                      variant="ghost"
                      size="sm"
                      className="h-5 w-5 min-w-0 rounded-md p-0 text-foreground/40 hover:bg-foreground/5 hover:text-foreground"
                      onPress={() =>
                        setCollapsed((c) => ({ ...c, [g.groupKey]: !c[g.groupKey] }))
                      }
                      aria-label={
                        isCollapsed
                          ? t("nav.expand", { group: t(g.groupKey) })
                          : t("nav.collapse", { group: t(g.groupKey) })
                      }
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
                      <div
                        key={item.key}
                        className="flex"
                        onPointerEnter={() => onPrefetch?.(item.key)}
                        onFocus={() => onPrefetch?.(item.key)}
                      >
                        <Button
                          variant="ghost"
                          fullWidth
                          aria-current={isActive(item.key) ? "page" : undefined}
                          onPress={() => onSelect(item.key)}
                          className={`nav-item flex justify-start gap-2.5 px-2.5 text-[13px] ${
                            isActive(item.key) ? "nav-item--active" : ""
                          }`}
                        >
                          <span className="nav-item__icon">{item.icon}</span>
                          <span className="truncate">{t(item.labelKey)}</span>
                        </Button>
                      </div>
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
