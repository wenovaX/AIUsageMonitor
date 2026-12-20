# AIUsageMonitor

See how much AI usage you have left and when it resets.<br>
Monitor Antigravity, Codex, and Cursor accounts together in one Windows app.

[한국어](README.kr.md) · [Visual guide](USAGE_GUIDE.md) · [Release notes](RELEASE_NOTES.md) · [Developer notes](DEVELOPMENT.md)

## Features

- See your remaining limits at a glance.
- Find and sort accounts by service, plan, or remaining usage.
- Click a card for reset times and available credit information.
- Connect Gemini API keys and OpenAI API projects.
- Refresh accounts automatically and receive optional Slack alerts.
- Choose a light or dark theme.
- Turn on Anonymous when sharing your screen.

## Preview

The v1.3.0 workspace shows account limits and API projects side by side.<br>
All data shown is fictional.

![Workspace with circular usage gauges](Preview/Workspace.png)

Select a Codex card to see when each limit resets.

![Account details and reset times](Preview/Account-Details.png)

## Get started

1. Download the ZIP from [GitHub Releases](https://github.com/wenovaX/AIUsageMonitor/releases).
2. Extract it and open `AIUsageMonitor.exe`.
3. In **Manage accounts → Add account**, choose a service and follow the sign-in steps.

| Service | What you need |
| --- | --- |
| Antigravity | Google account |
| Codex | Codex CLI and ChatGPT account |
| Cursor | A signed-in Cursor desktop app on this PC |
| Gemini API | Google AI Studio API key |
| OpenAI API | Project ID and organization Admin API key |

## Good to know

- Antigravity cards show the 5-hour and weekly limits that Gemini reports.<br>
  Select a card to see limits for other models.
- Credits and included usage are shown separately.
- Your accounts, settings, and Codex profiles are stored in `userdata` beside the executable.<br>
  Keep this folder safe when moving or backing up the app.

[MIT License](LICENSE)
