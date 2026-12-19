**언어 / Languages:** [简体中文](../README.md) · [繁體中文](README.zh-TW.md) · [English](README.en.md) · [日本語](README.ja.md) · [हिन्दी](README.hi.md) · [Tiếng Việt](README.vi.md) · [한국어](README.ko.md)

# VioletToolBox-Plus

이 프로젝트는 [Smart-Paocai/VioletToolBox](https://github.com/Smart-Paocai/VioletToolBox)의 파생 프로젝트입니다. 원작자 Smart-Paocai와 프로젝트 기여자가 작성한 코드를 이어받아 개발하며, 독립적으로 새로 기획한 프로젝트가 아닙니다. 업스트림의 설계, 구현, 기기 조작 로직의 저작권은 원저자와 기여자에게 귀속됩니다. 본 프로젝트는 GPL-3.0으로 배포되며, 변경 내용은 [NOTICE](../NOTICE)를 참고하세요.

업스트림 대비 주요 개선:

- MCP stdio 서비스를 통합해 기기 조작을 통제된 도구로 노출하며, MCP 호환 Agent 클라이언트에서 연결할 수 있습니다
- WPF 호스트와 WebView2/React 인터페이스를 사용하며, 페이지는 Bridge를 통해 기기 기능을 통일된 방식으로 호출합니다. 상호작용과 상태 피드백을 제공합니다
- 배포 형태를 휴대용 패키지에서 일반 Windows 설치 앱으로 변경했습니다. 설치 마법사, 시작 메뉴·데스크톱 바로 가기, 제거 입구를 제공합니다
- 플래싱 경로에 독립적인 안전 게이트를 추가했습니다. 중요 파티션과 알 수 없는 파티션은 기본으로 거부하고, 파괴적 작업은 화면과 프로그램에서 이중 확인하며, 쓰기 전에 파티션 테이블을 다시 읽고 시리얼 번호를 대조합니다

Windows 10/11 x64용 Android 기기 플래싱·수리 도구입니다. Fastboot, ADB, TWRP, Qualcomm EDL 9008, OFP/OPS/Payload 언패킹, Super 복구, 모듈 설치, 화면 미러링, MCP 접속을 하나의 데스크톱 UI에 통합했습니다. 인터페이스는 간체중국어·English·日本語 전환을 지원하며, 언어 선택은 로컬 설정에 저장됩니다.

현재 버전: 4.1.0

## 기능

| 분류 | 기능 |
|---|---|
| 플래싱 | 기본 플래싱, 시각 플래싱(ADB / Fastboot 파티션 작업 영역), OPLUS Fastboot 플래싱, OPLUS EDL, 범용 EDL |
| 파티션·시스템 | Fastboot 파티션 읽기/쓰기, TWRP 플래싱·백업, GPT 슬롯, 파티션 백업·복원 |
| 펌웨어 처리 | OFP/OPS 언패킹, Payload 언패킹, Super 병합, 오프라인 패치 |
| 기기 관리 | ADB 앱 관리, 파일 전송, 미러링·스크린샷, 모듈 센터, 다운로드 존·네트워크 복구, ColorOS 다운그레이드 |
| 자동화 | 내장 MCP stdio 서비스와 Agent 플래싱 Skill. 외부 Agent로 기기 조작을 호출할 수 있습니다 |

시각 플래싱 페이지는 ADB 또는 Fastboot로 기기의 현재 파티션 테이블을 읽어 파티션 되읽기, 선택 파티션 쓰기·지우기, GPT 및 rawprogram XML 내보내기를 지원합니다. 쓰기 전에 파티션 테이블을 다시 읽고 시리얼 번호를 대조해, 한 기기의 파티션 데이터를 다른 기기에 쓰지 않도록 합니다.

저장소의 [Agent 플래싱 Skill](../skills/violet-toolbox-flash/SKILL.md)은 MCP 호환 Agent 클라이언트 대상으로 접속 방식, 플래싱 경로 선택, 도구 매개변수, 확인어, 장시간 작업 이벤트 폴링, 안전 경계를 설명합니다.

## 다운로드 및 설치

최신 설치 프로그램은 [GitHub Releases](https://github.com/XiaoHuang-DEV/VioletToolBox-Plus/releases)에서 내려받으세요(파일명 형식 `VioletToolBox-<버전>-x64-Setup.exe`). 릴리스 페이지에는 설치 프로그램과 묶음 파일을 대상으로 한 `SHA256SUMS.txt`도 제공되며, `certutil -hashfile` 또는 `sha256sum`으로 대조할 수 있습니다.

실행 환경:

- Windows 10/11 x64
- Microsoft Edge WebView2 Runtime
- Qualcomm 9008 드라이버는 기종별로 준비하세요
- Qualcomm 전용 도구 `fh_loader.exe`, `QSaharaServer.exe`는 설치 디렉터리의 `Tools\`에 넣습니다(EDL 기능). `Neko.exe`, `NDM.exe`는 `exe\`에 넣습니다(다운로드 존). 설치 프로그램에 묶이지 않으므로, 누락 파일은 UI에서 설치가 완전하지 않을 수 있다는 안내가 표시됩니다
- 설치 프로그램에는 .NET 런타임이 묶여 있습니다. 소스에서 실행하려면 .NET 10 SDK와 Node.js 22가 필요합니다

릴리스 패키지에는 프로그램 실행에 필요한 파일만 포함되며, 소스 코드, 문서, 테스트, 빌드 캐시, 저장소 메타데이터는 포함하지 않습니다. 펌웨어와 ROM은 저장소와 설치 프로그램에서 제공하지 않습니다.

## 안전 경계

쓰기, 지우기, 포맷, GPT / Super 작업 전에 [기기 쓰기 안전](DEVICE-SAFETY.md)을 읽으세요.

- 중요 파티션과 알 수 없는 파티션의 쓰기·지우기는 기본으로 거부합니다
- `persist`, `sns`, `secdata` 지우기는 거부합니다. LUN0 포맷도 거부합니다
- 파괴적 작업에는 확인어 입력이 필요하며, 제출 시 한 번 더 검증합니다
- OPLUS EDL에서 Firehose로 들어가려면 프로그래머, 다이제스트, 서명 파일이 함께 필요합니다
- EDL `patch*.xml`은 `fh_loader`가 직접 실행하며 항목별 의미 검증을 하지 않습니다. 순정 패키지만 사용하세요

플래싱에는 위험이 따릅니다. 작업 전 데이터를 백업하고 펌웨어, 기종, 기기 상태가 일치하는지 확인하세요.

## 소스에서 빌드

```powershell
npm ci --prefix frontend
dotnet build VioletToolBox.sln -c Release
```

주 산출물은 `src\bin\Release\net10.0-windows\VioletToolBox.exe`입니다. 첫 빌드 시 프런트엔드 의존성을 설치하고 `npm run build`가 자동으로 실행됩니다.

## 테스트

```powershell
dotnet test tests\VioletToolBox.Tests\VioletToolBox.Tests.csproj -c Release
cd frontend
npm run lint
npx tsc --noEmit
npm test
npm run build
```

## 패키징

```powershell
pwsh -ExecutionPolicy Bypass -File installer\build-installer.ps1
```

출력: `dist\installer\VioletToolBox-4.1.0-x64-Setup.exe`. 패키징 스크립트는 `dist\publish` 발행 디렉터리만 읽으며, 저장소 루트에서 파일을 가져오지 않습니다. 발행 전에 PDB, XML 문서, 소스, 프로젝트 파일, 다중 아키텍처 런타임, 비중국어 언어 리소스, 미사용 vendor 스크립트를 제거하고, 발행 디렉터리에 저장소 디렉터리나 빌드 캐시가 남아 있지 않은지 검증합니다.

릴리스 패키지 규칙과 검수 절차는 [PACKAGING.md](PACKAGING.md)를 참고하세요.

## 문서

전체 문서는 독자와 주제별로 [문서 목록](_index.md)에 정리되어 있습니다. 자주 사용하는 문서:

- [기기 쓰기 안전](DEVICE-SAFETY.md)
- [MCP 접속 안내](MCP.md)
- [Agent 플래싱 Skill 가이드](../skills/violet-toolbox-flash/SKILL.md)
- [설치와 패키징](PACKAGING.md)
- [아키텍처](ARCHITECTURE.md)
- [기여 참여](../CONTRIBUTING.md)

## 라이선스

GPL-3.0. [LICENSE](../LICENSE)를 참고하세요. 업스트림 출처와 연도는 [NOTICE](../NOTICE), 묶음 서드파티 구성 요소와 Qualcomm 도구의 재배포 제한은 [THIRD_PARTY_NOTICES.md](../THIRD_PARTY_NOTICES.md)에 나와 있습니다.
