## Problem

A caller edit can remove coverage from an unchanged callee outcome.
The old diagnostic loses the former caller and row.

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
Stored labels remain advisory and never discharge an obligation.
Validate editor generations and snapshots before history admission.
Preserve closed owners during partial callbacks.
Keep CLI history in a separate disposable cache and quick fixes on the callee.

Integrate the pinned merged main with an ordinary merge.
Keep all reviewed caller and published numeric/CC behavior.
Fresh checks pass 48,218 E2E cases and 3,469 overlapping workflow cases.
Native helper and fallback controls pass.
The mixed coverage cohort measures 97.70% lines and 90.87% branches.
Retained runtime results keep their original execution attribution.
All 43 root inputs and complete mutation evidence remain unchanged.
Version metadata changes do not establish whole-binary identity.

The parent must review this integration before standalone publication on main.
Mandatory Copilot review and current-head CI remain pending.
The separate CLI repair remains active.
CP-I2 and F2 triggers remain unexplained.
Drive READY; wait for the parent's merge instruction.
