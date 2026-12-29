# Mac Catalyst 개발 가이드

[사용 가이드](USAGE_GUIDE.md#한국어) · [공통 개발 문서](DEVELOPMENT.kr.md)

Mac은 Antigravity와 Codex를 지원합니다. API 카드와 계정 파일 가져오기는 Windows에서 사용할 수 있습니다.

## Apple Silicon 빌드

.NET 10 SDK, Mac Catalyst 워크로드, Xcode가 필요합니다.<br>
프로젝트 루트에서 실행합니다.

```sh
dotnet build AIUsageMonitor.csproj -p:TargetFrameworks=net10.0-maccatalyst -f net10.0-maccatalyst -r maccatalyst-arm64 -c Debug
```

Debug 빌드는 `~/.local/bin/agy`가 있으면 Google 서명을 확인하고 앱에 포함합니다.<br>
Release 빌드는 `AgyCliPath`를 지정한 경우에만 포함합니다. CLI를 바꾸면 다시 빌드하세요.

```sh
dotnet publish AIUsageMonitor.csproj -p:TargetFrameworks=net10.0-maccatalyst -f net10.0-maccatalyst -r maccatalyst-arm64 -c Release -p:CreatePackage=false -p:AgyCliPath="$HOME/.local/bin/agy"
```

Release는 NativeAOT를 사용합니다. Mono로 비교하려면 `-p:PublishAot=false`를 추가합니다.<br>
새 저장 형식은 `Platforms/MacCatalyst/MacStorageJson.cs`에 등록합니다.

## Google 연결과 키체인

Mac Catalyst에서 Google 연결을 재실행 후에도 유지하려면 키체인 접근 그룹이 허용된 서명과 프로비저닝 프로파일이 필요합니다.
임시 서명 빌드는 Google 인증 정보를 메모리에만 보관하고 계정별 agy 로그인과 플랜은 유지합니다.
Google에서 잔액을 제공하지 않으면 크레딧 행은 숨깁니다.

## 빌드 캐시 정리

기본 Release 앱은 `build/development/AIUsageMonitor/bin/Release/`에 유지합니다.
Mac의 Debug 빌드, 테스트 출력, MSBuild 중간 파일은 모두 `build/temp/msbuild/`에 모입니다.
성능 비교용 빌드에는 `-p:BuildLane=benchmark`를 추가하세요. Release로 비교해도 기본 앱을 덮어쓰지 않습니다.

빌드가 끝난 뒤 프로젝트 루트에서 실행합니다. Python 3가 필요합니다.

```sh
./clean-build-mac.py --dry-run
./clean-build-mac.py
```

정리 범위는 `build/temp/` 전체입니다. `jobs/`와 `work/`의 임시 스크립트와 측정 결과도 삭제되므로 보관할 자료는 먼저 옮겨 두세요.
기본 Release는 실행 중에도 유지됩니다. 임시 폴더에서 실행한 앱은 종료한 뒤 정리하세요.
다음 빌드에서는 캐시를 다시 생성하므로 시간이 더 걸릴 수 있습니다.

## 창과 메뉴 막대

- 창을 닫아도 메뉴 막대에서 남은 한도를 확인하고 새로고침할 수 있습니다. 완전히 종료하려면 **앱 종료**를 선택합니다.
- 자동 새로고침은 설정한 주기를 따릅니다. 잠자기 중인 Mac을 깨우지 않습니다.
- macOS 13 이상에서는 설정에서 로그인 시 자동 실행을 켤 수 있습니다.
- `MenuBar.targets`가 AppKit 라이브러리를 빌드합니다. `MenuBar.m`과 `MacMenuBar.cs`는 표시할 정보와 명령만 주고받습니다.

## 카드 표시

- 새로고침 효과는 Core Animation에서 처리합니다. 카드마다 색상만 바꾸고 마스크 이미지는 공유합니다.
- 마우스를 올렸을 때의 안개 패턴은 Metal로 미리 만듭니다. 동작 줄이기 설정도 함께 확인하세요.

## 계정 연결

- Codex는 새 CLI 프로필에서 재로그인합니다. 이메일이 일치하고 계정 저장이 끝나면 이전 프로필을 교체합니다.
- 계정별 초기화 확인은 자동 새로고침 주기와 별개입니다. 주기를 바꿔도 초기화 타이머를 다시 만들지 않습니다.
- Antigravity는 Google 로그인 후 카드의 **agy 연결**에서 같은 계정을 선택합니다. Google API는 플랜과 크레딧을, [agy usage --json](https://antigravity.google/docs/cli/commands/usage/)은 한도를 확인합니다.
- CLI 호출 전후에 로그인 계정이 일치하는지 확인합니다. 조회에 실패하면 이전 한도를 유지합니다.
- Antigravity 프로필은 계정마다 HOME과 XDG 경로를 분리하고 `AGY_CLI_FORCE_FILE_TOKEN_STORAGE=1`을 사용합니다. CLI를 업데이트하면 이 동작을 다시 확인하세요.

## 저장 및 이전

설정의 **데이터 폴더 열기**에서 아래 폴더를 확인할 수 있습니다.<br>
인증 파일이 있으므로 공유하지 마세요.

```text
~/Library/Containers/com.wenovax.aiusagemonitor/Data/Library/Application Support/AIUsageMonitor/userdata/data/
```

- 계정을 삭제하면 남은 목록을 먼저 저장합니다. 삭제에 실패한 프로필은 다음 실행 때 다시 정리합니다.
- **모든 데이터 삭제 및 초기화**는 앱의 데이터와 자동 실행 등록을 삭제한 후 종료합니다. 터미널의 기본 로그인은 유지합니다.
- 이전 개발 빌드의 ID가 `com.companyname.aiusagemonitor`인 경우에만 아래 절차가 필요합니다.

1. 새 앱을 한 번 실행해 컨테이너를 만든 후 계정을 추가하지 않고 종료합니다. 이전 앱도 종료합니다.
2. 프로젝트 루트에서 `python3 scripts/migrate-mac-data.py`로 대상 폴더가 비어 있는지 확인합니다.
3. `python3 scripts/migrate-mac-data.py --apply`로 데이터를 옮깁니다.
4. 새 앱에서 계정 목록과 새로고침 결과를 확인합니다.
