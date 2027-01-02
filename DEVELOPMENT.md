# AI Deck Developer Guide

[한국어](DEVELOPMENT.kr.md) · [User README](README.md)

## Architecture

AI Deck uses .NET 10 and .NET MAUI.<br>
Windows uses WinUI 3. For macOS builds and data migration, see the [Mac Catalyst guide](MAC_PORT.kr.md).

Use `AiDeck.csproj`, and keep the root namespace, app IDs, credential keys and data paths unchanged.<br>
The [upgrade guide](USAGE_GUIDE.md#updating-from-aiusagemonitor) explains how existing users keep their sign-ins.

| Area | Entry points |
| --- | --- |
| Startup and accounts | `MauiProgram.cs`, `MainPage.xaml.cs`, `MainPage.Workspace.cs` |
| Refresh | `MainPage.Refresh.cs`, `RefreshSchedule`, `RefreshCoordinator`, `NetworkWatcher` |
| Providers | `GoogleRadarService`, `AntigravityCliStatus`, `CodexCliService`, `ApiProjectUsageService` |
| Projects and terminals | `ProjectsTabView`, `ProjectStore`, `MainPage.Terminal.cs`, `DesktopTerminal` |
| Storage | `AppDataPaths`, `TokenStorageService`, `NotificationService`, `WorkspaceViewOptionsStore` |
| UI | `WorkspaceHomeViewModel`, `WorkspaceGaugeTile`, `WorkspaceGaugeDrawable`, [themes](Resources/Themes/README.md) |

## Desktop UI

Keep selection, search and sorting in the shared views. The build selects the implementation in `Platforms/Windows` or `Platforms/MacCatalyst`.

| Change | Interface in `PlatformAbstractions/` |
| --- | --- |
| Window input, tray and menu bar | `IMainPagePlatform` |
| Tab visibility, scrolling and offscreen cards | `IWorkspaceViewport` |
| Account details and launch menus | `IWorkspaceDetailPlatform` |
| Card layout, animation and reuse | `IWorkspaceTilePlatform` |
| Drawer and popup transitions | `IWorkspaceMotion` |
| Settings and CLI status | `ISettingsViewPlatform` |

Adjust card dimensions and spacing in `CardMetrics` and transition times in `CardMotion`.
Both platforms share quota formatting and refresh state. Each OS draws its own effects.

## Projects and CLI sessions

Unpackaged Windows builds (`WINDOWS_PROJECTS`) and Mac Personal (`MAC_PERSONAL`) share the project and launch flow.<br>
Store builds omit interactive terminals.

- `MainPage.TerminalProject.cs` selects the account and folders. Windows can connect agy on first launch. On Mac, link agy first.
- `ProjectCatalog` supports eight folders per project and eight recent projects per account. Quick launches with no folder skip history.
- `ProjectMigration` reads legacy `.aiusage-projects.json` files only for linked profiles. It skips ambiguous owners and leaves the originals intact.
- `ProjectStore` writes format 2 to `projects-v1.json`. Shared projects and account-specific folder choices live in the same file.
- `DesktopTerminal` delegates to `WindowsCliTerminal` or `MacCliTerminal`. An active session blocks another launch, sign-in changes and deletion for that account.
- After the CLI exits, refresh the account when online. Deleting a project leaves its files in place.

### Recent folders and past chats

- `WorkspaceDiscovery` reads local folder history. Saving a project leaves the original sign-ins and chats in place.
- **Past chats** uses the first folder only. Anonymous mode blocks folder discovery and past chats.
- **Resume** uses the current CLI sign-in. **Continue with context** starts a new Codex chat with up to 12 recent exchanges and a 24 KiB text limit. Files and tool output stay behind.

### Windows launch options

- `MainPage.TerminalOptions.cs` reads the model list and conversation history one at a time. History belongs to the selected profile and first folder.
- `TerminalModel` orders supported effort levels from lowest to highest. Changing the model resets the level. If the catalog is unavailable, keep the CLI default.
- Codex reads levels from `model/list` and sets `model_reasoning_effort` for this run only.
- For agy, group the variants from `agy models` by model and pass the original variant ID to `--model`.
- Gemini and OpenAI API keys use separate CLI profiles. Keep them apart from browser sign-ins.

## Sign-in and refresh

- `BeginLoginWait` shows the selected account. Anonymous mode hides the name and email immediately. Clear the selection when the dialog closes.
- Codex verifies the account in a fresh profile. Update credentials only after matching the user and workspace. Roll back if saving fails or the user cancels before commit.
- If the original sign-in file is missing, use **Sign in again** on the card. The new profile leaves old conversations in their original folder.
- Save the account before queuing its first refresh. Users can manage accounts while the queue is offline.
- Check Google and Codex IDs together at startup. Leave conflicting logins untouched and pause their refresh.
- Recover a legacy Codex workspace login only when the account's own stored login matches.
- Import a Google plan with a newer quota reading. Compare credit balances by their own timestamps.
- `RefreshSchedule` uses each account's last update. Restarting the app preserves the time left until the next refresh.
- Automatic refresh continues in the tray or menu bar when enabled. Hiding the window pauses its animations.
- `RefreshCoordinator` joins duplicate requests per account and prioritizes manual work. The queue resumes after three seconds of stable connectivity.
- On Windows, check known install folders, the app folder, then `PATH`. An adjacent `agy.exe` must carry Google's signature.
- Merge CLI quotas only when the login matches. Mac reads quotas from the linked agy profile. Google supplies optional plan and credit data.
- Read `command.data.groups[].buckets[]` from `agy usage --json`. Use text rows for missing windows on older CLIs.
- Keep the balance from `loadCodeAssist`, including zero. If missing on Pro or Ultra, check `/credits` on a matching agy 1.x profile (1.6.4 or later). Never convert quota percentages into credits.
- During a Windows terminal session, Codex reads usage without renewing credentials. Antigravity can still query Google. Mac Personal defers refresh for the active account.
- If agy is busy or unavailable, Google may return a Gemini balance without a period. Reuse a saved period only if exactly one future reset matches and the tier has not changed.
- Mark saved Gemini balances as **Cached** until reset or five hours after the original reading, whichever comes first. A verified weekly-only response clears 5h.
- Exclude expired quota readings from alerts. Slack summaries omit email addresses and nicknames.
- Call `ProviderSnapshots.Invalidate(account)` for a changed snapshot or `Clear()` for a changed list.
- Windows shares a timer across visible cards. Mac uses Core Animation and Metal.

## Local data

```text
userdata/data/
  accounts.json
  codex_accounts.json
  api-projects.json
  account_aliases.json
  tokens.json
  notification_settings.json
  workspace_view.json
  projects-v1.json
  codex-profiles/
  agy-profiles/
  gemini-api-profiles/
  openai-api-profiles/
```

- `NotificationService` retries a failed write twice. It warns once and keeps the latest settings for the next edit or shutdown.
- `workspace_view.json` saves filters, sort order and grouping. Search text stays in memory.
- Windows stores runtime files beside the executable. Mac defaults to Application Support. Mac Personal also supports portable and custom locations.<br>
  Credentials are stored separately from normal account exports and encrypted where applicable.
- App tokens and Slack secrets use Windows user protection or a key stored in Mac Keychain.<br>
  Existing tokens migrate after verification. Do not share the data folder with older versions.
- Workspaces without a selected folder live under `AIUsageMonitor Workspaces` in the user home directory. Moving app data leaves these files in place.
- Each Codex CLI profile uses its own `CODEX_HOME` and temporary directory.<br>
  A missing profile requires sign-in.
- Local encryption helps prevent accidental exposure.<br>
  Protect the OS account and the entire `userdata` directory.
- Exclude private notes, credentials, logs, runtime files, and build outputs from Git and release packages.

### Windows session logs

The app keeps the last 10 runs in `userdata/diagnostics/`.<br>
Match `source` and the process-local `request` number across input, frame and result events. `ms` measures elapsed time from the same input with `Stopwatch`. A frame callback does not measure when the monitor displayed the pixels.<br>
Each account result includes a provider and outcome. No account identifier, key or prompt is recorded.<br>
Batch logs show successful reads out of all targets in `completed`. The `skipped` count includes `busy` accounts.<br>
Failed, deferred and slow requests (at least five seconds) include the provider and elapsed time.<br>
`AgyTiming` shows each Antigravity attempt in milliseconds. A skipped step is `-1`.<br>
Use `totalMs` for elapsed time. `usageMs` and the optional `creditsMs` can overlap within `cliMs`.<br>
`ok=1` means the app applied the result. Check `models`, `credits` and `cli` separately for Google quota, balance and CLI results.<br>
`Skipped` means the step did not apply. `Timeout` means the deadline passed. `AuthRequired` means the login needs attention.<br>
Diagnostics use UTC timestamps, build IDs, fixed events, exit and error codes, and numeric app frame locations.<br>
`UiCallbackFailed` identifies the operation that caught an error. The app may continue running.<br>
If storage is unavailable, the app stops at startup and shows a warning. A log requires a writable diagnostics folder.<br>
Logs omit account details, paths, exception messages, and response bodies.

- `active.log` tracks the current run.
- `exit.log` records a process exit. Window and tray exit requests have separate events.
- `fault.log` records an observed unhandled exception followed by process exit.
- `unknown.log` marks an unfinished session found on the next launch. It cannot distinguish a forced stop from a crash.

## Windows builds and cleanup

Requires the .NET 10 SDK and MAUI Windows workload.

| Purpose | Command | Output |
| --- | --- | --- |
| Development | `./build.ps1 -Target Development` | `build/development/` |
| Device test / portable release | `./build.ps1 -Target Device` | `build/device/` |
| Microsoft Store | `./build.ps1 -Target Store` | `build/store/` |
| Preview | `./build.ps1 -Target Preview` | `build/temp/preview/` |

Device checks the bundle with `verify-bundle.ps1` before creating the ZIP.<br>
Keep `AIDeck.exe` and its embedded `AIDeck.pri` in sync. Renaming the EXE breaks WinUI startup.<br>
It replaces `build/device/AIDeck.exe` and `build/device/AIDeck.zip` in place.<br>
The ZIP contains only the EXE. Keep a separate copy before building if you need an older release.

Run `./run-build.ps1 -Target Device` to extract native files under `build/temp/runtime/`.<br>
Opening the EXE directly uses the Windows temporary folder.

- Intermediate files go in `build/temp/msbuild/`.
- Build jobs use `build/temp/jobs/`.
- Keep temporary tools and scripts in `build/temp/work/<task>/`.

Store packaging requires an associated Store identity.<br>
Before submission, adapt runtime data paths for the packaged app and verify the MSIX on a clean machine.

```powershell
./clean-build.ps1 -Target Cache
./clean-build.ps1 -Target Legacy -WhatIf
```

`Cache` clears development builds, temporary files and unused app extractions under the user's temp folders.<br>
`Runtime` targets only Windows temp extractions. `Legacy` targets old dated build folders.<br>
`Device`, `Store` and `All` also remove the selected outputs. Preview the list with `-WhatIf` first.<br>
Folders holding `userdata` and active app caches are preserved.<br>
The entire `build/` tree is excluded from Git and publish inputs.

## Regression tests

Run the test projects from the repository root in PowerShell. Each project reports its own skipped checks.

```powershell
foreach ($test in Get-ChildItem -Path 'tests/*.Tests/*.csproj') {
    dotnet run --project $test.FullName -c Release
    if ($LASTEXITCODE -ne 0) { throw $test.Name }
}
```

Run the console tests on Windows and the full storage tests on macOS.<br>
Finish the console tests before UI checks. Losing window focus dismisses open menus.

## Documentation screenshots

The preview uses sample accounts and an in-memory project list. Each capture overwrites the last set of PNGs.

```powershell
./build.ps1 -Target Preview
./run-build.ps1 -Target Preview -AppArgs '--capture','--guide','--check-launch','--check-login'
# Copy the dark captures before switching to light.
./run-build.ps1 -Target Preview -AppArgs '--capture','--guide','--default','--light'
```

Copy from `build/temp/preview/documentation-preview-data/` after each run. Append `,'--ko'` to both commands for Korean.<br>
Publish English screens under `Preview/` and English dialogs and settings under `Preview/Guide/`. Put all Korean images under `Preview/ko/`.

| Theme | Screens | Dialogs and settings |
| --- | --- | --- |
| Dark | `Workspace.png`, `Projects.png` | `Launch-Agy-Medium.png` → `Launch-Options.png`, `LoginTarget.png` → `Login-Target.png` |
| Light | `Account-Details.png` | `Guide-Settings.png` → `Settings.png` |

`--check-launch` checks effort choices and layout. `--check-login` checks the selected account, anonymous mode and a new sign-in.<br>
For a full UI check, run the preview EXE with `--capture --ko --default --check-cards --check-projects --check-sheets --check-tray --check-activation --check-launch --check-login`.<br>
Replace `--default` with `--minimum` to check the smallest window.
