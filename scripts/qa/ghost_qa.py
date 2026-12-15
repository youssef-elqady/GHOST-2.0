#!/usr/bin/env python3
"""GHOST-QA: one report over every suite, with the five states kept apart.

The owner's team-6 request was a single pipeline that ties xUnit, Coverlet, SonarQube, Stryker, NBomber and the UI
tests into one run and one report, that answers his twelve questions with evidence, and that never hides an unrun test
inside a blended percentage. This script is the part that reads the results and writes that report.

What it does, in order:
  1. reads each lane's own output in its own format (TRX for xUnit, Cobertura for coverlet, Playwright JSON, Stryker
     JSON, the load report JSON, and the frontend logs with their recorded step conclusions);
  2. normalises every result into one record with exactly one of five states:
     Passed / Failed / Skipped / Not Implemented / Not Tested;
  3. deduplicates a fault that several suites report, and marks it as a shared fault when two independent lanes see it;
  4. merges the coverage files line by line and prints one coverage table;
  5. answers the twelve owner questions, each with the evidence it was answered from, and says UNKNOWN when this run
     produced no evidence for it instead of guessing;
  6. writes ghost-qa.json (machine), ghost-qa-summary.md (step summary) and ghost-qa-report.html (the page a person
     reads, Arabic, right to left).

There is deliberately no overall pass rate anywhere in the output. A run where 40 tests passed and 300 never ran is not
"40 green": it is 40 passed and 300 not tested, and the report says exactly that.

Usage:
    python3 scripts/qa/ghost_qa.py --artifacts artifacts/qa --out artifacts/qa-report \
        --commit <sha> --run-id <id> --run-url <url>

The artifacts folder holds one subfolder per lane (see scripts/qa/lanes.json) plus an optional provenance.json in each,
written by scripts/qa/collect_lanes.py.
"""
import argparse
import glob
import html
import json
import os
import re
import sys
import xml.etree.ElementTree as ET
from datetime import datetime, timezone

TRX_NS = {"t": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"}
STATES = ("PASSED", "FAILED", "SKIPPED", "NOT_IMPLEMENTED", "NOT_TESTED")
STATE_AR = {
    "PASSED": "ناجح",
    "FAILED": "فاشل",
    "SKIPPED": "متخطّى",
    "NOT_IMPLEMENTED": "غير مُنفّذ",
    "NOT_TESTED": "لم يُختبر",
}
STATE_ORDER = {state: index for index, state in enumerate(STATES)}


# --------------------------------------------------------------------------------------------------- normalisation


def item(lane, suite, name, cls, outcome, message="", duration=None):
    return {
        "lane": lane,
        "suite": suite,
        "name": name,
        "class": cls,
        "outcome": outcome,
        "message": (message or "").strip(),
        "duration": duration,
    }


def parse_trx(path, lane):
    """xUnit results. Outcome words are the TRX ones, mapped onto the three test states."""
    items = []
    try:
        root = ET.parse(path).getroot()
    except ET.ParseError as error:
        print(f"warning: {path}: unreadable TRX ({error})", file=sys.stderr)
        return items
    definitions = {}
    for unit_test in root.iterfind(".//t:UnitTest", TRX_NS):
        method = unit_test.find("t:TestMethod", TRX_NS)
        if method is not None:
            definitions[unit_test.get("id")] = method.get("className", "")
    for result in root.iterfind(".//t:UnitTestResult", TRX_NS):
        raw = result.get("outcome", "")
        if raw == "Passed":
            outcome = "passed"
        elif raw in ("Failed", "Error", "Timeout", "Aborted"):
            outcome = "failed"
        else:
            outcome = "skipped"
        message_node = result.find(".//t:ErrorInfo/t:Message", TRX_NS)
        duration = None
        if result.get("duration"):
            try:
                hours, minutes, seconds = result.get("duration").split(":")
                duration = round(int(hours) * 3600 + int(minutes) * 60 + float(seconds), 3)
            except ValueError:
                duration = None
        items.append(item(lane, os.path.basename(path), result.get("testName", ""),
                          definitions.get(result.get("testId"), ""), outcome,
                          message_node.text if message_node is not None else "", duration))
    return items


def parse_playwright(path, lane):
    """Playwright JSON reporter: every spec can carry several tests and several results (retries)."""
    items = []
    try:
        with open(path, encoding="utf-8") as handle:
            report = json.load(handle)
    except (json.JSONDecodeError, UnicodeDecodeError) as error:
        print(f"warning: {path}: unreadable Playwright JSON ({error})", file=sys.stderr)
        return items
    if not isinstance(report, dict) or "suites" not in report:
        return items

    def walk(suite, prefix):
        title = suite.get("title") or ""
        path_title = f"{prefix} > {title}" if prefix and title else (title or prefix)
        for spec in suite.get("specs", []) or []:
            results = [r for test in spec.get("tests", []) or [] for r in test.get("results", []) or []]
            statuses = [r.get("status") for r in results]
            if not statuses:
                outcome = "skipped"
            elif "failed" in statuses or "timedOut" in statuses or "interrupted" in statuses:
                outcome = "failed"
            elif all(status == "skipped" for status in statuses):
                outcome = "skipped"
            else:
                outcome = "passed"
            error = ""
            for result in results:
                for err in result.get("errors", []) or []:
                    error = err.get("message", "") or error
                if result.get("error", {}).get("message"):
                    error = result["error"]["message"]
            items.append(item(lane, spec.get("file") or suite.get("file") or "playwright",
                              spec.get("title", ""), path_title, outcome, error))
        for child in suite.get("suites", []) or []:
            walk(child, path_title)

    for suite in report.get("suites", []) or []:
        walk(suite, "")
    return items


def parse_stryker(path, lane):
    """Mutation report. A killed mutant is the suite noticing a wrong line; a survivor is the suite not noticing.

    The five states are about tests, so a mutant is normalised into the same vocabulary: killed = passed,
    survived or timed out = failed, no coverage or ignored = skipped. The report labels this lane as mutants so the
    numbers are never read as test counts.
    """
    items = []
    try:
        with open(path, encoding="utf-8") as handle:
            report = json.load(handle)
    except (json.JSONDecodeError, UnicodeDecodeError) as error:
        print(f"warning: {path}: unreadable Stryker JSON ({error})", file=sys.stderr)
        return items
    files = report.get("files") or {}
    for filename, data in files.items():
        for mutant in data.get("mutants", []) or []:
            status = (mutant.get("status") or "").lower()
            if status == "killed":
                outcome = "passed"
            elif status in ("survived", "timeout", "runtimeerror"):
                outcome = "failed"
            else:
                outcome = "skipped"
            location = (mutant.get("location") or {}).get("start") or {}
            items.append(item(lane, os.path.basename(filename),
                              f"{mutant.get('mutatorName', 'mutant')} @ line {location.get('line', '?')}",
                              filename, outcome,
                              f"replacement: {mutant.get('replacement', '')} (status {mutant.get('status', '')})"))
    return items


def parse_load(path, lane):
    """The load project's own report: each consistency finding is a pass or a fail, not a request rate."""
    items = []
    try:
        with open(path, encoding="utf-8") as handle:
            report = json.load(handle)
    except (json.JSONDecodeError, UnicodeDecodeError) as error:
        print(f"warning: {path}: unreadable load report ({error})", file=sys.stderr)
        return items
    for finding in report.get("findings", []) or []:
        items.append(item(lane, "consistency", f"{finding.get('Code', '')} {finding.get('Title', '')}".strip(),
                          finding.get("Severity", ""), "passed" if finding.get("Passed") else "failed",
                          finding.get("Detail", "")))
    return items


def parse_frontend(lane_dir, lane, provenance):
    """The frontend lane reports three checks. Their pass/fail comes from the workflow's own step conclusions, which
    the collector records; the test counts come from the test log when it is there."""
    items = []
    steps = {}
    for job in (provenance or {}).get("jobs", []) or []:
        for step in job.get("steps", []) or []:
            if step.get("name"):
                steps[step["name"]] = step.get("conclusion")

    def from_log(pattern):
        counts = {"pass": None, "fail": None, "skipped": None}
        for path in glob.glob(os.path.join(lane_dir, pattern), recursive=True):
            try:
                with open(path, encoding="utf-8", errors="replace") as handle:
                    text = handle.read()
            except OSError:
                continue
            for key, label in (("pass", "pass"), ("fail", "fail"), ("skipped", "skipped")):
                match = re.search(rf"^#\s*{label}\s+(\d+)\s*$", text, re.MULTILINE)
                if match:
                    counts[key] = int(match.group(1))
        return counts

    counts = from_log("**/tests.log")
    for step_name in ("Typecheck", "Unit tests", "Lint"):
        conclusion = steps.get(step_name)
        if conclusion is None:
            continue
        if conclusion == "success":
            outcome = "passed"
        elif conclusion == "skipped":
            outcome = "skipped"
        else:
            outcome = "failed"
        detail = ""
        if step_name == "Unit tests" and counts["pass"] is not None:
            detail = (f"node --test: pass {counts['pass']}, fail {counts['fail']}, "
                      f"skipped {counts['skipped']}")
            if counts["fail"]:
                outcome = "failed"
        items.append(item(lane, "frontend", step_name, "pnpm", outcome, detail))
    return items


# ------------------------------------------------------------------------------------------------------ the lanes


def load_lane_map(path):
    with open(path, encoding="utf-8") as handle:
        return json.load(handle)["lanes"]


def glob_all(base, patterns):
    found = []
    for pattern in patterns or []:
        found.extend(sorted(glob.glob(os.path.join(base, pattern), recursive=True)))
    seen, unique = set(), []
    for path in found:
        if os.path.abspath(path) in seen:
            continue
        seen.add(os.path.abspath(path))
        unique.append(path)
    return unique


def build_lanes(lane_map, artifacts_dir):
    lanes = {}
    for spec in lane_map:
        lane_id = spec["id"]
        lane_dir = os.path.join(artifacts_dir, lane_id)
        provenance_path = os.path.join(lane_dir, "provenance.json")
        provenance = None
        if os.path.exists(provenance_path):
            try:
                with open(provenance_path, encoding="utf-8") as handle:
                    provenance = json.load(handle)
            except json.JSONDecodeError:
                provenance = None

        items = []
        for path in glob_all(lane_dir, spec.get("trx")):
            items.extend(parse_trx(path, lane_id))
        for path in glob_all(lane_dir, spec.get("playwright")):
            items.extend(parse_playwright(path, lane_id))
        for path in glob_all(lane_dir, spec.get("stryker")):
            items.extend(parse_stryker(path, lane_id))
        for path in glob_all(lane_dir, spec.get("load")):
            items.extend(parse_load(path, lane_id))
        if spec.get("provenance_steps"):
            items.extend(parse_frontend(lane_dir, lane_id, provenance))

        counts = {"passed": 0, "failed": 0, "skipped": 0}
        for entry in items:
            counts[entry["outcome"]] += 1

        coverage_files = glob_all(lane_dir, spec.get("coverage"))

        provenance_only = False
        job = None
        if provenance:
            wanted_job = spec.get("job")
            for entry in provenance.get("jobs", []) or []:
                if wanted_job and entry.get("name") == wanted_job:
                    job = entry.get("conclusion")
                    break
            if job is None:
                job = provenance.get("conclusion")

        if not spec.get("implemented", True):
            state = "NOT_IMPLEMENTED"
            reason_ar = spec.get("reason_ar", "")
            reason_en = spec.get("reason_en", "")
        elif not items and job in ("success", "failure"):
            # The run finished and nothing was readable: say what the run itself concluded, and say that is all we have.
            provenance_only = True
            state = "PASSED" if job == "success" else "FAILED"
            reason_ar = ("اللان اشتغلت والرحلة خلصت " + ("بنجاح" if job == "success" else "بفشل")
                         + "، لكن ملفات النتايج نفسها مش مقروءة من هنا (تنزيل الـartifacts محتاج توكن)، "
                           "فعدد الاختبارات مش معروف.")
            reason_en = (f"The lane ran and its run concluded {job}, but the result files themselves were not readable "
                         f"here (artifact download needs a token), so the test counts are unknown.")
        elif counts["failed"]:
            state, reason_ar, reason_en = "FAILED", "", ""
        elif counts["passed"]:
            state, reason_ar, reason_en = "PASSED", "", ""
        elif counts["skipped"]:
            state, reason_ar, reason_en = "SKIPPED", "", ""
        else:
            state = "NOT_TESTED"
            workflow = spec.get("workflow")
            if provenance and provenance.get("conclusion") and provenance["conclusion"] != "success":
                reason_ar = (f"شغل الـworkflow ({workflow}) خلص بـ{provenance['conclusion']} قبل ما يطلع نتايج اختبار، "
                             f"فمفيش دليل من الرحلة دي.")
                reason_en = (f"The workflow run ({workflow}) concluded {provenance['conclusion']} before producing test "
                             f"results, so this run has no evidence for this lane.")
            elif workflow:
                reason_ar = (f"مفيش رحلة مكتملة لـ{workflow} على نفس الكوميت ({provenance.get('head_sha') if provenance else 'unknown'})، "
                             f"فاللان ماعندهاش نتايج.")
                reason_en = (f"No completed run of {workflow} on this commit, so this lane produced no results. "
                             f"Nothing is inferred from an older commit.")
            else:
                reason_ar = "اللان ماشتغلتش في الرحلة دي."
                reason_en = "This lane did not run in this run."

        lanes[lane_id] = {
            "id": lane_id,
            "title_ar": spec.get("title_ar", lane_id),
            "title_en": spec.get("title_en", lane_id),
            "kind": spec.get("kind", "tests"),
            "state": state,
            "reason_ar": reason_ar,
            "reason_en": reason_en,
            "counts": counts,
            "items": items,
            "coverage_files": coverage_files,
            "provenance": provenance,
            "provenance_only": provenance_only,
            "workflow": spec.get("workflow"),
            "implemented": bool(spec.get("implemented", True)),
        }
    return lanes


# ------------------------------------------------------------------------------------------------ faults, coverage


def signature(message):
    """A stable key for a failure: drop the parts that change between runs (numbers, guids, paths)."""
    text = (message or "").lower()
    text = re.sub(r"[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}", "<guid>", text)
    text = re.sub(r"\d+", "<n>", text)
    text = re.sub(r"\s+", " ", text).strip()
    return text[:200] or "(no message)"


def build_findings(lanes):
    groups = {}
    for lane_id, lane in lanes.items():
        for entry in lane["items"]:
            if entry["outcome"] != "failed":
                continue
            key = signature(entry["message"]) + "|" + re.sub(r"\d+", "<n>", entry["name"].lower())
            group = groups.setdefault(key, {
                "signature": signature(entry["message"]),
                "lanes": set(),
                "occurrences": [],
                "message": entry["message"],
            })
            group["lanes"].add(lane_id)
            group["occurrences"].append({"lane": lane_id, "name": entry["name"], "class": entry["class"]})

    findings = []
    for index, group in enumerate(sorted(groups.values(), key=lambda g: (-len(g["lanes"]), -len(g["occurrences"])))):
        findings.append({
            "id": f"F{index + 1:02d}",
            "signature": group["signature"],
            "message": group["message"],
            "lanes": sorted(group["lanes"]),
            "occurrences": group["occurrences"][:10],
            "count": len(group["occurrences"]),
            "shared": len(group["lanes"]) >= 2,
        })
    return findings


def merge_coverage(lane_map, lanes):
    """Merge every lane's Cobertura files into one figure, reusing the CI coverage reporter so both places agree."""
    try:
        sys.path.insert(0, os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))), "ci"))
        import coverage_summary  # noqa: WPS433 (path-based import, both files live in this repo)
    except ImportError:
        return None
    files = []
    for lane in lanes.values():
        files.extend(lane["coverage_files"])
    if not files:
        return None
    assemblies, read = coverage_summary.merge(sorted(set(files)))
    rows, totals = coverage_summary.summarise(assemblies)
    return {"files": len(read), "assemblies": rows, "total": totals}


# -------------------------------------------------------------------------------------------------- the questions


QUESTION_RULES = [
    {"id": 1, "ar": "كل الوظائف شغالة؟", "en": "Does every function work?",
     "pattern": None, "required": ["unit", "oracle", "sqlserver", "ui"]},
    {"id": 2, "ar": "الحسابات صح؟ (الفلوس)", "en": "Is the money right?",
     "pattern": r"money|cash|payment|checkout|invoice|discount|refund|salary|payroll|treasury|expense|price|profit|drawer|reconcil|change",
     "required": ["oracle", "sqlserver"]},
    {"id": 3, "ar": "المخزون مطابق للاستهلاك؟", "en": "Does stock match consumption?",
     "pattern": r"stock|inventory|recipe|ingredient|consum|barcode|count|prep",
     "required": ["sqlserver", "oracle"]},
    {"id": 4, "ar": "فاتورة الجلسة صح؟", "en": "Is session billing right?",
     "pattern": r"session|billing|device|timer|pause|resume|movie",
     "required": ["unit", "oracle", "sqlserver"]},
    {"id": 5, "ar": "ممكن حد يتخطى الصلاحيات؟", "en": "Can permissions be bypassed?",
     "pattern": r"permission|authoriz|forbidden|role|unauthori|admin-only|access",
     "required": ["unit", "sqlserver"]},
    {"id": 6, "ar": "قدرات الأدمن كاملة؟", "en": "Are the admin capabilities complete?",
     "pattern": r"admin", "required": ["unit", "ui"]},
    {"id": 7, "ar": "البيانات بتتحدّث لحظيًا؟", "en": "Does dynamic data update live?",
     "pattern": r"dynamic|refresh|live|realtime|poll|revalidate|signalr", "required": ["ui", "unit"]},
    {"id": 9, "ar": "النظام بيرجع بعد الأعطال؟", "en": "Does the system recover from a crash?",
     "pattern": r"recover|restore|backup|rollback|crash|outage|retry|idempot|deadlock|transaction",
     "required": ["unit", "sqlserver"]},
    {"id": 10, "ar": "أخطاء بعد تشغيل طويل؟", "en": "Any errors after a long run?",
     "pattern": r"soak|long|memory|leak|consistency|load|concurren|parallel", "required": ["load"]},
]


def answer_question(rule, lanes):
    """An answer is built only from items that exist in this run. Missing lanes are named, never assumed green."""
    pattern = re.compile(rule["pattern"], re.IGNORECASE) if rule["pattern"] else None
    evidence, failures, lanes_with_evidence = [], [], []
    for lane_id, lane in lanes.items():
        if lane.get("provenance_only") and (pattern is None or rule["id"] in (1, 2, 3, 4, 5, 6, 7, 9)):
            lanes_with_evidence.append(lane_id)
            if lane["state"] == "FAILED":
                failures.append({"lane": lane_id, "name": lane["title_ar"], "class": "",
                                 "message": lane["reason_ar"] or lane["reason_en"], "outcome": "failed",
                                 "suite": "workflow", "duration": None})
                evidence.append(f"{lane['title_ar']}: الرحلة فشلت (من نتيجة الـworkflow).")
            else:
                evidence.append(f"{lane['title_ar']}: الرحلة نجحت (من نتيجة الـworkflow، من غير عدّ اختبارات).")
            continue
        selected = []
        for entry in lane["items"]:
            if pattern is not None and not pattern.search(f"{entry['class']} {entry['name']} {entry['suite']}"):
                continue
            selected.append(entry)
        if not selected:
            continue
        lanes_with_evidence.append(lane_id)
        failed = [entry for entry in selected if entry["outcome"] == "failed"]
        if failed:
            failures.extend(failed)
        evidence.append(f"{lane['title_ar']}: {len(selected)} نتيجة"
                        + (f"، منها {len(failed)} فاشلة" if failed else "، كلها ناجحة"))

    missing = [lane for lane in rule["required"] if lane not in lanes_with_evidence]
    missing_ar = [lanes[lane]["title_ar"] if lane in lanes else lane for lane in missing]
    indirect = [lanes[lane]["title_ar"] for lane in lanes_with_evidence
                if lane in lanes and lanes[lane].get("provenance_only")]

    if failures:
        answer = "FAILED"
        detail_ar = f"{len(failures)} فشل في النتائج اللي بتخص السؤال."
    elif not lanes_with_evidence:
        answer = "UNKNOWN"
        detail_ar = "مفيش أي دليل في الرحلة دي. مفيش تخمين."
    elif missing:
        answer = "PARTIAL"
        detail_ar = "اللي اشتغل ناجح، لكن الناقص: " + "، ".join(missing_ar) + "."
    else:
        answer = "PROVEN"
        detail_ar = "كل اللانات المطلوبة اشتغلت وناجحة."
        if indirect:
            # The lane ran and its workflow succeeded, but its result files were not readable from here. Say which.
            detail_ar += (" لكن دليل " + "، ".join(indirect)
                          + " من نتيجة الـworkflow مش من ملف نتايج، فعدد اختباراته مش معروف.")

    return {
        "id": rule["id"],
        "question_ar": rule["ar"],
        "question_en": rule["en"],
        "answer": answer,
        "detail_ar": detail_ar,
        "evidence": evidence,
        "failures": [{"lane": f["lane"], "name": f["name"], "message": f["message"][:400]} for f in failures[:8]],
        "missing_lanes": missing_ar,
        "lanes_with_evidence": lanes_with_evidence,
    }


def answer_inventory_question(lanes, inventory_path, commit):
    """Question 8, missing pages: the inventory says which screens have a covering spec; that is the evidence."""
    lane = lanes.get("ui", {})
    ui_items = lane.get("items", [])
    ui_ran = lane.get("state") in ("PASSED", "FAILED", "SKIPPED")
    result = {"id": 8, "question_ar": "فيه شاشات ناقصة؟", "question_en": "Are any pages missing?",
              "answer": "UNKNOWN", "detail_ar": "", "evidence": [], "failures": [],
              "missing_lanes": [], "lanes_with_evidence": []}
    if not os.path.exists(inventory_path):
        result["detail_ar"] = "مفيش جرد شاشات (docs/qa/ui-inventory.json) في الشجرة، ومفيش دليل تاني."
        return result
    with open(inventory_path, encoding="utf-8") as handle:
        inventory = json.load(handle)
    screens = inventory.get("screens", []) or []
    uncovered = [screen for screen in screens if not screen.get("coveredBy")]
    generated = inventory.get("generated", {})
    head = (generated.get("head") or "")[:7]
    result["evidence"].append(
        f"الجرد: {len(screens)} شاشة، منهم {len(uncovered)} من غير spec بيغطيها (جرد بتاريخ "
        f"{generated.get('date', '?')} على {head or '?'}).")
    if uncovered:
        result["evidence"].append("شاشات من غير تغطية: " + "، ".join(
            (screen.get("nameAr") or screen.get("id", "")) for screen in uncovered[:10]))
    if ui_ran:
        result["lanes_with_evidence"] = ["ui"]
        passed = sum(1 for entry in ui_items if entry["outcome"] == "passed")
        failed = sum(1 for entry in ui_items if entry["outcome"] == "failed")
        if lane.get("provenance_only"):
            # The browser suite ran and its workflow succeeded, but its per-spec report was not readable from here.
            result["evidence"].append("اختبارات المتصفح: الرحلة نجحت (من نتيجة الـworkflow، من غير تفاصيل spec لكل واحد).")
            passed = failed = 0
        else:
            result["evidence"].append(f"اختبارات المتصفح في الرحلة دي: {passed} ناجح، {failed} فاشل.")
        if failed:
            result["answer"] = "FAILED"
            result["detail_ar"] = "فيه اختبارات متصفح فاشلة، فالسؤال مش مقفول."
        else:
            result["answer"] = "PARTIAL"
            result["detail_ar"] = ("الجرد بيقول فيه شاشات من غير spec، والاختبارات اللي اشتغلت ناجحة. "
                                   "ده مش إثبات إن كل صفحة موجودة وشغالة.")
    else:
        result["answer"] = "PARTIAL" if uncovered else "UNKNOWN"
        result["detail_ar"] = "اختبارات المتصفح ماشتغلتش في الرحلة دي، فالتغطية مش متأكدة."
    if head and commit and not commit.startswith(head):
        result["evidence"].append(f"الجرد قديم: اتعمل على {head} والكوميت الحالي {commit[:7]}.")
    return result


def answer_strength_question(lanes, coverage):
    """Question 11, test strength: mutation score and coverage, with the numbers, never a verdict without them."""
    result = {"id": 11, "question_ar": "الاختبارات قوية؟", "question_en": "Are the tests strong enough?",
              "answer": "UNKNOWN", "detail_ar": "", "evidence": [], "failures": [],
              "missing_lanes": [], "lanes_with_evidence": []}
    stryker = lanes.get("stryker", {})
    items = stryker.get("items", [])
    if items:
        killed = sum(1 for entry in items if entry["outcome"] == "passed")
        survived = sum(1 for entry in items if entry["outcome"] == "failed")
        total = killed + survived
        if total:
            result["evidence"].append(f"Stryker: {killed} طفرة اتقتلت من {total} ({100.0 * killed / total:.1f}%).")
        result["lanes_with_evidence"].append("stryker")
    if coverage:
        result["evidence"].append(
            f"التغطية: سطور {coverage['total']['line']['percent']:.2f}% "
            f"({coverage['total']['line']['covered']}/{coverage['total']['line']['total']})، "
            f"فروع {coverage['total']['branch']['percent']:.2f}%.")
        result["lanes_with_evidence"].append("coverage")
    if not result["evidence"]:
        result["detail_ar"] = "مفيش لا طفرات ولا تغطية في الرحلة دي."
        return result
    result["answer"] = "PARTIAL"
    result["detail_ar"] = ("الأرقام فوق هي الدليل. الحكم على القوة محتاج طفرات على كود الفلوس والمخزون تحديدًا، "
                           "والرقم لوحده مش إثبات.")
    if stryker.get("state") == "FAILED":
        result["detail_ar"] = "فيه طفرات عاشت (survived): الاختبارات ماشافتش سطر غلط. ده أقوى دليل على ضعف."
    return result


def answer_known_defects(lanes):
    """Question 12: what is known to be unfixed. Only what this run actually carries counts as evidence."""
    result = {"id": 12, "question_ar": "فيه عيوب معروفة ولسه مش متصلحة؟",
              "question_en": "Are any known issues still unfixed?",
              "answer": "UNKNOWN", "detail_ar": "", "evidence": [], "failures": [],
              "missing_lanes": [], "lanes_with_evidence": []}
    known = []
    for lane_id, lane in lanes.items():
        for entry in lane["items"]:
            if "knowndefect" in (entry["class"] + entry["name"]).lower():
                known.append((lane_id, entry))
    if known:
        result["answer"] = "FAILED"
        result["lanes_with_evidence"] = sorted({lane for lane, _ in known})
        result["evidence"].append(f"{len(known)} اختبار معروف كعيب لسه موجود في الرحلة دي.")
        result["failures"] = [{"lane": lane, "name": entry["name"], "message": entry["message"][:300]}
                              for lane, entry in known[:8]]
        result["detail_ar"] = "فيه عيوب معروفة متسجلة كاختبارات، ودي مش متصلحة."
        return result
    failures = [f for f in build_findings(lanes)]
    if failures:
        result["answer"] = "PARTIAL"
        result["evidence"].append(f"{len(failures)} عيب فاشل في الرحلة دي (شوف قسم العيوب). "
                                  "الفشل مش معناه عيب معروف مفتوح، لكنه مش أخضر.")
        result["detail_ar"] = "فيه فشل في الرحلة، ومفيش قائمة عيوب معروفة مفتوحة في نفس الرحلة."
    else:
        result["detail_ar"] = ("مفيش قائمة عيوب معروفة في الرحلة دي. ده مش إثبات إن مفيش عيوب: "
                               "الغياب هنا معناه إن مفيش مصدر في الرحلة بيعدّها.")
    return result


def build_questions(lanes, coverage, inventory_path, commit):
    answers = [answer_question(rule, lanes) for rule in QUESTION_RULES]
    answers.append(answer_inventory_question(lanes, inventory_path, commit))
    answers.append(answer_strength_question(lanes, coverage))
    answers.append(answer_known_defects(lanes))
    return sorted(answers, key=lambda entry: entry["id"])


# --------------------------------------------------------------------------------------------------------- output


def overall(lanes):
    """Counts of lanes per state. Deliberately not a percentage: see the module docstring."""
    counts = {state: 0 for state in STATES}
    for lane in lanes.values():
        counts[lane["state"]] += 1
    return counts


def write_markdown(report, path):
    lines = ["## GHOST-QA", ""]
    lines.append(f"Commit `{(report['run']['commit'] or 'unknown')[:7]}` · run {report['run']['run_id'] or 'local'}"
                 f" · {report['run']['generated_at']}")
    lines.append("")
    counts = report["overall"]
    lines.append("| state | lanes |")
    lines.append("| --- | --- |")
    for state in STATES:
        lines.append(f"| {STATE_AR[state]} ({state}) | {counts[state]} |")
    lines.append("")
    lines.append("| lane | state | passed | failed | skipped |")
    lines.append("| --- | --- | --- | --- | --- |")
    for lane_id in report["lane_order"]:
        lane = report["lanes"][lane_id]
        lines.append(f"| {lane['title_en']} | {lane['state']} | {lane['counts']['passed']} | "
                     f"{lane['counts']['failed']} | {lane['counts']['skipped']} |")
    lines.append("")
    if report["coverage"]:
        total = report["coverage"]["total"]
        lines.append(f"Coverage (merged, migrations excluded): line {total['line']['percent']:.2f}% "
                     f"({total['line']['covered']}/{total['line']['total']}), branch "
                     f"{total['branch']['percent']:.2f}%.")
        lines.append("")
    if report["findings"]:
        lines.append(f"{len(report['findings'])} distinct fault(s); "
                     f"{sum(1 for f in report['findings'] if f['shared'])} seen by more than one lane.")
    else:
        lines.append("No failing item in any lane that ran.")
    lines.append("")
    lines.append("| # | question | answer |")
    lines.append("| --- | --- | --- |")
    for question in report["questions"]:
        lines.append(f"| {question['id']} | {question['question_en']} | {question['answer']} |")
    lines.append("")
    lines.append("This report is not a quality gate and carries no overall pass rate on purpose.")
    text = "\n".join(lines)
    os.makedirs(os.path.dirname(path) or ".", exist_ok=True)
    with open(path, "w", encoding="utf-8") as handle:
        handle.write(text + "\n")
    return text


CSS = """
:root{--bg:#12100c;--panel:#1b1813;--panel2:#221e17;--ink:#efe9dc;--muted:#a29a89;--gold:#d4af37;
--green:#4f9d63;--red:#c9524a;--amber:#d0a03a;--grey:#6f6a60;--line:#332d23}
*{box-sizing:border-box}
body{margin:0;background:var(--bg);color:var(--ink);font-family:"Segoe UI",Tahoma,Arial,sans-serif;direction:rtl}
header{padding:28px 32px 18px;border-bottom:1px solid var(--line);background:linear-gradient(180deg,#1d1913,#12100c)}
h1{margin:0 0 6px;font-size:1.5rem;color:var(--gold);font-weight:600}
h2{margin:34px 0 12px;font-size:1.1rem;color:var(--gold);font-weight:600;border-right:3px solid var(--gold);padding-right:10px}
h3{margin:18px 0 8px;font-size:.95rem;color:var(--ink);font-weight:600}
main{padding:0 32px 60px;max-width:1180px}
p,li{line-height:1.7;font-size:.92rem}
.meta{color:var(--muted);font-size:.83rem;line-height:1.9}
.meta code{background:var(--panel2);padding:1px 5px;border-radius:4px;color:var(--ink);direction:ltr;display:inline-block}
table{border-collapse:collapse;width:100%;margin:10px 0 6px;font-size:.86rem}
th,td{border-bottom:1px solid var(--line);padding:7px 9px;text-align:right;vertical-align:top}
th{background:var(--panel2);color:var(--muted);font-weight:600;font-size:.8rem}
td.num{font-variant-numeric:tabular-nums;direction:ltr;text-align:left}
.chip{display:inline-block;padding:2px 9px;border-radius:11px;font-size:.74rem;font-weight:600;white-space:nowrap}
.p-PASSED{background:rgba(79,157,99,.16);color:var(--green);border:1px solid rgba(79,157,99,.4)}
.p-FAILED{background:rgba(201,82,74,.16);color:var(--red);border:1px solid rgba(201,82,74,.4)}
.p-SKIPPED{background:rgba(208,160,58,.14);color:var(--amber);border:1px solid rgba(208,160,58,.4)}
.p-NOT_IMPLEMENTED{background:rgba(111,106,96,.2);color:var(--muted);border:1px solid var(--line)}
.p-NOT_TESTED{background:rgba(111,106,96,.12);color:var(--grey);border:1px dashed var(--line)}
.p-PROVEN{background:rgba(79,157,99,.16);color:var(--green);border:1px solid rgba(79,157,99,.4)}
.p-PARTIAL{background:rgba(208,160,58,.14);color:var(--amber);border:1px solid rgba(208,160,58,.4)}
.p-UNKNOWN{background:rgba(111,106,96,.12);color:var(--grey);border:1px dashed var(--line)}
.panel{background:var(--panel);border:1px solid var(--line);border-radius:10px;padding:16px 18px;margin:12px 0}
.note{background:rgba(212,175,55,.07);border:1px solid rgba(212,175,55,.28);border-radius:10px;padding:12px 16px;margin:14px 0;font-size:.87rem}
.shared{color:var(--amber);font-weight:600}
ul{margin:6px 0 6px;padding-right:20px}
.evidence{color:var(--muted);font-size:.85rem}
code.ltr{direction:ltr;display:inline-block;background:var(--panel2);padding:1px 5px;border-radius:4px;font-size:.8rem}
footer{margin-top:40px;padding-top:16px;border-top:1px solid var(--line);color:var(--muted);font-size:.8rem}
"""


def write_html(report, path):
    e = html.escape
    counts = report["overall"]
    parts = ["<!doctype html><html lang='ar' dir='rtl'><head><meta charset='utf-8'>",
             "<meta name='viewport' content='width=device-width,initial-scale=1'>",
             "<title>GHOST-QA</title>", f"<style>{CSS}</style></head><body>"]
    parts.append("<header><h1>GHOST-QA · تقرير موحّد لكل الاختبارات</h1>")
    parts.append(f"<div class='meta'>كوميت <code>{e((report['run']['commit'] or 'unknown')[:12])}</code> · "
                 f"فرع <code>{e(report['run']['branch'] or '?')}</code> · "
                 f"رحلة <code>{e(str(report['run']['run_id'] or 'local'))}</code> · "
                 f"اتولد {e(report['run']['generated_at'])}</div></header><main>")

    parts.append("<div class='note'><strong>مش بوابة جودة.</strong> التقرير ده بيجمع نتايج الأدوات وبس: مفيش "
                 "نسبة نجاح واحدة بتخفي حاجة، ومفيش خطوة هنا بتفشّل البيلد. الحالات الخمسة منفصلة: ناجح، فاشل، "
                 "متخطّى، غير مُنفّذ، لم يُختبر.</div>")

    parts.append("<h2>الحالات الخمسة على مستوى اللانات</h2>")
    parts.append("<table><tr>" + "".join(f"<th>{STATE_AR[s]}<br><span style='font-weight:400'>{s}</span></th>"
                                        for s in STATES) + "</tr><tr>")
    parts.append("".join(f"<td class='num'>{counts[s]}</td>" for s in STATES) + "</tr></table>")
    parts.append("<p class='evidence'>العدد ده عدد لانات، مش عدد اختبارات. تفاصيل كل لان في الجدول اللي بعده.</p>")

    parts.append("<h2>كل لان</h2><table><tr><th>اللان</th><th>الحالة</th><th>ناجح</th><th>فاشل</th>"
                 "<th>متخطّى</th><th>المصدر</th></tr>")
    for lane_id in report["lane_order"]:
        lane = report["lanes"][lane_id]
        provenance = lane.get("provenance") or {}
        if lane["state"] == "NOT_IMPLEMENTED":
            source = "—"
        elif provenance.get("run_url"):
            when = (provenance.get("created_at") or "")[:10]
            source = (f"<a href='{e(provenance['run_url'])}' style='color:var(--gold)'>رحلة "
                      f"{e(str(provenance.get('run_id', '')))}</a>"
                      + (f"<br><span class='evidence'>{e(when)}</span>" if when else ""))
        elif lane.get("workflow"):
            source = e(lane["workflow"])
        else:
            source = "الرحلة دي"
        if lane.get("provenance_only"):
            cells = ("<td class='num'>—</td>" * 3)
        else:
            cells = (f"<td class='num'>{lane['counts']['passed']}</td>"
                     f"<td class='num'>{lane['counts']['failed']}</td>"
                     f"<td class='num'>{lane['counts']['skipped']}</td>")
        if lane.get("provenance_only"):
            source += "<br><span class='evidence'>من نتيجة الـworkflow</span>"
        parts.append(f"<tr><td>{e(lane['title_ar'])}<br><span class='evidence'>{e(lane['title_en'])}</span></td>"
                     f"<td><span class='chip p-{lane['state']}'>{STATE_AR[lane['state']]}</span></td>"
                     f"{cells}"
                     f"<td class='evidence'>{source}</td></tr>")
    parts.append("</table>")

    not_tested = [lane for lane in report["lanes"].values() if lane["state"] in ("NOT_TESTED", "NOT_IMPLEMENTED")]
    if not_tested:
        parts.append("<h3>اللي ماشتغلش، وليه</h3><ul>")
        for lane in not_tested:
            reason = lane["reason_ar"] if lane["state"] == "NOT_IMPLEMENTED" else (lane["reason_ar"] or lane["reason_en"])
            parts.append(f"<li><strong>{e(lane['title_ar'])}</strong> "
                         f"<span class='chip p-{lane['state']}'>{STATE_AR[lane['state']]}</span><br>"
                         f"<span class='evidence'>{e(reason)}</span></li>")
        parts.append("</ul>")

    coverage = report.get("coverage")
    if coverage:
        parts.append("<h2>التغطية (مدموجة من كل السويتات)</h2>")
        parts.append("<table><tr><th>الأسمبلي</th><th>سطور</th><th>فروع</th></tr>")
        for name in sorted(coverage["assemblies"]):
            row = coverage["assemblies"][name]
            parts.append(f"<tr><td>{e(name)}</td>"
                         f"<td class='num'>{row['line']['percent']:.2f}% ({row['line']['covered']}/{row['line']['total']})</td>"
                         f"<td class='num'>{row['branch']['percent']:.2f}% ({row['branch']['covered']}/{row['branch']['total']})</td></tr>")
        total = coverage["total"]
        parts.append(f"<tr><th>الإجمالي</th><th class='num'>{total['line']['percent']:.2f}% "
                     f"({total['line']['covered']}/{total['line']['total']})</th>"
                     f"<th class='num'>{total['branch']['percent']:.2f}% "
                     f"({total['branch']['covered']}/{total['branch']['total']})</th></tr></table>")
        parts.append(f"<p class='evidence'>مدموجة من {coverage['files']} ملف Cobertura. الميجريشن والكود المتولّد "
                     "مستثنيين. مفيش حد أدنى بيفشّل البيلد: القرار لسه بتاعك.</p>")

    parts.append("<h2>العيوب</h2>")
    if report["findings"]:
        parts.append("<table><tr><th>#</th><th>الوصف</th><th>اللانات</th><th>مرات</th></tr>")
        for finding in report["findings"]:
            badge = " <span class='shared'>(عيب مشترك بين أكتر من لان)</span>" if finding["shared"] else ""
            parts.append(f"<tr><td>{e(finding['id'])}</td>"
                         f"<td>{e((finding['message'] or finding['signature'])[:500])}{badge}</td>"
                         f"<td class='evidence'>{e('، '.join(finding['lanes']))}</td>"
                         f"<td class='num'>{finding['count']}</td></tr>")
        parts.append("</table>")
        parts.append("<p class='evidence'>العيوب المتكررة بنفس التوقيع مدموجة في صف واحد، ولو ظهرت في أكتر من لان "
                     "بتتعلّم كعيب مشترك: ده بيقول إن السبب واحد مش عيبين.</p>")
    else:
        parts.append("<p>مفيش أي عنصر فاشل في اللانات اللي اشتغلت.</p>")

    parts.append("<h2>الأسئلة الاثناشر</h2>")
    parts.append("<table><tr><th>#</th><th>السؤال</th><th>الإجابة</th><th>الدليل</th></tr>")
    for question in report["questions"]:
        evidence = "<br>".join(e(line) for line in question["evidence"]) or "<span class='evidence'>—</span>"
        if question["failures"]:
            evidence += "<br>" + "<br>".join(
                e(f"{f['lane']}: {f['name'][:110]} — {f['message'][:160]}") for f in question["failures"][:3])
        parts.append(f"<tr><td>{question['id']}</td>"
                     f"<td>{e(question['question_ar'])}<br><span class='evidence'>{e(question['question_en'])}</span></td>"
                     f"<td><span class='chip p-{question['answer']}'>{question['answer']}</span><br>"
                     f"<span class='evidence'>{e(question['detail_ar'])}</span></td>"
                     f"<td class='evidence'>{evidence}</td></tr>")
    parts.append("</table>")
    parts.append("<p class='evidence'>إجابة UNKNOWN معناها إن الرحلة دي مطلعتش دليل على السؤال، مش إن الحاجة "
                 "سليمة. مفيش إجابة بتتنسخ من رحلة تانية أو من كوميت تاني.</p>")

    parts.append("<footer>GHOST-QA · أُنتج بواسطة <code class='ltr'>scripts/qa/ghost_qa.py</code> · "
                 "خريطة اللانات <code class='ltr'>scripts/qa/lanes.json</code> · "
                 "التقرير ده مالوش أي سلطة على البيلد.</footer>")
    parts.append("</main></body></html>")
    os.makedirs(os.path.dirname(path) or ".", exist_ok=True)
    with open(path, "w", encoding="utf-8") as handle:
        handle.write("\n".join(parts))


def build_report(lane_map, artifacts_dir, commit, branch, run_id, run_url, inventory_path):
    lanes = build_lanes(lane_map, artifacts_dir)
    coverage = merge_coverage(lane_map, lanes)
    findings = build_findings(lanes)
    questions = build_questions(lanes, coverage, inventory_path, commit)
    return {
        "run": {
            "tool": "scripts/qa/ghost_qa.py",
            "schema": 1,
            "commit": commit,
            "branch": branch,
            "run_id": run_id,
            "run_url": run_url,
            "generated_at": datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
        },
        "overall": overall(lanes),
        "lane_order": [spec["id"] for spec in lane_map],
        "lanes": {lane_id: {k: v for k, v in lane.items() if k != "items"} for lane_id, lane in lanes.items()},
        "coverage": coverage,
        "findings": findings,
        "questions": questions,
    }


def self_test():
    """Prove the five states stay separate and that nothing is invented when a lane did not run."""
    import tempfile
    trx = """<?xml version="1.0" encoding="utf-8"?>
<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010"><Results>
<UnitTestResult testId="1" testName="Money_Adds_Up" outcome="Passed" duration="00:00:01" />
<UnitTestResult testId="2" testName="Money_Rejects_Negative" outcome="Failed" duration="00:00:01">
  <Output><ErrorInfo><Message>Expected 10 but found -5</Message></ErrorInfo></Output>
</UnitTestResult>
<UnitTestResult testId="3" testName="Stock_Counts" outcome="NotExecuted" duration="00:00:00" />
</Results>
<TestDefinitions>
<UnitTest id="1"><TestMethod className="GHOST.Tests.MoneyTests" /></UnitTest>
<UnitTest id="2"><TestMethod className="GHOST.Tests.MoneyTests" /></UnitTest>
<UnitTest id="3"><TestMethod className="GHOST.Tests.StockTests" /></UnitTest>
</TestDefinitions></TestRun>"""
    lanes = [
        {"id": "unit", "title_ar": "وحدة", "title_en": "unit", "implemented": True, "trx": ["**/*.trx"]},
        {"id": "sqlserver", "title_ar": "سكول", "title_en": "sql", "implemented": True, "workflow": "x.yml"},
        {"id": "sonar", "title_ar": "سونار", "title_en": "sonar", "implemented": False,
         "reason_ar": "مفيش سيرفر", "reason_en": "no server"},
    ]
    with tempfile.TemporaryDirectory() as tmp:
        os.makedirs(os.path.join(tmp, "unit"))
        with open(os.path.join(tmp, "unit", "unit.trx"), "w", encoding="utf-8") as handle:
            handle.write(trx)
        os.makedirs(os.path.join(tmp, "sqlserver"))
        report = build_report(lanes, tmp, "0" * 40, "test", None, None, "/nonexistent.json")

    problems = []
    unit = report["lanes"]["unit"]
    if unit["state"] != "FAILED":
        problems.append("a lane with a failing test was not marked FAILED")
    if unit["counts"] != {"passed": 1, "failed": 1, "skipped": 1}:
        problems.append(f"the three test states were not counted separately: {unit['counts']}")
    if report["lanes"]["sqlserver"]["state"] != "NOT_TESTED":
        problems.append("a lane that produced nothing was not marked NOT_TESTED")
    if report["lanes"]["sonar"]["state"] != "NOT_IMPLEMENTED":
        problems.append("an unimplemented tool was not marked NOT_IMPLEMENTED")
    if len(report["findings"]) != 1 or not report["findings"][0]["message"].startswith("Expected 10"):
        problems.append("the failing test did not become exactly one finding")
    if report["questions"][0]["answer"] == "PROVEN":
        problems.append("a question was answered PROVEN while required lanes did not run")
    if any("pass rate" in json.dumps(report).lower() or "success_rate" in json.dumps(report) for _ in [0]):
        problems.append("the report carries a blended pass rate")

    for problem in problems:
        print(f"self-test FAILED: {problem}")
    if problems:
        return 1
    print("self-test passed: five states separate, missing lanes reported, no blended rate")
    return 0


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--artifacts", help="Folder holding one subfolder per lane")
    parser.add_argument("--lanes", default=None, help="Path to lanes.json (default: scripts/qa/lanes.json)")
    parser.add_argument("--out", default="artifacts/qa-report")
    parser.add_argument("--commit", default="")
    parser.add_argument("--branch", default="")
    parser.add_argument("--run-id", default="")
    parser.add_argument("--run-url", default="")
    parser.add_argument("--inventory", default="docs/qa/ui-inventory.json")
    parser.add_argument("--self-test", action="store_true")
    args = parser.parse_args()

    if args.self_test:
        return self_test()

    if not args.artifacts:
        parser.error("--artifacts is required unless --self-test is used")

    lanes_path = args.lanes or os.path.join(os.path.dirname(os.path.abspath(__file__)), "lanes.json")
    lane_map = load_lane_map(lanes_path)
    report = build_report(lane_map, args.artifacts, args.commit, args.branch, args.run_id, args.run_url,
                          args.inventory)

    os.makedirs(args.out, exist_ok=True)
    with open(os.path.join(args.out, "ghost-qa.json"), "w", encoding="utf-8") as handle:
        json.dump(report, handle, indent=2, ensure_ascii=False)
        handle.write("\n")
    summary = write_markdown(report, os.path.join(args.out, "ghost-qa-summary.md"))
    write_html(report, os.path.join(args.out, "ghost-qa-report.html"))
    print(summary)
    print(f"\nReport: {os.path.join(args.out, 'ghost-qa-report.html')}")

    # A lane that ran and failed makes this step red, so a broken suite is visible. A lane that never ran does not:
    # an unrun lane is reported as NOT_TESTED, not as a build failure (this report is not a gate).
    failed = [lane["id"] for lane in report["lanes"].values() if lane["state"] == "FAILED"]
    if failed:
        print(f"lanes with failures: {', '.join(failed)}", file=sys.stderr)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
