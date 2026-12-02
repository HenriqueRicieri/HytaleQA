# HytaleQA Tester Guide

This guide is for QA testers, designers, and mod creators who want to check a Hytale asset pack, inspect a staging server configuration, or turn a noisy server crash log into a clean bug report without touching code.

## Option 1: Using the Desktop Workbench (No Command Line)

1. Start the desktop app:
   ```bash
   dotnet run --project src/HytaleQA.App/HytaleQA.App.csproj
   ```
2. **To check an asset pack:**
   - Stay on the **Pack & Server Validator** tab.
   - Click **Browse** next to **Asset Pack Folder** and select the folder containing `manifest.json`.
   - Click **Validate Pack**.
   - Filter findings by **Error** or **Warning**, or type a file name or rule ID in the search box.
   - Click **Export Report...** to save a Markdown summary to attach to a bug ticket.
3. **To check a staging server:**
   - Click **Browse** next to **Server Directory** (the folder with `config.json`, `permissions.json`, and `universe/worlds/`).
   - Click **Validate Server**.
4. **To build a bug report from a server crash:**
   - Switch to the **Log Analyzer & Bug Report Helper** tab.
   - Click **Browse** and open `logs/latest.log` or an archived `.log.gz` file.
   - Click **Analyze Log**.
   - Review the deduplicated error clusters on the left and copy or export the generated Markdown bug report on the right.

## Option 2: Running from the Command Line

Validate a pack before uploading or merging a PR:

```bash
dotnet run --project src/HytaleQA.Cli/HytaleQA.Cli.csproj -- validate-pack samples/packs/valid-pack --strict
```

If your pack references base-game items (for example vanilla ores or workbench materials), list those IDs one per line in a text file and pass `--known-ids`:

```bash
dotnet run --project src/HytaleQA.Cli/HytaleQA.Cli.csproj -- validate-pack ./my-mod --known-ids ./base-game-ids.txt
```

Analyze a server crash log and save a ready-to-file bug report:

```bash
dotnet run --project src/HytaleQA.Cli/HytaleQA.Cli.csproj -- analyze-log samples/logs/crash-session.log --out bug-report.md
```

## Reading the Rule Codes

| Prefix | Area | What it catches |
|---|---|---|
| `HYT-MAN-*` | Manifest | Missing `manifest.json`, bad SemVer, invalid Java `Main` path, malformed dependencies, `IncludesAssetPack` mismatch |
| `HYT-DATA-*` | Server JSON | Malformed JSON syntax, duplicate IDs, negative stack/recipe/drop values, missing required fields |
| `HYT-REF-*` | Cross-references | Broken `ItemId` links in recipes/drops/NPCs, missing files under `Common/`, case mismatches that work on Windows but break on Linux servers |
| `HYT-ASSET-*` | Binary assets | 0-byte files, corrupt PNG/OGG headers, non-power-of-two textures, unreferenced orphan files bloating pack sync size |
| `HYT-SRV-*` | Server config | Unsafe `MaxPlayers` or `MaxViewRadius`, invalid operator UUIDs/levels, worlds with `IsSavingChunks: false` |
| `HYT-LOG-*` | Server logs | `OutOfMemoryError`, interactive OAuth login stalls, `JsonSyntaxException`, tick lag spikes, plugin warnings, grouped stack traces |

## Exit Codes (For CI and Scripts)

- `0`: Quality gate passed.
- `1`: Quality gate failed (validation errors, zero files scanned, strict warnings, or exceeded benchmark budget).
- `2`: Invalid CLI usage or missing input file.
