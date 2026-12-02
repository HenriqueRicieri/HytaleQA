# HytaleQA

[![HytaleQA CI](https://github.com/HenriqueRicieri/HytaleQA/actions/workflows/ci.yml/badge.svg)](https://github.com/HenriqueRicieri/HytaleQA/actions/workflows/ci.yml)

Static asset-pack validator, dedicated server log analyzer, quality trend reporter, and Avalonia desktop workbench for Hytale packs and servers.

## What problem this solves

Hytale syncs `Server/` JSON definitions and `Common/` assets from the dedicated server to connecting clients. A mistyped `ItemId` in a recipe or drop table, a texture path whose casing works on Windows but breaks on a Linux server, a corrupt PNG header, or a world left with `IsSavingChunks: false` usually turns up only after someone boots a build and tests it by hand.

Server crash logs (`logs/latest.log` and archived `.log.gz` files) have the same kind of drag: when a chunk generator or asset error repeats fifty times, manual testers end up grepping raw text just to attach a clean stack trace to a bug ticket.

HytaleQA pulls both jobs into CI and into a small desktop app:

- `HytaleQA.Core` (C# / .NET 10) checks `manifest.json`, resolves cross-references across `Server/` content (Items, Recipes, Drops, NPC Roles, BlockTypes), verifies exact case-sensitive file paths under `Common/` even on Windows, checks PNG and OGG headers plus power-of-two texture dimensions, flags unused orphan files, and validates `config.json`, `permissions.json`, and `universe/worlds/*/config.json`.
- The log analyzer reads plain or gzipped server logs, strips variable coordinates and numbers to group repeated stack traces into single clusters, flags OOM crashes, OAuth login stalls, `JsonSyntaxException` failures, and tick-lag warnings, and writes a Markdown bug report template.
- `HytaleQA.App` (Avalonia UI, MVVM) gives manual testers and modders a GUI to pick a pack folder or log file, filter findings by severity or rule ID, and export Markdown, JSON, SARIF, or JUnit without touching a terminal.
- `tools/HytaleQA.E2E` drives the real Avalonia window headless, runs pack validation and log analysis flows, checks the rendered counts and gate state, saves PNG screenshots, and exits non-zero on any mismatch.
- `analytics/trend_report.py` (Python 3 stdlib) reads JSON reports across runs, diffs the latest run against the previous one (new, fixed, and persistent findings), calculates pass rate and p95 scan duration, and builds a standalone HTML report alongside a Markdown CI summary.
- `hytale-qa bench` generates a deterministic synthetic pack (2,300+ files) and enforces a validation latency budget in CI.

## Real-world validation (Hytale Early Access)

Running the initial validators and log parser against a local Hytale Early Access installation (6 client session logs, 4 singleplayer server logs, a live world save, and the `Assets.zip` schema layout with 68,844 entries; no proprietary game files are committed) surfaced concrete mismatches that were fixed and covered by anonymized unit tests:

- **Log formats and noise clustering:** Real Hytale Early Access server logs use `[YYYY/MM/DD HH:mm:ss  LEVEL] [Context] Message` with Google Flogger `[CONTEXT ratelimit_period="..."]` suffixes, `> TICK_STEP` chunk overruns, and JVM `$$Lambda/0x...@hash` tokens, while client logs use NLog pipe-delimited lines (`timestamp|LEVEL|Context|Message`, sometimes with empty context). Supporting both formats and normalizing duration tuples, negative chunk coordinates, lambda hashes, and Flogger rate-limit tags took real-log parsing from 0 entries to:
  - **Client logs:** 4.26 MB session log (`21,887` lines) parsed in **84 ms** (`21,824` structured entries, version `0.6.3`); all 6 local client logs (`6.56 MB`, `38,492` lines) parse in `15-84 ms` each.
  - **Server logs:** 4 local server logs (`1.03 MB`, `7,481` lines) parse in `52-68 ms` each, extracting exact build versions, all `79` core plugins, and `HYT-LOG-004` tick-overrun diagnostics while collapsing **1,086 raw `SEVERE` entries into 101 unique clusters** (for example, `326 -> 31` on the largest server log).
- **Save and server config false positives:** Real `permissions.json` maps `groups` directly to string arrays (`"OP": ["*"]`) alongside a `users` UUID map, and singleplayer `config.json` omits dedicated-server keys. Aligning `ServerConfigValidator` eliminated 2 false-positive `HYT-SRV-004` errors and 1 warning on a live save (5 files scanned in **12 ms**, strict gate `PASSED`) while adding range checks for `DaytimeDurationSeconds`, `NighttimeDurationSeconds`, and `Death` loss percentages.
- **Asset pack schema alignment:** Inspecting the shipped `Assets.zip` layout showed that vanilla `Server/Item/Items/` and `Server/NPC/Roles/` files derive their asset ID from the filename stem when top-level `Id` is omitted, ~35% of sampled `Recipe.Input` entries use `ResourceTypeId` instead of `ItemId`, `Server/Drops/` uses polymorphic `Container` trees (`Multiple`, `Single`, `Choice`) with nested `Item.ItemId`, and block definitions also live under `Server/Item/Block/`. `AssetPackValidator` now supports both the Early Access schemas and the simpler pack format.

## Desktop workbench

Screenshots captured by `tools/HytaleQA.E2E` during CI:

![Pack and Server Validator Workbench](docs/images/validator-workbench.png)

![Log Analyzer and Bug Report Helper](docs/images/log-analyzer-workbench.png)

Quality trend and run-over-run diff dashboard generated by `analytics/trend_report.py`:

![HytaleQA Quality Trend Report](docs/images/trend-dashboard.png)

## Layout

```text
src/HytaleQA.Core/         Validators, log analyzer, synthetic pack generator, SARIF/JUnit/JSON/Markdown writers
src/HytaleQA.Cli/          CLI with CI exit codes (0 pass, 1 gate fail, 2 usage/IO error)
src/HytaleQA.App/          Avalonia desktop workbench for QA testers and creators
tools/HytaleQA.E2E/        Headless Avalonia end-to-end harness
tests/HytaleQA.Tests/      xUnit tests for validators, log clustering, fixtures, and report writers
analytics/                 Python trend/diff reporter and black-box CLI acceptance suite
samples/                   Clean and intentionally broken packs, server configs, and crash logs
ci/gitlab-ci.example.yml   GitLab CI template with JUnit report integration
action.yml                 Reusable GitHub Action for pack repositories
docs/TESTER-GUIDE.md       Guide for manual QA testers and modders
```

## Build and run

Requirements: .NET 10 SDK and Python 3.10+ (standard library only).

```bash
dotnet build HytaleQA.sln -c Release
dotnet test tests/HytaleQA.Tests/HytaleQA.Tests.csproj -c Release
dotnet run -c Release --project tools/HytaleQA.E2E/HytaleQA.E2E.csproj
python -m unittest discover -s analytics -p "test_*.py" -v
```

CLI examples:

```bash
# Validate a pack strictly and emit SARIF + JUnit for CI
dotnet run --project src/HytaleQA.Cli/HytaleQA.Cli.csproj -- \
  validate-pack samples/packs/valid-pack --strict \
  --sarif-out reports/pack.sarif \
  --junit-out reports/pack.junit.xml

# Run against the intentionally broken sample pack (exits 1)
dotnet run --project src/HytaleQA.Cli/HytaleQA.Cli.csproj -- \
  validate-pack samples/packs/broken-pack

# Check dedicated server configs and world save flags
dotnet run --project src/HytaleQA.Cli/HytaleQA.Cli.csproj -- \
  validate-server samples/server/valid-server --strict

# Build a Markdown bug report from a server log or .log.gz archive
dotnet run --project src/HytaleQA.Cli/HytaleQA.Cli.csproj -- \
  analyze-log samples/logs/crash-session.log --out reports/bug-report.md

# Run the synthetic 2,300+ file throughput and heap benchmark
dotnet run --project src/HytaleQA.Cli/HytaleQA.Cli.csproj -- \
  bench --items 700 --drops 150 --npcs 80 --max-ms 15000
```

## Using in CI

GitHub Actions (reusable composite action):

```yaml
- uses: HenriqueRicieri/HytaleQA@main
  with:
    pack-path: ./my-asset-pack
    strict: "true"
```

For GitLab CI, copy [ci/gitlab-ci.example.yml](ci/gitlab-ci.example.yml). For non-technical usage, see [docs/TESTER-GUIDE.md](docs/TESTER-GUIDE.md).

This repo's own workflow (`.github/workflows/ci.yml`) runs on pushes, pull requests, and a weekday morning schedule:

1. Builds with `TreatWarningsAsErrors=true` and runs the xUnit suite on Ubuntu and Windows, uploading TRX and Cobertura coverage artifacts.
2. Runs the Python black-box CLI acceptance tests, dogfoods the CLI on sample packs and crash logs, computes the run-over-run diff with `analytics/trend_report.py`, appends the summary to `$GITHUB_STEP_SUMMARY`, and uploads the HTML trend report.
3. Generates 2,300+ synthetic pack files and fails the job if validation exceeds the latency budget.
4. Runs `tools/HytaleQA.E2E` on Windows and uploads the rendered screenshots and exported bug report.

## License

MIT. See [LICENSE](LICENSE).
