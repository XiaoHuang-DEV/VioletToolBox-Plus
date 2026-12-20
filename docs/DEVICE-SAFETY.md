# 设备写入安全

适用于 Fastboot、TWRP、ADB、EDL 9008、欧加/小米整包、Super 修复、GPT 与备份恢复
设备写入受机型、固件与连接状态影响；仓库测试覆盖代码门禁，设备侧结果以实际执行为准

## 硬规则

- 关键分区写/擦一律拒绝，包含 super、system、vendor、product、GPT、abl、xbl、tz、hyp、bootloader、modem、vbmeta、dtbo、bootctrl 等；未知分区同样拒绝
- `persist`、`sns`、`secdata` 擦除一律拒绝；写入只允许在 `FLASH-BOOT` 确认下执行
- `boot`、`recovery`、`init_boot`、`vendor_boot` 写入需要 `FLASH-BOOT`；擦除拒绝
- `userdata`、`metadata`、`frp`、`cache`、`misc` 写入拒绝；擦除需要确认，确认词按入口区分：TWRP 用分区名，通用 EDL / Fastboot / 可视刷写用 `ERASE`，EDL 恢复出厂设置用 `RESET`，EDL 刷后格式化用 `FLASH-BOOT+ERASE`
- `misc` 受控例外：仅 `edl.rebootToRecovery` / `edl.rebootToFastbootd` 生成的固定 2048 字节预置镜像（boot-recovery / boot-fastboot）可写入，确认词 `MISC-REBOOT`，写前 dd 备份并校验大小、写后回读比对、失败自动回滚；回读拉取失败同样回滚，不按「写入成功」返回；通用 `edl.flashSelected` 与 TWRP 用户镜像写 `misc` 仍拒绝
- `frp` 擦除另提供强开 OEM 入口 `edl.forceOem`，确认词 `CONFIRM-UNLOCK`；该入口不改变通用擦除入口的守卫与确认词规则
- LUN 格式化拒绝 LUN0；非 0 LUN 只有在条目全部属于数据/状态类时才放行；空表或读表失败拒绝
- GPT 写入前校验候选主/备 GPT 的 CRC、disk GUID、条目逐项与活表一致、头/条目落点与远端边界；任一不符拒绝
- 整包刷写跳过 never-write 分区；容量表为空时引导/系统分区拒绝，仅纯用户数据分区在日志写明范围后放行
- 欧加整包含 boot/init_boot/vendor_boot/dtbo/vbmeta/vbmeta_system/vbmeta_vendor/super，或 abl/xbl/tz/bootloader 等引导类时 `expectedProduct` 必填，刷前与 `getvar product` 比对；仅纯用户数据分区包可豁免
- 欧加 EDL 进入 Firehose 必须同时提供编程器（devprg/melf）、摘要（digest）与签名（sig）三个文件，缺一拒绝；发送顺序为 programmer → digest → verify → sig → sha256init → configure
- 编程器（loader）可取自本地文件、随应用提供的 loader 或云端目录（`violettool.top/firehose/`，含 `oneplus` 兜底目录）；云端包下载缓存后回填 devprg/digest/sig，服务端不可达或缺凭据时如实报错，不伪造成功
- 小米整包 `expectedProduct` 必填，`getvar unlocked` 必须为 `unlocked: yes`，anti index 低于设备拒绝；包内无 anti 元数据时只有 `SKIP-ARB-CHECK` 强确认可放行
- EDL 整包含引导分区时必须有机型锚点；设备 build.prop 不可读时用显式 `expectedProduct`，按人工担责路径记录；通用包无项目号也必须显式声明
- TWRP `dd` 开始后屏蔽取消，`sync` 完成后取消才生效；取消不会造成半写
- 破坏性操作必须确认；EDL、Fastboot、TWRP 传确认词，`repair.run` 走界面交互确认
- 带确认词的路径由程序入口 `RequireConfirm` 再校验一次
- 设备侧文件新建确认词为 `ADB-TRANSFER`，删除为 `FS-DELETE`；新建只挡只读系统分区（`/system`、`/vendor`、`/product`、`/odm`、`/boot`、`/proc`、`/sys`、`/sbin`、`/etc` 等），`/data/adb` 等可写目录放开；删除仍比对严格受保护路径表（`/`、`/system`、`/data/adb`、`/proc`、`/sys` 等），目录删除必须显式传 `recursive`
- `fs.create` / `fs.delete` 统一进入 `DeviceOperationGate`，获取超时（15 秒）即明确报「有其它设备操作在进行」；删除先用 `stat -c %f` 探存在与类型，`stat` 不支持 `-c` 的设备（部分 toybox）回退 `ls -ld`（退出码判存在、首字符 `d` 判目录），两条探测都拿不到结论时报错而不是当成「不存在」；删除后同样回读，仍在报「删除后目标仍存在」，探测失败报「删除结果无法确认」

## TWRP 与断电

TWRP 写入/擦除的 preflight 可取消；进入 `dd` 后不可取消，随后执行 `sync`
断电、进程被杀、系统崩溃不在代码可控范围，仍可能半写；恢复方式是重刷整个分区或整包

## 整包与 patch XML

EDL 的 `patch*.xml` 仍由 `fh_loader` 直接执行，未做逐条语义校验
`fh_loader.exe` 与 `QSaharaServer.exe` 为高通专有工具，本发布包不随附，需自行放入 `Tools` 目录；缺件时程序报中文提示并停止，不会降级成其它写入路径
只使用原厂包，不要手改 patch XML，不要用 `skipPatch` 绕过 patch 阶段
错误机型或错误 patch 可能改写 GPT/引导区，导致无法开机

## 残余风险

- `patch*.xml` 直发，未做字节级落点校验
- 通用 `cmd.exec` 的 fastboot 写入受白名单、确认词、镜像与容量校验约束，设备侧解锁态与防回滚仍依赖固件语义
- 备份镜像无哈希清单，恢复前无 CRC，多分区恢复非原子
- EDL 写 GPT、TWRP dd/sync、多分区恢复在断电或进程被杀时无持久事务
- 欧加无可靠 ARB 暴露面，只有机型绑定与 `OUGA-FLASH` 确认，未防 ARB
- TWRP 看门狗按操作类型取基线预算（备份 15 分钟、写入 12 分钟、擦除 15 分钟），按镜像容量每 MB 上浮 1 秒，下限 10 分钟、上限 20 分钟
- `basic.readPartition` 与 `basic.backupGpt` 以 `basic.done`（`subOperation` 区分）终结，`log`/`progress` 只作过程反馈

## 高风险回归项

- EDL GPT 写入、槽位切换、断电恢复
- 欧加整包机型不匹配拒绝、正确机型通过
- 小米整包 unlocked/anti 与实际机型差异
- TWRP 写入/擦除中途取消后的分区完整性
- persist/sns/secdata 擦除拒绝
- LUN0 格式化拒绝
