# <img src="Resources/Brand/weave.svg" width="32" height="32" alt=""> AI Deck

**Windows와 macOS에서 Antigravity와 Codex의 남은 한도를 한눈에 확인하세요.**<br>
초기화 시간을 비교하고, 원하는 계정으로 프로젝트를 열거나 이전 대화를 이어가세요.

[English](README.md) · [사용 가이드](USAGE_GUIDE.md#한국어) · [v1.5.0 업데이트 소식](RELEASE_NOTES.md#v150) · [개발 문서](DEVELOPMENT.kr.md)

![작업실에서 Antigravity와 Codex 계정별로 남은 한도와 초기화 시간을 비교하는 화면](Preview/ko/Workspace.png)

## 첫 계정 연결하기

AIUsageMonitor를 쓰고 계신가요? [기존 로그인 정보를 유지하며 업데이트하세요](USAGE_GUIDE.md#aiusagemonitor에서-업데이트하기).

1. **Windows**에서는 [릴리스](https://github.com/wenovaX/AiDeck/releases)에서 ZIP을 받아 압축을 풀고 `AIDeck.exe`를 실행하세요. 이전 버전은 `AIUsageMonitor.exe`입니다.<br>
   **Mac**에서는 [Mac 빌드 가이드](MAC_PORT.kr.md)를 따라 앱을 실행하세요.
2. **계정 관리 → 계정 추가**에서 서비스를 선택하고 로그인하세요.
3. 카드를 누르면 [정확한 초기화 시각과 크레딧 잔액](USAGE_GUIDE.md#카드-읽는-법)을 확인할 수 있습니다.

Codex는 Codex CLI가 필요합니다. Antigravity는 Windows에서 Google 계정으로, Mac에서 Antigravity CLI(`agy`)로 로그인합니다.

## 프로젝트 시작하기

Windows 데스크톱이나 Mac 개인용 앱에서 계정 카드를 열고 **Codex 실행** 또는 **agy 실행**을 누르세요.<br>
새 작업 공간이 필요하면 **바로 실행**을, 같은 폴더를 다시 쓰려면 **프로젝트 만들기**를 선택하세요.

**프로젝트 → 기존 작업 가져오기**에서 Codex나 Antigravity로 최근에 쓴 폴더를 고르세요.<br>
이름과 경로를 확인하고 **저장**을 누르세요. 로그인 정보와 대화는 가져오지 않습니다.

- **이전 대화** — Codex나 agy에서 나눈 대화를 이어가세요. Codex에 다른 계정으로 로그인했다면 **맥락 이어가기**로 최근 문답을 새 대화에 담을 수 있습니다.
- **실행** — AI Deck에 등록한 계정을 고르세요. Windows에서는 [모델과 추론 수준](USAGE_GUIDE.md#windows-실행-옵션)도 선택할 수 있습니다.

Windows에서는 터미널을 열어 둔 채 한도를 새로고침할 수 있습니다.<br>
Mac 개인용 앱은 터미널이 닫힌 뒤 해당 계정의 한도를 갱신합니다.

![즐겨찾기와 연결된 폴더를 확인하고 프로젝트별로 실행할 수 있는 화면](Preview/ko/Projects.png)

화면은 Windows에서 예시 데이터로 촬영했습니다. · [MIT 라이선스](LICENSE)
