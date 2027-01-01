# Using AIUsageMonitor

[English README](README.md) · [한국어](#한국어) · [한국어 README](README.kr.md)

## Read a card

**Cedar** has **78%** of its five-hour allowance left. **42m** means it resets in 42 minutes.<br>
The weekly limit resets separately. Select the card for exact times.

![Cedar’s five-hour and weekly limits, reset times, and credit balance](Preview/Account-Details.png)

- **Antigravity** shows Gemini limits. Open the card for other models and any credit requirements.
- **Codex** shows the limits reported for that account. **D-3** means the reported subscription period ends in three days.
- **Cached** and **Previous balance** mark older readings. Limits and credits can update at different times. On Mac, Antigravity hides the balance if it cannot verify it.

## Connect and manage accounts

Open **Manage accounts → Add Account** and choose a service.

| Service | What you need |
| --- | --- |
| Codex | The Codex CLI. Sign in through the browser when prompted. |
| Antigravity on Windows | Sign in with Google. Choose **Later** to monitor usage without linking the Antigravity CLI (`agy`). |
| Antigravity on Mac | Sign in to `agy`. For plan and credit details, open the card and choose **More info → Link Google**. |
| Gemini API on Windows | An API key shows the available model count. It does not show usage or billing. |
| OpenAI API on Windows | A project ID and an organization Admin API key let you check requests and costs. |

If Mac shows a temporary Google connection, it lasts until you quit. Your agy sign-in stays active.

- **Find** — Search by name or service. **View** remembers filters, sorting, and grouping. Search text clears when you quit.
- **Refresh** — Press **F5** on either platform. You can also use **Ctrl+R** on Windows or **⌘R** on Mac. Right-click a card to refresh just that account.
- **Reconnect** — On Windows, right-click an Antigravity card to link agy. If **Relink agy** appears, sign in again with the same account. On a Codex card, select **!** to sign in again.
- **Remove** — Right-click the card, choose removal, and confirm.

## Projects and terminals

Use the Windows desktop ZIP or Mac Personal build. Install the CLI you want to run.

1. Open an account card and choose **Run Codex** or **Run agy**. If Windows asks you to link agy, sign in with the same Google account.
2. Choose **Quick start** for a new workspace. To save a project, choose **New project** and give it a name. You can add up to eight folders.
3. To return later, open [**Projects**](Preview/Projects.png), select **Run**, and choose an account. Review the folders before starting. The agent can change files in them.

With account details open, press **Ctrl+Shift+T** on Windows or **⇧⌘T** on Mac to choose a project.<br>
A terminal can stay open after you quit the app. Close it before starting another session with that account.

Use **Open workspaces** to find files created without a selected folder.<br>
Deleting a project keeps your files. **Anonymous** hides account names and email addresses. Project names, descriptions, and folder names stay visible.

## Settings

Choose a theme, set a refresh interval, or enable Slack alerts.<br>
Pending refreshes resume once your connection stabilizes.

![Windows settings for theme, background refresh, and notifications](Preview/Guide/Settings.png)

**Windows** — Right-click the tray icon to check limits or refresh accounts. In Settings, **Check again** looks for agy and refreshes Antigravity accounts if it finds the CLI.

**Mac Personal** — Open **Settings → Data location**. **Default** uses Application Support. **Portable** keeps `userdata` beside the app. **Custom** uses a folder you choose.<br>
Close terminals launched from the app before moving the data. The app restarts after the move. Keep this folder private and reconnect any external drive before opening the app.

## 한국어

### 카드 읽는 법

**Cedar** 카드의 **78%**는 5시간 한도 중 남은 비율입니다. **42m**은 42분 뒤에 한도가 다시 채워진다는 뜻입니다.<br>
주간 한도는 따로 초기화됩니다. 카드를 누르면 각각의 정확한 시각을 볼 수 있습니다.

![Cedar 계정의 5시간 한도와 주간 한도, 초기화 시각, 크레딧 잔액](Preview/ko/Account-Details.png)

- **Antigravity** 카드에는 Gemini 한도가 표시됩니다. 다른 모델과 크레딧 필요 여부는 카드를 눌러 확인하세요.
- **Codex**는 계정에서 확인한 한도를 표시합니다. **D-3**은 현재 구독 기간이 3일 남았다는 뜻입니다.
- **이전 값**이나 **이전 잔액**이 붙으면 지난번에 확인한 수치입니다. 한도와 크레딧은 갱신 시점이 다를 수 있습니다. Mac에서는 최신 Antigravity 잔액을 확인하지 못하면 숨깁니다.

### 계정 연결과 관리

**계정 관리 → 계정 추가**에서 서비스를 고르세요.

| 서비스 | 준비할 것 |
| --- | --- |
| Codex | Codex CLI를 설치하고 안내에 따라 브라우저에서 로그인하세요. |
| Windows의 Antigravity | Google 계정으로 로그인하세요. **나중에**를 누르면 Antigravity CLI(`agy`)를 연결하지 않아도 사용량을 볼 수 있습니다. |
| Mac의 Antigravity | `agy`에 로그인하세요. 플랜과 크레딧은 카드에서 **추가 정보 → Google 연결**을 누르면 확인할 수 있습니다. |
| Windows의 Gemini API | API 키로 사용 가능한 모델 수를 확인할 수 있습니다. 사용량과 요금은 표시되지 않습니다. |
| Windows의 OpenAI API | 프로젝트 ID와 조직의 Admin API 키를 입력하면 요청 수와 비용을 확인할 수 있습니다. |

Mac에서 Google 임시 연결 안내가 나오면 앱을 종료할 때까지만 연결됩니다. agy 로그인은 유지됩니다.

- **찾기** — 이름이나 서비스로 검색하세요. **보기 옵션**에서 정한 필터, 정렬, 그룹은 저장됩니다. 앱을 종료하면 검색어는 지워집니다.
- **새로고침** — **F5**를 누르세요. Windows에서는 **Ctrl+R**, Mac에서는 **⌘R**도 쓸 수 있어요. 한 계정만 갱신하려면 카드를 우클릭하세요.
- **다시 연결** — Windows에서는 Antigravity 카드를 우클릭해 agy를 연결할 수 있습니다. **agy 재연결**이 보이면 같은 계정으로 로그인하세요. Codex는 카드 상세에서 **!**를 누르세요.
- **삭제** — 카드를 우클릭하고 삭제를 선택한 뒤 확인하세요.

### 프로젝트와 터미널

Windows 데스크톱 ZIP 또는 Mac 개인용 앱에서 쓸 수 있습니다. 먼저 실행할 CLI를 설치하세요.

1. 계정 카드에서 **Codex 실행**이나 **agy 실행**을 누르세요. Windows에서 agy 연결을 요청하면 같은 Google 계정으로 로그인하세요.
2. 새 작업 공간이 필요하면 **바로 실행**을 누르세요. 저장하려면 **프로젝트 만들기**에서 이름을 정하세요. 폴더는 최대 8개까지 추가할 수 있습니다.
3. 다시 작업할 때는 [**프로젝트**](Preview/ko/Projects.png)에서 **실행**을 누르고 계정을 고르세요. 에이전트가 파일을 수정할 수 있으니 시작 전에 폴더를 확인하세요.

계정 상세를 연 상태에서 Windows는 **Ctrl+Shift+T**, Mac은 **⇧⌘T**로 프로젝트 선택창을 열 수 있습니다.<br>
앱을 종료해도 터미널은 열려 있을 수 있습니다. 같은 계정으로 다시 실행하려면 먼저 터미널을 닫으세요.

폴더를 지정하지 않고 만든 파일은 **작업 공간 열기**에서 찾을 수 있습니다. 프로젝트를 삭제해도 작업 파일은 남습니다.<br>
**익명 표시**는 계정 이름과 이메일을 가립니다. 프로젝트 이름, 설명, 폴더 이름은 화면에 남습니다.

### 설정

테마와 새로고침 주기를 고르고 Slack 알림을 켤 수 있습니다.<br>
인터넷이 끊기면 연결이 안정된 뒤에 멈췄던 갱신을 이어갑니다.

![Windows에서 테마와 백그라운드 새로고침, 알림을 설정하는 화면](Preview/ko/Settings.png)

**Windows** — 트레이 아이콘을 우클릭하면 남은 한도를 보거나 계정을 갱신할 수 있습니다. 설정의 **다시 확인**은 agy 설치 여부를 확인하고, 설치돼 있으면 Antigravity 계정만 갱신합니다.

**Mac 개인용** — **설정 → 저장 위치**에서 바꿀 수 있습니다. **기본**은 Application Support, **포터블**은 앱 옆, **사용자 지정**은 선택한 폴더에 `userdata`를 둡니다.<br>
앱에서 연 터미널을 모두 닫고 이전을 확정하세요. 데이터 이동 후 앱이 다시 열립니다. 로그인 정보가 있는 폴더이므로 공유하지 마세요. 외장 드라이브를 사용한다면 앱을 열기 전에 연결하세요.
