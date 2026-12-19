# VioletToolBox-Plus — 仓库契约

把 Android 刷写、分区处理、固件解包和投屏做成一个 Windows 桌面工具，产出是安装包和公开源码树。

## 结构

| 层 | 路径 | 作用 |
|---|---|---|
| factory | `vendor/`、`assets/` | 每次构建都一样的二进制与资源 |
| product | `src/`、`frontend/` | 主程序与界面，每次改动在这里 |
| checks | `tests/`、`.github/workflows/ci.yml` | 自动化门禁 |
| shelf | `docs/` | 按读者分层的文档 |
| tools | `scripts/`、`_tools/` | 一次性脚本与工作区检查 |

## 管线

1. `npm ci --prefix frontend` 安装前端依赖
2. `dotnet build VioletToolBox.sln -c Release` 构建主程序，构建目标内执行 `npm run build` 并复制 WebUI
3. `dotnet test` 跑后端测试；前端 `npm run lint`、`npx tsc --noEmit`、`npm test`
4. `dotnet publish src/VioletToolBox.csproj -c Release -r win-x64 -o dist/publish` 生成发布目录
5. `pwsh -File installer/build-installer.ps1` 校验剪枝后打包

## 输入与产出

- 输入：源码、`vendor/` 二进制、`assets/` 资源、前端锁文件
- 产出：`dist/publish/`、`dist/installer/VioletToolBox-<版本>-x64-Setup.exe`、`SHA256SUMS.txt`
- 生成物不入库：`bin/`、`obj/`、`dist/`、`node_modules/`

## 检查

- CI 跑 Debug 与 Release 两套构建和测试，见 `.github/workflows/ci.yml`
- 工作区链接：`python -I _tools/links.py`
- 文档：新增文件在 `docs/_index.md` 有且只有一行

## 不变量

- 固件、ROM、高通专有工具（`fh_loader`、`QSaharaServer`、`Neko`、`NDM`）不入库、不入包
- `vendor/` 只放允许再分发的二进制，许可证记在 `THIRD_PARTY_NOTICES.md`
- 代码与注释英文，界面文案按简体中文、English、日本語维护
- 破坏性设备操作必须有确认词与守卫测试

## 破例

`src/`、`frontend/`、`tests/`、`installer/` 的契约由各自的 `.csproj`、`package.json`、测试工程和 `.iss` 承担，`CONTEXT.md` 只补它们不写的输入与检查，避免同一事实两处维护。
