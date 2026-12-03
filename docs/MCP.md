# MCP

## 启动

```powershell
VioletToolBox.exe --mcp-stdio
```

stdio 传输，无窗口
首次使用先正常启动 GUI 并同意免责声明；MCP 读取 `%LocalAppData%\VioletToolBox\consent.json`，未同意或版本不符直接退出，工具调用前还会复查

## 工具

76 个桥接工具，加 `violet_get_events` 元工具，共 77 个
清单与 JSON Schema 以 `src/MCP/ToolRegistry.cs` 为准
桥接复用 `WebUIWindow.InvokeBridgeAsync`，与前端同一套执行路径

## 长任务

`tools/call` 立即返回受理结果
进度、日志、完成事件进入 2000 条环形缓冲
客户端用 `violet_get_events` 轮询

```json
{"afterSeq": 0}
```

后续传上一次返回的 `lastSeq`
事件族为 `log`、`<通道>.progress`、`<通道>.done`、`<通道>.confirm`、`<通道>.exited`
`repair.confirm` 等确认事件需调对应应答工具继续

`basic.readPartition` 与 `basic.backupGpt` 是既定例外：不发 `operationId`，不发 `basic.done`，前端按 `log` 与 `progress` 消费

## 破坏性确认

所有写入、擦除、格式化、GPT、回锁、回锁类操作必须传 `confirm`
后端 `RequireConfirm` 二次校验，前端弹窗不是唯一防线

关键确认词

- `edl.flashRom`：`FLASH-ROM`
- `edl.flashSelected` / `fastboot flash`：`FLASH-BOOT`
- `edl.erasePartitions` / `fastboot erase`：`ERASE`
- `edl.forceOem`：`CONFIRM-UNLOCK`，擦除 frp 强开 OEM
- `edl.writeGpt`：`WRITE-GPT`
- `edl.formatLun`：`FORMAT-LUN<n>`，LUN0 直接拒绝
- `ouga.flashStart`：`OUGA-FLASH`，含引导分区时必须传 `expectedProduct`
- `basic.xiaomiFlash`：`XIAOMI-FLASH`，回锁加 `BL-LOCK`，跳过 anti 核对加 `SKIP-ARB-CHECK`
- `repair.run`：先走前端交互确认；`SUPER-MISMATCH` 仅用于 Super 尺寸不符的人工豁免

详细分区守卫与残余风险见 `docs/DEVICE-SAFETY.md`
