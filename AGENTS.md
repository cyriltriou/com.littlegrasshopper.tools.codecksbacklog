# Packages/com.littlegrasshopper.tools.codecksbacklog/AGENTS.md

## Purpose

This folder contains the Codecks backlog integration tool for Unity Editor.
It is development tooling only and must not affect gameplay runtime.

## Scope

- Applies to all files under `Packages/com.littlegrasshopper.tools.codecksbacklog/`.
- Canonical documentation:
  `Packages/com.littlegrasshopper.tools.codecksbacklog/Documentation~/Codecks_Backlog_System.md`.

## Boundaries

- `Runtime/`: domain and sync logic, no `UnityEditor` APIs.
- `Editor/`: UI, config, adapters, persistence, API calls.
- `Tests/EditMode/`: unit tests for parser, mapping, sync, conflicts.
- Runtime gameplay assemblies must never reference this tool.

## Assembly Rules

- Keep `CodecksBacklog.Core.asmdef` and `CodecksBacklog.Editor.asmdef` isolated.
- Editor assembly stays `includePlatforms: Editor`.
- Keep references minimal and explicit.

## Security

- API token must never be stored in versioned assets.
- Use `EditorPrefs` token storage only.
- Never log token values.

## Validation

- Unit tests are required for non-trivial logic changes.
- Run at minimum:
  - parser tests,
  - status mapping tests,
  - sync diff/conflict tests.
- Keep smoke flow working:
  `Import ActionPlan -> Connect -> Pull -> Push`.

## Package Readiness

- Keep code portable and backend-focused.
- Avoid project-specific dependencies outside adapters.
- Prefer paths/config values in ScriptableObject settings.
- Keep UPM layout stable:
  `Runtime/`, `Editor/`, `Tests/`, `Documentation~/`.
