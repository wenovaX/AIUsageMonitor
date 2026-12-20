# 개발 가이드

[English](DEVELOPMENT.md) · [사용자 README](README.kr.md)

## 기술 스택

.NET 10 · .NET MAUI · Windows / WinUI 3<br>
트레이에는 H.NotifyIcon을, Cursor의 로컬 상태 조회에는 SQLite를 사용합니다.

## 주요 구조

| 영역 | 주요 파일 |
| --- | --- |
| 시작 및 DI | `MauiProgram.cs`, `MainPage.xaml.cs` |
| 계정 관리 | `MainPage.Workspace.cs`, `MainPage.ApiProjects.cs`, `AccountFileService` |
| 새로고침 | `MainPage.Refresh.cs`, `RefreshCoordinator` |
| 서비스 조회 | `GoogleApiService`, `GoogleRadarService`, `AntigravityCliStatus`, `CodexCliService`, `CursorApiService`, `ApiProjectUsageService` |
| 저장 | `*AccountManagerService`, `TokenStorageService`, `AppDataPaths` |
| 화면 데이터 | `ProviderAccountCatalog`, `ProviderQuotaSummary`, `WorkspaceHomeViewModel` |
| UI | `WorkspaceHomeView`, `WorkspaceGaugeTile`, `WorkspaceGaugeDrawable`, `AppPalette` |
| 알림 | `AccountDigestCoordinator`, `NotificationService` |

서비스는 앱 수명 동안 공유하고, 작업실 ViewModel은 창에서 관리합니다.<br>
공통 게이지를 재사용하며 새로고침, 상세 열기 등 상태 변화에도 버튼과 카드 위치를 유지합니다.

## 한도와 새로고침

- Antigravity는 Google API로 계정 한도를 조회합니다.<br>
  CLI 로그인 계정과 일치하면 CLI 한도도 그룹·기간별로 합칩니다.
- Gemini 카드는 실제 제공된 5시간·주간 한도를 사용합니다.<br>
  기타 기간·외부 모델은 상세에 표시합니다.<br>
  유효한 한도 응답이 없으면 기존 정상 캐시를 보존합니다.
- Codex는 계정별 CLI 프로필로 계정 정보와 한도를 조회합니다.<br>
  기존 계정은 HTTP 조회도 지원합니다.
- API 프로젝트는 별도 카드를 사용합니다.<br>
  Gemini API 키는 모델 목록, OpenAI Admin API는 프로젝트 사용량과 비용을 조회합니다.
- `RefreshCoordinator`는 계정별 중복 요청을 합치고, 수동 요청을 먼저 처리하며, 동시 실행 수를 제한합니다.<br>
  서비스 대기열이 비면 성공한 결과를 저장합니다.

## 데이터 저장

```text
userdata/data/
  accounts.json
  codex_accounts.json
  cursor_accounts.json
  api-projects.json
  account_aliases.json
  tokens.json
  notification_settings.json
  codex-profiles/
```

- 실행 파일 옆에 데이터를 저장합니다.<br>
  인증 정보는 일반 계정 내보내기에서 분리하고 필요한 위치에서 암호화합니다.
- Codex CLI는 계정마다 별도의 `CODEX_HOME`과 임시 폴더를 사용합니다.<br>
  프로필이 없으면 다시 로그인해야 합니다.
- 로컬 암호화는 실수로 인한 노출을 줄입니다.<br>
  OS 계정과 `userdata` 폴더를 안전하게 관리하세요.
- 내부 메모, 인증 정보, 로그, 실사용 데이터, 빌드 산출물은 Git과 배포 파일에서 제외합니다.

## 빌드와 정리

.NET 10 SDK와 MAUI Windows workload가 필요합니다.

| 용도 | 명령 | 결과 위치 |
| --- | --- | --- |
| 개발 | `./build.ps1 -Target Development` | `build/development/` |
| 실기 테스트·단일 배포 | `./build.ps1 -Target Device` | `build/device/` |
| Microsoft Store | `./build.ps1 -Target Store` | `build/store/` |
| 미리보기 | `./build.ps1 -Target Preview` | `build/temp/preview/` |

실기 빌드는 단일 EXE와 ZIP을 만듭니다.

- 중간 산출물은 `build/temp/msbuild/`에 저장합니다.
- 빌드 작업마다 `build/temp/jobs/` 아래에 임시 폴더를 만듭니다.
- 임시 도구와 스크립트는 `build/temp/work/<task>/`에 둡니다.

Store 패키징에는 스토어 연결 정보가 필요합니다.<br>
제출 전에 패키지 앱의 데이터 저장 경로를 적용하고 별도 PC에서 MSIX를 확인합니다.

```powershell
./clean-build.ps1 -Target Cache
./clean-build.ps1 -Target Legacy -WhatIf
dotnet run --project tests/Localization.Tests/Localization.Tests.csproj -c Release
dotnet run --project tests/RefreshCoordinator.Tests/RefreshCoordinator.Tests.csproj -c Release
```

`Device`, `Store`, `All`을 선택하면 해당 결과 폴더도 정리합니다.<br>
`userdata`가 있는 폴더는 보존합니다.<br>
`build/` 전체는 Git과 publish 입력에서 제외합니다.

## 화면 캡처와 진단

`./build.ps1 -Target Preview`로 빌드한 뒤 결과 폴더에서 `.\AIUsageMonitor.exe --capture`를 실행합니다.<br>
앱이 더미 계정 화면 3장을 `documentation-preview-data/`에 저장하고 종료됩니다.<br>
영어 이미지를 복사한 뒤 `--capture --ko`로 한국어 화면을 저장합니다.<br>
한 화면만 저장하려면 `--capture` 없이 실행하고 **F8**을 누릅니다.

Debug 빌드의 기존 Codex HTTP 응답은 `AIUSAGEMONITOR_CODEX_RAW_LOG=1`로 확인할 수 있습니다.<br>
원본 로그는 로컬에만 보관합니다.
