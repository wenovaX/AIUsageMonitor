# Usage Guide

[English README](README.md) · [한국어 README](README.kr.md)

## Workspace

| Action | How |
| --- | --- |
| Add or import accounts | Manage accounts |
| See account details | Click a card |
| Refresh one account | Right-click the card → Refresh |
| Refresh all accounts | Manage accounts → Refresh all accounts |
| Find an account | Search, Filter, or Sort |
| Hide account details | Enable Anonymous |

Exhausted accounts appear at the end of their service group.<br>
Gemini API and OpenAI API cards appear alongside their related services.

## Reading the gauges

- Antigravity shows Gemini quota.<br>
  The details include other model quotas when available.
- Codex shows the time windows reported by the service.
- Cursor shows monthly requests.
- Gemini API cards show how many models the key lists.
- OpenAI API cards show project usage and costs.

0% means you have used up the limit for that period.<br>
Credits are shown separately when the service returns a balance.

## Settings

Choose your theme, automatic refresh interval, and optional Slack alerts.<br>
Use **Antigravity CLI → Check again** to check the installed CLI version.

![Settings in v1.3.0 with sample data](Preview/Guide/Settings.png)

## Trouble signing in?

Open **About** for connection steps.<br>
If a Codex sign-in expires, open the affected account and select **!** to see the error and sign in again.

## 한국어

### 작업실

| 기능 | 사용 방법 |
| --- | --- |
| 계정 추가·가져오기 | 계정 관리 |
| 상세 정보 | 카드 클릭 |
| 개별 새로고침 | 카드 우클릭 → 새로고침 |
| 전체 새로고침 | 계정 관리 → 모든 계정 새로고침 |
| 계정 찾기 | 검색·필터·정렬 |
| 계정 정보 숨기기 | 익명 표시 켜기 |

한도를 다 쓴 계정은 각 서비스 목록의 뒤에 표시됩니다.<br>
Gemini API와 OpenAI API 카드는 관련 서비스 목록에서 함께 볼 수 있습니다.

### 게이지 읽기

- Antigravity는 Gemini 한도를 표시합니다.<br>
  외부 모델 정보는 상세에서 확인할 수 있습니다.
- Codex는 서비스에서 제공하는 기간별 한도를 표시합니다.
- Cursor는 월간 요청 수를 표시합니다.
- Gemini API 카드에는 조회된 모델 수가 표시됩니다.
- OpenAI API 카드에는 프로젝트 사용량과 비용이 표시됩니다.

남은 한도가 0%이면 해당 한도를 모두 사용한 상태입니다.<br>
크레딧은 서비스가 잔액을 제공할 때 따로 표시됩니다.

### 설정

테마, 자동 새로고침 주기, Slack 알림을 설정할 수 있습니다.<br>
**Antigravity CLI → 다시 확인**을 누르면 설치된 CLI와 버전을 확인할 수 있습니다.

![v1.3.0 설정 화면 예시](Preview/ko/Settings.png)

### 로그인에 문제가 있다면?

**정보**에서 서비스 연결 방법을 확인하세요.<br>
Codex 로그인이 만료되면 해당 계정 상세의 **!** 버튼으로 오류를 확인하고 다시 로그인할 수 있습니다.
