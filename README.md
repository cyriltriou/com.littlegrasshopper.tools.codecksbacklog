# com.littlegrasshopper.tools.codecksbacklog

Codecks backlog integration tool for Unity Editor.

## Package Layout

- `Runtime/`: domain model, parser, sync engine.
- `Editor/`: UI, API adapters, services, ScriptableObject config/cache types.
- `Tests/EditMode/`: EditMode tests.
- `Documentation~/`: package documentation.

## Project Assets (Writable)

Package code is immutable when consumed from Git/registry.
Working assets are created in the consumer project under:

- `Assets/BacklogTools/CodecksBacklog/Config/CodecksBacklogConfig.asset`
- `Assets/BacklogTools/CodecksBacklog/Cache/CodecksBacklogCache.asset`

## Development And Distribution Workflow

### 1. Distribute stable versions (consumer projects)

Use a Git tag in `Packages/manifest.json`:

```json
{
  "dependencies": {
    "com.littlegrasshopper.tools.codecksbacklog": "https://github.com/<org>/<repo>.git?path=/Packages/com.littlegrasshopper.tools.codecksbacklog#v0.1.0"
  }
}
```

### 2. Edit package locally (temporary)

Switch dependency to a local clone:

```json
{
  "dependencies": {
    "com.littlegrasshopper.tools.codecksbacklog": "file:../your-package-repo/Packages/com.littlegrasshopper.tools.codecksbacklog"
  }
}
```

### 3. Publish update

In package repo:

1. Commit changes.
2. Create a new tag (example: `v0.1.1`).
3. Push commit and tag.

Then switch consumer project back to the new Git tag (step 1 format).
