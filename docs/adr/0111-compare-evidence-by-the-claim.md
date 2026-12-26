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
- **Doubt fails.** A claim keeps its text when its inputs change below it. A constant in the check of an alias, a `reject` in a called function and a named example can all move them. The command reports the claim as unmatched when it cannot tell the direction. A tool that guessed would hide the loss that it exists to find.
- **A new expectation passes when the rule changed.** The author wrote the new result in the claim, and the diff of the source shows it. With the same rule, a new expectation says something else about the same result, so it is unmatched. So is a new expectation that fixes less of the result, such as `> 0` for `== 12`.
- **The build states what each name means.** Two builds can use one word for two declarations, for example after a change of an import. `docs.json` gives what each claim uses, and what the code of each declaration uses, with the names that the compiler resolved. The command follows them from a claim to the code that changed. It does not read names in the text.
- **Each declaration has a digest of its own code.** By default the docs leave out a body of several statements, and they have no page for a referenced project. The digest shows a change to both. It covers one declaration, so the report names the one that changed. A Logic Hash cannot do this, because its value can change with each release.
- **One entry for one cause.** Where both files show a type, the command says once that the type accepts other values, and names the laws about it. A type of a value that an example writes out does not count, because the example states the value. A law passes each value of a binding through the types of its inputs, so each of them limits it.
- **Agreement on samples decided no mutation.** Trulic 0.4 counted it as equivalence. The comparison reads those files and gives that credit no weight.

## Alternatives

A comparison inside `trulic compile` needs the earlier evidence on each machine, and a build then depends on more than its sources.
A warning on each sampled claim is noise for the rules that Z3 never could prove.
A match by name reports a loss for each renamed law, and it misses a law that changed under the same name.

## Limits

The docs hide protected rules, so the command only counts their claims. Code with a protected value has no digest, because a reader could try values against it.
The command then compares what the two pages show of the declaration. A protected value can change below a public law. The files then agree, and the command names the declaration in a note.
A file of Trulic 0.4 does not say what its claims use. The command compares their text, and reports one unmatched entry with the advice to compile the old source again.
A new name for a parameter changes the digest of a rule, so a law whose condition calls the rule is unmatched.
A law that is written in another way, such as with its sides swapped, is unmatched.
Reopen this decision if authors accept many unmatched claims by hand.
