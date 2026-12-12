# MCP

## 启动

```powershell
VioletToolBox.exe --mcp-stdio
```

stdio 传输，无窗口
首次使用先正常启动 GUI 并同意免责声明；MCP 读取 `%LocalAppData%\VioletToolBox\consent.json`，未同意或版本不符直接退出，工具调用前还会复查

## 工具

94 个桥接工具，加 `violet_get_events` 元工具，共 95 个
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
- `ouga.flashStart`：`OUGA-FLASH`，含引导分区时必须传 `expectedProduct`；`aftersalesMode` 显式三态 `fb`/`fbd`/`brick`，与旧布尔开关互斥
- `basic.xiaomiFlash`：`XIAOMI-FLASH`，清除数据追加 `WIPE-DATA`，回锁加 `BL-LOCK`，跳过 anti 核对加 `SKIP-ARB-CHECK`
- `ouga.arb_check`：只读，无确认词；设备回读需 root，不写入任何 ARB 分区
- 未注册进 MCP 的后端破坏性入口同样带确认词二次校验：FBD 修复 `OUGA-FBD-FIX`、全自动救砖 `OUGA-BRICK`（仅前端交互入口，不暴露给 MCP）
- 脱机修补 / 全自动 ROOT 的破坏性入口不进 MCP；只读规划工具 `patch.schemes`、`patch.planOffline`、`patch.autoRootProbe`、`root.detectManager` 仅做识别与资源核对，不执行 PE、不写设备。修补镜像刷写独立走 `FLASH-BOOT` 并经 `GuardPartitionWrite`，仅放行 boot / init_boot
- `avb_analyze`（`avb.analyze`）：只读解析 vbmeta 头部与描述符，返回主公钥/链式公钥位数与 SHA-256、方案判定；不修改文件、不访问设备。破坏性离线重签 `avb.sign` 不进 MCP，仅前端入口，需确认词 `AVB-SIGN`、后端二次校验、`GuardAvbLocalRewrite` 放行清单（vbmeta / vbmeta_system / boot / init_boot），写前备份原镜像、写后回读校验
- `repair.run`：先走前端交互确认；`SUPER-MISMATCH` 仅用于 Super 尺寸不符的人工豁免

详细分区守卫与残余风险见 `docs/DEVICE-SAFETY.md`
