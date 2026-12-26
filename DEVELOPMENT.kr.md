# 개발 가이드

[English](DEVELOPMENT.md) · [사용자 README](README.kr.md)

## 구조

.NET 10과 .NET MAUI를 사용합니다. Windows는 WinUI 3, macOS는 [Mac Catalyst](MAC_PORT.kr.md)로 빌드합니다.

| 영역 | 주요 파일 |
| --- | --- |
| 시작과 계정 관리 | `MauiProgram.cs`, `MainPage.xaml.cs`, `MainPage.Workspace.cs` |
| 새로고침 | `MainPage.Refresh.cs`, `RefreshSchedule`, `RefreshCoordinator`, `NetworkWatcher` |
| 서비스 조회 | `GoogleRadarService`, `AntigravityCliStatus`, `CodexCliService`, `ApiProjectUsageService` |
| 저장 | `AppDataPaths`, `TokenStorageService`, `NotificationService`, `WorkspaceViewOptionsStore` |
| 화면 | `WorkspaceHomeViewModel`, `WorkspaceGaugeTile`, `WorkspaceGaugeDrawable`, [테마](Resources/Themes/README.md) |

## 로그인과 새로고침

- Codex는 새 CLI 프로필에서 로그인합니다. 이메일 확인과 계정 저장이 끝나야 기존 프로필을 교체합니다.
- 계정을 먼저 저장하고 첫 조회를 예약합니다. 연결이 끊겨도 계정 관리를 계속할 수 있습니다.
- `RefreshSchedule`은 주기 변경을 300ms 동안 모읍니다. 실행 중인 조회가 끝나면 새 주기를 적용합니다.
- `RefreshCoordinator`는 계정별 중복 요청을 합치고 수동 요청을 먼저 처리합니다. 연결이 3초간 안정되면 대기열을 재개합니다.
- Antigravity는 로그인 계정이 일치할 때만 CLI 결과를 합칩니다. 한도를 확인하지 못하면 이전 값을 유지합니다.
- 계정 정보 변경 시 `Invalidate(account)`, 목록 변경 시 `Clear()`로 화면 캐시를 갱신합니다.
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
  codex-profiles/
```

- `NotificationService`는 저장에 실패하면 최대 두 번 더 시도합니다. 실패가 계속되면 한 번 알리고 최신 변경을 다음 저장 또는 종료 때 다시 시도합니다.
- `workspace_view.json`에 필터, 정렬, 서비스별 묶기 설정을 저장합니다. 검색어는 저장하지 않습니다.
- Windows에서는 실행 파일 옆에 데이터를 저장합니다. Mac에서는 앱의 Application Support 폴더를 사용합니다.<br>
  인증 정보는 일반 계정 내보내기에서 분리하고 필요한 위치에서 암호화합니다.
- 앱 토큰과 Slack 인증값은 Windows 사용자 계정 또는 Mac Keychain으로 보호합니다.<br>
  기존 토큰은 읽고 검증한 뒤 새 형식으로 저장합니다. 이전 버전과 데이터 폴더를 공유하지 마세요.
- Slack 알림은 계정 번호로 표시합니다. 이메일과 닉네임은 보내지 않습니다.
- Device 빌드는 ZIP을 만들기 전에 verify-bundle.ps1로 EXE 내부를 확인합니다.
- Codex CLI는 계정마다 별도의 `CODEX_HOME`과 임시 폴더를 사용합니다.<br>
  프로필이 없으면 다시 로그인해야 합니다.
- 로컬 암호화는 실수로 인한 노출을 줄입니다.<br>
  OS 계정과 `userdata` 폴더를 안전하게 관리하세요.
- 내부 메모, 인증 정보, 로그, 실사용 데이터, 빌드 산출물은 Git과 배포 파일에서 제외합니다.

### Windows 갱신과 종료 기록

실행할 때마다 `userdata/diagnostics/`에 로그를 만듭니다. 최근 10회분을 보관합니다.<br>
연결이 끊기면 대기열을 멈춥니다. 연결이 3초 동안 유지되면 남은 갱신을 이어갑니다.<br>
전체 갱신은 완료 건수와 대상 건수를 남깁니다. 실패, 보류 또는 5초 이상 걸린 갱신은 서비스와 소요 시간도 남깁니다.<br>
시각은 UTC입니다. 종료 시 원인 확인을 위해 빌드 식별자, 종료·오류 코드와 앱 내부 코드 위치를 기록합니다.<br>
계정 정보, 경로, 예외 메시지, 원본 응답은 기록하지 않습니다.

- `active.log`는 실행 중인 기록입니다.
- `exit.log`는 프로세스 종료를 확인한 기록입니다. 창과 트레이의 종료 요청을 구분합니다.
- `fault.log`는 처리되지 않은 예외를 감지하고 종료한 기록입니다.
- `unknown.log`는 다음 실행 때 발견한 미완료 기록입니다. 강제 종료와 충돌을 구분할 수 없습니다.

## 빌드와 정리

.NET 10 SDK와 MAUI Windows workload가 필요합니다.

| 용도 | 명령 | 결과 위치 |
| --- | --- | --- |
| 개발 | `./build.ps1 -Target Development` | `build/development/` |
| 실기 테스트·단일 배포 | `./build.ps1 -Target Device` | `build/device/` |
| Microsoft Store | `./build.ps1 -Target Store` | `build/store/` |
| 미리보기 | `./build.ps1 -Target Preview` | `build/temp/preview/` |

실기 빌드는 `build/device/AIUsageMonitor.exe`와 `AIUsageMonitor.zip`을 교체합니다.<br>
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
dotnet run --project tests/Localization.Tests/Localization.Tests.csproj -c Release
dotnet run --project tests/RefreshCoordinator.Tests/RefreshCoordinator.Tests.csproj -c Release
dotnet run --project tests/SessionLog.Tests -c Release
dotnet run --project tests/Privacy.Tests -c Release
dotnet run --project tests/AccountCleanup.Tests -c Release
```

`Cache`는 개발 빌드와 임시 파일, 현재 사용자 임시 폴더의 미사용 앱 실행 캐시를 정리합니다.<br>
`Runtime`은 Windows 임시 폴더의 실행 캐시만 정리합니다. `Legacy`는 예전 날짜별 빌드를 정리합니다.<br>
`Device`, `Store`, `All`은 해당 결과 폴더도 정리합니다. 먼저 `-WhatIf`로 대상을 확인하세요.<br>
`userdata`가 있는 폴더와 실행 중인 앱의 캐시는 보존합니다.<br>
`build/` 전체는 Git과 publish 입력에서 제외합니다.

## 문서용 화면 캡처

실제 계정과 분리된 더미 데이터로 촬영합니다. 언어를 바꾸기 전에 PNG를 복사하세요.

```powershell
./build.ps1 -Target Preview
./run-build.ps1 -Target Preview -AppArgs '--capture','--guide'
./run-build.ps1 -Target Preview -AppArgs '--capture','--guide','--default','--light'
```

한국어 화면은 인수 끝에 `,'--ko'`를 추가합니다.<br>
결과는 `build/temp/preview/documentation-preview-data/`에 저장됩니다.
