#!/usr/bin/env python3
"""Attach the previous GHOST-QA run's headline to this run's report, so the page shows movement.

Two numbers, no verdicts: which run came before and how many lanes sat in each state. It never changes a result and
never compares a lane's pass count between two different commits as if they were the same measurement - the point is
only to make a report that suddenly has three fewer lanes visibly different from the one before it.

Usage:
    python3 scripts/qa/merge_history.py --previous artifacts/previous/ghost-qa.json --current artifacts/qa-report/ghost-qa.json

Silent and successful when there is no previous report: the first run of a new workflow has none.
"""
import argparse
import json
import os


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--previous", required=True)
    parser.add_argument("--current", required=True)
    args = parser.parse_args()

    if not os.path.exists(args.previous) or not os.path.exists(args.current):
        print("no previous report to compare with")
        return 0

    with open(args.previous, encoding="utf-8") as handle:
        previous = json.load(handle)
    with open(args.current, encoding="utf-8") as handle:
        current = json.load(handle)

    current["previous_run"] = {
        "run_id": (previous.get("run") or {}).get("run_id"),
        "generated_at": (previous.get("run") or {}).get("generated_at"),
        "commit": (previous.get("run") or {}).get("commit"),
        "overall": previous.get("overall"),
    }
    with open(args.current, "w", encoding="utf-8") as handle:
        json.dump(current, handle, indent=2, ensure_ascii=False)
        handle.write("\n")
    print(f"history: previous run {current['previous_run']['run_id']} "
          f"on {(current['previous_run']['commit'] or '?')[:7]}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
