# AIUsageMonitor

**See which accounts you can use now and when their limits reset.**<br>
Track Antigravity and Codex together on Windows and macOS.

[한국어](README.kr.md) · [User guide](USAGE_GUIDE.md) · [Release notes](RELEASE_NOTES.md) · [Developer guide](DEVELOPMENT.md)

![Workspace comparing plans and remaining limits across accounts](Preview/Workspace.png)

## Get started

1. **Windows** — Download the ZIP from [Releases](https://github.com/wenovaX/AIUsageMonitor/releases), extract it, and run `AIUsageMonitor.exe`.<br>
   **Mac** — Follow the [Mac build guide](MAC_PORT.kr.md) (in Korean).
2. Open **Manage accounts → Add Account**, choose a service, and sign in. Codex requires the Codex CLI.
3. Click a card to see each reset time and any credit balance the service reports.

![Codex account details with separate five-hour and weekly reset times](Preview/Account-Details.png)

## Everyday controls

- Open **View** to show paid plans or sort by remaining quota. Your view is saved, except for search text.
- Choose an automatic refresh interval and optional Slack alerts in **Settings**.
- Turn on **Anonymous** to hide account names and email addresses before sharing your screen.

On Windows, you can also connect Gemini API keys and OpenAI API projects.<br>
When updating, keep the `userdata` folder beside the EXE. It contains sign-in data, so keep it private.

Screenshots show sample accounts on Windows. · [MIT License](LICENSE)
