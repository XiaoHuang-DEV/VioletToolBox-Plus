# EDL / Firehose / Sahara 原生传输说明

本文记录非 Windows 平台自建 libusb 传输层的协议实现、代码位置与自动化测试覆盖范围。当前环境为 Linux，验证覆盖编译、静态检查与离线自动化测试，不包含实体设备运行验证。

## 代码位置

| 能力 | 实现位置 | 测试 |
|---|---|---|
| USB 枚举、批量读写与端点配置 | `Firehose/LibUsbTransport`、`Firehose/IUsbTransport` | `FirehoseEdlTransportTests`、`EdlProtoTransportOptionsTests` |
| Sahara 握手、镜像请求与结束流程 | `Firehose/SaharaProtocol`、`Firehose/EdlTransport.EnterFirehoseAsync` | `FirehoseSaharaProtocolTests`、`FirehoseEdlTransportTests` |
| Firehose XML 构造、应答解析与增量读取 | `Firehose/FirehoseProtocol`、`Firehose/EdlTransport` | `FirehoseProtocolCodecTests`、`FirehoseEdlTransportTests` |
| `<read>` 命令与流式扇区读取 | `Firehose/FirehoseProtocol.BuildRead`、`EdlTransport.ReadSectorsToStreamAsync` | `FirehoseEdlTransportTests` |
| `<program>` 流式写入与重新同步 | `EdlTransport.WriteSectorsFromStreamAsync`、`EdlService.FlashPartitionNormalAsync` | `EdlServiceNativePatchTests` |
| oplus `patchN.xml` 的 `<patch>` 解析与下发 | `Firehose/FirehosePatchCommand`、`EdlService.WritePatchXmlAsync` | `EdlProtoFirehoseCommandTests`、`EdlServiceNativePatchTests` |
| setbootablestoragedrive 命令 | `Firehose/FirehoseProtocol.BuildSetBootableStorageDrive` | `EdlProtoFirehoseCommandTests` |
| `<sig>` 签名节点与摘要表下发 | `Firehose/FirehoseProtocol.BuildSigCommand`、`EdlService.SendSignedDigestTableAsync` | `EdlProtoFirehoseCommandTests`、`EdlServiceNativePatchTests` |
| ufs_gpt.xml 构造与解析、GPT 条目与 super 定位 | `Firehose/FirehoseGptXml` | `EdlProtoFirehoseCommandTests` |
| Android sparse 镜像读取与合并 | `Firehose/SparseImageReader`、`Firehose/SparseImageMerger` | `EdlProtoSparseImageTests`、`SparseImageMergerTests` |
| 签名摘要链离线校验 | `Firehose/OplusSignatureChain` | `OplusSignatureChainTests` |
| 超时、ZLP 与批量包参数 | `Firehose/EdlTransportOptions`、`Firehose/FirehoseTiming` | `EdlProtoTransportOptionsTests` |

## USB 传输

- 通过 `libusb-1.0.dylib` 枚举 VID `0x05C6`、PID `0x9008` 设备，逐个配置选择大容量传输接口与批量端点；默认入端点 `0x81`、出端点 `0x01`，可由 `EdlTransportOptions` 覆盖
- `Open` 失败时按顺序释放已申请的接口、句柄、设备列表与 libusb 上下文；`Dispose` 同样完整回收
- `BulkWrite` 在驱动接受部分写入时循环发送剩余字节，支持零长度包；`BulkRead` 将 libusb `LIBUSB_ERROR_TIMEOUT`（-7）转换为明确超时错误
- MacOS 包将 `libusb-1.0.dylib` 放在 `VioletToolBox.app/Contents/Frameworks`，许可文本随 `Contents/Resources/licenses` 分发

## Sahara 镜像传输

Sahara 阶段由设备发起，数据包头部为 8 字节小端结构：命令码 `u32` 与含头部的总长度 `u32`

| 方向 | 命令 | 总长度 | 载荷 |
|---|---|---|---|
| 设备 → 主机 | HELLO `0x01` | `0x30` | version、compatible、max_len、mode、reserved[6]，共 40 字节 |
| 主机 → 设备 | HELLO_RESP `0x02` | `0x30` | version=2、compatible=1、status=0、mode 与设备请求一致、reserved[6] |
| 设备 → 主机 | READ_DATA `0x03` / READ_DATA_64 `0x12` | `0x14` / `0x20` | image_id、offset、length，64 位版本偏移与长度为 8 字节 |
| 主机 → 设备 | 原始镜像分片 | 无附加头部 | 从对应镜像的 offset 起发送 length 字节 |
| 设备 → 主机 | END_OF_IMAGE `0x04` | `0x10` | image_id、status |
| 主机 → 设备 | DONE `0x05` | 8 | 无载荷，image_id 校验通过后发送 |
| 设备 → 主机 | DONE_RESP `0x06` | `0x0c` | status：0 继续等待后续镜像，1 完成并进入 Firehose |

- 支持单镜像编程器文件与 `sahara_config.xml` 多镜像清单，按 image_id 映射到本地镜像文件
- 对每次读请求校验偏移、长度与镜像范围，越界或镜像缺失时终止并返回明确错误；取消信号在收发循环中检查
- 握手与镜像传输共享 USB 会话，传输完成后进入 Firehose 阶段，同一会话在多次桥接调用之间复用，显式重启、失败清理或会话注销时释放并重置

## Firehose XML 命令与应答

- 命令文档以 `<data>` 包裹；设备应答可能为单根 `<response value="ACK|NACK"/>`、`<data><response .../></data>` 或附带多个 `<log value="..."/>` 的完整文档
- 应答读取按字节累积，直到识别出完整 `<response>` 文档结束位置；跳过并收集 `<log>`，将同次读取的剩余字节保留给后续原始数据或下一条应答
- `response` 解析读取 `value` 与 `rawmode` 属性；`<log>` 优先读取 `value` 属性，回退到元素文本；`NACK` 抛出携带日志内容的错误
- `<configure>` 传递存储类型、最大载荷与 `ZlpAwareHost` 选项，取值来自 `EdlTransportOptions`
- `<setbootablestoragedrive value="0|1|2"/>` 在构造期校验取值范围
- `<sig TargetName size_in_bytes verbose/>` 声明后续原始签名 Blob，Blob 在命令被确认后发送
- `<read>` 按 `SECTOR_SIZE_IN_BYTES`、`physical_partition_number`、`start_sector`、`num_partition_sectors` 与输出文件名构造，读取阶段按最大载荷分块写入目标流，并容忍最多 8 次零长度读取
- `<program>` 写入按最大载荷分块发送，批量写入在最大包边界结束时按 ZLP 选项补零长度包；每次写入校验返回值等于待写长度
- 原始数据后的尾随应答分别使用编程与读取完成超时：编程默认 120 秒、读取默认 10 秒；仅在超时且接收缓冲为空时允许缺少尾随应答，其余传输错误直接上报

## oplus `patchN.xml`

`patchN.xml` 根节点为 `<patches>`，每个 `<patch>` 节点描述设备或本地文件的定点修改

- 解析保留原始属性字符串：`SECTOR_SIZE_IN_BYTES`、`byte_offset`、`filename`、`physical_partition_number`、`size_in_bytes`、`start_sector`、`value`、`what`、`label`；`start_sector` 可含 `NUM_DISK_SECTORS-1.` 等表达式，`value` 可含 `NUM_DISK_SECTORS-34.` 或 `CRC32(...)`，均由设备解析，不在主机侧转数值
- `filename` 为 `DISK`（忽略大小写）的条目原样封装为 `<?xml version="1.0" ?><data><patch .../></data>` 逐条下发并校验应答
- `filename` 指向本地文件（如 `gpt_main0.bin`、`gpt_backup0.bin`）的条目按 qfil 语义跳过并输出明确日志，不发送到设备
- 整包刷写流程先经专用 GPT 写入步骤写入包内候选 GPT，再刷写普通分区，最后统一应用 `patchN.xml`；设备最终 GPT 由 `filename="DISK"` 的补丁修正，本地文件补丁不改变设备状态；含 GPT 条目的整包必须提供完整 patch XML 且至少包含一条 `filename="DISK"` 补丁，跳过补丁、全部缺失或仅含本地文件补丁时在写入前拒绝
- `WritePatchXmlsAsync` 按编号顺序应用补丁，任一 patch 文件缺失或下发失败立即中止后续补丁，调用方在 `Failed` 或 `Missing` 非零时终止流程且不重启设备；含 GPT 的整包在补丁完成后、重启前重新读取各 GPT LUN 的主备 GPT 头与条目区，校验签名、CRC32、条目与 MyLBA/AlternateLBA 互指关系，复核失败同样终止且不重启
- `rawprogramN.xml` / `raw_write.xml` 中的 `<program>` 条目在原生分支先校验全部条目的文件名、扇区数、start_sector 存在性、扇区大小合法性、镜像存在性、非空、扇区对齐与不超过声明扇区范围，并拒绝 `sparse="true"` 与非零 `file_sector_offset`，再逐个流式写入，后续条目非法时不会提前写入前序分区
- 候选主备 GPT 校验要求主头 `MyLBA`、`AlternateLBA` 与备头记录互指一致，且主备条目与 disk GUID 相同
- GPT 条目的 `start_sector` 支持 `NUM_DISK_SECTORS`、`NUM_DISK_SECTORS-N`、`NUM_DISK_SECTORS+N` 表达式，带或不带末尾句点；主机按候选主 GPT 的 `AlternateLBA + 1` 解析为数值扇区，回写到 GPT 专用写入 XML 后再下发，其他表达式直接拒绝

## 流式写入与读取

- `EdlService.FlashPartitionNormalAsync` 在原生分支校验分区范围、文件存在性、文件大小、扇区对齐与分区边界后，使用 `FileStream` 分块写入，不再整文件读入内存
- `EdlService.WritePatchXmlAsync` 对 `<program>` 条目先完成整批预校验再逐个流式写入，对 `<patch>` 条目按上文规则下发或跳过
- `EdlService.ReadSectorsAsync` 将扇区数据流式写入输出文件，不经过整块内存缓冲
- 原生分支不调用 Windows 专属工具目录解析；`fh_loader.exe` 与 `QSaharaServer.exe` 仅用于 Windows 路径

## Android sparse 镜像

布局遵循 AOSP `sparse_header_t` / `chunk_header_t` 定义（小端）：

- 文件头 28 字节，魔数 `0xed26ff3a`；块头 12 字节
- 块类型：`0xCAC1` raw、`0xCAC2` fill（4 字节重复值）、`0xCAC3` dont care、`0xCAC4` CRC32
- 解包时 dont-care 区域填零；头部 `image_checksum` 非零时与展开镜像的 CRC32 比对
- `SparseImageMerger` 支持将多段 sparse 镜像按顺序展开并合并为单个镜像，用于 Super 修复流程

## 签名摘要链

1. 离线环节：摘要表与签名文件存在、非空、体积在合理上限内，本地计算 SHA-256
2. 设备环节：摘要表下发、verify ping、签名 Blob 下发、设备返回 ACK；该环节依赖设备侧公钥验签与响应，不在离线测试断言范围内
