# <img src="Resources/Brand/weave.svg" width="32" height="32" alt=""> AI Deck

**Track Antigravity and Codex limits on Windows and macOS.**<br>
Compare reset times, pick an account and return to a project or a past chat.

[한국어](README.kr.md) · [User guide](USAGE_GUIDE.md) · [What’s new in v1.5.0](RELEASE_NOTES.md#v150) · [Developer guide](DEVELOPMENT.md)

![Workspace showing remaining limits and reset times for sample Antigravity and Codex accounts](Preview/Workspace.png)

## Connect your first account

Already using AIUsageMonitor? [Keep your accounts when updating](USAGE_GUIDE.md#updating-from-aiusagemonitor).

1. **Windows** — Download the ZIP from [Releases](https://github.com/wenovaX/AiDeck/releases), extract it, and run `AIDeck.exe` (`AIUsageMonitor.exe` in older releases).<br>
   **Mac** — Follow the [Mac build guide](MAC_PORT.kr.md) (in Korean).
2. Open **Manage accounts → Add Account**, choose a service, and sign in.
3. Select a card to see [exact reset times and available credits](USAGE_GUIDE.md#read-a-card).

Codex requires the Codex CLI. Antigravity uses Google sign-in on Windows and the Antigravity CLI (`agy`) on Mac.

## Start a project

On Windows desktop and Mac Personal, open a card and select **Run Codex** or **Run agy**.<br>
Choose **Quick start** for a fresh workspace, or save a project to reuse its folders.

In **Projects → Import folders**, pick a folder you recently used in Codex or Antigravity.<br>
Review the name and path, then select **Save**. AI Deck won’t copy sign-ins or chats.

- **Past chats** — Resume a Codex or agy chat. If Codex is signed in to another account, **Continue with context** can carry recent messages into a new chat.
- **Run** — Choose an AI Deck account. On Windows, you can also [pick a model and reasoning effort](USAGE_GUIDE.md#launch-options-on-windows).

On Windows, refresh limits while the terminal stays open.<br>
On Mac Personal, the active account refreshes after the terminal closes.

![Projects with a favorite, linked folders, and a Run button for each project](Preview/Projects.png)

Screenshots use sample data on Windows. · [MIT License](LICENSE)
