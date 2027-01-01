**Languages:** [简体中文](../README.md) · [繁體中文](README.zh-TW.md) · [English](README.en.md) · [日本語](README.ja.md) · [हिन्दी](README.hi.md) · [Tiếng Việt](README.vi.md) · [한국어](README.ko.md)

# VioletToolBox-Plus

[![Release](https://img.shields.io/github/v/release/XiaoHuang-DEV/VioletToolBox-Plus?label=Release)](https://github.com/XiaoHuang-DEV/VioletToolBox-Plus/releases)
[![License: GPL-3.0](https://img.shields.io/badge/License-GPL--3.0-blue.svg)](../LICENSE)
![Platform](https://img.shields.io/badge/Platform-Windows%2010%2F11%20%7C%20MacOS%2012%2B-2ea44f)
[![Stars](https://img.shields.io/github/stars/XiaoHuang-DEV/VioletToolBox-Plus?label=Stars)](https://github.com/XiaoHuang-DEV/VioletToolBox-Plus/stargazers)

> [!WARNING]
> **This project is still in an unstable stage and may cause device failure; please understand the risks before using it**
>
> Flashing, partition table modification, GPT / Super writes, AVB re-signing and EDL operations can prevent the device from booting, cause data loss or damage hardware; before use, read [Safety boundaries](#safety-boundaries) and [device write safety](DEVICE-SAFETY.md), confirm the model, firmware version and slot match, and back up important data

## Overview

Android device flashing and repair tool for Windows 10/11 x64 and MacOS 12 or later on Apple chips, integrating Fastboot, ADB, TWRP, Qualcomm EDL 9008, OFP/OPS/Payload unpacking, Super repair, module installation, screen mirroring, and MCP access; interface languages are Simplified Chinese, English, and Japanese, with the selection stored in local configuration

Current version: 4.2.0

## Project origin

VioletToolBox-Plus is a derivative project of [Smart-Paocai/VioletToolBox](https://github.com/Smart-Paocai/VioletToolBox), continuing development on the codebase of original author Smart-Paocai and project contributors rather than as an independently initiated project; copyright in upstream design, implementation, and device operation logic remains with the original author and contributors; this project is released under GPL-3.0, with changes documented in [NOTICE](../NOTICE)

## Main improvements over upstream

- Integrated MCP stdio service exposing device operations as controlled tools for MCP-compatible Agent clients
- Windows uses a WPF host with WebView2 while MacOS uses an Avalonia host with WKWebView; both platforms share the React interface and the same Bridge for consistent interaction and status feedback
- Distribution changed from a portable package to a regular Windows installer application with setup wizard, Start menu and desktop shortcuts, and an uninstall entry
- Dedicated safety gates in the flashing path: critical and unknown partitions rejected by default, destructive operations confirmed at both interface and program levels, and the partition table re-read and serial number verified before writing

## Feature overview

| Category | Capabilities |
| --- | --- |
| Flashing | Basic flashing, visual flashing (ADB / Fastboot partition workspace), OPLUS fastboot flashing, OPLUS EDL, generic EDL |
| Partitions & system | Fastboot partition read/write, TWRP flashing and backup, GPT slots, partition backup and restore |
| Firmware processing | OFP/OPS unpacking, Payload unpacking, Super merging, offline patching |
| Device management | ADB app management, file transfer, screen mirroring and screenshots, module center, download zone and network repair, ColorOS downgrade |
| Automation | Built-in MCP stdio service and Agent flashing Skill, allowing external Agents to invoke device operations |

### Visual flashing

Reads the current device partition table over ADB or Fastboot, supporting partition read-back, writing or erasing selected partitions, and GPT and rawprogram XML export; before writing, it re-reads the device partition table and verifies the serial number to prevent cross-device writes

### Agent flashing Skill

The repository includes the [Agent flashing Skill](../skills/violet-toolbox-flash/SKILL.md) for MCP-compatible Agent clients, covering onboarding, flashing path selection, tool parameters, confirm words, long-task event polling, and safety boundaries; the desktop Agent Access page provides the same Skill with preview, copy, and ZIP export

## Download and installation

Download the Windows installer from [GitHub Releases](https://github.com/XiaoHuang-DEV/VioletToolBox-Plus/releases); filenames follow `VioletToolBox-<version>-x64-Setup.exe`; on an Apple-chip MacOS host, build the MacOS package with `scripts/macos/package-macos.sh` to produce `VioletToolBox.app` and `VioletToolBox-<version>-arm64.dmg`; when the release page provides `SHA256SUMS.txt` for the corresponding package and bundled files, verify it with `certutil -hashfile` or `sha256sum`

### Runtime requirements

- Windows 10/11 x64
- Microsoft Edge WebView2 Runtime
- Qualcomm 9008 drivers supplied per device model
- Qualcomm proprietary tools: place `fh_loader.exe` and `QSaharaServer.exe` in `Tools\` under the install directory for EDL functions, and `Neko.exe` and `NDM.exe` in `exe\` for the download zone; the installer does not bundle them and the UI reports a possibly incomplete installation when files are missing
- MacOS 12 or later on Apple chips; the application bundle includes the .NET runtime and libusb; adb, fastboot, scrcpy, and ksud can be downloaded in the UI on demand; kptools and magiskboot must be built with `scripts/macos/build-roottools.sh` and placed in the user tool directory
- The installer bundles the .NET runtime; running from source requires the .NET 10 SDK and Node.js 22

### Release package scope

- The release package contains only files required to run the program, excluding source code, documentation, tests, build cache, and repository metadata
- Firmware and ROMs are not provided in the repository or installer
- The MacOS package does not include Windows executables, batch scripts, or Windows-only proprietary tools

## Safety boundaries

Read [device write safety](DEVICE-SAFETY.md) before any write, erase, format, or GPT / Super operation

- Writes and erases to critical or unknown partitions are rejected by default
- Erasing `persist`, `sns`, or `secdata` is rejected, as is formatting LUN0
- Destructive operations require a confirm word, re-validated by the program on submit
- Entering Firehose in OPLUS EDL requires programmer, digest, and signature files together
- EDL `patch*.xml` files are executed directly by `fh_loader` without per-item semantic validation; use factory packages only

Flashing carries risk; back up data and confirm that firmware, device model, and device state match before operating

## Build from source

```powershell
npm ci --prefix frontend
dotnet build VioletToolBox.sln -c Release
```

The main output is `src\bin\Release\net10.0-windows\VioletToolBox.exe`; the first build installs interface dependencies and runs `npm run build` automatically

## Tests

```powershell
dotnet test tests\VioletToolBox.Tests\VioletToolBox.Tests.csproj -c Release
cd frontend
npm run lint
npx tsc --noEmit
npm test
npm run build
```

## Packaging

```powershell
pwsh -ExecutionPolicy Bypass -File installer\build-installer.ps1
```

Output: `dist\installer\VioletToolBox-4.2.0-x64-Setup.exe`; the packaging script reads only the `dist\publish` output directory and does not take files from the repository root; before packaging it strips PDBs, XML docs, source, project files, multi-architecture runtimes, non-Chinese language assets, and unused vendor scripts, and verifies that no repository directory or build cache remains in the publish directory

Release package rules and acceptance steps are in [docs/PACKAGING.md](PACKAGING.md)

## Documentation

All documents are listed by audience and topic in the [document index](_index.md); common entries:

- [Device write safety](DEVICE-SAFETY.md)
- [MCP integration](MCP.md)
- [Agent flashing Skill guide](../skills/violet-toolbox-flash/SKILL.md)
- [Installation and packaging](PACKAGING.md)
- [Architecture](ARCHITECTURE.md)
- [Contributing](../CONTRIBUTING.md)

## License

GPL-3.0, see [LICENSE](../LICENSE); upstream provenance and years are in [NOTICE](../NOTICE), and redistribution limits for bundled third-party components and Qualcomm tools are in [THIRD_PARTY_NOTICES.md](../THIRD_PARTY_NOTICES.md)