---
status: accepted
date: 2026-12-25
---

# ADR-0108. Name the rules with the weakest evidence first

The guide gave one total of unresolved questions (#2083). Most of them had checked hundreds of inputs.
A few had checked none, and an author had to open each page to find them.

Put one list on the front page of the guide and in `docs.json`. Give each rule one row with its worst cause and one next step.
Order the rows by what an author can lose.
A check that never ran comes first, because nothing else tells the author.
A surviving change comes next. The search that stopped at its budget comes last.
A search that a larger budget cannot extend is not on the list, because no step helps.
A proof or a full search takes a rule off the list, and so does a confirmed failure, because the build already reports it.
A surviving change puts the rule back, because the proof did not notice it.

We rejected a score for each rule. A number hides its cause and invites a threshold.
We rejected the full list on the front page. Most rules without a proof have the last cause, and their rows would hide the first ones.
`docs.json` holds every row.

`trulic compile` names only the rules that nothing checked.
A surviving change already has a diagnostic, and a search that stops at its budget is the normal case.

The list describes one build. The guide does not say whether the evidence grew or shrank, because each build
[repeats its searches](0098-exploration-budget.md) without a memory of earlier inputs.
A [protected rule](0094-guide-disclosure.md) adds to a count only, and the terminal leaves it out. Its name beside a cause could show where it is weak.
