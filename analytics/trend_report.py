#!/usr/bin/env python3
"""
HytaleQA quality trend and run-over-run diff reporter.

Consumes one or more HytaleQA JSON validation reports, computes:
- Pass rate, error/warning totals, and duration p95 across runs
- Diff against the previous run (new, fixed, and persistent findings)
- Breakdown by rule ID and category
- Standalone HTML dashboard + Markdown CI summary
"""

from __future__ import annotations

import argparse
import html
import json
import math
from collections import Counter
from pathlib import Path
from typing import Any


def issue_fingerprint(issue: dict[str, Any]) -> str:
    return f"{issue.get('ruleId', '')}|{issue.get('filePath', '')}|{issue.get('message', '')}"


def percentile(values: list[float], pct: float) -> float:
    if not values:
        return 0.0
    ordered = sorted(values)
    idx = min(len(ordered) - 1, max(0, math.ceil((pct / 100.0) * len(ordered)) - 1))
    return float(ordered[idx])


def load_runs(paths: list[Path]) -> list[dict[str, Any]]:
    runs: list[dict[str, Any]] = []
    for path in paths:
        data = json.loads(path.read_text(encoding="utf-8"))
        data["_sourceFile"] = path.name
        runs.append(data)
    runs.sort(key=lambda r: (r.get("startedUtc", ""), r["_sourceFile"]))
    return runs


def compute_diff(previous: dict[str, Any] | None, current: dict[str, Any]) -> dict[str, list[dict[str, Any]]]:
    curr_map = {issue_fingerprint(i): i for i in current.get("issues", [])}
    if previous is None:
        return {
            "new": list(curr_map.values()),
            "fixed": [],
            "persistent": [],
        }

    prev_map = {issue_fingerprint(i): i for i in previous.get("issues", [])}
    return {
        "new": [curr_map[k] for k in curr_map.keys() - prev_map.keys()],
        "fixed": [prev_map[k] for k in prev_map.keys() - curr_map.keys()],
        "persistent": [curr_map[k] for k in curr_map.keys() & prev_map.keys()],
    }


def analyze_history(runs: list[dict[str, Any]]) -> dict[str, Any]:
    if not runs:
        raise ValueError("At least one JSON report is required.")

    durations = [float(r.get("durationMs", 0)) for r in runs]
    passed_runs = sum(1 for r in runs if r.get("errorCount", 0) == 0 and r.get("filesScanned", 0) > 0)
    rule_counts: Counter[str] = Counter()
    category_counts: Counter[str] = Counter()

    for run in runs:
        for issue in run.get("issues", []):
            rule_counts[issue.get("ruleId", "UNKNOWN")] += 1
            category_counts[issue.get("category", "Unknown")] += 1

    latest = runs[-1]
    previous = runs[-2] if len(runs) >= 2 else None
    diff = compute_diff(previous, latest)

    return {
        "runCount": len(runs),
        "passedRuns": passed_runs,
        "passRatePct": round((passed_runs / len(runs)) * 100.0, 1),
        "durationAvgMs": round(sum(durations) / len(durations), 1),
        "durationP95Ms": round(percentile(durations, 95.0), 1),
        "latestRun": {
            "source": latest["_sourceFile"],
            "targetKind": latest.get("targetKind"),
            "filesScanned": latest.get("filesScanned", 0),
            "errorCount": latest.get("errorCount", 0),
            "warningCount": latest.get("warningCount", 0),
            "durationMs": latest.get("durationMs", 0),
        },
        "diff": {
            "newCount": len(diff["new"]),
            "fixedCount": len(diff["fixed"]),
            "persistentCount": len(diff["persistent"]),
            "new": diff["new"],
            "fixed": diff["fixed"],
            "persistent": diff["persistent"],
        },
        "topRules": rule_counts.most_common(10),
        "categories": dict(category_counts),
        "timeline": [
            {
                "source": r["_sourceFile"],
                "startedUtc": r.get("startedUtc", ""),
                "filesScanned": r.get("filesScanned", 0),
                "errors": r.get("errorCount", 0),
                "warnings": r.get("warningCount", 0),
                "durationMs": r.get("durationMs", 0),
            }
            for r in runs
        ],
    }


def render_markdown(summary: dict[str, Any]) -> str:
    diff = summary["diff"]
    latest = summary["latestRun"]
    lines = [
        "# HytaleQA Quality Trend & Diff Summary",
        "",
        f"- **Runs analyzed:** {summary['runCount']} (pass rate: {summary['passRatePct']}%)",
        f"- **Scan latency:** avg {summary['durationAvgMs']} ms, p95 {summary['durationP95Ms']} ms",
        f"- **Latest run (`{latest['source']}`):** {latest['filesScanned']} files, {latest['errorCount']} errors, {latest['warningCount']} warnings",
        f"- **Diff vs previous run:** +{diff['newCount']} new, -{diff['fixedCount']} fixed, {diff['persistentCount']} persistent",
        "",
        "## Top Rules Across History",
        "",
    ]

    if summary["topRules"]:
        lines.append("| Rule ID | Occurrences |")
        lines.append("|---|---:|")
        for rule_id, count in summary["topRules"]:
            lines.append(f"| `{rule_id}` | {count} |")
    else:
        lines.append("No findings recorded across analyzed runs.")

    lines.append("")
    lines.append("## Run Timeline")
    lines.append("")
    lines.append("| Run | Files | Errors | Warnings | Duration (ms) |")
    lines.append("|---|---:|---:|---:|---:|")
    for item in summary["timeline"]:
        lines.append(
            f"| `{item['source']}` | {item['filesScanned']} | {item['errors']} | {item['warnings']} | {item['durationMs']} |"
        )
    lines.append("")
    return "\n".join(lines)


def render_html(summary: dict[str, Any]) -> str:
    diff = summary["diff"]
    latest = summary["latestRun"]

    def esc(val: Any) -> str:
        return html.escape(str(val))

    rule_rows = "\n".join(
        f"<tr><td><code>{esc(rule)}</code></td><td>{count}</td></tr>"
        for rule, count in summary["topRules"]
    ) or "<tr><td colspan='2'>No findings recorded.</td></tr>"

    timeline_rows = "\n".join(
        "<tr>"
        f"<td><code>{esc(r['source'])}</code></td>"
        f"<td>{r['filesScanned']}</td>"
        f"<td class='{'err' if r['errors'] else 'ok'}'>{r['errors']}</td>"
        f"<td class='{'warn' if r['warnings'] else 'ok'}'>{r['warnings']}</td>"
        f"<td>{r['durationMs']} ms</td>"
        "</tr>"
        for r in summary["timeline"]
    )

    return f"""<!doctype html>
<html lang="en">
<head>
  <meta charset="utf-8" />
  <meta name="viewport" content="width=device-width, initial-scale=1" />
  <title>HytaleQA Quality Trend Report</title>
  <style>
    body {{ font-family: system-ui, -apple-system, Segoe UI, sans-serif; background: #10141b; color: #e6edf5; margin: 0; padding: 24px; }}
    .wrap {{ max-width: 980px; margin: 0 auto; }}
    h1, h2 {{ color: #f6f9fc; }}
    .grid {{ display: grid; grid-template-columns: repeat(auto-fit, minmax(180px, 1fr)); gap: 12px; margin: 16px 0 24px; }}
    .card {{ background: #18202c; border: 1px solid #2b374a; border-radius: 8px; padding: 14px; }}
    .label {{ font-size: 12px; color: #95a5bc; text-transform: uppercase; letter-spacing: 0.04em; }}
    .value {{ font-size: 24px; font-weight: 700; margin-top: 4px; }}
    table {{ width: 100%; border-collapse: collapse; background: #18202c; border: 1px solid #2b374a; border-radius: 8px; overflow: hidden; margin-bottom: 24px; }}
    th, td {{ text-align: left; padding: 10px 12px; border-bottom: 1px solid #263244; font-size: 14px; }}
    th {{ background: #1f2938; color: #b7c6db; }}
    code {{ color: #8cc4ff; }}
    .ok {{ color: #7ee787; font-weight: 600; }}
    .warn {{ color: #f6c177; font-weight: 600; }}
    .err {{ color: #ff7b72; font-weight: 600; }}
  </style>
</head>
<body>
  <div class="wrap">
    <h1>HytaleQA Quality Trend Report</h1>
    <div class="grid">
      <div class="card"><div class="label">Runs Analyzed</div><div class="value">{summary['runCount']}</div></div>
      <div class="card"><div class="label">Pass Rate</div><div class="value">{summary['passRatePct']}%</div></div>
      <div class="card"><div class="label">Duration p95</div><div class="value">{summary['durationP95Ms']} ms</div></div>
      <div class="card"><div class="label">New / Fixed / Persistent</div><div class="value">+{diff['newCount']} / -{diff['fixedCount']} / {diff['persistentCount']}</div></div>
      <div class="card"><div class="label">Latest Errors</div><div class="value {'err' if latest['errorCount'] else 'ok'}">{latest['errorCount']}</div></div>
    </div>

    <h2>Run History</h2>
    <table>
      <thead><tr><th>Report</th><th>Files</th><th>Errors</th><th>Warnings</th><th>Duration</th></tr></thead>
      <tbody>{timeline_rows}</tbody>
    </table>

    <h2>Top Triggered Rules</h2>
    <table>
      <thead><tr><th>Rule ID</th><th>Count</th></tr></thead>
      <tbody>{rule_rows}</tbody>
    </table>
  </div>
</body>
</html>
"""


def main() -> int:
    parser = argparse.ArgumentParser(description="Generate HytaleQA trend dashboard and run diff.")
    parser.add_argument("inputs", nargs="+", help="Ordered JSON validation reports from HytaleQA CLI.")
    parser.add_argument("--html-out", help="Output path for standalone HTML trend dashboard.")
    parser.add_argument("--md-out", help="Output path for Markdown CI summary.")
    parser.add_argument("--json-out", help="Output path for machine-readable summary JSON.")
    args = parser.parse_args()

    runs = load_runs([Path(p) for p in args.inputs])
    summary = analyze_history(runs)

    md = render_markdown(summary)
    if args.md_out:
        out = Path(args.md_out)
        out.parent.mkdir(parents=True, exist_ok=True)
        out.write_text(md, encoding="utf-8")
    else:
        print(md)

    if args.html_out:
        out = Path(args.html_out)
        out.parent.mkdir(parents=True, exist_ok=True)
        out.write_text(render_html(summary), encoding="utf-8")

    if args.json_out:
        out = Path(args.json_out)
        out.parent.mkdir(parents=True, exist_ok=True)
        out.write_text(json.dumps(summary, indent=2), encoding="utf-8")

    return 0


if __name__ == "__main__":
    raise SystemExit(main())
