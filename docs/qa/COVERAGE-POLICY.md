# Coverage: what is measured, what it is now, and the threshold proposal

**بالعربي بإيجاز:** التغطية بتتجمع دلوقتي من كل السويتات بنفس الإعداد، والرقم الحقيقي المقاس على الكوميت
`84d72ff` هو **70.47% سطور و60.69% فروع** (من غير سويت SQL Server لأنها محتاجة سيرفر). التقرير ده مش بيفشّل
البيلد، زي قرارك يوم 7 ديسمبر. فيه تحت اقتراح بحد أدنى لكل أسمبلي مع الأرقام اللي وراه، ومفتاح واحد
(`--enforce`) بيحوّله من تقرير لبوابة **لما توافق إنت**. مفيش اختبار اتضعّف ومفيش رقم اتظبط عشان يوصل للحد.

Owner's decision this respects, 7 Dec 2026: *reporting baseline only, no minimum that fails a build yet.*

## What is measured now

| Piece | Where it lives | State |
| --- | --- | --- |
| Collector in every test project | `coverlet.collector` 6.0.4 in `GHOST.Tests`, `GHOST.Oracle.Tests`, `GHOST.SqlServer.Tests`, `GHOST.Vectors` | complete (Vectors was the last one missing, added 15 Dec 2026) |
| One coverage configuration | `backend/tests/coverlet.runsettings` | one file for all four suites; it used to sit inside the oracle project, so three suites had no agreed filter |
| Unit suite coverage | `coverage-baseline.yml`, `sqlserver-integration-tests.yml`, `ghost-qa.yml` | collected, reporting only |
| Business-rules oracle coverage | `coverage-baseline.yml`, `oracle-tests.yml`, `ghost-qa.yml` | collected, reporting only |
| Golden vectors coverage | `coverage-baseline.yml` (new `vectors` job), `ghost-qa.yml` | collected, reporting only |
| SQL Server suite coverage | `sqlserver-integration-tests.yml` (new steps), `coverage-baseline.yml` | collected, reporting only |
| One merged figure | `scripts/ci/coverage_summary.py` + the `merge` job in `coverage-baseline.yml` | merged line by line: a line any suite covers counts as covered |
| Minimum that fails a build | nowhere | **none**, deliberately |

What is excluded, and why: EF migrations, generated code and the test assemblies themselves
(`backend/tests/coverlet.runsettings`). Migrations are thousands of generated lines that would hide the number that
matters; counting a test project's own helpers inflates it.

## The measured baseline

Real run, 15 Dec 2026, commit `84d72ff`, .NET SDK 10.0.405, Linux x64, three database-free suites
(unit 1413 tests, oracle 173, vectors 61, all passing, none skipped):

| assembly | line | branch |
| --- | --- | --- |
| GHOST.Domain | 88.11% (2163/2455) | 80.95% (1309/1617) |
| GHOST.Application | 74.89% (3483/4651) | 69.82% (1897/2717) |
| GHOST.Infrastructure | 68.82% (2935/4265) | 36.87% (334/906) |
| GHOST.API | 51.33% (1523/2967) | 37.54% (583/1553) |
| **total** | **70.47%** (10104/14338) | **60.69%** (4123/6793) |

The SQL Server suite is not in these numbers: it needs a SQL Server instance, which this machine does not have. It runs
in CI and its coverage is collected there, so the CI figure will be the same or higher. Treat this table as a floor.

Recorded in `docs/qa/coverage-baseline.json`, which every coverage step compares against in report-only mode.

## The proposal, with the numbers behind it

The point of a floor is not to be met. It is to stop a change that quietly removes coverage, and to stop coverage being
moved from one assembly to another while the total stays flat.

1. **Per-assembly floors, one point under the measured baseline.** A single total floor lets a drop in `GHOST.Domain`
   hide behind new tests in `GHOST.Application`; per-assembly floors do not.

   | assembly | measured line | proposed line floor | measured branch | proposed branch floor |
   | --- | --- | --- | --- | --- |
   | GHOST.Domain | 88.11% | 87.00% | 80.95% | 80.00% |
   | GHOST.Application | 74.89% | 73.00% | 69.82% | 68.00% |
   | GHOST.Infrastructure | 68.82% | 67.00% | 36.87% | 35.00% |
   | GHOST.API | 51.33% | 50.00% | 37.54% | 36.00% |
   | total | 70.47% | 69.00% | 60.69% | 59.00% |

2. **Ratchet, never lower.** A floor is raised when the measured number beats it by two points or more, and never
   lowered. Lowering one is a decision for the owner, written in this file with the reason.

3. **A suite that did not run is a missing lane, not a regression.** If the SQL Server job did not run, the merged
   number is lower for a reason that is not a code change. The report says which suites produced the number; a gate
   would have to be evaluated only on runs where all four reported. `coverage_summary.py --enforce` therefore expects
   the full set, and `ghost-qa.yml` records per-lane coverage so the reader can see which suite was missing.

4. **The branch numbers are the honest weak spot.** `GHOST.Infrastructure` at 36.87% branch and `GHOST.API` at 37.54%
   are low because much of that code is provider plumbing and controller wiring that the unit suite reaches only
   through the in-memory provider. Raising those two is worth more than raising the total by testing more of the domain,
   which is already at 88%. A branch floor is set at the measured number, not at an aspiration.

5. **Coverage is not the goal.** The owner's instruction on 6 Dec 2026 was to focus on critical rules, not on 100%.
   The mutation score (`stryker-nongating.yml`) and the business-rules oracle answer "would the tests notice a wrong
   line"; coverage only answers "was the line executed". Neither one alone declares the system correct.

## Switching it on, when the owner says so

Nothing in the repository enforces a floor today. Turning one on is one flag in two workflows:

```yaml
python3 scripts/ci/coverage_summary.py --reports '...' --baseline docs/qa/coverage-baseline.json --enforce
```

`--enforce` makes the step exit non-zero when a per-assembly floor in `coverage-baseline.json` is missed, or when the
total falls more than `--tolerance` (default 0.5 points) below the baseline. Until then the same command prints the
same comparison into the run summary and never fails anything.

## What is not proven

- The SQL Server suite's own coverage number has not been measured here: no SQL Server instance was available. The
  collection is wired into `sqlserver-integration-tests.yml`; the first CI run of that workflow produces it.
- The `merge` job and the new `vectors` job in `coverage-baseline.yml` have not been run on GitHub yet: the workflow
  change is committed but a run is needed to prove it end to end. Their steps are the same ones the existing jobs
  already use, with the same runsettings file.
- No test, expected result or assertion was changed to produce any number in this document.
