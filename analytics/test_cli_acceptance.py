#!/usr/bin/env python3
"""Black-box CLI acceptance tests for HytaleQA and trend_report.py."""

from __future__ import annotations

import gzip
import json
import os
import subprocess
import tempfile
import unittest
import xml.etree.ElementTree as ET
from pathlib import Path

REPO_ROOT = Path(__file__).resolve().parent.parent
CLI_PROJECT = REPO_ROOT / "src" / "HytaleQA.Cli" / "HytaleQA.Cli.csproj"
TREND_SCRIPT = REPO_ROOT / "analytics" / "trend_report.py"


def resolve_cli_command() -> list[str]:
    override = os.environ.get("HYTALE_QA_CLI")
    if override:
        return [override]

    dll_candidates = [
        REPO_ROOT / "src" / "HytaleQA.Cli" / "bin" / "Release" / "net10.0" / "hytale-qa.dll",
        REPO_ROOT / "src" / "HytaleQA.Cli" / "bin" / "Debug" / "net10.0" / "hytale-qa.dll",
    ]
    for dll in dll_candidates:
        if dll.exists():
            return ["dotnet", str(dll)]

    return ["dotnet", "run", "--no-build", "--project", str(CLI_PROJECT), "--"]


CLI_CMD = resolve_cli_command()


def run_cli(*args: str) -> subprocess.CompletedProcess[str]:
    return subprocess.run(
        [*CLI_CMD, *args],
        cwd=str(REPO_ROOT),
        capture_output=True,
        text=True,
        check=False,
    )


class HytaleQaCliAcceptanceTests(unittest.TestCase):
    def test_valid_pack_exits_zero_and_emits_sarif_and_junit(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            sarif_path = Path(tmp) / "valid.sarif"
            junit_path = Path(tmp) / "valid.xml"
            json_path = Path(tmp) / "valid.json"

            proc = run_cli(
                "validate-pack",
                str(REPO_ROOT / "samples" / "packs" / "valid-pack"),
                "--strict",
                "--sarif-out",
                str(sarif_path),
                "--junit-out",
                str(junit_path),
                "--json-out",
                str(json_path),
            )
            self.assertEqual(proc.returncode, 0, msg=proc.stdout + proc.stderr)

            sarif = json.loads(sarif_path.read_text(encoding="utf-8"))
            self.assertEqual(sarif["version"], "2.1.0")
            self.assertEqual(sarif["runs"][0]["results"], [])

            xml_root = ET.fromstring(junit_path.read_text(encoding="utf-8"))
            suite = xml_root.find("testsuite")
            self.assertIsNotNone(suite)
            self.assertEqual(suite.attrib["failures"], "0")

            report = json.loads(json_path.read_text(encoding="utf-8"))
            self.assertEqual(report["errorCount"], 0)
            self.assertGreaterEqual(report["filesScanned"], 10)

    def test_broken_pack_exits_one_and_flags_multiple_categories(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            json_path = Path(tmp) / "broken.json"
            proc = run_cli(
                "validate-pack",
                str(REPO_ROOT / "samples" / "packs" / "broken-pack"),
                "--format",
                "json",
                "--out",
                str(json_path),
            )
            self.assertEqual(proc.returncode, 1)
            report = json.loads(json_path.read_text(encoding="utf-8"))
            rule_ids = {i["ruleId"] for i in report["issues"]}
            self.assertIn("HYT-MAN-004", rule_ids)
            self.assertIn("HYT-REF-001", rule_ids)
            self.assertIn("HYT-REF-003", rule_ids)
            self.assertIn("HYT-ASSET-004", rule_ids)

    def test_server_validation_pass_and_fail(self) -> None:
        ok = run_cli("validate-server", str(REPO_ROOT / "samples" / "server" / "valid-server"), "--strict")
        self.assertEqual(ok.returncode, 0, msg=ok.stdout + ok.stderr)

        bad = run_cli("validate-server", str(REPO_ROOT / "samples" / "server" / "broken-server"))
        self.assertEqual(bad.returncode, 1)

    def test_log_analyzer_handles_gzip_and_fail_on_errors(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            gz_file = Path(tmp) / "2026-11-28-1.log.gz"
            raw_log = (REPO_ROOT / "samples" / "logs" / "crash-session.log").read_bytes()
            with gzip.open(gz_file, "wb") as f:
                f.write(raw_log)

            out_md = Path(tmp) / "bug.md"
            proc = run_cli("analyze-log", str(gz_file), "--out", str(out_md), "--fail-on-errors")
            self.assertEqual(proc.returncode, 1)
            text = out_md.read_text(encoding="utf-8")
            self.assertIn("# Hytale Server Bug Report", text)
            self.assertIn("HYT-LOG-001", text)
            self.assertIn("ChunkGenerator", text)

    def test_benchmark_meets_budget(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            bench_json = Path(tmp) / "bench.json"
            proc = run_cli(
                "bench",
                "--items",
                "200",
                "--drops",
                "40",
                "--npcs",
                "20",
                "--max-ms",
                "15000",
                "--format",
                "json",
                "--out",
                str(bench_json),
            )
            self.assertEqual(proc.returncode, 0, msg=proc.stdout + proc.stderr)
            data = json.loads(bench_json.read_text(encoding="utf-8"))
            self.assertTrue(data["passed"])
            self.assertGreaterEqual(data["filesScanned"], 600)

    def test_trend_reporter_computes_run_diff_and_renders_html(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            tmp_path = Path(tmp)
            run1 = tmp_path / "01-broken.json"
            run2 = tmp_path / "02-fixed.json"
            html_out = tmp_path / "trend.html"
            md_out = tmp_path / "trend.md"
            json_out = tmp_path / "trend.json"

            run_cli(
                "validate-pack",
                str(REPO_ROOT / "samples" / "packs" / "broken-pack"),
                "--format",
                "json",
                "--out",
                str(run1),
            )
            run_cli(
                "validate-pack",
                str(REPO_ROOT / "samples" / "packs" / "valid-pack"),
                "--format",
                "json",
                "--out",
                str(run2),
            )

            proc = subprocess.run(
                [
                    "python",
                    str(TREND_SCRIPT),
                    str(run1),
                    str(run2),
                    "--html-out",
                    str(html_out),
                    "--md-out",
                    str(md_out),
                    "--json-out",
                    str(json_out),
                ],
                capture_output=True,
                text=True,
                check=False,
            )
            self.assertEqual(proc.returncode, 0, msg=proc.stdout + proc.stderr)

            summary = json.loads(json_out.read_text(encoding="utf-8"))
            self.assertEqual(summary["runCount"], 2)
            self.assertEqual(summary["passRatePct"], 50.0)
            self.assertEqual(summary["diff"]["newCount"], 0)
            self.assertGreater(summary["diff"]["fixedCount"], 0)
            self.assertTrue(html_out.exists() and "<title>HytaleQA Quality Trend Report</title>" in html_out.read_text(encoding="utf-8"))
            self.assertTrue(md_out.exists() and "Diff vs previous run" in md_out.read_text(encoding="utf-8"))


if __name__ == "__main__":
    unittest.main(verbosity=2)
