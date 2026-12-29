# AIUsageMonitor

**Check your remaining limits, pick an account, and start working.**<br>
See Antigravity and Codex side by side on Windows and macOS.

[한국어](README.kr.md) · [User guide](USAGE_GUIDE.md) · [What’s new in v1.5.0](RELEASE_NOTES.md#v150) · [Developer guide](DEVELOPMENT.md)

![Workspace showing remaining limits and reset times for sample Antigravity and Codex accounts](Preview/Workspace.png)

## Connect your first account

1. **Windows** — Download the ZIP from [Releases](https://github.com/wenovaX/AIUsageMonitor/releases), extract it, and run `AIUsageMonitor.exe`.<br>
   **Mac** — Follow the [Mac build guide](MAC_PORT.kr.md) (in Korean).
2. Open **Manage accounts → Add Account**, choose a service, and sign in.
3. Select a card to see [exact reset times and available credits](USAGE_GUIDE.md#read-a-card).

Codex requires the Codex CLI. Antigravity uses Google sign-in on Windows and the Antigravity CLI (`agy`) on Mac.

## Start a project

On Windows desktop and Mac Personal, select **Run Codex** or **Run agy** on a card to open a terminal with that account.<br>
Choose **Quick start** for a fresh workspace, or save a project to reuse its folders next time.

![Projects with a favorite, linked folders, and a Run button for each project](Preview/Projects.png)

**Updating on Windows?** Close the app and replace only `AIUsageMonitor.exe`.<br>
Keep the `userdata` folder beside it. It contains private sign-in data.

Screenshots use sample data on Windows. · [MIT License](LICENSE)
