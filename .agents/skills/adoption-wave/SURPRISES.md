# Surprises

The branch of [`adoption-wave`](SKILL.md) that runs whenever the toolchain does something unexpected: shrink, measure, check prior art, look outside and put a language change before the panel, then file or fix. Filing policy — fix over file, issue types, probe capture — is `AGENTS.md`; this is how an adopter's surprise becomes something worth acting on.

A surprise is worth more than the rule the wave was porting. An adopter meets constructs in combinations the corpus never held, which is exactly the material the corpus cannot generate for itself.

Trulic is early, so a surprise is as likely to be an unsettled design as a defect, and the two want different write-ups. Neither is a reason to soften the finding.

## Shrink first

**Shrink** the surprise to the smallest program that still shows it, before writing a word about it. A claim made from the full module is usually wrong about *what* is broken. Two that were, both from real waves:

- "list literals of this element type fail in verify rows" — shrinking showed literals were fine everywhere except in one enclosing construct, and the failure had nothing to do with the element type at all.
- "the proof tier cannot handle this function" — shrinking to a single added `else` showed the encoder was fine and the statement shape was the whole problem.

Shrinking is scout work: many compile-run iterations, a paragraph of result.

Vary one axis at a time and print a table. The boundary is the finding — a sweep across element types and literal shapes turns "it broke" into "empty fails everywhere, populated fails only when the element needs coercion", which names the fix.

## Measure the scale

A count is what makes an issue land. Reach for the number that says how much of a real codebase the surprise touches:

- 28 guard-clause `if`s across 30 functions in 7 of 7 modules — a tier gated behind rewriting everything.
- 16 of 19 intrinsics appearing zero times in the shipped examples.
- 11 of 30 functions rounding, so both universal-claim tiers were closed to the money rules.
- 95 diagnostics across 2 files where all 95 wanted the same remedy and none wanted the one the message named first.

Scout the count. Then state it as a fraction of the whole, because the denominator is what turns a defect into a priority.

## Check prior art

Search before drafting **anything** — an instance, a grouping, a tracking issue. Five failure modes, all cheap to avoid and expensive to hit:

- **The issue already exists**, possibly closed, and possibly better argued than the draft. Comment on it with the new instances and the measurement instead.
- **The issue exists and is unfindable.** Search the committed probe corpus by issue number as well as the tracker, and search by the *symptom* — a compiler error code, the emitted fragment — not only by your words for the cause. A filed issue that cites its own evidence under a mistyped path has been re-filed by three separate people who each searched and found nothing. When you file, check that every path you cite resolves; that is what makes the next person's search work.
- **The organising work already exists.** Before filing a cause-grouping, read the parents the instances already carry — one `gh api graphql` call for `issue(number:N){parent{number title}}` across the whole set answers it. A repo that groups by cause has done it before; four grouping issues were once filed against eight that already existed, and two had to be retracted.
- **The fix is already in flight.** Before you fix, search open PRs, unmerged branches and other active agent sessions for a change to the same code. A duplicate fix costs more than a duplicate issue, and two fixes to one cause collide at merge. When one exists, test it on your reproducer and report the result there.
- **The failure pre-dates the change.** Set the local change aside in a temporary commit and re-run before attributing a red test to it. Do not use a bare `git stash`: the stash is shared by every worktree and session. A failure reproducing on a clean tree belongs in the report as pre-existing, with the evidence that it is — and then it wants filing on its own, because "pre-existing and unrelated" is how a red suite survives for months.

Scout all five.

## Look outside before a language change

A **language change** alters what an author writes or what it means: syntax, semantics, or what a diagnostic promises. A design surprise — a defensible but unexplained behaviour, a construct that loses to the alternative — usually leads to one. Lifting a limit is one only when the lift changes what the language means. A missing case in the implementation is not a language change: it needs the tracker and a fix, nothing more.

Before a language change, look for outside prior art: how other specification languages, verifiers and rule engines treat the same shape, and why.

Use the [`research`](../research/SKILL.md) skill for it. It works from primary sources — language specifications, reference manuals, papers, the source of the tool — and writes a cited note into this repository. Search in the shrunk, renamed terms of the reproducer. A web query is an outside request too, so it carries no host names or code.

Outside prior art is evidence, not a verdict. Another language's choice tells you the trade-off it made, not that Trulic must make the same one.

## Put a language change before the panel

Before you make a language change, or file a `Decision` issue, run the [`review-with-personas`](../review-with-personas/SKILL.md) skill on the shrunk reproducer, the outside prior art and the proposed remedy. The personas argue the trade-offs a single author misses — composition with the grammar, the domain model, what the verifier can still prove. A split panel is a result: write what it split on into the issue.

Skip the panel when the fix changes no meaning. A missing case in an interpreter needs a fix, not a design review.

## Then file, or fix

`AGENTS.md` sets the policy: fix what the change breaks and what the request covers, and file what `main` already has. In a wave, the Trulic gap that blocks the port is the request. What the adoption adds is that a fix must be **proven on the case that motivated it** — remove the workaround the wave invented, and show the port green without it. A fix nobody removed a workaround for is untested against the thing it was for.

When you find a duplicate late, close the newer one *carrying its extras over*: the provenance, any line reference it pins down, any documentation half it names. A duplicate usually knows something the original does not, and closing it plainly throws that away.

When the change lands in the toolchain, record it in the findings file under "Toolchain changes made here": the cause, the change, why it is additive if it is, and a before/after table of every suite it could touch.

## What makes an issue land

- **Lead with the measurement**, not the opinion. The numbers are the hard part; the recommendation is not.
- **Date the measurement** and name the revision it was taken at. Trulic moves; an undated claim is unusable within a few pulls and actively misleading after that.
- **Say where the argument is weak.** A finding that names its own weakest point survives contact — that a third of a line-count gap was the author's own choice, that a rule was inert in this codebase, that the conclusion rests on one conversion.
- **Reproduce standalone.** A reader must be able to paste it.
- **Rename the domain.** The reproducer, the measurement and the prose carry no host module, type name, figure or file path. A count states the shape ("11 of 30 functions round"), not the host's names for them.
- **Name what the fix would unblock**, in the adopter's terms: how many rules, which tier, what claim becomes expressible.
- **Separate defect from design.** A missing case in an interpreter and a construct that loses to the general-purpose alternative are different issues with different remedies. Filing them together buries both.
- **Keep compatibility out of the recommendation.** "This would break existing code" is a line in the cost estimate, not a reason to recommend the lesser shape.

## The kinds of surprise worth chasing

Roughly in order of how much they have been worth:

| Kind | Example |
| --- | --- |
| Analyses clean, fails at emit | A raw compiler error against generated code the author never wrote. Check the tracker before filing, and say which mechanism it shares. |
| The host's build rejects generated code | A warning under warnings-as-errors, or an analyzer that does not skip generated files. Name the analyzer and its rule id; every adopter with the same rule set meets it. |
| A tool's advice cannot be followed | "Add a verify row" for a construct that cannot carry one. |
| The documented escape hatch is closed | The fallback the reference names for a refused claim turns out to refuse the same thing. |
| A remedy that silently changes meaning | A diagnostic offering two fixes where the cheaper one quietly drops a guarantee, and nothing downstream reports the loss. |
| Silent corruption | A formatter that relocates comments into unrelated code. |
| The language pushes you into a shape another part refuses | A diagnostic demands a guard clause; another tier cannot read one. |
| A construct that loses to the alternative it exists to replace | Measured on lines, readability, generated docs, and what it catches. |
| Never used after N waves | Ask why. Prominence in the docs is not the answer — the first declaration in the tour went unused for eight waves. |
