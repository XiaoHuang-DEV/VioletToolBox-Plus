import { useCallback, useEffect, useMemo, useRef, useState } from "react";
import {
  Alert,
  Button,
  Card,
  Chip,
  Input,
  TextField,
  Toast,
  toast,
} from "@heroui/react";
import {
  BookOpen,
  Check,
  ChevronDown,
  Clipboard,
  Cpu,
  Download,
  FileText,
  PlugZap,
  RefreshCw,
  Search,
  ShieldAlert,
  ShieldCheck,
  Workflow,
} from "lucide-react";
import { api, isBridgeAvailable } from "../lib/api";
import { useHostPlatform } from "../lib/hostPlatform";
import { userMessage } from "../lib/userMessage";
import type { McpToolInfo } from "../lib/api";
import { useI18n, type I18nKey } from "../i18n";
import skillEntry from "../../../skills/violet-toolbox-flash/SKILL.md?raw";
import skillTools from "../../../skills/violet-toolbox-flash/references/tools.md?raw";
import skillWorkflows from "../../../skills/violet-toolbox-flash/references/workflows.md?raw";
import skillConfirm from "../../../skills/violet-toolbox-flash/references/confirm-words.md?raw";

// ==================== MCP Agent integration page ====================
// Exposes the registered flashing / repair tools over a standard MCP stdio
// server (`--mcp-stdio`); any MCP-compatible agent can connect and call them.

// Stdio launch payload copied into the client's MCP config; the install path
// marker below is replaced by the user on their own machine.
const INSTALL_PLACEHOLDER = "<安装目录>"; // i18n-ignore: install path placeholder rendered verbatim inside the example config JSON.

function buildStdioConfig(platform: string | null): string {
  const command =
    platform === "macos"
      ? `${INSTALL_PLACEHOLDER}/VioletToolBox.app/Contents/MacOS/VioletToolBox`
      : `${INSTALL_PLACEHOLDER}\\VioletToolBox.exe`;
  return `{
  "mcpServers": {
    "violet-toolbox": {
      "command": ${JSON.stringify(command)},
      "args": ["--mcp-stdio"]
    }
  }
}`;
}

interface SkillFile {
  id: string;
  path: string;
  labelKey: I18nKey;
  content: string;
}

const SKILL_FILES: SkillFile[] = [
  {
    id: "entry",
    path: "SKILL.md",
    labelKey: "mcpAgent.skill.fileEntry",
    content: skillEntry,
  },
  {
    id: "tools",
    path: "references/tools.md",
    labelKey: "mcpAgent.skill.fileTools",
    content: skillTools,
  },
  {
    id: "workflows",
    path: "references/workflows.md",
    labelKey: "mcpAgent.skill.fileWorkflows",
    content: skillWorkflows,
  },
  {
    id: "confirm",
    path: "references/confirm-words.md",
    labelKey: "mcpAgent.skill.fileConfirm",
    content: skillConfirm,
  },
];

const SKILL_BUNDLE = SKILL_FILES.map(
  (file) => `===== ${file.path} =====\n${file.content.trim()}`
).join("\n\n");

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
  const platform = useHostPlatform();
  const stdioConfig = useMemo(() => buildStdioConfig(platform), [platform]);
  const [tools, setTools] = useState<McpToolInfo[] | null>(null);
  const [destructiveCount, setDestructiveCount] = useState<number | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [loading, setLoading] = useState(false);
  const [query, setQuery] = useState("");
  const [skillExporting, setSkillExporting] = useState(false);
  const [skillPreview, setSkillPreview] = useState<string | null>(null);

  const exportSkill = async () => {
    if (!isBridgeAvailable()) {
      toast.warning(t("mcpAgent.skill.bridgeUnavailable"));
      return;
    }
    setSkillExporting(true);
    try {
      const res = await api.skillExport();
      if (!res || res.cancelled) return;
      if (res.ok) {
        toast.success(t("mcpAgent.skill.exported"), { description: res.path });
      } else {
        toast.danger(t("mcpAgent.skill.exportFailed"), {
          description: userMessage(res.error),
        });
      }
    } catch (e) {
      toast.danger(t("mcpAgent.skill.exportFailed"), {
        description: userMessage((e as Error).message),
      });
    } finally {
      setSkillExporting(false);
    }
  };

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

  const filteredTools = useMemo(() => {
    const list = tools ?? [];
    const keyword = query.trim().toLowerCase();
    if (!keyword) return list;
    return list.filter(
      (tool) =>
        tool.name.toLowerCase().includes(keyword) ||
        (tool.confirm ?? "").toLowerCase().includes(keyword)
    );
  }, [tools, query]);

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
      <div className="mb-4 flex flex-wrap items-start justify-between gap-3">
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
            <CopyBtn text={stdioConfig} label={t("mcpAgent.button.copyConfig")} />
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

      {/* Built-in Agent Skill */}
      <Card className="mt-3">
        <Card.Header>
          <div className="flex w-full flex-wrap items-center justify-between gap-2">
            <h2 className="card__title flex items-center gap-2 text-[15px]">
              <BookOpen size={16} className="text-accent" /> {t("mcpAgent.skill.title")}
              <Chip color="accent" variant="soft" size="sm">
                {t("mcpAgent.skill.badge")}
              </Chip>
            </h2>
            <div className="flex flex-wrap items-center gap-2">
              <CopyBtn text={SKILL_BUNDLE} label={t("mcpAgent.skill.copyAll")} />
              <Button
                variant="secondary"
                size="sm"
                onPress={() => void exportSkill()}
                isDisabled={skillExporting}
              >
                <Download size={13} />
                {skillExporting ? t("mcpAgent.skill.exporting") : t("mcpAgent.skill.export")}
              </Button>
            </div>
          </div>
        </Card.Header>
        <Card.Content className="flex flex-col gap-2.5">
          <p className="text-[12.5px] leading-relaxed text-foreground/55">
            {t("mcpAgent.skill.desc")}
          </p>
          <div className="flex flex-col gap-1.5">
            {SKILL_FILES.map((file) => {
              const open = skillPreview === file.id;
              const lines = file.content.trimEnd().split("\n").length;
              return (
                <div
                  key={file.id}
                  className="overflow-hidden rounded-xl border border-default-200/60"
                >
                  <div className="flex flex-wrap items-center justify-between gap-2 px-3 py-2">
                    <div className="flex min-w-0 flex-wrap items-center gap-x-2 gap-y-0.5">
                      <code className="font-mono text-[12px] text-foreground/85">
                        {file.path}
                      </code>
                      <span className="text-[11px] text-foreground/45">
                        {t(file.labelKey)} · {t("mcpAgent.skill.meta", { lines })}
                      </span>
                    </div>
                    <div className="flex items-center gap-1.5">
                      <CopyBtn text={file.content} label={t("mcpAgent.button.copy")} />
                      <Button
                        variant="ghost"
                        size="sm"
                        onPress={() => setSkillPreview(open ? null : file.id)}
                      >
                        {open ? <ChevronDown size={13} /> : <FileText size={13} />}
                        {open ? t("mcpAgent.skill.hidePreview") : t("mcpAgent.skill.preview")}
                      </Button>
                    </div>
                  </div>
                  {open && (
                    <pre className="mono-data max-h-72 overflow-auto border-t border-default-200/60 bg-surface-secondary px-3 py-2 text-[11.5px] leading-relaxed whitespace-pre-wrap text-foreground/75">
                      {file.content}
                    </pre>
                  )}
                </div>
              );
            })}
          </div>
          <p className="text-[11.5px] leading-relaxed text-foreground/45">
            {t("mcpAgent.skill.installHint")}
          </p>
        </Card.Content>
      </Card>

      {/* Registered tools */}
      <Card className="mt-3">
        <Card.Header>
          <div className="flex w-full flex-wrap items-center justify-between gap-2">
            <h2 className="card__title flex items-center gap-2 text-[15px]">
              <Workflow size={16} className="text-accent" /> {t("mcpAgent.tools.title")}
              {tools && (
                <Chip color="default" variant="soft" size="sm">
                  {t("mcpAgent.tools.count", { shown: filteredTools.length, total: tools.length })}
                </Chip>
              )}
            </h2>
            {tools && tools.length > 0 && (
              <div className="relative w-56 max-w-full">
                <Search size={14} className="pointer-events-none absolute left-2.5 top-1/2 z-10 -translate-y-1/2 text-foreground/40" />
                <TextField value={query} onChange={setQuery} className="h-8 w-full" aria-label={t("mcpAgent.tools.searchAria")}>
                  <Input placeholder={t("mcpAgent.tools.searchPlaceholder")} className="h-8 pl-8" />
                </TextField>
              </div>
            )}
          </div>
        </Card.Header>
        <Card.Content>
          {loading && !tools ? (
            <p className="text-[12.5px] text-foreground/45">{t("mcpAgent.tools.loading")}</p>
          ) : !tools ? (
            <p className="text-[12.5px] text-foreground/45">{t("mcpAgent.tools.unavailable")}</p>
          ) : filteredTools.length === 0 ? (
            <p className="text-[12.5px] text-foreground/45">{t("mcpAgent.tools.empty")}</p>
          ) : (
            <ul className="grid max-h-[360px] gap-1.5 overflow-y-auto pr-1 sm:grid-cols-2 xl:grid-cols-3">
              {filteredTools.map((tool) => (
                <li
                  key={tool.name}
                  className="flex min-w-0 items-center justify-between gap-2 rounded-lg border border-default-200/60 px-2.5 py-1.5"
                >
                  <code className="truncate font-mono text-[12px] text-foreground/85" title={tool.name}>
                    {tool.name}
                  </code>
                  {tool.destructive ? (
                    <Chip color="warning" variant="soft" size="sm" className="shrink-0">
                      {t("mcpAgent.tools.destructive")}
                    </Chip>
                  ) : tool.confirm ? (
                    <span
                      className="max-w-[45%] shrink-0 truncate text-[11px] text-foreground/45"
                      title={t("mcpAgent.tools.confirmPrefix", { confirm: tool.confirm })}
                    >
                      {tool.confirm}
                    </span>
                  ) : null}
                </li>
              ))}
            </ul>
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
