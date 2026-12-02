# HytaleQA

Automated QA validation, dedicated server log triage, quality trend reporting, and a desktop workbench for Hytale asset packs, mods, and server configurations.

## Why This Tool Exists

Hytale's server-first architecture syncs `Server/` JSON definitions and `Common/` assets from the dedicated server to connecting clients. A single mistyped `ItemId` in a drop table, a case-mismatched PNG path that passes on Windows but fails on Linux hosts, a corrupt texture header, or a disabled `IsSavingChunks` world flag usually surfaces late during manual playtesting.

HytaleQA moves those checks into CI and gives non-technical QA testers a desktop UI and one-click bug report helper:

- **Static content & cross-reference gate (`HytaleQA.Core`, C# / .NET 10):** validates `manifest.json`, `Server/` JSON definitions (Items, Recipes, Drops, NPC Roles, BlockTypes), `Common/` asset integrity (case-sensitive path matching on Windows and Linux, PNG/OGG header checks, power-of-two texture warnings, orphan detection), and dedicated server configs (`config.json`, `permissions.json`, `universe/worlds/*/config.json`).
- **Server log analyzer & bug report helper:** parses `logs/latest.log` and archived `.log.gz` files, clusters duplicate exceptions by normalized fingerprint, flags OOM crashes, OAuth auth stalls, JSON syntax failures, and tick lag warnings, and renders a Markdown bug report ready for issue trackers.
- **Desktop QA workbench (`HytaleQA.App`, Avalonia UI / MVVM):** lets manual testers and mod creators browse a pack or crash log, filter findings by severity or rule ID, and export Markdown, JSON, SARIF, or JUnit reports.
- **Headless GUI E2E harness (`tools/HytaleQA.E2E`):** launches the real Avalonia window headless, runs pack validation and log analysis flows, verifies UI counts and gate states, captures PNG screenshots, and exits non-zero on failure.
- **Quality trends & run-over-run diff (`analytics/trend_report.py`, Python 3):** tracks pass rate and p95 scan duration across runs, computes new/fixed/persistent findings against the previous run, and builds a standalone HTML dashboard plus a Markdown CI summary.
- **Scale & performance regression gate (`hytale-qa bench`):** generates deterministic synthetic packs (2,000+ files) to guard validation throughput and managed heap delta in CI.

## Desktop Workbench Preview

Captured by the headless Avalonia E2E harness (`tools/HytaleQA.E2E`):

![Pack and Server Validator Workbench](docs/images/validator-workbench.png)

![Log Analyzer and Bug Report Helper](docs/images/log-analyzer-workbench.png)

## Repository Layout

```text
src/HytaleQA.Core/         Validation engine, log analyzer, synthetic fixture generator, SARIF/JUnit/JSON/Markdown writers
src/HytaleQA.Cli/          CLI entrypoint with CI exit codes (0 pass, 1 gate fail, 2 fatal/usage)
src/HytaleQA.App/          Cross-platform Avalonia desktop workbench for QA testers and creators
tools/HytaleQA.E2E/        Headless Avalonia end-to-end test harness
tests/HytaleQA.Tests/      xUnit test suite covering validators, log clustering, fixtures, and report writers
analytics/                 Python trend/diff reporter and black-box CLI acceptance test suite
samples/                   Clean and intentionally broken Hytale packs, server configs, and crash logs
ci/gitlab-ci.example.yml   Drop-in GitLab CI pipeline template with JUnit integration
action.yml                 Reusable GitHub Action for Hytale mod and asset pack repositories
docs/TESTER-GUIDE.md       Usage guide written for manual QA testers and modders
```

## Quick Start

### Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- Python 3.10+ (standard library only, no third-party pip packages required)

### Build and Run All Tests

```bash
dotnet build HytaleQA.sln -c Release
dotnet test tests/HytaleQA.Tests/HytaleQA.Tests.csproj -c Release
dotnet run -c Release --project tools/HytaleQA.E2E/HytaleQA.E2E.csproj
python -m unittest discover -s analytics -p "test_*.py" -v
```

### CLI Examples

```bash
# Validate a Hytale asset pack strictly and emit SARIF + JUnit for CI
dotnet run --project src/HytaleQA.Cli/HytaleQA.Cli.csproj -- \
  validate-pack samples/packs/valid-pack --strict \
  --sarif-out reports/pack.sarif \
  --junit-out reports/pack.junit.xml

# Inspect a broken pack (exits 1)
dotnet run --project src/HytaleQA.Cli/HytaleQA.Cli.csproj -- \
  validate-pack samples/packs/broken-pack

# Validate dedicated server configs and world flags
dotnet run --project src/HytaleQA.Cli/HytaleQA.Cli.csproj -- \
  validate-server samples/server/valid-server --strict

# Turn a dedicated server crash log (plain or .log.gz) into a Markdown bug report
dotnet run --project src/HytaleQA.Cli/HytaleQA.Cli.csproj -- \
  analyze-log samples/logs/crash-session.log --out reports/bug-report.md

# Run the synthetic 2,000+ file performance regression gate
dotnet run --project src/HytaleQA.Cli/HytaleQA.Cli.csproj -- \
  bench --items 700 --drops 150 --npcs 80 --max-ms 15000
```

### Use in Your Own Hytale Pack Repository (GitHub Actions)

```yaml
- uses: HenriqueRicieri/HytaleQA@main
  with:
    pack-path: ./my-asset-pack
    strict: "true"
```

For GitLab CI teams, see [ci/gitlab-ci.example.yml](ci/gitlab-ci.example.yml). For non-technical QA testers, see [docs/TESTER-GUIDE.md](docs/TESTER-GUIDE.md).

## CI Pipeline Architecture

The repository runs a four-stage GitHub Actions pipeline on every push, pull request, and weekday morning schedule:

1. **Build & xUnit Suite (Ubuntu + Windows matrix):** builds with `TreatWarningsAsErrors=true`, runs xUnit tests, and uploads TRX + Cobertura coverage artifacts.
2. **CLI Acceptance, Dogfood & Quality Trends:** runs the Python black-box acceptance suite, dogfoods the CLI against clean/broken packs and crash logs, computes the run-over-run diff with `analytics/trend_report.py`, publishes the Markdown summary to `$GITHUB_STEP_SUMMARY`, and uploads the standalone HTML trend dashboard.
3. **Scale & Memory Regression Gate:** generates 2,000+ synthetic pack files and fails the build if validation breaches the latency budget.
4. **Headless Desktop GUI E2E Harness:** drives `HytaleQA.App` headless, verifies UI filters, status summaries, and bug report export, and uploads captured screenshots.

## License

MIT. See [LICENSE](LICENSE).
