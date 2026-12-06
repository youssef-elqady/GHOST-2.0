#!/usr/bin/env python3
"""Turn one or more Cobertura XML files into a single-file HTML coverage report.

Standard library only, so it runs anywhere the tests run (no extra .NET tool, no network).
Usage:
    python3 scripts/ci/coverage-html.py --out artifacts/coverage.html artifacts/coverage/**/coverage.cobertura.xml
Prints a short text summary and writes the HTML.
"""
import argparse
import glob
import html
import sys
import xml.etree.ElementTree as ET


def pct(covered, valid):
    return 100.0 * covered / valid if valid else 0.0


def load(paths):
    packages = {}
    for path in paths:
        root = ET.parse(path).getroot()
        for package in root.iter("package"):
            name = package.get("name")
            entry = packages.setdefault(name, {"classes": {}})
            for attribute in ("line-rate", "branch-rate"):
                value = package.get(attribute)
                if value is not None:
                    entry[attribute] = max(entry.get(attribute, 0.0), float(value))
            for cls in package.iter("class"):
                row = entry["classes"].setdefault(cls.get("name"), {"lines": {}, "branches": [0, 0]})
                for line in cls.iter("line"):
                    number = int(line.get("number", 0))
                    row["lines"][number] = max(row["lines"].get(number, 0), int(line.get("hits", 0)))
                    if line.get("condition-coverage") and line.get("number") in row.get("_seen", set()):
                        pass
                    condition = line.get("condition-coverage")
                    if condition:
                        key = (number, condition)
                        seen = row.setdefault("_branches_seen", set())
                        if key in seen:
                            continue
                        seen.add(key)
                        part, whole = condition.split("(")[1].rstrip(")").split("/")
                        row["branches"][0] += int(part)
                        row["branches"][1] += int(whole)
    for entry in packages.values():
        for row in entry["classes"].values():
            row["line_counts"] = [sum(1 for hits in row["lines"].values() if hits > 0), len(row["lines"])]
            row.pop("_branches_seen", None)
        entry["lines"] = [sum(r["line_counts"][0] for r in entry["classes"].values()),
                          sum(r["line_counts"][1] for r in entry["classes"].values())]
        entry["branches"] = [sum(r["branches"][0] for r in entry["classes"].values()),
                             sum(r["branches"][1] for r in entry["classes"].values())]
        # Coverlet writes the authoritative rates on the package element; keep them for display when present.
        entry["rate_line"] = entry.get("line-rate", pct(*entry["lines"]) / 100.0)
        entry["rate_branch"] = entry.get("branch-rate", pct(*entry["branches"]) / 100.0)
    return packages


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--out", default="artifacts/coverage.html")
    parser.add_argument("--top", type=int, default=40, help="how many classes to list per package")
    parser.add_argument("reports", nargs="+")
    args = parser.parse_args()

    paths = []
    for pattern in args.reports:
        paths.extend(glob.glob(pattern, recursive=True))
    if not paths:
        print("No coverage files found", file=sys.stderr)
        return 1

    packages = load(paths)
    total_lines = [sum(p["lines"][0] for p in packages.values()), sum(p["lines"][1] for p in packages.values())]
    total_branches = [sum(p["branches"][0] for p in packages.values()), sum(p["branches"][1] for p in packages.values())]

    print(f"Line coverage:   {pct(*total_lines):6.2f}%  ({total_lines[0]}/{total_lines[1]})")
    print(f"Branch coverage: {pct(*total_branches):6.2f}%  ({total_branches[0]}/{total_branches[1]})")
    for name in sorted(packages):
        p = packages[name]
        print(f"  {name:<24} line {pct(*p['lines']):6.2f}%  branch {pct(*p['branches']):6.2f}%")

    parts = [
        "<!doctype html><html lang='en'><head><meta charset='utf-8'>",
        "<title>GHOST coverage</title><style>",
        "body{font-family:system-ui,Segoe UI,Arial;margin:2rem;color:#1b1b1b}",
        "table{border-collapse:collapse;width:100%;margin-bottom:1.5rem}",
        "th,td{border-bottom:1px solid #ddd;padding:.35rem .5rem;text-align:left;font-size:.92rem}",
        "th{background:#f4f4f4} .low{color:#b00020;font-weight:600} .mid{color:#8a6d00} .ok{color:#1b6e2f}",
        "h1{font-size:1.4rem} h2{font-size:1.1rem;margin-top:2rem}",
        "</style></head><body>",
        "<h1>GHOST coverage</h1>",
        f"<p><strong>Line</strong> {pct(*total_lines):.2f}% ({total_lines[0]}/{total_lines[1]}) &nbsp; "
        f"<strong>Branch</strong> {pct(*total_branches):.2f}% ({total_branches[0]}/{total_branches[1]})</p>",
        "<p>Migrations excluded. Generated from Cobertura XML by scripts/ci/coverage-html.py.</p>",
    ]

    def css(value):
        return "low" if value < 50 else ("mid" if value < 80 else "ok")

    parts.append("<h2>Assemblies</h2><table><tr><th>Assembly</th><th>Line</th><th>Branch</th></tr>")
    for name in sorted(packages):
        p = packages[name]
        line = p["rate_line"] * 100.0
        branch = p["rate_branch"] * 100.0
        parts.append(f"<tr><td>{html.escape(name)}</td><td class='{css(line)}'>{line:.2f}%</td>"
                     f"<td class='{css(branch)}'>{branch:.2f}%</td></tr>")
    parts.append("</table>")

    for name in sorted(packages):
        p = packages[name]
        parts.append(f"<h2>{html.escape(name)}</h2><table><tr><th>Class</th><th>Line</th><th>Branch</th></tr>")
        rows = sorted(p["classes"].items(), key=lambda kv: pct(*kv[1]["line_counts"]))
        for cls, row in rows[: args.top]:
            line = pct(*row["line_counts"])
            branch = pct(*row["branches"])
            parts.append(f"<tr><td>{html.escape(cls)}</td><td class='{css(line)}'>{line:.0f}%</td>"
                         f"<td class='{css(branch)}'>{branch:.0f}%</td></tr>")
        parts.append("</table>")

    parts.append("</body></html>")
    with open(args.out, "w", encoding="utf-8") as handle:
        handle.write("\n".join(parts))
    print(f"HTML report written to {args.out}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
