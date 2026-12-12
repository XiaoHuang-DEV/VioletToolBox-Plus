using System;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace WpfApp1.MCP
{
    /// <summary>
    /// MCP server host: stdio transport; registers VioletToolBox bridge-layer capabilities as MCP tools.
    /// Launch: VioletToolBox.exe --mcp-stdio
    ///
    /// Design notes:
    /// - Reuse WebUIWindow.InvokeBridgeAsync (same implementation as the WebUI frontend; zero logic duplication).
    /// - Long tasks keep the "return immediately + push events" semantics; every PushEvent goes into the EventBuffer,
    ///   and the client polls progress/completion via violet_get_events.
    /// </summary>
    public static class McpHost
    {
        public const string ServerName = "violet-toolbox";
        public static string ServerVersion => BuildInfo.Version;

        private const string EventQuerySchema = """
            {"type":"object","properties":{
              "afterSeq":{"type":"number","description":"只返回序号大于 afterSeq 的事件；不填返回缓冲区全部事件（最多 2000 条）"}},
             "additionalProperties":false}
            """;

        public static async Task RunStdioAsync(WebUIWindow window)
        {
            window.WarmToolsForMcp();

            var buffer = new EventBuffer();
            // All bridge-layer PushEvents (log/progress/done/confirm…) → event buffer
            window.McpEventSink = buffer.Push;

            var options = new McpServerOptions
            {
                ServerInfo = new Implementation { Name = ServerName, Version = ServerVersion },
                Capabilities = new ServerCapabilities
                {
                    Tools = new ToolsCapability(),
                },
                ServerInstructions =
                    "VioletToolBox（紫罗兰工具箱）MCP 服务器：可查询/操作本机 ADB 设备（状态、重启、投屏），" +
                    "执行 EDL 9008 刷机（分区备份/刷写/擦除/整包），欧加线刷，ROM 资源查询与下载，" +
                    "payload 解包，模块安装，文件传输与应用管理。长任务（刷写/解包/下载/修补）调用后立即返回，" +
                    "进度与完成事件用 violet_get_events 轮询（事件 method 含 log/progress/*.done/*.confirm）。" +
                    "设备处于 EDL 模式时先用 edl_detect 获取串口号；刷写类操作不可逆，请谨慎调用。",
                ToolCollection = new McpServerPrimitiveCollection<McpServerTool>(StringComparer.Ordinal),
            };

            await using var transport = new StdioServerTransport(options, NullLoggerFactory.Instance);
            var server = McpServer.Create(transport, options, NullLoggerFactory.Instance, serviceProvider: null);

            // ── Register bridge tools ──
            foreach (var def in ToolRegistry.Tools)
            {
                var tool = McpServerTool.Create(
                    (RequestContext<CallToolRequestParams> ctx) => InvokeToolAsync(window, def, ctx),
                    new McpServerToolCreateOptions
                    {
                        Name = def.Name,
                        Description = def.Description,
                        Destructive = def.Destructive,
                        Idempotent = def.Idempotent,
                    });
                // Observed: McpServerToolCreateOptions.SchemaCreateOptions.TransformSchemaNode does not propagate to the
                // tool InputSchema (the SDK generates an empty-object schema), so the protocol model is overwritten directly here to ensure the MCP client
                // sees the full parameter contract (required/enum/defaults, etc.).
                tool.ProtocolTool.InputSchema = JsonSerializer.SerializeToElement(JsonNode.Parse(def.InputSchema));
                options.ToolCollection.Add(tool);
            }

            // ── Register the event-query meta tool ──
            var evtTool = McpServerTool.Create(
                (RequestContext<CallToolRequestParams> ctx) => QueryEventsAsync(buffer, ctx),
                new McpServerToolCreateOptions
                {
                    Name = "violet_get_events",
                    Description =
                        "查询 VioletToolBox 桥接层产生的事件流（log / progress / *.done / *.confirm 等）。" +
                        "调用 edl_flash_partitions、edl_backup_partitions、edl_flash_rom、repair_run、ouga_flash_start、" +
                        "ouga_unpack_payload、payload_extract、download_start、transfer_push/pull、module_* " +
                        "等长任务后，轮询本工具获取后台进度与完成状态：afterSeq 传上次返回的 lastSeq 只取新事件，" +
                        "不传返回缓冲区全部事件（最多 2000 条）。事件 args 结构示例：{ channel, level, message }（log）、{ percent }（progress）、" +
                        "{ ok, error }（*done）、{ requestId, message }（*confirm，需配合 repair_confirm 等应答）。",
                    Idempotent = true,
                });
            evtTool.ProtocolTool.InputSchema = JsonSerializer.SerializeToElement(JsonNode.Parse(EventQuerySchema));
            options.ToolCollection.Add(evtTool);

            await server.RunAsync();
        }

        // ── Bridge call: convert MCP arguments into bridge args and execute ──

        private static Task<object> InvokeToolAsync(WebUIWindow window, ToolDefinition def, RequestContext<CallToolRequestParams> ctx)
        {
            return McpInvocation.InvokeAsync(
                def.Name,
                def.BridgeMethod,
                def.InputSchema,
                ArgsToElement(ctx.Params.Arguments),
                window.InvokeBridgeAsync,
                WpfApp1.ConsentStore.IsAccepted());
        }

        private static Task<object> QueryEventsAsync(EventBuffer buffer, RequestContext<CallToolRequestParams> ctx)
        {
            long afterSeq = 0;
            if (ctx.Params.Arguments is { Count: > 0 } dict &&
                dict.TryGetValue("afterSeq", out var v) && v.ValueKind == JsonValueKind.Number)
            {
                if (!v.TryGetInt64(out afterSeq))
                {
                    return Task.FromResult<object>(new
                    {
                        ok = false,
                        error = "afterSeq must be an integer sequence number; the supplied value cannot be parsed as a 64-bit integer."
                    });
                }
            }
            return Task.FromResult<object>(buffer.Snapshot(afterSeq));
        }

        private static JsonElement ArgsToElement(object? args)
        {
            if (args is null)
            {
                using var empty = JsonDocument.Parse("{}");
                return empty.RootElement.Clone();
            }
            if (args is JsonElement je) return je.Clone();
            // IDictionary<string, JsonElement> (or other dictionary/object) → JSON object
            return JsonSerializer.SerializeToElement(args);
        }
    }
}
