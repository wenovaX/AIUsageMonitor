# AI Deck 개발 가이드

[English](DEVELOPMENT.md) · [사용자 README](README.kr.md)

## 구조

AI Deck은 .NET 10과 .NET MAUI를 사용합니다.<br>
Windows는 WinUI 3로 빌드합니다. macOS 빌드와 데이터 이전은 [Mac Catalyst 가이드](MAC_PORT.kr.md)를 참고하세요.

`AiDeck.csproj`를 사용하며, 루트 네임스페이스, 앱 ID, 인증 키와 데이터 경로는 유지합니다.<br>
기존 사용자는 [업데이트 안내](USAGE_GUIDE.md#aiusagemonitor에서-업데이트하기)를 따라 로그인 정보를 유지할 수 있습니다.

| 영역 | 주요 파일 |
| --- | --- |
| 시작과 계정 관리 | `MauiProgram.cs`, `MainPage.xaml.cs`, `MainPage.Workspace.cs` |
| 새로고침 | `MainPage.Refresh.cs`, `RefreshSchedule`, `RefreshCoordinator`, `NetworkWatcher` |
| 서비스 조회 | `GoogleRadarService`, `AntigravityCliStatus`, `CodexCliService`, `ApiProjectUsageService` |
| 프로젝트와 터미널 | `ProjectsTabView`, `ProjectStore`, `MainPage.Terminal.cs`, `DesktopTerminal` |
| 저장 | `AppDataPaths`, `TokenStorageService`, `NotificationService`, `WorkspaceViewOptionsStore` |
| 화면 | `WorkspaceHomeViewModel`, `WorkspaceGaugeTile`, `WorkspaceGaugeDrawable`, [테마](Resources/Themes/README.md) |

## OS별 화면 동작

선택, 검색, 정렬은 공통 화면에서 처리합니다. OS별 구현은 빌드할 때 `Platforms/Windows` 또는 `Platforms/MacCatalyst`에서 선택합니다.

| 바꿀 동작 | `PlatformAbstractions/` |
| --- | --- |
| 창 입력, 트레이, 메뉴 막대 | `IMainPagePlatform` |
| 탭 전환, 스크롤, 화면 밖 카드 일시 정지 | `IWorkspaceViewport` |
| 상세 패널, 계정별 실행 메뉴 | `IWorkspaceDetailPlatform` |
| 카드 표시, 애니메이션, 재사용 | `IWorkspaceTilePlatform` |
| 상세 패널과 팝업 전환 | `IWorkspaceMotion` |
| 설정 화면과 CLI 상태 확인 | `ISettingsViewPlatform` |

카드 크기와 간격은 `CardMetrics`, 전환 시간은 `CardMotion`에서 조정합니다.
두 OS가 한도 표시와 갱신 상태를 공유합니다. 애니메이션은 각 OS에서 그립니다.

## 프로젝트와 CLI 실행

Windows 비패키지 빌드(`WINDOWS_PROJECTS`)와 Mac 개인용 빌드(`MAC_PERSONAL`)는 프로젝트와 실행 절차를 공유합니다.<br>
Store 빌드에는 대화형 터미널 실행 기능이 없습니다.

- `MainPage.TerminalProject.cs`에서 계정과 폴더를 고릅니다. Windows는 첫 실행 때 agy를 연결할 수 있습니다. Mac은 먼저 agy를 연결하세요.
- `ProjectCatalog`는 프로젝트당 폴더 8개, 계정당 최근 프로젝트 8개까지 지원합니다. 폴더 없이 바로 실행하면 이력에 남지 않습니다.
- `ProjectMigration`은 연결된 프로필의 `.aiusage-projects.json`만 읽습니다. 소유자가 불분명한 이력은 건너뛰고 원본은 유지합니다.
- `ProjectStore`는 `projects-v1.json`에 버전 2 형식으로 저장합니다. 공용 프로젝트와 계정별 폴더 설정을 함께 담습니다.
- `DesktopTerminal`은 OS에 따라 `WindowsCliTerminal` 또는 `MacCliTerminal`을 호출합니다. 실행 중인 계정은 중복 실행, 재로그인, 삭제를 막습니다.
- CLI가 종료되면 온라인 상태에서 해당 계정을 갱신합니다. 프로젝트를 삭제해도 작업 파일은 남습니다.

### 최근 폴더와 이전 대화

- `WorkspaceDiscovery`는 로컬 폴더 기록을 읽습니다. 프로젝트를 저장해도 원래 로그인과 대화는 그대로 유지됩니다.
- **이전 대화**는 첫 번째 폴더만 조회합니다. 익명 모드에서는 폴더 가져오기와 이전 대화를 사용할 수 없습니다.
- **이어가기**는 현재 CLI 로그인으로 원래 대화를 엽니다. **맥락 이어가기**는 최근 문답을 최대 12쌍, 텍스트 24 KiB까지 새 Codex 대화에 담습니다. 파일과 도구 출력은 제외합니다.

### Windows 실행 옵션

- `MainPage.TerminalOptions.cs`는 모델 목록과 대화 이력을 차례로 읽습니다. 선택한 프로필과 첫 번째 폴더가 같은 대화만 표시합니다.
- `TerminalModel`은 지원하는 추론 수준을 낮은 순서로 정렬합니다. 모델을 바꾸면 단계를 초기화합니다. 목록을 읽지 못하면 CLI 기본값을 사용합니다.
- Codex는 `model/list`에서 지원 단계를 읽고 이번 실행에만 `model_reasoning_effort`를 지정합니다.
- agy는 `agy models` 결과를 모델별로 묶고 선택한 단계의 원본 ID를 `--model`로 전달합니다.
- Gemini API와 OpenAI API는 브라우저 로그인과 분리된 CLI 프로필을 각각 사용합니다.

## 로그인과 새로고침

- `BeginLoginWait`는 선택한 계정을 표시합니다. 익명 모드를 켜면 즉시 이름과 이메일을 숨깁니다. 대기 창을 닫으면 선택 정보를 지웁니다.
- Codex는 새 프로필에서 사용자와 작업 공간이 일치하는지 확인한 뒤 인증 정보를 바꿉니다. 저장에 실패하거나 저장 확정 전에 취소하면 기존 인증을 복원합니다.
- 기존 인증 파일이 없으면 카드에서 다시 로그인해 새 프로필을 연결합니다. 이전 대화는 원래 폴더에 남습니다.
- 계정을 먼저 저장하고 첫 조회를 예약합니다. 연결이 끊겨도 계정 관리를 계속할 수 있습니다.
- 시작할 때 Google과 Codex의 저장 ID를 함께 확인합니다. ID가 겹치면 해당 로그인 기록을 그대로 두고 갱신을 보류합니다.
- 이전 Codex 작업 공간의 로그인은 해당 계정에 같은 로그인 기록이 있을 때만 복구합니다.
- Google 백업의 플랜은 더 최근의 한도 정보와 함께 갱신합니다. 크레딧은 잔액을 확인한 시각으로 따로 비교합니다.
- `RefreshSchedule`은 각 계정의 마지막 갱신 시각을 기준으로 다음 조회를 예약합니다. 재시작해도 남은 시간만 기다립니다.
- 자동 갱신을 켜면 창을 숨겨도 트레이와 메뉴 막대에서 계속 갱신합니다. 숨긴 화면의 애니메이션은 멈춥니다.
- `RefreshCoordinator`는 계정별 중복 요청을 합치고 수동 요청을 먼저 처리합니다. 연결이 3초간 안정되면 대기열을 재개합니다.
- Windows는 기본 설치 폴더, 앱 폴더, `PATH` 순서로 agy를 찾습니다. 앱 옆의 `agy.exe`는 Google 서명이 필요합니다.
- 로그인 계정이 일치할 때만 CLI 한도를 반영합니다. Mac은 연결한 agy 프로필에서 한도를 읽고, Google을 추가로 연결하면 플랜과 잔액도 확인합니다.
- `agy usage --json`의 `command.data.groups[].buckets[]`에서 한도를 읽습니다. 빠진 기간만 기존 텍스트 응답에서 찾습니다.
- `loadCodeAssist`가 잔액을 알려주면 0도 그대로 표시합니다. Pro·Ultra 잔액이 빠지면 같은 계정의 agy 1.x(1.6.4 이상)에서 `/credits`로 확인합니다. 한도 비율은 크레딧으로 환산하지 않습니다.
- Windows에서 터미널이 열려 있어도 Codex는 기존 인증으로 한도를 읽고 Antigravity는 Google에 한도를 조회합니다. Mac 개인용은 사용 중인 계정만 갱신을 보류합니다.
- agy를 조회할 수 없을 때 Google이 Gemini 잔량만 보내면 저장된 초기화 시각을 비교합니다. 플랜 등급이 같고, 아직 지나지 않은 초기화 시각이 하나만 일치할 때 해당 기간에 새 잔량을 반영합니다.
- 갱신하지 못한 Gemini 한도는 **이전 값**으로 표시합니다. 한도가 초기화되거나 처음 조회한 뒤 5시간이 지나면 지웁니다. 주간 한도만 정상 수신하면 5h도 지웁니다.
- 기한이 지난 한도 정보는 알림에서 제외합니다. Slack 요약에는 이메일과 닉네임을 넣지 않습니다.
- 계정 정보 변경 시 `ProviderSnapshots.Invalidate(account)`, 목록 변경 시 `Clear()`로 화면 캐시를 갱신합니다.
- Windows는 보이는 카드의 타이머를 공유합니다. Mac은 Core Animation과 Metal을 사용합니다.

## 데이터 저장

```text
userdata/data/
  accounts.json
  codex_accounts.json
  api-projects.json
  account_aliases.json
  tokens.json
  notification_settings.json
  workspace_view.json
  projects-v1.json
  codex-profiles/
  agy-profiles/
  gemini-api-profiles/
  openai-api-profiles/
```

- `NotificationService`는 저장에 실패하면 최대 두 번 더 시도합니다. 실패가 계속되면 한 번 알리고 최신 변경을 다음 저장 또는 종료 때 다시 시도합니다.
- `workspace_view.json`에 필터, 정렬, 서비스별 묶기 설정을 저장합니다. 검색어는 저장하지 않습니다.
- Windows에서는 실행 파일 옆에 데이터를 저장합니다. Mac의 기본 위치는 Application Support입니다. 개인용 Release는 저장 위치를 바꿀 수 있습니다.<br>
  인증 정보는 일반 계정 내보내기에서 분리하고 필요한 위치에서 암호화합니다.
- 앱 토큰과 Slack 인증값은 Windows 사용자 계정 또는 Mac Keychain으로 보호합니다.<br>
  기존 토큰은 읽고 검증한 뒤 새 형식으로 저장합니다. 이전 버전과 데이터 폴더를 공유하지 마세요.
- 폴더를 고르지 않은 작업은 사용자 홈의 `AIUsageMonitor Workspaces`에 저장합니다. 앱 데이터를 옮겨도 이 폴더는 그대로 둡니다.
- Codex CLI는 계정마다 별도의 `CODEX_HOME`과 임시 폴더를 사용합니다.<br>
  프로필이 없으면 다시 로그인해야 합니다.
- 로컬 암호화는 실수로 인한 노출을 줄입니다.<br>
  OS 계정과 `userdata` 폴더를 안전하게 관리하세요.
- 내부 메모, 인증 정보, 로그, 실사용 데이터, 빌드 산출물은 Git과 배포 파일에서 제외합니다.

### Windows 갱신과 종료 기록

실행할 때마다 `userdata/diagnostics/`에 로그를 만듭니다. 최근 10회분을 보관합니다.<br>
전체 갱신은 `completed`에 성공 건수와 전체 대상 수를 기록합니다. `skipped`는 건너뛴 수, `busy`는 그중 사용 중인 수입니다.<br>
실패, 보류 또는 5초 이상 걸린 갱신은 서비스와 소요 시간도 남깁니다.<br>
`AgyTiming`은 Antigravity 조회에 걸린 시간을 밀리초로 기록합니다. 건너뛴 단계는 `-1`입니다.<br>
전체 시간은 `totalMs`로 확인하세요. `cliMs` 안에서 한도 조회(`usageMs`)와 잔액 조회(`creditsMs`)가 동시에 진행될 수 있습니다.<br>
`ok=1`은 갱신 결과를 계정에 반영했다는 뜻입니다. Google 한도, 크레딧, CLI 결과는 각각 `models`, `credits`, `cli`에서 확인하세요.<br>
`Skipped`는 조회 대상이 아닌 경우입니다. `Timeout`은 시간 초과, `AuthRequired`는 로그인 확인이 필요한 경우입니다.<br>
시각은 UTC입니다. 종료 시 원인 확인을 위해 빌드 식별자, 종료·오류 코드와 앱 내부 코드 위치를 기록합니다.<br>
화면 갱신 중 처리한 오류는 `UiCallbackFailed`와 작업 종류로 표시합니다. 이 기록만으로 앱이 종료됐다고 판단할 수는 없습니다.<br>
저장소를 열지 못하면 시작을 멈추고 안내합니다. 로그 폴더도 열 수 없으면 기록은 남지 않습니다.<br>
계정 정보, 경로, 예외 메시지, 원본 응답은 기록하지 않습니다.

- `active.log`는 실행 중인 기록입니다.
- `exit.log`는 프로세스 종료를 확인한 기록입니다. 창과 트레이의 종료 요청을 구분합니다.
- `fault.log`는 처리되지 않은 예외를 감지하고 종료한 기록입니다.
- `unknown.log`는 다음 실행 때 발견한 미완료 기록입니다. 강제 종료와 충돌을 구분할 수 없습니다.

## Windows 빌드와 정리

.NET 10 SDK와 MAUI Windows workload가 필요합니다.

| 용도 | 명령 | 결과 위치 |
| --- | --- | --- |
| 개발 | `./build.ps1 -Target Development` | `build/development/` |
| 실기 테스트·단일 배포 | `./build.ps1 -Target Device` | `build/device/` |
| Microsoft Store | `./build.ps1 -Target Store` | `build/store/` |
| 미리보기 | `./build.ps1 -Target Preview` | `build/temp/preview/` |

Device 빌드는 ZIP을 만들기 전에 `verify-bundle.ps1`로 EXE 내부를 확인합니다.<br>
Windows는 `AIDeck.exe`와 내부 `AIDeck.pri` 이름이 일치해야 실행됩니다. 빌드한 EXE 이름은 바꾸지 마세요.<br>
`build/device/AIDeck.exe`와 `build/device/AIDeck.zip`을 교체합니다.<br>
ZIP에는 EXE 하나만 들어갑니다. 이전 버전이 필요하면 빌드 전에 따로 보관하세요.

`./run-build.ps1 -Target Device`로 실행하면 압축 해제 파일을 `build/temp/runtime/`에 둡니다.<br>
EXE를 직접 열면 .NET이 Windows 임시 폴더를 사용합니다.

- 중간 산출물은 `build/temp/msbuild/`에 저장합니다.
- 빌드 작업마다 `build/temp/jobs/` 아래에 임시 폴더를 만듭니다.
- 임시 도구와 스크립트는 `build/temp/work/<task>/`에 둡니다.

Store 패키징에는 스토어 연결 정보가 필요합니다.<br>
제출 전에 패키지 앱의 데이터 저장 경로를 적용하고 별도 PC에서 MSIX를 확인합니다.

```powershell
./clean-build.ps1 -Target Cache
./clean-build.ps1 -Target Legacy -WhatIf
```

`Cache`는 개발 빌드와 임시 파일, 현재 사용자 임시 폴더의 미사용 앱 실행 캐시를 정리합니다.<br>
`Runtime`은 Windows 임시 폴더의 실행 캐시만 정리합니다. `Legacy`는 예전 날짜별 빌드를 정리합니다.<br>
`Device`, `Store`, `All`은 해당 결과 폴더도 정리합니다. 먼저 `-WhatIf`로 대상을 확인하세요.<br>
`userdata`가 있는 폴더와 실행 중인 앱의 캐시는 보존합니다.<br>
`build/` 전체는 Git과 publish 입력에서 제외합니다.

## 회귀 테스트

프로젝트 루트에서 PowerShell로 실행합니다. 건너뛴 검사는 각 테스트의 출력에서 확인하세요.

```powershell
foreach ($test in Get-ChildItem -Path 'tests/*.Tests/*.csproj') {
    dotnet run --project $test.FullName -c Release
    if ($LASTEXITCODE -ne 0) { throw $test.Name }
}
```

콘솔 테스트는 Windows에서, 저장소 전체 테스트는 macOS에서 실행하세요.<br>
창 포커스가 바뀌면 메뉴가 닫히므로 콘솔 테스트를 끝낸 뒤 화면을 검사하세요.

## 문서용 화면 캡처

실제 계정과 분리된 예시 계정과 프로젝트로 촬영합니다. 다시 촬영하면 같은 이름의 PNG를 덮어씁니다.

```powershell
./build.ps1 -Target Preview
./run-build.ps1 -Target Preview -AppArgs '--capture','--guide','--check-launch','--check-login'
# 라이트 화면을 찍기 전에 다크 화면을 복사하세요.
./run-build.ps1 -Target Preview -AppArgs '--capture','--guide','--default','--light'
```

촬영할 때마다 `build/temp/preview/documentation-preview-data/`에서 결과를 복사하세요. 한국어는 두 실행 명령 끝에 각각 `,'--ko'`를 추가합니다.<br>
영어 기본 화면은 `Preview/`, 영어 팝업과 설정은 `Preview/Guide/`에 저장합니다. 한국어 이미지는 모두 `Preview/ko/`에 저장합니다.

| 테마 | 기본 화면 | 팝업과 설정 |
| --- | --- | --- |
| 다크 | `Workspace.png`, `Projects.png` | `Launch-Agy-Medium.png` → `Launch-Options.png`, `LoginTarget.png` → `Login-Target.png` |
| 라이트 | `Account-Details.png` | `Guide-Settings.png` → `Settings.png` |

`--check-launch`는 추론 단계와 배치를, `--check-login`은 선택 계정과 익명 모드, 신규 로그인 화면을 검사합니다.<br>
전체 화면 검사는 미리보기 EXE에 `--capture --ko --default --check-cards --check-projects --check-sheets --check-tray --check-activation --check-launch --check-login`을 붙여 실행하세요.<br>
작은 창은 `--default`를 `--minimum`으로 바꿉니다.
