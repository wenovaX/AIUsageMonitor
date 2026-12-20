# Developer Guide

[한국어](DEVELOPMENT.kr.md) · [User README](README.md)

## Stack

.NET 10 · .NET MAUI · Windows / WinUI 3<br>
H.NotifyIcon for the tray, SQLite for Cursor's local status database.

## Architecture

| Area | Main files |
| --- | --- |
| Startup and DI | `MauiProgram.cs`, `MainPage.xaml.cs` |
| Account workflow | `MainPage.Workspace.cs`, `MainPage.ApiProjects.cs`, `AccountFileService` |
| Refresh queue | `MainPage.Refresh.cs`, `RefreshCoordinator` |
| Provider access | `GoogleApiService`, `GoogleRadarService`, `AntigravityCliStatus`, `CodexCliService`, `CursorApiService`, `ApiProjectUsageService` |
| Account storage | `*AccountManagerService`, `TokenStorageService`, `AppDataPaths` |
| Workspace model | `ProviderAccountCatalog`, `ProviderQuotaSummary`, `WorkspaceHomeViewModel` |
| UI | `WorkspaceHomeView`, `WorkspaceGaugeTile`, `WorkspaceGaugeDrawable`, `AppPalette` |
| Notifications | `AccountDigestCoordinator`, `NotificationService` |

Services live for the app lifetime.<br>
Workspace views and their ViewModel belong to the window.<br>
Keep UI state local, reuse the shared gauge, and preserve control positions during refresh or detail transitions.

## Usage and refresh

- Antigravity reads account limits from the Google API.<br>
  CLI quota applies only when the CLI login matches the monitored account.<br>
  Merge results by group and time window.
- The Gemini card uses 5-hour and weekly windows when reported.<br>
  Keep unknown periods and other model data in the detail view.<br>
  Preserve valid cached data when no usable quota arrives.
- Codex reads account identity and limits through its account-specific CLI profile.<br>
  The legacy HTTP path supports older accounts.
- API projects use separate cards and provider credentials.<br>
  A Gemini API key can list models.<br>
  OpenAI Admin API access can report project usage and cost.
- `RefreshCoordinator` combines duplicate requests for each account, prioritizes manual refreshes, and limits concurrency.<br>
  Save successful results once the provider queue drains.

## Local data

```text
userdata/data/
  accounts.json
  codex_accounts.json
  cursor_accounts.json
  api-projects.json
  account_aliases.json
  tokens.json
  notification_settings.json
  codex-profiles/
```

- Keep runtime files beside the executable.<br>
  Credentials are stored separately from normal account exports and encrypted where applicable.
- Each Codex CLI profile uses its own `CODEX_HOME` and temporary directory.<br>
  A missing profile requires sign-in.
- Local encryption helps prevent accidental exposure.<br>
  Protect the OS account and the entire `userdata` directory.
- Exclude private notes, credentials, logs, runtime files, and build outputs from Git and release packages.

## Build and clean

Requires the .NET 10 SDK and MAUI Windows workload.

| Purpose | Command | Output |
| --- | --- | --- |
| Development | `./build.ps1 -Target Development` | `build/development/` |
| Device test / portable release | `./build.ps1 -Target Device` | `build/device/` |
| Microsoft Store | `./build.ps1 -Target Store` | `build/store/` |
| Preview | `./build.ps1 -Target Preview` | `build/temp/preview/` |

The Device build produces a standalone EXE and a ZIP.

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
```

Use `Device`, `Store`, or `All` to clean those output folders.<br>
Folders holding `userdata` are preserved.<br>
The entire `build/` tree is excluded from Git and publish inputs.

## Screenshots and diagnostics

Build with `./build.ps1 -Target Preview`.<br>
In the output folder, run `.\AIUsageMonitor.exe --capture`.<br>
The app saves three sample screens in `documentation-preview-data/` and exits.<br>
Copy the PNGs before running again with `--capture --ko` for Korean.<br>
For one screen, launch without `--capture` and press **F8**.

Debug-only Codex HTTP response logging is available with `AIUSAGEMONITOR_CODEX_RAW_LOG=1`.<br>
Keep raw logs local.
