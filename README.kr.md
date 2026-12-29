# AIUsageMonitor

**남은 한도를 보고, 쓸 계정을 골라 바로 작업을 시작하세요.**<br>
Windows와 macOS에서 Antigravity와 Codex 계정을 한눈에 볼 수 있습니다.

[English](README.md) · [사용 가이드](USAGE_GUIDE.md#한국어) · [v1.5.0 업데이트](RELEASE_NOTES.md#v150) · [개발 문서](DEVELOPMENT.kr.md)

![작업실에서 Antigravity와 Codex 계정별로 남은 한도와 초기화 시간을 비교하는 화면](Preview/ko/Workspace.png)

## 첫 계정 연결하기

1. **Windows**에서는 [릴리스](https://github.com/wenovaX/AIUsageMonitor/releases)에서 ZIP을 받아 압축을 풀고 `AIUsageMonitor.exe`를 실행하세요.<br>
   **Mac**에서는 [Mac 빌드 가이드](MAC_PORT.kr.md)를 따라 앱을 실행하세요.
2. **계정 관리 → 계정 추가**에서 서비스를 선택하고 로그인하세요.
3. 카드를 누르면 [정확한 초기화 시각과 크레딧 잔액](USAGE_GUIDE.md#카드-읽는-법)을 확인할 수 있습니다.

Codex는 Codex CLI가 필요합니다. Antigravity는 Windows에서 Google 계정으로, Mac에서 Antigravity CLI(`agy`)로 로그인합니다.

## 프로젝트 시작하기

Windows 데스크톱과 Mac 개인용 앱에서 **Codex 실행**이나 **agy 실행**을 누르면 선택한 계정으로 터미널이 열립니다.<br>
새 작업 공간이 필요하면 **바로 실행**을 누르세요. 같은 폴더를 다시 쓰려면 프로젝트로 저장하세요.

![즐겨찾기와 연결된 폴더를 확인하고 프로젝트별로 실행할 수 있는 화면](Preview/ko/Projects.png)

**Windows에서 업데이트할 때는** 앱을 종료하고 `AIUsageMonitor.exe`만 교체하세요.<br>
실행 파일 옆의 `userdata` 폴더에는 로그인 정보가 있으니 그대로 두고 다른 사람과 공유하지 마세요.

화면은 Windows에서 예시 데이터로 촬영했습니다. · [MIT 라이선스](LICENSE)
