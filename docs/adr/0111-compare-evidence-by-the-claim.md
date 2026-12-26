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
- **Doubt fails.** A claim keeps its text when its inputs change below it. A constant in the check of an alias, a `reject` in a called function and a named example can all move them. The command follows each use, and reports the claim as unmatched when it cannot tell the direction. A tool that guessed would hide the loss that it exists to find.
- **A new expectation passes when the rule changed.** The author wrote the new result in the claim, and the diff of the source shows it. With the same rule, a new expectation says something else about the same result, so it is unmatched. So is a new expectation that fixes less of the result, such as `> 0` for `== 12`.
- **The docs carry a digest of the code of each declaration.** By default the docs leave out a body of several statements, and a setting can show it. The digest covers a declaration and all that it uses, so the command sees a change to a rule that no page shows. A Logic Hash cannot do this, because its value can change with each release.
- **Agreement on samples decided no mutation.** Trulic 0.4 counted it as equivalence. The comparison reads those files and gives that credit no weight.

## Alternatives

A comparison inside `trulic compile` needs the earlier evidence on each machine, and a build then depends on more than its sources.
A warning on each sampled claim is noise for the rules that Z3 never could prove.
A match by name reports a loss for each renamed law, and it misses a law that changed under the same name.

## Limits

The docs hide protected rules, so the command only counts their claims. Code with a protected value has no digest, because a reader could try values against it.
A file of Trulic 0.4 has no digests. The command names the rules that such a file leaves out.
A new name for a parameter changes the digest of a rule, so a law whose condition calls the rule is unmatched.
A law that is written in another way, such as with its sides swapped, is unmatched.
Reopen this decision if authors accept many unmatched claims by hand.
