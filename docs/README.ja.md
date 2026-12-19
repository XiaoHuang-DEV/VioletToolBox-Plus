**言語 / Languages：** [简体中文](../README.md) · [繁體中文](README.zh-TW.md) · [English](README.en.md) · [日本語](README.ja.md) · [हिन्दी](README.hi.md) · [Tiếng Việt](README.vi.md) · [한국어](README.ko.md)

# VioletToolBox-Plus

本プロジェクトは [Smart-Paocai/VioletToolBox](https://github.com/Smart-Paocai/VioletToolBox) の派生プロジェクトです。原作者 Smart-Paocai とプロジェクト貢献者が書いたコードを継承して開発を続けるもので、独立して新規立案したプロジェクトではありません。上流の設計、実装、端末操作ロジックの著作権は元の作者と貢献者に帰属します。本プロジェクトは GPL-3.0 で公開されており、具体的な変更点は [NOTICE](../NOTICE) を参照してください。

上流プロジェクトからの主な改善：

- MCP stdio サービスを統合し、端末操作を制御されたツールとして公開。MCP 対応の Agent クライアントから接続できます
- WPF ホストと WebView2/React インターフェースを採用し、ページは Bridge 経由で端末操作を統一的に呼び出します。操作と状態フィードバックを備えます
- 配布形態をポータブルパッケージから通常の Windows インストールアプリへ変更。セットアップウィザード、スタートメニューとデスクトップのショートカット、アンインストール入口を備えます
- フラッシュ経路に独立した安全ゲートを追加。重要パーティションと未知のパーティションは既定で拒否し、破壊的操作は画面とプログラムの両方で確認し、書き込み前にパーティションテーブルを再読み込みしてシリアル番号を照合します

Windows 10/11 x64 向けの Android 端末フラッシュ・修理ツールです。Fastboot、ADB、TWRP、Qualcomm EDL 9008、OFP/OPS/Payload 展開、Super 修復、モジュール導入、画面ミラーリング、MCP 接続を一つのデスクトップ UI に統合しています。インターフェースは简体中文 / English / 日本語の切り替えに対応し、言語選択はローカル設定に保存されます。

現在のバージョン：4.1.0

## 機能

| 分類 | 機能 |
|---|---|
| フラッシュ | 基本フラッシュ、ビジュアルフラッシュ（ADB / Fastboot パーティション作業領域）、OPLUS Fastboot フラッシュ、OPLUS EDL、汎用 EDL |
| パーティション / システム | Fastboot パーティション読み書き、TWRP フラッシュとバックアップ、GPT スロット、パーティションのバックアップと復元 |
| ファームウェア処理 | OFP/OPS 展開、Payload 展開、Super マージ、オフラインパッチ |
| 端末管理 | ADB アプリ管理、ファイル転送、ミラーリングとスクリーンショット、モジュールセンター、ダウンロードゾーンとネットワーク修復、ColorOS ダウングレード |
| 自動化 | 統合 MCP stdio サービスと Agent フラッシュ Skill。外部 Agent から端末操作を呼び出せます |

ビジュアルフラッシュページは ADB または Fastboot で端末の現在のパーティションテーブルを読み込み、パーティションの読み戻し、選択パーティションの書き込み / 消去、GPT と rawprogram XML のエクスポートに対応します。書き込み前にパーティションテーブルを再読み込みしてシリアル番号を照合し、別の端末のパーティションデータを書き込まないようにします。

リポジトリ内の [Agent フラッシュ Skill](../skills/violet-toolbox-flash/SKILL.md) は MCP 対応の Agent クライアント向けで、接続方法、フラッシュ経路の選択、ツールパラメータ、確認ワード、長時間タスクのイベントポーリング、安全境界を説明しています。

## ダウンロードとインストール

最新のインストーラは [GitHub Releases](https://github.com/XiaoHuang-DEV/VioletToolBox-Plus/releases) からダウンロードしてください（ファイル名形式 `VioletToolBox-<バージョン>-x64-Setup.exe`）。リリースページにはインストーラと同梱ファイルを対象とした `SHA256SUMS.txt` もあり、`certutil -hashfile` または `sha256sum` で照合できます。

動作環境：

- Windows 10/11 x64
- Microsoft Edge WebView2 Runtime
- Qualcomm 9008 ドライバは機種ごとに用意してください
- Qualcomm 専用ツール `fh_loader.exe`、`QSaharaServer.exe` はインストールディレクトリの `Tools\` に配置します（EDL 機能）。`Neko.exe`、`NDM.exe` は `exe\` に配置します（ダウンロードゾーン）。インストーラには同梱されないため、不足ファイルは UI 上でインストール不完全の可能性として通知されます
- インストーラには .NET ランタイムが同梱されます。ソースから実行するには .NET 10 SDK と Node.js 22 が必要です

リリースパッケージにはプログラムの実行に必要なファイルのみが含まれ、ソースコード、ドキュメント、テスト、ビルドキャッシュ、リポジトリメタデータは含まれません。ファームウェアと ROM はリポジトリとインストーラでは提供されません。

## 安全境界

書き込み、消去、フォーマット、GPT / Super 操作の前に、[端末書き込みの安全](DEVICE-SAFETY.md) を読んでください。

- 重要パーティションと未知のパーティションへの書き込み・消去は既定で拒否します
- `persist`、`sns`、`secdata` の消去は拒否します。LUN0 のフォーマットも拒否します
- 破壊的操作には確認ワードの入力が必要で、送信時に再度検証されます
- OPLUS EDL で Firehose に入るには、プログラマ、ダイジェスト、署名ファイルが揃って必要です
- EDL の `patch*.xml` は `fh_loader` が直接実行し、項目ごとの意味検証は行いません。純正パッケージのみ使用してください

フラッシュにはリスクが伴います。操作前にデータをバックアップし、ファームウェア、機種、端末の状態が一致していることを確認してください。

## ソースからのビルド

```powershell
npm ci --prefix frontend
dotnet build VioletToolBox.sln -c Release
```

メイン出力は `src\bin\Release\net10.0-windows\VioletToolBox.exe` です。初回ビルド時にフロントエンドの依存関係をインストールし、`npm run build` が自動実行されます。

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

出力：`dist\installer\VioletToolBox-4.1.0-x64-Setup.exe`。パッケージスクリプトは `dist\publish` の発行ディレクトリのみを読み込み、リポジトリルートからはファイルを取りません。発行前に PDB、XML ドキュメント、ソース、プロジェクトファイル、マルチアーキテクチャランタイム、非中国語言語リソース、未使用の vendor スクリプトを除去し、発行ディレクトリにリポジトリディレクトリやビルドキャッシュが残っていないことを検証します。

リリースパッケージの規則と検証手順は [PACKAGING.md](PACKAGING.md) を参照してください。

## ドキュメント

すべてのドキュメントは読者とテーマ別に [ドキュメント目録](_index.md) にまとめられています。よく使われるもの：

- [端末書き込みの安全](DEVICE-SAFETY.md)
- [MCP 接続説明](MCP.md)
- [Agent フラッシュ Skill ガイド](../skills/violet-toolbox-flash/SKILL.md)
- [インストールとパッケージング](PACKAGING.md)
- [アーキテクチャ](ARCHITECTURE.md)
- [開発への参加](../CONTRIBUTING.md)

## ライセンス

GPL-3.0。[LICENSE](../LICENSE) を参照してください。上流の出典と年份は [NOTICE](../NOTICE)、同梱サードパーティコンポーネントと Qualcomm ツールの再配布制限は [THIRD_PARTY_NOTICES.md](../THIRD_PARTY_NOTICES.md) に記載されています。
