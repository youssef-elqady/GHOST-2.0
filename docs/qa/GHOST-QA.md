# GHOST-QA: one report over every suite

**بالعربي بإيجاز:** `ghost-qa.yml` بيجمع كل السويتات في تقرير واحد. الحالات الخمسة منفصلة دايمًا: ناجح، فاشل،
متخطّى، غير مُنفّذ، لم يُختبر. مفيش نسبة نجاح واحدة بتخفي حاجة، ومفيش خطوة بتفشّل البيلد. اللي اشتغل فعلاً هو
اللي بيتحسب، واللي ماشتغلش بيتكتب «لم يُختبر» وسببه. الأسئلة الاثناشر بتتجاوب من الدليل اللي في نفس الرحلة، ولو
مفيش دليل الإجابة `UNKNOWN` مش «تمام».

Team 6 of the owner's QA plan (6 Dec 2026): a unified pipeline over xUnit, Coverlet, SonarQube, Stryker, NBomber and
the UI tests, one aggregated report, faults deduplicated and linked to a component, and his twelve questions answered
with evidence — Passed / Failed / Skipped / Not Implemented / Not Tested kept apart, never one blended percentage, and
never a quality gate before it is proven to collect real results.

## How it is put together

```
.github/workflows/ghost-qa.yml      the pipeline: three fast suites run here, the rest are collected
scripts/qa/lanes.json               the lane map: what each lane is, where its results come from, which workflow runs it
scripts/qa/collect_lanes.py         asks GitHub for the heavy suites' results on this exact commit only
scripts/qa/ghost_qa.py              reads every format, normalises, dedupes, answers the twelve questions, writes the report
scripts/qa/merge_history.py         adds the previous run's headline to the new report
scripts/ci/coverage_summary.py      merges the Cobertura files line by line into one coverage figure
```

Two design decisions worth stating, because they are the difference between a report and a decoration:

**One commit, or nothing.** `collect_lanes.py` asks GitHub for the newest completed run of each heavy workflow whose
`head_sha` equals this run's commit. It never takes an older commit's result, because a green run on a different head
proves nothing about this one. A lane with no run on this commit is reported as Not Tested with that reason.

**The heavy suites are not copied, they are collected.** The SQL Server, browser and load suites each stand up their
own throwaway SQL Server container. Copying that into a second workflow would create two versions that drift and would
double the CI minutes for the same evidence. The report shows the run id and URL each lane's results came from, so
nothing is mixed silently.

## The lanes

| lane | runs where | what is read | state source |
| --- | --- | --- | --- |
| unit | `ghost-qa.yml` (this run) | TRX + Cobertura | xUnit results |
| oracle | `ghost-qa.yml` (this run) | TRX + Cobertura | xUnit results |
| vectors | `ghost-qa.yml` (this run) | TRX + Cobertura | xUnit results |
| sqlserver | `sqlserver-integration-tests.yml` | TRX + Cobertura | xUnit results |
| frontend | `frontend-tests-nongating.yml` | logs + the workflow's own step conclusions | step conclusions, and the `# fail` count from the test log |
| ui | `e2e-browser.yml` | Playwright JSON | per-spec status |
| stryker | `stryker-nongating.yml` | `mutation-report.json` | killed / survived mutants |
| load | `load-test.yml` | `load-report.json` | each consistency finding's own pass/fail |
| sonar | nowhere | — | **Not Implemented**, with the reason: no runnable SonarQube server |

A mutant is normalised into the same vocabulary as a test so one table can hold both: killed = passed, survived or
timed out = failed, no coverage or ignored = skipped. The lane is labelled as mutants so those numbers are never read as
test counts.

## The five states

- **Passed** — ran, and every result passed.
- **Failed** — ran, and at least one result failed. Every distinct failure becomes a finding.
- **Skipped** — ran, and every result was skipped. A green run with everything skipped is not verification, so it is
  never counted as passed.
- **Not Implemented** — the tool exists in the plan but cannot run here (SonarQube: no server, per the owner's decision
  against renting one or uploading the code).
- **Not Tested** — this run has no results for it, with the reason: the lane did not run, or its workflow run on this
  commit concluded without producing results.

There is no overall pass rate anywhere in the output, by construction. A run with 40 passes and 300 unrun tests is
reported as 40 passed and 300 not tested.

## The twelve questions

Each question names the lanes it needs. An answer is `PROVEN` only when every required lane ran and nothing failed,
`PARTIAL` when some ran and the rest are named, `FAILED` when something failed, and `UNKNOWN` when this run produced no
evidence at all. `UNKNOWN` means "this run cannot answer it", never "it is fine".

| # | question | required lanes |
| --- | --- | --- |
| 1 | Does every function work? | unit, oracle, sqlserver, ui |
| 2 | Is the money right? | oracle, sqlserver (money-named results in any lane) |
| 3 | Does stock match consumption? | sqlserver, oracle (stock/recipe-named results) |
| 4 | Is session billing right? | unit, oracle, sqlserver |
| 5 | Can permissions be bypassed? | unit, sqlserver |
| 6 | Are the admin capabilities complete? | unit, ui |
| 7 | Does dynamic data update live? | ui, unit |
| 8 | Are any pages missing? | `docs/qa/ui-inventory.json` + ui |
| 9 | Does the system recover from a crash? | unit, sqlserver |
| 10 | Any errors after a long run? | load |
| 11 | Are the tests strong enough? | stryker + merged coverage |
| 12 | Are any known issues still unfixed? | any `KnownDefect` result in any lane |

Question 8 uses the generated UI inventory: it counts screens with no covering spec and lists them, and it says so when
the inventory was generated on a different commit than the one being reported.

## Running it

```
# everything this commit has, no waiting
python3 scripts/qa/ghost_qa.py --self-test
python3 scripts/qa/collect_lanes.py --repo youssef-elqady/GHOST-2.0 --sha <sha> --out artifacts/qa
python3 scripts/qa/ghost_qa.py --artifacts artifacts/qa --out artifacts/qa-report \
    --commit <sha> --branch wip/v2-features --run-id <id> --run-url <url>
```

Locally, without GitHub, put each lane's files in `artifacts/qa/<lane>/` and run only the last command. That is how the
first real report in this change was produced: the unit, oracle and vectors lanes from real local runs, the other six
reported as Not Tested with the reason.

`--self-test` proves the properties that matter: the three test states are counted separately, a lane that produced
nothing is Not Tested, an unimplemented tool is Not Implemented, one failing test becomes exactly one finding, a
question is not answered `PROVEN` while a required lane is missing, and the report carries no blended pass rate.

## What is proven, and what is not

Proven here, by running it: the normaliser on real TRX and Cobertura output from 1647 real tests, the five-state
separation, the merged coverage figure, the twelve-question logic, the self-test, and the HTML report (rendered and
inspected).

Not proven yet, and stated as such in the report:

- `collect_lanes.py` has not run against the GitHub API: it needs a workflow run with a token. Its logic is written
  against the documented endpoints and it is `continue-on-error` only for the history line, never for the lanes.
- The `ui` lane needs the Playwright JSON report that `e2e-browser.yml` now also writes
  (`playwright-report/results-pass1.json` / `results-pass2.json`). That change adds a reporter and changes no test.
- `stryker` and `load` lanes are only as good as their artifacts; the mutation report path is
  `**/mutation-report.json` inside the uploaded `StrykerOutput`.
- SonarQube remains Not Implemented. SonarAnalyzer still runs inside every build; a full SonarQube analysis needs a
  server, which the owner ruled out.
