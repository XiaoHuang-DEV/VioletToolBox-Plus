import { useCallback, useEffect, useRef, useState } from "react";
import {
  Alert,
  Button,
  Card,
  Chip,
  Toast,
  toast,
} from "@heroui/react";
import {
  Check,
  Clipboard,
  Cpu,
  PlugZap,
  RefreshCw,
  ShieldAlert,
  ShieldCheck,
  Workflow,
} from "lucide-react";
import { api, isBridgeAvailable } from "../lib/api";
import { userMessage } from "../lib/userMessage";
import type { McpToolInfo } from "../lib/api";
import { useI18n } from "../i18n";

// ==================== MCP Agent integration page ====================
// Exposes the registered flashing / repair tools over a standard MCP stdio
// server (`--mcp-stdio`); any MCP-compatible agent can connect and call them.

// Stdio launch payload copied into the client's MCP config; the install path
// marker below is replaced by the user on their own machine.
const INSTALL_PLACEHOLDER = "<安装目录>"; // i18n-ignore: install path placeholder rendered verbatim inside the example config JSON.

const STDIO_CONFIG = `{
  "mcpServers": {
    "violet-toolbox": {
      "command": "${INSTALL_PLACEHOLDER}\\\\VioletToolBox.exe",
      "args": ["--mcp-stdio"]
    }
  }
}`;

function CopyBtn({ text, label }: { text: string; label?: string }) {
  const { t } = useI18n();
  const [ok, setOk] = useState(false);
  const timerRef = useRef<ReturnType<typeof setTimeout> | undefined>(undefined);

  useEffect(
    () => () => {
      if (timerRef.current !== undefined) clearTimeout(timerRef.current);
    },
    []
  );

  const copy = async () => {
    try {
      await navigator.clipboard.writeText(text);
      setOk(true);
      toast.success(t("mcpAgent.toast.copied"));
      if (timerRef.current !== undefined) clearTimeout(timerRef.current);
      timerRef.current = setTimeout(() => setOk(false), 1600);
    } catch {
      toast.warning(t("mcpAgent.toast.copyFailed"));
    }
  };
  return (
    <Button variant="secondary" size="sm" onPress={copy}>
      {ok ? <Check size={13} /> : <Clipboard size={13} />}
      {label ?? (ok ? t("mcpAgent.button.copied") : t("mcpAgent.button.copy"))}
    </Button>
  );
}

export default function MCPAgent() {
  const { t } = useI18n();
  const [tools, setTools] = useState<McpToolInfo[] | null>(null);
  const [destructiveCount, setDestructiveCount] = useState<number | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [loading, setLoading] = useState(false);

  const loadTools = useCallback(async () => {
    setLoading(true);
    setError(null);
    if (!isBridgeAvailable()) {
      setTools(null);
      setDestructiveCount(null);
      setError(t("mcpAgent.error.bridgeNotReady"));
      setLoading(false);
      return;
    }
    try {
      const res = await api.mcpListTools();
      const list = Array.isArray(res?.tools) ? res.tools : [];
      setTools(list);
      setDestructiveCount(
        typeof res?.destructiveCount === "number"
          ? res.destructiveCount
          : list.filter((tool) => tool.destructive).length
      );
    } catch (e) {
      setTools(null);
      setDestructiveCount(null);
      setError(t("mcpAgent.error.loadFailed", { error: userMessage((e as Error).message) }));
    } finally {
      setLoading(false);
    }
  }, [t]);

  useEffect(() => {
    // loadTools is shared with the manual reload button; setState updates the
    // tool count after the awaited bridge call resolves.
    // eslint-disable-next-line react-hooks/set-state-in-effect
    void loadTools();
  }, [loadTools]);

  const renderRetry = (
    <Button variant="secondary" size="sm" onPress={() => void loadTools()} isDisabled={loading}>
      <RefreshCw size={13} />
      {t("common.reload")}
    </Button>
  );

  return (
    <>
    <div className="mx-auto max-w-[1400px] px-6 py-6">
      {/* Header */}
      <div className="mb-4 flex items-start justify-between">
        <div>
          <h1 className="page-title">{t("mcpAgent.title")}</h1>
          <p className="page-subtitle max-w-[820px]">
            {t("mcpAgent.subtitle")}
          </p>
        </div>
        <div className="flex shrink-0 items-center gap-3">
          <Chip color="success" variant="soft" size="md">
            <Workflow size={13} /> MCP Server
          </Chip>
          <Chip color="accent" variant="soft" size="md">
            <Cpu size={13} /> {loading
              ? t("mcpAgent.chip.loading")
              : tools
                ? t("mcpAgent.chip.toolsCount", { count: tools.length })
                : t("mcpAgent.chip.unavailable")}
          </Chip>
          <Chip color="warning" variant="soft" size="md">
            <ShieldAlert size={13} />{" "}
            {destructiveCount !== null
              ? t("mcpAgent.chip.destructiveCount", { count: destructiveCount })
              : error
                ? t("mcpAgent.chip.destructiveUnavailable")
                : t("mcpAgent.chip.loadingDots")}
          </Chip>
        </div>
      </div>

      {/* Connection setup */}
      <Card>
        <Card.Header>
          <h2 className="card__title flex items-center gap-2 text-[15px]">
            <PlugZap size={16} className="text-accent" /> {t("mcpAgent.card.config")}
          </h2>
        </Card.Header>
        <Card.Content className="flex flex-col gap-3">
          <p className="text-[12.5px] leading-relaxed text-foreground/55">
            {t("mcpAgent.card.configDesc1")}
          </p>
          <div className="flex gap-2">
            <CopyBtn text={STDIO_CONFIG} label={t("mcpAgent.button.copyConfig")} />
          </div>
          {error && (
            <Alert status="danger">
              <Alert.Indicator />
              <Alert.Content>
                <Alert.Description>{error}</Alert.Description>
              </Alert.Content>
              <div className="mt-2">{renderRetry}</div>
            </Alert>
          )}
        </Card.Content>
      </Card>

      {/* Safety notes */}
      <Card className="mt-3">
        <Card.Header>
          <h2 className="card__title flex items-center gap-2 text-[15px]">
            <ShieldCheck size={16} className="text-accent" /> {t("mcpAgent.card.security")}
          </h2>
        </Card.Header>
        <Card.Content className="flex flex-col gap-3">
          <p className="text-[12.5px] leading-relaxed text-foreground/60">
            {t("mcpAgent.security.notice")}
          </p>
          {loading ? (
            <p className="text-[12.5px] text-foreground/45">{t("mcpAgent.loading.destructive")}</p>
          ) : destructiveCount === null ? (
            <p className="text-[12.5px] text-foreground/45">{t("mcpAgent.chip.destructiveUnavailable")}</p>
          ) : destructiveCount === 0 ? (
            <p className="text-[12.5px] text-foreground/45">{t("mcpAgent.empty.noDestructive")}</p>
          ) : (
            <p className="text-[12.5px] text-foreground/45">
              {t("mcpAgent.security.countNote", { count: destructiveCount })}
            </p>
          )}
        </Card.Content>
      </Card>
    </div>
    <Toast.Provider placement="bottom" />
    </>
  );
}
