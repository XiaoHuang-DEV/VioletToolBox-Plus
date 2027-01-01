# GKI 离线打包流程

## 概述

GKI 离线打包在本地工作目录内完成 boot 镜像解包、DTB 修补、内核解析、initramfs 标记翻转与重打包，全程不访问设备；流程直接调用随包 `magiskboot`，不经过 `cmd.exe` 或批处理脚本，Windows、MacOS、Linux 走同一套代码路径

## 调用链

旧链路（Windows 专用）

1. 桥接层把 `boot.img`、内核副本、`GKIPatch.bat`、`magiskboot.exe` 复制到临时工作目录
2. `cmd.exe /d /c GKIPatch.bat boot.img [kernel_image] [--no-patch-dtb] [--want-initramfs]`
3. 批处理脚本按顺序执行 magiskboot 解包、DTB 修补、内核解析、hexpatch、重打包

新链路（跨平台）

1. 桥接层校验输入镜像与输出目录，解析 `magiskboot` 路径，在临时工作目录放入 `boot.img` 与可选内核副本 `kernel`
2. `GkiBuildRunner.RunAsync` 按固定顺序直接启动 magiskboot，参数由 `GkiBuildPlan` 生成纯参数令牌，进程层通过 `ArgumentList` 按宿主规则加引号
3. 步骤顺序：`unpack` → 可选 `dtb dtb patch` 与 `dtb kernel_dtb patch` → 内核解析（显式内核或解压 Image.gz / Image.lz4 / Image.xz / zImage）→ 可选 `hexpatch` 翻转 `skip_initramfs` 为 `want_initramfs` → `repack` 生成 `boot-new.img`

## 代码位置

| 文件 | 职责 |
|---|---|
| `src/Patch/GkiBuildPlan.cs` | 各步骤参数令牌定义、可解压内核变体顺序、命令行渲染（Windows / POSIX 两套引号规则） |
| `src/Patch/GkiBuildRunner.cs` | 编排 magiskboot 调用顺序，区分致命步骤与告警步骤，失败时汇总退出码与输出 |
| `src/Bridge/WebUIBridge.Patch.cs` | 输入守卫、临时目录准备、进程启动委托接入、产物校验与清理 |

## 守卫与失败语义

- 输入 Boot 镜像必须存在且为常规文件；所选内核存在且为常规文件；输出目录不能为空
- `magiskboot` 缺失时给出明确中文提示，不尝试启动
- 解包失败、内核解析失败、重打包失败直接中止并抛出异常，退出码与子进程输出附在消息中
- DTB 修补失败与 initramfs 标记补丁失败仅记录告警，不中止流程，与原批处理行为一致
- 产物 `boot-new.img` 不存在或为空时报“未生成新的 GKI 镜像”
- 临时工作目录在 finally 中清理，异常路径同样回收

## 平台行为

- 可执行文件后缀由 `PlatformInfo.ToolFileName` 生成：Windows 保留 `.exe`，非 Windows 无后缀
- 非 Windows 启动前校验并恢复工具的所有者可执行位；恢复失败时给出权限提示而非静默启动
- 含空格、中文或特殊字符的路径按宿主引号规则处理：Windows 走 CommandLineToArgvW 转义，POSIX 走单引号转义
- 旧批处理脚本已从仓库与发布产物移除，`magiskboot` 的调用顺序全部在 `GkiBuildPlan` 内表达，可单独测试

## 测试覆盖

- `tests/VioletToolBox.Tests/GkiCommandLineTests.cs`
  - 各步骤参数令牌内容与顺序
  - Windows / POSIX 命令行渲染：空格路径、中文路径、嵌入引号、嵌入单引号
  - 编排顺序：显式内核、关闭 DTB 与 hexpatch、解压首个可用内核变体
  - 失败路径：无可用内核、解包失败中止、DTB 失败后继续
- 资源解析平台化与可执行位恢复由 `PatchResourceResolverTests` 覆盖

## 已知限制

- 当前环境无 MacOS 主机与 Android 设备，流程仅通过单元测试与交叉编译检查，未在 MacOS 主机执行完整 magiskboot 调用
- 非 Windows 版 `magiskboot` 上游没有现成二进制，缺失时读取 `ToolResolver` 的缺失原因并附带用户工具目录路径；用 `scripts/macos/build-roottools.sh` 从源码自建后放入该目录即可被识别，步骤见 [MACOS-TOOLCHAIN.md](MACOS-TOOLCHAIN.md)
