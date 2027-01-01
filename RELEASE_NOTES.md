# Release Notes

## Unreleased

### English

**AIUsageMonitor is now AI Deck.** [Keep your accounts when updating](USAGE_GUIDE.md#updating-from-aiusagemonitor).

- See which account to use when the browser asks you to sign in again.
- On Windows, [choose a model and reasoning effort](USAGE_GUIDE.md#launch-options-on-windows) separately. Start a new chat or return to one from the same account and folder.
- Refresh limits on Windows without closing your terminal. Antigravity can now update the weekly balance when Google confirms the same reset time.
- Run Codex with a standard OpenAI API key or agy with a Gemini API key on Windows. API charges are separate from subscriptions.

### 한국어

**AIUsageMonitor의 새 이름은 AI Deck입니다.** [기존 로그인 정보를 유지하며 업데이트하세요](USAGE_GUIDE.md#aiusagemonitor에서-업데이트하기).

- 다시 로그인할 때 대기 창에서 연결할 계정을 확인할 수 있습니다.
- Windows에서 [모델과 추론 수준을 따로 고를 수 있습니다](USAGE_GUIDE.md#windows-실행-옵션). 새 대화를 시작하거나 같은 계정과 폴더의 이전 대화를 이어가세요.
- Windows에서 터미널을 닫지 않고 한도를 새로고침할 수 있습니다. Google이 알려 준 초기화 시각이 기존 주간 한도와 일치하면 Antigravity의 주간 잔량도 갱신됩니다.
- Windows에서 일반 OpenAI API 키로 Codex를, Gemini API 키로 agy를 실행할 수 있습니다. API 사용료는 구독료와 별도입니다.

## v1.5.0

### English

- Start Codex or Antigravity from an account card on Windows desktop or Mac Personal. Each account keeps its own sign-in.
- Save a project with up to eight folders, or choose **Quick start** for a fresh workspace.
- See separate five-hour and weekly limits when Antigravity reports them. If a refresh fails, labels tell you which limits or credits came from an earlier check.
- On Mac Personal, you can now keep your data beside the app or in a folder you choose.

### 한국어

- Windows 데스크톱과 Mac 개인용 앱에서 계정 카드를 눌러 Codex나 Antigravity를 실행할 수 있습니다. 로그인은 계정마다 따로 유지됩니다.
- 프로젝트에 폴더를 최대 8개까지 저장할 수 있습니다. 새 작업 공간에서 시작하려면 **바로 실행**을 누르세요.
- Antigravity가 제공하는 5시간 한도와 주간 한도를 구분해 보여줍니다. 새로고침에 실패하면 이전 한도나 잔액에 표시가 붙습니다.
- Mac 개인용 앱에서는 데이터를 앱 옆이나 원하는 폴더에 저장할 수 있습니다.

## v1.4.0

### English

- See remaining limits and reset countdowns together on Windows and Mac. Plan colors help distinguish accounts.
- Pick up where you left off. Filters, sorting, and grouping are saved, and refreshes resume after a connection loss.
- Sign in to Codex again without losing the previous session if the new sign-in fails.
- On Windows, opening the app again brings the existing window forward. Cursor monitoring has been removed.

### 한국어

- Windows와 Mac에서 남은 한도와 초기화까지 남은 시간을 한눈에 볼 수 있습니다. 플랜마다 게이지 색상이 다릅니다.
- 필터, 정렬, 서비스별 보기 설정을 기억합니다. 인터넷이 다시 연결되면 멈췄던 갱신을 이어갑니다.
- Codex 재로그인에 실패해도 기존 로그인 정보를 유지합니다.
- Windows에서 앱을 다시 실행하면 기존 창이 앞으로 나옵니다. Cursor 모니터링 지원은 종료했습니다.

## v1.3.0

### English

- See the model count for each Gemini API key and the request count and cost for each OpenAI project.
- Find API cards alongside their related accounts in the workspace.
- Check Gemini’s 5-hour and weekly limits when available.<br>
  Open the card for other model limits and credits.
- Keep the last known limits when a refresh returns no usable data.
- Check the installed Antigravity CLI version in Settings.

### 한국어

- Gemini API 키로 조회한 모델 수와 OpenAI 프로젝트의 요청 수 및 비용을 확인할 수 있습니다.
- 작업실에서 각 서비스의 계정과 API 카드를 함께 볼 수 있습니다.
- Gemini의 5시간 한도와 주간 한도 중 확인된 값만 표시합니다.<br>
  카드를 누르면 외부 모델 한도와 크레딧도 볼 수 있습니다.
- 새로고침으로 한도를 확인할 수 없으면 이전 값을 유지합니다.
- 설정에서 Antigravity CLI 설치 여부와 버전을 확인할 수 있습니다.

## v1.2.0

### English

- Workspace brings Antigravity, Codex, and Cursor into one view with circular quota gauges, search, filters, and service grouping.<br>
  Sort by plan tier or show only known paid plans.<br>
  Exhausted accounts stay at the end.
- The account detail drawer shows quota, reset times, credits, and Cursor Composer context when available.<br>
  It animates between accounts and supports display-name edits, refresh, confirmed removal, and error details.
- Choose Light or Dark under Settings.<br>
  The app remembers your choice and matches the title bar to the theme.<br>
  The app and tray icons use a new gauge design.
- Right-click an account to refresh it.<br>
  Cards show refresh progress and completion, and flag exhausted limits or limits that reset soon.<br>
  An exhausted Codex weekly limit is treated as exhausted even if the 5-hour window has quota left.
- New Codex connections and reauthentication use separate Codex CLI profiles.<br>
  Antigravity and Codex ask before opening the browser.<br>
  Account import and export remain in the Workspace account menu.
- Slack notifications moved into Settings.<br>
  About now documents the current connection and recovery flows.
- On launch, Workspace shows saved usage first.<br>
  With automatic refresh enabled, it checks stale accounts one at a time.<br>
  Manual refresh takes priority and shares any matching refresh already in progress.<br>
  Cursor monthly reset times survive restart.
- The Windows release zip contains the standalone executable.

### 한국어

- Antigravity·Codex·Cursor를 원형 한도 게이지가 있는 작업실 한 화면으로 통합했습니다.<br>
  검색, 서비스별 보기, 플랜 등급순 정렬과 유료 플랜 필터를 제공합니다.<br>
  한도를 소진한 계정은 맨 뒤에 표시됩니다.
- 상세 패널에서 한도·초기화 시각·크레딧·Cursor Composer 컨텍스트를 확인할 수 있습니다.<br>
  계정을 바꾸면 패널이 전환되며, 표시 이름 변경, 개별 새로고침, 확인 후 계정 삭제와 오류 상세를 지원합니다.
- 설정에 라이트·다크 테마를 추가했습니다.<br>
  선택은 재시작 후에도 유지되며, 제목 표시줄에도 반영됩니다.<br>
  앱과 트레이에는 새 게이지 아이콘을 적용했습니다.
- 카드 우클릭으로 개별 새로고침을 실행할 수 있고, 카드에 진행 및 완료 상태와 한도 소진·복구 임박을 표시합니다.<br>
  Codex 주간 한도가 소진되면 5시간 한도가 남아 있어도 소진으로 처리합니다.
- Codex 계정 연결과 재인증에 계정별 CLI 프로필을 사용합니다.<br>
  Antigravity와 Codex는 브라우저를 열기 전에 확인합니다.<br>
  가져오기·내보내기는 작업실의 계정 관리 메뉴에 있습니다.
- Slack 알림을 설정에 통합하고, 정보 화면에 현재 계정 연결 및 재인증 방법을 반영했습니다.
- 시작하면 저장된 사용량을 먼저 표시합니다.<br>
  자동 새로고침을 켜면 오래된 계정을 한 개씩 갱신합니다.<br>
  수동 요청이 우선이고, 같은 계정의 갱신이 진행 중이면 그 결과를 공유합니다.<br>
  Cursor 월간 초기화 시각은 재시작 후에도 유지됩니다.
- Windows 릴리스 ZIP에는 단독 실행 파일이 들어 있습니다.

## v1.1.0

### English

#### Added

- Added English and Korean UI languages, with an option to follow the system language.
- Re-adding an existing account updates its current entry instead of creating a duplicate.
- Added a confirmation step before account removal and a direct re-authentication action for authentication errors.
- Added an option to remove models marked missing by the latest successful model refresh.
- Added a configurable account refresh concurrency limit, defaulting to two accounts at a time.

#### Improved

- Refreshed the dashboard with a new title logo, responsive virtualized account lists, and tabs that load on demand.
- Reorganized settings with consistent alignment and spacing, and improved the visibility and focus behavior of controls.
- Updated the SQLite native runtime to SQLitePCLRaw 3 and SQLite 3.53.4, removing the vulnerable 2.1.11 native package chain.

### 한국어

#### 추가

- 한국어·영어 UI와 시스템 언어 설정을 추가했습니다.
- 이미 등록된 계정을 다시 추가하면 중복 생성하지 않고 기존 항목을 갱신합니다.
- 계정 삭제 전에 확인을 거치며, 인증 오류 상세 화면에서 바로 다시 인증할 수 있습니다.
- 최근 모델 목록 새로고침에서 감지되지 않은 모델을 정리하는 기능을 추가했습니다.
- 계정 새로고침 동시 처리 수를 설정하는 옵션을 추가했습니다.<br>
  기본값은 2개입니다.

#### 개선

- 새 타이틀 로고와 반응형 가상화 계정 목록을 적용하고, 탭 화면은 필요할 때 생성하도록 개선했습니다.
- 설정 화면의 정렬과 여백을 통일하고, 조절 버튼의 가시성과 포커스 표시를 개선했습니다.
- 취약한 SQLite 2.1.11 네이티브 패키지 구성을 제거하고 SQLitePCLRaw 3 및 SQLite 3.53.4로 업데이트했습니다.
