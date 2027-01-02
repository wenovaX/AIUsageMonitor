# Using AI Deck

[English README](README.md) · [한국어](#한국어) · [한국어 README](README.kr.md)

## Read a card

**Cedar** has **78%** of its five-hour allowance left. **42m** means it resets in 42 minutes.<br>
The weekly limit resets separately. Select the card for exact times.

![Cedar’s five-hour and weekly limits, reset times, and credit balance](Preview/Account-Details.png)

- **Antigravity** shows Gemini limits. Open the card for other models and any credit requirements.
- **Codex** shows your account limits. When the end date is known, **D-3** means the current subscription period ends in three days and **D-Day** means it ends today.
- **Check reset** means the reset time has passed. Refresh the account to see the new percentage.
- **Cached** and **Previous balance** mark older readings. Limits and credits can update at different times. On Mac, Antigravity hides the balance if it cannot verify it.

## Connect and manage accounts

Choose **Connect first account** in an empty workspace. For more accounts, use **Manage accounts → Add Account**.

| Service | What you need |
| --- | --- |
| Codex | The Codex CLI. Sign in through the browser when prompted. |
| Antigravity on Windows | Sign in with Google. Choose **Later** to monitor usage without linking the Antigravity CLI (`agy`). |
| Antigravity on Mac | Sign in to `agy`. For plan and credit details, open the card and choose **More info → Link Google**. |
| Gemini API on Windows | Use an API key to see the model count and run agy. Usage and billing are unavailable. |
| OpenAI API on Windows | Choose **API key** to list models and run Codex. Choose **Admin key** and enter a project ID to check requests and costs. |

If Mac shows a temporary Google connection, it lasts until you quit. Your agy sign-in stays active.

- **Find** — Search by name or service. **View** remembers filters, sorting, and grouping. Search text clears when you quit.
- **Refresh** — In the workspace, press **F5** on either platform, **Ctrl+R** on Windows, or **⌘R** on Mac. Right-click a card for its menu, or right-click it three times quickly to refresh just that account.
- **Codex** — Right-click the card and choose **Sign in again**. Use the same account and workspace. The countdown appears when Codex provides a future subscription end date.
- **Imported Codex cards** — If the previous sign-in file is missing, sign in again from the card to link a new profile. Any existing conversations stay in their original folder and won't appear in the new profile.
- **Antigravity** — On Windows, right-click a card to link agy. If **Relink agy** appears, sign in again with the same account.
- **Remove** — Right-click the card, choose removal, and confirm.
- **Export on Windows** — The file includes names and emails even in anonymous mode. It does not back up sign-in credentials.

## Projects and terminals

Use the Windows desktop ZIP or Mac Personal build. Install the CLI you want to run.

1. Open an account card and choose **Run Codex** or **Run agy**. If asked to sign in again, match the account in the [waiting window](Preview/Guide/Login-Target.png).
2. Choose **Quick start** for a new workspace. To save a project, choose **New project** and give it a name. You can add up to eight folders.
3. To return later, open [**Projects**](Preview/Projects.png), select **Run**, and choose an account. Review the folders before starting. The agent can change files in them.

With account details open, press **Ctrl+Shift+T** on Windows or **⇧⌘T** on Mac to choose a project.

- **Projects → Import folders** — Search or filter recent local folders from the Codex and Antigravity apps and CLIs. Pick one, review its name and path, then select **Save**.
- **Import limits** — AI Deck saves the folder without copying sign-ins or chats. **Anonymous** mode blocks imports and **Past chats**. Use **New project** to add a folder manually.
- **Files** — **Open workspaces** takes you to `AIUsageMonitor Workspaces` when you work without a folder. Removing a project keeps your files.
- **Privacy** — **Anonymous** hides account names and emails, including in the waiting window. Project names, descriptions and folder names stay visible.

### Resume a chat from another app or CLI

1. On a project card, select **Past chats**. The list covers the project's main folder only.
2. Search by title, service or account nickname, then select a chat.
3. **Resume** opens the original chat with your current CLI sign-in.

If your Codex sign-in differs, **Continue with context** may be available. Check the account nickname before confirming.<br>
AI Deck saves up to 12 recent question and answer pairs (24 KiB of text) in a new chat. The original chat and sign-in stay unchanged.<br>
The new chat uses that context when you send your next message. Earlier messages won’t appear in the window. Files and tool output stay behind.

Supported sources include the Codex app, IDE extension, Codex CLI and Antigravity CLI (`agy`). Chats from the Antigravity desktop app are unavailable.<br>
AI Deck shows a nickname when exactly one registered Codex profile matches the chat's author. It never switches your login.<br>
If the chat is **Locked**, its title and time stay hidden. Sign in to the CLI with the original account and workspace, then choose **Scan again**. Older chats without author information stay hidden.<br>
If a chat shows **In use**, close it in the other window and select **Scan again**. You can't archive or delete chats from this list.

### Launch options on Windows

Keep the defaults to start a new chat. Change only what you need.

| Field | What to choose |
| --- | --- |
| **Starting model** | Keep the CLI default or choose a model available to this account. |
| **Reasoning effort** | Pick a level supported by that model. Changing models resets this field. |
| **Conversation** | Start fresh or resume a chat from the same account and first folder. |

<img src="Preview/Guide/Launch-Options.png" width="510" alt="Atlas using agy with Medium reasoning effort and the latest chat in this folder">

**Chat history** — Select a dated chat to manage it. Codex archives it. agy permanently deletes it after confirmation and may also delete linked subagent chats. Your project files stay in place.

**Refresh** — Press **F5** in the workspace while the terminal is open. Codex uses the current sign-in. Antigravity updates a limit when Google confirms which reset it belongs to. **Cached** marks an older reading.<br>
Closing the terminal refreshes the account again. Close it before starting another session with that account.

**API keys** — A standard OpenAI API key runs Codex. A Gemini API key runs agy. Each uses a separate profile. Refreshing the card lists models without generating a response.<br>
API use can cost extra. Open only trusted projects because tools started by the CLI may have access to the key.

## Settings

Choose a theme, set a refresh interval, or enable Slack alerts.<br>
Pending refreshes resume once your connection stabilizes.

![Windows settings for theme, background refresh, and notifications](Preview/Guide/Settings.png)

**Windows** — Right-click the tray icon to check limits or refresh accounts. In Settings, **Check again** looks for agy and refreshes Antigravity accounts if it finds the CLI.

**Mac Personal** — Open **Settings → Data location**. **Default** uses Application Support. **Portable** keeps `userdata` beside the app. **Custom** uses a folder you choose.<br>
Close terminals launched from the app before moving the data. The app restarts after the move. Keep this folder private and reconnect any external drive before opening the app.

## Updating from AIUsageMonitor

Already using `AIDeck.exe`? Quit the app from the tray and replace only that file. Keep `userdata` in place.

**Windows**

1. Quit AIUsageMonitor from the system tray. Closing the window can leave it running.
2. Extract `AIDeck.zip` and place `AIDeck.exe` beside `AIUsageMonitor.exe`.<br>
   Keep the new filename and leave `userdata` in place. It contains private sign-in data.
3. Open `AIDeck.exe` and check your accounts. Update your shortcuts to use the new app. Avoid running the two versions together.

**Mac** — Quit the old app and open `AI Deck.app` with the same data location. In Portable mode, keep it beside your existing `userdata` folder.

## 한국어

### 카드 읽는 법

**Cedar** 카드의 **78%**는 5시간 한도 중 남은 비율입니다. **42m**은 42분 뒤에 한도가 다시 채워진다는 뜻입니다.<br>
주간 한도는 따로 초기화됩니다. 카드를 누르면 각각의 정확한 시각을 볼 수 있습니다.

![Cedar 계정의 5시간 한도와 주간 한도, 초기화 시각, 크레딧 잔액](Preview/ko/Account-Details.png)

- **Antigravity** 카드에는 Gemini 한도가 표시됩니다. 다른 모델과 크레딧 필요 여부는 카드를 눌러 확인하세요.
- **Codex**는 계정에서 확인한 한도를 표시합니다. 구독 종료일을 알 수 있을 때만 남은 일수도 표시합니다. **D-3**은 현재 구독 기간이 3일 뒤에, **D-Day**는 오늘 끝난다는 뜻입니다.
- **초기화 확인 필요**가 보이면 초기화 예정 시각이 지난 상태입니다. 새로고침해 남은 한도를 확인하세요.
- **이전 값**이나 **이전 잔액**이 붙으면 지난번에 확인한 수치입니다. 한도와 크레딧은 갱신 시점이 다를 수 있습니다. Mac에서는 최신 Antigravity 잔액을 확인하지 못하면 숨깁니다.

### 계정 연결과 관리

빈 작업실에서 **첫 계정 연결**을 누르세요. 계정을 더 연결하려면 **계정 관리 → 계정 추가**에서 서비스를 고르세요.

| 서비스 | 준비할 것 |
| --- | --- |
| Codex | Codex CLI를 설치하고 안내에 따라 브라우저에서 로그인하세요. |
| Windows의 Antigravity | Google 계정으로 로그인하세요. **나중에**를 누르면 Antigravity CLI(`agy`)를 연결하지 않아도 사용량을 볼 수 있습니다. |
| Mac의 Antigravity | `agy`에 로그인하세요. 플랜과 크레딧은 카드에서 **추가 정보 → Google 연결**을 누르면 확인할 수 있습니다. |
| Windows의 Gemini API | API 키로 사용 가능한 모델 수를 확인하고 agy를 실행할 수 있습니다. 사용량과 요금은 표시되지 않습니다. |
| Windows의 OpenAI API | **일반 API 키**로 모델 목록을 보고 Codex를 실행하세요. 요청 수와 비용은 **Admin 키**와 프로젝트 ID로 확인하세요. |

Mac에서 Google 임시 연결 안내가 나오면 앱을 종료할 때까지만 연결됩니다. agy 로그인은 유지됩니다.

- **찾기** — 이름이나 서비스로 검색하세요. **보기 옵션**에서 정한 필터, 정렬, 그룹은 저장됩니다. 앱을 종료하면 검색어는 지워집니다.
- **새로고침** — 작업실에서 **F5**를 누르세요. Windows는 **Ctrl+R**, Mac은 **⌘R**도 쓸 수 있습니다. 카드를 한 번 우클릭하면 메뉴가 열리고, 같은 자리를 빠르게 세 번 우클릭하면 해당 계정만 갱신합니다.
- **Codex** — 카드를 우클릭하고 **다시 로그인**을 선택하세요. 같은 계정과 워크스페이스로 로그인하면 플랜을 갱신합니다. 남은 구독 일수는 Codex에서 종료일을 확인할 수 있을 때만 표시합니다.
- **가져온 Codex 카드** — 기존 로그인 파일이 없으면 카드에서 다시 로그인해 새 프로필을 연결하세요. 이전 대화는 기존 폴더에 남고 새 프로필에는 표시되지 않습니다.
- **Antigravity** — Windows에서는 카드를 우클릭해 agy를 연결할 수 있습니다. **agy 재연결**이 보이면 같은 계정으로 로그인하세요.
- **삭제** — 카드를 우클릭하고 삭제를 선택한 뒤 확인하세요.
- **Windows 내보내기** — 익명 표시를 켜도 파일에 이름과 이메일이 저장됩니다. 로그인 정보는 백업되지 않습니다.

### 프로젝트와 터미널

Windows 데스크톱 ZIP 또는 Mac 개인용 앱에서 쓸 수 있습니다. 먼저 실행할 CLI를 설치하세요.

1. 계정 카드에서 **Codex 실행**이나 **agy 실행**을 누르세요. 다시 로그인해야 한다면 [대기 창](Preview/ko/Login-Target.png)에 표시된 계정을 선택하세요.
2. 새 작업 공간이 필요하면 **바로 실행**을 누르세요. 저장하려면 **프로젝트 만들기**에서 이름을 정하세요. 폴더는 최대 8개까지 추가할 수 있습니다.
3. 다시 작업할 때는 [**프로젝트**](Preview/ko/Projects.png)에서 **실행**을 누르고 계정을 고르세요. 에이전트가 파일을 수정할 수 있으니 시작 전에 폴더를 확인하세요.

계정 상세에서 Windows는 **Ctrl+Shift+T**, Mac은 **⇧⌘T**를 누르면 프로젝트 선택 창이 열립니다.

- **프로젝트 → 기존 작업 가져오기** — 검색과 필터로 이 기기의 Codex·Antigravity 앱이나 CLI에서 최근에 쓴 폴더를 찾으세요. 하나를 고른 뒤 이름과 경로를 확인하고 **저장**을 누르세요.
- **가져오기 범위** — 로그인 정보와 대화는 가져오지 않습니다. **익명 표시**를 켜면 가져오기와 **이전 대화**를 쓸 수 없습니다. 폴더는 **프로젝트 만들기**에서 직접 추가할 수 있습니다.
- **작업 파일** — 폴더를 지정하지 않았다면 **작업 공간 열기**를 누르세요. `AIUsageMonitor Workspaces` 폴더에서 파일을 찾을 수 있습니다. 프로젝트를 삭제해도 파일은 남습니다.
- **익명 표시** — 로그인 대기 창을 포함해 계정 이름과 이메일을 가립니다. 프로젝트 이름, 설명, 폴더 이름은 화면에 남습니다.

#### 다른 앱이나 CLI에서 나눈 대화 이어가기

1. 프로젝트 카드에서 **이전 대화**를 누르세요. 프로젝트의 기본 폴더에서 나눈 대화만 표시됩니다.
2. 제목, 서비스, 계정 닉네임으로 검색한 뒤 대화를 고르세요.
3. **이어가기**를 누르면 현재 CLI에 로그인한 계정으로 원래 대화를 엽니다.

Codex에 다른 계정으로 로그인한 경우 **맥락 이어가기**가 보일 수 있습니다. 계정 닉네임을 확인하고 진행하세요.<br>
최근 질문과 답변을 최대 12쌍까지 새 대화에 저장합니다. 텍스트는 합쳐서 24 KiB까지이며 원본 대화와 로그인은 그대로입니다.<br>
이전 말풍선은 보이지 않지만 다음 질문을 보낼 때 앞선 내용을 참고합니다. 파일과 도구 실행 결과는 옮기지 않습니다.

Codex 앱·IDE 확장 프로그램·CLI와 Antigravity CLI(`agy`)를 지원합니다. Antigravity 데스크톱 앱의 대화는 지원하지 않습니다.<br>
대화를 시작한 계정이 AI Deck에 등록된 Codex 계정 하나와 일치하면 닉네임이 표시됩니다. 로그인은 자동으로 바뀌지 않습니다.<br>
**잠김**으로 표시되면 제목과 시간을 가립니다. CLI에서 원래 계정과 워크스페이스로 전환한 뒤 **다시 찾기**를 누르세요. 작성자 정보가 없는 예전 대화는 표시하지 않습니다.<br>
**사용 중**으로 표시되면 다른 창에서 대화를 닫고 **다시 찾기**를 누르세요. 이 목록에서는 대화를 보관하거나 삭제할 수 없습니다.

#### Windows 실행 옵션

기본값 그대로 실행하면 새 대화가 열립니다. 필요한 항목만 바꿔 보세요.

| 항목 | 선택 방법 |
| --- | --- |
| **시작 모델** | CLI 기본 모델을 쓰거나 이 계정에서 쓸 수 있는 모델을 고르세요. |
| **추론 수준** | 모델이 지원하는 단계만 표시됩니다. 모델을 바꾸면 이 항목도 초기화됩니다. |
| **대화** | 새 대화를 시작하거나 같은 계정과 첫 번째 폴더에서 나눈 대화를 이어가세요. |

<img src="Preview/ko/Launch-Options.png" width="510" alt="Atlas 계정에서 추론 수준을 Medium으로 고르고 이 폴더의 마지막 대화를 이어가는 화면">

**대화 기록** — 날짜가 표시된 대화를 고르면 기록을 정리할 수 있습니다. Codex는 선택한 대화를 보관합니다. agy는 확인 후 영구 삭제하며, 연결된 하위 대화도 삭제될 수 있습니다. 작업 파일은 그대로 남습니다.

**새로고침** — 터미널을 열어 둔 채 작업실에서 **F5**를 누르세요. Codex는 현재 로그인으로 한도를 조회합니다.<br>
Antigravity는 초기화 시각으로 5시간 한도와 주간 한도를 구분할 수 있을 때 잔량을 갱신합니다. **이전 값**은 마지막으로 확인한 수치입니다.<br>
터미널을 닫으면 한도를 다시 확인합니다. 같은 계정으로 새 터미널을 열려면 기존 터미널을 먼저 닫으세요.

**API 키** — 일반 OpenAI API 키로 Codex를, Gemini API 키로 agy를 실행할 수 있습니다. 구독 로그인과 따로 관리하며, 카드를 새로고침하면 응답 생성 없이 모델 목록만 조회합니다.<br>
API 사용료가 별도로 발생할 수 있습니다. CLI가 실행한 도구가 키를 읽을 수 있으니 신뢰하는 프로젝트에서만 사용하세요.

### 설정

테마와 새로고침 주기를 고르고 Slack 알림을 켤 수 있습니다.<br>
인터넷이 끊기면 연결이 안정된 뒤에 멈췄던 갱신을 이어갑니다.

![Windows에서 테마와 백그라운드 새로고침, 알림을 설정하는 화면](Preview/ko/Settings.png)

**Windows** — 트레이 아이콘을 우클릭하면 남은 한도를 보거나 계정을 갱신할 수 있습니다. 설정의 **다시 확인**은 agy 설치 여부를 확인하고, 설치돼 있으면 Antigravity 계정만 갱신합니다.

**Mac 개인용** — **설정 → 저장 위치**에서 바꿀 수 있습니다. **기본**은 Application Support, **포터블**은 앱 옆, **사용자 지정**은 선택한 폴더에 `userdata`를 둡니다.<br>
앱에서 연 터미널을 모두 닫고 이전을 확정하세요. 데이터 이동 후 앱이 다시 열립니다. 로그인 정보가 있는 폴더이므로 공유하지 마세요. 외장 드라이브를 사용한다면 앱을 열기 전에 연결하세요.

### AIUsageMonitor에서 업데이트하기

이미 `AIDeck.exe`를 사용한다면 트레이에서 앱을 종료한 뒤 실행 파일만 교체하세요. `userdata` 폴더는 그대로 두세요.

**Windows**

1. 작업 표시줄의 트레이 아이콘을 우클릭하고 AIUsageMonitor를 종료하세요. 창만 닫으면 계속 실행될 수 있습니다.
2. `AIDeck.zip`을 풀고 `AIDeck.exe`를 `AIUsageMonitor.exe`가 있는 폴더에 넣으세요.<br>
   새 파일 이름은 바꾸지 마세요. 로그인 정보가 담긴 `userdata` 폴더는 그대로 두고 공유하지 마세요.
3. `AIDeck.exe`를 열어 계정을 확인하고 기존 바로가기를 새 앱으로 바꾸세요. 두 버전을 함께 실행하지 마세요.

**Mac** — 이전 앱을 종료하고 기존 저장 위치를 그대로 사용하세요. 포터블 모드라면 `AI Deck.app`을 기존 `userdata` 폴더 옆에 두고 실행하세요.
