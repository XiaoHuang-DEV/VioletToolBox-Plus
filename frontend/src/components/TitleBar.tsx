import { useState } from "react";
import { Minus, Square, X, Sun, Moon, Terminal, MonitorSmartphone } from "lucide-react";
import { Button } from "@heroui/react";
import { api } from "../lib/api";

function ThemeToggle() {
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
      aria-label={dark ? "切换到浅色模式" : "切换到深色模式"}
    >
      {dark ? <Sun size={14} /> : <Moon size={14} />}
    </Button>
  );
}

export default function TitleBar() {
  // Window controls are non-critical UI actions; a failed bridge call must not
  // become an unhandled promise rejection. The failure is logged for debugging.
  const runShellAction = (action: () => Promise<unknown>) => {
    action().catch((e) => console.debug("[titlebar] window control failed:", e));
  };

  return (
    <div className="win-drag flex h-12 shrink-0 items-center justify-between border-b border-[var(--border)] bg-surface px-4">
      <div className="flex items-center pl-1">
        <span className="text-[13.5px] font-semibold tracking-tight text-foreground">
          紫罗兰工具箱
        </span>
      </div>

      <div className="win-no-drag flex items-center gap-0.5">
        <Button
          isIconOnly
          variant="ghost"
          size="sm"
          className="h-8 w-8 min-w-0 rounded-lg text-foreground/60 hover:bg-foreground/10 hover:text-foreground"
          onPress={() => runShellAction(api.shellOpenCmd)}
          aria-label="打开 CMD 命令行"
        >
          <Terminal size={14} />
        </Button>
        <Button
          isIconOnly
          variant="ghost"
          size="sm"
          className="h-8 w-8 min-w-0 rounded-lg text-foreground/60 hover:bg-foreground/10 hover:text-foreground"
          onPress={() => runShellAction(api.shellOpenDeviceManager)}
          aria-label="打开设备管理器"
        >
          <MonitorSmartphone size={14} />
        </Button>
        <ThemeToggle />
        <Button
          isIconOnly
          variant="ghost"
          size="sm"
          className="h-8 w-10 min-w-0 rounded-lg text-foreground/60 hover:bg-foreground/10 hover:text-foreground"
          onPress={() => runShellAction(api.shellWindow.minimize)}
          aria-label="最小化"
        >
          <Minus size={15} />
        </Button>
        <Button
          isIconOnly
          variant="ghost"
          size="sm"
          className="h-8 w-10 min-w-0 rounded-lg text-foreground/60 hover:bg-foreground/10 hover:text-foreground"
          onPress={() => runShellAction(api.shellWindow.maximize)}
          aria-label="最大化/还原"
        >
          <Square size={12} />
        </Button>
        <Button
          isIconOnly
          variant="ghost"
          size="sm"
          className="h-8 w-10 min-w-0 rounded-lg text-foreground/60 hover:bg-danger hover:text-white"
          onPress={() => runShellAction(api.shellWindow.close)}
          aria-label="关闭"
        >
          <X size={15} />
        </Button>
      </div>
    </div>
  );
}
