# Release Notes

## v1.2.0

### English

- Workspace brings Antigravity, Codex, and Cursor into one view with circular quota gauges, search, filters, and service grouping. Sort by plan tier or show only known paid plans. Exhausted accounts stay at the end.
- The account detail drawer shows quota, reset times, credits, and Cursor Composer context when available. It animates between accounts and supports display-name edits, refresh, confirmed removal, and error details.
- Choose Light or Dark under Settings. The app remembers your choice and matches the title bar to the theme. The app and tray icons use a new gauge design.
- Right-click an account to refresh it. Cards show refresh progress and completion, and flag exhausted limits or limits that reset soon. An exhausted Codex weekly limit is treated as exhausted even if the 5-hour window has quota left.
- New Codex connections and reauthentication use separate Codex CLI profiles. Antigravity and Codex ask before opening the browser. Account import and export remain in the Workspace account menu.
- Slack notifications moved into Settings. About now documents the current connection and recovery flows.
- On launch, Workspace shows saved usage first. With automatic refresh enabled, it checks stale accounts one at a time. Manual refresh takes priority and shares any matching refresh already in progress. Cursor monthly reset times survive restart.
- The Windows release zip contains the standalone executable.

### 한국어

- Antigravity·Codex·Cursor를 원형 한도 게이지가 있는 작업실 한 화면으로 통합했습니다. 검색, 서비스별 보기, 플랜 등급순 정렬과 유료 플랜 필터를 제공합니다. 한도를 소진한 계정은 맨 뒤에 표시됩니다.
- 상세 패널에서 한도·초기화 시각·크레딧·Cursor Composer 컨텍스트를 확인할 수 있습니다. 계정을 바꾸면 패널이 전환되며, 표시 이름 변경, 개별 새로고침, 확인 후 계정 삭제와 오류 상세를 지원합니다.
- 설정에 라이트·다크 테마를 추가했습니다. 선택은 재시작 후에도 유지되며, 제목 표시줄에도 반영됩니다. 앱과 트레이에는 새 게이지 아이콘을 적용했습니다.
- 카드 우클릭으로 개별 새로고침을 실행할 수 있고, 카드에 진행 및 완료 상태와 한도 소진·복구 임박을 표시합니다. Codex 주간 한도가 소진되면 5시간 한도가 남아 있어도 소진으로 처리합니다.
- Codex 계정 연결과 재인증에 계정별 CLI 프로필을 사용합니다. Antigravity와 Codex는 브라우저를 열기 전에 확인합니다. 가져오기·내보내기는 작업실의 계정 관리 메뉴에 있습니다.
- Slack 알림을 설정에 통합하고, 정보 화면에 현재 계정 연결 및 재인증 방법을 반영했습니다.
- 시작하면 저장된 사용량을 먼저 표시합니다. 자동 새로고침을 켜면 오래된 계정을 한 개씩 갱신합니다. 수동 요청이 우선이고, 같은 계정의 갱신이 진행 중이면 그 결과를 공유합니다. Cursor 월간 초기화 시각은 재시작 후에도 유지됩니다.
- Windows 릴리스 ZIP에는 단독 실행 파일이 들어 있습니다.

## v1.1.0

### Added

- Added English and Korean UI languages, with an option to follow the system language.
- Re-adding an existing account updates its current entry instead of creating a duplicate.
- Added a confirmation step before account removal and a direct re-authentication action for authentication errors.
- Added an option to remove models marked missing by the latest successful model refresh.
- Added a configurable account refresh concurrency limit, defaulting to two accounts at a time.

### Improved

- Refreshed the dashboard with a new title logo, responsive virtualized account lists, and tabs that load on demand.
- Reorganized settings with consistent alignment and spacing, and improved the visibility and focus behavior of controls.
- Updated the SQLite native runtime to SQLitePCLRaw 3 and SQLite 3.53.4, removing the vulnerable 2.1.11 native package chain.

## 한국어

### 추가

- 한국어·영어 UI와 시스템 언어 설정을 추가했습니다.
- 이미 등록된 계정을 다시 추가하면 중복 생성하지 않고 기존 항목을 갱신합니다.
- 계정 삭제 전에 확인을 거치며, 인증 오류 상세 화면에서 바로 다시 인증할 수 있습니다.
- 최근 모델 목록 새로고침에서 감지되지 않은 모델을 정리하는 기능을 추가했습니다.
- 계정 새로고침 동시 처리 수를 설정하는 옵션을 추가했습니다. 기본값은 2개입니다.

### 개선

- 새 타이틀 로고와 반응형 가상화 계정 목록을 적용하고, 탭 화면은 필요할 때 생성하도록 개선했습니다.
- 설정 화면의 정렬과 여백을 통일하고, 조절 버튼의 가시성과 포커스 표시를 개선했습니다.
- 취약한 SQLite 2.1.11 네이티브 패키지 구성을 제거하고 SQLitePCLRaw 3 및 SQLite 3.53.4로 업데이트했습니다.
