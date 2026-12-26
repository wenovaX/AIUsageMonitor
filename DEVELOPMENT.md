# Developer Guide

[한국어](DEVELOPMENT.kr.md) · [User README](README.md)

## Architecture

The app uses .NET 10 and .NET MAUI with WinUI 3 on Windows and [Mac Catalyst](MAC_PORT.kr.md) on macOS.

| Area | Entry points |
| --- | --- |
| Startup and accounts | `MauiProgram.cs`, `MainPage.xaml.cs`, `MainPage.Workspace.cs` |
| Refresh | `MainPage.Refresh.cs`, `RefreshSchedule`, `RefreshCoordinator`, `NetworkWatcher` |
| Providers | `GoogleRadarService`, `AntigravityCliStatus`, `CodexCliService`, `ApiProjectUsageService` |
| Storage | `AppDataPaths`, `TokenStorageService`, `NotificationService`, `WorkspaceViewOptionsStore` |
| UI | `WorkspaceHomeViewModel`, `WorkspaceGaugeTile`, `WorkspaceGaugeDrawable`, [themes](Resources/Themes/README.md) |

## Sign-in and refresh

- Codex signs in with a fresh CLI profile. The old profile is replaced only after identity verification and a successful save.
- Save the account before queuing its first refresh. Users can manage accounts while the queue is offline.
- `RefreshSchedule` combines edits within 300 ms and waits for an active pass before starting another.
- `RefreshCoordinator` joins duplicate requests per account and prioritizes manual work. The queue resumes after three seconds of stable connectivity.
- Merge Antigravity CLI data only for a matching account. Keep the last valid quota if a response has no usable limits.
- Call `Invalidate(account)` for a changed snapshot or `Clear()` for a changed list.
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
  codex-profiles/
```

- `NotificationService` retries a failed write twice. It warns once and keeps the latest settings for the next edit or shutdown.
- `workspace_view.json` saves filters, sort order and grouping. Search text stays in memory.
- Windows stores runtime files beside the executable. Mac uses the app’s Application Support folder.<br>
  Credentials are stored separately from normal account exports and encrypted where applicable.
- App tokens and Slack secrets use Windows user protection or a key stored in Mac Keychain.<br>
  Existing tokens migrate after verification. Do not share the data folder with older versions.
- Slack alerts use account numbers and omit email addresses and nicknames.
- The Device build runs verify-bundle.ps1 before creating the ZIP.
- Each Codex CLI profile uses its own `CODEX_HOME` and temporary directory.<br>
  A missing profile requires sign-in.
- Local encryption helps prevent accidental exposure.<br>
  Protect the OS account and the entire `userdata` directory.
- Exclude private notes, credentials, logs, runtime files, and build outputs from Git and release packages.

### Windows session logs

The app keeps the last 10 runs in `userdata/diagnostics/`.<br>
The queue pauses offline and resumes pending work after three seconds of stable connectivity.<br>
Batch logs show completed and total requests. Failed, deferred and slow requests (at least five seconds) include the provider and elapsed time.<br>
Diagnostics use UTC timestamps, build IDs, fixed events, exit and error codes, and numeric app frame locations.<br>
Logs omit account details, paths, exception messages, and response bodies.

- `active.log` tracks the current run.
- `exit.log` records a process exit. Window and tray exit requests have separate events.
- `fault.log` records an observed unhandled exception followed by process exit.
- `unknown.log` marks an unfinished session found on the next launch. It cannot distinguish a forced stop from a crash.

## Build and clean

Requires the .NET 10 SDK and MAUI Windows workload.

| Purpose | Command | Output |
| --- | --- | --- |
| Development | `./build.ps1 -Target Development` | `build/development/` |
| Device test / portable release | `./build.ps1 -Target Device` | `build/device/` |
| Microsoft Store | `./build.ps1 -Target Store` | `build/store/` |
| Preview | `./build.ps1 -Target Preview` | `build/temp/preview/` |

Device replaces `build/device/AIUsageMonitor.exe` and `AIUsageMonitor.zip` in place.<br>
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
dotnet run --project tests/Localization.Tests/Localization.Tests.csproj -c Release
dotnet run --project tests/RefreshCoordinator.Tests/RefreshCoordinator.Tests.csproj -c Release
dotnet run --project tests/SessionLog.Tests -c Release
dotnet run --project tests/Privacy.Tests -c Release
dotnet run --project tests/AccountCleanup.Tests -c Release
```

`Cache` clears development builds, temporary files and unused app extractions under the user's temp folders.<br>
`Runtime` targets only Windows temp extractions. `Legacy` targets old dated build folders.<br>
`Device`, `Store` and `All` also remove the selected outputs. Preview the list with `-WhatIf` first.<br>
Folders holding `userdata` and active app caches are preserved.<br>
The entire `build/` tree is excluded from Git and publish inputs.

## Documentation screenshots

Capture the isolated sample accounts. Copy the PNGs before changing languages.

```powershell
./build.ps1 -Target Preview
./run-build.ps1 -Target Preview -AppArgs '--capture','--guide'
./run-build.ps1 -Target Preview -AppArgs '--capture','--guide','--default','--light'
```

Append `,'--ko'` for Korean.<br>
Find the images in `build/temp/preview/documentation-preview-data/`.
