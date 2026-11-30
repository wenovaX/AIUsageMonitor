# AIUsageMonitor Developer Notes

This document contains the implementation details that do not belong in the user-facing README.

[한국어 개발자 문서](DEVELOPMENT.kr.md) · [User README](README.md)

## Scope

**AIUsageMonitor monitors quota for accounts used directly in each service.**

The app keeps credentials required for monitoring, calls provider endpoints, and renders the returned usage state.<br>
Actual product usage and account switching remain in Google, ChatGPT/Codex, and Cursor.

## Stack

- .NET 10
- .NET MAUI, primarily targeting Windows
- WinUI 3 on Windows
- `H.NotifyIcon` for tray integration
- `Microsoft.Data.Sqlite` with SQLitePCLRaw 3 and SourceGear native SQLite builds for Cursor's local state database

## Core Areas

- `MainPage.xaml`, `MainPage.xaml.cs`, and `MainPage.Workspace.cs` own the shell, refresh queues, and account workflows.
- `Views/WorkspaceHomeView.*` owns the overview, local view options, detail drawer, and service shortcuts.
- `Services/ProviderAccountCatalog.cs` maps provider models to workspace snapshots. `Services/ProviderQuotaSummary.cs` groups Antigravity quotas, and `Services/ProviderPlanTier.cs` normalizes known plans for sorting and filtering.
- `Services/CodexCliService.cs` handles CLI sign-in, account identity, and usage reads for isolated profiles.
- `Views/*TabView.xaml`: settings and about tab content. `Views/NotificationSettingsSection.xaml` contains the Slack settings.
- `Views/WorkspaceGaugeTile.cs`: shared account card, quota gauge, and refresh feedback.
- `Services/AppPalette.cs` defines Light and Dark colors by role. `Resources/Styles/MainPageResources.xaml` consumes them in shared Workspace and menu styles.
- `Services/*ApiService.cs`: provider requests and response parsing
- `Services/*AccountManagerService.cs`: account collections and persistence
- `Services/TokenStorageService.cs`: encrypted monitoring-token persistence
- `Services/AppDataPaths.cs`: executable-local paths and legacy migration
- `PlatformImplementations/WindowsController.cs`: window, tray, and shutdown behavior

## UI Structure

- `MainPage` owns the navigation shell and a single tab-content host. Tab views are created on first use and cached, so switching tabs preserves their view state without constructing every tab at startup.
- Workspace defaults to all accounts, grouped by service and sorted by display name within each group. Service order is available when grouping is off. Plan tier ordering puts higher known tiers first, and exhausted accounts always go last.
- The detail drawer overlays the account viewport. A bottom scroll inset keeps the last accounts reachable while it is open. The shortcut rail measures overflow after subtracting that inset, so opening the drawer leaves the rail and grid positions stable. The rail requires at least two visible groups and overflow of at least 88 device-independent units or 15% of the viewport, whichever is greater.
- Workspace uses the same quota tiles and detail drawer for Antigravity, Codex, and Cursor. On Windows, the drawer captures the outgoing face in memory for the account switch animation.
- The theme is saved as `ThemeCode` in `userdata/data/notification_settings.json`, with Dark as the default. XAML uses `DynamicResource`, and cached gauges and detail controls refresh their colors in place.

## Local Data Boundary

Runtime data is rooted beside the executable:

```text
userdata/
  data/
    accounts.json
    codex_accounts.json
    cursor_accounts.json
    account_aliases.json
    tokens.json
    notification_settings.json
    codex-profiles/
```

Important behavior:

- Tokens are excluded from account JSON models and stored encrypted in `tokens.json`.
- Cursor sensitive fields are encrypted before persistence.
- New Codex sign-ins and reauthentication use the CLI. Previously saved credentials remain usable for legacy quota reads. Signing in through the CLI with the same email upgrades the existing account.
- Codex accounts connected through the CLI use `userdata/data/codex-profiles/<profile-id>/` beside the executable for `CODEX_HOME` and SQLite state. CLI temporary files use the profile's `tmp/` directory. AIUsageMonitor sets these paths only for the Codex processes it starts.
- The CLI manages `auth.json` in that directory. AIUsageMonitor reads identity and quota through `account/read` and `account/rateLimits/read`. Account JSON exports include the profile ID. If the profile directory is missing after an import, sign in again.
- Known legacy AppData, SecureStorage, and single-file extraction data is migrated when discovered.
- `userdata/`, `build/`, `bin/`, and `obj/` must remain ignored by Git.
- `userdata/`, `build/`, `tests/`, `.git/`, and `.vs/` must also remain excluded from publish inputs.

Local encryption reduces accidental disclosure. It is not a defense against malware already running as the same OS user.

The executable-local data layout is a deliberate risk-management choice.<br>
System profile paths such as AppData are convenient but predictable.<br>
After a machine compromise, placing session-adjacent app data under a visible `userdata` directory beside the executable makes it easier for the user to inspect, move, back up, delete, or isolate the entire trust boundary.

## Refresh Model

- `RefreshCoordinator` owns refresh jobs on the window dispatcher. Requests for the same service and account ID share one task. A manual request can promote pending automatic work and takes the next free slot.
- Startup loads saved usage first. Startup, tray restore, and scheduled refresh update stale accounts only when automatic refresh is enabled. Automatic jobs run one at a time within the global limit.
- Each attempt has a linked deadline. Retries wait for the previous attempt to clean up. Account removal and reauthentication can pause refresh for that account, and import can pause a whole service.
- Queue transitions update the affected card. Successful results are saved once per provider queue drain. Token writes are batched and JSON is replaced after a complete temporary write.
- Shutdown stops admission and waits for running refreshes, exclusive operations, and pending refresh saves. Codex caches the CLI executable path and starts each query in its own `CODEX_HOME`.

## Documentation Captures

Publish the Windows target into a separate output directory with `-p:DocumentationPreview=true`. The preview uses in-memory synthetic accounts, skips account loading and background refresh, and bypasses data migration. Press **F8** to save a 2× PNG in `documentation-preview-data/` beside the executable. Use the Workspace and detail captures in `Preview/` and the settings capture in `Preview/Guide/`. Start with clean build intermediates when switching from a preview build to a release build. The release script disables the preview.

## Codex Diagnostics

Debug builds can print raw usage JSON from the legacy Codex HTTP quota path when this variable is set.

```text
AIUSAGEMONITOR_CODEX_RAW_LOG=1
```

The Visual Studio `Windows Machine` profile enables this variable. Output is written to the debugger through `Debug.WriteLine`;<br>
Release binaries do not emit it.<br>
Authorization headers and access tokens are not logged.

Use the reported duration and reset timestamp to label Codex quota windows. The CLI supplies `windowDurationMins` and `resetsAt`, and the legacy HTTP path can supply `limit_window_seconds`.

## Build

Standard verification:

```powershell
dotnet restore
dotnet build AIUsageMonitor.csproj -f net10.0-windows10.0.19041.0 -c Release
dotnet run --project tests/Localization.Tests/Localization.Tests.csproj -c Release
dotnet run --project tests/RefreshCoordinator.Tests/RefreshCoordinator.Tests.csproj -c Release
```

Single-executable build:

```powershell
.\build-as-binary.bat
```

The script creates:

```text
build/Release_yyyyMMdd_HHmmss/
  AIUsageMonitor.exe
  AIUsageMonitor-v{version}-win-x64-single-file-yyyyMMdd_HHmmss.zip
```

The binary bundles .NET and the Windows App SDK. It uses CoreCLR with `UseMonoRuntime=false` and enables single-file compression.<br>
The release zip contains only `AIUsageMonitor.exe`.
The script publishes directly to the timestamped release directory. It keeps earlier output directories and any executable-local `userdata`. Preserve `userdata` when cleaning build or preview directories that have been used to run the app.

Do not allow build artifacts to become publish inputs.<br>
If `build/` is included by default item discovery, previous release zips can be bundled into the next single-file executable and cause runaway binary growth.

## Before Committing

- Build the Windows Release target.
- Confirm `userdata`, raw logs, tokens, `.vs`, `bin`, `obj`, and `build` are not staged.
- Review provider response-model changes separately from UI changes.
- Keep raw diagnostic logging opt-in.
