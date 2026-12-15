#!/usr/bin/env python3
"""Merge the coverage of every GHOST suite into one figure and check it against a recorded baseline.

Standard library only, so it runs wherever the tests run: no extra .NET tool, no network, no Python package.

Each suite writes its own Cobertura file (coverlet, collected per test run). Reading them one at a time gives four
unrelated numbers that nobody can act on: the unit suite alone says nothing about the code only the SQL Server suite
executes. This script merges them line by line, so a line covered by any suite counts as covered, and prints one table
per assembly plus the total.

It is a reporter by default. The threshold only bites when --enforce is passed, because the owner's decision on
7 Dec 2026 was a reporting baseline with no minimum that fails a build. --enforce exists so switching that on later is
one flag in one workflow, not a rewrite: see docs/qa/COVERAGE-POLICY.md.

Usage:
    python3 scripts/ci/coverage_summary.py \
        --reports 'artifacts/**/coverage.cobertura.xml' \
        --json-out artifacts/coverage/coverage-summary.json \
        --md-out artifacts/coverage/coverage-summary.md \
        --baseline docs/qa/coverage-baseline.json

Exit codes:
    0  report written (and, with --enforce, every threshold held)
    1  --enforce was passed and a threshold or the baseline was missed
    2  no coverage file was found at all: a run that collected nothing must not look like a passing report
"""
import argparse
import glob
import json
import os
import sys
import xml.etree.ElementTree as ET

PRODUCT_ASSEMBLIES = ("GHOST.Domain", "GHOST.Application", "GHOST.Infrastructure", "GHOST.API")


def pct(covered, valid):
    return 100.0 * covered / valid if valid else 0.0


def merge(paths):
    """Merge Cobertura files into {assembly: {line_key: hits, branch_key: [covered, total]}}.

    A line is keyed by (class filename, line number) so two suites covering the same line do not double count it,
    and the merged hit count is the larger of the two: a line run by any suite is covered.
    """
    assemblies = {}
    files_read = []
    for path in paths:
        try:
            root = ET.parse(path).getroot()
        except ET.ParseError as error:
            print(f"warning: {path} is not readable Cobertura XML ({error}); skipped", file=sys.stderr)
            continue
        files_read.append(path)
        for package in root.iter("package"):
            name = package.get("name") or "unknown"
            assembly = assemblies.setdefault(name, {"lines": {}, "branches": {}})
            for cls in package.iter("class"):
                filename = cls.get("filename") or cls.get("name") or "unknown"
                for line in cls.iter("line"):
                    try:
                        number = int(line.get("number", "0"))
                    except ValueError:
                        continue
                    key = (filename, number)
                    hits = int(line.get("hits", "0") or 0)
                    assembly["lines"][key] = max(assembly["lines"].get(key, 0), hits)
                    condition = line.get("condition-coverage")
                    if condition and "(" in condition:
                        try:
                            covered, total = condition.split("(")[1].rstrip(")").split("/")
                            covered, total = int(covered), int(total)
                        except (IndexError, ValueError):
                            continue
                        previous = assembly["branches"].get(key, [0, 0])
                        # Same line from two suites: keep the best coverage of its conditions, never the sum,
                        # or the total would grow past the number of conditions the code actually has.
                        assembly["branches"][key] = [max(previous[0], covered), max(previous[1], total)]
    return assemblies, files_read


def summarise(assemblies):
    rows = {}
    for name, data in assemblies.items():
        covered_lines = sum(1 for hits in data["lines"].values() if hits > 0)
        total_lines = len(data["lines"])
        covered_branches = sum(entry[0] for entry in data["branches"].values())
        total_branches = sum(entry[1] for entry in data["branches"].values())
        rows[name] = {
            "line": {"covered": covered_lines, "total": total_lines, "percent": round(pct(covered_lines, total_lines), 2)},
            "branch": {"covered": covered_branches, "total": total_branches,
                       "percent": round(pct(covered_branches, total_branches), 2)},
        }
    totals = {
        "line": {
            "covered": sum(r["line"]["covered"] for r in rows.values()),
            "total": sum(r["line"]["total"] for r in rows.values()),
        },
        "branch": {
            "covered": sum(r["branch"]["covered"] for r in rows.values()),
            "total": sum(r["branch"]["total"] for r in rows.values()),
        },
    }
    totals["line"]["percent"] = round(pct(totals["line"]["covered"], totals["line"]["total"]), 2)
    totals["branch"]["percent"] = round(pct(totals["branch"]["covered"], totals["branch"]["total"]), 2)
    return rows, totals


def compare(baseline, rows, totals, tolerance):
    """Report every assembly (and the total) that fell below its recorded baseline by more than the tolerance."""
    problems = []
    if not baseline:
        return problems
    floor = baseline.get("assemblies", {})
    for name, expected in floor.items():
        if name not in rows:
            problems.append(f"{name}: was {expected['line']:.2f}% line in the baseline and no longer appears in this run")
            continue
        for metric in ("line", "branch"):
            if metric not in expected:
                continue
            actual = rows[name][metric]["percent"]
            if actual + tolerance < expected[metric]:
                problems.append(
                    f"{name}: {metric} coverage {actual:.2f}% is below the baseline {expected[metric]:.2f}%")
    total_floor = baseline.get("total", {})
    for metric in ("line", "branch"):
        if metric in total_floor and totals[metric]["percent"] + tolerance < total_floor[metric]:
            problems.append(
                f"total: {metric} coverage {totals[metric]['percent']:.2f}% is below the baseline {total_floor[metric]:.2f}%")
    return problems


def markdown(rows, totals, label, problems, enforced, files_read):
    lines = [f"### Coverage{' - ' + label if label else ''}", ""]
    lines.append(f"Merged from {len(files_read)} Cobertura file(s). Migrations and generated code are excluded by the "
                 "runsettings, so these are business lines.")
    lines.append("")
    lines.append("| assembly | line | branch |")
    lines.append("| --- | --- | --- |")
    for name in sorted(rows):
        row = rows[name]
        lines.append(f"| {name} | {row['line']['percent']:.2f}% ({row['line']['covered']}/{row['line']['total']}) "
                     f"| {row['branch']['percent']:.2f}% ({row['branch']['covered']}/{row['branch']['total']}) |")
    lines.append(f"| **total** | **{totals['line']['percent']:.2f}%** ({totals['line']['covered']}/{totals['line']['total']}) "
                 f"| **{totals['branch']['percent']:.2f}%** ({totals['branch']['covered']}/{totals['branch']['total']}) |")
    lines.append("")
    if problems:
        heading = "Threshold misses" if enforced else "Below the recorded baseline (report only)"
        lines.append(f"**{heading}**")
        lines.append("")
        for problem in problems:
            lines.append(f"- {problem}")
    elif enforced:
        lines.append("Every threshold and baseline held.")
    lines.append("")
    if not enforced:
        lines.append("This step reports and never fails the build (owner's decision, 7 Dec 2026: reporting baseline, no "
                     "minimum that fails a build yet). `--enforce` turns the same numbers into a gate.")
    return "\n".join(lines)


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--reports", action="append", default=[],
                        help="Glob for Cobertura XML, repeatable. Quote it so the shell does not expand it.")
    parser.add_argument("--json-out")
    parser.add_argument("--md-out")
    parser.add_argument("--baseline", help="JSON file holding the recorded per-assembly baseline")
    parser.add_argument("--label", default="", help="Suite or stage name shown in the report heading")
    parser.add_argument("--min-line", type=float, default=None, help="Overall line floor, only used with --enforce")
    parser.add_argument("--min-branch", type=float, default=None, help="Overall branch floor, only used with --enforce")
    parser.add_argument("--tolerance", type=float, default=0.5,
                        help="Points a number may fall below the baseline before it counts as a regression")
    parser.add_argument("--enforce", action="store_true",
                        help="Fail the step on a threshold or baseline miss. Off by default on purpose.")
    args = parser.parse_args()

    paths = []
    for pattern in args.reports:
        paths.extend(sorted(glob.glob(pattern, recursive=True)))
    # Deduplicate while keeping a stable order: the same file can match two patterns.
    seen = set()
    unique = []
    for path in paths:
        if os.path.abspath(path) in seen:
            continue
        seen.add(os.path.abspath(path))
        unique.append(path)

    if not unique:
        print("No coverage file matched: this run collected nothing, which is not the same as passing.",
              file=sys.stderr)
        return 2

    assemblies, files_read = merge(unique)
    rows, totals = summarise(assemblies)

    baseline = None
    if args.baseline and os.path.exists(args.baseline):
        with open(args.baseline, encoding="utf-8") as handle:
            baseline = json.load(handle)

    problems = compare(baseline, rows, totals, args.tolerance)
    if args.enforce:
        if args.min_line is not None and totals["line"]["percent"] < args.min_line:
            problems.append(f"total: line coverage {totals['line']['percent']:.2f}% is below the floor {args.min_line:.2f}%")
        if args.min_branch is not None and totals["branch"]["percent"] < args.min_branch:
            problems.append(
                f"total: branch coverage {totals['branch']['percent']:.2f}% is below the floor {args.min_branch:.2f}%")

    report = markdown(rows, totals, args.label, problems, args.enforce, files_read)
    print(report)
    if args.md_out:
        os.makedirs(os.path.dirname(args.md_out) or ".", exist_ok=True)
        with open(args.md_out, "w", encoding="utf-8") as handle:
            handle.write(report + "\n")
    if args.json_out:
        os.makedirs(os.path.dirname(args.json_out) or ".", exist_ok=True)
        payload = {
            "label": args.label,
            "files": files_read,
            "assemblies": rows,
            "total": totals,
            "baseline": args.baseline,
            "problems": problems,
            "enforced": bool(args.enforce),
            "tolerance": args.tolerance,
        }
        with open(args.json_out, "w", encoding="utf-8") as handle:
            json.dump(payload, handle, indent=2)
            handle.write("\n")

    if args.enforce and problems:
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
