#!/usr/bin/env python3
"""Mutation check for the two backup services that had no test at all.

Every mutant is written out here by hand, so the SAME set of mutants can be run against the SAME code with two different
test sets: the tests that existed before (`--tests baseline`) and the tests added with the fix (`--tests new`). The
difference in killed mutants is the only thing the comparison measures.

A mutant is killed when the test run fails. A mutant that does not compile is reported as invalid and left out of the
totals, because it proves nothing about the tests.

Usage:
  python3 scripts/ci/mutation_backup.py --tests new --report /tmp/mutation-new.json
  python3 scripts/ci/mutation_backup.py --tests baseline --report /tmp/mutation-baseline.json

The run can be stopped and resumed: mutants already recorded in --report are skipped.
"""
import argparse
import json
import pathlib
import signal
import subprocess
import sys
import time

ROOT = pathlib.Path(__file__).resolve().parents[2]

SERVICE = "backend/src/GHOST.API/Backup/ScheduledBackupService.cs"
TRIGGER = "backend/src/GHOST.API/Backup/ShiftCloseBackupTrigger.cs"

TESTS = {
    # Everything that existed before the fix. None of it exercises either service.
    "baseline": "FullyQualifiedName~SettingsBackupAlertsTests|FullyQualifiedName~ExternalBackupCopyTests"
                "|FullyQualifiedName~ExternalDriveGuardTests",
    # The tests added with the fix, plus the old ones.
    "new": "FullyQualifiedName~BackupHandlerTests|FullyQualifiedName~ShiftCloseBackupTriggerTests"
           "|FullyQualifiedName~ScheduledBackupServiceTests|FullyQualifiedName~SettingsBackupAlertsTests"
           "|FullyQualifiedName~ExternalBackupCopyTests|FullyQualifiedName~ExternalDriveGuardTests",
}

MUTANTS = [
    # ---- ScheduledBackupService -----------------------------------------------------------------------------------
    {"id": "S01", "file": SERVICE, "note": "the scheduler runs even when backups are switched off",
     "find": "if (!_options.Enabled)", "replace": "if (_options.Enabled)"},
    {"id": "S02", "file": SERVICE, "note": "an enabled scheduler no longer refuses a missing folder",
     "find": "if (string.IsNullOrWhiteSpace(_options.Directory) || !TimeOnly.TryParse(_options.DailyAt, out var at))",
     "replace": "if (!TimeOnly.TryParse(_options.DailyAt, out var at))"},
    {"id": "S03", "file": SERVICE, "note": "an enabled scheduler no longer refuses an unparseable run time",
     "find": "if (string.IsNullOrWhiteSpace(_options.Directory) || !TimeOnly.TryParse(_options.DailyAt, out var at))",
     "replace": "if (string.IsNullOrWhiteSpace(_options.Directory))"},
    {"id": "S04", "file": SERVICE, "note": "the run time is ignored and the wait is zero",
     "find": "var delay = NextRunDelay(_time.GetLocalNow(), at, _time.LocalTimeZone);",
     "replace": "var delay = TimeSpan.Zero; _ = NextRunDelay(_time.GetLocalNow(), at, _time.LocalTimeZone);"},
    {"id": "S05", "file": SERVICE, "note": "the wait uses the system clock instead of the injected one",
     "find": "await Task.Delay(delay, _time, stoppingToken);", "replace": "await Task.Delay(delay, stoppingToken);"},
    {"id": "S06", "file": SERVICE, "note": "a failed backup is not logged",
     "find": '                    _logger.LogError("Scheduled backup failed: {Error}", result.Error);',
     "replace": '                    _logger.LogDebug("Scheduled backup failed: {Error}", result.Error);'},
    {"id": "S07", "file": SERVICE, "note": "an external-copy problem is not reported",
     "find": 'else if (result.Value!.ExternalCopy is { } copy && copy != "Copied")',
     "replace": 'else if (result.Value!.ExternalCopy is { } copy && copy == "Copied")'},
    {"id": "S08", "file": SERVICE, "note": "a crash inside a backup is swallowed silently",
     "find": '                _logger.LogError(exception, "Scheduled backup crashed.");',
     "replace": '                _ = exception;'},
    {"id": "S09", "file": SERVICE, "note": "stopping the host throws instead of ending the scheduler",
     "find": """            catch (OperationCanceledException)
            {
                return;
            }

            try
            {
                using var scope""",
     "replace": """            catch (OperationCanceledException)
            {
                throw;
            }

            try
            {
                using var scope"""},
    {"id": "S10", "file": SERVICE, "note": "a run time that has just passed is not moved to tomorrow",
     "find": "if (wallClock <= localNow.DateTime)", "replace": "if (wallClock < localNow.DateTime)"},
    {"id": "S11", "file": SERVICE, "note": "the next day is not added",
     "find": "wallClock = wallClock.AddDays(1);", "replace": "wallClock = wallClock;"},
    {"id": "S12", "file": SERVICE, "note": "the delay gains an hour",
     "find": "=> NextRunAt(localNow, at, zone) - localNow;",
     "replace": "=> NextRunAt(localNow, at, zone) - localNow + TimeSpan.FromHours(1);"},
    {"id": "S13", "file": SERVICE, "note": "the run is placed on today's offset, not the offset of that day",
     "find": "return new DateTimeOffset(utc, TimeSpan.Zero).ToOffset(zone.GetUtcOffset(utc));",
     "replace": "return new DateTimeOffset(utc, TimeSpan.Zero).ToOffset(offsetNow);"},
    {"id": "S14", "file": SERVICE, "note": "the zone passed in is ignored",
     "find": "var timeZone = zone ?? TimeZoneInfo.Local;", "replace": "var timeZone = TimeZoneInfo.Utc;"},
    {"id": "S15", "file": SERVICE, "note": "a local time the clocks skip is used as-is",
     "find": "            var guard = 0;\n            while (zone.IsInvalidTime(wallClock) && guard++ < 96)\n                wallClock = wallClock.AddMinutes(15);",
     "replace": "            var guard = 0;\n            while (false && guard++ < 96)\n                wallClock = wallClock.AddMinutes(15);"},

    # ---- ShiftCloseBackupTrigger ----------------------------------------------------------------------------------
    {"id": "T01", "file": TRIGGER, "note": "any one of the three conditions is enough to fire",
     "find": "public bool ShouldRun => _options.Enabled && _options.BackupOnShiftClose && !string.IsNullOrWhiteSpace(_options.Directory);",
     "replace": "public bool ShouldRun => _options.Enabled || _options.BackupOnShiftClose || !string.IsNullOrWhiteSpace(_options.Directory);"},
    {"id": "T02", "file": TRIGGER, "note": "the shift-close switch is ignored",
     "find": "public bool ShouldRun => _options.Enabled && _options.BackupOnShiftClose && !string.IsNullOrWhiteSpace(_options.Directory);",
     "replace": "public bool ShouldRun => _options.Enabled && !string.IsNullOrWhiteSpace(_options.Directory);"},
    {"id": "T03", "file": TRIGGER, "note": "a missing folder is ignored",
     "find": "public bool ShouldRun => _options.Enabled && _options.BackupOnShiftClose && !string.IsNullOrWhiteSpace(_options.Directory);",
     "replace": "public bool ShouldRun => _options.Enabled && _options.BackupOnShiftClose;"},
    {"id": "T04", "file": TRIGGER, "note": "the trigger fires even when it should do nothing",
     "find": "public Task FireAsync(Guid actorUserId) => ShouldRun ? RunAsync(actorUserId) : Task.CompletedTask;",
     "replace": "public Task FireAsync(Guid actorUserId) => RunAsync(actorUserId);"},
    {"id": "T05", "file": TRIGGER, "note": "the backup is recorded as a manual one",
     "find": "await handler.RunAsync(BackupType.ShiftClose, actorUserId);",
     "replace": "await handler.RunAsync(BackupType.Manual, actorUserId);"},
    {"id": "T06", "file": TRIGGER, "note": "the cashier who closed the shift is not recorded",
     "find": "await handler.RunAsync(BackupType.ShiftClose, actorUserId);",
     "replace": "await handler.RunAsync(BackupType.ShiftClose, null);"},
    {"id": "T07", "file": TRIGGER, "note": "a failed shift-close backup is not logged",
     "find": '                _logger.LogError("Shift-close backup failed: {Error}", result.Error);',
     "replace": '                _logger.LogDebug("Shift-close backup failed: {Error}", result.Error);'},
    {"id": "T08", "file": TRIGGER, "note": "an external-copy problem is not reported",
     "find": 'else if (result.Value!.ExternalCopy is { } copy && copy != "Copied")',
     "replace": 'else if (result.Value!.ExternalCopy is { } copy && copy == "Copied")'},
    {"id": "T09", "file": TRIGGER, "note": "a crash is swallowed silently",
     "find": '            _logger.LogError(exception, "Shift-close backup crashed.");', "replace": '            _ = exception;'},
    {"id": "T10", "file": TRIGGER, "note": "a crash is thrown at the closing shift",
     "find": '            _logger.LogError(exception, "Shift-close backup crashed.");', "replace": '            throw;'},
]


def install_restore_on_signal(restore):
    """A run that is killed must never leave a mutated source file behind."""
    def handler(signum, frame):
        restore()
        print(f"stopped by signal {signum}; the sources are back to the originals", flush=True)
        sys.exit(130)

    for sig in (signal.SIGTERM, signal.SIGINT):
        signal.signal(sig, handler)


def run(command, timeout):
    return subprocess.run(command, cwd=ROOT, capture_output=True, text=True, timeout=timeout)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--tests", choices=sorted(TESTS), required=True)
    parser.add_argument("--report", required=True)
    parser.add_argument("--max-seconds", type=float, default=600)
    parser.add_argument("--only", help="comma separated mutant ids")
    args = parser.parse_args()

    report_path = pathlib.Path(args.report)
    report = {"tests": args.tests, "filter": TESTS[args.tests], "started": time.time(), "results": []}
    if report_path.exists():
        report = json.loads(report_path.read_text())
    done = {r["id"] for r in report["results"]}
    wanted = set(args.only.split(",")) if args.only else None

    started = time.time()
    originals = {path: (ROOT / path).read_text() for path in {SERVICE, TRIGGER}}

    def restore_all():
        for path, text in originals.items():
            (ROOT / path).write_text(text)

    install_restore_on_signal(restore_all)
    try:
        for mutant in MUTANTS:
            if mutant["id"] in done or (wanted and mutant["id"] not in wanted):
                continue
            if time.time() - started > args.max_seconds:
                print("time budget reached; rerun to continue", flush=True)
                break

            source = originals[mutant["file"]]
            if source.count(mutant["find"]) != 1:
                report["results"].append({**mutant, "outcome": "invalid", "detail": "the text to mutate is not unique"})
                continue

            (ROOT / mutant["file"]).write_text(source.replace(mutant["find"], mutant["replace"], 1))
            outcome, detail = "survived", ""
            try:
                build = run(["dotnet", "build", "backend/tests/GHOST.Tests/GHOST.Tests.csproj",
                             "-c", "Release", "--nologo"], timeout=600)
                if build.returncode != 0:
                    outcome, detail = "invalid", "the mutant does not compile"
                else:
                    try:
                        test = run(["dotnet", "test", "backend/tests/GHOST.Tests/GHOST.Tests.csproj",
                                    "-c", "Release", "--no-build", "--filter", TESTS[args.tests]], timeout=35)
                        if test.returncode != 0:
                            outcome = "killed"
                            detail = next((line.strip() for line in test.stdout.splitlines()
                                           if line.strip().startswith("Failed!")), "a test failed")
                    except subprocess.TimeoutExpired:
                        # A test run that never finishes is not a pass: the tests did not hold.
                        outcome, detail = "killed", "the test run hung and was stopped"
            except subprocess.TimeoutExpired:
                outcome, detail = "invalid", "the build timed out"
            finally:
                (ROOT / mutant["file"]).write_text(source)

            print(f"{mutant['id']:4} {outcome:9} {mutant['note']}", flush=True)
            report["results"].append({**mutant, "outcome": outcome, "detail": detail})
            report_path.write_text(json.dumps(report, indent=2))
    finally:
        restore_all()

    results = [r for r in report["results"] if r["outcome"] != "invalid"]
    for path, label in ((SERVICE, "ScheduledBackupService"), (TRIGGER, "ShiftCloseBackupTrigger")):
        mine = [r for r in results if r["file"] == path]
        killed = sum(1 for r in mine if r["outcome"] == "killed")
        print(f"{label}: {killed}/{len(mine)} mutants killed "
              f"({(100.0 * killed / len(mine) if mine else 0):.1f}%)")
    killed = sum(1 for r in results if r["outcome"] == "killed")
    print(f"total: {killed}/{len(results)} mutants killed with the '{args.tests}' test set")
    return 0


if __name__ == "__main__":
    sys.exit(main())
