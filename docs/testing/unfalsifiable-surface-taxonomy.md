# Unfalsifiable-surface taxonomy

**The shape: a surface that reads as verification and cannot report a
failure.** It was found five times under five names before it had one (#864).
Each instance was closed well and none of them named the defect, which is why
there was always a next one.

**The question to ask of any harness, gate, audit table or paragraph:** *if the
thing under test were wrong in this specific way, would this surface go red?*
A surface with no answer is not coverage. It reads as coverage, which is worse
than an absence, because an absence is visible.

The axes below are the five ways that answer comes back no. Each carries a
decision — a **mechanism**, an **audit table**, or an **accepted limit** with
the reason — and the place that decision lives. A sixth instance belongs in one
of those places. `UnfalsifiableSurfaceTaxonomyTests` holds that: every document
under `docs/testing/` is the home of exactly one axis here, so a new file
arriving beside them fails until an axis claims it.

## The axes

| Axis | The surface cannot fail because | Decision | Home |
|---|---|---|---|
| **Pins nothing** | the assertion names one fragment and leaves every other character free | accepted limit | [output-validation-inventory.md](output-validation-inventory.md) |
| **Wrong altitude** | the harness builds a shape production never reaches, so the assertion holds of nothing a user meets | audit table | [harness-altitude-audit.md](harness-altitude-audit.md) |
| **Cannot generate the input** | the sweep derives its inputs from the implementation, so it certifies that implementation's blind spots instead of probing them | audit table | [mutation-blind-spot-map.md](mutation-blind-spot-map.md) |
| **No executable counterpart** | the claim is prose, and no edit to the code can make prose fail | mechanism | `ProseSeverityClaimTests` |
| **Never executed** | the assertions exist, compile, and nothing runs them | mechanism | `DocsSnippetsCompilationTests` |

### Pins nothing

The decision is an **accepted limit**, and the audit is the acceptance. What a
new output surface must do instead of a substring assertion is the whole-output
rule in AGENTS.md § Testing guidelines; the inventory is the classification of
every surface against it. The population is bounded as far as a name settles it
— every producer the shipped source declares as an `Emitter` or an `Exporter`
must be listed or covered by a listed one — and no further, because "output
surface" has no owner to ask. What no gate re-takes is the row's own claim: that
its stated strategy is the strategy its named test uses. The inventory's
§ "What holds this file" states both halves.

### Wrong altitude

The decision is an **audit table**, and its population is derived rather than
listed: every class in `Trulic.Verification.Tests` that parses source has a row
whose census is re-taken. An audit whose membership is hand-kept cannot report
that its population moved, which is the defect it exists to record wearing the
audit's own clothes; what the derivation reaches and what stays judgement are
in the audit's § "What holds this file".

### Cannot generate the input

Two answers, because the axis has two shapes and only one of them has an owner
to ask.

Where the input space belongs to somebody else, the answer is a **mechanism**
that refuses what it has not proven it reads. `WorkflowCrashDumps.RecognizedKeys`
is the shape: a `FrozenDictionary` of the workflow keys the crash-dump gate
handles, and every key outside it is refused by name rather than ignored, with
arrival checked against a vendored schema copy bounded by a digest, a key pin
and an age bound (#846). The residual is bounded and stated on `WorkflowSchema`
rather than implied — the copy is not GitHub's, and no refresh makes it so.

Where the input space is a catalog this repository owns, no such refusal
exists: a mutation operator cannot derive an edit for a fault class it has no
operator for, and there is nothing to ask but judgement. That answer is an
**audit table**, and the blind-spot map carries it with a gate under its
measured half and its judgement half saying so.

### No executable counterpart

The decision is a **narrow mechanism plus an inventory**, and the narrowness is
the point. `ProseSeverityClaimTests` makes one prose token class falsifiable —
a `TRULICNNNN` code beside a severity word must carry the severity its raise
site declares — reading the claim side from the prose and the declared side
from the shipping projects' syntax trees. Every population the classifier
declines is counted against a floor rather than described, with the census
denominator taken by git so the classifier cannot narrow both sides at once.
Every other token class and every paraphrase are neither gated nor inventoried;
AGENTS.md § "Keep every citation load-bearing" states that boundary, and
`CitationIntegrityTests.Citation_LimitIsRecordedNotHidden` carries the cost of
the paraphrase gate that was declined.

### Never executed

The decision is a **mechanism**. A documentation snippet's `verify` rows run
rather than merely compile, the opt-out is an `emit`-gated `no-verify` fence
flag under [ADR-0017](../adr/0017-spec-honesty-cuts-and-rejections.md)'s
policy, and rows outside the executed set are counted rather than hidden
(`DocsSnippetsCompilationTests`). A surface with no CI job that runs it is the
same axis one layer up, and AGENTS.md § Testing guidelines states that
separately.

## May the mutation baseline fail, and at what threshold

**The run may fail. The score may not, and there is no threshold.**

The weekly baseline refuses to publish under a set of fault modes, each one
failing the aggregate job, annotating the mode it raised, and leaving the badge
at its previous value. Which modes those are is derived from the aggregate's own
script by
`MutationBlindSpotMapTests.MapsStrykerFailModes_AreExactlyTheAggregatesOwn` and
printed in the blind-spot map's `derived:stryker-fail-modes` block; naming them
again here would be a second copy that no script re-takes.

The percentage gates nothing, deliberately.
`UnfalsifiableSurfaceTaxonomyTests.TheScoreDoesNotGate_IsStillTrueOfTheConfig`
holds that decision against the config, so setting a break threshold fails
here and names this section rather than moving the policy quietly.

The reason is that the score does not measure what a threshold on it would
claim to hold. It scores `Trulic.Compiler`'s C# against the unit suite alone,
so a mutant any other suite kills still counts against it: it is a floor on
unit-suite assertion quality, not a measure of how much of the repo is pinned,
and the blind-spot map's § "What the published score means" carries the
derivation. A threshold there would gate assertion density in one project and
read as a claim about the repository — the exact substitution this taxonomy
exists to refuse. Several of the axes above are outside what any mutation score
can reach in any case: there is no mutant of a paragraph, and no mutant of an
arm that does not exist.

## What holds this file, and what does not

**Gated.** `UnfalsifiableSurfaceTaxonomyTests` holds the axis table's
membership against `docs/testing/`, both ways: every document there is the home
of exactly one axis, and every axis names exactly one home — a document that
resolves, or a test class, whose existence the citation gate below then holds.
An axis homed in two places has no home, because the next instance has nowhere
to land, and that fails too. Every decision cell carries a word from the
vocabulary above, so a row with no decision fails rather than reading as one. The mutation answer is held
against `stryker-config.json` as stated in that section. Every test type named
anywhere in this file resolves to a type the projects compile
(`CitationIntegrityTests.EveryCitedTestTypeExists`), so a mechanism cited here
cannot be renamed away.

**Cited, not gated.** Each axis's reason points at the mechanism or the audit
that owns it. Nothing here re-derives what those owners already hold, and each
of the three homes states its own gated and ungated halves.

**Neither, and knowingly so.** The five axes are judgement. Nothing derives
that there are five, that these are the right cuts, or that a new instance
belongs to one of them rather than to a sixth — and the day a sixth is real,
the honest edit is a new row, not a new file. This file cannot close that from
inside, because the judgement half of a taxonomy has no owner above it to ask.
What a gate can do is bound the POPULATION and say which half is which, and
that is what the gate and these three paragraphs are.

Refs #864, #865, #866, #846, #867, #755, #615, #608, #793.
