# Porting a rule

The port step of [`adoption-wave`](SKILL.md): moving one rule out of the host and into a `.trulic` module without changing what the system does.

Everything here is a modelling move, not a capability claim. Trulic is early and its surfaces move — where a construct below is refused, check whether that is still true before designing around it, and prefer the shape you actually want over the one that happens to compile today.

## Account for the rule

Before the port, identify the host revision, the rule's callers and the source of each promised outcome. Exercise the original public entry point. Include boundary inputs, stored values and paths that bypass the usual caller.

When Trulic refuses a rule, capture the exact diagnostic and any counterexample before you edit. Check whether the input can reach the original rule. A failed proof alone establishes neither a reachable bug nor the intended policy. Classify each finding separately, even when several concern the same rule.

| Evidence | Action |
| --- | --- |
| The original host violates a documented requirement or test on a reachable input. | Record a host defect (`SA-n`). Keep the correction out of the port. If you have authority to fix it, use a separate change with a regression test that fails first. Repeat the comparison against the corrected host. |
| A caller, schema or existing rule guarantees a fact. | Cite the guarantee and its scope. Express it as a type, `check` or explicit branch. Verify both sides and show how other callers and stored records behave. |
| The policy omits a case, or sources disagree. | Record the gap and propose a precise check, rejection or result. State which inputs change. Preserve observable behaviour where possible. If the port needs a new policy, mark that rule blocked and ask the decision owner. Continue independent work. |
| The difference appears only after the SDK upgrade or the port. | Correct it in the step that introduced it. Repeat the original case. |
| Trulic cannot express or verify the established rule. | Follow [Surprises](SURPRISES.md). Keep the original constraint intact. |

Use the same process for bugs found without a diagnostic. Check other consumers of the same assumption. Keep unrelated defects in the host log with their disposition. Send reports to the original maintainers only with authorization.

Apply the [disclosure rules](REPORT.md#protect-sensitive-decisions) first. Give each public finding a stable ID in `ADOPTION-FINDINGS.md`. Use `SA-n` for host defects, `R-n` for rule decisions and `C-n` for each check or code addition. Use a heading such as `#### SA-1 — Credit exceeds the charge` under the wave. Link related entries with `[SA-1](#sa-1)`. Record rejected attempts that exposed a change in meaning, even if the final port removes them.

- **Evidence.** Give the revision, minimal input, caller, expected outcome and source, actual outcome, diagnostic and affected paths. Label unknown intent explicitly.
- **Decision.** State the exact predicate, rejection, default, conversion, rounding rule or extra code. Link its location. Explain why it is necessary and whether it preserves, restricts or extends behaviour. Identify the source or mark it as a proposal.
- **Disposition.** Give the outcome on the same input after the change, the boundary cases, test or `verify` rows, and any open decision, approval or separate fix.

Keep the business reason in the specification with `because` or `rationale`. Check the generated page. Keep investigation history in the log. Never insert an undocumented guard, clamp, fallback or C# decision to make a build pass.

## The seam

The host keeps its public signatures, so no caller changes. Between them sits an adapter that **translates representations and nothing else** — enums to unions, nullables to the domain's absence model, sentinels to their meaning. Every decision lives in the module.

The test that a seam is honest: reading the adapter tells you nothing about the rule.

What legitimately stays in the host is orchestration — which entities are considered, how their figures are gathered, which channels are tracked. "Which things exist" is not a rule.

## Model absence, not nullability

`Option<T>` is the domain's missing-data model. A host nullable becomes one at the seam, and the rule says what each case means.

Two spellings, and the choice is about what the rule needs:

- **The rule only asks a question of the value.** A list holding at most one entry answers it without ever naming the absence: `.any(p)` is *present and satisfies p*, false when absent; `.all(p)` is *absent, or satisfies p*, vacuously true when absent. Those are the two absence semantics a rule needs, and a single rule often needs both — an absent schedule end blocks deletion, absent ads permit it.
- **The rule must read the value out.** Branch on the option directly and give each case its own arm.

Reach for either before an "is it present" guard followed by an index. That shape is partial and guarded by hand, and it survives in ported code long after the reason for it has gone.

One general escape worth knowing when branching on absence is awkward: branch on the **condition that makes the value absent**, not on the absence itself. It works whenever the host still knows that condition, which is most of the time.

## Resolve sentinels at the seam

A host sentinel — a zero date for "never computed", a magic zero, an empty string — is an absence wearing a value's clothes. The adapter resolves it; the module states the consequence in prose.

**A sentinel is a property of a column, not of a type.** Two columns of the same host type routinely disagree about whether their default value means anything, and a shared conversion that bakes one column's rule in is a behaviour change wearing a conversion's clothes. When a second caller needs the conversion, check whether it needs the *same* conversion before reusing it; if not, name the two apart so a later reader cannot pick the wrong one by accident.

The two absences in one rule usually mean opposite things, and the rule has to say which. A seam that collapses them is a defect the module cannot see.

## Widen tri-state, don't narrow it

A `bool?` whose null means "could not be determined" is a three-valued domain, not an optional Boolean. It becomes a union with three named variants, and the rule says what each one does. Narrowing `null` to `false` at the seam is a behaviour change hiding as a conversion.

The same move applies to a string the rule interrogates in stages — absent, then unparseable, then valid. Model it as the union of those three, and let the seam classify while the module decides. Narrowing it to a Boolean type-checks and loses which of the two rejections to report.

## Give quantities their own types

A constrained alias is the domain's answer to a range or format, and it earns its place on the first module rather than the eighth — declared late, it is a breaking change to every signature that used the bare primitive, and it leaves a hand-rolled twin behind that has to be deleted separately.

```trulic
error BudgetError {
  NotAFraction
}

type BudgetFraction: Decimal
  check value >= 0.0 && value <= 1.0 rejects BudgetError.NotAFraction
    because "a budget fraction runs from 0 to 1, not from 0 to 100"
  verify "the range is closed at both ends" {
    (0.0) == 0.0
    (1.0) == 1.0
    (-0.01) rejects BudgetError.NotAFraction
    (1.01) rejects BudgetError.NotAFraction
  }
```

The rows sit on both edges of the range and just outside each one. A `check` needs a row on each of its sides, and mutation needs the edges to tell `>=` from `>`.

The alias catches what no verify row can: two quantities sharing a base type and a word. A fraction and a percentage are both `Decimal`; passing one where the other belongs is a silent 100× error that every row still passes. Give them distinct alias types and the mix stops being expressible.

A shape takes `check` clauses too. Choose by what the constraint is about. When it belongs to one value, give the field an alias type: the constraint then travels with the value into every other position it reaches. When it relates several fields, put a `check` on the shape.

Applying an alias to a field the host already populates is the cheapest defect-finder in the port: a field whose values contradict its name fails on the first build.

## Write the boundary rows while porting

Rows written by translating existing tests inherit those tests' blind spots exactly. The cases a retired suite reliably lacks:

- The **exact boundary** — delivery equal to the expectation, a shortfall equal to the cap, an instant exactly on the cutoff.
- The **rounding tie** — the `.5` where two rounding modes diverge, which is the entire reason a mode was chosen.
- The **branch no scenario reached** — check every variant of a returned union has a row.
- The **branch reachable only through its caller.** Testing a helper exhaustively does not test the caller's decision to call it. A degrade path can be covered from every angle on the helper that implements it and still have nothing exercising the predicate that routes to it, because every composed row happened to take the other branch. Write a row per *routing* decision, on the function that owns the routing, not only on the function that does the work.

Writing these during the port costs minutes. Discovering them from mutation output afterwards costs a re-read of the rule.

## Watch the operations that quietly define an order

A ported rule inherits ordering decisions the host never made explicitly. A stable sort over rows arriving from a database leaves ties in arrival order, which is not a defined order at all — so the port has to choose one, and that choice is a behaviour change worth stating even when no test notices.

Read the spelling carefully when you rank. Reversing a sorted list and sorting on a negated key both produce a descending sequence and they do **not** agree on ties: one flips the tie order, the other preserves it. Copying a ranking idiom from an example whose key type forced one spelling will silently give the other behaviour when your key type does not. Pin the tie with a row driven from both input orders.

## Prose that survives

`rationale` carries why the rule is what it is — the sentence a domain expert would say and a code comment would lose. The declaration's doc comment carries what the thing is.

Both reach the generated docs; an inline `//` comment does not. Put a sentence the domain reader needs in a `verify` block's **title**, not in a comment beside its rows. Several narrowly-titled `verify` blocks read better than one broad block with comments, and each title renders.

## Keep domain claims out of the seam tests

**If it can be written as a `verify` row, it is not a seam test.** The seam-test file holds only what the `.trulic` file structurally cannot say.

This is not tidiness. Mutation analysis judges variants with `verify` rows and `forall` claims — the host suite is invisible to it — so a domain claim written as a host test silently weakens the only instrument that measures whether the specification constrains anything.

What legitimately belongs there, measured across 47 seam tests in one port, where 70% were permanent and none of these kinds ever went away:

- **The host type is weaker than the domain type.** A union flattened onto an enum-and-nullable pair, an optional projected to a nullable, a field the domain proves always present that the record declares optional. The compiler cannot check that the narrowing is faithful; a test must.
- **Parsing and classification** — a taxonomy string, a URL, a meta-field. A DSL that owned these would be worse.
- **Representation width** — a floating-point feed against a counted domain.
- **Sentinel resolution** — and a sentinel belongs to a column, so one shared conversion cannot serve two columns that disagree.
- **The ingress contract.** Where the domain's type is stricter than the host column — most often about time — the boundary refuses a value it cannot interpret rather than guessing, and that pushes a decision about *stored data* onto the adopter. The test that pins the decision is the feature working, not a workaround.

The rest is blocker-shaped: it exists because the toolchain cannot yet say something, and it disappears when that changes. **Write down what each one waits on at the moment you write it**, and re-check the list on every toolchain pull — a blocker-shaped test outliving its blocker is pure cost, and the reason recorded at the time is often the wrong diagnosis anyway.

Audit the file when a wave closes, and check each candidate against the row it supposedly duplicates — **read the body, not the name.** An audit done from test names alone put the misplaced share three times too high, and deleting on it would have cost real coverage.

## Trace requirements as you go

A `fulfills` clause links a rule to the requirement it satisfies, and the generated docs render it as a link when `trulic.json` carries a tracker template. Retiring a BDD suite gives up traceability; this is what returns it.

Writing the requirement register forces each rule to be stated as a *requirement* rather than as behaviour — which is how one claim in this port turned out to be false as written.
