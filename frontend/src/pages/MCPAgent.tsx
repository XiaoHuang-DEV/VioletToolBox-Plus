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
  Braces,
  Check,
  Clipboard,
  Cpu,
  PlugZap,
  RefreshCw,
  ShieldAlert,
  ShieldCheck,
  Terminal,
  Workflow,
} from "lucide-react";
import { api, isBridgeAvailable } from "../lib/api";
import type { McpToolInfo } from "../lib/api";
import { useI18n } from "../i18n";

// ==================== MCP Agent integration page ====================
// Exposes the registered flashing / repair tools over a standard MCP stdio
// server (`--mcp-stdio`); any MCP-compatible agent can connect and call them.

// stdio launch command (resolved against the actual install directory)
const EXE_COMMAND = "VioletToolBox.exe";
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

function CodeBlock({ code }: { code: string }) {
  return (
    <pre className="overflow-x-auto rounded-xl bg-foreground/[0.04] p-3 font-mono text-[11.5px] leading-relaxed text-foreground/75">
      {code}
    </pre>
  );
}

export default function MCPAgent() {
  const { t } = useI18n();
  const [tools, setTools] = useState<McpToolInfo[] | null>(null);
  const [destructiveCount, setDestructiveCount] = useState<number | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [loading, setLoading] = useState(false);

  // The tool list and destructive flags come from the backend ToolRegistry via
  // `mcp.listTools`; this page keeps no hand-maintained fallback set.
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
          : list.filter((t) => t.destructive).length
      );
    } catch (e) {
      setTools(null);
      setDestructiveCount(null);
      setError(t("mcpAgent.error.loadFailed", { error: (e as Error).message }));
    } finally {
      setLoading(false);
    }
  }, [t]);

  useEffect(() => {
    // loadTools is shared with the manual reload button; setState updates the
    // tool list after the awaited bridge call resolves.
    // eslint-disable-next-line react-hooks/set-state-in-effect
    void loadTools();
  }, [loadTools]);

  const destructiveTools = (tools ?? [])
    .filter((t) => t.destructive)
    .sort((a, b) => a.name.localeCompare(b.name));
  const sortedTools = (tools ?? [])
    .slice()
    .sort((a, b) => a.name.localeCompare(b.name));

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
            <Workflow size={13} /> MCP Server · stdio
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

      {/* Launch method + connection config */}
      <div className="grid grid-cols-1 gap-3 lg:grid-cols-2">
        {/* Launch command */}
        <Card>
          <Card.Header>
            <h2 className="card__title flex items-center gap-2 text-[15px]">
              <Terminal size={16} className="text-accent" /> {t("mcpAgent.card.launch")}
            </h2>
          </Card.Header>
          <Card.Content className="flex flex-col gap-3">
            <p className="text-[12.5px] leading-relaxed text-foreground/55">
              {t("mcpAgent.card.launchDesc")}
            </p>
            <CodeBlock code={`${EXE_COMMAND} --mcp-stdio`} />
            <Alert status="accent">
              <Alert.Indicator />
              <Alert.Content>
                <Alert.Description>
                  {t("mcpAgent.alert.path", { placeholder: INSTALL_PLACEHOLDER })}
                </Alert.Description>
              </Alert.Content>
            </Alert>
            <div className="flex gap-2">
              <CopyBtn text={`${EXE_COMMAND} --mcp-stdio`} label={t("mcpAgent.button.copyCommand")} />
            </div>
            <div className="rounded-xl border border-foreground/10 bg-foreground/[0.02] p-3 text-[11.5px] leading-relaxed text-foreground/50">
              <p className="mb-1.5 font-medium text-foreground/65">{t("mcpAgent.steps.title")}</p>
              <ol className="list-decimal space-y-1 ps-4">
                <li>{t("mcpAgent.steps.step1")}</li>
                <li>{t("mcpAgent.steps.step2")}</li>
                <li>{t("mcpAgent.steps.step3")}</li>
              </ol>
            </div>
          </Card.Content>
        </Card>

        {/* Connection config */}
        <Card>
          <Card.Header>
            <h2 className="card__title flex items-center gap-2 text-[15px]">
              <PlugZap size={16} className="text-accent" /> {t("mcpAgent.card.config")}
            </h2>
          </Card.Header>
          <Card.Content className="flex flex-col gap-3">
            <p className="text-[12.5px] leading-relaxed text-foreground/55">
              {t("mcpAgent.card.configDesc1")}
              <span className="font-mono"> claude_desktop_config.json</span> /
              {t("mcpAgent.card.configCursor")} <span className="font-mono">mcp.json</span> {t("mcpAgent.card.configDesc2")}
            </p>
            <CodeBlock code={STDIO_CONFIG} />
            <Alert status="warning">
              <Alert.Indicator />
              <Alert.Content>
                <Alert.Description>
                  {t("mcpAgent.alert.config", { placeholder: INSTALL_PLACEHOLDER })}
                </Alert.Description>
              </Alert.Content>
            </Alert>
            <div className="flex gap-2">
              <CopyBtn text={STDIO_CONFIG} label={t("mcpAgent.button.copyConfig")} />
            </div>
          </Card.Content>
        </Card>
      </div>

      {/* Security notes */}
      <Card className="mt-3">
        <Card.Header>
          <h2 className="card__title flex items-center gap-2 text-[15px]">
            <ShieldCheck size={16} className="text-accent" /> {t("mcpAgent.card.security")}
          </h2>
        </Card.Header>
        <Card.Content className="flex flex-col gap-3">
          <p className="text-[12.5px] leading-relaxed text-foreground/60">
            {t("mcpAgent.security.p1")}
            <span className="font-mono">confirm</span>
            {t("mcpAgent.security.p2")}
            <span className="font-mono">super / system / gpt / abl / xbl / vbmeta / modem</span>
            {t("mcpAgent.security.p3")}
          </p>
          {error ? (
            <Alert status="danger">
              <Alert.Indicator />
              <Alert.Content>
                <Alert.Description>{error}</Alert.Description>
              </Alert.Content>
              <div className="mt-2">{renderRetry}</div>
            </Alert>
          ) : loading ? (
            <p className="text-[12.5px] text-foreground/45">{t("mcpAgent.loading.destructive")}</p>
          ) : destructiveTools.length === 0 ? (
            <p className="text-[12.5px] text-foreground/45">{t("mcpAgent.empty.noDestructive")}</p>
          ) : (
            <div className="flex flex-wrap gap-1.5">
              {destructiveTools.map((t) => (
                <Chip key={t.name} color="danger" variant="soft" size="sm">
                  <span className="font-mono">{t.name}</span>
                </Chip>
              ))}
            </div>
          )}
        </Card.Content>
      </Card>

      {/* Tool list */}
      <Card className="mt-3">
        <Card.Header>
          <h2 className="card__title flex items-center gap-2 text-[15px]">
            <Braces size={16} className="text-accent" /> {t("mcpAgent.card.tools")}
          </h2>
        </Card.Header>
        <Card.Content>
          {error ? (
            <Alert status="danger">
              <Alert.Indicator />
              <Alert.Content>
                <Alert.Description>{error}</Alert.Description>
              </Alert.Content>
              <div className="mt-2">{renderRetry}</div>
            </Alert>
          ) : loading ? (
            <p className="text-[12.5px] text-foreground/45">{t("mcpAgent.loading.tools")}</p>
          ) : sortedTools.length === 0 ? (
            <p className="text-[12.5px] text-foreground/45">{t("mcpAgent.empty.noTools")}</p>
          ) : (
            <div className="flex flex-wrap gap-1.5">
              {sortedTools.map((tool) => (
                <Chip
                  key={tool.name}
                  color={tool.destructive ? "danger" : "accent"}
                  variant="soft"
                  size="sm"
                >
                  <span className="font-mono">{tool.name}</span>
                  {tool.destructive && t("mcpAgent.destructiveMark")}
                </Chip>
              ))}
            </div>
          )}
        </Card.Content>
      </Card>
    </div>
    <Toast.Provider placement="bottom" />
    </>
  );
}
