# AIUsageMonitor

See how much usage you have left and when limits reset for your **Antigravity, Codex, and Cursor** accounts in one Windows app. Search or group accounts by service, and click any card for details.

[한국어](README.kr.md) · [Visual guide](USAGE_GUIDE.md) · [Release notes](RELEASE_NOTES.md) · [Developer notes](DEVELOPMENT.md)

## What it looks like

The screenshots use sample accounts and usage values.

![Workspace showing remaining usage across Antigravity, Codex, and Cursor](Preview/Workspace.png)

![Account details showing remaining requests, reset time, and Cursor Composer context](Preview/Account-Details.png)

## Get started on Windows

1. Download the ZIP from [GitHub Releases](https://github.com/wenovaX/AIUsageMonitor/releases), extract it, and open `AIUsageMonitor.exe`.
2. In Workspace, choose **Manage accounts → Add Account**. For Antigravity, sign in with Google. For Codex, have **Codex CLI** available and confirm **Open browser** to sign in. For Cursor, sign in to the **Cursor desktop app** on the same PC first.
3. Click a card to view its details, or right-click it to refresh that account. To update everything, choose **Manage accounts → Refresh all accounts**.

## Good to know

- **Antigravity** shows separate limits for Gemini and other models. For each group, the gauge shows the lowest remaining quota among the models the service reports.
- Use **Sort → Plan tier** to put higher tiers first, or **Filter → Paid plans** to show accounts with a known paid plan. Exhausted accounts stay at the end.
- Switch between **Dark** and **Light** at the top of **Settings**. The app remembers your choice.
- For screen sharing, turn on **Anonymous** in the sidebar. Optional Slack alerts are under **Settings → Notifications** and send usage updates to the channel you configure.
- The app keeps local data, settings, and Codex sign-in profiles in `userdata` next to the executable. Keep that folder with the app when moving or backing it up.

[MIT License](LICENSE)
