# HytaleQA Tester Guide

How to validate a Hytale asset pack, check a staging server config, or turn a noisy crash log into a clean bug report.

## Desktop app (no command line)

Start the app:

```bash
dotnet run --project src/HytaleQA.App/HytaleQA.App.csproj
```

Checking an asset pack:

1. Stay on the `Pack & Server Validator` tab.
2. Click `Browse` next to `Asset Pack Folder` and pick the folder containing `manifest.json`.
3. Click `Validate Pack`.
4. Filter findings by severity (`Error` or `Warning`) or search by file name or rule ID.
5. Click `Export Report...` to save a Markdown summary for a ticket.

Checking a staging server:

1. Click `Browse` next to `Server Directory` (the folder with `config.json`, `permissions.json`, and `universe/worlds/`).
2. Click `Validate Server`.

Building a bug report from a crash log:

1. Switch to `Log Analyzer & Bug Report Helper`.
2. Open `logs/latest.log` or an archived `.log.gz` file and click `Analyze Log`.
3. Review the deduplicated error clusters on the left and copy or export the Markdown report on the right.

## Command line

Validate a pack before opening a PR:

```bash
dotnet run --project src/HytaleQA.Cli/HytaleQA.Cli.csproj -- validate-pack samples/packs/valid-pack --strict
```

If a pack references base-game items, put those IDs one per line in a text file and pass `--known-ids`:

```bash
dotnet run --project src/HytaleQA.Cli/HytaleQA.Cli.csproj -- validate-pack ./my-mod --known-ids ./base-game-ids.txt
```

Turn a crash log into a Markdown bug report:

```bash
dotnet run --project src/HytaleQA.Cli/HytaleQA.Cli.csproj -- analyze-log samples/logs/crash-session.log --out bug-report.md
```

## Rule prefixes

| Prefix | Area | What it catches |
|---|---|---|
| `HYT-MAN-*` | Manifest | Missing `manifest.json`, bad SemVer, invalid Java `Main` path, malformed dependencies, `IncludesAssetPack` mismatch |
| `HYT-DATA-*` | Server JSON | Malformed JSON syntax, duplicate IDs, negative stack/recipe/drop values, missing required fields |
| `HYT-REF-*` | Cross-references | Broken `ItemId` links in recipes/drops/NPCs, missing files under `Common/`, case mismatches that work on Windows but break on Linux servers |
| `HYT-ASSET-*` | Binary assets | 0-byte files, corrupt PNG/OGG headers, non-power-of-two textures, unreferenced orphan files |
| `HYT-SRV-*` | Server config | Unsafe `MaxPlayers` or `MaxViewRadius`, invalid operator UUIDs/levels, worlds with `IsSavingChunks: false` |
| `HYT-LOG-*` | Server logs | `OutOfMemoryError`, interactive OAuth login stalls, `JsonSyntaxException`, tick lag spikes, plugin warnings, grouped stack traces |

## Exit codes

- `0`: quality gate passed.
- `1`: quality gate failed (validation errors, zero files scanned, strict warnings, or exceeded benchmark budget).
- `2`: invalid CLI usage or missing input file.
