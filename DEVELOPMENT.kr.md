# AIUsageMonitor 개발자 문서

이 문서는 사용자용 README에 길게 넣기 어려운 구현 세부 사항을 정리합니다.

[English developer notes](DEVELOPMENT.md) · [사용자 README](README.kr.md)

## 범위

**AIUsageMonitor는 각 서비스에서 직접 사용하는 계정의 쿼터를 모니터링합니다.**

앱은 모니터링에 필요한 자격 정보를 보관하고,
provider endpoint를 호출한 뒤 반환된 사용량 상태를 화면에 표시합니다.<br>
실제 제품 사용과 계정 전환은 Google, ChatGPT/Codex, Cursor 안에서 직접 처리합니다.

## 기술 스택

- .NET 10
- .NET MAUI, 주 대상은 Windows
- Windows의 WinUI 3
- 트레이 연동용 `H.NotifyIcon`
- Cursor 로컬 상태 DB 읽기용 `Microsoft.Data.Sqlite`, SQLitePCLRaw 3, SourceGear native SQLite

## 주요 영역

- `MainPage.xaml`, `MainPage.xaml.cs`, `MainPage.Workspace.cs`는 앱 셸, 새로고침 대기열, 계정 작업을 담당합니다.
- `Views/WorkspaceHomeView.*`는 작업실, 보기 옵션, 하단 상세 패널, 서비스 바로가기를 관리합니다.
- `Services/ProviderAccountCatalog.cs`는 서비스별 계정 데이터를 작업실의 공통 형식으로 변환합니다. `Services/ProviderQuotaSummary.cs`는 Antigravity 한도를 집계하고, `Services/ProviderPlanTier.cs`는 알려진 플랜을 정렬과 필터에서 쓰는 등급으로 변환합니다.
- `Services/CodexCliService.cs`는 분리된 프로필에서 CLI 로그인, 계정 확인, 사용량 조회를 처리합니다.
- `Views/*TabView.xaml`: 설정과 정보 탭. `Views/NotificationSettingsSection.xaml`은 Slack 알림 설정을 담당합니다.
- `Views/WorkspaceGaugeTile.cs`: 공통 계정 카드와 한도 게이지, 새로고침 상태를 담당합니다.
- `Services/AppPalette.cs`는 라이트·다크의 역할별 색을 정의합니다. `Resources/Styles/MainPageResources.xaml`에서 작업실과 메뉴의 공용 스타일에 적용합니다.
- `Services/*ApiService.cs`: provider 요청과 응답 parsing
- `Services/*AccountManagerService.cs`: 계정 collection과 persistence
- `Services/TokenStorageService.cs`: 암호화된 모니터링 토큰 저장
- `Services/AppDataPaths.cs`: 실행 파일 기준 local path와 legacy migration
- `PlatformImplementations/WindowsController.cs`: window, tray, shutdown 처리

## UI 구조

- `MainPage`는 navigation shell과 단일 탭 콘텐츠 host를 관리합니다. 탭 화면은 처음 선택될 때 생성하고 이후 재사용하므로, 시작 시 모든 탭을 만들지 않으면서 탭 전환 후에도 화면 상태를 유지합니다.
- 작업실은 기본으로 전체 계정을 서비스별로 묶고 그룹 안에서 표시 이름순으로 정렬합니다. 그룹을 끄면 서비스 순을 선택할 수 있습니다. 플랜 등급순은 알려진 상위 등급부터 표시하며, 한도를 소진한 계정은 항상 맨 뒤에 둡니다.
- 하단 상세 패널은 계정 목록 위에 겹쳐 열립니다. 패널이 열리면 스크롤 콘텐츠 하단에 여백을 추가해 마지막 계정까지 도달할 수 있게 합니다. 오른쪽 바로가기의 표시 여부는 이 여백을 제외한 스크롤 길이로 판단하므로, 패널을 열어도 계정 그리드와 바로가기 위치가 유지됩니다. 표시 조건은 서비스 그룹 2개 이상과 화면 높이의 15% 또는 88 DIP 중 큰 값 이상의 스크롤 여유입니다.
- Antigravity·Codex·Cursor는 공통 게이지 카드와 하단 상세 패널을 사용합니다. Windows에서는 계정을 바꿀 때 이전 상세 패널을 메모리에 캡처해 전환 연출에 사용합니다.
- 테마는 `userdata/data/notification_settings.json`의 `ThemeCode`에 저장하며 기본값은 다크입니다. XAML은 `DynamicResource`를 사용하고, 캐시된 게이지와 상세 패널은 현재 위치에서 색을 갱신합니다.

## 로컬 데이터 경계

Runtime data는 실행 파일 옆에 둡니다.

```text
userdata/
  data/
    accounts.json
    codex_accounts.json
    cursor_accounts.json
    account_aliases.json
    tokens.json
    notification_settings.json
    codex-profiles/
```

중요한 동작:

- 토큰은 account JSON model에서 제외하고 `tokens.json`에 암호화해서 저장합니다.
- Cursor sensitive field는 저장 전에 암호화합니다.
- Codex 계정 추가와 재인증에는 CLI를 사용합니다. 기존 자격 정보는 이전 방식으로 등록한 계정의 쿼터 조회에 사용할 수 있습니다. 같은 이메일로 CLI에 로그인하면 기존 계정이 전환됩니다.
- CLI로 연결한 Codex 계정은 실행 파일 옆 `userdata/data/codex-profiles/<profile-id>/`를 `CODEX_HOME`과 SQLite 상태 경로로 사용합니다. CLI 임시 파일 경로는 해당 프로필의 `tmp/`입니다. 이 경로는 AIUsageMonitor가 실행한 Codex 프로세스에만 적용합니다.
- CLI가 해당 폴더의 `auth.json`을 관리합니다. AIUsageMonitor는 `account/read`와 `account/rateLimits/read`로 계정과 쿼터를 조회합니다. 계정 JSON 내보내기에는 프로필 ID만 들어가며, 다른 위치에서 가져올 때 프로필 폴더가 없으면 다시 로그인해야 합니다.
- 알려진 legacy AppData, SecureStorage, single-file extraction data는 발견 시 migration합니다.
- `userdata/`, `build/`, `bin/`, `obj/`는 Git에서 제외되어야 합니다.
- `userdata/`, `build/`, `tests/`, `.git/`, `.vs/`는 publish input에서도 제외되어야 합니다.

Local encryption은 실수로 인한 노출을 줄이는 장치입니다.<br>
이미 같은 OS user 권한으로 실행 중인 malware에 대한 방어책은 아닙니다.

실행 파일 옆 `userdata` 구조는 의도적인 risk-management 선택입니다.<br>
AppData 같은 system profile path는 편하지만 예측 가능한 위치입니다.<br>
침해 이후 session-adjacent app data를 확인, 이동, 백업, 삭제, 격리하기 쉽게 하려고
앱의 trust boundary를 실행 파일 옆에 보이게 둡니다.

## 새로고침 모델

- `RefreshCoordinator`가 창의 UI 스레드에서 대기열을 관리합니다. 같은 서비스와 계정 ID의 요청은 작업을 공유합니다. 수동 요청은 대기 중인 자동 요청을 승격하고 다음 빈 실행 슬롯을 우선 사용합니다.
- 시작 시 저장된 사용량을 먼저 표시합니다. 자동 새로고침을 켰을 때 시작·트레이 복귀·예약 시점에 오래된 계정만 갱신합니다. 자동 갱신은 전체 동시 실행 제한 안에서 한 계정씩 실행합니다.
- 각 시도는 취소와 시간 제한을 공유하고, 이전 시도의 정리가 끝난 뒤 재시도합니다. 계정 삭제와 재인증은 해당 계정의 갱신을, 가져오기는 해당 서비스의 갱신을 잠시 막습니다.
- 대기·진행 상태는 해당 카드만 갱신합니다. 서비스의 대기열이 비면 성공한 결과를 한 번에 저장합니다. 토큰은 묶어서 쓰고 JSON은 임시 파일에 쓰기가 끝난 뒤 교체합니다.
- 종료 시 새 요청을 막고 진행 중인 갱신, 배타 작업, 대기 중인 저장을 기다립니다. Codex는 CLI 실행 경로를 캐시하고 조회마다 계정별 `CODEX_HOME`을 사용합니다.

## 문서 스크린샷

Windows target을 별도 출력 폴더에 `-p:DocumentationPreview=true`로 publish합니다. 이 빌드는 메모리의 더미 계정만 표시하고 실제 계정 로드, 백그라운드 새로고침, 데이터 마이그레이션을 건너뜁니다. **F8**을 누르면 실행 파일 옆 `documentation-preview-data/`에 2배 해상도 PNG가 저장됩니다. 작업실과 상세 화면은 `Preview/`에, 설정 화면은 `Preview/Guide/`에 둡니다. 미리보기 빌드 다음에 Release를 만들 때는 빌드 중간 산출물을 정리한 뒤 시작합니다. 배포 스크립트는 미리보기 기능을 끕니다.

## Codex 진단

Debug 빌드에서 아래 환경 변수를 설정하면 기존 Codex HTTP 쿼터 조회 경로의 원본 JSON을 출력할 수 있습니다.

```text
AIUSAGEMONITOR_CODEX_RAW_LOG=1
```

Visual Studio `Windows Machine` profile은 이 변수를 활성화합니다.<br>
출력은 `Debug.WriteLine`을 통해 debugger로만 나갑니다.<br>
Release binary에서는 출력되지 않습니다.<br>
Authorization header와 access token은 logging하지 않습니다.

Codex 한도 라벨은 응답의 기간과 리셋 시각을 기준으로 표시합니다. CLI는 `windowDurationMins`와 `resetsAt`을 제공하고, 기존 HTTP 응답에는 `limit_window_seconds`가 포함될 수 있습니다.

## 빌드

기본 검증:

```powershell
dotnet restore
dotnet build AIUsageMonitor.csproj -f net10.0-windows10.0.19041.0 -c Release
dotnet run --project tests/Localization.Tests/Localization.Tests.csproj -c Release
dotnet run --project tests/RefreshCoordinator.Tests/RefreshCoordinator.Tests.csproj -c Release
```

단일 실행 파일 빌드:

```powershell
.\build-as-binary.bat
```

스크립트는 아래 결과물을 생성합니다.

```text
build/Release_yyyyMMdd_HHmmss/
  AIUsageMonitor.exe
  AIUsageMonitor-v{version}-win-x64-single-file-yyyyMMdd_HHmmss.zip
```

실행 파일에는 .NET과 Windows App SDK를 포함합니다. `UseMonoRuntime=false`로 CoreCLR을 사용하고 단일 파일 압축을 적용합니다.<br>
release zip 안에는 `AIUsageMonitor.exe` 하나만 들어갑니다.
스크립트는 타임스탬프가 붙은 경로로 바로 배포하며 기존 빌드 폴더와 실행 파일 옆 `userdata`를 보존합니다. 앱을 실행한 빌드·미리보기 폴더를 정리할 때도 `userdata`는 따로 보존합니다.

build artifact가 publish input에 들어가면 안 됩니다.<br>
`build/`가 default item discovery에 포함되면 이전 release zip이 다음 single-file executable 안에
다시 묶여 binary가 비정상적으로 커질 수 있습니다.

## 커밋 전 확인

- Windows Release target을 build합니다.
- `userdata`, raw log, token, `.vs`, `bin`, `obj`, `build`가 staged되지 않았는지 확인합니다.
- provider response model 변경과 UI 변경은 따로 검토합니다.
- raw diagnostic logging은 opt-in 상태를 유지합니다.
