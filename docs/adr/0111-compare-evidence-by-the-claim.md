---
status: accepted
date: 2026-12-26
---

# ADR-0111. Compare the evidence of two builds by what each claim says

A build passes when each rule has enough evidence. It does not say that a rule had more before.
In [#1886](https://github.com/trulic/trulic/issues/1886) a threshold moved to an imported function. Both builds passed, and a law about the price went from a proof to 200 samples.

`trulic compare OLD NEW` reads the `docs.json` of two builds. It reports lost evidence, changed behavior and claims that it cannot match, and it fails on the first and the last.

- **Two files, no history.** The author decides which build was accepted, and keeps its `docs.json`. `trulic compile` stays independent of Git, so it gives the same docs in each checkout.
- **Match by content.** An example matches an example with the same inputs, and a law matches a law with the same assertion. A label and a position are only display text, because an edit can reuse them for another claim.
- **Doubt fails.** When the conditions of a law changed both ways, or a rule that they call changed, the two domains have no known relation. The report shows both claims and says so. A tool that guessed would hide the loss that it exists to find.
- **A new expectation passes.** The author wrote it in an example, and the diff of the source shows it.
- **Agreement on samples decided no mutation.** Trulic 0.4 counted it as equivalence. The comparison reads those files and gives that credit no weight.

## Alternatives

A comparison inside `trulic compile` needs the earlier evidence on each machine, and a build then depends on more than its sources.
A warning on each sampled claim is noise for the rules that Z3 never could prove.
A match by name reports a loss for each renamed law, and it misses a law that changed under the same name.

## Limits

The docs hide protected rules, so the command only counts their claims.
A law that is written in another way, such as with its sides swapped, is unmatched.
Reopen this decision if authors accept many unmatched claims by hand.
