## Problem

After a caller-only edit, TRULIC3005 reports an uncovered callee outcome and loses the former caller and row.

Diagnostic excerpt before the change:

```text
Clamp: then branch of `if (n < 0)` (line 5) is reached by no verify row.
```

## Solution

Keep safe former caller labels for each unchanged callee outcome.

Diagnostic excerpt after the same edit:

```text
Clamp: then branch of `if (n < 0)` (line 5) is reached by no verify row. Previously reached through Gate.App.Price: Price "price" row at 4:19.
```

Current verified rows alone supply coverage credit.
Historical labels remain advisory.
Store CLI labels in a separate versioned cache file.
Admit editor labels only after lifecycle generation and snapshot validation.
Partial callbacks preserve closed owners; complete closures permit pruning.
Keep quick fixes on the callee.
Discard stale or malformed history without a change to the generic diagnostic.

Independent source reviews approve the caller implementation, dependency integrations, and bounded correction.
The native gate uses the final immutable source input.
Earlier failures retain their source attribution.
CP-I2 and F2 triggers remain unexplained; fresh gate results do not prove their causes.
The separate CLI parser defect remains under independent repair.
Parent publication, mandatory Copilot review, and current-head CI remain pending.
Drive READY; never merge.

Native Windows checks pass 66,703 cases, with no failures or skips.
Five fresh collectors produce 97.70% line coverage and 90.87% branch coverage.
Extension checks pass 463 assertions.
Benchmark smoke covers 39 classes and 182 methods.
Package and guarded cold/warm root checks pass.
The generated advisory cache needs an ignore rule before readiness.
The proposed patch remains separate from the frozen execution input.
