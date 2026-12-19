**Languages:** [简体中文](../README.md) · [繁體中文](README.zh-TW.md) · [English](README.en.md) · [日本語](README.ja.md) · [हिन्दी](README.hi.md) · [Tiếng Việt](README.vi.md) · [한국어](README.ko.md)

# VioletToolBox-Plus

This project is a derivative of [Smart-Paocai/VioletToolBox](https://github.com/Smart-Paocai/VioletToolBox), continuing development on the code written by the original author Smart-Paocai and the project contributors; it is not a separately initiated project. The upstream design, implementation, and device-operation logic remain the property of their original authors and contributors. This project is released under GPL-3.0; see [NOTICE](../NOTICE) for the list of modifications.

Main upgrades over the upstream project:

- Integrated MCP stdio service that wraps device operations into controlled tools, ready for MCP-compatible Agent clients
- WPF host with a WebView2/React interface; pages call device capabilities through a unified Bridge, with complete interaction and state feedback
- Distribution changed from a portable package to a regular Windows installer application, with setup wizard, Start menu and desktop shortcuts, and an uninstall entry
- Independent safety gates added to the flashing chain: critical and unknown partitions are rejected by default, destructive operations are confirmed at both interface and program levels, and the partition table is re-read and the serial number verified before writing

An Android device flashing and repair toolkit for Windows 10/11 x64. It brings Fastboot, ADB, TWRP, Qualcomm EDL 9008, OFP/OPS/Payload unpacking, Super repair, module installation, screen mirroring, and MCP access into one desktop interface. The interface can switch between Simplified Chinese, English, and Japanese; the language choice is stored locally.

Current version: 4.1.0

## Features

| Category | Capabilities |
|---|---|
| Flashing | Basic flashing, visual flashing (ADB / Fastboot partition workspace), OPLUS fastboot flashing, OPLUS EDL, generic EDL |
| Partitions & system | Fastboot partition read/write, TWRP flashing and backup, GPT slots, partition backup and restore |
| Firmware processing | OFP/OPS unpacking, Payload unpacking, Super merging, offline patching |
| Device management | ADB app management, file transfer, mirroring and screenshots, module center, download zone and network repair, ColorOS downgrade |
| Automation | Built-in MCP stdio service and Agent flashing Skill; device operations callable through an external Agent |

The visual flashing page reads the current device partition table over ADB or Fastboot, supporting partition read-back, write/erase of selected partitions, and GPT and rawprogram XML export. Before writing, it re-reads the device partition table and verifies the serial number, so one device's partition data is not written to another.

The [Agent flashing Skill](../skills/violet-toolbox-flash/SKILL.md) in the repository targets MCP-compatible Agent clients and covers onboarding, flashing path selection, tool parameters, confirm words, long-task event polling, and safety boundaries.

## Download and install

Download the latest installer from [GitHub Releases](https://github.com/XiaoHuang-DEV/VioletToolBox-Plus/releases) (filename pattern `VioletToolBox-<version>-x64-Setup.exe`). The release page also provides `SHA256SUMS.txt` covering the installer and bundled files; verify with `certutil -hashfile` or `sha256sum`.

Runtime requirements:

- Windows 10/11 x64
- Microsoft Edge WebView2 Runtime
- Qualcomm 9008 drivers, supplied per device model
- Qualcomm proprietary tools `fh_loader.exe` and `QSaharaServer.exe` must be placed in `Tools\` under the install directory (EDL features); `Neko.exe` and `NDM.exe` go in `exe\` (download zone). The installer does not bundle them; missing files are flagged in the UI as a possibly incomplete installation.
- The installer bundles the .NET runtime; running from source requires the .NET 10 SDK and Node.js 22.

The release package contains only files needed to run the program; it does not include source code, documentation, tests, build cache, or repository metadata. Firmware and ROMs are not provided in the repository or installer.

## Safety boundaries

Before any write, erase, format, or GPT / Super operation, read the [device write safety](DEVICE-SAFETY.md) document.

- Writes and erases to critical or unknown partitions are rejected by default
- Erasing `persist`, `sns`, `secdata` is rejected; LUN0 formatting is rejected
- Destructive operations require a confirm word, re-validated on submit
- Entering Firehose in OPLUS EDL requires programmer, digest, and signature files together
- EDL `patch*.xml` files are executed directly by `fh_loader` without per-item semantic validation; use factory packages only

Flashing carries risk. Back up your data and confirm the firmware, model, and device state match before operating.

## Build from source

```powershell
npm ci --prefix frontend
dotnet build VioletToolBox.sln -c Release
```

The main output is `src\bin\Release\net10.0-windows\VioletToolBox.exe`. On first build, frontend dependencies are installed and `npm run build` runs automatically.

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

Output: `dist\installer\VioletToolBox-4.1.0-x64-Setup.exe`. The packaging script reads only the `dist\publish` publish directory; it does not take files from the repository root. Before publishing it strips PDBs, XML docs, source, project files, multi-architecture runtimes, non-Chinese language assets, and unused vendor scripts, and verifies that no repository directory or build cache remains in the publish directory.

Release package rules and acceptance steps are in [PACKAGING.md](PACKAGING.md).

## Documentation

All documents are listed by audience and topic in the [document index](_index.md). Common ones:

- [Device write safety](DEVICE-SAFETY.md)
- [MCP integration](MCP.md)
- [Agent flashing Skill guide](../skills/violet-toolbox-flash/SKILL.md)
- [Installation and packaging](PACKAGING.md)
- [Architecture](ARCHITECTURE.md)
- [Contributing](../CONTRIBUTING.md)

## License

GPL-3.0, see [LICENSE](../LICENSE). Upstream provenance and years are in [NOTICE](../NOTICE); redistribution limits for bundled third-party components and Qualcomm tools are in [THIRD_PARTY_NOTICES.md](../THIRD_PARTY_NOTICES.md).
