# AIUsageMonitor

**지금 쓸 수 있는 계정과 한도가 다시 채워지는 시간을 한눈에 확인하세요.**<br>
Windows와 macOS에서 Antigravity와 Codex 계정을 함께 볼 수 있습니다.

[English](README.md) · [사용 가이드](USAGE_GUIDE.md#한국어) · [업데이트 내역](RELEASE_NOTES.md) · [개발 문서](DEVELOPMENT.kr.md)

![작업실에서 계정별 플랜과 남은 한도를 비교하는 화면](Preview/ko/Workspace.png)

## 시작하기

1. **Windows**에서는 [릴리스](https://github.com/wenovaX/AIUsageMonitor/releases)에서 ZIP을 받아 압축을 풀고 `AIUsageMonitor.exe`를 실행하세요.<br>
   **Mac**에서는 [Mac 빌드 가이드](MAC_PORT.kr.md)를 따라 앱을 실행하세요.
2. **계정 관리 → 계정 추가**에서 서비스를 선택하고 로그인하세요. Codex는 Codex CLI가 필요합니다.
3. 카드를 누르면 한도별 초기화 시각과 서비스가 제공한 크레딧 잔액을 볼 수 있습니다.

![Codex 카드에서 5시간 한도와 주간 한도의 초기화 시각을 확인하는 화면](Preview/ko/Account-Details.png)

## 자주 쓰는 기능

- **보기 옵션**에서 유료 계정만 보거나 남은 한도순으로 정렬하세요. 검색어를 제외한 보기 설정은 저장됩니다.
- **설정**에서 자동 새로고침 주기와 Slack 알림을 선택하세요.
- **익명 표시**를 켜면 화면을 공유할 때 계정 이름과 이메일을 숨길 수 있습니다.

Windows에서는 Gemini API 키와 OpenAI API 프로젝트도 연결할 수 있습니다.<br>
업데이트할 때는 실행 파일 옆의 `userdata` 폴더를 그대로 두세요. 로그인 정보가 있어 공유하면 안 됩니다.

화면은 Windows에서 예시 계정으로 촬영했습니다. · [MIT 라이선스](LICENSE)
