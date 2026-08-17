# Porting a rule

The port step of [`adoption-wave`](SKILL.md): moving one rule out of the host and into a `.trulic` module without changing what the system does.

## The seam

The host keeps its public signatures, so no caller changes. Between them sits an adapter that **translates representations and nothing else** — enums to unions, nullables to the domain's absence model, sentinels to their meaning. Every decision lives in the module.

The test that a seam is honest: reading the adapter tells you nothing about the rule.

What legitimately stays in the host is orchestration — which entities are considered, how their figures are gathered, which channels are tracked. "Which things exist" is not a rule.

## Model absence, not nullability

`Option<T>` is the domain's only missing-data model, and consuming one in Trulic source is currently blocked (#637, #725). A list holding at most one entry carries the same information and reads better than the workarounds:

```trulic
scheduleEnd.any(e => e <= cutoff) && adsLastUpdated.all(u => u < cutoff)
```

Over a 0-or-1 list:

- `.any(p)` means **present and satisfies p** — false when absent.
- `.all(p)` means **absent, or satisfies p** — vacuously true when absent.

Those are the two absence semantics a rule needs, and neither branches on absence, so the blocked construct never comes up. Reach for this before an `any`-guard followed by `[0]`, which is partial and guarded by hand.

The general escape where a value must be *read* rather than questioned: branch on the **condition that makes the value absent**, not on the absence itself. It works whenever the host still knows that condition, which is most of the time.

## Resolve sentinels at the seam

A host sentinel — `default(DateTime)` for "never computed", a magic zero, an empty string — is an absence wearing a value's clothes. The adapter resolves it; the module states the consequence in prose.

The two absences in one rule usually mean opposite things, and the rule has to say which: an absent schedule end blocks deletion, absent ads permit it. A seam that collapses them is a defect the module cannot see.

## Widen tri-state, don't narrow it

A `bool?` whose null means "could not be determined" is a three-valued domain, not an optional Boolean. It becomes a union with three named variants, and the rule says what each one does. Narrowing `null` to `false` at the seam is a behaviour change hiding as a conversion.

## Give quantities their own types

A constrained alias is the domain's answer to a range or format, and it earns its place on the first module rather than the eighth — declared late, it is a breaking change to every signature that used the bare primitive.

```trulic
type BudgetFraction: Decimal
  check value >= 0.0 && value <= 1.0
    rejects NotAFraction("a budget fraction runs from 0 to 1, not from 0 to 100")
```

The alias catches what no verify row can: two quantities sharing a base type and a word. A fraction and a percentage are both `Decimal`; passing one where the other belongs is a silent 100× error that every row still passes. Nominal isolation (TRULIC2093) refuses it.

There is no invariant block on a `shape` — a shape invariant **is** an alias-typed field, and the constraint then travels with the value into every position it reaches.

Applying an alias to a field the host already populates is the cheapest defect-finder in the port: a field whose values contradict its name fails on the first build.

## Write the boundary rows while porting

Rows written by translating existing tests inherit those tests' blind spots exactly. The cases a retired suite reliably lacks:

- The **exact boundary** — delivery equal to the expectation, a shortfall equal to the cap, an instant exactly on the cutoff.
- The **rounding tie** — the `.5` where `HalfEven` and `HalfUp` diverge, which is the entire reason a mode was chosen.
- The **branch no scenario reached** — check every variant of a returned union has a row.

Writing these during the port costs minutes. Discovering them from mutation output afterwards costs a re-read of the rule.

## Prose that survives

`rationale` carries why the rule is what it is — the sentence a domain expert would say and a code comment would lose. `///` on the declaration carries what the thing is.

`///` attaches to declarations and to shape, union, and error fields. It does not attach to `example`, `verify`, or transition arrows (#742), and a `//` comment inside a `verify` block is relocated into the function body by the formatter (#754). Until those land, carry the sentence in the block's title string — several narrowly-titled `verify` blocks read better than one broad block with comments anyway, and the titles reach the generated docs.

## Keep domain claims out of the seam tests

**If it can be written as a `verify` row, it is not a seam test.** The seam-test file holds only what the `.trulic` file structurally cannot say.

This is not tidiness. `compile mutate`'s oracle is `verify` rows and nothing else — the host suite is invisible to it — so a domain claim written as a host test silently weakens the only instrument that measures whether the specification constrains anything.

What legitimately belongs there, measured across 47 seam tests in one port (70% were permanent, and none of these five kinds ever goes away):

- **The host type is weaker than the domain type.** A union flattened onto `(Enum, T?)`, an `Option` projected to a nullable, a field the domain proves always present that the record declares optional. The compiler cannot check the narrowing; a test must.
- **Parsing and classification** — a taxonomy string, a URL, a meta-field. A DSL that owned these would be worse.
- **Representation width** — a `double` feed against a counted domain.
- **Sentinel resolution** — and note a sentinel is a property of a *column*, not of a type, so one shared conversion cannot serve two columns that disagree.
- **The instant contract** — ADR-0022 refuses an offset-less host value rather than guessing, which pushes a decision about stored data onto the adopter. That test is the feature working, not a workaround.

The rest is blocker-shaped and disappears when the blocker closes: enum adapters (#353), duration windows (#675), tuple mapping.

Audit the file when a wave closes, and check each candidate against the row it supposedly duplicates — **read the body, not the name.** An audit done from test names alone put the misplaced share three times too high, and deleting on it would have cost real coverage.

## Trace requirements as you go

`fulfills("SPEC-n")` links a rule to the requirement it satisfies, and the generated docs render it as a link when `trulic.json` carries a `trackers` template. Retiring a BDD suite gives up traceability; this is what returns it.

Writing the requirement register forces each rule to be stated as a *requirement* rather than as behaviour — which is how one claim in this port turned out to be false as written.
