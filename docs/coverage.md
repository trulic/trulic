# Source Coverage

Trulic measures coverage at the **`.trulic` source level**, from the
verification runtime's own execution records — not by instrumenting the
generated C#. `trulic compile` can write the result as Cobertura XML, the
interchange format existing .NET coverage pipelines already consume.

```bash
trulic compile --report cobertura=coverage/trulic.xml
```

**A report over nothing reports 100%.** A Cobertura report with
`lines-valid="0"` carries `line-rate="1"`, which every coverage threshold reads
as passing. A tree whose declarations carry no verification produces one: that
is legal and runs. (A tree with no `.trulic` file at all is the config error
`TRULIC4014` and writes no coverage report.) Read `lines-valid`
before the rate: zero means the report covers nothing, not that everything is
covered. The build says so itself — the verdict line and a JUnit or TRX report
both carry `0 rows evaluated …` — so a green report and a silent console never
travel together.

## What is measured

- **Lines**: every executable line of a function body (statements, `check`
  clauses, match arms, table rows, if branches), with real hit counts: how
  many executed verify rows reached the line
  (`TrulicCoverageTests.PartiallyVerifiedMatch_ReportsExactlyTheTakenArm`). A
  `check` line counts every executed row, and a row its `check` rejected does
  not count on the body's lines
  (`TrulicCoverageTests.CheckRejectionRow_DoesNotCreditBodyLines`).
- **Decision outcomes**: each side of an `if` statement or if-expression, each
  match arm and each table row is an outcome of its decision. The decision's
  own line carries `branch="true"` and `condition-coverage` (outcomes taken /
  possible) (`TrulicCoverageTests.PartiallyVerifiedMatch_ReportsExactlyTheTakenArm`,
  `TrulicCoverageTests.IfExpression_WithOneOutcome_ReportsHalfConditionCoverage`,
  `TrulicCoverageTests.IfAndTable_ReportPerOutcomeCoverage`). A match guard is
  a decision of its own (#403): each `&&`/`||` leaf of the guard reports a
  false/true pair, gated on the decisions that reach the match, not on the arm
  (`TrulicCoverageTests.GuardedArm_ReportsGuardOutcomeCoverage_GatedOnTheEnclosingChain`).
- The mapping comes from the emitter's own branch instrumentation (#42), so
  reported ids cannot drift from what the runtime recorded. Ids are unique
  across the whole compiled project, so a helper called inside a verify row
  never credits its outcomes to the caller
  (`TrulicCoverageTests.InstrumentedCallee_DoesNotAliasCallerBranches`).
- A row counts as *executed* when a `verify` entry ran, `Verified` or
  `Failed` (`TrulicCoverageTests.FailedRow_CountsAsExecuted`).

## What a proof covers

Nothing, today. A `verify … forall` claim is proven by Z3, or sampled outside
the instrumented path when Z3 refuses, so it credits no line and no outcome:
coverage tells you what your **worked examples** exercise. An outcome stated
only by a `forall` claim reads as unhit
(`TrulicCoverageTests.ProvenForallClaim_CreditsNoLine`). #1276 changes this.

## What is outside the report

- `&&`/`||` leaves of an `if` condition: only the `if`'s two outcomes are
  recorded (#1279).
- Transitions (commands and facts) and alias `check` clauses: their rows
  run, but they have no line in the report (#1277).
- Cyclomatic complexity: the root, each package and each class carry
  `complexity="0"`
  (`TrulicCoverageTests.CoberturaReport_PinsTheWholeDocument`, #1282).

## Feeding an existing coverage pipeline

The report merges with ordinary .NET coverage artifacts:

```bash
reportgenerator -reports:"coverage/*.xml" -targetdir:coverage-merged -reporttypes:Cobertura
```

The merged report is `coverage-merged/Cobertura.xml`, and its `<coverage>`
element carries the totals a gate reads: `line-rate`, `branch-rate`,
`lines-covered`, `lines-valid`, `branches-covered` and `branches-valid`.

Codecov, Coveralls, GitLab, and Azure DevOps ingest the file as-is; the
`.trulic` files appear next to your C# sources in the merged report. This
repository's own CI does exactly this: the dogfooded
`VerificationPolicy.trulic` and `CliPolicy.trulic` coverage merges into the
same gate that checks the C# suites (`.github/workflows/dotnet-tests.yml`).

### Do not merge with `dotnet-coverage merge`

`dotnet-coverage merge` gives a different branch total for the same reports.
It unions conflicting per-line `<conditions>` sets in an order it does not
fix, so the count of condition records moves between runs and the branch
population moves with it. The line total holds, so the non-determinism is
visible only in the branch figure. [#925](https://github.com/trulic/trulic/issues/925)
records the measurement: repeated merges of one set of reports, and a commit
this repository's CI failed and then passed on a re-run.

The upstream issue
[microsoft/codecoverage#104](https://github.com/microsoft/codecoverage/issues/104)
is open: the Cobertura writer omits the condition records for a line whose
branches are all covered, so two reports of one line disagree about whether it
carries any. 18.11.0, the latest release, still does this. Merging through the
native `.coverage` format is not a way round it: that format carries no branch
data, so the branch gate would pass at `branch-rate="1"` on any code.

ReportGenerator keeps every condition record instead of merging the
conflicting sets away, so both populations are larger and both rates are lower
for the same code. **No coverage figure from one tool compares with a figure
from the other, for branches or for lines.** The `test` job of
`.github/workflows/dotnet-tests.yml` carries the measurement each threshold
comes from, beside the threshold, and
`WorkflowCoverageMergeTests.EveryThreshold_RecordsTheDerivationItComesFrom`
holds the two together. The job pins the ReportGenerator version, merges
twice, and fails when the two answers differ or when either is incomplete.

## Generated C# is excluded from IL coverage

Every type the Trulic compiler emits carries
`[ExcludeFromCodeCoverage]`, so dotnet-coverage / coverlet / VS coverage
leave generated code out of your line/branch denominators. Boundary
parsers, verification manifests, and facade overloads your host never calls
would otherwise silently sink an adopter's coverage gate — the logic's
coverage is measured where it is written, in the `.trulic` source, by the
verification obligations and this report.
