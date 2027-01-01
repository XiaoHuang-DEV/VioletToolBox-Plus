# 刷机场景完整调用序列

以下示例展示 `violet-toolbox` MCP 工具的典型调用参数，路径、序列号、端口、机型代号和分区几何字段必须替换为当前设备的真实值；每一节最后都要按 [confirm-words.md](confirm-words.md) 第 4 节轮询 `violet_get_events` 直到匹配的完成事件

通用轮询示例：

```json
// 1) 发起后拿到的受理结果（示例）
{"ok": true, "operationId": 42}

// 2) 轮询事件
// 工具：violet_get_events
{"afterSeq": 0}

// 3) 返回示例（下一次把 afterSeq 设为 13）
{
  "events": [
    {"seq": 12, "method": "log", "args": {"channel": "vf", "level": "info", "message": "..."}},
    {"seq": 13, "method": "vf.done", "args": {"ok": true, "operationId": 42, "operation": "vf", "subOperation": "write", "epoch": "2026-12-19T00:00:00.0000000Z", "outputDir": null, "files": [], "xmlFiles": []}}
  ],
  "lastSeq": 13,
  "hasMore": false
}
```

## 1. 通用设备识别

```json
// device_list -> { adb: [...], fastboot: [...] }
{}

// device_status -> 当前 ADB 设备状态（机型、序列号、解锁状态等）
{}

// vf_detect -> 可视刷写模式与设备标识
{}
// 返回示例：{ok:true, mode:"fastboot", serial:"ABC123", product:"...", model:"", slot:"a", unlocked:"unlocked", message:"..."}
```

## 2. 高通 EDL 选定分区刷写

```json
// 步骤 1：检测 9008 端口
// 工具：edl_detect
{}
// 返回：{ "port": "COM3", "error": null }

// 步骤 1b（可选）：建立 Firehose 会话
// 工具：edl_enter_firehose
{
  "port": "COM3",
  "devprg": "D:\\edl\\prog_firehose_ddr.elf",
  "digest": "D:\\edl\\digest.bin",
  "sig": "D:\\edl\\sig.bin",
  "storage": "ufs"
}

// 步骤 2：读取实时分区表（返回行中的 lun/start/end/size 均为字符串）
// 工具：edl_read_partition_table
{"port": "COM3", "storage": "ufs"}

// 步骤 2b（可选）：解析 rawprogram XML 得到分区行
// 工具：edl_parse_xml
{"paths": ["D:\\firmware\\images\\rawprogram0.xml", "D:\\firmware\\images\\rawprogram1.xml"]}

// 步骤 3：只读预检（不访问设备、不写文件）
// 工具：edl_flash_preflight
{
  "port": "COM3",
  "partitions": [
    {"name": "boot", "lun": "4", "start": "123456", "end": "188415", "size": "66519040", "file": "boot.img"}
  ],
  "imagesPath": "D:\\firmware\\images",
  "storage": "ufs",
  "options": {"protectLun5": true, "formatDataAfter": false, "autoReboot": false},
  "confirm": "FLASH-BOOT"
}
// 检查返回：ready 必须为 true 且 errors 为空数组（preflight 不接收 expectedProduct）

// 步骤 4：用户明确确认后刷入
// 工具：edl_flash_partitions
{
  "port": "COM3",
  "partitions": [
    {"name": "boot", "lun": "4", "start": "123456", "end": "188415", "size": "66519040", "file": "boot.img"}
  ],
  "imagesPath": "D:\\firmware\\images",
  "expectedProduct": "你的机型项目代号",
  "storage": "ufs",
  "options": {"protectLun5": true, "formatDataAfter": false, "autoReboot": false},
  "confirm": "FLASH-BOOT"
}
// 返回 {ok:true, operationId:...}，轮询 edl.done
```

刷后格式化时把 `options.formatDataAfter` 设为 `true`，`confirm` 改为 `FLASH-BOOT+ERASE`（预检与刷写保持一致）；执行前还会检查 `userdata`/`metadata`/`frp` 的擦除守卫

```json
// 擦除选定可擦分区（必须用户确认）
// 工具：edl_erase_partitions
{
  "port": "COM3",
  "partitions": [
    {"name": "cache", "lun": "0", "start": "100", "end": "200", "size": "51200"}
  ],
  "storage": "ufs",
  "confirm": "ERASE"
}

// 备份选定分区
// 工具：edl_backup_partitions
{
  "port": "COM3",
  "partitions": [
    {"name": "boot", "lun": "4", "start": "123456", "end": "188415", "size": "66519040"}
  ],
  "destDir": "D:\\backup\\edl",
  "exportXml": true,
  "storage": "ufs"
}

// 备份 GPT
// 工具：edl_backup_gpt
{"port": "COM3", "destDir": "D:\\backup\\edl-gpt", "storage": "ufs"}

// 停止当前 EDL 任务；取消后仍轮询 edl.done
// 工具：edl_stop
{}
```

## 3. 高通 EDL 整包刷写

```json
// 工具：edl_flash_rom
{
  "devprg": "D:\\firmware\\prog_firehose_ddr.elf",
  "digest": "D:\\firmware\\digest.bin",
  "sig": "D:\\firmware\\sig.bin",
  "port": "COM3",
  "partitions": [
    {"name": "boot", "lun": "4", "start": "123456", "end": "188415", "size": "66519040", "file": "boot.img"},
    {"name": "vendor_boot", "lun": "4", "start": "188416", "end": "253375", "size": "66519040", "file": "vendor_boot.img"}
  ],
  "xmls": ["D:\\firmware\\images\\rawprogram0.xml"],
  "imagesPath": "D:\\firmware\\images",
  "expectedProduct": "你的机型项目代号",
  "protectLun5": true,
  "skipPatch": false,
  "autoReboot": false,
  "confirm": "FLASH-ROM"
}
// 返回 {ok:true, operationId:...}，轮询 edl.done
```

## 4. 欧加/OPPO 线刷

```json
// 步骤 1：发现 ADB 设备（线刷阶段需要设备进入 Fastboot）
// 工具：ouga_detect
{}

// 步骤 2：加载线刷镜像目录，记录返回的 partitions（[{name,file,size,selected}]）
// 工具：ouga_load_image_folder
{"dir": "D:\\firmware\\ouga\\images"}

// 售后包：加载含 payload.bin 的目录（或先 ouga_unpack_payload / ouga_extract_partition）
// 工具：ouga_load_aftersales_folder
{"dir": "D:\\firmware\\ouga_aftersales"}

// 步骤 3：只读 ARB 检查（设备需 ADB root）
// 工具：ouga_arb_check
{"mode": "device"}

// 步骤 4：整包线刷（必须用户明确确认；partitions 文件必须在 dir 内）
// 工具：ouga_flash_start
{
  "mode": "Normal",
  "dir": "D:\\firmware\\ouga\\images",
  "partitions": [
    {"name": "boot", "file": "D:\\firmware\\ouga\\images\\boot.img"},
    {"name": "vbmeta", "file": "D:\\firmware\\ouga\\images\\vbmeta.img"}
  ],
  "expectedProduct": "你的机型代号",
  "clearData": false,
  "autoReboot": false,
  "partitionTableValidation": true,
  "confirm": "OUGA-FLASH"
}
// 返回 {ok:true, operationId:...}，轮询 ouga.done

// A/B 模式指定目标活动槽（a 或 b）
// 工具：ouga_flash_start
{
  "mode": "Ab",
  "abTargetSlot": "a",
  "dir": "D:\\firmware\\ouga\\images",
  "partitions": [{"name": "boot", "file": "D:\\firmware\\ouga\\images\\boot.img"}],
  "expectedProduct": "你的机型代号",
  "confirm": "OUGA-FLASH"
}

// 售后三态：用 aftersalesMode 表达，避免同时传旧布尔开关
// 工具：ouga_flash_start
{
  "mode": "Normal",
  "aftersalesMode": "fbd",
  "dir": "D:\\firmware\\ouga_aftersales\\images",
  "partitions": [{"name": "boot", "file": "D:\\firmware\\ouga_aftersales\\images\\boot.img"}],
  "expectedProduct": "你的机型代号",
  "confirm": "OUGA-FLASH"
}

// 取消当前欧加任务
// 工具：ouga_cancel
{}
```

欧加模式说明：`Normal` 保持当前槽位按序刷写；`Ab` 双槽写入，必须用 `abTargetSlot` 指定刷完后的活动槽；`Force` 强制线刷修复 Super（删除并重建 super 逻辑分区）；`PureFastbootd` 仅限 FastbootD 可刷分区且不支持 MTK；含引导/系统分区的包必须传 `expectedProduct`，仅纯用户数据分区包（userdata/metadata/cache 等）可省略

## 5. 小米官方线刷

```json
// 前置：设备在 fastboot 且已解锁；从 getvar product 取得机型代号
// 工具：basic_xiaomi_flash（保留数据）
{
  "dir": "D:\\firmware\\xiaomi\\casablanca_images",
  "expectedProduct": "casablanca",
  "clearData": false,
  "lockBl": false,
  "confirm": "XIAOMI-FLASH"
}

// 清数据 + 回锁（必须用户明确确认这两项）
// 工具：basic_xiaomi_flash
{
  "dir": "D:\\firmware\\xiaomi\\casablanca_images",
  "expectedProduct": "casablanca",
  "clearData": true,
  "lockBl": true,
  "confirm": "XIAOMI-FLASH+WIPE-DATA+BL-LOCK"
}
// 轮询 basic.done，匹配 args.subOperation == "xiaomi-flash"

// 停止基础/TWRP/小米任务
// 工具：basic_stop
{}
```

## 6. 可视刷写（vf_*）

```json
// 6.1 识别模式与设备
// 工具：vf_detect
{}

// 6.2 读取分区表（mode 可选 auto/adb/fastboot；auto 会先探测）
// 工具：vf_read_table
{"mode": "fastboot"}
// 返回：{ok, mode, serial, product, partitions:[{name,lun,firstLba,lastLba,sizeBytes,sectorSize,size,start,end,writable,erasable,blockName,file}]}

// 6.3 回读选定分区（geometry 必须原样取自 vf_read_table）
// 工具：vf_read_partitions
{
  "destDir": "D:\\backup\\vf",
  "extension": "img",
  "exportXml": true,
  "serial": "你的设备序列号",
  "partitions": [
    {"name": "boot", "lun": 4, "firstLba": 123456, "lastLba": 188415, "sizeBytes": 66519040, "sectorSize": 4096}
  ]
}
// 返回 {ok:true, operationId:...}，轮询 vf.done（subOperation: "read"），files/xmlFiles 在 done 事件中

// 6.4 备份 GPT（输出到 destDir 下的 GPT_Backup_<时间戳>/）
// 工具：vf_backup_gpt
{"destDir": "D:\\backup\\vf-gpt", "exportXml": true, "serial": "你的设备序列号"}

// 6.5 批量备份（不传 partitions 时备份全表、跳过 userdata；includeFingerprint 默认 true）
// 工具：vf_backup_batch
{
  "destDir": "D:\\backup\\vf-all",
  "extension": "img",
  "exportXml": true,
  "includeFingerprint": true,
  "serial": "你的设备序列号"
}

// 6.6 写入选定分区（用户明确确认；mode 不能用 auto）
// 工具：vf_write_selected
{
  "mode": "fastboot",
  "serial": "你的设备序列号",
  "reboot": false,
  "confirm": "FLASH-BOOT",
  "partitions": [
    {
      "name": "boot",
      "file": "D:\\firmware\\images\\boot.img",
      "lun": 4,
      "firstLba": 123456,
      "lastLba": 188415,
      "sizeBytes": 66519040,
      "sectorSize": 4096
    }
  ]
}
// 返回 {ok:true, operationId:...}，轮询 vf.done（subOperation: "write"）

// 6.7 擦除选定分区（用户明确确认；mode 不能用 auto）
// 工具：vf_erase_selected
{
  "mode": "fastboot",
  "serial": "你的设备序列号",
  "confirm": "ERASE",
  "partitions": [
    {"name": "cache", "lun": 0, "firstLba": 100, "lastLba": 200, "sizeBytes": 51200, "sectorSize": 4096}
  ]
}

// 6.8 停止当前可视刷写长任务
// 工具：vf_stop
{}
```

### 小米脚本解析与回放

```json
// 只读解析 .bat/.cmd，返回 steps[]（index 为回放时要传的编号）
// 工具：vf_parse_script
{"file": "D:\\firmware\\xiaomi\\flash_all.bat", "slotA": true}
// 返回：{ok, steps:[{index,line,action,partition,image,imageMissing,validName,blocked,reason,crcList,raw}], hasSetActiveA, hasOemLock, imagesDir}

// 受控回放选定步骤（用户明确确认；file 只接受 .bat/.cmd）
// 工具：vf_replay_script
{
  "file": "D:\\firmware\\xiaomi\\flash_all.bat",
  "slotA": true,
  "serial": "你的设备序列号",
  "selected": [0, 1, 5],
  "skipCrc": false,
  "wipeData": false,
  "lockBl": false,
  "switchSlotA": false,
  "autoReboot": true,
  "confirm": "FLASH-BOOT+SWITCH-SLOT"
}
// confirm 规则见 confirm-words.md：按所选步骤动作（flash/erase/set_active）与 wipeData/lockBl/switchSlotA 计算
// 返回 {ok:true, operationId:...}，轮询 vf.done（subOperation: "script-replay"）
```

脚本回放前置检查：

- 不要选择 `blocked: true` 或 `imageMissing: true` 的步骤；`selected` 使用 `steps[].index`，不是脚本行号
- `skipCrc: true` 时不能勾选 `crcList: true` 的步骤，否则会被拒绝
- 回放只支持 Fastboot；脚本目录的 `images/`（若存在）或脚本同目录用于解析镜像路径，路径越界会被拒绝
- 脚本中未登记的 `action` 不会执行，`hasSetActiveA`/`hasOemLock` 可辅助判断脚本是否包含槽位切换/回锁意图，必须据此决定 `confirm` 令牌与用户确认

## 7. TWRP 分区操作

```json
// 读取分区名列表
// 工具：twrp_read_table
{}

// 回读分区
// 工具：twrp_backup_partition
{"partition": "boot", "destDir": "D:\\backup\\twrp"}

// 写入分区（关键分区被拒绝；用户确认后传 FLASH-BOOT）
// 工具：twrp_write_partition
{
  "partition": "boot",
  "file": "D:\\firmware\\images\\boot.img",
  "confirm": "FLASH-BOOT"
}

// 擦除分区（confirm 必须是分区名本身；关键/引导分区被拒绝）
// 工具：twrp_erase_partition
{"partition": "cache", "confirm": "cache"}
// 以上长任务轮询 twrp.done；取消用 basic_stop
```

## 8. 固件获取、解包与只读核对

```json
// 查询固件目录
// 工具：rom_list_series
{"packageType": "full", "brand": "oneplus"}

// 工具：rom_list_devices
{"packageType": "full", "brand": "oneplus", "series": "数字系列"}

// 工具：rom_list_versions
{"packageType": "full", "brand": "oneplus", "series": "数字系列", "device": "一加 13"}

// 工具：rom_get_download_link
{"packageType": "full", "brand": "oneplus", "series": "数字系列", "device": "一加 13", "version": "版本号"}

// 下载（sha256 必填；完成后轮询 download.exited 与 download.verified）
// 工具：download_start
{
  "url": "https://example.com/firmware.zip",
  "outputDir": "D:\\firmware",
  "split": 4,
  "headers": ["Referer: https://example.com/"],
  "sha256": "64位十六进制SHA256"
}

// 本地 ROM 解包/加载
// 工具：vf_load_rom_folder
{"dir": "D:\\firmware\\unpacked-rom"}

// 工具：vf_load_rom_file（.ofp 或 .ops，长任务）
{"file": "D:\\firmware\\package.ofp"}

// 工具：payload_parse
{"input": "D:\\firmware\\payload.bin"}

// 工具：payload_extract（长任务，完成事件 payload.done）
{
  "input": "D:\\firmware\\payload.bin",
  "outDir": "D:\\firmware\\extracted",
  "names": ["boot", "init_boot"]
}

// 工具：edl_ocdt_analyze
{"input": "D:\\firmware\\ocdt.img"}

// 工具：avb_analyze
{"input": "D:\\firmware\\vbmeta.img"}
```

## 9. Super 修复与只读 Root/补丁规划

```json
// 只读规划（不修改设备）
// 工具：patch_schemes
{}

// 工具：patch_plan_offline
{
  "sourceImage": "D:\\firmware\\boot.img",
  "scheme": "KernelSU LKM",
  "kmi": "android14-6.1"
}

// 工具：patch_auto_root_probe
{}

// 工具：root_detect_manager
{}

// Super 修复流程：先查目录并让设备进入 fastboot
// 工具：repair_list_series
{"brand": "oneplus"}

// 工具：repair_list_devices
{"brand": "oneplus", "series": "数字系列"}

// 启动修复（长任务，可能抛出 repair.confirm 事件）
// 工具：repair_run
{
  "brand": "oneplus",
  "series": "数字系列",
  "device": "一加 13",
  "outDir": "D:\\repair\\super"
}
// 轮询事件；收到 repair.confirm 时把 message 告知用户，
// 用户同意才调用 repair_confirm {requestId, allow:true}，否则 allow:false，然后等待 repair.done

// 工具：repair_stop
{}
```

## 10. 模块与文件传输（刷机后常用）

```json
// 安装模块前先探测 ROOT 管理器
// 工具：root_detect_manager
{}

// 工具：module_install
{
  "files": ["D:\\modules\\example.zip"],
  "manager": "KernelSU/SukiSU Ultra",
  "confirm": "MODULE-INSTALL"
}
// 长任务轮询 module.done

// 推送文件到设备
// 工具：transfer_push
{
  "local": "D:\\backup\\boot.img",
  "remote": "/sdcard/Download/boot.img",
  "confirm": "ADB-TRANSFER"
}
// 长任务轮询 transfer.done
```

完整参数（包括本文件未展开的查询、文件管理、应用管理、投屏、降级助手、隐藏 ROOT 等工具）见 [tools.md](tools.md)

## 11. 设备管理、应用管理与投屏控制

```json
// 多设备环境选定后续操作设备（空字符串清除选择）
// 工具：device_select
{"serial": "12345678"}

// 多台 Fastboot 设备时指定 fastboot 设备池中的一台
// 工具：device_select
{"serial": "12345678", "transport": "fastboot"}

// 切换 Fastboot 活动槽位（需用户确认）
// 工具：device_switch_slot
{"confirm": "SWITCH-SLOT"}

// 额外重启：sideload 无需确认词；oem-edl 用 OEM-EDL；poweroff 用 POWEROFF
// 工具：device_extra_reboot
{"mode": "oem-edl", "confirm": "OEM-EDL"}

// USB 转无线调试
// 工具：device_wireless_connect
{"endpoint": "192.168.1.20:5555"}

// 应用管理（均需对应确认词，同步返回批量结果）
// 工具：app_freeze
{"packages": ["com.example.bloat"], "confirm": "APP-FREEZE"}

// 工具：app_clear_data
{"packages": ["com.example.bloat"], "confirm": "APP-CLEAR-DATA"}

// 工具：app_install_apks
{"files": ["D:\\apks\\app.apk"], "confirm": "INSTALL-ROOT"}

// 工具：app_freeze_miui_updater
{"confirm": "MIUI-UPDATER-FREEZE"}

// 投屏虚拟导航键（3 主页 / 4 返回 / 187 多任务）
// 工具：mirror_key_event
{"keycode": 4}

// 自动重连 / 自动投屏开关；params 字段同 mirror_start
// 工具：mirror_auto_reconnect
{"enabled": true}
```

## 12. 独立包工具、离线修补与 AVB 重签

```json
// 解包 OFP / OPS 固件包（本地文件操作）
// 工具：tools_ofp_extract
{"file": "D:\\rom\\package.ofp", "outputDir": "D:\\rom\\out"}

// 合并散包 super 与 OFP 分段 super
// 工具：tools_super_merge
{"imagesDir": "D:\\rom\\images"}

// 工具：tools_ofp_super_merge
{"directory": "D:\\rom\\segments", "output": "D:\\rom\\super.img"}

// 生成 fastboot flash.bat 脚本（不执行刷写）
// 工具：tools_flash_script
{
  "outputDir": "D:\\rom\\script",
  "setActiveSlot": "a",
  "partitions": [{"name": "boot", "file": "D:\\rom\\images\\boot.img"}]
}

// 离线修补本地 boot/init_boot（不写设备），轮询 patch.done
// 工具：patch_offline_run
{"sourceImage": "D:\\boot.img", "scheme": "KernelSU LKM", "kmi": "android14-6.1"}

// 自动 ROOT（仅 OnePlus，需确认），轮询 patch.done
// 工具：patch_auto_root_run
{"scheme": "Alpha", "confirm": "AUTOROOT"}

// 刷入修补后的 boot/init_boot（需确认），轮询 patch.done
// 工具：patch_flash_patched_image
{"patchedImage": "D:\\patched_boot.img", "partition": "boot", "confirm": "FLASH-BOOT"}

// 制作 GKI 内核镜像（本地文件操作）
// 工具：patch_gki_build
{"bootImage": "D:\\boot.img", "outputDir": "D:\\out"}

// 离线重签 AVB 镜像（本地文件操作，需确认），轮询 avb.done
// 工具：avb_sign
{
  "mode": "nonChained",
  "images": {"vbmeta": "D:\\vbmeta.img", "boot": "D:\\boot.img"},
  "confirm": "AVB-SIGN"
}

// 从云端固件包提取单个分区镜像，轮询 romExtract.done，可 rom_extract_cancel 取消
// 工具：rom_extract_partition
{
  "packageType": "full",
  "brand": "oneplus",
  "series": "数字系列",
  "device": "一加 13",
  "version": "PJD110_15.0.0.301",
  "partition": "boot",
  "saveDir": "D:\\rom\\extract"
}
```

完整的确认词组合、完成事件与取消工具见 [confirm-words.md](confirm-words.md)，逐工具参数见 [tools.md](tools.md)
