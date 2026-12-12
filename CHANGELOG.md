# 变更日志

> 格式遵循 Keep a Changelog 1.1.0，版本号遵循 Semantic Versioning 2.0.0。

## 4.0.0（2026-12-13）

自 v3.3.1 起的全部变化。3.3.2 曾打包装载但因界面残留内部信息撤下，未对外发布，其内容并入本版。发布物见 GitHub 发行页 v4.0.0。

4.0.0 是 3.3.x 线的收口基线：界面不再暴露内部实现细节，对外口径与随包边界一并固定下来。

### 新增

- ROM 专区「修复网络」：把所有已连接物理网卡的 DNS 改为 223.5.5.5 与 1.1.1.1，清空解析缓存后逐台解析 violettool.top 验证；需要管理员授权，VPN 与虚拟网卡不动，授权窗口 3 分钟无响应即停止等待
- 投屏页「截屏」：抓取当前画面保存到「图片\VioletToolBox」，设备侧临时文件与拉取中断都能收尾
- EDL 未指定编程器时从解压后的引导包内定位：优先 sahara 清单，其次按已知镜像集合成清单，最后回落原始 firehose；欧加包同时配对摘要与签名文件
- 多设备接入：主页选中某台设备后，文件浏览、应用管理、备份、传输等 adb 操作按该设备串号下发；只有一台时行为不变，多台未选中会提示先选设备
- 网络修复与截屏注册为 MCP 工具，网络修复保留 NETWORK-REPAIR 确认词
- 随包组件缺失统一提示「安装可能不完整，请重新安装」，不再逐项点名工具

### 改进

- 界面不再回显执行的 adb / fastboot 命令，成功时的原始工具输出不进日志，日志改为描述操作本身
- 投屏页移除命令预览面板；MCP 页与关于页只保留接入所需信息，不再展示工具清单细节与归档链接
- ROM 下载源说明不再写接口地址与解析链路，只描述可用来源与失败后的处理
- 错误提示统一脱敏：本机绝对路径替换为「当前用户 / 该路径」，可执行文件名替换为「所需组件」，不再出现裸 `*.exe`
- 拒绝覆盖类报错只带文件名，不带完整路径
- 应用管理、恢复出厂、卸载等确认框去掉 pm 命令原文，只保留操作后果与确认词
- 失败提示里的 `exit N` 统一改为「代码 N」；传输、备份联系人、投屏说明里的命令写法改为功能描述
- 下载器标签统一为「官方下载器 / 备用下载器」，与随包边界一致

### 修复

- 命令失败时保留脱敏后的工具报错（掩掉路径与文件名，保留失败原因），不再只剩退出码
- 启动异常弹窗、开启无线调试报错、EDL 装载器日志、脱机修补缺件清单不再打印本机绝对路径与可执行文件名；原始文本只写入 crash.log 与会话日志
- 桥接层输出的异常消息统一过脱敏，避免绕过前端处理直接上屏
- 合并界面文案改造时丢失的错误措辞补齐
- 脱机修补 Alpha 方案缺件提示不再点名具体工具，改为「所需组件未随本次发布提供」
- 恢复网络与截屏在 MCP 侧的参数契约，补上工具计数与确认字段描述

### 工程

- 新增桥接脱敏回归测试 8 项，覆盖用户目录、盘符路径、UNC、可执行文件名、堆栈帧与多行合并
- 版本基线切到 4.0.0，安装包名称、文件版本与产品版本由 `installer/VioletToolBox.iss` 统一生成
- 打包文档、路线图与验收清单的版本指代同步到 4.x；公开导出的缺口描述按实际代码改正

### 并行清查（47 处）

后端 22 处

- 18 个无参设备操作闸改为带 15 秒超时、可取消的获取方式，异常路径也能释放
- Super 合并校验返回值并按输出目录落盘；ROM 提取、分区回读、GPT 备份、截图镜像在回报成功前校验产物存在且非空
- 归档条目名加白名单，`su -c` 路径加引号
- OFP / OPS 缺少长度字段时回退扇区长度，长度非正直接报错，不再产出 0 字节文件
- AVB 重建改走工作副本加原子替换；GPT 切槽拒绝两槽 type GUID 不一致
- erofs 解压失败不再把压缩字节当内容；lp metadata extent 越界改为报错
- Sahara 清单拒绝会破坏命令行的路径；魅族 302 跳转拒绝非 http(s)
- 删除保护表补齐 7 个只读分区；降级助手释放套接字，远端判重改用精确大小比对

前端 25 处

- 基本刷入看门狗从 5 分钟改为 20 分钟并按日志续期，避免健康线刷被误判超时
- ROM 取消自身失败时释放闸门；传输失败详情进入面板
- 可视刷写取消不再重复写日志，新任务清理完成回执残留
- 投屏、修复、备份、下载的静默失败与未脱敏错误补齐
- 基本刷入页删除 9 处原始命令副标题，执行实参与逻辑未改
- zh / en 12 个键去掉「后端」「契约错误」等术语，键名与双语键集合不变

### 收口补修（四项待定项）

- 脱机修补与全自动 ROOT 的回执按实际产物判定：修补镜像未生成或校验不过、刷写链未执行时回报失败并给出原因，不再一律回报成功
- 修复 FastbootD 改为机型代号必填，写入前与设备 `getvar product` 比对，不一致直接拒绝
- 修复 FastbootD 每次写入前重读设备列表，出现第二台设备或目标串号消失即停止，避免中途换机导致写错机器
- 传输页新增「取消传输」：中断进行中的推送或拉取，终态事件仍由任务自身回报，取消回执与完成回执不会互相覆盖
- 魅族固件入口的跳转只接受 http/https 且落在 flyme.com 或 meizu.com 域名的目标；本地解析服务返回的地址拒绝内网与回环地址
- 来源校验不通过的候选链接不再交给下载器，链接面板直接略过，分区提取报「下载链接未通过来源校验」
- 新增重定向准入回归测试 8 项，后端测试总数 1358

### 已知限制

- GKI 制作仍无入口；缺少 magiskboot.exe 时 Alpha 脱机修补无法完成
- 全自动投屏未提供，现为手动启动加断线自动重连；上游同样没有自动启动入口
- fastboot 侧仍只允许单台设备连接
- 后端日志与异常文本仍为中文，不随界面语言切换
- 安装包未签名，首次运行会触发 SmartScreen 提示

## 3.3.1（2026-12-12）

### 新增

- 主页设备状态增加「系统安全 / SELinux」指标，状态区由 3 列扩展为 4 列
- 文件传输页在首次连接与重连后自动加载当前目录，空态区分「设备未连接」与「目录为空」，缩略图按可视区域懒加载并限制并发
- 界面文案改为集中式中英字典管理，页面按本地语言偏好取文案（缺省中文），已迁移脱机修补、ROOT 修补、AVB 工具、降级助手、文件传输、Payload、模块专区、备份助手等页面，后续页面沿用同一字典

### 修复

#### 窗口与界面

- 修复窗口外边框在圆角裁剪下缺失、边缘显示不完整的问题
- 窗口保留 1px 可见边框，WebView2 内容同步内缩 1px，子窗口圆角半径随外层减 1，避免原生区域裁剪吃掉边框
- 通用与欧加 EDL 的分区表移至右栏主位，Firehose 配置固定左栏，分区表获得完整可用高度
- OCDT 工具降为底部次要区并默认折叠，展开后保留离线分析与生成能力，不再与分区表争夺主操作区
- EDL 扩展功能与开始刷入收进右栏，日志固定在页面底部，减少次要工具对主流程的挤压
- 通用与欧加 EDL 的流程规则分开展示：欧加保留 devprg、摘要、签名三件套强制校验，通用允许摘要可选并保留 GPT、槽位、版本信息入口
- 通用与欧加 EDL 的页面职责与流程配置分开维护，底层分区读写、备份、擦除与日志能力共用，差异集中在 Firehose 配置、签名要求与扩展工具
- 修复欧加线刷、可视刷写和基本刷入的分区表复选框没有可点击控件、无法逐分区勾选的问题，恢复单选、多选与全选
- 修复可视刷写的小米脚本回放步骤同样无法勾选的问题，步骤选择恢复可用
- 脱机修补、ROOT 修补、AVB 工具、降级助手、ROM 专区、文件传输、Payload、可视刷写八页的长任务统一接入超时看门狗：进度事件重置预算，完成回执释放界面，超时后复位按钮并提示「状态未知，请确认设备」
- ROOT 修补的完成回执改为按操作与子任务匹配，陈旧回执不再把新任务的三个忙碌状态一起清掉
- 可视刷写进入 Firehose 不再跟随两小时的挂起预算假死，调用与超时判定竞速，超时后界面恢复可操作
- Payload、ROM 专区的取消在请求被接受时即释放界面，不再等待可能永不到达的完成事件

#### 刷写安全

- 欧加整包机型绑定由 bootloader 链扩展至 boot、init_boot、vendor_boot、dtbo、vbmeta、vbmeta_system、vbmeta_vendor、recovery、super、lk、preloader、modem，仅纯用户数据分区包豁免
- FBD 修复的分区清单对齐上游：Qualcomm 覆盖 boot、dtbo、init_boot、modem、recovery、vbmeta、vbmeta_system、vbmeta_vendor、vendor_boot，MediaTek 覆盖 boot、dtbo、init_boot、lk、vbmeta、vbmeta_system、vbmeta_vendor、vendor_boot，移除不属于该流程的 super
- FBD 写入前读取设备实时分区表，逐项解析目标槽位；无槽分区只写一次，有槽分区必须同时存在双槽，分区表为空或没有可写目标时拒绝执行
- EDL 整包在写入新 GPT 之前校验所有选中镜像：文件必须存在、非空且不超过目标分区容量，缺失、空文件或超出容量的包不再等到 GPT 已替换后才失败
- 欧加 Normal、Force、Pure FastbootD、A/B 四种模式统一改为先写目标槽、全部成功后再切换活动槽，modem 双槽写入纳入切换前的成功条件
- TWRP 可写分区的确认词由分区名统一为 FLASH-BOOT，工具参数定义、桥接校验与前端提示保持一致
- 小米防回滚校验仅针对 bootloader 链分区，仅含 boot、super 的包不再被要求提供 anti 元数据，跨机型 boot、super 仍由欧加机型绑定门禁覆盖
- EDL 切换 ROM 或 rawprogram XML 时先清空旧分区表，并把镜像目录同步到新 XML 所在目录；解析失败不再保留旧分区选择，避免旧分区列表配新镜像目录
- EDL 的 rawprogram XML 解析改为失败即报错：缺少 file/path/paths、路径不存在、XML 无法解析或没有 program 分区时均拒绝，不再静默返回空列表
- 欧加整包刷写前的解锁判定改为失败即拒绝：`getvar unlocked` 执行失败、返回空值或返回未知状态都不再放行，只有明确的 `unlocked: yes` 才允许继续，不再只拦截显式的 `unlocked: no`
- 欧加自动救砖只在刷写真正结束时上报一次结果，原先在任务入队后就回报成功，页面会在第一个分区写入前显示完成

#### 刷写链路

- root 探测顺序调整为 id、su、adb root；adbd 已 root 时直接放行，adb root 仅在 restarting adbd 时等待 2 秒，随后回读 id 确认，返回 0 不再视为成功
- shell 命令构建以 command -v su 判断是否包裹 su，兼容无 su 的 userdebug 与模拟器环境
- 分区读取与 GPT 备份在无 root 时于任务创建前同步失败，不再先返回成功后异步报错
- GPT 备份新增头部签名、头部校验和与分区条目校验和三重校验，校验失败时删除主备产物并终止任务，避免无 GPT 设备产生假成功
- root 身份判定由 uid=0(root) 放宽为 uid=0，与后续命令的 root 前缀判断保持一致
- EDL 槽位写入在单个 LUN 写入中断时保留回滚路径：写入异常不再直接逃逸，事务计划按保守结果拿到回滚依据，避免出现 GPT 已改、槽位未切换且无回滚的中间态
- OFP 解包日志只显示所用 keyset 的名称，不再输出派生的 AES 密钥与 IV；日志同时进入界面日志面板与会话缓冲，原先等同把解密材料暴露在界面和自动化上下文里

#### 文件与传输

- /sdcard 目录执行 rm -rf 遇 Text file busy（EBUSY）时回退为 find -delete 加 rmdir，兼容只读挂载与 FUSE 的删除限制
- 目录列表的根路径统一补齐尾斜杠，修复 /sdcard 无斜杠时 find 停在符号链接本身的问题
- 目录列表的 stat 改为批量执行，519 条目录项由约 7.35 秒降至约 0.68 秒
- 文件传输页修复首屏目录不自动加载、缩略图并发请求导致文件创建超时的问题，未知 hash 与根路由回落主页，内联 SVG favicon 消除 404

#### MCP

- MCP 服务端版本改为从随包版本文件读取，安装包、MCP 与升级检查不再各自维护版本号
- 参数过滤器补齐 anyOf 必选分支校验，`edl_parse_xml` 的 file、path、paths 三个入口至少提供一个，空参数在进入桥接前被拒绝
- 统一命令行工具与 ADB shell 的卸载说明：`adb shell pm uninstall` 是受 ADB-UNINSTALL 确认词约束的写路径，普通 adb uninstall 仍由专用入口拒绝
- 参数过滤器补齐工具参数的必填项校验，缺少必填参数时在进入桥接前拒绝，并返回明确的参数名
- 增加数值上下限、字符串长度与数组项数校验，覆盖开区间边界与空数组
- 嵌套对象的必填字段改为大小写不敏感匹配，与顶层参数规范化保持一致
- 保留未知参数剔除、类型、枚举、常量、格式表达式、数组元素校验与脱敏错误返回，修正版本与校验缺口
- 对全部注册工具的参数定义做必填项一致性校验，避免声明必填但未声明对应属性
- MCP 调用异常继续以结果层错误返回，文案经脱敏处理，不包含本机绝对路径

#### 命令行与启动

- 命令行启动由 UI 线程同步调用改为后台任务，点击标题栏终端入口不再阻塞界面
- 保留随包 CMD.bat 白名单与固定工作目录，不开放任意命令或路径
- 首页改为按需加载，首屏只解析应用壳层，当前路由脚本随后加载
- 未访问页面不加载对应脚本，降低首屏解析量与常驻内存
- 保留工具栏探测后台执行、WebView2 环境预热与按资源指纹清理缓存，减少重复启动开销

### 变更

#### 欧加线刷

- 页面重排为「选择刷写包、核对刷写分区、设置并开始」单列流程
- 全量包与售后包改为带说明的选择卡，云提取与本地镜像并列，提取方案收为下拉框
- 分区表空态提供「选择镜像文件夹 / 售后散包」入口，日志与进度合并到底部单一条
- 常规、强力、仅 FBD、A/B 通刷改为互斥单选，A/B 新增目标活动槽位选择，界面明确强力与仅 FBD 的写入槽位
- 新增「维护与修复」区，集中提供修复 FastbootD、ARB 熔断检测与 Super 真死修复入口，入口跳转至对应工具页，不嵌入刷写表单
- 槽位策略独立：常规保持当前槽，强力固定写 A 槽，仅 FBD 写当前槽对侧，A/B 使用显式目标槽
- 解包与云提取完成后按返回的镜像目录自动加载分区表

#### 全局布局

- 统一页面间距：卡片内边距为 16px，页头下边距为 16px，页面卡片栈与两栏网格为 12px
- 卡片增加最小宽度约束，主内容区限制横向溢出，欧加工具双栏在容器不足时自动堆叠
- 日志面板改为自适应高度：空态保留最小可读区域，内容超出后在面板内滚动
- 可视刷写页改为分区表全宽主区，回读与导出、刷写选项、使用说明改为三列辅助区
- 基本刷入页改为顶部对齐，避免空分区卡被拉高；可视刷写根容器与 AVB 工具容器宽度对齐其他页面
- 主页连接工具改为扁平容器，减少嵌套卡片与阴影叠加
- ROM 专区将分区直出移至右侧辅助列并改为单列字段，下载链接卡填满左栏
- AVB 工具将签名表单重排为左右两列，移除单独半行输出目录与底部大面积留白
- 备份助手、Payload、MCP Agent 的辅助侧栏补充底部说明块，分别说明备份规则、提取边界与接入步骤
- 关于页作者卡由居中竖排改为横向排列，头像、姓名、角色与简介单行呈现
- 降级助手将进度条并入日志标题行，删除底部独立进度卡
- 修正应用管理、模块专区、欧加工具、脱机修补、文件传输等页的窄列工具栏溢出与标签空格
- 统一「Agent 接入」「欧加 EDL」「通用 EDL」「AVB 工具」「ROM 专区」等导航文案
- 输入框与相邻操作按钮统一为 36px 控件高度，禁止按钮被长占位文本压缩，修复通用 EDL、欧加 EDL、欧加工具、断点续传等页面中 32px 按钮相对 36px 输入框的垂直漂移
- 主页无线调试与 Payload 包源、输出目录改为标签独立成行，输入框与按钮同轴对齐
- 基本刷入、可视刷写的底部操作栏按主操作、次操作、危险操作与停止分组，移除等宽拉伸与孤立分隔条
- 欧加工具改为等高卡片，主操作统一贴底，批处理编辑行的添加、槽位、输出目录与浏览按钮按同一基线排列

#### 开源公告

- 顶部公告增加关闭按钮，关闭状态按当前公告文本与链接的指纹写入本地存储，同一公告刷新后保持隐藏，内容变化后重新展示

#### 发布

- 安装包定义同步更新到 3.3.1，安装程序名称、文件版本与产品版本随版本号一并变更，避免装出来的包仍是上一版标识
- 安装包在构建机上直接编译产出：`dist/installer/VioletToolBox-3.3.1-x64-Setup.exe`

#### 仓库治理

- 发布门禁脚本纳入版本库：`scripts/export-public.sh` 负责导出公开库树，`scripts/check-i18n-keys.mjs` 校验字典键覆盖
- 删除已失效的 `src/App.config`，DPI 缩放由 WPF 自身处理，该配置无任何引用
- 新增 `docs/ROADMAP.md`，记录尚未完成的界面语言迁移与功能缺口

## 3.3.0（2026-12-11）

对照上游 `Smart-Paocai/VioletToolBox`（main `3ad0c31`，Release v3.7.0）的 215 项差异矩阵，本轮补齐缺失与部分覆盖项。受资源与真机条件限制未做的项目列在文末「边界」，不并入完成度。

### ROM 与刷机资源

- 售后包品牌集合放开魅族；catalog / versions / downloadLink 三个入口统一走 `RomBrandPolicy`，未知品牌在请求发出前拒绝
- ROM 页补充 DNS 手动修复提示，不做提权改写

### EDL 与可视刷写

- `misc` 受控例外：新增 `MiscImageBuilder`，只生成 `boot-recovery` / `boot-fastboot` 两条固定命令的 2048 字节 `bootloader_message`；`edl.rebootToRecovery` / `edl.rebootToFastbootd` 走 `MISC-REBOOT` 确认，写前 dd 备份并校验大小、推送后校验 2048 字节、写入回读逐字节比对、任一步失败自动回滚，回滚后同样回读确认
- 通用 `edl.flashSelected` 与 TWRP 用户镜像写 `misc` 仍被拒绝，受控例外不改变原有分区写闸
- 会话日志导出 `edl.exportLogs`：界面日志与 EDL 通信日志打包为本地 zip，不联网
- 可视刷写在 ADB 模式读物理 GPT、校验主备头与条目 CRC，Fastboot 模式按 `getvar all` 读容量；回读文件名按 `LUN{lun}_{partition}` 生成

### 欧加线刷

- fastboot 刷写改为按设备真实分区表：统一先进入 FastbootD（售后 FB 模式保持 bootloader），用 `getvar all` 建表并按当前槽位解析目标分区，目标不存在直接终止
- Qualcomm 双槽 `modem.img` 不再整包写 `modem`，主流程后切回 bootloader 按字节对半写 `modem_a` / `modem_b`
- 写前清理 COW 快照分区，按镜像大小升序刷写，固定延时改为 120 秒轮询确认；`current-slot` 非 a/b 直接拒绝
- FBD 修复（`OUGA-FBD-FIX`）、全自动救砖（`OUGA-BRICK`）、ARB 只读检测、散包 Super 合并、OFP/OPS 解包与分段 Super 合并、flash.bat 生成入口

### 脱机修补与 ROOT

- 新增「ROOT 修补」页：`patch.schemes`、`patch.planOffline`、`patch.offlineRun`、`patch.flashPatchedImage`、`patch.autoRootProbe`、`patch.autoRootRun` 与 `root.detectManager` 全部接通；修补镜像写入仅限 `boot` / `init_boot` 且需 `FLASH-BOOT`，一加全自动 ROOT 需 `AUTOROOT`
- 方案覆盖 Magisk Alpha、KernelSU / SukiSU / ReSukiSU LKM、APatch、FolkPatch；LKM 按 KMI 选模块，缺资源时方案直接标为不可执行
- 模块安装按已装 Root 管理器分派；隐藏环境支持 `selinux_hide` 与 `.feature_config` 处理

### AVB

- 移植纯 C# `NativeAvbRebuilder`，支持非链式 / 链式 / AOSP 三模式重签与 vbmeta 分析，不依赖 `avbtool`
- `avb_analyze` 只读进 MCP；`avb.sign` 仅前端入口，需 `AVB-SIGN`、后端二次校验、`GuardAvbLocalRewrite` 白名单（vbmeta / vbmeta_system / boot / init_boot）、写前备份与写后回读
- 引擎层对 vbmeta auth block 做 PKCS#1 v1.5 验签（哈希跟随算法，SHA-256 / SHA-512），签名写错不再显示通过；未做验签的路径日志改为「镜像结构检查完成」
- AOSP 测试私钥只放在 `tests/fixtures/avb`，发布包不含任何私钥；安装包脚本对 `*.pem` / `*.pk8` / `*.key` 与 `PRIVATE KEY` 标记直接失败

### 传输 / 应用 / 投屏 / Payload

- `fs.create` 收窄为只挡只读系统分区（含 `/bootloader`），`/data/adb` 等可写目录放开；`fs.delete` 保持严格受保护路径表
- `fs.create` / `fs.delete` 统一进入 `DeviceOperationGate`，15 秒获取超时明确报「有其它设备操作在进行」；删除前探测存在与类型，删除后回读确认，`stat -c` 不受支持时回退 `ls -ld`
- 停止投屏先走 `mirror.stop`，失败再回落到 taskkill
- Payload 解析与提取、魅族固件 302 解析、Zip 条目路径守卫、多设备列表与备份路径校验

### 界面

- 中英切换基础设施随包（类型化字典、`t()`、localStorage 持久化）；标题栏提供语言按钮，切换即时生效
- 全部页面与壳层组件的中文文案迁入字典，纯函数模块（路径与名称校验、修补方案提示、完成回执超时提示）改走同一套翻译，切语言后提示文字同步更新
- 新增「ROOT 修补」「AVB工具」「欧加工具」入口；主页补充无线调试、槽位切换与 misc 补丁重启

### 质量

- 后端 Release 构建 0 警告 0 错误，单元测试 1310 通过；前端 lint 与 tsc 0 问题、测试 66 通过、构建成功，界面中文残留 0 行
- 修正 super 分段镜像合并始终报「simg2img.exe 不存在」的定位错误：改为先按可执行文件所在目录查找，Tools 目录仅作旧布局回落
- 新增结构性契约测试：`WebUIWindow` 分发器里的每条桥接路由必须能在 `frontend/src` 找到调用方，后端做完前端没接线会直接测试失败
- MCP 桥接工具 94 个；破坏性入口不进 MCP

### 边界

- 真机未验：PE 执行（kptools / ksud / avbtool）、fastboot 刷写、ko 加载、root 授权、`misc` 写入后的实际引导效果、AVB 产物被 bootloader 接受，均需按 `docs/RELEASE-CHECKLIST.md` 在真机逐项验收
- 未提供：GKI 制作（缺 `magiskboot.exe`）、云端编程器目录（仅本地文件或内置 loader）、ROOT 根目录浏览、DNS 提权改写
- EDL 所需的高通工具（`fh_loader`、`QSaharaServer`、`NDM`、`Neko`）不再随仓库与安装包分发，缺失时 EDL 入口给出放置路径与自备说明；发布阶段断言产物内不含这些文件
- 与上游有意不同的三处欧加行为：AB 通刷仍双槽写入且不自动 `set_active`；不强制写 `tmp/my_company.img`、`tmp/my_preload.img`；强力线刷按当前槽位写而不是固定 A 槽

## 3.2.321（2026-12-06）

本次发布按功能域整理。

### 可视刷写

- 将原「可视刷写」EDL 整包入口替换为原版 ADB / Fastboot 分区工作区；EDL 整包仍由「通用 EDL」「欧加 EDL」页面承担
- 新增 `vf.detect`、`vf.readTable`、`vf.readPartitions`、`vf.backupGpt`、`vf.writeSelected`、`vf.eraseSelected`、`vf.stop` 桥接方法，以及 `vf.done` 完成事件契约（`operationId`、`subOperation`、`epoch`、`outputDir`、`files`、`xmlFiles`）
- ADB 模式读取物理 GPT，校验 `EFI PART`、header CRC32、entry table CRC32、主备 header / 条目一致性；Fastboot 模式从 `getvar all` 读取分区容量
- 支持分区回读、选定分区写入 / 擦除、GPT bin 与 rawprogram XML 备份；回读文件名按 `LUN{lun}_{partition}.{img|bin}` 生成，避免多 LUN 同名覆盖
- 回读生成的 rawprogram XML 只有镜像大小与 GPT 分区容量精确相等时才写入；GPT bin 输出 `gpt_backup{lun}.bin` / `gpt_main{lun}.bin`
- 写擦门禁：关键 / 未知分区拒绝；只允许写的分区禁止擦除；写入前重新读取设备 GPT，核对 LUN、起止 LBA、容量与扇区大小；设备序列号变化时拒绝继续，避免把 A 机行数据写到 B 机
- 取消策略：回读在 `dd` 阶段可取消并清理未完成文件；写入 / 擦除已开始的 `dd` / `fastboot flash` 完整落盘后再响应取消，避免半写
- 前端重做设备连接、模式与序列号展示、分区搜索 / 多选、镜像绑定、回读目录、GPT 备份、写擦确认、进度与停止；补 `vf` 长任务白名单和完成看门狗
- 新增 `docs/VISUAL-FLASH.md`，记录连接模式、GPT/XML 规则、安全门禁和真机未验证边界

### EDL 与整包刷写安全加固

- 9008 端口改为每次任务重新探测；仅当前 Firehose 会话持有的端口可跳过重新枚举，防止陈旧 UI 快照指向另一台设备
- 新增 Firehose 会话登记：已建立会话时复用，配置失败或取消时清除；整包刷写返回 `epoch`，避免旧完成事件串到新任务
- 停止操作按进程 owner 限定，`edl.stop` 只终止 EDL 自己的子进程，不再 `KillAll` 误杀其他通道
- 固件包新增 `all_files_checksum.txt` 清单校验：整包 / 选刷在写入前核对 MD5 与相对路径，缺失或任一不匹配即拒绝
- 整包 rawprogram XML 增加 GPT 专用写入路径：先校验候选主备 GPT 的 CRC、disk GUID、条目一致性、程序范围，再写 GPT；写后重读活表再校验普通分区
- rawprogram XML 与所选分区强制对齐：拒绝 XML-only 空任务、表外分区、LBA/容量不一致、镜像缺失或镜像大于声明容量；缺少 `SECTOR_SIZE_IN_BYTES` 时不再默认 512
- Patch XML 改为写前预检：整族缺失按无补丁包继续并留日志，部分缺失直接拒绝；补丁分区参与机型绑定与关键分区告警
- 整包刷写将 GPT 行从普通分区列表中剥离，避免 GPT 已替换后拿旧活表校验失败；含 GPT 的包不允许混入表外分区
- 机型 / 项目号绑定修正：纯数字项目号只匹配非数字边界后缀，`10` 不再误匹配 `110`；`expectedProduct` 增加格式校验
- `super.img` 合并失败改为 fail-closed：删除陈旧输出与半成品，`simg2img` / `lpmake` 非 0 或产物为空即失败，不再复用上一次的 `super.img`
- GPT 解析统一增加 header / entry CRC32 校验；损坏 GPT 的 rawprogram 重写从“继续使用原 XML”改为拒绝
- OFP/OPS 解包失败或取消时清理本次新建的解包目录，避免残留半成品被后续流程误用
- 分区备份增加总大小溢出检查与目标磁盘剩余空间预检（保留 256 MiB 余量）
- 镜像写盘增加扇区对齐校验；临时 flash XML 在成功、失败、取消路径统一清理
- `edl.backupPartitions`、`edl.flashRom`、`edl.flashSelected` 的写入 / 擦除 / 备份入口接入统一 owner 作用域和活动任务互斥

### 欧加 EDL 三文件强制校验

- 欧加 Firehose 入口补齐第三个文件 `Sig (*.bin)`；页面现在明确要求编程器、摘要、签名三项，缺任一项时「进入 Firehose」和「开始刷入」直接禁用
- 前端编程器选择器兼容 `.mbn / .melf / .elf`，摘要选择器兼容 `.bin / .elf`；通用 EDL 保持摘要可选且不显示签名项
- 后端 `edl.enterFirehose` / `edl.flashRom` 强制校验 `digest` 与 `sig`，并按 `programmer → digest → verify → sig → sha256init → configure` 顺序发送
- `EdlService` 新增签名表发送路径，复用 `fh_loader --signeddigests`，与摘要表分两次发送，避免把两者合并
- MCP `edl_enter_firehose` / `edl_flash_rom` schema 将 `sig` 加入 `required`，并把 MCP 的 `requireDigest` / `verify` 固定为 `true`
- 修正欧加 EDL 左栏 `OFP/OPS` 按钮在窄列下的溢出，改为独立整行按钮

### MCP、前端契约与测试

- `McpArgumentFilter` 增加 `const`、`pattern`、嵌套 `required`、数组 `items` 校验，MCP 参数不再只做顶层类型检查
- 前端新增 `VfMode`、`VfPartition`、`VfDoneEvent` 等类型；`awaitDone` 增加 `vf` 分类与可重置看门狗；`bridge` 长任务白名单补齐 `vf.*`
- 新增测试：`VisualFlashXmlTests`、`VisualFlashCompletionTests`、`FirmwareIntegrityVerifierTests`；GPT 测试补齐 header / entry CRC 夹具；MCP 契约与安全测试同步 `sig`
- 验证：WPF Release 构建通过；后端 707 项测试通过；前端 lint、build 通过，43 项测试通过

### 涉及文件

- 新增：`src/Bridge/WebUIBridge.VisualFlash.cs`、`src/Bridge/VisualFlashCompletion.cs`、`src/Bridge/EdlSessionRegistry.cs`、`src/Core/VisualFlashXml.cs`、`src/EdlCore/FirmwareIntegrityVerifier.cs`、`docs/VISUAL-FLASH.md`、3 个对应测试文件
- 修改：`frontend/src/pages/VisualFlash.tsx`、`EdlFlash.tsx`、`frontend/src/lib/{api,awaitDone,bridge}.ts`、`src/Bridge/{WebUIBridge.Methods,WebUIBridge.Workflows,WebUIBridge.EdlGeneric,WebUISafety,DoneEventContract}.cs`、`src/EdlCore/{EdlService,GptParser,ProcessRunner,OfpDecryptor,RawProgramXmlProcessor,SuperMergeService,FirmwarePackageClassifier}.cs`、`src/WebUIWindow.xaml.cs`、`src/MCP/{ToolRegistry,McpArgumentFilter}.cs`、`README.md`、`docs/DEVICE-SAFETY.md`、`.editorconfig` 及对应测试

### 边界

- 设备侧 `dd`、`fastboot flash`、不同厂商 GPT 布局尚未在本轮真机验证；交付前仍需在目标机型做只读探测和单分区写入验收
- 版本 3.2.321，构建号 321

## 3.2.320

2026-11-20 发布
2026-12-03 收口

- 设备写入闸：关键分区与未知分区拒绝，GPT 回写按活表逐项校验，LUN0 格式化拒绝，persist/sns/secdata 擦除拒绝
- 整包刷写：欧加/小米增加机型绑定；小米增加 unlocked 与 anti 前置；容量表为空时引导类分区拒绝，纯数据包豁免并留日志
- TWRP：dd 与 sync 期间屏蔽取消，取消在落盘后生效；断电半写仍无自动回滚
- EDL：整包含引导分区且设备项目号不可读时，expectedProduct 必填；通用包缺项目号时同样要求显式声明
- Super：镜像尺寸与设备容量不符时默认拒绝，`SUPER-MISMATCH` 强确认可豁免
- 测试：后端 688，前端 43；Debug/Release 构建 0 警告 0 错误
