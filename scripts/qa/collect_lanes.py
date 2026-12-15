#!/usr/bin/env python3
"""Collect the same-commit results of the heavy GHOST suites into one artifacts folder for GHOST-QA.

Why this exists instead of running everything inside one workflow: the SQL Server suite, the browser suite and the load
suite each stand up their own throwaway SQL Server container and their own stack, and they already exist as proven
workflows with their own gates. Copying 200 lines of container setup into a second workflow would create two versions
that drift, and re-running them would double the CI minutes for the same evidence. So GHOST-QA asks GitHub for the
results those workflows produced *on this exact commit* and nowhere else: an older commit's result is never reused,
because a green run on a different head proves nothing about this one.

Two ways to read a run, and the report says which one was used:
  * with a token (inside a workflow: the run's own GITHUB_TOKEN) the artifacts are downloaded, so every lane is read
    from its real TRX / JSON files;
  * without a token (a public repository, from anywhere) the API still returns the run, its jobs and each step's
    conclusion, but artifact download needs authentication. The lane is then recorded as "read from the run's
    conclusions": enough to say the lane ran and whether it passed, not enough to count tests. Nothing is invented for
    the part that could not be read.

Standard library only.

Usage:
    python3 scripts/qa/collect_lanes.py --repo owner/name --sha <sha> --out artifacts/qa [--wait-minutes 45]
    python3 scripts/qa/collect_lanes.py --repo owner/name --sha <sha> --out artifacts/qa --wait-minutes 20 --public
"""
import argparse
import io
import json
import os
import sys
import time
import urllib.error
import urllib.request
import zipfile

API = "https://api.github.com"
MAX_ARTIFACT_BYTES = 300 * 1024 * 1024
POLL_SECONDS = 90


def request(url, token=None, accept="application/vnd.github+json", timeout=60):
    headers = {"Accept": accept, "User-Agent": "ghost-qa-collector",
               "X-GitHub-Api-Version": "2022-11-28"}
    if token:
        headers["Authorization"] = f"Bearer {token}"
    return urllib.request.Request(url, headers=headers)


def api_get(url, token=None):
    with urllib.request.urlopen(request(url, token), timeout=60) as response:
        return json.loads(response.read().decode("utf-8"))


def api_bytes(url, token=None):
    with urllib.request.urlopen(request(url, token), timeout=300) as response:
        return response.read()


def safe_extract(archive, target):
    """Extract an artifact zip without letting a path escape the target folder."""
    root = os.path.abspath(target)
    with zipfile.ZipFile(io.BytesIO(archive)) as bundle:
        for member in bundle.infolist():
            destination = os.path.abspath(os.path.join(root, member.filename))
            if not destination.startswith(root + os.sep) and destination != root:
                print(f"warning: skipped {member.filename}: outside the lane folder", file=sys.stderr)
                continue
            if member.is_dir():
                os.makedirs(destination, exist_ok=True)
                continue
            os.makedirs(os.path.dirname(destination), exist_ok=True)
            with bundle.open(member) as source, open(destination, "wb") as sink:
                sink.write(source.read())


def runs_for_commit(repo, sha, token):
    """Every run on this commit, in one pass. One API call per page, so polling stays cheap on a public rate limit."""
    runs, page = [], 1
    while page <= 5:
        payload = api_get(f"{API}/repos/{repo}/actions/runs?head_sha={sha}&per_page=100&page={page}", token)
        batch = payload.get("workflow_runs", []) or []
        runs.extend(batch)
        if len(batch) < 100:
            break
        page += 1
    return runs


def pick_run(runs, workflow):
    matching = [run for run in runs if (run.get("path") or "").endswith("/" + workflow)]
    if not matching:
        return None
    completed = [run for run in matching if run.get("status") == "completed"]
    return sorted(completed or matching, key=lambda run: run.get("created_at", ""))[-1]


def job_details(repo, run_id, token):
    try:
        payload = api_get(f"{API}/repos/{repo}/actions/runs/{run_id}/jobs?per_page=100", token)
    except urllib.error.HTTPError as error:
        print(f"warning: could not read jobs for run {run_id}: {error}", file=sys.stderr)
        return []
    return [{
        "name": job.get("name"),
        "conclusion": job.get("conclusion"),
        "steps": [{"name": step.get("name"), "conclusion": step.get("conclusion")}
                  for step in job.get("steps", []) or []],
    } for job in payload.get("jobs", []) or []]


def lane_conclusion(provenance, lane_spec):
    """The conclusion that matters for this lane: its own job when the workflow has several, else the run."""
    wanted = lane_spec.get("job")
    for job in provenance.get("jobs", []) or []:
        if wanted and job.get("name") == wanted:
            return job.get("conclusion")
    return provenance.get("conclusion")


def write_lane(lane_dir, provenance):
    os.makedirs(lane_dir, exist_ok=True)
    with open(os.path.join(lane_dir, "provenance.json"), "w", encoding="utf-8") as handle:
        json.dump(provenance, handle, indent=2)


def collect_lane(repo, run, lane_spec, lane_dir, token, public):
    workflow = lane_spec["workflow"]
    provenance = {
        "workflow": workflow,
        "run_id": run.get("id"),
        "run_url": run.get("html_url"),
        "conclusion": run.get("conclusion"),
        "status": run.get("status"),
        "head_sha": run.get("head_sha"),
        "created_at": run.get("created_at"),
        "event": run.get("event"),
        "artifacts": [],
        "jobs": job_details(repo, run.get("id"), token),
        "artifacts_readable": False,
    }

    if public or not token:
        provenance["note"] = ("results were read from the run's own conclusions: artifact download needs a token, so "
                              "test counts and coverage are not available from here")
        write_lane(lane_dir, provenance)
        print(f"{workflow}: run {provenance['run_id']} ({provenance['conclusion']}) read from conclusions only")
        return provenance

    try:
        artifacts = api_get(f"{API}/repos/{repo}/actions/runs/{run.get('id')}/artifacts?per_page=100", token)
    except urllib.error.HTTPError as error:
        print(f"warning: {workflow}: artifact list failed: {error}", file=sys.stderr)
        write_lane(lane_dir, provenance)
        return provenance

    for artifact in artifacts.get("artifacts", []) or []:
        if artifact.get("expired"):
            print(f"{workflow}: artifact {artifact.get('name')} expired, skipped")
            continue
        size = int(artifact.get("size_in_bytes") or 0)
        if size > MAX_ARTIFACT_BYTES:
            print(f"{workflow}: artifact {artifact.get('name')} is {size} bytes, skipped")
            continue
        try:
            archive = api_bytes(artifact.get("archive_download_url"), token)
        except urllib.error.HTTPError as error:
            print(f"warning: {workflow}: download of {artifact.get('name')} failed: {error}", file=sys.stderr)
            continue
        safe_extract(archive, lane_dir)
        provenance["artifacts"].append({"name": artifact.get("name"), "bytes": size})
    provenance["artifacts_readable"] = bool(provenance["artifacts"])
    write_lane(lane_dir, provenance)
    print(f"{workflow}: run {provenance['run_id']} ({provenance['conclusion']}), "
          f"{len(provenance['artifacts'])} artifact(s)")
    return provenance


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--repo", required=True, help="owner/name")
    parser.add_argument("--sha", required=True, help="Commit every lane must have run on")
    parser.add_argument("--out", default="artifacts/qa")
    parser.add_argument("--lanes", default=os.path.join(os.path.dirname(os.path.abspath(__file__)), "lanes.json"))
    parser.add_argument("--token", default=os.environ.get("GITHUB_TOKEN", ""))
    parser.add_argument("--public", action="store_true",
                        help="Read runs and step conclusions without a token; no artifacts, so no test counts")
    parser.add_argument("--wait-minutes", type=int, default=0,
                        help="How long to wait for the other workflows on this commit to finish")
    parser.add_argument("--only", default="", help="Comma-separated lane ids, for a quick manual run")
    args = parser.parse_args()

    token = None if args.public else (args.token or None)
    if not token and not args.public:
        print("no token and no --public: nothing can be read. Pass --public for a public repository.", file=sys.stderr)
        return 2

    with open(args.lanes, encoding="utf-8") as handle:
        lanes = json.load(handle)["lanes"]
    wanted = {lane.strip() for lane in args.only.split(",") if lane.strip()}
    pending = [lane for lane in lanes if lane.get("workflow") and (not wanted or lane["id"] in wanted)]

    deadline = time.time() + max(0, args.wait_minutes) * 60
    collected = []
    while True:
        runs = runs_for_commit(args.repo, args.sha, token)
        for lane in list(pending):
            run = pick_run(runs, lane["workflow"])
            if not run or run.get("status") != "completed":
                continue
            collect_lane(args.repo, run, lane, os.path.join(args.out, lane["id"]), token, args.public)
            collected.append(lane["id"])
            pending.remove(lane)
        if not pending or time.time() >= deadline:
            break
        waiting = ", ".join(lane["id"] for lane in pending)
        print(f"waiting for: {waiting} ({int(deadline - time.time())}s left)")
        time.sleep(POLL_SECONDS)

    for lane in pending:
        # Nothing is assumed here: a lane that has not finished stays Not Tested, with the reason written down.
        runs = runs_for_commit(args.repo, args.sha, token)
        run = pick_run(runs, lane["workflow"])
        provenance = {"workflow": lane["workflow"], "head_sha": args.sha,
                      "conclusion": "not_completed" if run else "not_found",
                      "note": (f"the newest run of {lane['workflow']} on this commit is still {run.get('status')}"
                               if run else f"no run of {lane['workflow']} was found for this commit")}
        if run:
            provenance.update({"run_id": run.get("id"), "run_url": run.get("html_url"),
                               "created_at": run.get("created_at")})
        write_lane(os.path.join(args.out, lane["id"]), provenance)
        print(f"{lane['workflow']}: {provenance['note']}")

    print(f"collected lanes: {', '.join(collected) if collected else 'none'}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
