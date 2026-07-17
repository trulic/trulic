# Source Coverage

Trulic measures coverage at the **`.trulic` source level**, from the
verification runtime's own execution records — not by instrumenting the
generated C#. `compile verify` can emit the result as Cobertura XML, the
interchange format existing .NET coverage pipelines already consume.

```bash
trulic compile verify --input ./domain --coverage ./coverage/trulic.xml
```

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
  `Failed`). `proof` blocks are discharged symbolically and `conjecture`
  blocks are sampled outside the instrumented path, so neither contributes —
  coverage tells you what your **worked examples** exercise.

Known limits: `&&`/`||` short-circuits are not separately instrumented (the
enclosing decision's outcome is what gets recorded), and match guards carry
no outcome of their own — a guard's true/false is visible only through which
arm was taken. If-expressions **are** instrumented, same as the statement
form. Transitions and projections are not yet reported.

## Feeding an existing coverage pipeline

The report merges with ordinary .NET coverage artifacts:

```bash
dotnet-coverage merge coverage/*.xml -f cobertura -o coverage/merged.xml
# or: reportgenerator -reports:"coverage/*.xml" -targetdir:coverage-report
```

Codecov, Coveralls, GitLab, and Azure DevOps ingest the file as-is; the
`.trulic` files appear next to your C# sources in the merged report. This
repository's own CI does exactly this: the dogfooded
`VerificationPolicy.trulic` and `CliPolicy.trulic` coverage merges into the
same gate that checks the C# suites (`.github/workflows/dotnet-tests.yml`).

## Generated C# is excluded from IL coverage

Every type the Trulic compiler emits carries
`[ExcludeFromCodeCoverage]`, so dotnet-coverage / coverlet / VS coverage
leave generated code out of your line/branch denominators. Boundary
parsers, verification manifests, and facade overloads your host never calls
would otherwise silently sink an adopter's coverage gate — the logic's
coverage is measured where it is written, in the `.trulic` source, by the
verification obligations and this report.
