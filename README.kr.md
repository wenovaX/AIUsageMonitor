# AIUsageMonitor

AI를 얼마나 더 쓸 수 있는지, 한도가 언제 다시 채워지는지 확인하세요.<br>
Antigravity·Codex·Cursor 계정을 한 화면에서 볼 수 있는 Windows 앱입니다.

[English](README.md) · [화면 가이드](USAGE_GUIDE.md#한국어) · [릴리스 노트](RELEASE_NOTES.md) · [개발 문서](DEVELOPMENT.kr.md)

## 주요 기능

- 원형 게이지로 남은 한도를 확인하세요.
- 서비스별로 계정을 묶거나 플랜과 남은 한도에 따라 정렬하세요.
- 카드를 눌러 초기화 시각과 크레딧을 확인하세요.
- Gemini API 키와 OpenAI API 프로젝트를 연결하세요.
- 자동 새로고침과 Slack 알림을 설정하세요.
- 다크 테마와 라이트 테마를 선택하세요.
- 화면을 공유할 때는 익명 표시를 켜세요.

## 화면 미리보기

v1.3.0 작업실에서 계정 한도와 API 프로젝트를 함께 볼 수 있습니다.<br>
화면 속 계정과 수치는 모두 예시입니다.

![원형 게이지로 남은 사용량을 표시하는 작업실](Preview/ko/Workspace.png)

Codex 카드를 누르면 5시간 한도와 주간 한도가 각각 언제 초기화되는지 볼 수 있습니다.

![계정 상세와 초기화 시각](Preview/ko/Account-Details.png)

## 시작하기

1. [GitHub Releases](https://github.com/wenovaX/AIUsageMonitor/releases)에서 ZIP을 다운로드합니다.
2. 압축을 풀고 `AIUsageMonitor.exe`를 실행합니다.
3. **계정 관리 → 계정 추가**에서 서비스를 고르고 로그인합니다.

| 서비스 | 준비할 것 |
| --- | --- |
| Antigravity | Google 계정 |
| Codex | Codex CLI와 ChatGPT 계정 |
| Cursor | 같은 PC에서 로그인한 Cursor 데스크톱 앱 |
| Gemini API | Google AI Studio API 키 |
| OpenAI API | 프로젝트 ID와 조직 Admin API 키 |

## 알아둘 점

- Antigravity 카드에는 Gemini의 5시간 한도와 주간 한도 중 확인된 값만 표시됩니다.<br>
  외부 모델 한도는 카드를 눌러 확인하세요.
- 구독 한도와 크레딧은 따로 표시합니다.
- 계정과 설정, Codex 로그인 정보는 실행 파일 옆 `userdata`에 저장됩니다.<br>
  앱을 옮기거나 백업할 때 이 폴더도 안전하게 보관하세요.

[MIT 라이선스](LICENSE)
