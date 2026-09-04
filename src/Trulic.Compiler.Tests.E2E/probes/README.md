# Probes — captured adversarial-review repros

Every module here is a **verbatim repro from an adversarial review round**,
committed so that a review finding permanently strengthens the suite instead of
being a one-time discovery (#615). Historically each review built ~30 probe
modules by hand and threw them away; this corpus is where they land.

The corpus lives at `src/Trulic.Compiler.Tests.E2E/probes/`, beside the test
class that sweeps it. Prose and code cite a probe as `probes/<id>`;
`CitationIntegrityTests` resolves that form against this directory.

Each probe is a directory named `<issue>-<slug>/` containing one or more
`.trulic` modules and an `expected.txt` recording the probe's **current
classification** against the core invariant *"if `compile check` passes, the
emitted C# compiles"*:

```
status: invariant-violation CS0103
issue: #592
```

A manifest takes three keys. `status:` and `issue:` are required. A directory
that holds more than one program **root** also takes one `agreement-pin:` line.
The section "One program in each directory" below explains it. A repeated key
is refused.

`issue:` names the defect the probe reproduces. Some defects have no issue,
because a review found them and the same pull request fixed them. Cite that
pull request instead. The directory name then carries its number.

Valid statuses:

- `clean` — semantic analysis reports no errors AND the emitted C# compiles.
  Takes no codes.
- `rejected` — semantic analysis refused the program in Trulic vocabulary.
  Must pin exactly the one refusing diagnostic (`rejected TRULIC2098`),
  contains-matched — a bare `rejected` would be satisfiable by any semantic
  error, while the full diagnostic set on an invalid program legitimately
  grows as other analyzers evolve. The pinned code must be one
  `DiagnosticCodes` declares — an undeclared one fails the manifest load by
  name, rather than never matching and reading as a classification
  regression.
- `invariant-violation` — analysis is clean but the emitted C# fails Roslyn.
  This is the defect class; the `issue:` line names the bug it reproduces, and
  the status **must** carry the Roslyn fingerprint (the sorted distinct CS
  ids, e.g. `invariant-violation CS0103 CS0246`), matched as an exact set — so
  a probe whose original defect is fixed but which a different codegen
  regression re-breaks drifts visibly instead of staying green under the same
  status word.

`ProbeCorpusTests` (E2E) sweeps every directory and asserts the classification
**exactly, in both directions** — turnstile semantics. If you fix a bug and a
probe's status flips (typically `invariant-violation` → `rejected` or `clean`),
the sweep fails until you update `expected.txt`, so a fix is always recorded
and a regression always caught. Deleting a probe to silence the sweep is the
failure mode this corpus exists to prevent; probes are only removed when the
construct they exercise is removed from the language. Probe identities are
pinned in `probes-index.txt` (regenerate with `UPDATE_GOLDENS=1` when adding
one), so a removal is always a visible, reviewable diff — never absorbed by
the corpus having grown elsewhere.

## One program in each directory

A directory holds **one program**. Several modules are correct when they form
one import closure. That is a consumer plus the libraries it imports. A module
that is present but deliberately never imported also belongs to that program.

Two independent programs in one directory mask each other. `expected.txt`
classifies the directory as a whole. A fix that breaks the path one program
covers then leaves the sweep green on the other.

`ProbeCorpusTests.Probe_HoldsOneProgram_OrPinsAgreement` holds this rule. It
counts the directory's **programs**. This is the rule's only statement. The
gate cites this section rather than repeating it.

> A module is a **program root** when two facts hold. No other module in the
> directory imports it. It also carries at least one expression the compiler
> lowers.

A module that declares only types and aliases is therefore not a root. It
supplies vocabulary to the roots. That is the job of a module which is present
but never imported. Such a module proves that its names do not reach the
consumer.

The gate counts **programs**, and a program root is one kind. The other is a
connected component that no import root reaches. Such a component holds an
import cycle, which is why no root reaches it. It can also hold modules that
only hang off that cycle.

> **An orphan component is a program, full stop.** It counts whether or not it
> carries code.

The types-only exemption above is about a MODULE, and it does not reach here.
An inert module emits nothing. A types-only cycle emits TRULIC2081, so the
directory can pin that code while an unrelated program sits inside it.

The gate then refuses three things. Two or more programs is one. Two or more
modules with no program and no single import closure is another. One module
name that two files both declare is the third. One program always passes, and
so does a single declarations-only module.

When a directory exists to pin that several spellings agree, record that in
`expected.txt` with a reason:

```
status: clean
issue: #NNN
agreement-pin: the aliased and the bare spelling must classify the same
```

`#NNN` is a placeholder on purpose. A copied manifest then fails to load. Put
the real number there.

The reason is required, and only one `agreement-pin:` line is allowed. The
gate then classifies each root's own import closure and compares. The marker
fails when the roots disagree, so it records a checked claim. It also fails on
a directory with fewer than two program roots.

**The marker covers program roots, and only those.** The check needs a root's
import closure to classify, and an orphan component has no root.

One qualifier matters here. This rule applies to a **pinned** directory. Such
a directory holding an orphan component is refused, the marker cannot rescue it,
and you must split it. An unpinned directory is judged by the program count
above.

### A module the consumer must not import

Some defects need a module the consumer must NOT import. A foreign namesake
the emitter reads through a project-wide index is the shape: the bug exists
only because the foreign declaration is invisible in the CONSUMER's scope, so
nothing there can diagnose the collision. Such a module carries code and
nothing imports it, so it is a root, and the directory then holds two programs.

Point a **selective import the other way** — from the module that must stay
foreign, into the consumer — naming only declarations that are not the spelling
under test. The consumer still imports nothing, so the condition the probe pins
is untouched; the CONSUMER's declaration of that spelling stays out of the
foreign module's scope, so the two declarations never share one scope and no
collision diagnostic appears; and the directory forms one import closure.

Name the declaration you keep out, not the spelling. The foreign module keeps
its OWN declaration of that spelling — that namesake is the defect — so a rule
written about the spelling reads as an instruction to delete it.

The coupling already exists, and this import spells it BACKWARDS on purpose.
The real direction runs from the consumer to the foreign module, whose
declarations the consumer's emitted code takes through a project-wide index.
That direction has no import spelling available: the consumer importing the
foreign module raises a collision diagnostic and removes the condition the
probe pins. So the corpus writes the only edge it can, and this rule reads
imports.

`probes/704-bare-call-foreign-rejecting-namesake` is the instance. Cite this
section from the module, and add only what belongs to the defect: which
declarations the import names, and which spelling is under test. A reader
comparing the probe against its issue needs that much, because the issue
describes the two modules as unrelated. Leave the rule itself here, so a
change to it does not stand contradicted in every module that met it.

### Known gaps

A module that is never imported but does carry code is counted as a root, and
the gate refuses that directory. `agreement-pin:` is the wrong words for it,
because such a directory pins inertness rather than agreement. The section "A
module the consumer must not import" above resolves it instead, without a
marker and without a change to the gate.

**The corpus cannot hold a repro for TRULIC2060, the duplicate-module
diagnostic.** That repro needs two files declaring one module name, because a
file holds exactly one module. The gate refuses every such directory, with no
exemption, so no directory can pin that code. The refusal is the conservative
choice. A repeated name gives two nodes one identity, so the import graph
cannot say how many programs the directory holds.

Closing the gap needs no new exception. Count a duplicated name as **one**
program, because the two files are one indistinguishable node. That is the rule
already applied to an orphan component. Duplicates beside an independent root
would then still be two programs, and still refused. No probe needs this today
either. Raise it when one does.

## Capture rule

When an adversarial review (human or agent) hand-writes a probe module that
uncovers a defect — or probes an over-fire question and the answer is worth
pinning — commit the probe here in the same PR that files or fixes the issue.
Give the probe one program. Split two independent repros into two directories,
or mark the directory with `agreement-pin:` and say what the roots pin.

## Deliberately outside the corpus gates

This directory is not swept by the CI format gate, the docs-drift gate, or the
`compile verify` corpus jobs (they enumerate their directories explicitly):
these files intentionally violate the invariants those gates assume. The
probe sweep in `ProbeCorpusTests` is this directory's only gate, by design.
