# AIUsageMonitor agent instructions

## Communication

- Think in compressed English using entities, causes, and actions. Use concise English keywords for states and actions.
- Keep progress logs to one line: `[Target] Status | Cause -> Action`.
- Report diffs, data, and actions. Explain when asked or when reporting a critical breaking change.
- Deliver final replies as concise Korean bullet points in 음슴체. Keep code, diffs, paths, CLI commands, and technical terms in English.

## Model routing

Choose the lowest suitable tier for each stage. Reassess when scope, uncertainty, or impact changes.

- L1 — `gpt-6-luna` / medium: inspection, copy edits, routine checks.
- L2 — `gpt-6.2-sol` / low: small changes with a clear fix.
- L3 — `gpt-6.2-sol` / medium: cross-component changes or unclear bugs.
- L4 — `gpt-6.2-sol` / high: critical decisions involving credentials, data loss, account or workspace isolation, or execution safety.

Use only Luna or Sol, including fallbacks. If the session cannot switch models, continue and report only runtime-confirmed switches. When handing off a stage, include the objective, constraints, diff, completion criteria, and any assigned account and workspace.

## Build and temporary files

- Use `./build.ps1 -Target Development`, `Device`, `Store`, or `Preview` for Windows builds. Keep development binaries in `build/development/`, portable device releases in `build/device/`, and Store packages in `build/store/`.
- Put build intermediates under `build/temp/msbuild/` and temporary build jobs under `build/temp/jobs/`. Put screenshots in progress, downloaded tools, scratch scripts and other temporary work under `build/temp/work/<task>/`. Do not create scratch files in source directories or global temporary folders.
- Keep the executable-local `userdata/` and any existing runtime-data folders intact. Keep credentials and local notes out of Git and publish inputs.
- On macOS keep the main Release under `build/development/AIUsageMonitor/bin/Release/`. Use `-p:BuildLane=benchmark` for disposable Mac publishes instead of overriding the normal output path. Run `./clean-build-mac.py --dry-run` then `./clean-build-mac.py` to clear only `build/temp/` after builds finish.
- On Windows use `./clean-build.ps1 -Target Cache` for everyday cleanup. `Device`, `Store`, `Legacy`, and `All` explicitly select other generated outputs. Run with `-WhatIf` to preview. Preserve directories containing `userdata`.
