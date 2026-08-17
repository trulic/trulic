# Surprises

The branch of [`adoption-wave`](SKILL.md) that runs whenever the toolchain does something unexpected. Filing policy — fix over file, issue types, probe capture — is `AGENTS.md`; this is how an adopter's surprise becomes something worth acting on.

A surprise is worth more than the rule the wave was porting. An adopter meets constructs in combinations the corpus never held, which is exactly the material the corpus cannot generate for itself.

## Shrink first

**Shrink** the surprise to the smallest program that still shows it, before writing a word about it. A claim made from the full module is usually wrong about *what* is broken:

- "`List<DateTime>` literals fail in verify rows" — shrinking showed literals are fine everywhere except inside a `with { }`, and the failure was not date-specific at all.
- "the proof tier cannot handle this function" — shrinking to one `else` showed the encoder was fine and the statement shape was the whole problem.

Shrinking is scout work: many compile-run iterations, a paragraph of result.

Vary one axis at a time and print a table. The boundary is the finding — a sweep across element types and literal shapes turns "it broke" into "empty fails everywhere, populated fails only when the element needs coercion", which names the fix.

## Measure the scale

A count is what makes an issue land. Reach for the number that says how much of a real codebase the surprise touches:

- 28 guard-clause `if`s across 30 functions in 7 of 7 modules — the proof tier is gated behind rewriting everything.
- 16 of 19 intrinsics appear zero times in `examples/`.
- 11 of 30 functions round, so both universal-claim tiers are closed to the money rules.

Scout the count. Then state it as a fraction of the whole, because the denominator is what turns a defect into a priority.

## Check prior art

Search the tracker before drafting **anything** — an instance, a grouping, a tracking issue. Three failure modes, all cheap to avoid and expensive to hit:

- **The issue already exists**, possibly closed, and possibly better argued than the draft. Comment on it with the new instances and the measurement instead.
- **The organising work already exists.** Before filing a cause-grouping, read the parents the instances already carry — `gh api graphql` for `issue(number:N){parent{number title}}` across the whole set answers it in one call. A repo that groups by cause has done it before; four grouping issues were filed here against eight that already existed, and two had to be retracted.
- **The failure pre-dates the change.** Stash the local change and re-run before attributing a red test to it. A failure reproducing on a clean tree belongs in the report as pre-existing, with the evidence that it is.

Scout all three.

## Then file, or fix

`AGENTS.md` sets the policy: fix what you find, file as the last resort. What the adoption adds is that a fix must be **proven on the case that motivated it** — remove the workaround the wave invented, and show the port green without it. A fix nobody removed a workaround for is untested against the thing it was for.

When the change lands in the toolchain, record it in the findings file under "Toolchain changes made here": the cause, the change, why it is additive if it is, and a before/after table of every suite it could touch.

## What makes an issue land

- **Lead with the measurement**, not the opinion. The numbers are the hard part; the recommendation is not.
- **Say where the argument is weak.** A finding that names its own weakest point survives contact — that a third of a line-count gap was the author's own choice, that a rule was inert in this codebase, that the conclusion rests on one conversion.
- **Reproduce standalone.** A reader must be able to paste it.
- **Name what the fix would unblock**, in the adopter's terms: how many rules, which tier, what claim becomes expressible.
- **Separate defect from design.** A missing case in an interpreter and a construct that loses to the general-purpose alternative are different issues with different remedies. Filing them together buries both.

## The kinds of surprise worth chasing

Roughly in order of how much they have been worth:

| Kind | Example |
| --- | --- |
| Analyses clean, fails at emit | A raw `CS####` against generated code the author never wrote. The largest open class by far — check the tracker before filing, and say which mechanism it shares. |
| A tool's advice cannot be followed | `add a verify row` for a construct that cannot carry one. |
| The documented escape hatch is closed | "Downgrade to a conjecture" — which cannot evaluate the operator that forced the downgrade. |
| Silent corruption | A formatter that relocates comments into unrelated code. |
| The language pushes you into a shape another part refuses | A diagnostic demands a guard clause; the proof encoder cannot read one. |
| A construct that loses to the alternative it exists to replace | Measured on lines, readability, generated docs, and what it catches. |
| Never used after N waves | Ask why. Prominence in the docs is not the answer — the first declaration in the tour went unused for eight waves. |
