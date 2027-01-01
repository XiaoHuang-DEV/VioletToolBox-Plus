**言語 / Languages：** [简体中文](../README.md) · [繁體中文](README.zh-TW.md) · [English](README.en.md) · [日本語](README.ja.md) · [हिन्दी](README.hi.md) · [Tiếng Việt](README.vi.md) · [한국어](README.ko.md)

# VioletToolBox-Plus

[![Release](https://img.shields.io/github/v/release/XiaoHuang-DEV/VioletToolBox-Plus?label=Release)](https://github.com/XiaoHuang-DEV/VioletToolBox-Plus/releases)
[![License: GPL-3.0](https://img.shields.io/badge/License-GPL--3.0-blue.svg)](../LICENSE)
![Platform](https://img.shields.io/badge/Platform-Windows%2010%2F11%20%7C%20MacOS%2012%2B-2ea44f)
[![Stars](https://img.shields.io/github/stars/XiaoHuang-DEV/VioletToolBox-Plus?label=Stars)](https://github.com/XiaoHuang-DEV/VioletToolBox-Plus/stargazers)

> [!WARNING]
> **本プロジェクトは依然として不安定な段階にあり、端末の故障を招くリスクがあります。使用前にリスクを十分に理解した上でご利用ください**
>
> 書き込み、パーティションテーブル変更、GPT / Super 書き込み、AVB 再署名、EDL 操作は起動不能・データ消失・ハードウェア損傷につながる可能性があります。使用前に[安全境界](#安全境界)と[端末書き込みの安全](DEVICE-SAFETY.md)を確認し、機種・ファームウェア・スロットの一致を確かめたうえで重要データをバックアップしてください

## プロジェクト概要

Windows 10/11 x64 および MacOS 12 以降（Apple チップ）向けの Android 端末フラッシュ・修理ツールで、Fastboot、ADB、TWRP、Qualcomm EDL 9008、OFP/OPS/Payload 展開、Super 修復、モジュール導入、画面ミラーリング、MCP 接続を統合し、インターフェースは簡体字中国語、English、日本語の切り替えに対応、言語選択はローカル設定に保存されます

現在のバージョン：4.2.0

## プロジェクトの由来

VioletToolBox-Plus は [Smart-Paocai/VioletToolBox](https://github.com/Smart-Paocai/VioletToolBox) の派生プロジェクトで、原作者 Smart-Paocai とプロジェクト貢献者のコードを継承して継続開発しており、独立した新規プロジェクトではありません；上流の設計、実装、端末操作ロジックの著作権は元の作者と貢献者に帰属し、本プロジェクトは GPL-3.0 で公開、具体的な変更点は [NOTICE](../NOTICE) を参照

## 上流プロジェクトからの主な改善

- MCP stdio サービスを統合し、端末操作を制御されたツールとして公開して、MCP 対応の Agent クライアントから接続できます
- Windows は WPF ホストと WebView2、MacOS は Avalonia ホストと WKWebView を採用し、両プラットフォームは同じ React インターフェースと Bridge を共有して一貫した操作と状態フィードバックを提供します
- 配布形態をポータブルパッケージから Windows インストールアプリへ変更し、セットアップウィザード、スタートメニューとデスクトップのショートカット、アンインストール入口を備えています
- フラッシュ経路に独立した安全ゲートを追加し、重要パーティションと未知のパーティションは既定で拒否し、破壊的操作は画面とプログラムの両方で確認し、書き込み前にパーティションテーブルを再読み込みしてシリアル番号を照合します

## 機能概要

| 分類 | 機能 |
| --- | --- |
| フラッシュ | 基本フラッシュ、ビジュアルフラッシュ（ADB / Fastboot パーティション作業領域）、OPLUS 線フラッシュ、OPLUS EDL、汎用 EDL |
| パーティション / システム | Fastboot パーティション読み書き、TWRP フラッシュとバックアップ、GPT スロット、パーティションのバックアップと復元 |
| ファームウェア処理 | OFP/OPS 展開、Payload 展開、Super マージ、オフラインパッチ |
| 端末管理 | ADB アプリ管理、ファイル転送、ミラーリングとスクリーンショット、モジュールセンター、ダウンロードゾーンとネットワーク修復、ColorOS ダウングレード |
| 自動化 | 統合 MCP stdio サービスと Agent フラッシュ Skill により、外部 Agent から端末操作を呼び出せます |

### ビジュアルフラッシュ

ADB または Fastboot で端末の現在のパーティションテーブルを読み込み、パーティションの読み戻し、選択パーティションの書き込みまたは消去、GPT と rawprogram XML のエクスポートに対応；書き込み前に端末のパーティションテーブルを再読み込みしてシリアル番号を照合し、別の端末への誤書き込みを防止

### Agent フラッシュ Skill

リポジトリには [Agent フラッシュ Skill](../skills/violet-toolbox-flash/SKILL.md) が含まれ、MCP 対応の Agent クライアント向けに接続方法、フラッシュ経路の選択、ツールパラメータ、確認ワード、長時間タスクのイベントポーリング、安全境界を説明；デスクトップの「Agent 接続」ページでも同じ Skill をプレビュー、コピー、ZIP エクスポート可能

## ダウンロードとインストール

Windows のインストーラは [GitHub Releases](https://github.com/XiaoHuang-DEV/VioletToolBox-Plus/releases) からダウンロードでき、ファイル名は `VioletToolBox-<バージョン>-x64-Setup.exe` 形式です。MacOS 版は Apple チップの MacOS ホストで `scripts/macos/package-macos.sh` を実行してビルドし、`VioletToolBox.app` と `VioletToolBox-<バージョン>-arm64.dmg` を生成します。リリースページに対応パッケージの `SHA256SUMS.txt` がある場合は `certutil -hashfile` または `sha256sum` で検証できます

### 動作環境

- Windows 10/11 x64
- Microsoft Edge WebView2 Runtime
- Qualcomm 9008 ドライバは機種ごとに用意してください
- Qualcomm 専用ツール：`fh_loader.exe`、`QSaharaServer.exe` をインストールディレクトリの `Tools\` に配置して EDL 機能に使用し、`Neko.exe`、`NDM.exe` を `exe\` に配置してダウンロードゾーンに使用；インストーラには同梱されず、不足時は UI にインストールが不完全な可能性がある旨を表示
- MacOS 12 以降の Apple チップ；アプリケーションバンドルに .NET ランタイムと libusb を同梱し、adb、fastboot、scrcpy、ksud は UI から必要時にダウンロード可能、kptools と magiskboot は `scripts/macos/build-roottools.sh` で自前にビルドしてユーザーツールディレクトリへ配置
- インストーラには .NET ランタイムを同梱し、ソースから実行するには .NET 10 SDK と Node.js 22 が必要

### リリースパッケージの範囲

- リリースパッケージにはプログラム実行に必要なファイルのみが含まれ、ソースコード、ドキュメント、テスト、ビルドキャッシュ、リポジトリメタデータは含まれません
- ファームウェアと ROM はリポジトリにもインストーラにも含まれません
- MacOS パッケージには Windows 用実行ファイル、バッチスクリプト、Windows 専用の専有ツールは含まれません

## 安全境界

書き込み、消去、フォーマット、GPT / Super 操作の前に [端末書き込みの安全](DEVICE-SAFETY.md) を読んでください

- 重要パーティションと未知のパーティションへの書き込み・消去は既定で拒否します
- `persist`、`sns`、`secdata` の消去は拒否し、LUN0 のフォーマットも拒否します
- 破壊的操作には確認ワードの入力が必要で、送信時にプログラムが再度検証します
- OPLUS EDL で Firehose に入るには、プログラマ、ダイジェスト、署名ファイルを同時に指定する必要があります
- EDL の `patch*.xml` は `fh_loader` が直接実行し、項目ごとの意味検証は行わない；純正パッケージのみ使用してください

フラッシュにはリスクがあり、操作前にデータをバックアップし、ファームウェア、機種、端末状態が一致していることを確認してください

## ソースからのビルド

```powershell
npm ci --prefix frontend
dotnet build VioletToolBox.sln -c Release
```

メイン出力は `src\bin\Release\net10.0-windows\VioletToolBox.exe` で、初回ビルド時にフロントエンドの依存関係を自動インストールし、`npm run build` を実行

## テスト

```powershell
dotnet test tests\VioletToolBox.Tests\VioletToolBox.Tests.csproj -c Release
cd frontend
npm run lint
npx tsc --noEmit
npm test
npm run build
```

## パッケージング

```powershell
pwsh -ExecutionPolicy Bypass -File installer\build-installer.ps1
```

出力は `dist\installer\VioletToolBox-4.2.0-x64-Setup.exe`；パッケージスクリプトは `dist\publish` 出力ディレクトリのみを読み込み、リポジトリルートからファイルを取りません；パッケージ前に PDB、XML、ソース、プロジェクトファイル、マルチアーキテクチャランタイム、中国語以外の言語リソース、未使用の vendor スクリプトを除去し、出力ディレクトリにリポジトリディレクトリやビルドキャッシュが残っていないことを検証

リリースパッケージの規約と検収手順は [docs/PACKAGING.md](PACKAGING.md) を参照してください

## ドキュメント

すべてのドキュメントは読者とテーマ別に [ドキュメント目録](_index.md) にまとめています；主なドキュメント：

- [端末書き込みの安全](DEVICE-SAFETY.md)
- [MCP 接続説明](MCP.md)
- [Agent フラッシュ Skill ガイド](../skills/violet-toolbox-flash/SKILL.md)
- [インストールとパッケージング](PACKAGING.md)
- [アーキテクチャ](ARCHITECTURE.md)
- [開発への参加](../CONTRIBUTING.md)

## ライセンス

GPL-3.0、[LICENSE](../LICENSE) を参照；上流の出典と年份は [NOTICE](../NOTICE)、同梱サードパーティコンポーネントと Qualcomm ツールの再配布制限は [THIRD_PARTY_NOTICES.md](../THIRD_PARTY_NOTICES.md) に記載