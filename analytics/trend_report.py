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
    sort_key = lambda item: (item.get("ruleId", ""), item.get("filePath", ""), item.get("message", ""))
    return {
        "new": sorted((curr_map[k] for k in curr_map.keys() - prev_map.keys()), key=sort_key),
        "fixed": sorted((prev_map[k] for k in prev_map.keys() - curr_map.keys()), key=sort_key),
        "persistent": sorted((curr_map[k] for k in curr_map.keys() & prev_map.keys()), key=sort_key),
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


def _render_trend_svg(timeline: list[dict[str, Any]]) -> str:
    width = 560
    height = 204
    pad_l = 36
    pad_r = 16
    pad_t = 22
    pad_b = 36
    plot_w = width - pad_l - pad_r
    plot_h = height - pad_t - pad_b

    max_val = max((r["errors"] + r["warnings"] for r in timeline), default=0)
    y_max = max(4, math.ceil(max_val / 4.0) * 4)

    grid_lines: list[str] = []
    for step in range(5):
        val = int(round(y_max * step / 4))
        y = pad_t + plot_h - (plot_h * step / 4)
        grid_lines.append(
            f'<line x1="{pad_l}" y1="{y:.1f}" x2="{width - pad_r}" y2="{y:.1f}" '
            f'stroke="#E4E2DA" stroke-width="1" />'
            f'<text x="{pad_l - 8}" y="{y + 3.5:.1f}" text-anchor="end" '
            f'fill="#767680" font-family="Segoe UI, -apple-system, sans-serif" font-size="10.5">{val}</text>'
        )

    n = max(1, len(timeline))
    slot_w = plot_w / n
    bar_w = min(44.0, max(14.0, slot_w * 0.34))

    bars: list[str] = []
    for idx, run in enumerate(timeline):
        cx = pad_l + slot_w * (idx + 0.5)
        err_h = (run["errors"] / y_max) * plot_h if y_max else 0.0
        warn_h = (run["warnings"] / y_max) * plot_h if y_max else 0.0
        base_y = pad_t + plot_h

        err_y = base_y - err_h
        warn_y = err_y - warn_h
        x = cx - bar_w / 2

        if err_h > 0:
            bars.append(
                f'<rect x="{x:.1f}" y="{err_y:.1f}" width="{bar_w:.1f}" height="{err_h:.1f}" '
                f'fill="#C43B2E" rx="1" />'
            )
        if warn_h > 0:
            bars.append(
                f'<rect x="{x:.1f}" y="{warn_y:.1f}" width="{bar_w:.1f}" height="{warn_h:.1f}" '
                f'fill="#D4892A" rx="1" />'
            )
        if err_h == 0 and warn_h == 0:
            bars.append(
                f'<rect x="{x:.1f}" y="{base_y - 3:.1f}" width="{bar_w:.1f}" height="3" '
                f'fill="#1E7A4C" rx="1" />'
            )

        total = run["errors"] + run["warnings"]
        label_y = min(warn_y, err_y) - 6 if total > 0 else base_y - 8
        total_txt = str(total) if total > 0 else "0 (clean)"
        total_col = "#17171A" if total > 0 else "#1E7A4C"
        bars.append(
            f'<text x="{cx:.1f}" y="{label_y:.1f}" text-anchor="middle" fill="{total_col}" '
            f'font-family="Segoe UI, -apple-system, sans-serif" font-size="11" font-weight="600">'
            f'{html.escape(total_txt)}</text>'
        )

        short_name = run["source"]
        if len(short_name) > 18:
            short_name = short_name[:15] + "..."
        bars.append(
            f'<text x="{cx:.1f}" y="{base_y + 15:.1f}" text-anchor="middle" fill="#4E4E56" '
            f'font-family="Segoe UI, -apple-system, sans-serif" font-size="11">{html.escape(short_name)}</text>'
            f'<text x="{cx:.1f}" y="{base_y + 29:.1f}" text-anchor="middle" fill="#8C8C96" '
            f'font-family="Segoe UI, -apple-system, sans-serif" font-size="10">{run["durationMs"]} ms</text>'
        )

    return (
        f'<svg viewBox="0 0 {width} {height}" width="100%" height="{height}" '
        f'role="img" aria-label="Findings trend per run">'
        + "".join(grid_lines)
        + "".join(bars)
        + "</svg>"
    )


def render_html(summary: dict[str, Any]) -> str:
    diff = summary["diff"]
    latest = summary["latestRun"]
    gate_passed = latest["errorCount"] == 0 and latest["filesScanned"] > 0

    def esc(val: Any) -> str:
        return html.escape(str(val))

    max_rule_count = max((c for _, c in summary["topRules"]), default=1)
    rule_rows = "\n".join(
        "<tr>"
        f"<td><code class='rule'>{esc(rule)}</code></td>"
        "<td class='bar-cell'>"
        f"<div class='bar-track'><span class='bar-fill' style='width:{(count / max_rule_count) * 100:.1f}%'></span></div>"
        "</td>"
        f"<td class='num'>{count}</td>"
        "</tr>"
        for rule, count in summary["topRules"]
    ) or "<tr><td colspan='3' class='empty'>No findings recorded.</td></tr>"

    timeline_rows = "\n".join(
        "<tr>"
        f"<td><code>{esc(r['source'])}</code></td>"
        f"<td class='num'>{r['filesScanned']}</td>"
        f"<td class='num {'err' if r['errors'] else 'ok'}'>{r['errors']}</td>"
        f"<td class='num {'warn' if r['warnings'] else 'ok'}'>{r['warnings']}</td>"
        f"<td class='num muted'>{r['durationMs']} ms</td>"
        f"<td class='num'><span class='pill {'pill-pass' if r['errors'] == 0 else 'pill-fail'}'>"
        f"{'Pass' if r['errors'] == 0 else 'Fail'}</span></td>"
        "</tr>"
        for r in summary["timeline"]
    )

    diff_entries: list[tuple[str, str, dict[str, Any]]] = []
    for item in diff["new"]:
        diff_entries.append(("New", "diff-new", item))
    for item in diff["persistent"]:
        diff_entries.append(("Open", "diff-open", item))
    for item in diff["fixed"]:
        diff_entries.append(("Fixed", "diff-fixed", item))

    shown_diff = diff_entries[:6]
    hidden_count = max(0, len(diff_entries) - len(shown_diff))

    diff_rows = "\n".join(
        "<tr>"
        f"<td><span class='pill {cls}'>{tag}</span></td>"
        f"<td><code class='rule'>{esc(item.get('ruleId', ''))}</code></td>"
        f"<td><code class='path'>{esc(item.get('filePath', ''))}</code></td>"
        f"<td class='msg'>{esc(item.get('message', ''))}</td>"
        "</tr>"
        for tag, cls, item in shown_diff
    ) or "<tr><td colspan='4' class='empty'>No changes between runs.</td></tr>"

    hidden_note = (
        f"<div class='table-foot'>Showing {len(shown_diff)} of {len(diff_entries)} diff entries "
        f"(+{hidden_count} additional entries in JSON summary).</div>"
        if hidden_count > 0
        else ""
    )

    trend_svg = _render_trend_svg(summary["timeline"])
    gate_cls = "gate-pass" if gate_passed else "gate-fail"
    gate_text = "Gate passed" if gate_passed else "Gate failed"

    return f"""<!doctype html>
<html lang="en">
<head>
  <meta charset="utf-8" />
  <meta name="viewport" content="width=device-width, initial-scale=1" />
  <title>HytaleQA Quality Trend Report</title>
  <style>
    :root {{
      --ground: #F4F2EC;
      --sheet: #FFFFFF;
      --well: #ECEAE2;
      --line: #DCD9CE;
      --line-soft: #E9E7DF;
      --ink: #17171A;
      --ink-2: #4E4E56;
      --ink-3: #787882;
      --accent: #B46212;
      --ok: #1B7445;
      --ok-bg: #EBF6EF;
      --ok-bd: #B6DEC6;
      --warn: #A15C07;
      --warn-bg: #FDF5E6;
      --warn-bd: #E8CFA0;
      --err: #B82E24;
      --err-bg: #FCECEB;
      --err-bd: #E8B8B4;
      --sans: "Segoe UI", -apple-system, BlinkMacSystemFont, "Helvetica Neue", Arial, sans-serif;
      --mono: Consolas, ui-monospace, SFMono-Regular, Menlo, monospace;
    }}
    * {{ box-sizing: border-box; }}
    body {{
      margin: 0;
      background: var(--ground);
      color: var(--ink);
      font-family: var(--sans);
      font-size: 13.5px;
      line-height: 1.45;
      font-variant-numeric: tabular-nums;
      -webkit-font-smoothing: antialiased;
    }}
    .page {{
      max-width: 1080px;
      margin: 0 auto;
      padding: 28px 24px 36px;
    }}
    .masthead {{
      display: flex;
      align-items: flex-end;
      justify-content: space-between;
      gap: 16px;
      padding-bottom: 16px;
      border-bottom: 2px solid var(--ink);
      margin-bottom: 20px;
    }}
    .brand-row {{
      display: flex;
      align-items: center;
      gap: 10px;
    }}
    .mark {{
      width: 24px;
      height: 24px;
      background: var(--ink);
      color: #F4C072;
      display: grid;
      place-items: center;
      font-weight: 700;
      font-size: 11px;
      letter-spacing: 0.02em;
      border-radius: 2px;
      flex-shrink: 0;
    }}
    h1 {{
      margin: 0;
      font-size: 21px;
      font-weight: 700;
      letter-spacing: -0.015em;
      line-height: 1.15;
    }}
    .meta {{
      margin-top: 4px;
      font-size: 12.5px;
      color: var(--ink-3);
    }}
    .gate {{
      display: inline-flex;
      align-items: center;
      gap: 7px;
      font-size: 12px;
      font-weight: 600;
      padding: 5px 11px;
      border-radius: 2px;
      border: 1px solid;
      white-space: nowrap;
    }}
    .gate .dot {{ width: 7px; height: 7px; border-radius: 50%; }}
    .gate-pass {{ background: var(--ok-bg); border-color: var(--ok-bd); color: var(--ok); }}
    .gate-pass .dot {{ background: var(--ok); }}
    .gate-fail {{ background: var(--err-bg); border-color: var(--err-bd); color: var(--err); }}
    .gate-fail .dot {{ background: var(--err); }}

    .strip {{
      display: grid;
      grid-template-columns: repeat(5, 1fr);
      background: var(--sheet);
      border: 1px solid var(--line);
      border-radius: 2px;
      margin-bottom: 20px;
    }}
    .metric {{
      padding: 13px 16px;
      border-right: 1px solid var(--line-soft);
    }}
    .metric:last-child {{ border-right: 0; }}
    .metric-label {{
      font-size: 12px;
      color: var(--ink-3);
      font-weight: 500;
      margin-bottom: 4px;
    }}
    .metric-val {{
      font-size: 22px;
      font-weight: 700;
      letter-spacing: -0.02em;
      color: var(--ink);
    }}
    .metric-sub {{
      margin-top: 3px;
      font-size: 11.5px;
      color: var(--ink-3);
    }}
    .delta {{ display: flex; gap: 8px; align-items: baseline; font-size: 19px; }}
    .rate-bar {{
      height: 3px;
      background: var(--well);
      margin-top: 8px;
      overflow: hidden;
    }}
    .rate-bar span {{
      display: block;
      height: 100%;
      background: var(--ok);
    }}

    .split {{
      display: grid;
      grid-template-columns: 1.35fr 1fr;
      gap: 16px;
      margin-bottom: 18px;
      align-items: start;
    }}
    .sheet {{
      background: var(--sheet);
      border: 1px solid var(--line);
      border-radius: 2px;
    }}
    .sheet-head {{
      display: flex;
      align-items: center;
      justify-content: space-between;
      padding: 10px 14px;
      border-bottom: 1px solid var(--line);
      background: #FAF9F6;
    }}
    .sheet-head h2 {{
      margin: 0;
      font-size: 13.5px;
      font-weight: 600;
      color: var(--ink);
    }}
    .legend {{
      display: flex;
      align-items: center;
      gap: 12px;
      font-size: 11.5px;
      color: var(--ink-3);
    }}
    .legend i {{
      display: inline-block;
      width: 8px;
      height: 8px;
      border-radius: 1px;
      margin-right: 4px;
      vertical-align: -1px;
    }}
    .chart-box {{
      padding: 12px 14px 8px;
      border-bottom: 1px solid var(--line-soft);
    }}
    table {{
      width: 100%;
      border-collapse: collapse;
    }}
    th, td {{
      padding: 6.5px 14px;
      text-align: left;
      border-bottom: 1px solid var(--line-soft);
      font-size: 12.5px;
    }}
    tbody tr:last-child td {{ border-bottom: 0; }}
    th {{
      background: #FAF9F6;
      color: var(--ink-3);
      font-weight: 600;
      font-size: 11.5px;
      border-bottom: 1px solid var(--line);
    }}
    .num {{
      text-align: right;
      white-space: nowrap;
    }}
    code {{
      font-family: var(--mono);
      font-size: 12px;
      color: var(--ink);
    }}
    code.rule {{
      color: #2B2B32;
      font-weight: 600;
    }}
    code.path {{
      color: var(--ink-2);
      font-size: 11.5px;
    }}
    .msg {{ color: var(--ink-2); }}
    .ok {{ color: var(--ok); font-weight: 600; }}
    .warn {{ color: var(--warn); font-weight: 600; }}
    .err {{ color: var(--err); font-weight: 600; }}
    .muted {{ color: var(--ink-3); }}
    .bar-cell {{ width: 38%; }}
    .bar-track {{
      height: 6px;
      background: var(--well);
      border-radius: 1px;
      overflow: hidden;
    }}
    .bar-fill {{
      display: block;
      height: 100%;
      background: var(--accent);
    }}
    .pill {{
      display: inline-block;
      font-size: 11px;
      font-weight: 600;
      padding: 1px 7px;
      border-radius: 2px;
      border: 1px solid;
      line-height: 1.45;
    }}
    .pill-pass, .diff-fixed {{ background: var(--ok-bg); border-color: var(--ok-bd); color: var(--ok); }}
    .pill-fail, .diff-new {{ background: var(--err-bg); border-color: var(--err-bd); color: var(--err); }}
    .diff-open {{ background: var(--warn-bg); border-color: var(--warn-bd); color: var(--warn); }}
    .table-foot {{
      padding: 8px 14px;
      border-top: 1px solid var(--line-soft);
      font-size: 11.5px;
      color: var(--ink-3);
      background: #FAF9F6;
    }}
    .empty {{ color: var(--ink-3); text-align: center; padding: 18px 14px; }}
    @media (max-width: 860px) {{
      .strip {{ grid-template-columns: repeat(2, 1fr); }}
      .metric {{ border-bottom: 1px solid var(--line-soft); }}
      .split {{ grid-template-columns: 1fr; }}
    }}
  </style>
</head>
<body>
  <div class="page">
    <header class="masthead">
      <div>
        <div class="brand-row">
          <svg width="26" height="26" viewBox="0 0 64 64" aria-hidden="true" style="border-radius:3px;flex-shrink:0">
            <rect width="64" height="64" rx="8" fill="#111113"/>
            <polygon points="32,9 53,21 32,33 11,21" fill="#EFEFF1" stroke="#D4892A" stroke-width="3.2" stroke-linejoin="miter"/>
            <polygon points="11,21 32,33 32,55 11,43" fill="#EFEFF1" stroke="#D4892A" stroke-width="3.2" stroke-linejoin="miter"/>
            <polygon points="53,21 32,33 32,55 53,43" fill="#111113" stroke="#D4892A" stroke-width="3.2" stroke-linejoin="miter"/>
            <path d="M37 40 L41 44 L49 34" fill="none" stroke="#D4892A" stroke-width="3.2" stroke-linecap="square"/>
          </svg>
          <h1>HytaleQA Quality Trend Report</h1>
        </div>
        <div class="meta">Latest: {esc(latest['source'])} &middot; {summary['runCount']} runs analyzed &middot; avg scan {summary['durationAvgMs']} ms</div>
      </div>
      <div class="gate {gate_cls}"><span class="dot"></span>{gate_text}</div>
    </header>

    <section class="strip" aria-label="Key metrics">
      <div class="metric">
        <div class="metric-label">Runs analyzed</div>
        <div class="metric-val">{summary['runCount']}</div>
        <div class="metric-sub">{summary['passedRuns']} passed</div>
      </div>
      <div class="metric">
        <div class="metric-label">Pass rate</div>
        <div class="metric-val">{summary['passRatePct']}%</div>
        <div class="rate-bar"><span style="width:{min(100.0, max(0.0, summary['passRatePct'])):.1f}%"></span></div>
      </div>
      <div class="metric">
        <div class="metric-label">Scan latency p95</div>
        <div class="metric-val">{summary['durationP95Ms']} ms</div>
        <div class="metric-sub">avg {summary['durationAvgMs']} ms</div>
      </div>
      <div class="metric">
        <div class="metric-label">Diff vs previous</div>
        <div class="metric-val delta">
          <span class="{'err' if diff['newCount'] else 'muted'}">+{diff['newCount']}</span>
          <span class="{'ok' if diff['fixedCount'] else 'muted'}">-{diff['fixedCount']}</span>
          <span class="muted">{diff['persistentCount']}</span>
        </div>
        <div class="metric-sub">new / fixed / open</div>
      </div>
      <div class="metric">
        <div class="metric-label">Latest run errors</div>
        <div class="metric-val {'err' if latest['errorCount'] else 'ok'}">{latest['errorCount']}</div>
        <div class="metric-sub">{latest['warningCount']} warnings &middot; {latest['filesScanned']} files</div>
      </div>
    </section>

    <section class="split">
      <div class="sheet">
        <div class="sheet-head">
          <h2>Run history</h2>
          <div class="legend">
            <span><i style="background:#C43B2E"></i>Errors</span>
            <span><i style="background:#D4892A"></i>Warnings</span>
            <span><i style="background:#1E7A4C"></i>Clean</span>
          </div>
        </div>
        <div class="chart-box">{trend_svg}</div>
        <table>
          <thead>
            <tr>
              <th>Report</th>
              <th class="num">Files</th>
              <th class="num">Errors</th>
              <th class="num">Warnings</th>
              <th class="num">Duration</th>
              <th class="num">Gate</th>
            </tr>
          </thead>
          <tbody>{timeline_rows}</tbody>
        </table>
      </div>

      <div class="sheet">
        <div class="sheet-head">
          <h2>Top triggered rules</h2>
          <div class="legend">{len(summary['topRules'])} rules</div>
        </div>
        <table>
          <thead>
            <tr>
              <th>Rule ID</th>
              <th>Share</th>
              <th class="num">Hits</th>
            </tr>
          </thead>
          <tbody>{rule_rows}</tbody>
        </table>
      </div>
    </section>

    <section class="sheet">
      <div class="sheet-head">
        <h2>Latest run diff</h2>
        <div class="legend">+{diff['newCount']} new &middot; -{diff['fixedCount']} fixed &middot; {diff['persistentCount']} open</div>
      </div>
      <table>
        <thead>
          <tr>
            <th style="width:76px">Change</th>
            <th style="width:136px">Rule ID</th>
            <th style="width:240px">Location</th>
            <th>Finding</th>
          </tr>
        </thead>
        <tbody>{diff_rows}</tbody>
      </table>
      {hidden_note}
    </section>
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
