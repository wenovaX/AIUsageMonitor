# AIUsageMonitor agent instructions

## Build and temporary files

- Use `./build.ps1 -Target Development`, `Device`, `Store`, or `Preview` for Windows builds. Keep development binaries in `build/development/`, portable device releases in `build/device/`, and Store packages in `build/store/`.
- Put build intermediates under `build/temp/msbuild/` and temporary build jobs under `build/temp/jobs/`. Put screenshots in progress, downloaded tools, scratch scripts and other temporary work under `build/temp/work/<task>/`. Do not create scratch files in source directories or global temporary folders.
- Keep the executable-local `userdata/` and any existing runtime-data folders intact. Keep credentials and local notes out of Git and publish inputs.
- On macOS keep the main Release under `build/development/AIUsageMonitor/bin/Release/`. Use `-p:BuildLane=benchmark` for disposable Mac publishes instead of overriding the normal output path. After builds finish, run `./clean-build-mac.py` to clear `build/temp/` and generated Mac Catalyst Release files beside the app. Use `--dry-run` to preview. Preserve the signed Release bundle, Portable data and unrelated files.
- On Windows use `./clean-build.ps1 -Target Cache` for everyday cleanup. `Device`, `Store`, `Legacy`, and `All` explicitly select other generated outputs. Run with `-WhatIf` to preview. Preserve directories containing `userdata`.
