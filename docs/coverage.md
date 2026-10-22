# Source Coverage

Trulic measures coverage at the **`.trulic` source level**, from the
verification runtime's own execution records — not by instrumenting the
generated C#. `compile verify` can emit the result as Cobertura XML, the
interchange format existing .NET coverage pipelines already consume.

```bash
trulic compile verify --input ./domain --coverage ./coverage/trulic.xml
```

**A report over nothing reports 100%.** A Cobertura report with
`lines-valid="0"` carries `line-rate="1"`, which every coverage threshold reads
as passing. Two runs produce one: a tree with no `.trulic` file at all, which
`compile verify` refuses unless `--allow-empty` is passed, and a tree whose
declarations carry no verification, which is legal and runs. Read `lines-valid`
before the rate: zero means the report covers nothing, not that everything is
covered. The run says so itself — the verdict line and the `--logger` artifact
both carry `0 rows evaluated …` — so a green report and a silent console never
travel together.

## What is measured

- **Lines**: every executable line of a function body (statements, `check`
  clauses, match arms, table rows, if branches), with real hit counts — how
  many executed verify rows reached the line.
- **Decision outcomes**: match arms, table rows, and if branches carry
  `branch="true"` lines with `condition-coverage` (outcomes taken / possible).
  The mapping is taken from the emitter's own branch instrumentation (#42),
  so reported ids can never drift from what the runtime recorded, and ids
  are unique across the whole compiled project, so a helper function called
  inside a verify never misattributes outcomes to its caller.
- A row counts as *executed* when a `verify` entry ran (`Verified` or
  `Failed`). `verify … forall` blocks are proven symbolically, or sampled
  outside the instrumented path when Z3 refuses, so they do not contribute —
  coverage tells you what your **worked examples** exercise.

Known limits: `&&`/`||` short-circuits are not separately instrumented (the
enclosing decision's outcome is what gets recorded), and match guards carry
no outcome of their own — a guard's true/false is visible only through which
arm was taken. If-expressions **are** instrumented, same as the statement
form. Transitions and projections are not yet reported.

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
