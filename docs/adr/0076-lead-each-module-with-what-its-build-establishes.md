---
status: accepted
date: 2026-12-18
---

# Lead each module with what its build establishes

## Context

A module page said "Claims: verified" when a price claim fell from a proof to 200 samples (#1886).
The same line appeared beside an outcome that no example reached (#1884).
The rule table credited an arm to an example that reached it and failed (#1875), while `TRULIC3005` said the arm still needed passing evidence.
A reader had to inspect every declaration to learn what the build established and what it did not (#1047).

## Decision

Open each module page with a summary of the current build, after the rationale and before the first rule.
It gives the build verdict for this module, then examples, `forall` claims, outcomes, mutations and trust entries, each by result.
It replaces the claims line on the page. The index keeps the module badge.
The build verdict says that the build failed in this module only when the module holds an error or a claim that fails the build (#1949).
`build.rejectedClaims` names each such claim, its result and the rule that rejects it: `verify.failOn`, or the green baseline rule for a row that skips mutation analysis.
The claim keeps its own result, so a sampled claim stays sampled when `failOn` rejects it.

Count only the results that the build already recorded.
The summary adds no verdict and no combined score, so a missing kind of evidence stays visible beside the evidence that is present.
In `docs.json`, `summary` lists each example and each `forall` claim with its declaration and result. A count on the page is the length of a list.

Keep the evidence that reached an outcome apart from the evidence that meets its obligation.
A failed or unverified row reaches an outcome but meets no obligation. `failedBy` names the failed rows, so "reached and failed" stays distinct from "reached by no example".
Coverage reports keep the evidence that reached an outcome, because they report what ran.
Where a page cites a row as the evidence of an outcome, in a rule table or a state table, a row that did not pass shows its result.

Link each established count to the declarations that hold it, and each limiting result to its row or claim.
A failed, unverified, refused or unanswered example, every `forall` claim, and every outcome without passing evidence is a link.
Say what the summary cannot count: claims that did not run, evidence withheld as stale, and mutations not measured.

The summary shows labels, positions and counts, never an input or a witness.
Each value stays with the row that it links to, under the disclosure rules there (#1934, #1940).

## Alternatives

- One combined score. It hides which kind of evidence is missing.
- Counts only, with no lists in `docs.json`. A JSON reader would walk five declaration kinds to find each example, and the page would count with a second traversal.
- A failed row reclassified in the coverage evidence. It would change what a coverage report counts as run.
- A link to every passed example. On a large module the list pushes the first rule off the first screen (#1380).

## Consequences

The summary depends on one build. A comparison between builds (#1889) needs its own record.
`docs.json` of this repository grows by about a tenth, because each example appears in its declaration and in the summary.
Each row or claim that the summary links gains an anchor on the Markdown page.
