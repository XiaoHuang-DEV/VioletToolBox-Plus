# 第三方组件与再分发

## NuGet 运行时依赖

| 组件 | 版本 | 许可证 |
|---|---|---|
| Google.Protobuf | 3.33.2 | BSD-3-Clause |
| Microsoft.Web.WebView2 | 1.0.4314.35 | BSD-3-Clause |
| ModelContextProtocol | 2.3.0 | MIT |
| SharpCompress | 0.50.10 | MIT |
| ZstdSharp.Port | 0.8.7 | MIT |
| System.IO.Ports | 9.0.8 | MIT |
| System.Management | 9.0.8 | MIT |
| Newtonsoft.Json | 13.0.3 | MIT |
| BouncyCastle.Cryptography | 2.4.0 | MIT |

## 随包二进制

| 组件 | 位置 | 许可证或状态 |
|---|---|---|
| Android SDK Platform-Tools | `platform-tools/` | Android SDK 许可 |
| scrcpy | `platform-tools/scrcpy.exe` | Apache-2.0 |
| aria2 | `exe/aria2c.exe` | GPL-2.0-or-later |
| payload-dumper | `src/PayloadDumper/` | Apache-2.0 |
| Noto Sans SC 子集 | `assets/fonts/`、`frontend/public/fonts/` | SIL Open Font License 1.1 |
| fh_loader、QSaharaServer、NDM、Neko | `Tools/`、根目录 | 高通专有工具，未附带再分发授权 |
| 7-Zip | `exe/7z.exe` | 当前仓库未分发；如自行提供需遵守 LGPL-2.1-or-later 与 unRAR 限制 |

## 前端依赖

React、HeroUI、Tailwind CSS、Vite、lucide-react 等见 `frontend/package.json` 与 `frontend/package-lock.json`，均为 MIT 或 Apache-2.0 等宽松许可证

## 重要提示

- 高通工具链不应假设拥有公开再分发权，公开分发前必须取得授权或从发行包移除
- 本项目整体采用 GPL-3.0，见 `LICENSE`；混合 GPL 与专有高通工具时先做许可证兼容性评估
- WebView2 Evergreen Runtime 由 Microsoft 分发；固定版本运行时随包时遵守其再分发条款
- aria2、7-Zip 等 GPL/LGPL 组件随包时需附对应许可证与源码获取方式
