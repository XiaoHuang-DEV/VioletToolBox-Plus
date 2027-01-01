using System;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using VioletToolBox.Bridge;
using VioletToolBox.Core.Host;

namespace WpfApp1.MCP
{
    /// <summary>
    /// MCP server host: stdio transport; registers VioletToolBox bridge-layer capabilities as MCP tools.
    /// Launch: VioletToolBox.exe --mcp-stdio
    ///
    /// Design notes:
    /// - Reuse WebUIBridge.InvokeBridgeAsync (same implementation as the WebUI frontend; zero logic duplication).
    /// - Long tasks keep the "return immediately + push events" semantics; every PushEvent goes into the EventBuffer,
    ///   and the client polls progress/completion via violet_get_events.
    /// </summary>
    public static class McpHost
    {
        public const string ServerName = "violet-toolbox";
        public static string ServerVersion => BuildInfo.Version;

        public static async Task RunStdioAsync(WebUIBridge window)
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
                    "VioletToolBox（紫罗兰工具箱）MCP 服务：查询与操作本机 ADB/Fastboot 设备（状态、重启、投屏、文件传输、应用管理）" +
                    "；执行 EDL 9008 刷机（检测、分区表读取、分区备份/刷写/擦除、整包刷写、GPT 与基带指纹备份）、欧加 Fastboot 线刷、小米官方线刷、可视刷写（读表、回读、写入、擦除与脚本回放）、TWRP 分区操作" +
                    "；以及 ROM 资源查询与下载、payload 解包、模块安装、脱机修补与 AVB 重签" +
                    "；刷写前优先使用只读预检（edl_flash_preflight、vf_detect、vf_read_table、vf_parse_script、edl_parse_xml、edl_read_partition_table 等）核对参数、分区门禁与镜像，EDL 模式下先用 edl_detect 获取串口号" +
                    "；长任务（刷写、回读、备份、解包、下载、传输、修补）调用后立即返回，进度与完成事件用 violet_get_events 根据上次 lastSeq 轮询" +
                    "；写入、擦除、格式化、回锁、脚本回放等破坏性操作不可逆，必须按工具说明传入有效 confirm 确认词（如 FLASH-BOOT、FLASH-BOOT+ERASE、ERASE、FLASH-ROM、OUGA-FLASH、XIAOMI-FLASH、SWITCH-SLOT、WIPE-DATA、BL-LOCK），不确定时先只读检查并向用户确认",
                ToolCollection = new McpServerPrimitiveCollection<McpServerTool>(StringComparer.Ordinal),
            };

            // Pre-deserialization guard: a tools/call without `name` must surface as an
            // invalid-params error (-32602); otherwise the SDK's required-string JSON
            // contract fails generically as an internal error (-32603).
            options.Filters.Message.IncomingFilters.Add(next => async (context, cancellationToken) =>
            {
                if (context.JsonRpcMessage is JsonRpcRequest request &&
                    McpRequestGuard.IsToolCallWithoutName(request.Method, ParamsToElement(request.Params)))
                {
                    throw new McpProtocolException(McpRequestGuard.MissingToolNameMessage, McpErrorCode.InvalidParams);
                }

                await next(context, cancellationToken).ConfigureAwait(false);
            });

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
                tool.ProtocolTool.InputSchema = McpSchemaElement.Parse(def.InputSchema);
                options.ToolCollection.Add(tool);
            }

            // ── Register meta tools from the shared catalog (same list as ToolCatalogView) ──
            foreach (var meta in McpMetaTools.All)
            {
                var tool = meta.Name switch
                {
                    McpMetaTools.EventsName => McpServerTool.Create(
                        (RequestContext<CallToolRequestParams> ctx) => QueryEventsAsync(buffer, ctx),
                        new McpServerToolCreateOptions
                        {
                            Name = meta.Name,
                            Description = meta.Description,
                            Destructive = meta.Destructive,
                            Idempotent = meta.Idempotent,
                        }),
                    _ => throw new InvalidOperationException($"Unsupported meta tool: {meta.Name}"),
                };
                tool.ProtocolTool.InputSchema = McpSchemaElement.Parse(meta.InputSchema);
                options.ToolCollection.Add(tool);
            }

            await server.RunAsync();
        }

        // ── Bridge call: convert MCP arguments into bridge args and execute ──

        private static Task<object> InvokeToolAsync(WebUIBridge window, ToolDefinition def, RequestContext<CallToolRequestParams> ctx)
        {
            return McpInvocation.InvokeAsync(
                def.Name,
                def.BridgeMethod,
                def.InputSchema,
                ArgsToElement(ctx.Params.Arguments),
                window.InvokeBridgeAsync,
                ConsentStore.IsAccepted());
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
                        error = "afterSeq 必须为整数序号，当前值无法解析为 64 位整数"
                    });
                }
            }
            return Task.FromResult<object>(buffer.Snapshot(afterSeq));
        }

        private static JsonElement? ParamsToElement(object? parameters)
        {
            if (parameters is null) return null;
            if (parameters is JsonElement je) return je.Clone();
            return JsonSerializer.SerializeToElement(parameters);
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
