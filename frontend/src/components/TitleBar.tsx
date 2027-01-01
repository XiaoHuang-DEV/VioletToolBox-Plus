import { useState } from "react";
import { Minus, Square, X, Sun, Moon, Terminal, MonitorSmartphone, Languages } from "lucide-react";
import { Button } from "@heroui/react";
import { api } from "../lib/api";
import { useHostPlatform } from "../lib/hostPlatform";
import { useI18n, type Lang } from "../i18n";
import { ensureLang } from "../i18n/translate.ts";

function ThemeToggle() {
  const { t } = useI18n();
  const [dark, setDark] = useState(() =>
    document.documentElement.classList.contains("dark")
  );
  const toggle = () => {
    const next = !dark;
    setDark(next);
    document.documentElement.classList.remove("light", "dark");
    document.documentElement.classList.add(next ? "dark" : "light");
    document.documentElement.dataset.theme = next ? "dark" : "light";
    localStorage.setItem("vtb-theme", next ? "dark" : "light");
  };
  return (
    <Button
      isIconOnly
      variant="ghost"
      size="sm"
      className="h-8 w-8 min-w-0 rounded-lg text-foreground/60 hover:bg-foreground/10 hover:text-foreground"
      onPress={toggle}
      aria-label={dark ? t("titlebar.themeLight") : t("titlebar.themeDark")}
    >
      {dark ? <Sun size={14} /> : <Moon size={14} />}
    </Button>
  );
}

function LanguageToggle() {
  const { t, lang, setLang } = useI18n();
  // The label names the target language, mirroring the theme button.
  // Cycle Simplified Chinese -> English -> Japanese -> Simplified Chinese.
  const next: Lang = lang === "zh" ? "en" : lang === "en" ? "ja" : "zh";
  const prefetch = () => {
    if (next !== "zh") void ensureLang(next).catch(() => {});
  };
  return (
    <Button
      isIconOnly
      variant="ghost"
      size="sm"
      className="h-8 w-8 min-w-0 rounded-lg text-foreground/60 hover:bg-foreground/10 hover:text-foreground"
      onPointerEnter={prefetch}
      onFocus={prefetch}
      onPress={() => setLang(next)}
      aria-label={next === "en" ? t("titlebar.langEn") : next === "ja" ? t("titlebar.langJa") : t("titlebar.langZh")}
    >
      <Languages size={14} />
    </Button>
  );
}

export default function TitleBar() {
  const { t } = useI18n();
  // The console launcher, Device Manager and custom window controls are Windows
  // shell entry points; macOS uses the native title bar and menu bar instead.
  const platform = useHostPlatform();

  // Window controls are non-critical UI actions; a failed bridge call must not
  // become an unhandled promise rejection. The failure is logged for debugging.
  const runShellAction = (action: () => Promise<unknown>) => {
    action().catch((e) => console.debug("[titlebar] window control failed:", e));
  };

  return (
    <div className="win-drag flex h-12 shrink-0 items-center justify-between border-b border-[var(--border)] bg-surface px-4">
      <div className="flex items-center pl-1">
        <span className="text-[13.5px] font-semibold tracking-tight text-foreground">
          {t("app.title")}
        </span>
      </div>

      <div className="win-no-drag flex items-center gap-0.5">
        {platform === "windows" && (
          <>
            <Button
              isIconOnly
              variant="ghost"
              size="sm"
              className="h-8 w-8 min-w-0 rounded-lg text-foreground/60 hover:bg-foreground/10 hover:text-foreground"
              onPress={() => runShellAction(api.shellOpenCmd)}
              aria-label={t("titlebar.shellCmd")}
            >
              <Terminal size={14} />
            </Button>
            <Button
              isIconOnly
              variant="ghost"
              size="sm"
              className="h-8 w-8 min-w-0 rounded-lg text-foreground/60 hover:bg-foreground/10 hover:text-foreground"
              onPress={() => runShellAction(api.shellOpenDeviceManager)}
              aria-label={t("titlebar.deviceManager")}
            >
              <MonitorSmartphone size={14} />
            </Button>
          </>
        )}
        <LanguageToggle />
        <ThemeToggle />
        {platform === "windows" && (
          <>
            <Button
              isIconOnly
              variant="ghost"
              size="sm"
              className="h-8 w-10 min-w-0 rounded-lg text-foreground/60 hover:bg-foreground/10 hover:text-foreground"
              onPress={() => runShellAction(api.shellWindow.minimize)}
              aria-label={t("titlebar.minimize")}
            >
              <Minus size={15} />
            </Button>
            <Button
              isIconOnly
              variant="ghost"
              size="sm"
              className="h-8 w-10 min-w-0 rounded-lg text-foreground/60 hover:bg-foreground/10 hover:text-foreground"
              onPress={() => runShellAction(api.shellWindow.maximize)}
              aria-label={t("titlebar.maximize")}
            >
              <Square size={12} />
            </Button>
            <Button
              isIconOnly
              variant="ghost"
              size="sm"
              className="h-8 w-10 min-w-0 rounded-lg text-foreground/60 hover:bg-danger hover:text-white"
              onPress={() => runShellAction(api.shellWindow.close)}
              aria-label={t("titlebar.close")}
            >
              <X size={15} />
            </Button>
          </>
        )}
      </div>
    </div>
  );
}
