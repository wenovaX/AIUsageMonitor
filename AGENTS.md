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
