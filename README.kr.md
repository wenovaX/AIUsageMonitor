# AIUsageMonitor

**Antigravity·Codex·Cursor** 계정의 남은 사용량과 초기화 시각을 한 화면에서 보는 Windows 앱입니다. 서비스별로 계정을 묶거나 검색할 수 있고, 카드를 누르면 자세한 정보가 열립니다.

[English](README.md) · [화면 가이드](USAGE_GUIDE.md#한국어) · [릴리스 노트](RELEASE_NOTES.md) · [개발 문서](DEVELOPMENT.kr.md)

## 화면 미리보기

아래 화면의 계정과 사용량은 모두 예시입니다.

![Antigravity·Codex·Cursor의 남은 사용량을 모아 본 작업실](Preview/Workspace.png)

![남은 요청 수와 초기화 시각, Cursor Composer 사용량을 보여주는 계정 상세](Preview/Account-Details.png)

## Windows에서 시작하기

1. [GitHub Releases](https://github.com/wenovaX/AIUsageMonitor/releases)에서 ZIP을 받아 압축을 풀고 `AIUsageMonitor.exe`를 실행합니다.
2. 작업실에서 **계정 관리 → 계정 추가**를 선택합니다. Antigravity는 Google 계정으로 로그인합니다. Codex는 **Codex CLI**를 사용할 수 있어야 하며, **브라우저 열기**를 눌러 로그인합니다. Cursor는 같은 PC의 **Cursor 데스크톱 앱**에 먼저 로그인합니다.
3. 카드를 누르면 상세 정보가 열리고, 우클릭하면 해당 계정만 새로고침할 수 있습니다. 전체 갱신은 **계정 관리 → 모든 계정 새로고침**에서 실행합니다.

## 알아둘 점

- **Antigravity**는 Gemini와 기타 모델의 한도를 따로 보여줍니다. 각 그룹은 서비스가 제공한 모델 중 가장 적게 남은 한도를 표시합니다.
- **정렬 → 플랜 등급순**으로 상위 플랜부터 보거나, **필터 → 유료 플랜만**으로 확인된 유료 계정만 볼 수 있습니다. 한도를 소진한 계정은 목록 맨 뒤에 표시됩니다.
- **설정** 상단에서 다크와 라이트를 바꿀 수 있습니다. 선택한 테마는 앱을 다시 열어도 유지됩니다.
- 화면을 공유할 때는 왼쪽 메뉴의 **익명 표시**를 켜세요. 선택 기능인 Slack 알림은 **설정 → 알림**에서 지정한 채널로 사용량 알림을 보냅니다.
- 앱 데이터, 설정, Codex 로그인 프로필은 실행 파일 옆 `userdata` 폴더에 저장됩니다. 앱을 옮기거나 백업할 때 이 폴더도 함께 보관하세요.

[MIT 라이선스](LICENSE)
