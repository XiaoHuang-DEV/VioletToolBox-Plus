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

// ==================== MCP Agent integration page ====================
// Exposes the registered flashing / repair tools over a standard MCP stdio
// server (`--mcp-stdio`); any MCP-compatible agent can connect and call them.

// stdio launch command (resolved against the actual install directory)
const EXE_COMMAND = "VioletToolBox.exe";
const INSTALL_PLACEHOLDER = "<安装目录>";

const STDIO_CONFIG = `{
  "mcpServers": {
    "violet-toolbox": {
      "command": "${INSTALL_PLACEHOLDER}\\\\VioletToolBox.exe",
      "args": ["--mcp-stdio"]
    }
  }
}`;

function CopyBtn({ text, label }: { text: string; label?: string }) {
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
      toast.success("已复制到剪贴板");
      if (timerRef.current !== undefined) clearTimeout(timerRef.current);
      timerRef.current = setTimeout(() => setOk(false), 1600);
    } catch {
      toast.warning("复制失败，请手动选择复制");
    }
  };
  return (
    <Button variant="secondary" size="sm" onPress={copy}>
      {ok ? <Check size={13} /> : <Clipboard size={13} />}
      {label ?? (ok ? "已复制" : "复制")}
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
      setError("界面桥接未就绪，请在应用内打开本页后重试。");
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
      setError(`无法加载工具清单：${(e as Error).message}`);
    } finally {
      setLoading(false);
    }
  }, []);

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
      重新加载
    </Button>
  );

  return (
    <>
    <div className="mx-auto max-w-[1400px] px-6 py-6">
      {/* Header */}
      <div className="mb-4 flex items-start justify-between">
        <div>
          <h1 className="page-title">MCP Agent 接入</h1>
          <p className="page-subtitle max-w-[820px]">
            全部刷机 / 维修能力统一以 MCP 标准服务器（stdio）暴露 —— 豆包桌面、
            Claude Desktop、Cursor、Cline 等任意支持 MCP 的 Agent 均可接入并直接调用工具。
          </p>
        </div>
        <div className="flex shrink-0 items-center gap-3">
          <Chip color="success" variant="soft" size="md">
            <Workflow size={13} /> MCP Server · stdio
          </Chip>
          <Chip color="accent" variant="soft" size="md">
            <Cpu size={13} /> {loading ? "清单加载中…" : tools ? `${tools.length} 个工具` : "清单不可用"}
          </Chip>
          <Chip color="warning" variant="soft" size="md">
            <ShieldAlert size={13} />{" "}
            {destructiveCount !== null
              ? `${destructiveCount} 个破坏性工具需确认词`
              : error
                ? "破坏性清单不可用"
                : "加载中…"}
          </Chip>
        </div>
      </div>

      {/* Launch method + connection config */}
      <div className="grid grid-cols-1 gap-3 lg:grid-cols-2">
        {/* Launch command */}
        <Card>
          <Card.Header>
            <h2 className="card__title flex items-center gap-2 text-[15px]">
              <Terminal size={16} className="text-accent" /> 启动命令（stdio）
            </h2>
          </Card.Header>
          <Card.Content className="flex flex-col gap-3">
            <p className="text-[12.5px] leading-relaxed text-foreground/55">
              在 Agent 的 MCP 配置中，把本工具的服务器作为 stdio 子进程拉起：
            </p>
            <CodeBlock code={`${EXE_COMMAND} --mcp-stdio`} />
            <Alert status="accent">
              <Alert.Indicator />
              <Alert.Content>
                <Alert.Description>
                  {`路径以本机实际安装位置为准，请将下方配置中的 ${INSTALL_PLACEHOLDER} 替换为本机 VioletToolBox 所在目录。`}
                </Alert.Description>
              </Alert.Content>
            </Alert>
            <div className="flex gap-2">
              <CopyBtn text={`${EXE_COMMAND} --mcp-stdio`} label="复制启动命令" />
            </div>
            <div className="rounded-xl border border-foreground/10 bg-foreground/[0.02] p-3 text-[11.5px] leading-relaxed text-foreground/50">
              <p className="mb-1.5 font-medium text-foreground/65">接入步骤</p>
              <ol className="list-decimal space-y-1 ps-4">
                <li>复制启动命令，确认 exe 的实际路径。</li>
                <li>把右侧 mcpServers 配置写入 Agent 的配置文件。</li>
                <li>重启 Agent，在工具列表中确认 violet-toolbox 已加载。</li>
              </ol>
            </div>
          </Card.Content>
        </Card>

        {/* Connection config */}
        <Card>
          <Card.Header>
            <h2 className="card__title flex items-center gap-2 text-[15px]">
              <PlugZap size={16} className="text-accent" /> Agent 接入配置
            </h2>
          </Card.Header>
          <Card.Content className="flex flex-col gap-3">
            <p className="text-[12.5px] leading-relaxed text-foreground/55">
              以 mcpServers 方式注册（豆包桌面 / Claude Desktop 的
              <span className="font-mono"> claude_desktop_config.json</span> /
              Cursor 的 <span className="font-mono">mcp.json</span> 结构一致）：
            </p>
            <CodeBlock code={STDIO_CONFIG} />
            <Alert status="warning">
              <Alert.Indicator />
              <Alert.Content>
                <Alert.Description>
                  {`将 ${INSTALL_PLACEHOLDER} 替换为本机实际路径（反斜杠需转义为 \\\\）；保存后重启 Agent 即可在工具列表看到 violet-toolbox 的全部工具。`}
                </Alert.Description>
              </Alert.Content>
            </Alert>
            <div className="flex gap-2">
              <CopyBtn text={STDIO_CONFIG} label="复制 mcpServers 配置" />
            </div>
          </Card.Content>
        </Card>
      </div>

      {/* Security notes */}
      <Card className="mt-3">
        <Card.Header>
          <h2 className="card__title flex items-center gap-2 text-[15px]">
            <ShieldCheck size={16} className="text-accent" /> 安全闸：破坏性操作必须带确认词
          </h2>
        </Card.Header>
        <Card.Content className="flex flex-col gap-3">
          <p className="text-[12.5px] leading-relaxed text-foreground/60">
            外部 Agent 调用以下破坏性工具时，后端强制校验 <span className="font-mono">confirm</span> 字段
            （缺参、确认词不匹配即拒绝，防止误操作导致变砖 / 数据全清）；同时分区安全闸
            对 <span className="font-mono">super / system / gpt / abl / xbl / vbmeta / modem</span> 等
            关键分区擦写一律拦截，未知分区一律拒绝。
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
            <p className="text-[12.5px] text-foreground/45">正在从注册表加载破坏性工具清单…</p>
          ) : destructiveTools.length === 0 ? (
            <p className="text-[12.5px] text-foreground/45">当前注册表无标记为破坏性的工具。</p>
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
            <Braces size={16} className="text-accent" /> 工具清单（tools/list）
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
            <p className="text-[12.5px] text-foreground/45">正在从注册表加载工具清单…</p>
          ) : sortedTools.length === 0 ? (
            <p className="text-[12.5px] text-foreground/45">注册表未返回工具。</p>
          ) : (
            <div className="flex flex-wrap gap-1.5">
              {sortedTools.map((t) => (
                <Chip
                  key={t.name}
                  color={t.destructive ? "danger" : "accent"}
                  variant="soft"
                  size="sm"
                >
                  <span className="font-mono">{t.name}</span>
                  {t.destructive && " ⚠确认词"}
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
